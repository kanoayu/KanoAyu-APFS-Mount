using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using KanoAyuApfsMount.Core.Enums;
using KanoAyuApfsMount.Core.IO;
using KanoAyuApfsMount.Core.Parser;
using KanoAyuApfsMount.Core.Vfs;

namespace KanoAyuApfsMount.Tests;

/// <summary>
/// Dokan 2.3 稼働環境での実機 APFS ドライブレターマウント・アンマウント非デッドロック検証テスト
/// （プライバシー保護のため <Letter>:\Org_Apps のみ検証し、画像フォルダには一切触れない）
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class DokanLiveMountTests
{
    private const string TargetDrivePath = @"\\.\PhysicalDrive1";

    private static bool CanRunLiveHardwareTest(out ApfsPartitionInfo? partition)
    {
        partition = null;

        using var identity = WindowsIdentity.GetCurrent();
        if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
        {
            return false;
        }

        if (!DokanRuntimeHelper.CheckStatus().IsInstalled)
        {
            return false;
        }

        try
        {
            using var probe = new PhysicalDiskDevice(TargetDrivePath);
            partition = PartitionScanner.ScanPartitions(probe).FirstOrDefault();
            return partition != null;
        }
        catch
        {
            return false;
        }
    }

    [Fact]
    public async Task LiveMount_ReadOnlyDriveLetter_ReadsOrgAppsAndBlocksWrites()
    {
        if (!CanRunLiveHardwareTest(out ApfsPartitionInfo? apfsPart) || apfsPart == null)
        {
            return;
        }

        var letters = ApfsMountManager.GetAvailableDriveLetters();
        Assert.NotEmpty(letters);
        char mountLetter = letters[0];

        using var disk = new PhysicalDiskDevice(TargetDrivePath);
        using var container = new ApfsContainer(disk, apfsPart.StartOffset);
        Assert.True(container.Initialize());

        ApfsVolume volume = container.Volumes[0];
        using var mountManager = new ApfsMountManager();

        MountResult mountResult = await mountManager.MountAsync(volume, mountLetter, MountMode.ReadOnly);
        Assert.True(mountResult.Success, mountResult.Message);

        try
        {
            string orgAppsDir = $@"{mountLetter}:\Org_Apps";
            Assert.True(Directory.Exists(orgAppsDir));

            string[] subDirs = Directory.GetDirectories(orgAppsDir);
            Assert.Contains(subDirs, d => Path.GetFileName(d) == "MacMedic");
            Assert.Contains(subDirs, d => Path.GetFileName(d) == "KanoAyuOffice_Mac");

            string dsStorePath = Path.Combine(orgAppsDir, ".DS_Store");
            Assert.True(File.Exists(dsStorePath));

            byte[] bytes = File.ReadAllBytes(dsStorePath);
            Assert.Equal(10244, bytes.Length);
            Assert.Equal("Bud1", Encoding.ASCII.GetString(bytes, 4, 4));

            Assert.ThrowsAny<IOException>(() =>
            {
                File.WriteAllText(Path.Combine(orgAppsDir, "__should_fail.tmp"), "test");
            });
        }
        finally
        {
            UnmountResult unmountResult = await mountManager.UnmountAsync(mountLetter);
            Assert.True(unmountResult.Success, unmountResult.Message);
        }
    }

    [Fact]
    public void LiveMount_StaUiThreadWithLogPump_NeverDeadlocksOnMountAndUnmount()
    {
        if (!CanRunLiveHardwareTest(out ApfsPartitionInfo? apfsPart) || apfsPart == null)
        {
            return;
        }

        Exception? threadError = null;
        int loggedCount = 0;
        using var doneSignal = new ManualResetEventSlim(false);

        var staThread = new Thread(() =>
        {
            var uiCtx = new QueuedStaSyncContext();
            SynchronizationContext.SetSynchronizationContext(uiCtx);

            Task runner = RunUiFlowAsync(apfsPart, uiCtx, () => Interlocked.Increment(ref loggedCount));
            runner.ContinueWith(t =>
            {
                threadError = t.Exception?.GetBaseException();
                uiCtx.Complete();
            }, TaskScheduler.Default);

            uiCtx.RunPump();
            doneSignal.Set();
        });

        staThread.SetApartmentState(ApartmentState.STA);
        staThread.IsBackground = true;
        staThread.Start();

        bool finishedInTime = doneSignal.Wait(TimeSpan.FromSeconds(15));
        Assert.True(finishedInTime, "STA UI スレッド上のマウント／アンマウントがタイムアウト（デッドロックの疑い）しました。");
        Assert.Null(threadError);
        Assert.True(loggedCount > 0);
    }

    [Fact]
    public async Task LiveMount_ReadWriteOverlay_ReadingDoesNotTriggerEagerCopy()
    {
        if (!CanRunLiveHardwareTest(out ApfsPartitionInfo? apfsPart) || apfsPart == null)
        {
            return;
        }

        var letters = ApfsMountManager.GetAvailableDriveLetters();
        Assert.NotEmpty(letters);
        char mountLetter = letters[0];

        using var disk = new PhysicalDiskDevice(TargetDrivePath);
        using var container = new ApfsContainer(disk, apfsPart.StartOffset);
        Assert.True(container.Initialize());

        ApfsVolume volume = container.Volumes[0];
        using var mountManager = new ApfsMountManager();

        MountResult mountResult = await mountManager.MountAsync(volume, mountLetter, MountMode.ReadWriteOverlay);
        Assert.True(mountResult.Success, mountResult.Message);
        Assert.NotNull(mountResult.Session?.OverlayStore);

        try
        {
            mountResult.Session!.OverlayStore!.ResetAll();
            Assert.Equal(0, mountResult.Session.OverlayStore.GetChangeCount());

            string dsStorePath = $@"{mountLetter}:\Org_Apps\.DS_Store";
            byte[] bytes = File.ReadAllBytes(dsStorePath);
            Assert.Equal(10244, bytes.Length);

            // 読み取り専用アクセスではオーバーレイへの不要なファイルコピーが発生しないこと
            Assert.Equal(0, mountResult.Session.OverlayStore.GetChangeCount());
        }
        finally
        {
            UnmountResult unmountResult = await mountManager.UnmountAsync(mountLetter);
            Assert.True(unmountResult.Success, unmountResult.Message);
        }
    }

    [Fact]
    public async Task LiveMount_ReadWriteOverlay_ExplorerFolderCreateRenameAndNestedWriteWorks()
    {
        if (!CanRunLiveHardwareTest(out ApfsPartitionInfo? apfsPart) || apfsPart == null)
        {
            return;
        }

        var letters = ApfsMountManager.GetAvailableDriveLetters();
        Assert.NotEmpty(letters);
        char mountLetter = letters[0];

        using var disk = new PhysicalDiskDevice(TargetDrivePath);
        using var container = new ApfsContainer(disk, apfsPart.StartOffset);
        Assert.True(container.Initialize());

        ApfsVolume volume = container.Volumes[0];
        using var mountManager = new ApfsMountManager();

        MountResult mountResult = await mountManager.MountAsync(volume, mountLetter, MountMode.ReadWriteOverlay);
        Assert.True(mountResult.Success, mountResult.Message);
        var overlay = mountResult.Session!.OverlayStore!;

        try
        {
            overlay.ResetAll();

            // 1. 非昇格 Explorer でも書き込めるよう Everyone (WorldSid) に FullControl DACL が付いていること
            var rootSec = new DirectoryInfo($@"{mountLetter}:\").GetAccessControl();
            var rules = rootSec.GetAccessRules(true, true, typeof(SecurityIdentifier));
            var worldSid = new SecurityIdentifier(WellKnownSidType.WorldSid, null);
            bool hasWorldWrite = rules.Cast<FileSystemAccessRule>().Any(r =>
                r.IdentityReference == worldSid &&
                r.AccessControlType == AccessControlType.Allow &&
                (r.FileSystemRights & FileSystemRights.FullControl) == FileSystemRights.FullControl);
            Assert.True(hasWorldWrite, "Everyone (WorldSid) への FullControl DACL が付与されていません。");

            // 2. エクスプローラーと同じ順序: 存在確認(false) -> 新規フォルダ作成 -> リネーム -> ネスト作成＆ファイル書込
            string createdDir = $@"{mountLetter}:\__OverlayTest_New";
            string renamedDir = $@"{mountLetter}:\__OverlayTest_Renamed";
            Assert.False(Directory.Exists(createdDir));

            Directory.CreateDirectory(createdDir);
            Assert.True(Directory.Exists(createdDir));
            Assert.Contains(Directory.GetDirectories($@"{mountLetter}:\"), d => Path.GetFileName(d) == "__OverlayTest_New");
            Assert.True(overlay.HasOverlayDirectory(@"\__OverlayTest_New", out _));

            Directory.Move(createdDir, renamedDir);
            Assert.False(Directory.Exists(createdDir));
            Assert.True(Directory.Exists(renamedDir));

            string nestedDir = Path.Combine(renamedDir, "SubFolder");
            Directory.CreateDirectory(nestedDir);
            string nestedFile = Path.Combine(nestedDir, "memo.txt");
            File.WriteAllText(nestedFile, "Hiyorin Overlay Write OK!", Encoding.UTF8);

            Assert.True(File.Exists(nestedFile));
            Assert.Equal("Hiyorin Overlay Write OK!", File.ReadAllText(nestedFile, Encoding.UTF8));

            // 3. 削除後に不要なトームストーンが残らずクリーンに消えること
            Directory.Delete(renamedDir, true);
            Assert.False(Directory.Exists(renamedDir));
        }
        finally
        {
            overlay.ResetAll();
            UnmountResult unmountResult = await mountManager.UnmountAsync(mountLetter);
            Assert.True(unmountResult.Success, unmountResult.Message);
        }
    }

    private static async Task RunUiFlowAsync(
        ApfsPartitionInfo apfsPart,
        QueuedStaSyncContext uiCtx,
        Action onLogDelivered)
    {
        var letters = ApfsMountManager.GetAvailableDriveLetters();
        Assert.NotEmpty(letters);
        char mountLetter = letters[0];

        using var disk = new PhysicalDiskDevice(TargetDrivePath);
        using var container = new ApfsContainer(disk, apfsPart.StartOffset);
        Assert.True(container.Initialize());

        using var mountManager = new ApfsMountManager();
        mountManager.LogMessage += (_, _) => uiCtx.Post(_ => onLogDelivered(), null);

        MountResult mountRes = await mountManager.MountAsync(container.Volumes[0], mountLetter, MountMode.ReadOnly);
        Assert.True(mountRes.Success, mountRes.Message);

        string orgApps = $@"{mountLetter}:\Org_Apps";
        Assert.True(Directory.Exists(orgApps));

        UnmountResult unmountRes = await mountManager.UnmountAsync(mountLetter);
        Assert.True(unmountRes.Success, unmountRes.Message);
    }

    private sealed class QueuedStaSyncContext : SynchronizationContext
    {
        private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> _queue = new();

        public override void Post(SendOrPostCallback d, object? state)
        {
            if (!_queue.IsAddingCompleted)
            {
                _queue.Add((d, state));
            }
        }

        public void RunPump()
        {
            foreach (var (cb, st) in _queue.GetConsumingEnumerable())
            {
                cb(st);
            }
        }

        public void Complete() => _queue.CompleteAdding();
    }
}
