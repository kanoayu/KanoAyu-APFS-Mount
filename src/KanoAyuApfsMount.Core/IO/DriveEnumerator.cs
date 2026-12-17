using System;
using System.Collections.Generic;
using System.Management;
using System.Runtime.Versioning;

namespace KanoAyuApfsMount.Core.IO;

/// <summary>
/// 検出された物理ドライブの概要情報
/// </summary>
public sealed class PhysicalDiskItem
{
    public int DeviceIndex { get; set; }

    public string DeviceId { get; set; } = string.Empty;

    public string Model { get; set; } = string.Empty;

    public string InterfaceType { get; set; } = string.Empty;

    public long SizeInBytes { get; set; }

    public string FormattedSize => $"{SizeInBytes / (1024.0 * 1024 * 1024):F2} GB";

    public List<ApfsPartitionInfo> Partitions { get; set; } = [];

    public override string ToString() => $"[{DeviceId}] {Model} ({FormattedSize}, {InterfaceType})";
}

/// <summary>
/// Windows 接続中の物理ディスク一覧を列挙するクラス
/// </summary>
[SupportedOSPlatform("windows")]
public static class DriveEnumerator
{
    public static List<PhysicalDiskItem> GetPhysicalDisks()
    {
        var disks = new List<PhysicalDiskItem>();

        if (TryEnumerateWmi(disks))
        {
            return disks;
        }

        EnumerateFallback(disks);
        return disks;
    }

    private static bool TryEnumerateWmi(List<PhysicalDiskItem> disks)
    {
        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT DeviceID, Model, InterfaceType, Size, Index FROM Win32_DiskDrive");
            foreach (ManagementObject drive in searcher.Get())
            {
                string deviceId = drive["DeviceID"]?.ToString() ?? string.Empty;
                if (string.IsNullOrWhiteSpace(deviceId))
                {
                    continue;
                }

                string model = drive["Model"]?.ToString() ?? "Unknown Disk";
                string busType = drive["InterfaceType"]?.ToString() ?? "SCSI";
                ulong size = (drive["Size"] as ulong?) ?? (ulong.TryParse(drive["Size"]?.ToString(), out ulong parsedSize) ? parsedSize : 0);
                uint index = (drive["Index"] as uint?) ?? (uint.TryParse(drive["Index"]?.ToString(), out uint parsedIdx) ? parsedIdx : 0);

                disks.Add(new PhysicalDiskItem
                {
                    DeviceIndex = (int)index,
                    DeviceId = deviceId,
                    Model = model.Trim(),
                    InterfaceType = busType,
                    SizeInBytes = (long)size
                });
            }

            disks.Sort((a, b) => a.DeviceIndex.CompareTo(b.DeviceIndex));
            return disks.Count > 0;
        }
        catch
        {
            return false;
        }
    }

    private static void EnumerateFallback(List<PhysicalDiskItem> disks)
    {
        for (int i = 0; i < 16; i++)
        {
            string devPath = $@"\\.\PhysicalDrive{i}";

            try
            {
                using var dev = new PhysicalDiskDevice(devPath);
                disks.Add(new PhysicalDiskItem
                {
                    DeviceIndex = i,
                    DeviceId = devPath,
                    Model = $"Physical Drive {i}",
                    InterfaceType = "Direct",
                    SizeInBytes = dev.Length
                });
            }
            catch
            {
                // 存在しない、または開けないドライブはスキップ
            }
        }
    }
}
