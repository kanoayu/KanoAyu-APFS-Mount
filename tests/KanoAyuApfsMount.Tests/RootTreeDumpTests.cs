using System;
using System.IO;
using KanoAyuApfsMount.Core.IO;
using Xunit;
using Xunit.Abstractions;

namespace KanoAyuApfsMount.Tests;

public class RootTreeDumpTests
{
    private readonly ITestOutputHelper _output;

    public RootTreeDumpTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public void DumpRootTreeNode()
    {
        using var dev = new PhysicalDiskDevice(@"\\.\PHYSICALDRIVE3", true);
        long partOffset = 209735680L;

        // Block 1157158 (Root Tree)
        long off = partOffset + (1157158L * 4096);
        byte[] buf = new byte[4096];
        dev.Read(off, buf);

        _output.WriteLine($"=== Root Tree Node (Block 1157158) ===");
        for (int i = 0; i < 256; i += 16)
        {
            string hex = BitConverter.ToString(buf, i, 16).Replace("-", " ");
            _output.WriteLine($"0x{i:X3}: {hex}");
        }

        uint type = BitConverter.ToUInt32(buf, 24);
        uint subtype = BitConverter.ToUInt32(buf, 28);
        ushort flags = BitConverter.ToUInt16(buf, 32);
        ushort level = BitConverter.ToUInt16(buf, 34);
        uint keyCount = BitConverter.ToUInt32(buf, 36);
        ushort tableOffset = BitConverter.ToUInt16(buf, 40);
        ushort tableLen = BitConverter.ToUInt16(buf, 42);

        _output.WriteLine($"Type: 0x{type:X8}, SubType: 0x{subtype:X8}, Flags: 0x{flags:X4}, Level: {level}, KeyCount: {keyCount}");
        _output.WriteLine($"TableOffset: {tableOffset}, TableLen: {tableLen}");

        // 末尾もダンプ
        _output.WriteLine("=== 末尾 0xE00 - 0x1000 ===");
        for (int i = 4096 - 512; i < 4096; i += 16)
        {
            string hex = BitConverter.ToString(buf, i, 16).Replace("-", " ");
            string ascii = System.Text.Encoding.ASCII.GetString(buf, i, 16).Replace("\0", ".");
            _output.WriteLine($"0x{i:X3}: {hex} | {ascii}");
        }
    }
}
