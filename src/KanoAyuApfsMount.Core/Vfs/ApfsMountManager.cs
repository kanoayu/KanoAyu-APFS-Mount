using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using DokanNet;
using DokanNet.Logging;
using KanoAyuApfsMount.Core.Enums;
using KanoAyuApfsMount.Core.Parser;
using KanoAyuApfsMount.Core.SafeGuard;

namespace KanoAyuApfsMount.Core.Vfs;

/// <summary>
/// マウントセッション情報
/// </summary>
public sealed class MountSession : IDisposable
{
    public string MountPoint { get; init; } = string.Empty; // 例: "Z:\"
    public ApfsContainer Container { get; init; } = null!;
    public ApfsVolume Volume { get; init; } = null!;
    public MountMode Mode { get; init; }
    public Task? MountTask { get; set; }
    public DokanInstance? DokanInstance { get; set; }
    public CancellationTokenSource CancelSource { get; init; } = new();

    public void Dispose()
    {
        CancelSource.Cancel();
        DokanInstance?.Dispose();
        CancelSource.Dispose();
        Container.Dispose();
    }
}

/// <summary>
/// APFSボリュームのマウント・アンマウント統合マネージャー
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class ApfsMountManager : IDisposable
{
    private Dokan? _dokan;
    private readonly Dictionary<string, MountSession> _activeSessions = [];
    private readonly object _syncLock = new();

    public event Action<string, string>? LogMessage;

    public ApfsMountManager()
    {
        TryInitDokan();
    }

    private bool TryInitDokan()
    {
        if (_dokan != null)
        {
            return true;
        }

        try
        {
            _dokan = new Dokan(new NullLogger());
            return true;
        }
        catch (Exception ex)
        {
            LogMessage?.Invoke("WARN", $"Dokanドライバ (dokan2.dll) の初期化をスキップしました: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// システムで利用可能な空きドライブレター一覧を取得
    /// </summary>
    public static List<char> GetAvailableDriveLetters()
    {
        var usedLetters = new HashSet<char>(
            DriveInfo.GetDrives()
                .Select(d => char.ToUpperInvariant(d.Name[0])));

        var available = new List<char>();
        for (char c = 'Z'; c >= 'D'; c--)
        {
            if (!usedLetters.Contains(c))
            {
                available.Add(c);
            }
        }

        return available;
    }

    /// <summary>
    /// Dokanドライバがインストールされているか確認
    /// </summary>
    public bool IsDokanInstalled()
    {
        try
        {
            if (_dokan == null && !TryInitDokan())
            {
                return false;
            }

            return _dokan != null && _dokan.Version > 0;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// APFSボリュームを指定ドライブレターにマウント
    /// </summary>
    public bool Mount(ApfsContainer container, ApfsVolume volume, char driveLetter, MountMode requestedMode, out string errorMessage)
    {
        errorMessage = string.Empty;

        if (!TryInitDokan() || _dokan == null)
        {
            errorMessage = "Dokan 2 ドライバがシステムに見つかりません。\nドライブマウントを利用するには Dokan 2 (https://github.com/dokan-dev/dokany/releases) をインストールしてください。\n（内蔵ファイルブラウザ機能はそのままご利用いただけます）";
            return false;
        }

        string mountPoint = $"{char.ToUpperInvariant(driveLetter)}:\\";

        lock (_syncLock)
        {
            if (_activeSessions.ContainsKey(mountPoint))
            {
                errorMessage = $"ドライブ {mountPoint} は既に使用されています。";
                return false;
            }

            // 安全性検証
            MountMode safeMode = ApfsSafetyGuard.DetermineSafeMode(container, volume, requestedMode);
            if (requestedMode == MountMode.ReadWriteSafe && safeMode == MountMode.ForcedReadOnly)
            {
                var (_, reason) = ApfsSafetyGuard.ValidateWriteSafety(container, volume);
                LogMessage?.Invoke("WARN", $"書き込み保護が有効になりました: {reason}");
            }

            var cowManager = new CoWBlockManager(
                new KanoAyuApfsMount.Core.IO.FileDiskDevice(Path.GetTempFileName(), false),
                0,
                container.BlockSize);

            var dokanOperations = new ApfsDokanOperations(volume, safeMode, cowManager);
            
            var session = new MountSession
            {
                MountPoint = mountPoint,
                Container = container,
                Volume = volume,
                Mode = safeMode
            };

            session.MountTask = Task.Run(() =>
            {
                try
                {
                    LogMessage?.Invoke("INFO", $"ドライブ {mountPoint} にマウントを開始します (モード: {safeMode})");
                    var builder = new DokanInstanceBuilder(_dokan);
                    var instance = builder.ConfigureOptions(opt =>
                    {
                        opt.Options = DokanOptions.RemovableDrive;
                        opt.MountPoint = mountPoint;
                    }).Build(dokanOperations);

                    session.DokanInstance = instance;
                }
                catch (Exception ex)
                {
                    LogMessage?.Invoke("ERROR", $"マウント処理中にエラーが発生しました: {ex.Message}");
                }
            }, session.CancelSource.Token);

            _activeSessions[mountPoint] = session;
            LogMessage?.Invoke("INFO", $"ドライブ {mountPoint} に正常にマウントされました。");
            return true;
        }
    }

    /// <summary>
    /// 指定ドライブレターを安全にアンマウント
    /// </summary>
    public bool Unmount(char driveLetter, out string errorMessage)
    {
        errorMessage = string.Empty;
        string mountPoint = $"{char.ToUpperInvariant(driveLetter)}:\\";

        lock (_syncLock)
        {
            if (!_activeSessions.TryGetValue(mountPoint, out var session))
            {
                errorMessage = $"ドライブ {mountPoint} はマウントされていません。";
                return false;
            }

            try
            {
                LogMessage?.Invoke("INFO", $"ドライブ {mountPoint} のアンマウントとフラッシュを実行中...");
                _dokan?.Unmount(mountPoint[0]);
                session.Dispose();
                _activeSessions.Remove(mountPoint);
                LogMessage?.Invoke("INFO", $"ドライブ {mountPoint} を安全にアンマウントしました。");
                return true;
            }
            catch (Exception ex)
            {
                errorMessage = ex.Message;
                LogMessage?.Invoke("ERROR", $"アンマウント中にエラーが発生しました: {ex.Message}");
                return false;
            }
        }
    }

    /// <summary>
    /// すべてのマウント中セッションを安全にアンマウント
    /// </summary>
    public void UnmountAll()
    {
        lock (_syncLock)
        {
            foreach (var kvp in _activeSessions.ToList())
            {
                try
                {
                    _dokan?.Unmount(kvp.Key[0]);
                    kvp.Value.Dispose();
                }
                catch
                {
                    // 無視して継続
                }
            }
            _activeSessions.Clear();
        }
    }

    public void Dispose()
    {
        UnmountAll();
        _dokan?.Dispose();
    }
}
