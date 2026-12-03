using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using KanoAyuApfsMount.Core.IO;
using Xunit;
using Xunit.Abstractions;

namespace KanoAyuApfsMount.Tests;

public class ManualOmapParseTests
{
    private readonly ITestOutputHelper _output;

    public ManualOmapParseTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public void ParseVolumeOmapDirectly()
    {
        using var dev = new PhysicalDiskDevice(@"\\.\PHYSICALDRIVE3", true);
        long partOffset = 209735680L;

        // Block 1157158 (Volume OMAP)
        long omapOff = partOffset + (1157158L * 4096);
        byte[] omapBuf = new byte[4096];
        dev.Read(omapOff, omapBuf);

        uint type = BinaryPrimitives.ReadUInt32LittleEndian(omapBuf.AsSpan(24, 4));
        ulong treeOid = BinaryPrimitives.ReadUInt64LittleEndian(omapBuf.AsSpan(48, 8)); // 0x11A828 = 1157160

        _output.WriteLine($"OMAP Type: 0x{type:X8}, TreeOID: 0x{treeOid:X} ({treeOid})");

        var map = new Dictionary<ulong, ulong>();
        ParseBTree(dev, partOffset, treeOid, map, 0);

        _output.WriteLine($"\n=== OMAP 解決完了: マッピング総数={map.Count} ===");
        foreach (var (oid, paddr) in map)
        {
            _output.WriteLine($"  OID 0x{oid:X} ({oid}) => Physical Block {paddr} (0x{paddr:X})");
        }
    }

    private void ParseBTree(PhysicalDiskDevice dev, long partOffset, ulong blockNum, Dictionary<ulong, ulong> map, int depth)
    {
        if (depth > 20 || blockNum == 0) return;

        long nodeOff = partOffset + (long)(blockNum * 4096);
        byte[] nodeBuf = new byte[4096];
        dev.Read(nodeOff, nodeBuf);

        uint type = BinaryPrimitives.ReadUInt32LittleEndian(nodeBuf.AsSpan(24, 4));
        ushort flags = BinaryPrimitives.ReadUInt16LittleEndian(nodeBuf.AsSpan(32, 2));
        ushort level = BinaryPrimitives.ReadUInt16LittleEndian(nodeBuf.AsSpan(34, 2));
        uint keyCount = BinaryPrimitives.ReadUInt32LittleEndian(nodeBuf.AsSpan(36, 4));

        _output.WriteLine($"[Level {level}] Node #{blockNum}: Flags=0x{flags:X4}, KeyCount={keyCount}");

        bool isLeaf = (flags & 0x0002) != 0 || level == 0;

        int keySize = 16; // omap_key_t (oid 8, xid 8)
        int valSize = 16; // omap_val_t (flags 4, size 4, paddr 8)
        int keysStart = 56;

        for (uint i = 0; i < keyCount; i++)
        {
            int kPos = keysStart + (int)(i * keySize);
            int vPos = nodeBuf.Length - (int)((i + 1) * valSize);

            if (kPos + 8 > nodeBuf.Length || vPos < 0 || vPos + 16 > nodeBuf.Length) break;

            ulong oid = BinaryPrimitives.ReadUInt64LittleEndian(nodeBuf.AsSpan(kPos, 8));

            if (isLeaf)
            {
                ulong paddr = BinaryPrimitives.ReadUInt64LittleEndian(nodeBuf.AsSpan(vPos + 8, 8));
                map[oid] = paddr;
            }
            else
            {
                ulong childBlock = BinaryPrimitives.ReadUInt64LittleEndian(nodeBuf.AsSpan(vPos, 8));
                _output.WriteLine($"  Non-Leaf -> Child OID/Block 0x{childBlock:X} ({childBlock})");
                ParseBTree(dev, partOffset, childBlock, map, depth + 1);
            }
        }
    }
}
