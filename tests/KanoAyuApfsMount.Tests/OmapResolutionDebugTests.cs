using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using KanoAyuApfsMount.Core.IO;
using Xunit;
using Xunit.Abstractions;

namespace KanoAyuApfsMount.Tests;

public class OmapResolutionDebugTests
{
    private readonly ITestOutputHelper _output;

    public OmapResolutionDebugTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public void ResolveRootTreeOidViaOmap()
    {
        var disks = DriveEnumerator.GetPhysicalDisks();
        var target = disks.Find(d => d.Model.Contains("SSPS") || d.Model.Contains("I-O DATA") || d.SizeInBytes > 900L * 1024 * 1024 * 1024);
        if (target == null) return;

        using var dev = new PhysicalDiskDevice(target.DeviceId, true);
        long partOffset = 209735680L;
        byte[] buf = new byte[4096];

        // Latest APSB: block 1172944, omapOid=0x11A814 (1157140)
        ulong omapBlock = 1157140;
        _output.WriteLine($"=== Reading Volume OMAP at block {omapBlock} ===");

        long omapOff = partOffset + (long)(omapBlock * 4096);
        dev.Read(omapOff, buf);

        uint type = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(24, 4));
        _output.WriteLine($"OMAP block type: 0x{type:X8} (raw type = 0x{type & 0xFFFF:X})");

        // Check if it's all zeros
        bool allZero = true;
        for (int i = 0; i < 256; i++) { if (buf[i] != 0) { allZero = false; break; } }
        _output.WriteLine($"All zeros in first 256 bytes: {allZero}");

        if (!allZero)
        {
            // OMAP header fields
            ushort flags = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(32, 2));
            uint snapCount = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(36, 4));
            uint treeType = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(40, 4));
            ulong treeOid = BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(48, 8));
            _output.WriteLine($"OMAP treeOid: {treeOid} (0x{treeOid:X})");
            _output.WriteLine($"OMAP flags: 0x{flags:X}, snapCount: {snapCount}, treeType: 0x{treeType:X}");

            // Dump first 128 bytes
            _output.WriteLine($"\nOMAP raw dump:");
            for (int o = 0; o < 128; o += 8)
            {
                ulong val = BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(o, 8));
                _output.WriteLine($"  +{o,3}: 0x{val:X16}");
            }

            // Try to read the OMAP B-tree root
            if (treeOid > 0 && treeOid < 300000000)
            {
                _output.WriteLine($"\n=== Reading OMAP B-Tree root at block {treeOid} ===");
                long treeOff = partOffset + (long)(treeOid * 4096);
                dev.Read(treeOff, buf);

                uint tType = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(24, 4));
                ushort tFlags = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(32, 2));
                ushort tLevel = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(34, 2));
                uint tKeyCount = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(36, 4));
                ushort tTableOff = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(40, 2));
                ushort tTableLen = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(42, 2));

                _output.WriteLine($"  type: 0x{tType:X8}, flags: 0x{tFlags:X}, level: {tLevel}, keyCount: {tKeyCount}");
                _output.WriteLine($"  tableOffset: {tTableOff}, tableLen: {tTableLen}");

                bool isLeaf = (tFlags & 0x0002) != 0 || tLevel == 0;
                bool isFixedKV = (tFlags & 0x0004) != 0;
                _output.WriteLine($"  isLeaf: {isLeaf}, isFixedKV: {isFixedKV}");

                if (isLeaf && isFixedKV)
                {
                    // OMAP leaf with fixed KV: key = omap_key_t (oid:8 + xid:8 = 16 bytes), val = omap_val_t (flags:4 + size:4 + paddr:8 = 16 bytes)
                    // TOC entries for fixed KV are key_offset(2) + val_offset(2) = 4 bytes each
                    int tocStart = 56;
                    int kvAreaStart = 56 + tTableOff + tTableLen;

                    _output.WriteLine($"\n  === OMAP leaf entries (looking for OID 0x404=1028) ===");
                    for (uint i = 0; i < tKeyCount && i < 100; i++)
                    {
                        // Fixed KV: key is 16 bytes (oid + xid), val is 16 bytes (flags + size + paddr)
                        int keyPos = kvAreaStart + (int)(i * 16);
                        int valPos = buf.Length - (int)((i + 1) * 16);

                        if (keyPos + 16 > buf.Length || valPos < 0 || valPos + 16 > buf.Length) break;

                        ulong oid = BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(keyPos, 8));
                        ulong xid = BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(keyPos + 8, 8));
                        uint vFlags = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(valPos, 4));
                        uint vSize = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(valPos + 4, 4));
                        ulong paddr = BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(valPos + 8, 8));

                        if (oid == 0x404 || i < 5 || oid > 0)
                        {
                            _output.WriteLine($"    [{i}] OID=0x{oid:X} xid={xid} -> paddr={paddr} (0x{paddr:X}), size={vSize}, flags=0x{vFlags:X}");
                        }
                    }

                    // Also try TOC-based approach
                    _output.WriteLine($"\n  === Using TOC entries ===");
                    for (uint i = 0; i < Math.Min(tKeyCount, 20u); i++)
                    {
                        int tocPos = 56 + (int)(i * 4);
                        if (tocPos + 4 > buf.Length) break;

                        short kOff = BinaryPrimitives.ReadInt16LittleEndian(buf.AsSpan(tocPos, 2));
                        short vOff = BinaryPrimitives.ReadInt16LittleEndian(buf.AsSpan(tocPos + 2, 2));

                        int kp = 56 + tTableOff + tTableLen + kOff;
                        int vp = buf.Length - vOff;

                        if (kp + 16 > buf.Length || vp < 0 || vp + 16 > buf.Length) continue;

                        ulong oid = BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(kp, 8));
                        ulong xid = BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(kp + 8, 8));
                        uint vFlags = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(vp, 4));
                        uint vSize = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(vp + 4, 4));
                        ulong paddr = BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(vp + 8, 8));

                        _output.WriteLine($"    TOC[{i}] k={kOff},v={vOff}: OID=0x{oid:X} xid={xid} -> paddr=0x{paddr:X} ({paddr}), size={vSize}");
                    }
                }
            }
        }

        // Also try all OMAP blocks from the different APSB snapshots
        ulong[] omapCandidates = [1157140, 1169003, 1167244, 1172799];
        foreach (var oBlk in omapCandidates)
        {
            dev.Read(partOffset + (long)(oBlk * 4096), buf);
            uint oType = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(24, 4));
            bool oz = true;
            for (int i = 0; i < 64; i++) { if (buf[i] != 0) { oz = false; break; } }
            _output.WriteLine($"\n--- OMAP candidate block {oBlk}: type=0x{oType:X8}, allZero={oz}");
        }
    }
}
