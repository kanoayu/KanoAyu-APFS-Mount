using System;
using System.Collections.Generic;
using System.Management;
using System.Runtime.Versioning;

namespace KanoAyuApfsMount.Core.IO;

/// <summary>
/// 検出された物理ドライブ情報
/// </summary>
public sealed class PhysicalDiskItem
{
    public int DeviceIndex { get; set; }
    public string DeviceId { get; set; } = string.Empty; // 例: \\.\PhysicalDrive1
    public string Model { get; set; } = string.Empty;
    public string InterfaceType { get; set; } = string.Empty; // USB, SCSI, NVMe 等
    public long SizeInBytes { get; set; }
    public string FormattedSize => $"{SizeInBytes / (1024.0 * 1024 * 1024):F2} GB";
    public bool IsRemovable { get; set; }
    public List<ApfsPartitionInfo> Partitions { get; set; } = [];

    public override string ToString()
    {
        return $"[{DeviceId}] {Model} ({FormattedSize}, {InterfaceType})";
    }
}

/// <summary>
/// システムに接続されている物理ディスクの列挙クラス
/// </summary>
[SupportedOSPlatform("windows")]
public static class DriveEnumerator
{
    /// <summary>
    /// 物理ディスクの一覧を取得
    /// </summary>
    public static List<PhysicalDiskItem> GetPhysicalDisks()
    {
        var disks = new List<PhysicalDiskItem>();

        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT * FROM Win32_DiskDrive");
            foreach (ManagementObject drive in searcher.Get())
            {
                string deviceId = drive["DeviceID"]?.ToString() ?? string.Empty;
                string model = drive["Model"]?.ToString() ?? "Unknown Disk";
                string busType = drive["InterfaceType"]?.ToString() ?? "SCSI";
                string mediaType = drive["MediaType"]?.ToString() ?? string.Empty;
                ulong size = (drive["Size"] as ulong?) ?? (ulong.TryParse(drive["Size"]?.ToString(), out ulong s) ? s : 0);
                uint index = (drive["Index"] as uint?) ?? (uint.TryParse(drive["Index"]?.ToString(), out uint idx) ? idx : 0);

                bool isRemovable = mediaType.Contains("External", StringComparison.OrdinalIgnoreCase) ||
                                  mediaType.Contains("Removable", StringComparison.OrdinalIgnoreCase) ||
                                  busType.Equals("USB", StringComparison.OrdinalIgnoreCase);

                disks.Add(new PhysicalDiskItem
                {
                    DeviceIndex = (int)index,
                    DeviceId = deviceId,
                    Model = model,
                    InterfaceType = busType,
                    SizeInBytes = (long)size,
                    IsRemovable = isRemovable
                });
            }
        }
        catch
        {
            // WMI制限環境用のフォールバック（PhysicalDrive0~15を試行）
            for (int i = 0; i < 16; i++)
            {
                string devPath = $@"\\.\PhysicalDrive{i}";
                try
                {
                    using var dev = new PhysicalDiskDevice(devPath, true);
                    disks.Add(new PhysicalDiskItem
                    {
                        DeviceIndex = i,
                        DeviceId = devPath,
                        Model = $"Physical Drive {i}",
                        InterfaceType = "Direct",
                        SizeInBytes = dev.Length,
                        IsRemovable = false
                    });
                }
                catch
                {
                    // 開けないドライブは無視
                }
            }
        }

        return disks;
    }
}
