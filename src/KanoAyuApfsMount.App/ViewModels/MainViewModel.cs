using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KanoAyuApfsMount.App.Converters;
using KanoAyuApfsMount.App.Models;
using KanoAyuApfsMount.App.Services;
using KanoAyuApfsMount.Core.Enums;
using KanoAyuApfsMount.Core.Export;
using KanoAyuApfsMount.Core.IO;
using KanoAyuApfsMount.Core.Parser;
using KanoAyuApfsMount.Core.SafeGuard;
using KanoAyuApfsMount.Core.Vfs;
using Microsoft.Win32;

namespace KanoAyuApfsMount.App.ViewModels;

[SupportedOSPlatform("windows")]
public partial class MainViewModel : ObservableObject
{
    private readonly ApfsMountManager _mountManager;
    private readonly List<ApfsContainer> _ownedContainers = [];
    private readonly Stack<string> _navBackStack = new();
    private readonly List<BrowserEntryItem> _allCurrentEntries = [];
    private AppSettings _settings;
    private CancellationTokenSource? _exportCts;
    private int _dirLoadVersion;
    private bool _suppressStartupSync;

    [ObservableProperty]
    private ObservableCollection<VolumeCardItem> _volumes = [];

    [ObservableProperty]
    private VolumeCardItem? _selectedVolume;

    [ObservableProperty]
    private ObservableCollection<char> _availableDriveLetters = [];

    [ObservableProperty]
    private char _selectedDriveLetter = 'Z';

