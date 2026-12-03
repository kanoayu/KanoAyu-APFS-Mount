using System;
using System.IO;
using KanoAyuApfsMount.Core.IO;
using KanoAyuApfsMount.Core.Parser;
using Xunit;
using Xunit.Abstractions;

namespace KanoAyuApfsMount.Tests;

public class DriveInspectionTests
{
    private readonly ITestOutputHelper _output;

    public DriveInspectionTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public void InspectPhysicalDrives()
    {
        _output.WriteLine("=== 物理ドライブ一覧の取得 ===");
        var disks = DriveEnumerator.GetPhysicalDisks();
        _output.WriteLine($"検出された物理ドライブ数: {disks.Count}");

        foreach (var d in disks)
        {
            _output.WriteLine($"Device: {d.DeviceId}, Model: {d.Model}, Size: {d.FormattedSize}, Interface: {d.InterfaceType}");

            try
            {
                using var dev = new PhysicalDiskDevice(d.DeviceId, true);
                _output.WriteLine($"  PhysicalDiskDevice オープン成功! SectorSize={dev.SectorSize}, Length={dev.Length}");

                PartitionScanner.DiagnosticLog = msg => _output.WriteLine($"  [Diag] {msg}");
                var parts = PartitionScanner.ScanPartitions(dev);
                _output.WriteLine($"  スキャン完了: APFSパーティション検出数={parts.Count}");

                foreach (var p in parts)
                {
                    _output.WriteLine($"    -> PartIndex={p.PartitionIndex}, Name=\"{p.Name}\", Start={p.StartOffset}, Size={p.SizeInBytes / 1024 / 1024} MB, ValidNXSB={p.IsValidApfsContainer}");

                    if (p.IsValidApfsContainer)
                    {
                        using var container = new ApfsContainer(new PhysicalDiskDevice(d.DeviceId, true), p.StartOffset);
                        bool initOk = container.Initialize();
                        _output.WriteLine($"       Container.Initialize(): {initOk}, Status: {container.Status}");
                        _output.WriteLine($"       Container BlockSize={container.BlockSize}, TotalBlocks={container.TotalBlocks}, VolumesCount={container.Volumes.Count}");

                        foreach (var v in container.Volumes)
                        {
                            _output.WriteLine($"         * Volume: \"{v.VolumeName}\", UUID={v.VolumeUuid}, Size={v.TotalSizeBytes / 1024 / 1024} MB, Free={v.FreeSizeBytes / 1024 / 1024} MB, Inodes={v.GetAllInodes().Count}");
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                _output.WriteLine($"  PhysicalDiskDevice エラー: {ex.Message}\n{ex.StackTrace}");
            }
        }
    }
}
