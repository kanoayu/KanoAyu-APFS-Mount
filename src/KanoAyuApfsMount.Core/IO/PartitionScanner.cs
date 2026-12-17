using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using KanoAyuApfsMount.Core.Structs;
using Microsoft.Win32.SafeHandles;

namespace KanoAyuApfsMount.Core.IO;

/// <summary>
/// 検出された APFS パーティション / コンテナ位置情報
/// </summary>
public sealed class ApfsPartitionInfo
{
    public int PartitionIndex { get; set; }

    public string Name { get; set; } = string.Empty;

    public long StartOffset { get; set; }

    public long SizeInBytes { get; set; }

    public Guid TypeGuid { get; set; }

    public Guid UniqueGuid { get; set; }

    public bool HasValidNxsb { get; set; }
}

/// <summary>
/// Windows IOCTL および手動 GPT 解析による APFS パーティション検出器
/// </summary>
public static class PartitionScanner
{
    private const uint IoctlDiskGetDriveLayoutEx = 0x00070050;
    private const int PartitionStyleGpt = 1;
    private const ulong GptSignature = 0x5452415020494645UL; // "EFI PART"

    public static Action<string>? DiagnosticLog { get; set; }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Auto)]
    private static extern SafeFileHandle CreateFile(
        string lpFileName, uint dwDesiredAccess, uint dwShareMode,
        IntPtr lpSecurityAttributes, uint dwCreationDisposition,
        uint dwFlagsAndAttributes, IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(
        SafeFileHandle hDevice, uint dwIoControlCode,
        IntPtr lpInBuffer, uint nInBufferSize,
        IntPtr lpOutBuffer, uint nOutBufferSize,
        out uint lpBytesReturned, IntPtr lpOverlapped);

    public static List<ApfsPartitionInfo> ScanPartitions(IDiskDevice disk)
    {
        var result = new List<ApfsPartitionInfo>();

        if (disk is FileDiskDevice fileDisk)
        {
            ScanFileImage(fileDisk, result);
            return result;
        }

        if (disk is PhysicalDiskDevice)
        {
            ScanWithIoctl(disk.DevicePath, disk, result);

            if (result.Count == 0)
            {
                ScanGptManual(disk, result);
            }

            if (result.Count == 0 && VerifyNxsb(disk, 0))
            {
                AddDirectContainer(disk, result);
            }

            return result;
        }

        // テスト用のインメモリデバイス等
        if (VerifyNxsb(disk, 0))
        {
            AddDirectContainer(disk, result);
            return result;
        }

        ScanGptManual(disk, result);
        return result;
    }

    private static void ScanFileImage(FileDiskDevice disk, List<ApfsPartitionInfo> result)
    {
        if (VerifyNxsb(disk, 0))
        {
            AddDirectContainer(disk, result);
            return;
        }

        ScanGptManual(disk, result);

        if (result.Count == 0 && disk.IsUdifTrailerPresent)
        {
            throw new NotSupportedException(
                "圧縮形式の Apple UDIF DMG イメージです。macOS のディスクユーティリティや 7-Zip 等で読み取り/書き込み用（非圧縮）または RAW/IMG に展開してから開いてください。");
        }
    }

    private static void AddDirectContainer(IDiskDevice disk, List<ApfsPartitionInfo> result)
    {
        result.Add(new ApfsPartitionInfo
        {
            PartitionIndex = 1,
            Name = "APFS Container",
            StartOffset = 0,
            SizeInBytes = disk.Length,
            TypeGuid = ApfsConstants.ApfsPartitionGuid,
            UniqueGuid = Guid.Empty,
            HasValidNxsb = true
        });
    }

    private static void ScanWithIoctl(string devicePath, IDiskDevice disk, List<ApfsPartitionInfo> result)
    {
        using var handle = CreateFile(devicePath, 0x80000000, 0x01 | 0x02, IntPtr.Zero, 3, 0, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            Log($"[IOCTL] CreateFile 失敗 ({devicePath}): Win32Error={Marshal.GetLastWin32Error()}");
            return;
        }

        int bufSize = 65536;
        IntPtr outBuf = Marshal.AllocHGlobal(bufSize);

        try
        {
            bool ok = DeviceIoControl(handle, IoctlDiskGetDriveLayoutEx, IntPtr.Zero, 0, outBuf, (uint)bufSize, out uint returned, IntPtr.Zero);
            if (!ok || returned < 48)
            {
                return;
            }

            int style = Marshal.ReadInt32(outBuf, 0);
            int count = Marshal.ReadInt32(outBuf, 4);

            if (style != PartitionStyleGpt)
            {
                return;
            }

            const int entryStart = 48;
            const int entrySize = 144;

            for (int i = 0; i < count; i++)
            {
                int pos = entryStart + (i * entrySize);
                if (pos + entrySize > returned)
                {
                    break;
                }

                ParseIoctlEntry(outBuf, pos, disk, result);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(outBuf);
        }
    }

    private static void ParseIoctlEntry(IntPtr outBuf, int pos, IDiskDevice disk, List<ApfsPartitionInfo> result)
    {
        byte[] typeBytes = new byte[16];
        Marshal.Copy(outBuf + pos + 32, typeBytes, 0, 16);
        var typeGuid = new Guid(typeBytes);

        if (typeGuid == Guid.Empty)
        {
            return;
        }

        long startOffset = Marshal.ReadInt64(outBuf, pos + 8);
        long partLength = Marshal.ReadInt64(outBuf, pos + 16);
        int partNum = Marshal.ReadInt32(outBuf, pos + 24);

        bool isApfsGuid = typeGuid == ApfsConstants.ApfsPartitionGuid;
        if (!isApfsGuid)
        {
            return;
        }

        bool hasNxsb = VerifyNxsb(disk, startOffset);
        if (!hasNxsb)
        {
            Log($"[IOCTL] Partition #{partNum} は APFS GUID ですが NXSB が見つかりませんでした。");
            return;
        }

        byte[] idBytes = new byte[16];
        Marshal.Copy(outBuf + pos + 48, idBytes, 0, 16);

        byte[] nameBytes = new byte[72];
        Marshal.Copy(outBuf + pos + 72, nameBytes, 0, 72);
        string name = Encoding.Unicode.GetString(nameBytes).TrimEnd('\0');

        result.Add(new ApfsPartitionInfo
        {
            PartitionIndex = partNum,
            Name = string.IsNullOrWhiteSpace(name) ? $"APFS Partition {partNum}" : name,
            StartOffset = startOffset,
            SizeInBytes = partLength,
            TypeGuid = typeGuid,
            UniqueGuid = new Guid(idBytes),
            HasValidNxsb = true
        });
    }

    private static void ScanGptManual(IDiskDevice disk, List<ApfsPartitionInfo> result)
    {
        int[] sectorSizes = [disk.SectorSize, 512, 4096];

        foreach (int secSize in sectorSizes)
        {
            if (secSize <= 0)
            {
                continue;
            }

            if (TryReadGptWithSectorSize(disk, secSize, result) && result.Count > 0)
            {
                return;
            }
        }
    }

    private static bool TryReadGptWithSectorSize(IDiskDevice disk, int secSize, List<ApfsPartitionInfo> result)
    {
        byte[] header = new byte[Math.Max(512, secSize)];
        if (disk.Read(secSize, header) < 92)
        {
            return false;
        }

        ulong sig = BinaryPrimitives.ReadUInt64LittleEndian(header.AsSpan(0, 8));
        if (sig != GptSignature)
        {
            return false;
        }

        long entryLba = (long)BinaryPrimitives.ReadUInt64LittleEndian(header.AsSpan(72, 8));
        uint numEntries = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(80, 4));
        uint entrySize = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(84, 4));

        if (numEntries == 0 || entrySize < 128 || entrySize > 1024)
        {
            return false;
        }

        int count = (int)Math.Min(numEntries, 128);
        byte[] entryBuf = new byte[entrySize];

        for (int i = 0; i < count; i++)
        {
            long entryOff = (entryLba * secSize) + (i * entrySize);
            if (disk.Read(entryOff, entryBuf) < 128)
            {
                break;
            }

            var typeGuid = new Guid(entryBuf.AsSpan(0, 16));
            if (typeGuid != ApfsConstants.ApfsPartitionGuid)
            {
                continue;
            }

            ulong firstLba = BinaryPrimitives.ReadUInt64LittleEndian(entryBuf.AsSpan(32, 8));
            ulong lastLba = BinaryPrimitives.ReadUInt64LittleEndian(entryBuf.AsSpan(40, 8));
            long startOffset = (long)firstLba * secSize;

            if (!VerifyNxsb(disk, startOffset))
            {
                continue;
            }

            string name = Encoding.Unicode.GetString(entryBuf, 56, 72).TrimEnd('\0');
            result.Add(new ApfsPartitionInfo
            {
                PartitionIndex = i + 1,
                Name = string.IsNullOrWhiteSpace(name) ? $"APFS Partition {i + 1}" : name,
                StartOffset = startOffset,
                SizeInBytes = (long)(lastLba - firstLba + 1) * secSize,
                TypeGuid = typeGuid,
                UniqueGuid = new Guid(entryBuf.AsSpan(16, 16)),
                HasValidNxsb = true
            });
        }

        return true;
    }

    public static bool VerifyNxsb(IDiskDevice disk, long offset)
    {
        try
        {
            byte[] buf = new byte[4096];
            if (disk.Read(offset, buf) < 40)
            {
                return false;
            }

            uint magic = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(32, 4));
            return magic == ApfsConstants.MagicNxsb;
        }
        catch
        {
            return false;
        }
    }

    private static void Log(string msg) => DiagnosticLog?.Invoke(msg);
}
