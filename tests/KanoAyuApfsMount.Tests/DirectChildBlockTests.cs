using System;
using System.Buffers.Binary;
using System.IO;
using System.Text;
using KanoAyuApfsMount.Core.IO;
using KanoAyuApfsMount.Core.Parser;
using Xunit;
using Xunit.Abstractions;

namespace KanoAyuApfsMount.Tests;

public class DirectChildBlockTests
{
    private readonly ITestOutputHelper _output;

    public DirectChildBlockTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public void InspectDirectChildren()
    {
        using var dev = new PhysicalDiskDevice(@"\\.\PHYSICALDRIVE3", true);
        long partOffset = 209735680L;

        // OIDs: 0x11A82F, 0x11A961, 0x11A85A
        ulong[] childOids = [0x11A82F, 0x11A961, 0x11A85A];

        var volOmap = new ApfsObjectMap(dev, partOffset, 4096, 1157158);
        volOmap.Initialize();

        foreach (ulong oid in childOids)
        {
            ulong phys = volOmap.ResolvePaddr(oid);
            _output.WriteLine($"\n=== Child OID 0x{oid:X} => Physical Block {phys} ===");

            byte[] buf = new byte[4096];
            long off = partOffset + (long)(phys * 4096);
            dev.Read(off, buf);

            uint type = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(24, 4));
            ushort flags = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(32, 2));
            ushort level = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(34, 2));
            uint keyCount = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(36, 4));
            ushort tableOffset = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(40, 2));
            ushort tableLen = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(42, 2));

            _output.WriteLine($"Type: 0x{type:X8}, Flags: 0x{flags:X4}, Level: {level}, KeyCount: {keyCount}, TableOff: {tableOffset}, TableLen: {tableLen}");

            // 先頭128バイトダンプ
            for (int i = 0; i < 128; i += 16)
            {
                string hex = BitConverter.ToString(buf, i, 16).Replace("-", " ");
                _output.WriteLine($"  0x{i:X3}: {hex}");
            }

            // 末尾128バイトダンプ
            for (int i = 4096 - 128; i < 4096; i += 16)
            {
                string hex = BitConverter.ToString(buf, i, 16).Replace("-", " ");
                string ascii = Encoding.UTF8.GetString(buf, i, 16).Replace("\0", ".");
                _output.WriteLine($"  0x{i:X3}: {hex} | {ascii}");
            }
        }
    }
}
