using System;
using System.Buffers.Binary;
using System.IO;
using System.Text;
using KanoAyuApfsMount.Core.IO;
using KanoAyuApfsMount.Core.Parser;
using Xunit;
using Xunit.Abstractions;

namespace KanoAyuApfsMount.Tests;

public class TrueRootTreeTests
{
    private readonly ITestOutputHelper _output;

    public TrueRootTreeTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public void TestTrueRootTree()
    {
        using var dev = new PhysicalDiskDevice(@"\\.\PHYSICALDRIVE3", true);
        long partOffset = 209735680L;

        // Volume OMAP: 1157158 (0x11A826)
        var volOmap = new ApfsObjectMap(dev, partOffset, 4096, 1157158);
        bool omapOk = volOmap.Initialize();
        _output.WriteLine($"Volume OMAP Init: {omapOk}");

        // True Root Tree OID: 0x404 (1028)
        ulong rootPhys = volOmap.ResolvePaddr(0x404);
        _output.WriteLine($"Root Tree (OID 0x404) resolved to Block: {rootPhys} (0x{rootPhys:X})");

        byte[] buf = new byte[4096];
        long off = partOffset + (long)(rootPhys * 4096);
        dev.Read(off, buf);

        uint type = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(24, 4));
        uint rawType = type & 0xFFFF;
        ushort flags = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(32, 2));
        ushort level = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(34, 2));
        uint keyCount = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(36, 4));
        ushort tableOffset = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(40, 2));
        ushort tableLen = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(42, 2));

        _output.WriteLine($"Root Node: Type=0x{type:X8} (Raw={rawType}), Flags=0x{flags:X4}, Level={level}, KeyCount={keyCount}, TableOff={tableOffset}, TableLen={tableLen}");

        // 先頭ダンプ
        for (int i = 0; i < 128; i += 16)
        {
            string hex = BitConverter.ToString(buf, i, 16).Replace("-", " ");
            _output.WriteLine($"  0x{i:X3}: {hex}");
        }

        // 末尾ダンプ
        for (int i = 4096 - 256; i < 4096; i += 16)
        {
            string hex = BitConverter.ToString(buf, i, 16).Replace("-", " ");
            string ascii = Encoding.UTF8.GetString(buf, i, 16).Replace("\0", ".");
            _output.WriteLine($"  0x{i:X3}: {hex} | {ascii}");
        }
    }
}
