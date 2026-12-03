using System;
using System.Buffers.Binary;
using System.IO;
using KanoAyuApfsMount.Core.IO;
using KanoAyuApfsMount.Core.Structs;
using Xunit;
using Xunit.Abstractions;

namespace KanoAyuApfsMount.Tests;

public class FastApfsScanTests
{
    private readonly ITestOutputHelper _output;

    public FastApfsScanTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public void ScanForApfsVolumeSuperblock()
    {
        using var dev = new PhysicalDiskDevice(@"\\.\PHYSICALDRIVE3", true);
        long partOffset = 209735680L;

        _output.WriteLine("=== APFS ボリュームスーパーブロック直接スキャン ===");

        byte[] buf = new byte[4096 * 256]; // 1MB 単位で一括読み込み
        int foundCount = 0;

        // 先頭 100,000 ブロック (約 400MB) を高速スキャン
        for (long startBlock = 0; startBlock < 100000; startBlock += 256)
        {
            long diskOff = partOffset + (startBlock * 4096);
            int read = dev.Read(diskOff, buf);
            if (read < 4096)
            {
                break;
            }

            int blocksInBuf = read / 4096;
            for (int b = 0; b < blocksInBuf; b++)
            {
                int bOff = b * 4096;
                uint magic = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(bOff + 32, 4));

                if (magic == ApfsConstants.MagicApfs)
                {
                    long blkNum = startBlock + b;
                    ulong xid = BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(bOff + 16, 8));
                    ulong rootTreeOid = BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(bOff + 64, 8));
                    ulong volOmapOid = BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(bOff + 88, 8));

                    // Volume Name (Offset 280 / 0x118)
                    string volName = System.Text.Encoding.UTF8.GetString(buf, bOff + 280, 64).TrimEnd('\0');

                    _output.WriteLine($"*** 発見! APFS Volume Superblock: Block {blkNum} (XID=0x{xid:X}), Name=\"{volName}\", RootTreeOID=0x{rootTreeOid:X}, VolOmapOID=0x{volOmapOid:X} ***");
                    foundCount++;

                    // ヘックスダンプ
                    for (int h = 0; h < 256; h += 16)
                    {
                        string hex = BitConverter.ToString(buf, bOff + h, 16).Replace("-", " ");
                        _output.WriteLine($"  0x{h:X3}: {hex}");
                    }
                }
            }

            if (foundCount >= 5)
            {
                break;
            }
        }

        _output.WriteLine($"スキャン終了: 合計 {foundCount} 個の APFS ボリュームスーパーブロックを発見");
    }
}
