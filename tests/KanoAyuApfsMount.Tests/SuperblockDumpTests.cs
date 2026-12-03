using System;
using System.IO;
using KanoAyuApfsMount.Core.IO;
using Xunit;
using Xunit.Abstractions;

namespace KanoAyuApfsMount.Tests;

public class SuperblockDumpTests
{
    private readonly ITestOutputHelper _output;

    public SuperblockDumpTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public void DumpApfsSuperblock()
    {
        using var dev = new PhysicalDiskDevice(@"\\.\PHYSICALDRIVE3", true);
        long offset = 209735680L; // Partition 2
        byte[] buf = new byte[4096];
        int read = dev.Read(offset, buf);

        _output.WriteLine($"Read {read} bytes from offset {offset}");

        for (int i = 0; i < 512; i += 16)
        {
            string hex = BitConverter.ToString(buf, i, 16).Replace("-", " ");
            _output.WriteLine($"0x{i:X3}: {hex}");
        }

        // Object Header:
        // 0x00: Checksum (8 bytes)
        // 0x08: Oid (8 bytes)
        // 0x10: Xid (8 bytes)
        // 0x18: Type (4 bytes), SubType (4 bytes)
        // 0x20: Magic "NXSB" (4 bytes)
        
        ulong omapOid = BitConverter.ToUInt64(buf, 160);
        _output.WriteLine($"Offset 160 (ulong): 0x{omapOid:X16}");

        ulong omapOid168 = BitConverter.ToUInt64(buf, 168);
        _output.WriteLine($"Offset 168 (ulong): 0x{omapOid168:X16}");

        // Scan non-zero ulongs between 0x90 and 0x200
        for (int i = 144; i <= 384; i += 8)
        {
            ulong val = BitConverter.ToUInt64(buf, i);
            uint val32 = BitConverter.ToUInt32(buf, i);
            _output.WriteLine($"Offset {i} (0x{i:X3}): ulong=0x{val:X16} (dec={val}), uint=0x{val32:X8} (dec={val32})");
        }
    }
}
