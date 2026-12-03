using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KanoAyuApfsMount.App.Helpers;
using KanoAyuApfsMount.App.Models;
using KanoAyuApfsMount.Core.Enums;
using KanoAyuApfsMount.Core.IO;
using KanoAyuApfsMount.Core.Parser;
using KanoAyuApfsMount.Core.SafeGuard;
using KanoAyuApfsMount.Core.Vfs;
using Microsoft.Win32;

namespace KanoAyuApfsMount.App.ViewModels;

public partial class MainViewModel : ObservableObject
{
    private readonly ApfsMountManager _mountManager;

    [ObservableProperty]
    private ObservableCollection<PhysicalDiskItem> _physicalDisks = [];

    [ObservableProperty]
    private PhysicalDiskItem? _selectedDisk;

    [ObservableProperty]
    private ObservableCollection<DisplayVolumeItem> _discoveredVolumes = [];

    [ObservableProperty]
    private DisplayVolumeItem? _selectedVolume;

    [ObservableProperty]
    private ObservableCollection<char> _availableDriveLetters = [];

    [ObservableProperty]
    private char _selectedDriveLetter = 'Z';

    [ObservableProperty]
    private MountMode _selectedMountMode = MountMode.ReadOnly;

    [ObservableProperty]
    private bool _isScanning;

    [ObservableProperty]
    private bool _isDokanAvailable;

    [ObservableProperty]
    private string _safetyStatusText = "準備完了";

    [ObservableProperty]
    private ObservableCollection<LogItem> _logs = [];

    // 内蔵ファイルブラウザ用
    [ObservableProperty]
    private ObservableCollection<ApfsDirEntry> _currentDirectoryItems = [];

    [ObservableProperty]
    private string _currentBrowserPath = "/";

    public MainViewModel()
    {
        _mountManager = new ApfsMountManager();
        _mountManager.LogMessage += OnLogReceived;

        IsDokanAvailable = _mountManager.IsDokanInstalled();
        RefreshDriveLetters();

        AddLog("INFO", "KanoAyu APFS Mount が起動しました。");

        // 起動直後の非同期初期化（自動スキャン＆Dokanチェック）
        _ = InitializeStartupAsync();
    }

    private async Task InitializeStartupAsync()
    {
        await Task.Delay(300); // UIロード待ち

        if (!IsDokanAvailable)
        {
            AddLog("WARN", "Dokan 2 ドライバ未検出。ランタイムのセットアップ案内を表示します。");
            await DokanInstallerHelper.CheckAndPromptInstallAsync(AddLog);
            IsDokanAvailable = _mountManager.IsDokanInstalled();
        }
        else
        {
            AddLog("INFO", "Dokan 2 ファイルシステムドライバが正常に利用可能です。");
        }

        // 自動で接続ドライブをスキャン
        await ScanDrivesAsync();
    }

    [RelayCommand]
    private async Task ScanDrivesAsync()
    {
        if (IsScanning)
        {
            return;
        }

        IsScanning = true;
        AddLog("INFO", "ストレージデバイスとパーティションの自動スキャンを開始します...");

        DiscoveredVolumes.Clear();
        PhysicalDisks.Clear();

        await Task.Run(() =>
        {
            try
            {
                // 診断ログをUIに接続
                PartitionScanner.DiagnosticLog = msg => AddLog("DIAG", msg);
                KanoAyuApfsMount.Core.Vfs.ApfsDokanOperations.VfsLog = (tag, msg) => AddLog(tag, msg);

                var disks = DriveEnumerator.GetPhysicalDisks();
                AddLog("INFO", $"{disks.Count} 台の物理ドライブを検出しました。");

                foreach (var diskItem in disks)
                {
                    try
                    {
                        AddLog("INFO", $"スキャン中: [{diskItem.DeviceId}] {diskItem.Model} ({diskItem.FormattedSize})");
                        using var disk = new PhysicalDiskDevice(diskItem.DeviceId, true);
                        var parts = PartitionScanner.ScanPartitions(disk);
                        diskItem.Partitions = parts;

                        if (parts.Count > 0)
                        {
                            AddLog("INFO", $"  -> {parts.Count} 個のAPFSパーティション/コンテナを検出しました。");
                        }
                    }
                    catch (Exception ex)
                    {
                        AddLog("WARN", $"  -> ドライブアクセス失敗: {ex.Message}");
                    }
                }

                Application.Current.Dispatcher.Invoke(() =>
                {
                    foreach (var d in disks)
                    {
                        PhysicalDisks.Add(d);
                    }
                });
            }
            catch (Exception ex)
            {
                AddLog("ERROR", $"スキャン中にエラーが発生しました: {ex.Message}");
            }
        });

        // 検出されたAPFSパーティションからコンテナ・ボリュームをロード
        await LoadVolumesFromDisksAsync();

        RefreshDriveLetters();
        IsScanning = false;
        AddLog("INFO", $"スキャン完了。マウント可能なAPFSボリューム数: {DiscoveredVolumes.Count}");
    }

