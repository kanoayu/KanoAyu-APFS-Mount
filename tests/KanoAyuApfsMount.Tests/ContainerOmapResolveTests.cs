using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using KanoAyuApfsMount.Core.IO;
using KanoAyuApfsMount.Core.Parser;
using Xunit;
using Xunit.Abstractions;

namespace KanoAyuApfsMount.Tests;

public class ContainerOmapResolveTests
{
    private readonly ITestOutputHelper _output;

    public ContainerOmapResolveTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public void ResolveVolOmapViaContainerOmap()
    {
        using var dev = new PhysicalDiskDevice(@"\\.\PHYSICALDRIVE3", true);
        long partOffset = 209735680L;

        // Container OMAP: Block 1157599
        var containerOmap = new ApfsObjectMap(dev, partOffset, 4096, 1157599);
        bool cOk = containerOmap.Initialize();
        _output.WriteLine($"Container OMAP Init: {cOk}");

        // Volume Superblock: Block 1157592 (OID 0x402)
        // Vol OMAP OID: 0x11A826
        ulong volOmapPhys = containerOmap.ResolvePaddr(0x11A826);
        _output.WriteLine($"Vol OMAP OID 0x11A826 resolved to Block: {volOmapPhys} (0x{volOmapPhys:X})");

        // そのブロックを読み込み
        byte[] omapBuf = new byte[4096];
        long off = partOffset + (long)(volOmapPhys * 4096);
        dev.Read(off, omapBuf);

        uint type = BinaryPrimitives.ReadUInt32LittleEndian(omapBuf.AsSpan(24, 4));
        ulong treeOid = BinaryPrimitives.ReadUInt64LittleEndian(omapBuf.AsSpan(48, 8));
        _output.WriteLine($"Vol OMAP: Type=0x{type:X8}, TreeOID=0x{treeOid:X} ({treeOid})");

        // TreeOID をコンテナOMAPまたは直接解決
        ulong treePhys = containerOmap.ResolvePaddr(treeOid);
        _output.WriteLine($"TreeOID 0x{treeOid:X} resolved to Block: {treePhys}");

        byte[] treeBuf = new byte[4096];
        long treeOff = partOffset + (long)(treePhys * 4096);
        dev.Read(treeOff, treeBuf);

        uint treeType = BinaryPrimitives.ReadUInt32LittleEndian(treeBuf.AsSpan(24, 4));
        ushort flags = BinaryPrimitives.ReadUInt16LittleEndian(treeBuf.AsSpan(32, 2));
        ushort level = BinaryPrimitives.ReadUInt16LittleEndian(treeBuf.AsSpan(34, 2));
        uint keyCount = BinaryPrimitives.ReadUInt32LittleEndian(treeBuf.AsSpan(36, 4));

        _output.WriteLine($"Tree Root Node: Type=0x{treeType:X8}, Flags=0x{flags:X4}, Level={level}, KeyCount={keyCount}");

        // Vol OMAP のインスタンスを作成して OID 0x404 (RootTree) を解決！
        var volOmap = new ApfsObjectMap(dev, partOffset, 4096, volOmapPhys);
        bool vOk = volOmap.Initialize();
        _output.WriteLine($"Vol OMAP Init: {vOk}");

        ulong rootTreePhys = volOmap.ResolvePaddr(0x404);
        _output.WriteLine($"*** RootTree OID 0x404 resolved via Vol OMAP to Block: {rootTreePhys} ***");

        byte[] rootBuf = new byte[4096];
        dev.Read(partOffset + (long)(rootTreePhys * 4096), rootBuf);
        uint rType = BinaryPrimitives.ReadUInt32LittleEndian(rootBuf.AsSpan(24, 4));
        ushort rFlags = BinaryPrimitives.ReadUInt16LittleEndian(rootBuf.AsSpan(32, 2));
        ushort rLevel = BinaryPrimitives.ReadUInt16LittleEndian(rootBuf.AsSpan(34, 2));
        uint rKeyCount = BinaryPrimitives.ReadUInt32LittleEndian(rootBuf.AsSpan(36, 4));
        _output.WriteLine($"*** RootTree Block: Type=0x{rType:X8}, Flags=0x{rFlags:X4}, Level={rLevel}, KeyCount={rKeyCount} ***");
    }
}
