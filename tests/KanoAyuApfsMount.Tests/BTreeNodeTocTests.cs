using System;
using System.Buffers.Binary;
using System.IO;
using KanoAyuApfsMount.Core.IO;
using KanoAyuApfsMount.Core.Parser;
using Xunit;
using Xunit.Abstractions;

namespace KanoAyuApfsMount.Tests;

public class BTreeNodeTocTests
{
    private readonly ITestOutputHelper _output;

    public BTreeNodeTocTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public void TestBTreeNodeToc()
    {
        using var dev = new PhysicalDiskDevice(@"\\.\PHYSICALDRIVE3", true);
        long partOffset = 209735680L;

        // Block 1157160
        long off = partOffset + (1157160L * 4096);
        byte[] buf = new byte[4096];
        dev.Read(off, buf);

        ushort flags = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(32, 2));
        ushort level = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(34, 2));
        uint keyCount = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(36, 4));
        ushort tableOffset = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(40, 2));
        ushort tableLen = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(42, 2));

        _output.WriteLine($"Flags=0x{flags:X4}, Level={level}, KeyCount={keyCount}, TableOff={tableOffset}, TableLen={tableLen}");

        int tocStart = 56 + tableOffset;
        _output.WriteLine($"TOC Start = {tocStart}");

        for (int i = 0; i < keyCount; i++)
        {
            int entryPos = tocStart + (i * 8);
            short keyOff = BinaryPrimitives.ReadInt16LittleEndian(buf.AsSpan(entryPos, 2));
            short keyLen = BinaryPrimitives.ReadInt16LittleEndian(buf.AsSpan(entryPos + 2, 2));
            short valOff = BinaryPrimitives.ReadInt16LittleEndian(buf.AsSpan(entryPos + 4, 2));
            short valLen = BinaryPrimitives.ReadInt16LittleEndian(buf.AsSpan(entryPos + 6, 2));

            int kPos = 56 + tableOffset + tableLen + keyOff;
            int vPos = buf.Length - valOff;

            ulong keyVal = (kPos >= 0 && kPos + 8 <= buf.Length) ? BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(kPos, 8)) : 0;
            ulong childVal = (vPos >= 0 && vPos + 8 <= buf.Length) ? BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(vPos, 8)) : 0;

            _output.WriteLine($"TOC #{i}: keyOff={keyOff}, keyLen={keyLen}, valOff={valOff}, valLen={valLen} -> kPos={kPos}, vPos={vPos}");
            _output.WriteLine($"         KeyVal=0x{keyVal:X16}, ChildBlock/OID=0x{childVal:X} ({childVal})");
        }
    }
}
