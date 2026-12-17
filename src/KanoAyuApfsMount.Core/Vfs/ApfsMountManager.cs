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
/// アクティブな APFS マウントセッション情報
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class MountSession : IDisposable
{
    public string MountPoint { get; init; } = string.Empty;

    public char DriveLetter { get; init; }

    public ApfsVolume Volume { get; init; } = null!;

    public MountMode Mode { get; init; }

    public WriteOverlayStore? OverlayStore { get; init; }

    public DokanInstance? DokanInstance { get; set; }

    public void Dispose()
    {
        DokanInstance?.Dispose();
        DokanInstance = null;
    }
}

/// <summary>
/// マウント結果モデル
/// </summary>
public sealed record MountResult(bool Success, string Message, MountSession? Session = null);

/// <summary>
/// APFS ボリュームの Dokan 2 マウント・アンマウントを確実に検証管理するマネージャー
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class ApfsMountManager : IDisposable
{
    private readonly Dictionary<char, MountSession> _sessions = [];
    private readonly object _syncLock = new();
    private Dokan? _dokan;

    public event Action<string, string>? LogMessage;

    public ApfsMountManager()
    {
        TryInitDokan();
    }

    public bool IsDriverReady()
    {
        var status = DokanRuntimeHelper.CheckStatus();
        if (!status.IsInstalled)
        {
            return false;
        }

        return TryInitDokan();
    }

    public static List<char> GetAvailableDriveLetters()
    {
        var used = new HashSet<char>(
            DriveInfo.GetDrives().Select(d => char.ToUpperInvariant(d.Name[0])));

        var available = new List<char>();
        for (char c = 'Z'; c >= 'D'; c--)
        {
            if (!used.Contains(c))
            {
                available.Add(c);
            }
        }

        return available;
    }

    /// <summary>
    /// 指定ドライブレターへマウントし、実際にエクスプローラー層で認識されるまで検証して返す
    /// </summary>
    public async Task<MountResult> MountAsync(
        ApfsVolume volume,
        char driveLetter,
        MountMode mode,
        CancellationToken ct = default)
    {
        if (volume.IsEncrypted)
        {
            return new MountResult(false, "暗号化 (FileVault) ボリュームは現在ロックされているためマウントできません。");
        }

        if (!IsDriverReady() || _dokan == null)
        {
            return new MountResult(
                false,
                $"Dokan 2 ドライバ (v{DokanRuntimeHelper.RecommendedVersion}) が見つかりません。上部のボタンからドライバを導入してください。");
        }

        char upperLetter = char.ToUpperInvariant(driveLetter);
        string mountPoint = $"{upperLetter}:\\";

        lock (_syncLock)
        {
            if (_sessions.ContainsKey(upperLetter))
            {
                return new MountResult(false, $"ドライブ {mountPoint} は既にマウント中です。");
            }
        }

        var overlay = mode == MountMode.ReadWriteOverlay
            ? new WriteOverlayStore(volume.VolumeUuid)
            : null;

        var mountedTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var operations = new ApfsDokanOperations(
            volume,
            mode,
            overlay,
            (lvl, msg) => LogMessage?.Invoke(lvl, msg),
            _ => mountedTcs.TrySetResult(true));

        try
        {
            DokanOptions dokanFlags = mode == MountMode.ReadOnly
                ? DokanOptions.WriteProtection
                : DokanOptions.FixedDrive;

            var builder = new DokanInstanceBuilder(_dokan);
            DokanInstance instance = await Task.Run(() =>
            {
                return builder.ConfigureOptions(opt =>
                {
                    opt.Options = dokanFlags;
                    opt.MountPoint = mountPoint;
                    opt.SingleThread = false;
                }).Build(operations);
            }, ct);

            // Mounted コールバック完了を最大 10 秒待機
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(10));

            Task completed = await Task.WhenAny(mountedTcs.Task, Task.Delay(Timeout.Infinite, timeoutCts.Token));
            if (completed != mountedTcs.Task)
            {
                instance.Dispose();
                return new MountResult(false, $"ドライブ {mountPoint} のマウント完了待機がタイムアウトしました。");
            }

            // Windows 側から実際にドライブが存在するか確認
            await Task.Delay(150, ct);
            if (!Directory.Exists(mountPoint))
            {
                instance.Dispose();
                return new MountResult(false, $"ドライブ {mountPoint} がシステムに認識されませんでした。");
            }

            var session = new MountSession
            {
                DriveLetter = upperLetter,
                MountPoint = mountPoint,
                Volume = volume,
                Mode = mode,
                OverlayStore = overlay,
                DokanInstance = instance
            };

            lock (_syncLock)
            {
                _sessions[upperLetter] = session;
            }

            return new MountResult(true, $"ドライブ {mountPoint} へ正常にマウントしました。", session);
        }
        catch (Exception ex)
        {
            LogMessage?.Invoke("ERROR", $"マウント失敗 ({mountPoint}): {ex.Message}");
            return new MountResult(false, $"マウントに失敗しました: {ex.Message}");
        }
    }

    public bool Unmount(char driveLetter, out string message)
    {
        char upperLetter = char.ToUpperInvariant(driveLetter);
        MountSession? session;

        lock (_syncLock)
        {
            if (!_sessions.TryGetValue(upperLetter, out session))
            {
                message = $"ドライブ {upperLetter}:\\ はマウントされていません。";
                return false;
            }

            _sessions.Remove(upperLetter);
        }

        try
        {
            _dokan?.RemoveMountPoint(session.MountPoint);
            session.Dispose();
            message = $"ドライブ {session.MountPoint} を安全にアンマウントしました。";
            LogMessage?.Invoke("INFO", message);
            return true;
        }
        catch (Exception ex)
        {
            message = $"アンマウント中にエラーが発生しました: {ex.Message}";
            LogMessage?.Invoke("ERROR", message);
            return false;
        }
    }

    public void UnmountAll()
    {
        List<MountSession> snapshot;

        lock (_syncLock)
        {
            snapshot = _sessions.Values.ToList();
            _sessions.Clear();
        }

        foreach (var session in snapshot)
        {
            try
            {
                _dokan?.RemoveMountPoint(session.MountPoint);
                session.Dispose();
            }
            catch
            {
                // 終了時は無視して継続
            }
        }
    }

    public bool TryGetSession(char driveLetter, out MountSession? session)
    {
        lock (_syncLock)
        {
            return _sessions.TryGetValue(char.ToUpperInvariant(driveLetter), out session);
        }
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
            return _dokan.Version >= 230;
        }
        catch
        {
            _dokan = null;
            return false;
        }
    }

    public void Dispose()
    {
        UnmountAll();
        _dokan?.Dispose();
        _dokan = null;
    }
}
