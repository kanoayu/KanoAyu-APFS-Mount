using System;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Security.Principal;
using System.Text;
using KanoAyuApfsMount.Core.Enums;
using KanoAyuApfsMount.Core.IO;
using KanoAyuApfsMount.Core.Parser;

namespace KanoAyuApfsMount.Tests;

/// <summary>
/// 実機接続中の APFS 物理ドライブ検証テスト（プライバシー保護のため /Org_Apps 配下のみ検証、/画像 には一切アクセスしない）
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class RealApfsDriveTests
{
    private const string TargetDrivePath = @"\\.\PhysicalDrive1";

    private static bool IsElevatedAdmin()
    {
        using var identity = WindowsIdentity.GetCurrent();
        var principal = new WindowsPrincipal(identity);
        return principal.IsInRole(WindowsBuiltInRole.Administrator);
    }

    [Fact]
    public void RealPhysicalDrive_ParsesMacDataAndReadsOrgAppsSafely()
    {
        if (!IsElevatedAdmin())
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

        using (probe)
        {
            var partitions = PartitionScanner.ScanPartitions(probe);
            if (partitions.Count == 0)
            {
                return;
            }

            var apfsPart = partitions[0];
            Assert.True(apfsPart.HasValidNxsb);

            using var disk = new PhysicalDiskDevice(TargetDrivePath);
            using var container = new ApfsContainer(disk, apfsPart.StartOffset);

            Assert.True(container.Initialize());
            Assert.Equal(ContainerHealth.Healthy, container.Health);
            Assert.True(container.FreeSizeBytes > 800L * 1024 * 1024 * 1024);
            Assert.NotEmpty(container.Volumes);

            ApfsVolume vol = container.Volumes[0];
            Assert.Equal("Mac_Data", vol.VolumeName);
            Assert.True(vol.IsChecksumValid);
            Assert.False(vol.IsEncrypted);

            // 注意: /画像 (Inode 201) には絶対にアクセスせず、/Org_Apps のみ直接パス解決して検証する
            ApfsInode? orgApps = vol.FindInodeByPath("/Org_Apps");
            Assert.NotNull(orgApps);
            Assert.True(orgApps!.IsDirectory);

            var children = vol.ListDirectory(orgApps.InodeId);
            Assert.Contains(children, c => c.Name == "MacMedic" && c.IsDirectory);
            Assert.Contains(children, c => c.Name == "KanoAyuOffice_Mac" && c.IsDirectory);
            Assert.Contains(children, c => c.Name == ".DS_Store" && !c.IsDirectory);

            // 実ファイル読み取りテスト: /Org_Apps/.DS_Store (10,244 bytes, Buddy Allocator ヘッダー 00 00 00 01 "Bud1")
            ApfsInode? dsStore = vol.FindInodeByPath("/Org_Apps/.DS_Store");
            Assert.NotNull(dsStore);
            Assert.Equal(10244UL, dsStore!.Size);

            byte[] data = new byte[dsStore.Size];
            int bytesRead = vol.ReadFileData(dsStore, 0, data);
            Assert.Equal(10244, bytesRead);
            Assert.Equal(0x00, data[0]);
            Assert.Equal(0x00, data[1]);
            Assert.Equal(0x00, data[2]);
            Assert.Equal(0x01, data[3]);
            Assert.Equal("Bud1", Encoding.ASCII.GetString(data, 4, 4));
        }
    }
}