    [RelayCommand]
    private async Task OpenDiskImageAsync()
    {
        var dlg = new OpenFileDialog
        {
            Title = "APFS ディスクイメージを選択",
            Filter = "ディスクイメージ (*.raw;*.img;*.dmg;*.bin)|*.raw;*.img;*.dmg;*.bin|すべてのファイル (*.*)|*.*"
        };

        if (dlg.ShowDialog() != true)
        {
            return;
        }

        string imagePath = dlg.FileName;
        AddLog("INFO", $"イメージファイルを開いています: {imagePath}");

        await Task.Run(() =>
        {
            try
            {
                var disk = new FileDiskDevice(imagePath, true);
                var parts = PartitionScanner.ScanPartitions(disk);

                if (parts.Count == 0)
                {
                    parts.Add(new ApfsPartitionInfo
                    {
                        PartitionIndex = 1,
                        Name = Path.GetFileName(imagePath),
                        StartOffset = 0,
                        SizeInBytes = disk.Length,
                        IsValidApfsContainer = true
                    });
                }

                foreach (var part in parts)
                {
                    var containerDisk = new FileDiskDevice(imagePath, false);
                    var container = new ApfsContainer(containerDisk, part.StartOffset);
                    if (container.Initialize())
                    {
                        foreach (var vol in container.Volumes)
                        {
                            Application.Current.Dispatcher.Invoke(() =>
                            {
                                DiscoveredVolumes.Add(new DisplayVolumeItem
                                {
                                    VolumeName = vol.VolumeName,
                                    SizeDescription = $"{vol.TotalSizeBytes / (1024.0 * 1024 * 1024):F2} GB (空き: {vol.FreeSizeBytes / (1024.0 * 1024 * 1024):F2} GB)",
                                    Uuid = vol.VolumeUuid.ToString(),
                                    IsEncrypted = vol.IsEncrypted,
                                    Container = container,
                                    Volume = vol,
                                    Partition = part,
                                    DevicePath = imagePath
                                });
                            });
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                AddLog("ERROR", $"イメージ読み込みに失敗しました: {ex.Message}");
            }
        });

        if (DiscoveredVolumes.Count > 0)
        {
            SelectedVolume = DiscoveredVolumes.Last();
            BrowseSelectedVolume();
        }
    }

    private async Task LoadVolumesFromDisksAsync()
    {
        await Task.Run(() =>
        {
            foreach (var diskItem in PhysicalDisks)
            {
                foreach (var part in diskItem.Partitions)
                {
                    try
                    {
                        var disk = new PhysicalDiskDevice(diskItem.DeviceId, true);
                        var container = new ApfsContainer(disk, part.StartOffset);
                        if (!container.Initialize())
                        {
                            continue;
                        }

                        foreach (var vol in container.Volumes)
                        {
                            Application.Current.Dispatcher.Invoke(() =>
                            {
                                DiscoveredVolumes.Add(new DisplayVolumeItem
                                {
                                    VolumeName = string.IsNullOrWhiteSpace(vol.VolumeName) ? part.Name : vol.VolumeName,
                                    SizeDescription = $"{vol.TotalSizeBytes / (1024.0 * 1024 * 1024):F2} GB (空き: {vol.FreeSizeBytes / (1024.0 * 1024 * 1024):F2} GB)",
                                    Uuid = vol.VolumeUuid.ToString(),
                                    IsEncrypted = vol.IsEncrypted,
                                    Container = container,
                                    Volume = vol,
                                    Partition = part,
                                    DevicePath = diskItem.DeviceId
                                });
                            });
                        }
                    }
                    catch (Exception ex)
                    {
                        AddLog("WARN", $"ボリュームロード例外 ({diskItem.DeviceId}): {ex.Message}");
                    }
                }
            }
        });

        if (DiscoveredVolumes.Count > 0 && SelectedVolume == null)
        {
            SelectedVolume = DiscoveredVolumes.First();
            BrowseSelectedVolume();
        }
    }

    [RelayCommand]
    private async Task MountVolumeAsync()
    {
        if (SelectedVolume == null)
        {
            MessageBox.Show("マウントするAPFSボリュームを選択してください。", "情報", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (SelectedVolume.IsMounted)
        {
            MessageBox.Show("このボリュームは既にマウントされています。", "情報", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        // Dokanチェック
        if (!_mountManager.IsDokanInstalled())
        {
            await DokanInstallerHelper.CheckAndPromptInstallAsync(AddLog);
            if (!_mountManager.IsDokanInstalled())
            {
                return;
            }
        }

        // 安全性チェック
        if (SelectedMountMode == MountMode.ReadWriteSafe)
        {
            var (canWrite, reason) = ApfsSafetyGuard.ValidateWriteSafety(SelectedVolume.Container, SelectedVolume.Volume);
            if (!canWrite)
            {
                var result = MessageBox.Show(
                    $"【安全ガード警告】\n{reason}\n\nディスク破損を防ぐため「読み取り専用」でマウントしますか？",
                    "安全ガード",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning);

                if (result != MessageBoxResult.Yes)
                {
                    return;
                }
            }
            else
            {
                var confirm = MessageBox.Show(
                    "書き込みモードでマウントします。\nAPFS CoWトランザクション保護が有効になります。\n続行しますか？",
                    "マウント確認",
                    MessageBoxButton.OKCancel,
                    MessageBoxImage.Question);

                if (confirm != MessageBoxResult.OK)
                {
                    return;
                }
            }
        }

        bool success = _mountManager.Mount(
            SelectedVolume.Container,
            SelectedVolume.Volume,
            SelectedDriveLetter,
            SelectedMountMode,
            out string error);

        if (success)
        {
            SelectedVolume.IsMounted = true;
            SelectedVolume.MountedDriveLetter = $"{SelectedDriveLetter}:";
            SafetyStatusText = $"マウント中 ({SelectedDriveLetter}: - {SelectedMountMode})";
            AddLog("INFO", $"ボリューム '{SelectedVolume.VolumeName}' を {SelectedDriveLetter}: にマウントしました。");
            RefreshDriveLetters();
        }
        else
        {
            MessageBox.Show($"マウントに失敗しました:\n{error}", "エラー", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    [RelayCommand]
    private void UnmountVolume()
    {
        if (SelectedVolume == null || !SelectedVolume.IsMounted)
        {
            MessageBox.Show("マウント中のボリュームを選択してください。", "情報", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        char letter = SelectedVolume.MountedDriveLetter[0];
        bool success = _mountManager.Unmount(letter, out string error);

        if (success)
        {
            SelectedVolume.IsMounted = false;
            SelectedVolume.MountedDriveLetter = string.Empty;
            SafetyStatusText = "安全にアンマウント完了";
            AddLog("INFO", $"ドライブ {letter}: を安全にアンマウントしました。");
            RefreshDriveLetters();
        }
        else
        {
            MessageBox.Show($"アンマウントに失敗しました:\n{error}", "エラー", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    [RelayCommand]
    private void OpenInExplorer()
    {
        if (SelectedVolume == null || !SelectedVolume.IsMounted)
        {
            return;
        }

        string path = $"{SelectedVolume.MountedDriveLetter}\\";
        if (Directory.Exists(path))
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = path,
                UseShellExecute = true
            });
        }
    }

    [RelayCommand]
    private void BrowseSelectedVolume()
    {
        if (SelectedVolume == null)
        {
            return;
        }

        CurrentDirectoryItems.Clear();
        CurrentBrowserPath = "/";

        var allInodes = SelectedVolume.Volume.GetAllInodes();
        var root = SelectedVolume.Volume.FindInodeByPath("/");

        if (root != null && root.Children.Count > 0)
        {
            foreach (var child in root.Children)
            {
                CurrentDirectoryItems.Add(child);
            }
        }
        else
        {
            foreach (var (id, item) in allInodes)
            {
                if (id == SelectedVolume.Volume.RootInodeId) continue;
                string name = string.IsNullOrWhiteSpace(item.Name) ? (item.IsDirectory ? $"Folder_{id}" : $"Document_{id}.dat") : item.Name;
                CurrentDirectoryItems.Add(new ApfsDirEntry
                {
                    InodeId = id,
                    Name = name,
                    ItemType = item.ItemType,
                    ModifiedTime = item.ModifiedTime
                });
            }
        }
    }

    [RelayCommand]
    private void ExportSelectedFile(ApfsDirEntry? entry)
    {
        if (entry == null || SelectedVolume == null)
        {
            return;
        }

        if (entry.ItemType == ApfsItemType.Directory)
        {
            // ディレクトリ移動
            string nextPath = Path.Combine(CurrentBrowserPath, entry.Name).Replace('\\', '/');
            var dirInode = SelectedVolume.Volume.FindInodeByPath(nextPath);
            if (dirInode != null)
            {
                CurrentBrowserPath = nextPath;
                CurrentDirectoryItems.Clear();
                foreach (var child in dirInode.Children)
                {
                    CurrentDirectoryItems.Add(child);
                }
            }
            return;
        }

        var saveDlg = new SaveFileDialog
        {
            Title = "ファイルを抽出して保存",
            FileName = entry.Name
        };

        if (saveDlg.ShowDialog() != true)
        {
            return;
        }

        string fullPath = Path.Combine(CurrentBrowserPath, entry.Name).Replace('\\', '/');
        var inode = SelectedVolume.Volume.FindInodeByPath(fullPath);
        if (inode == null)
        {
            MessageBox.Show("ファイルの取得に失敗しました。", "エラー", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        try
        {
            byte[] fileBuf = new byte[inode.Size];
            int read = SelectedVolume.Volume.ReadFileData(inode, 0, fileBuf);
            File.WriteAllBytes(saveDlg.FileName, fileBuf.AsSpan(0, read).ToArray());
            AddLog("INFO", $"ファイルを抽出しました: {saveDlg.FileName} ({read} bytes)");
            MessageBox.Show("ファイルの抽出が完了しました！", "完了", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            AddLog("ERROR", $"ファイル抽出エラー: {ex.Message}");
            MessageBox.Show($"抽出中にエラーが発生しました: {ex.Message}", "エラー", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void RefreshDriveLetters()
    {
        AvailableDriveLetters.Clear();
        var letters = ApfsMountManager.GetAvailableDriveLetters();
        foreach (var c in letters)
        {
            AvailableDriveLetters.Add(c);
        }

        if (AvailableDriveLetters.Count > 0 && !AvailableDriveLetters.Contains(SelectedDriveLetter))
        {
            SelectedDriveLetter = AvailableDriveLetters.First();
        }
    }

    private void AddLog(string level, string message)
    {
        Application.Current.Dispatcher.Invoke(() =>
        {
            Logs.Insert(0, new LogItem
            {
                Time = DateTime.Now.ToString("HH:mm:ss"),
                Level = level,
                Message = message
            });

            if (Logs.Count > 200)
            {
                Logs.RemoveAt(Logs.Count - 1);
            }
        });
    }

    private void OnLogReceived(string level, string message)
    {
        AddLog(level, message);
    }
}