    [ObservableProperty]
    private MountMode _selectedMountMode = MountMode.ReadOnly;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotBusy))]
    private bool _isScanning;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotBusy))]
    private bool _isMountBusy;

    public bool IsNotBusy => !IsScanning && !IsMountBusy;

    public bool HasMountedVolumes => Volumes.Any(v => v.IsMounted);

    public event Action? HideToTrayRequested;

    [ObservableProperty]
    private bool _isBusyExporting;

    [ObservableProperty]
    private double _exportProgressPercent;

    [ObservableProperty]
    private string _exportStatusText = string.Empty;

    [ObservableProperty]
    private bool _isDokanReady;

    [ObservableProperty]
    private string _dokanStatusText = "ドライバ確認中...";

    [ObservableProperty]
    private string _statusBarText = "準備完了";

    [ObservableProperty]
    private string _currentBrowserPath = "/";

    [ObservableProperty]
    private string _searchKeyword = string.Empty;

    [ObservableProperty]
    private bool _showHiddenFiles;

    [ObservableProperty]
    private bool _isRunAtStartup;

    [ObservableProperty]
    private ObservableCollection<BrowserEntryItem> _browserItems = [];

    [ObservableProperty]
    private ObservableCollection<DiagnosticPropertyItem> _diagnosticItems = [];

    [ObservableProperty]
    private ObservableCollection<LogEntryItem> _logs = [];

    public MainViewModel()
    {
        _settings = AppSettingsService.Load();
        _selectedMountMode = _settings.DefaultMountMode;
        _showHiddenFiles = _settings.HiddenItemPolicy == HiddenItemPolicy.ShowAll;
        _isRunAtStartup = StartupService.QueryState() == StartupState.Enabled;
        _settings.StartupOption = _isRunAtStartup ? StartupState.Enabled : StartupState.Disabled;

        if (!string.IsNullOrEmpty(_settings.PreferredDriveLetter))
        {
            _selectedDriveLetter = char.ToUpperInvariant(_settings.PreferredDriveLetter[0]);
        }

        _mountManager = new ApfsMountManager();
        _mountManager.LogMessage += AddLog;
        PartitionScanner.DiagnosticLog = msg => AddLog("DIAG", msg);

        RefreshDriverStatus();
        RefreshDriveLetters();
        AddLog("INFO", $"KanoAyu APFS Mount v{AppSettingsService.AppVersion} を起動しました。");

        _ = InitializeOnStartAsync();
    }

    partial void OnSelectedVolumeChanged(VolumeCardItem? value)
    {
        _navBackStack.Clear();
        CurrentBrowserPath = "/";
        UpdateDiagnostics(value);
        _ = LoadCurrentDirectoryAsync();
    }

    partial void OnSearchKeywordChanged(string value) => ApplyBrowserFilter();

    partial void OnShowHiddenFilesChanged(bool value)
    {
        _settings.HiddenItemPolicy = value ? HiddenItemPolicy.ShowAll : HiddenItemPolicy.HideHidden;
        ApplyBrowserFilter();
    }

    partial void OnIsRunAtStartupChanged(bool value)
    {
        if (_suppressStartupSync)
        {
            return;
        }

        StartupState desired = value ? StartupState.Enabled : StartupState.Disabled;
        string exePath = ResolveCurrentExecutablePath();

        if (StartupService.ApplyState(desired, exePath, out string message))
        {
            _settings.StartupOption = desired;
            AppSettingsService.Save(_settings);
            AddLog("INFO", message);
            StatusBarText = message;
            return;
        }

        _suppressStartupSync = true;
        IsRunAtStartup = !value;
        _suppressStartupSync = false;

        AddLog("ERROR", message);
        MessageBox.Show(message, "自動起動設定エラー", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private static string ResolveCurrentExecutablePath()
    {
        string? current = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(current) &&
            current.EndsWith("KanoAyuApfsMount.App.exe", StringComparison.OrdinalIgnoreCase) &&
            File.Exists(current))
        {
            return current;
        }

        return @"C:\Program Files\KanoAyu APFS Mount\KanoAyuApfsMount.App.exe";
    }

    private async Task InitializeOnStartAsync()
    {
        await Task.Delay(250);
        RefreshDriverStatus();
        await ScanDrivesAsync();
    }

    private void RefreshDriverStatus()
    {
        var status = DokanRuntimeHelper.CheckStatus();
        IsDokanReady = status.IsInstalled;
        DokanStatusText = status.Summary;
    }

    [RelayCommand]
    private async Task InstallDokanDriverAsync()
    {
        var confirm = MessageBox.Show(
            $"公式 Dokan 2 ドライバ (v{DokanRuntimeHelper.RecommendedVersion}) を GitHub からダウンロードし、\n" +
            "SHA-256 ハッシュを検証したうえでインストールします。\n\n" +
            "続行しますか？",
            "Dokan 2 ドライバ導入",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (confirm != MessageBoxResult.Yes)
        {
            return;
        }

        StatusBarText = "Dokan 2 ドライバを導入中...";
        var result = await DokanRuntimeHelper.DownloadAndInstallAsync(DriverInstallChoice.Interactive, AddLog);

        RefreshDriverStatus();
        StatusBarText = result.Success ? "Dokan 2 導入完了" : "Dokan 2 導入失敗";
        AddLog(result.Success ? "INFO" : "ERROR", result.Message);

        MessageBox.Show(
            result.Message,
            result.Success ? "導入完了" : "エラー",
            MessageBoxButton.OK,
            result.Success ? MessageBoxImage.Information : MessageBoxImage.Error);
    }

    [RelayCommand]
    private async Task ScanDrivesAsync()
    {
        if (IsScanning)
        {
            return;
        }

        IsScanning = true;
        StatusBarText = "物理ドライブをスキャン中...";
        AddLog("INFO", "接続中の物理ストレージから APFS コンテナを検索しています...");

        await _mountManager.UnmountAllAsync();
        ClearVolumesAndContainers();

        var foundCards = new List<VolumeCardItem>();

        await Task.Run(() =>
        {
            var disks = DriveEnumerator.GetPhysicalDisks();
            AddLog("INFO", $"{disks.Count} 台の物理ドライブを検出しました。");

            foreach (var diskItem in disks)
            {
                ScanSinglePhysicalDisk(diskItem, foundCards);
            }
        });

        foreach (var card in foundCards)
        {
            Volumes.Add(card);
        }

        await RefreshDriveLettersAsync();
        IsScanning = false;
        StatusBarText = $"スキャン完了 ({Volumes.Count} ボリューム検出)";
        AddLog("INFO", $"スキャン完了: {Volumes.Count} 個の APFS ボリュームを検出しました。");

        if (Volumes.Count > 0)
        {
            SelectedVolume = Volumes[0];
        }
    }

    private void ScanSinglePhysicalDisk(PhysicalDiskItem diskItem, List<VolumeCardItem> target)
    {
        try
        {
            List<ApfsPartitionInfo> parts;
            using (var probeDisk = new PhysicalDiskDevice(diskItem.DeviceId))
            {
                parts = PartitionScanner.ScanPartitions(probeDisk);
            }

            foreach (var part in parts)
            {
                var dev = new PhysicalDiskDevice(diskItem.DeviceId);
                var container = new ApfsContainer(dev, part.StartOffset);

                if (!container.Initialize())
                {
                    container.Dispose();
                    continue;
                }

                _ownedContainers.Add(container);

                foreach (var vol in container.Volumes)
                {
                    target.Add(VolumeCardItem.Create(container, vol, part, diskItem.DeviceId, diskItem.Model));
                }
            }
        }
        catch (Exception ex)
        {
            AddLog("WARN", $"ドライブ {diskItem.DeviceId} スキップ: {ex.Message}");
        }
    }

    [RelayCommand]
    private async Task OpenDiskImageAsync()
    {
        var dlg = new OpenFileDialog
        {
            Title = "APFS ディスクイメージを開く",
            Filter = "APFS ディスクイメージ (*.img;*.raw;*.dmg;*.bin)|*.img;*.raw;*.dmg;*.bin|すべてのファイル (*.*)|*.*"
        };

        if (!string.IsNullOrEmpty(_settings.LastImageDirectory) && Directory.Exists(_settings.LastImageDirectory))
        {
            dlg.InitialDirectory = _settings.LastImageDirectory;
        }

        if (dlg.ShowDialog() != true)
        {
            return;
        }

        string path = dlg.FileName;
        _settings.LastImageDirectory = Path.GetDirectoryName(path) ?? string.Empty;
        StatusBarText = "ディスクイメージを読み込み中...";
        AddLog("INFO", $"ディスクイメージを開いています: {path}");

        var added = new List<VolumeCardItem>();
        string? errorMsg = null;

        await Task.Run(() =>
        {
            try
            {
                List<ApfsPartitionInfo> parts;
                using (var probe = new FileDiskDevice(path))
                {
                    parts = PartitionScanner.ScanPartitions(probe);
                }

                foreach (var part in parts)
                {
                    var dev = new FileDiskDevice(path);
                    var container = new ApfsContainer(dev, part.StartOffset);

                    if (!container.Initialize())
                    {
                        container.Dispose();
                        continue;
                    }

                    _ownedContainers.Add(container);

                    foreach (var vol in container.Volumes)
                    {
                        added.Add(VolumeCardItem.Create(container, vol, part, path, Path.GetFileName(path)));
                    }
                }
            }
            catch (Exception ex)
            {
                errorMsg = ex.Message;
            }
        });

        if (errorMsg != null)
        {
            AddLog("ERROR", errorMsg);
            StatusBarText = "イメージ読み込みエラー";
            MessageBox.Show(errorMsg, "イメージ読み込みエラー", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (added.Count == 0)
        {
            StatusBarText = "APFS コンテナ未検出";
            MessageBox.Show("指定されたファイル内に有効な APFS コンテナが見つかりませんでした。", "情報", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        foreach (var item in added)
        {
            Volumes.Add(item);
        }

        SelectedVolume = added[0];
        StatusBarText = $"イメージから {added.Count} ボリュームを読み込みました";
        AddLog("INFO", $"イメージ読み込み完了: {added.Count} ボリューム");
    }

    [RelayCommand]
    private async Task MountSelectedAsync()
    {
        if (IsMountBusy)
        {
            return;
        }

        if (SelectedVolume == null)
        {
            MessageBox.Show("マウントする APFS ボリュームを選択してください。", "情報", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (SelectedVolume.IsMounted)
        {
            MessageBox.Show($"既に {SelectedVolume.MountedDriveText} にマウントされています。", "情報", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (SelectedVolume.IsEncrypted)
        {
            MessageBox.Show("このボリュームは FileVault 等で暗号化されているためマウントできません。", "暗号化ボリューム", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        IsMountBusy = true;

        try
        {
            RefreshDriverStatus();
            if (!IsDokanReady)
            {
                await InstallDokanDriverAsync();
                if (!IsDokanReady)
                {
                    return;
                }
            }

            VolumeCardItem targetVol = SelectedVolume;
            char driveLetter = SelectedDriveLetter;
            MountMode mode = SelectedMountMode;

            StatusBarText = $"{driveLetter}:\\ へマウント中...";
            var result = await _mountManager.MountAsync(targetVol.Volume, driveLetter, mode);

            if (!result.Success)
            {
                StatusBarText = "マウント失敗";
                MessageBox.Show(result.Message, "マウントエラー", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            targetVol.IsMounted = true;
            targetVol.MountedDriveLetter = driveLetter;
            targetVol.MountedDriveText = $"{driveLetter}:\\";

            _settings.PreferredDriveLetter = driveLetter.ToString();
            _settings.DefaultMountMode = mode;
            AppSettingsService.Save(_settings);

            StatusBarText = $"マウント中: {targetVol.VolumeName} ({driveLetter}:\\ - {mode})";
            await RefreshDriveLettersAsync();
        }
        finally
        {
            IsMountBusy = false;
        }
    }

    [RelayCommand]
    private async Task UnmountSelectedAsync()
    {
        if (IsMountBusy || SelectedVolume == null || !SelectedVolume.IsMounted)
        {
            return;
        }

        IsMountBusy = true;
        VolumeCardItem targetVol = SelectedVolume;
        char letter = targetVol.MountedDriveLetter;

        try
        {
            StatusBarText = $"{letter}:\\ をアンマウント中...";
            var result = await _mountManager.UnmountAsync(letter);

            targetVol.IsMounted = false;
            targetVol.MountedDriveText = string.Empty;
            targetVol.MountedDriveLetter = '\0';

            StatusBarText = result.Success ? "安全にアンマウントしました" : "アンマウント完了待ちタイムアウト";
            await RefreshDriveLettersAsync();

            if (!result.Success)
            {
                MessageBox.Show(result.Message, "アンマウント警告", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        finally
        {
            IsMountBusy = false;
        }
    }

    [RelayCommand]
    private void OpenInExplorer()
    {
        if (SelectedVolume == null || !SelectedVolume.IsMounted)
        {
            return;
        }

        if (Directory.Exists(SelectedVolume.MountedDriveText))
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = SelectedVolume.MountedDriveText,
                UseShellExecute = true
            });
        }
    }

    [RelayCommand]
    private void OpenOverlayFolder()
    {
        if (SelectedVolume == null)
        {
            return;
        }

        var store = new WriteOverlayStore(SelectedVolume.Volume.VolumeUuid);
        Process.Start(new ProcessStartInfo
        {
            FileName = "explorer.exe",
            Arguments = store.OverlayRootPath,
            UseShellExecute = true
        });
    }

    [RelayCommand]
    private void ResetOverlayChanges()
    {
        if (SelectedVolume == null)
        {
            return;
        }

        var confirm = MessageBox.Show(
            $"ボリューム「{SelectedVolume.VolumeName}」のローカル仮想書き込みオーバーレイ差分をすべて削除しますか？\n（物理 APFS ドライブのデータには影響しません）",
            "オーバーレイ初期化確認",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (confirm != MessageBoxResult.Yes)
        {
            return;
        }

        var store = new WriteOverlayStore(SelectedVolume.Volume.VolumeUuid);
        store.ResetAll();
        AddLog("INFO", $"ボリューム '{SelectedVolume.VolumeName}' のオーバーレイ差分を初期化しました。");
        StatusBarText = "オーバーレイ差分を初期化しました";
        _ = LoadCurrentDirectoryAsync();
    }

    [RelayCommand]
    private Task RefreshBrowserAsync() => LoadCurrentDirectoryAsync();

    [RelayCommand]
    private void NavigateRoot()
    {
        if (CurrentBrowserPath == "/")
        {
            return;
        }

        _navBackStack.Push(CurrentBrowserPath);
        CurrentBrowserPath = "/";
        _ = LoadCurrentDirectoryAsync();
    }

    [RelayCommand]
    private void NavigateUp()
    {
        if (CurrentBrowserPath == "/")
        {
            return;
        }

        _navBackStack.Push(CurrentBrowserPath);
        string trimmed = CurrentBrowserPath.TrimEnd('/');
        int slash = trimmed.LastIndexOf('/');
        CurrentBrowserPath = slash <= 0 ? "/" : trimmed.Substring(0, slash);
        _ = LoadCurrentDirectoryAsync();
    }

    [RelayCommand]
    private void NavigateBack()
    {
        if (_navBackStack.Count == 0)
        {
            return;
        }

        CurrentBrowserPath = _navBackStack.Pop();
        _ = LoadCurrentDirectoryAsync();
    }

    [RelayCommand]
    private void OpenBrowserItem(BrowserEntryItem? item)
    {
        if (item == null || SelectedVolume == null || item.ItemType != ApfsItemType.Directory)
        {
            return;
        }

        _navBackStack.Push(CurrentBrowserPath);
        CurrentBrowserPath = CurrentBrowserPath == "/"
            ? "/" + item.Name
            : CurrentBrowserPath + "/" + item.Name;

        _ = LoadCurrentDirectoryAsync();
    }

    [RelayCommand]
    private async Task ExportEntryAsync(BrowserEntryItem? item)
    {
        if (item == null || SelectedVolume == null || IsBusyExporting)
        {
            return;
        }

        if (item.ItemType == ApfsItemType.Directory)
        {
            await ExportFolderEntryAsync(item);
            return;
        }

        await ExportFileEntryAsync(item);
    }

    [RelayCommand]
    private void CancelExport()
    {
        _exportCts?.Cancel();
    }

    [RelayCommand]
    private void HideToTray() => HideToTrayRequested?.Invoke();

    public async Task UnmountAllDrivesAsync()
    {
        if (IsMountBusy)
        {
            return;
        }

        IsMountBusy = true;

        try
        {
            StatusBarText = "全ドライブをアンマウント中...";
            await _mountManager.UnmountAllAsync();

            foreach (var vol in Volumes)
            {
                vol.IsMounted = false;
                vol.MountedDriveText = string.Empty;
                vol.MountedDriveLetter = '\0';
            }

            StatusBarText = "全ドライブを安全にアンマウントしました";
            await RefreshDriveLettersAsync();
        }
        finally
        {
            IsMountBusy = false;
        }
    }

    [RelayCommand]
    private void ClearLogs() => Logs.Clear();

    private async Task ExportFileEntryAsync(BrowserEntryItem item)
    {
        var saveDlg = new SaveFileDialog
        {
            Title = "APFS ファイルを保存",
            FileName = item.Name
        };

        if (saveDlg.ShowDialog() != true)
        {
            return;
        }

        if (!string.IsNullOrEmpty(item.LocalOverlayPath) && File.Exists(item.LocalOverlayPath))
        {
            File.Copy(item.LocalOverlayPath, saveDlg.FileName, true);
            AddLog("INFO", $"差分ファイルを抽出しました: {saveDlg.FileName}");
            StatusBarText = "ファイル抽出完了";
            MessageBox.Show("ファイルの抽出が完了しました！", "完了", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        ApfsInode? inode = SelectedVolume!.Volume.GetInode(item.InodeId);
        if (inode == null)
        {
            MessageBox.Show("対象ファイルの Inode を取得できませんでした。", "エラー", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        await RunExportTaskAsync(async (progress, ct) =>
        {
            await ApfsExporter.ExportFileAsync(SelectedVolume.Volume, inode, saveDlg.FileName, progress, ct);
            AddLog("INFO", $"ファイル抽出完了: {saveDlg.FileName}");
        });
    }

    private async Task ExportFolderEntryAsync(BrowserEntryItem item)
    {
        var folderDlg = new OpenFolderDialog
        {
            Title = $"フォルダ「{item.Name}」の保存先を選択"
        };

        if (folderDlg.ShowDialog() != true)
        {
            return;
        }

        string destDir = Path.Combine(folderDlg.FolderName, item.Name);

        if (item.InodeId == 0 && !string.IsNullOrEmpty(item.LocalOverlayPath) && Directory.Exists(item.LocalOverlayPath))
        {
            CopyLocalFolderRecursive(item.LocalOverlayPath, destDir);
            AddLog("INFO", $"差分フォルダを抽出しました: {destDir}");
            StatusBarText = "フォルダ抽出完了";
            MessageBox.Show("フォルダの抽出が完了しました！", "完了", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        await RunExportTaskAsync(async (progress, ct) =>
        {
            int count = await ApfsExporter.ExportDirectoryAsync(SelectedVolume!.Volume, item.InodeId, destDir, progress, ct);
            AddLog("INFO", $"フォルダ抽出完了: {destDir} ({count:N0} ファイル)");
        });
    }

    private async Task RunExportTaskAsync(Func<IProgress<ExportProgress>, CancellationToken, Task> action)
    {
        IsBusyExporting = true;
        ExportProgressPercent = 0;
        ExportStatusText = "抽出準備中...";
        _exportCts = new CancellationTokenSource();

        var progress = new Progress<ExportProgress>(p =>
        {
            ExportProgressPercent = p.TotalBytes > 0 ? Math.Clamp((double)p.BytesCopied * 100.0 / p.TotalBytes, 0, 100) : 100;
            ExportStatusText = $"抽出中: {p.CurrentItem} ({ByteSizeConverter.FormatBytes((ulong)Math.Max(0, p.BytesCopied))})";
        });

        try
        {
            await action(progress, _exportCts.Token);
            StatusBarText = "抽出が完了しました";
            MessageBox.Show("ファイルの抽出が完了しました！", "完了", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (OperationCanceledException)
        {
            AddLog("WARN", "ファイル抽出がキャンセルされました。");
            StatusBarText = "抽出キャンセル";
        }
        catch (Exception ex)
        {
            AddLog("ERROR", $"抽出エラー: {ex.Message}");
            StatusBarText = "抽出エラー";
            MessageBox.Show($"抽出中にエラーが発生しました:\n{ex.Message}", "エラー", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            IsBusyExporting = false;
            ExportStatusText = string.Empty;
            _exportCts.Dispose();
            _exportCts = null;
        }
    }

    private async Task LoadCurrentDirectoryAsync()
    {
        int myVersion = Interlocked.Increment(ref _dirLoadVersion);
        _allCurrentEntries.Clear();
        BrowserItems.Clear();

        VolumeCardItem? selected = SelectedVolume;
        string targetPath = CurrentBrowserPath;

        if (selected == null || selected.IsEncrypted)
        {
            return;
        }

        ApfsVolume volume = selected.Volume;

        List<BrowserEntryItem> loaded = await Task.Run(() =>
        {
            var items = new List<BrowserEntryItem>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var overlay = new WriteOverlayStore(volume.VolumeUuid);
            string winDir = WriteOverlayStore.NormalizePath(targetPath);

            // 1. オーバーレイ上で作成・更新されたフォルダ／ファイルを先に追加
            foreach (var ovEntry in overlay.GetOverlayChildren(winDir))
            {
                if (Volatile.Read(ref _dirLoadVersion) != myVersion)
                {
                    return items;
                }

                if (!seen.Add(ovEntry.Name))
                {
                    continue;
                }

                bool isDir = ovEntry is DirectoryInfo;
                items.Add(new BrowserEntryItem
                {
                    InodeId = 0,
                    Name = ovEntry.Name,
                    ItemType = isDir ? ApfsItemType.Directory : ApfsItemType.File,
                    SizeBytes = ovEntry is FileInfo fi ? (ulong)fi.Length : 0,
                    ModifiedTime = ovEntry.LastWriteTime,
                    IsHidden = ovEntry.Name.StartsWith('.') || (ovEntry.Attributes & FileAttributes.Hidden) != 0,
                    IsOverlayItem = true,
                    LocalOverlayPath = ovEntry.FullName
                });
            }

            // 2. ベース APFS ボリュームのエントリをマージ（削除済みパスは除外）
            ApfsInode? dirInode = volume.FindInodeByPath(targetPath);
            if (dirInode != null && dirInode.IsDirectory)
            {
                var entries = volume.ListDirectory(dirInode.InodeId);

                foreach (var entry in entries)
                {
                    if (Volatile.Read(ref _dirLoadVersion) != myVersion)
                    {
                        return items;
                    }

                    string childWinPath = winDir == "\\" ? "\\" + entry.Name : winDir + "\\" + entry.Name;
                    if (overlay.IsDeleted(childWinPath) || !seen.Add(entry.Name))
                    {
                        continue;
                    }

                    ApfsInode? childInode = volume.GetInode(entry.InodeId);
                    items.Add(new BrowserEntryItem
                    {
                        InodeId = entry.InodeId,
                        Name = entry.Name,
                        ItemType = entry.ItemType,
                        SizeBytes = childInode?.Size ?? 0,
                        ModifiedTime = childInode?.ModifiedTime ?? entry.ModifiedTime,
                        IsHidden = entry.IsHidden || childInode?.IsHidden == true,
                        IsCompressed = childInode?.IsCompressed == true
                    });
                }
            }

            items.Sort((a, b) =>
            {
                bool aDir = a.ItemType == ApfsItemType.Directory;
                bool bDir = b.ItemType == ApfsItemType.Directory;
                return aDir != bDir ? (aDir ? -1 : 1) : StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name);
            });

            return items;
        });

        if (Volatile.Read(ref _dirLoadVersion) != myVersion)
        {
            return;
        }

        _allCurrentEntries.Clear();
        _allCurrentEntries.AddRange(loaded);
        ApplyBrowserFilter();
    }

    private void ApplyBrowserFilter()
    {
        BrowserItems.Clear();
        string query = SearchKeyword.Trim();

        foreach (var item in _allCurrentEntries)
        {
            if (!ShowHiddenFiles && item.IsHidden)
            {
                continue;
            }

            if (!string.IsNullOrEmpty(query) && !item.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            BrowserItems.Add(item);
        }
    }

    private void UpdateDiagnostics(VolumeCardItem? item)
    {
        DiagnosticItems.Clear();

        if (item == null)
        {
            return;
        }

        var c = item.Container;
        var v = item.Volume;

        DiagnosticItems.Add(new("コンテナ (NXSB)", "整合性ステータス", c.Health.ToString()));
        DiagnosticItems.Add(new("コンテナ (NXSB)", "コンテナ UUID", c.ContainerUuid.ToString()));
        DiagnosticItems.Add(new("コンテナ (NXSB)", "ブロックサイズ", $"{c.BlockSize:N0} Bytes"));
        DiagnosticItems.Add(new("コンテナ (NXSB)", "アクティブ XID / Block", $"XID={c.ActiveXid} (Block #{c.ActiveSuperblockBlock})"));
        DiagnosticItems.Add(new("コンテナ (NXSB)", "総ブロック / 空きブロック", $"{c.TotalBlocks:N0} / {c.FreeBlocks:N0}"));
        DiagnosticItems.Add(new("コンテナ (NXSB)", "Spaceman 物理ブロック", $"OID={c.SpacemanEphemeralOid} -> Block #{c.SpacemanPhysBlock}"));
        DiagnosticItems.Add(new("コンテナ (NXSB)", "Container OMAP ブロック", $"Block #{c.ContainerOmapPhysBlock}"));
        DiagnosticItems.Add(new("ボリューム (APSB)", "ボリューム名", v.VolumeName));
        DiagnosticItems.Add(new("ボリューム (APSB)", "ボリューム UUID", v.VolumeUuid.ToString()));
        DiagnosticItems.Add(new("ボリューム (APSB)", "ロール / 大文字小文字", $"{v.RoleDisplayName} / {(v.IsCaseInsensitive ? "区別なし" : "区別あり")}"));
        DiagnosticItems.Add(new("ボリューム (APSB)", "暗号化状態", v.IsEncrypted ? "暗号化 (ロック中)" : "非暗号化 (読み取り可能)"));
        DiagnosticItems.Add(new("ボリューム (APSB)", "APSB Fletcher-64 検証", v.IsChecksumValid ? "正常 (一致)" : "警告 (不一致)"));
        DiagnosticItems.Add(new("ボリューム (APSB)", "ファイル / フォルダ数", $"{v.NumFiles:N0} / {v.NumDirectories:N0}"));
        DiagnosticItems.Add(new("ボリューム (APSB)", "Volume OMAP / RootTree", $"OMAP=#{v.OmapPhysBlock}, RootVirt={v.RootTreeVirtOid} -> Phys=#{v.RootTreePhysBlock}"));
        DiagnosticItems.Add(new("パーティション", "デバイスパス / 開始位置", $"{item.DevicePath} (Offset: {item.Partition.StartOffset:N0})"));
    }

    private void RefreshDriveLetters()
    {
        var letters = ApfsMountManager.GetAvailableDriveLetters();
        ApplyDriveLetters(letters);
    }

    private async Task RefreshDriveLettersAsync()
    {
        var letters = await Task.Run(ApfsMountManager.GetAvailableDriveLetters);
        ApplyDriveLetters(letters);
    }

    private void ApplyDriveLetters(List<char> letters)
    {
        AvailableDriveLetters.Clear();

        foreach (char c in letters)
        {
            AvailableDriveLetters.Add(c);
        }

        if (AvailableDriveLetters.Count > 0 && !AvailableDriveLetters.Contains(SelectedDriveLetter))
        {
            SelectedDriveLetter = AvailableDriveLetters[0];
        }
    }

    private void ClearVolumesAndContainers()
    {
        SelectedVolume = null;
        Volumes.Clear();

        foreach (var container in _ownedContainers)
        {
            container.Dispose();
        }

        _ownedContainers.Clear();
    }

    private void AddLog(string level, string message)
    {
        var disp = Application.Current?.Dispatcher;
        if (disp == null || disp.HasShutdownStarted || disp.HasShutdownFinished)
        {
            return;
        }

        string timestamp = DateTime.Now.ToString("HH:mm:ss");

        // 非同期 BeginInvoke を使うことで Dokan コールバックスレッドを絶対にブロックしない
        _ = disp.BeginInvoke(DispatcherPriority.Background, () =>
        {
            Logs.Insert(0, new LogEntryItem(timestamp, level, message));
            if (Logs.Count > 300)
            {
                Logs.RemoveAt(Logs.Count - 1);
            }
        });
    }

    private static void CopyLocalFolderRecursive(string srcDir, string dstDir)
    {
        Directory.CreateDirectory(dstDir);

        foreach (string file in Directory.GetFiles(srcDir))
        {
            File.Copy(file, Path.Combine(dstDir, Path.GetFileName(file)), true);
        }

        foreach (string sub in Directory.GetDirectories(srcDir))
        {
            CopyLocalFolderRecursive(sub, Path.Combine(dstDir, Path.GetFileName(sub)));
        }
    }

    public async Task ShutdownAsync()
    {
        _exportCts?.Cancel();
        AppSettingsService.Save(_settings);
        await _mountManager.UnmountAllAsync();
        ClearVolumesAndContainers();
        DokanHost.Shutdown();
    }
}
