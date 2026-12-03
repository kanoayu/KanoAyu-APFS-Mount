using System;
using System.IO;
using KanoAyuApfsMount.Core.IO;
using Xunit;
using Xunit.Abstractions;

namespace KanoAyuApfsMount.Tests;

public class OmapBlockDumpTests
{
    private readonly ITestOutputHelper _output;

    public OmapBlockDumpTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public void DumpOmapBlock()
    {
        using var dev = new PhysicalDiskDevice(@"\\.\PHYSICALDRIVE3", true);
        long partOffset = 209735680L;

        // OMAP block = 1157599
        long omapOffset = partOffset + (1157599L * 4096);
        byte[] buf = new byte[4096];
        int read = dev.Read(omapOffset, buf);

        _output.WriteLine($"Read OMAP block {1157599} ({read} bytes from offset {omapOffset})");

        for (int i = 0; i < 128; i += 16)
        {
            string hex = BitConverter.ToString(buf, i, 16).Replace("-", " ");
            _output.WriteLine($"0x{i:X3}: {hex}");
        }

        string magic = $"{(char)buf[32]}{(char)buf[33]}{(char)buf[34]}{(char)buf[35]}";
        uint type = BitConverter.ToUInt32(buf, 24);
        uint subtype = BitConverter.ToUInt32(buf, 28);
        _output.WriteLine($"Magic: \"{magic}\" (0x{BitConverter.ToUInt32(buf, 32):X8}), Type: 0x{type:X8}, SubType: 0x{subtype:X8}");
        
        ulong treeOid = BitConverter.ToUInt64(buf, 48);
        _output.WriteLine($"Tree OID (offset 48): {treeOid} (0x{treeOid:X})");
    }
}
