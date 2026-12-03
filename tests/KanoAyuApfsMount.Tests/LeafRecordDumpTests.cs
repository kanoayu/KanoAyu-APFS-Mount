using System;
using System.Buffers.Binary;
using System.IO;
using System.Text;
using KanoAyuApfsMount.Core.IO;
using KanoAyuApfsMount.Core.Parser;
using Xunit;
using Xunit.Abstractions;

namespace KanoAyuApfsMount.Tests;

public class LeafRecordDumpTests
{
    private readonly ITestOutputHelper _output;

    public LeafRecordDumpTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public void DumpLeafNodeRecords()
    {
        using var dev = new PhysicalDiskDevice(@"\\.\PHYSICALDRIVE3", true);
        long partOffset = 209735680L;

        // Volume OMAP: 1157158
        var volOmap = new ApfsObjectMap(dev, partOffset, 4096, 1157158);
        volOmap.Initialize();

        // Level 2 Node: 1157160 (0x11A828) -> 子ノード 0x11A82F (1157167)
        ulong child1Phys = volOmap.ResolvePaddr(0x11A82F);
        _output.WriteLine($"Child Node 0x11A82F resolved to Block: {child1Phys}");

        byte[] buf = new byte[4096];
        long off = partOffset + (long)(child1Phys * 4096);
        dev.Read(off, buf);

        ushort flags = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(32, 2));
        ushort level = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(34, 2));
        uint keyCount = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(36, 4));
        ushort tableOffset = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(40, 2));
        ushort tableLen = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(42, 2));

        _output.WriteLine($"Child1: Flags=0x{flags:X4}, Level={level}, KeyCount={keyCount}, TableOff={tableOffset}, TableLen={tableLen}");

        // もし Level > 0 ならさらにその子ノードを辿る
        if (level > 0)
        {
            for (uint i = 0; i < Math.Min(keyCount, 5); i++)
            {
                int pPos = (int)(buf.Length - 64 + (i * 8));
                ulong nextOid = BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(pPos, 8));
                ulong nextPhys = volOmap.ResolvePaddr(nextOid);
                _output.WriteLine($"  Level {level} -> Next OID 0x{nextOid:X} => Block {nextPhys}");

                DumpLeaf(dev, partOffset, nextPhys, volOmap);
            }
        }
        else
        {
            DumpLeaf(dev, partOffset, child1Phys, volOmap);
        }
    }

    private void DumpLeaf(PhysicalDiskDevice dev, long partOffset, ulong blockNum, ApfsObjectMap volOmap)
    {
        byte[] buf = new byte[4096];
        long off = partOffset + (long)(blockNum * 4096);
        dev.Read(off, buf);

        ushort flags = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(32, 2));
        ushort level = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(34, 2));
        uint keyCount = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(36, 4));
        ushort tableOffset = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(40, 2));
        ushort tableLen = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(42, 2));

        _output.WriteLine($"=== Leaf Node (Block {blockNum}): Level={level}, KeyCount={keyCount}, TableOff={tableOffset}, TableLen={tableLen} ===");

        if (level > 0)
        {
            // 再帰
            for (uint i = 0; i < Math.Min(keyCount, 3); i++)
            {
                int pPos = (int)(buf.Length - (keyCount * 8) + (i * 8));
                if (pPos < 0 || pPos + 8 > buf.Length) pPos = (int)(buf.Length - 64 + (i * 8));
                ulong nextOid = BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(pPos, 8));
                ulong nextPhys = volOmap.ResolvePaddr(nextOid);
                DumpLeaf(dev, partOffset, nextPhys, volOmap);
            }
            return;
        }

        int tocStart = 56 + tableOffset;

        for (int i = 0; i < Math.Min(keyCount, 20); i++)
        {
            int entryPos = tocStart + (i * 8);
            if (entryPos + 8 > buf.Length) break;

            short keyOff = BinaryPrimitives.ReadInt16LittleEndian(buf.AsSpan(entryPos, 2));
            short keyLen = BinaryPrimitives.ReadInt16LittleEndian(buf.AsSpan(entryPos + 2, 2));
            short valOff = BinaryPrimitives.ReadInt16LittleEndian(buf.AsSpan(entryPos + 4, 2));
            short valLen = BinaryPrimitives.ReadInt16LittleEndian(buf.AsSpan(entryPos + 6, 2));

            int kPos = 56 + tableOffset + tableLen + keyOff;
            int vPos = buf.Length - valOff;

            if (kPos < 0 || kPos + 8 > buf.Length || vPos < 0 || vPos > buf.Length) continue;

            ulong rawKey = BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(kPos, 8));
            ulong objId = rawKey & 0x0FFFFFFFFFFFFFFFL;
            byte recType = (byte)((rawKey >> 60) & 0x0F);

            _output.WriteLine($"TOC #{i}: objId={objId}, recType=0x{recType:X} (KeyLen={keyLen}, ValLen={valLen}, kPos={kPos}, vPos={vPos})");

            string keyHex = BitConverter.ToString(buf, kPos, Math.Min(keyLen > 0 ? keyLen : 16, buf.Length - kPos)).Replace("-", " ");
            string valHex = BitConverter.ToString(buf, vPos, Math.Min(valLen > 0 ? valLen : 32, buf.Length - vPos)).Replace("-", " ");
            _output.WriteLine($"   KeyHex: [{keyHex}]");
            _output.WriteLine($"   ValHex: [{valHex}]");

            if (recType == 0x9) // DirRecord
            {
                string text = Encoding.UTF8.GetString(buf, kPos + 8, Math.Min(keyLen - 8, buf.Length - (kPos + 8))).Replace("\0", "");
                _output.WriteLine($"   DirRecord Text: \"{text}\"");
            }
        }
    }
}
