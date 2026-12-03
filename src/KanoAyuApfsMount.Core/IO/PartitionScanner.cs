using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using KanoAyuApfsMount.Core.Structs;
using Microsoft.Win32.SafeHandles;

namespace KanoAyuApfsMount.Core.IO;

/// <summary>
/// 検出されたパーティション・コンテナ情報
/// </summary>
public sealed class ApfsPartitionInfo
{
    public int PartitionIndex { get; set; }
    public string Name { get; set; } = string.Empty;
    public long StartOffset { get; set; }
    public long SizeInBytes { get; set; }
    public Guid TypeGuid { get; set; }
    public Guid UniqueGuid { get; set; }
    public bool IsValidApfsContainer { get; set; }
}

/// <summary>
/// Windows IOCTL を使った堅牢なパーティション＆APFSコンテナスキャナー
/// </summary>
public static class PartitionScanner
{
    // IOCTL定数
    private const uint IoctlDiskGetDriveLayoutEx = 0x00070050;
    private const uint IoctlDiskGetDriveGeometryEx = 0x000700A0;

    // パーティションスタイル
    private const int PartitionStyleGpt = 1;

    // APFS GUID（正規の .NET Guid 文字列形式）
    private static readonly Guid ApfsTypeGuid = new("7C3457EF-0000-11AA-AA11-00306543ECAC");

    /// <summary>
    /// 診断ログ出力用デリゲート
    /// </summary>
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

    /// <summary>
    /// ディスクデバイスからAPFSパーティションをスキャン（統合エントリポイント）
    /// </summary>
    public static List<ApfsPartitionInfo> ScanPartitions(IDiskDevice disk)
    {
        var result = new List<ApfsPartitionInfo>();

        // 方法1: ディスクイメージの場合は直接コンテナチェック
        if (disk is FileDiskDevice)
        {
            Log($"[FileDisk] ディスクイメージモード: {disk.DevicePath}");

            if (CheckDirectContainer(disk, out var directInfo) && directInfo != null)
            {
                result.Add(directInfo);
                return result;
            }

            // GPTをパース
            ScanGptManual(disk, result);
            return result;
        }

        // 方法2: 物理ドライブの場合は Windows IOCTL を優先使用
        if (disk is PhysicalDiskDevice)
        {
            Log($"[PhysicalDisk] 物理ドライブモード: {disk.DevicePath}");
            ScanWithIoctl(disk.DevicePath, disk, result);

            if (result.Count == 0)
            {
                Log("[PhysicalDisk] IOCTL検出失敗。手動GPTパースにフォールバック...");
                ScanGptManual(disk, result);
            }

            if (result.Count == 0)
            {
                Log("[PhysicalDisk] GPTパースでも検出失敗。直接NXSBプローブを実行...");
                ProbeForNxsb(disk, result);
            }
        }

        return result;
    }

