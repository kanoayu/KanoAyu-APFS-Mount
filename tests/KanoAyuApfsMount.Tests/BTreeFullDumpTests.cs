using System;
using System.IO;
using KanoAyuApfsMount.Core.IO;
using Xunit;
using Xunit.Abstractions;

namespace KanoAyuApfsMount.Tests;

public class BTreeFullDumpTests
{
    private readonly ITestOutputHelper _output;

    public BTreeFullDumpTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public void DumpBTreeFull()
    {
        using var dev = new PhysicalDiskDevice(@"\\.\PHYSICALDRIVE3", true);
        long partOffset = 209735680L;

        // B-Tree root block = 1157600 (0x11A9E0)
        long btreeOffset = partOffset + (1157600L * 4096);
        byte[] buf = new byte[4096];
        dev.Read(btreeOffset, buf);

        _output.WriteLine("=== ブロック先頭 0x000 - 0x100 ===");
        for (int i = 0; i < 256; i += 16)
        {
            string hex = BitConverter.ToString(buf, i, 16).Replace("-", " ");
            _output.WriteLine($"0x{i:X3}: {hex}");
        }

        _output.WriteLine("=== ブロック末尾 0xF00 - 0x1000 ===");
        for (int i = 4096 - 256; i < 4096; i += 16)
        {
            string hex = BitConverter.ToString(buf, i, 16).Replace("-", " ");
            _output.WriteLine($"0x{i:X3}: {hex}");
        }
    }
}
