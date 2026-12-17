using System;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Security.Principal;
using System.Text;
using System.Threading.Tasks;
using KanoAyuApfsMount.Core.Enums;
using KanoAyuApfsMount.Core.IO;
using KanoAyuApfsMount.Core.Parser;
using KanoAyuApfsMount.Core.Vfs;

namespace KanoAyuApfsMount.Tests;

/// <summary>
/// Dokan 2.3 稼働環境での実機 APFS ドライブレターマウント実証テスト
/// （プライバシー保護のため <Letter>:\Org_Apps のみ検証し、画像フォルダには一切触れない）
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class DokanLiveMountTests
{
    private const string TargetDrivePath = @"\\.\PhysicalDrive1";

    private static bool IsElevatedAdmin()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    [Fact]
    public async Task LiveMount_ReadOnlyDriveLetter_ReadsOrgAppsAndBlocksWrites()
    {
        if (!IsElevatedAdmin())
        {
            return;
        }

        var driverStatus = DokanRuntimeHelper.CheckStatus();
        if (!driverStatus.IsInstalled)
        {
            return;
        }

        PhysicalDiskDevice? probe = null;
        try
        {
            probe = new PhysicalDiskDevice(TargetDrivePath);
        }
        catch
        {
            return;
        }

        ApfsPartitionInfo? apfsPart;
        using (probe)
        {
            var parts = PartitionScanner.ScanPartitions(probe);
            apfsPart = parts.FirstOrDefault();
        }

        if (apfsPart == null)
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

            // 読み取り専用保護のため書き込みが拒否されること
            Assert.ThrowsAny<IOException>(() =>
            {
                File.WriteAllText(Path.Combine(orgAppsDir, "__should_fail.tmp"), "test");
            });
        }
        finally
        {
            bool unmounted = mountManager.Unmount(mountLetter, out string unmountMsg);
            Assert.True(unmounted, unmountMsg);
        }
    }
}
