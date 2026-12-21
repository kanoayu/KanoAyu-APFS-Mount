using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using DokanNet;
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
        DokanInstance? inst = DokanInstance;
        DokanInstance = null;
        inst?.Dispose();
    }
}

/// <summary>
/// マウント結果モデル
/// </summary>
public sealed record MountResult(bool Success, string Message, MountSession? Session = null);

/// <summary>
/// アンマウント結果モデル
/// </summary>
public sealed record UnmountResult(bool Success, string Message);

/// <summary>
/// APFS ボリュームの Dokan 2 マウント・アンマウント管理
/// （UI スレッドを一切ブロックしないよう、重い処理はすべてスレッドプールで実行する）
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class ApfsMountManager : IDisposable
{
    private static readonly TimeSpan MountTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan UnmountTimeout = TimeSpan.FromSeconds(15);

    private readonly Dictionary<char, MountSession> _sessions = [];
    private readonly object _syncLock = new();

    public event Action<string, string>? LogMessage;

    public bool IsDriverReady()
    {
        return DokanRuntimeHelper.CheckStatus().IsInstalled && DokanHost.TryGet() != null;
    }

    public static List<char> GetAvailableDriveLetters()
    {
        var used = new HashSet<char>(
            Directory.GetLogicalDrives()
                .Where(d => !string.IsNullOrEmpty(d))
                .Select(d => char.ToUpperInvariant(d[0])));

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

        Dokan? dokan = DokanHost.TryGet();
        if (dokan == null || !DokanRuntimeHelper.CheckStatus().IsInstalled)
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

        // 以降はすべてスレッドプール上で実行し、UI スレッドへ戻らない
        return await Task.Run(() => MountCore(dokan, volume, upperLetter, mountPoint, mode, ct), ct)
            .ConfigureAwait(false);
    }

    private MountResult MountCore(
        Dokan dokan,
        ApfsVolume volume,
        char upperLetter,
        string mountPoint,
        MountMode mode,
        CancellationToken ct)
    {
        var overlay = mode == MountMode.ReadWriteOverlay
            ? new WriteOverlayStore(volume.VolumeUuid)
            : null;

        using var mountedSignal = new ManualResetEventSlim(false);
        var operations = new ApfsDokanOperations(
            volume,
            mode,
            overlay,
            RaiseLog,
            _ => mountedSignal.Set());

        DokanInstance? instance = null;

        try
        {
            DokanOptions dokanFlags = mode == MountMode.ReadOnly
                ? DokanOptions.WriteProtection
                : DokanOptions.FixedDrive;

            instance = new DokanInstanceBuilder(dokan)
                .ConfigureOptions(opt =>
                {
                    opt.Options = dokanFlags;
                    opt.MountPoint = mountPoint;
                    opt.SingleThread = false;
                })
                .Build(operations);

            if (!mountedSignal.Wait(MountTimeout, ct))
            {
                DisposeQuietly(instance);
                return new MountResult(false, $"ドライブ {mountPoint} のマウント完了待機がタイムアウトしました。");
            }

            if (!WaitForDriveVisible(mountPoint, ct))
            {
                DisposeQuietly(instance);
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

            RaiseLog("INFO", $"ドライブ {mountPoint} へ正常にマウントしました ({mode})。");
            return new MountResult(true, $"ドライブ {mountPoint} へ正常にマウントしました。", session);
        }
        catch (OperationCanceledException)
        {
            DisposeQuietly(instance);
            return new MountResult(false, "マウントがキャンセルされました。");
        }
        catch (Exception ex)
        {
            DisposeQuietly(instance);
            RaiseLog("ERROR", $"マウント失敗 ({mountPoint}): {ex.Message}");
            return new MountResult(false, $"マウントに失敗しました: {ex.Message}");
        }
    }

    private static bool WaitForDriveVisible(string mountPoint, CancellationToken ct)
    {
        for (int i = 0; i < 20; i++)
        {
            ct.ThrowIfCancellationRequested();

            if (Directory.Exists(mountPoint))
            {
                return true;
            }

            Thread.Sleep(100);
        }

        return false;
    }

    /// <summary>
    /// 指定ドライブをスレッドプール上で安全にアンマウントする（タイムアウト付き）
    /// </summary>
    public async Task<UnmountResult> UnmountAsync(char driveLetter)
    {
        char upperLetter = char.ToUpperInvariant(driveLetter);
        MountSession? session;

        lock (_syncLock)
        {
            if (!_sessions.TryGetValue(upperLetter, out session))
            {
                return new UnmountResult(false, $"ドライブ {upperLetter}:\\ はマウントされていません。");
            }

            _sessions.Remove(upperLetter);
        }

        bool ok = await Task.Run(() => UnmountCore(session)).ConfigureAwait(false);
        string message = ok
            ? $"ドライブ {session.MountPoint} を安全にアンマウントしました。"
            : $"ドライブ {session.MountPoint} のアンマウント完了待ちがタイムアウトしました（強制解除を要求済み）。";

        RaiseLog(ok ? "INFO" : "WARN", message);
        return new UnmountResult(ok, message);
    }

    /// <summary>
    /// すべてのマウントを非同期で安全に解除する（UI メッセージループを止めない終了処理用）
    /// </summary>
    public async Task UnmountAllAsync()
    {
        List<MountSession> snapshot;

        lock (_syncLock)
        {
            snapshot = _sessions.Values.ToList();
            _sessions.Clear();
        }

        if (snapshot.Count == 0)
        {
            return;
        }

        var tasks = snapshot.Select(s => Task.Run(() => UnmountCore(s))).ToArray();
        await Task.WhenAll(tasks).ConfigureAwait(false);
    }

    /// <summary>
    /// すべてのマウントを解除する（同期フォールバック用・タイムアウト付き）
    /// </summary>
    public void UnmountAll()
    {
        List<MountSession> snapshot;

        lock (_syncLock)
        {
            snapshot = _sessions.Values.ToList();
            _sessions.Clear();
        }

        if (snapshot.Count == 0)
        {
            return;
        }

        var tasks = snapshot.Select(s => Task.Run(() => UnmountCore(s))).ToArray();
        Task.WaitAll(tasks, TimeSpan.FromSeconds(12));
    }

    public bool TryGetSession(char driveLetter, out MountSession? session)
    {
        lock (_syncLock)
        {
            return _sessions.TryGetValue(char.ToUpperInvariant(driveLetter), out session);
        }
    }

    private static bool UnmountCore(MountSession session)
    {
        // 先にカーネルへマウントポイント削除を通知して待機中のハンドル解除を促す
        try
        {
            DokanHost.TryGet()?.RemoveMountPoint(session.MountPoint);
        }
        catch
        {
            // RemoveMountPoint 失敗時も Dispose で後処理を試みる
        }

        var disposeTask = Task.Run(session.Dispose);
        return disposeTask.Wait(TimeSpan.FromSeconds(10));
    }

    private static void DisposeQuietly(DokanInstance? instance)
    {
        try
        {
            instance?.Dispose();
        }
        catch
        {
            // 失敗時の後始末エラーは無視
        }
    }

    private void RaiseLog(string level, string message)
    {
        try
        {
            LogMessage?.Invoke(level, message);
        }
        catch
        {
            // ログ購読側の例外で Dokan スレッドを止めない
        }
    }

    public void Dispose()
    {
        UnmountAll();
    }
}