    /// <summary>
    /// Windows IOCTL_DISK_GET_DRIVE_LAYOUT_EX による確実なパーティション検出
    /// </summary>
    private static void ScanWithIoctl(string devicePath, IDiskDevice disk, List<ApfsPartitionInfo> result)
    {
        SafeFileHandle? handle = null;
        try
        {
            handle = CreateFile(devicePath, 0x80000000, 0x01 | 0x02, IntPtr.Zero, 3, 0, IntPtr.Zero);
            if (handle.IsInvalid)
            {
                int err = Marshal.GetLastWin32Error();
                Log($"[IOCTL] CreateFile失敗 ({devicePath}): Win32Error={err}");
                return;
            }

            // 十分大きなバッファでパーティションレイアウトを取得
            int bufSize = 4096 * 16;
            IntPtr outBuf = Marshal.AllocHGlobal(bufSize);
            try
            {
                bool ok = DeviceIoControl(handle, IoctlDiskGetDriveLayoutEx,
                    IntPtr.Zero, 0, outBuf, (uint)bufSize, out uint returned, IntPtr.Zero);

                if (!ok)
                {
                    int err = Marshal.GetLastWin32Error();
                    Log($"[IOCTL] IOCTL_DISK_GET_DRIVE_LAYOUT_EX 失敗: Win32Error={err}");
                    return;
                }

                Log($"[IOCTL] IOCTL成功: {returned} bytes 返却");

                // DRIVE_LAYOUT_INFORMATION_EX 構造体をパース
                // Offset 0: PartitionStyle (DWORD)
                // Offset 4: PartitionCount (DWORD)
                // Offset 8: DriveLayoutInformation (union, 40 bytes for GPT)
                // Offset 48: PartitionEntry[] の配列開始

                int partitionStyle = Marshal.ReadInt32(outBuf, 0);
                int partitionCount = Marshal.ReadInt32(outBuf, 4);
                Log($"[IOCTL] PartitionStyle={partitionStyle} (0=MBR, 1=GPT, 2=RAW), PartitionCount={partitionCount}");

                if (partitionStyle != PartitionStyleGpt)
                {
                    Log("[IOCTL] GPTではないディスクです。APFSスキャンをスキップ。");

                    // RAWディスクの場合は直接NXSBプローブ
                    if (partitionStyle == 2)
                    {
                        ProbeForNxsb(disk, result);
                    }
                    return;
                }

                // GPTパーティションエントリサイズ: PARTITION_INFORMATION_EX = 144 bytes
                int entryOffset = 48; // DriveLayoutInformation union後
                int entrySize = 144;

                for (int i = 0; i < partitionCount; i++)
                {
                    int baseOff = entryOffset + (i * entrySize);
                    if (baseOff + entrySize > returned)
                    {
                        break;
                    }

                    // PARTITION_INFORMATION_EX:
                    // Offset 0: PartitionStyle (DWORD)
                    // Offset 8: StartingOffset (LARGE_INTEGER)
                    // Offset 16: PartitionLength (LARGE_INTEGER)
                    // Offset 24: PartitionNumber (DWORD)
                    // Offset 28: RewritePartition (BOOLEAN)
                    // Offset 29: IsServicePartition (BOOLEAN) [Win10+]
                    // Offset 32: GPT specific union:
                    //   Offset 32: PartitionType (GUID, 16 bytes)
                    //   Offset 48: PartitionId (GUID, 16 bytes)
                    //   Offset 64: Attributes (DWORD64)
                    //   Offset 72: Name (WCHAR[36] = 72 bytes)

                    long startOffset = Marshal.ReadInt64(outBuf, baseOff + 8);
                    long partLength = Marshal.ReadInt64(outBuf, baseOff + 16);
                    int partNum = Marshal.ReadInt32(outBuf, baseOff + 24);

                    // GUIDを読み取り（GPT union部分）
                    byte[] typeGuidBytes = new byte[16];
                    Marshal.Copy(outBuf + baseOff + 32, typeGuidBytes, 0, 16);
                    Guid typeGuid = new(typeGuidBytes);

                    byte[] partIdBytes = new byte[16];
                    Marshal.Copy(outBuf + baseOff + 48, partIdBytes, 0, 16);
                    Guid partId = new(partIdBytes);

                    // パーティション名を読み取り
                    byte[] nameBytes = new byte[72];
                    Marshal.Copy(outBuf + baseOff + 72, nameBytes, 0, 72);
                    string partName = Encoding.Unicode.GetString(nameBytes).TrimEnd('\0');

                    if (typeGuid == Guid.Empty)
                    {
                        continue;
                    }

                    Log($"[IOCTL] Partition #{partNum}: Type={typeGuid}, Start={startOffset}, Size={partLength / 1024 / 1024} MB, Name=\"{partName}\"");

                    // APFS GUID と比較
                    bool isApfs = typeGuid == ApfsTypeGuid;
                    Log($"[IOCTL]   -> APFS GUID比較: {typeGuid} == {ApfsTypeGuid} => {isApfs}");

                    // NXSBマジック直接チェック（GUID関係なく念のため確認）
                    bool hasNxsb = VerifyApfsSuperblock(disk, startOffset);
                    Log($"[IOCTL]   -> NXSBマジック確認 (offset={startOffset}): {hasNxsb}");

                    if (isApfs || hasNxsb)
                    {
                        result.Add(new ApfsPartitionInfo
                        {
                            PartitionIndex = partNum,
                            Name = string.IsNullOrWhiteSpace(partName) ? $"APFS Partition {partNum}" : partName,
                            StartOffset = startOffset,
                            SizeInBytes = partLength,
                            TypeGuid = typeGuid,
                            UniqueGuid = partId,
                            IsValidApfsContainer = hasNxsb
                        });
                        Log($"[IOCTL]   *** APFS パーティション検出成功！ ***");
                    }
                }

                Log($"[IOCTL] 検出されたAPFSパーティション数: {result.Count}");
            }
            finally
            {
                Marshal.FreeHGlobal(outBuf);
            }
        }
        catch (Exception ex)
        {
            Log($"[IOCTL] 例外発生: {ex.Message}");
        }
        finally
        {
            handle?.Dispose();
        }
    }

