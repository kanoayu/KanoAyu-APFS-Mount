using System;
using System.Buffers.Binary;
using System.IO;
using KanoAyuApfsMount.Core.IO;
using KanoAyuApfsMount.Core.Structs;
using Xunit;
using Xunit.Abstractions;

namespace KanoAyuApfsMount.Tests;

public class ApfsVolumeSearchTests
{
    private readonly ITestOutputHelper _output;

    public ApfsVolumeSearchTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public void FindAllApfsSuperblocks()
    {
        using var dev = new PhysicalDiskDevice(@"\\.\PHYSICALDRIVE3", true);
        long partOffset = 209735680L;

        _output.WriteLine("=== コンテナスーパーブロックのチェックポイント探索 ===");

        // 先頭スーパーブロック
        byte[] sbBuf = new byte[4096];
        dev.Read(partOffset, sbBuf);

        uint descBlocks = BinaryPrimitives.ReadUInt32LittleEndian(sbBuf.AsSpan(104, 4));
        uint dataBlocks = BinaryPrimitives.ReadUInt32LittleEndian(sbBuf.AsSpan(108, 4));
        ulong descBase = BinaryPrimitives.ReadUInt64LittleEndian(sbBuf.AsSpan(112, 8));
        ulong dataBase = BinaryPrimitives.ReadUInt64LittleEndian(sbBuf.AsSpan(120, 8));
        uint descIndex = BinaryPrimitives.ReadUInt32LittleEndian(sbBuf.AsSpan(136, 4));
        uint descLen = BinaryPrimitives.ReadUInt32LittleEndian(sbBuf.AsSpan(140, 4));

        _output.WriteLine($"DescBlocks={descBlocks}, DataBlocks={dataBlocks}");
        _output.WriteLine($"DescBase={descBase}, DataBase={dataBase}, DescIndex={descIndex}, DescLen={descLen}");

        // チェックポイント記述子ブロック（descBase から descBlocks 分）をスキャン
        _output.WriteLine("--- チェックポイント記述子ブロックのスキャン ---");
        byte[] blockBuf = new byte[4096];
        for (uint i = 0; i < Math.Min(descBlocks, 100); i++)
        {
            ulong blk = descBase + i;
            long off = partOffset + (long)(blk * 4096);
            dev.Read(off, blockBuf);

            uint magic = BinaryPrimitives.ReadUInt32LittleEndian(blockBuf.AsSpan(32, 4));
            uint type = BinaryPrimitives.ReadUInt32LittleEndian(blockBuf.AsSpan(24, 4));
            uint subtype = BinaryPrimitives.ReadUInt32LittleEndian(blockBuf.AsSpan(28, 4));
            ulong xid = BinaryPrimitives.ReadUInt64LittleEndian(blockBuf.AsSpan(16, 8));
            ulong oid = BinaryPrimitives.ReadUInt64LittleEndian(blockBuf.AsSpan(8, 8));

            string magicStr = $"{(char)blockBuf[32]}{(char)blockBuf[33]}{(char)blockBuf[34]}{(char)blockBuf[35]}";
            _output.WriteLine($"Blk {blk}: Magic=\"{magicStr}\" (0x{magic:X8}), Type=0x{type:X8}, SubType=0x{subtype:X8}, XID=0x{xid:X}, OID=0x{oid:X}");
        }

        // チェックポイントデータブロック（dataBase から dataBlocks 分）もスキャン
        _output.WriteLine("--- チェックポイントデータブロックのスキャン ---");
        for (uint i = 0; i < Math.Min(dataBlocks, 100); i++)
        {
            ulong blk = dataBase + i;
            long off = partOffset + (long)(blk * 4096);
            dev.Read(off, blockBuf);

            uint magic = BinaryPrimitives.ReadUInt32LittleEndian(blockBuf.AsSpan(32, 4));
            uint type = BinaryPrimitives.ReadUInt32LittleEndian(blockBuf.AsSpan(24, 4));
            string magicStr = $"{(char)blockBuf[32]}{(char)blockBuf[33]}{(char)blockBuf[34]}{(char)blockBuf[35]}";

            if (magic == ApfsConstants.MagicApfs || magic == ApfsConstants.MagicNxsb || (type & 0xFFFF) == 0x0D || (type & 0xFFFF) == 0x01)
            {
                ulong xid = BinaryPrimitives.ReadUInt64LittleEndian(blockBuf.AsSpan(16, 8));
                ulong oid = BinaryPrimitives.ReadUInt64LittleEndian(blockBuf.AsSpan(8, 8));
                _output.WriteLine($"*** Data Blk {blk}: Magic=\"{magicStr}\" (0x{magic:X8}), Type=0x{type:X8}, XID=0x{xid:X}, OID=0x{oid:X} ***");
            }
        }
    }
}
