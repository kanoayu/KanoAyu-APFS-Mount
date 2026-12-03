using System;
using System.Buffers.Binary;
using System.IO;
using KanoAyuApfsMount.Core.IO;
using KanoAyuApfsMount.Core.Structs;
using Xunit;
using Xunit.Abstractions;

namespace KanoAyuApfsMount.Tests;

public class OmapTargetDumpTests
{
    private readonly ITestOutputHelper _output;

    public OmapTargetDumpTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public void DumpOmapTargetBlocks()
    {
        using var dev = new PhysicalDiskDevice(@"\\.\PHYSICALDRIVE3", true);
        long partOffset = 209735680L;

        ulong[] blocks = [1157539, 1157592, 1157598, 1157599, 1157600];

        foreach (ulong blk in blocks)
        {
            long off = partOffset + (long)(blk * 4096);
            byte[] buf = new byte[4096];
            dev.Read(off, buf);

            uint magic = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(32, 4));
            uint type = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(24, 4));
            uint subtype = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(28, 4));
            ulong oid = BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(8, 8));
            ulong xid = BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(16, 8));

            string magicStr = $"{(char)buf[32]}{(char)buf[33]}{(char)buf[34]}{(char)buf[35]}";
            _output.WriteLine($"=== Block {blk}: Magic=\"{magicStr}\" (0x{magic:X8}), Type=0x{type:X8}, SubType=0x{subtype:X8}, OID=0x{oid:X}, XID=0x{xid:X} ===");

            for (int i = 0; i < 128; i += 16)
            {
                string hex = BitConverter.ToString(buf, i, 16).Replace("-", " ");
                _output.WriteLine($"  0x{i:X3}: {hex}");
            }
        }
    }
}