    /// <summary>
    /// 手動GPTパース（フォールバック）
    /// </summary>
    private static void ScanGptManual(IDiskDevice disk, List<ApfsPartitionInfo> result)
    {
        int[] sectorSizes = [disk.SectorSize, 512, 4096];

        foreach (int secSize in sectorSizes)
        {
            Log($"[ManualGPT] セクタサイズ {secSize} でGPTヘッダーを探索中...");

            byte[] gptBuf = new byte[Math.Max(512, secSize)];
            int read = disk.Read(secSize, gptBuf);
            if (read < 512)
            {
                Log($"[ManualGPT] 読み取りバイト数不足: {read}");
                continue;
            }

            ulong sig = BinaryPrimitives.ReadUInt64LittleEndian(gptBuf.AsSpan(0, 8));
            if (sig != 0x5452415020494645) // "EFI PART"
            {
                Log($"[ManualGPT] GPTシグネチャ不一致: 0x{sig:X16}");
                continue;
            }

            Log($"[ManualGPT] GPTヘッダー発見 (セクタサイズ={secSize})");

            long entryLba = (long)BinaryPrimitives.ReadUInt64LittleEndian(gptBuf.AsSpan(72, 8));
            uint numEntries = BinaryPrimitives.ReadUInt32LittleEndian(gptBuf.AsSpan(80, 4));
            uint entrySize = BinaryPrimitives.ReadUInt32LittleEndian(gptBuf.AsSpan(84, 4));

            Log($"[ManualGPT] EntryLBA={entryLba}, NumEntries={numEntries}, EntrySize={entrySize}");

            if (numEntries == 0 || entrySize == 0 || entrySize > 1024)
            {
                continue;
            }

            byte[] entryBuf = new byte[entrySize];
            int count = (int)Math.Min(numEntries, 128);

            for (int i = 0; i < count; i++)
            {
                long entryOffset = (entryLba * secSize) + (i * entrySize);
                disk.Read(entryOffset, entryBuf);

                Guid typeGuid = new(entryBuf.AsSpan(0, 16));
                if (typeGuid == Guid.Empty)
                {
                    continue;
                }

                Guid uniqueGuid = new(entryBuf.AsSpan(16, 16));
                ulong firstLba = BinaryPrimitives.ReadUInt64LittleEndian(entryBuf.AsSpan(32, 8));
                ulong lastLba = BinaryPrimitives.ReadUInt64LittleEndian(entryBuf.AsSpan(40, 8));
                string name = Encoding.Unicode.GetString(entryBuf, 56, Math.Min(72, (int)entrySize - 56)).TrimEnd('\0');

                long startOffset = (long)firstLba * secSize;
                long size = (long)(lastLba - firstLba + 1) * secSize;

                bool isApfs = typeGuid == ApfsTypeGuid;
                bool hasNxsb = VerifyApfsSuperblock(disk, startOffset);

                Log($"[ManualGPT] Entry #{i}: Type={typeGuid}, APFS={isApfs}, NXSB={hasNxsb}, Name=\"{name}\"");

                if (isApfs || hasNxsb)
                {
                    result.Add(new ApfsPartitionInfo
                    {
                        PartitionIndex = i + 1,
                        Name = string.IsNullOrWhiteSpace(name) ? $"APFS Partition {i + 1}" : name,
                        StartOffset = startOffset,
                        SizeInBytes = size,
                        TypeGuid = typeGuid,
                        UniqueGuid = uniqueGuid,
                        IsValidApfsContainer = hasNxsb
                    });
                }
            }

            if (result.Count > 0)
            {
                break;
            }
        }
    }

