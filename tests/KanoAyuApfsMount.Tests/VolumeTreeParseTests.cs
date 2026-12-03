using System;
using System.Buffers.Binary;
using System.IO;
using System.Text;
using KanoAyuApfsMount.Core.IO;
using KanoAyuApfsMount.Core.Parser;
using Xunit;
using Xunit.Abstractions;

namespace KanoAyuApfsMount.Tests;

public class VolumeTreeParseTests
{
    private readonly ITestOutputHelper _output;

    public VolumeTreeParseTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public void ParseVolumeTree()
    {
        using var dev = new PhysicalDiskDevice(@"\\.\PHYSICALDRIVE3", true);
        long partOffset = 209735680L;

        // Block 1157592: APSB (APFS Superblock)
        long volOffset = partOffset + (1157592L * 4096);
        byte[] volBuf = new byte[4096];
        dev.Read(volOffset, volBuf);

        _output.WriteLine("=== APSB Volume Superblock (Block 1157592) ===");
        for (int i = 0; i < 256; i += 16)
        {
            string hex = BitConverter.ToString(volBuf, i, 16).Replace("-", " ");
            _output.WriteLine($"0x{i:X3}: {hex}");
        }

        uint magic = BinaryPrimitives.ReadUInt32LittleEndian(volBuf.AsSpan(32, 4));
        uint fsIndex = BinaryPrimitives.ReadUInt32LittleEndian(volBuf.AsSpan(36, 4));
        ulong features = BinaryPrimitives.ReadUInt64LittleEndian(volBuf.AsSpan(40, 8));
        ulong readonlyFeatures = BinaryPrimitives.ReadUInt64LittleEndian(volBuf.AsSpan(48, 8));
        ulong incompatibleFeatures = BinaryPrimitives.ReadUInt64LittleEndian(volBuf.AsSpan(56, 8));
        ulong unparsableFeatures = BinaryPrimitives.ReadUInt64LittleEndian(volBuf.AsSpan(64, 8));

        ulong rootTreeOid = BinaryPrimitives.ReadUInt64LittleEndian(volBuf.AsSpan(104, 8)); // 0x68
        ulong extentRefTreeOid = BinaryPrimitives.ReadUInt64LittleEndian(volBuf.AsSpan(112, 8)); // 0x70
        ulong snapTreeOid = BinaryPrimitives.ReadUInt64LittleEndian(volBuf.AsSpan(120, 8)); // 0x78
        ulong volOmapOid = BinaryPrimitives.ReadUInt64LittleEndian(volBuf.AsSpan(128, 8)); // 0x80

        _output.WriteLine($"Magic: 0x{magic:X8}, Features: 0x{features:X}, Incompatible: 0x{incompatibleFeatures:X}");

        // オフセット 64..200 間の ulong をダンプ
        for (int i = 64; i <= 200; i += 8)
        {
            ulong val = BinaryPrimitives.ReadUInt64LittleEndian(volBuf.AsSpan(i, 8));
            _output.WriteLine($"Vol Offset {i} (0x{i:X2}): 0x{val:X16} (dec={val})");
        }

        // ボリューム名の探索（0x100..0x300）
        for (int i = 200; i <= 800; i += 16)
        {
            string s = Encoding.UTF8.GetString(volBuf, i, 16).Replace("\0", ".");
            string hex = BitConverter.ToString(volBuf, i, 16).Replace("-", " ");
            _output.WriteLine($"0x{i:X3}: {hex} | {s}");
        }
    }
}