    /// <summary>
    /// ディスク上の代表的なオフセットでNXSBマジックを直接探索
    /// </summary>
    private static void ProbeForNxsb(IDiskDevice disk, List<ApfsPartitionInfo> result)
    {
        Log("[Probe] NXSBマジックの直接探索を開始...");

        long[] offsets = [
            0,
            512 * 2048,         // 1 MB
            512 * 204800,       // 100 MB (macOS EFI直後によくある)
            512 * 409600,       // 200 MB
            4096 * 2048,        // 8 MB (4Kセクタ)
            4096 * 204800,      // 800 MB (4Kセクタ)
        ];

        int idx = 1;
        foreach (long off in offsets)
        {
            if (off >= disk.Length)
            {
                continue;
            }

            Log($"[Probe] オフセット {off} (= {off / 1024 / 1024} MB) をチェック中...");

            if (VerifyApfsSuperblock(disk, off))
            {
                Log($"[Probe] *** NXSB 発見！ (offset={off}) ***");
                result.Add(new ApfsPartitionInfo
                {
                    PartitionIndex = idx++,
                    Name = $"APFS Container (Probe: {off / 1024 / 1024} MB)",
                    StartOffset = off,
                    SizeInBytes = disk.Length - off,
                    TypeGuid = ApfsTypeGuid,
                    UniqueGuid = Guid.NewGuid(),
                    IsValidApfsContainer = true
                });
            }
        }

        Log($"[Probe] NXSBプローブ完了: {result.Count} 個検出");
    }

    private static bool CheckDirectContainer(IDiskDevice disk, out ApfsPartitionInfo? info)
    {
        info = null;
        if (!VerifyApfsSuperblock(disk, 0))
        {
            return false;
        }

        info = new ApfsPartitionInfo
        {
            PartitionIndex = 1,
            Name = "APFS Container (Direct)",
            StartOffset = 0,
            SizeInBytes = disk.Length,
            TypeGuid = ApfsTypeGuid,
            UniqueGuid = Guid.NewGuid(),
            IsValidApfsContainer = true
        };
        return true;
    }

    /// <summary>
    /// 指定オフセットでNXSBマジック（APFSコンテナスーパーブロック）の存在を確認
    /// </summary>
    public static bool VerifyApfsSuperblock(IDiskDevice disk, long offset)
    {
        try
        {
            byte[] buf = new byte[4096];
            int read = disk.Read(offset, buf);
            if (read < 40)
            {
                Log($"[Verify] offset={offset}: 読み取り不足 ({read} bytes)");
                return false;
            }

            uint magic = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(32, 4));
            bool isNxsb = magic == ApfsConstants.MagicNxsb;

            if (!isNxsb)
            {
                // 先頭32バイトのヘックスダンプ（デバッグ用）
                string hex = BitConverter.ToString(buf, 0, Math.Min(40, read)).Replace("-", " ");
                Log($"[Verify] offset={offset}: magic=0x{magic:X8} (期待値=0x{ApfsConstants.MagicNxsb:X8}), hex=[{hex}]");
            }

            return isNxsb;
        }
        catch (Exception ex)
        {
            Log($"[Verify] offset={offset}: 例外: {ex.Message}");
            return false;
        }
    }

    private static void Log(string msg)
    {
        DiagnosticLog?.Invoke(msg);
    }
}
