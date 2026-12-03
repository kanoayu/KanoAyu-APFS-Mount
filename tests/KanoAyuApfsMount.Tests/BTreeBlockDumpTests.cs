using System;
using System.IO;
using KanoAyuApfsMount.Core.IO;
using Xunit;
using Xunit.Abstractions;

namespace KanoAyuApfsMount.Tests;

public class BTreeBlockDumpTests
{
    private readonly ITestOutputHelper _output;

    public BTreeBlockDumpTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public void DumpBTreeBlock()
    {
        using var dev = new PhysicalDiskDevice(@"\\.\PHYSICALDRIVE3", true);
        long partOffset = 209735680L;

        // B-Tree root block = 1157600 (0x11A9E0)
        long btreeOffset = partOffset + (1157600L * 4096);
        byte[] buf = new byte[4096];
        int read = dev.Read(btreeOffset, buf);

        _output.WriteLine($"Read BTree block 1157600 ({read} bytes from offset {btreeOffset})");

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

        _output.WriteLine($"Type: 0x{type:X8}, SubType: 0x{subtype:X8}");
        _output.WriteLine($"Flags: 0x{flags:X4}, Level: {level}, KeyCount: {keyCount}");
        _output.WriteLine($"TableOffset: {tableOffset}, TableLen: {tableLen}");

        // B-Tree Table of Contents
        int tocStart = 56 + tableOffset;
        _output.WriteLine($"TOC Start: {tocStart}");

        for (int i = 0; i < Math.Min(keyCount, 10); i++)
        {
            int entryPos = tocStart + (i * 8);
            short keyOff = BitConverter.ToInt16(buf, entryPos);
            short keyLen = BitConverter.ToInt16(buf, entryPos + 2);
            short valOff = BitConverter.ToInt16(buf, entryPos + 4);
            short valLen = BitConverter.ToInt16(buf, entryPos + 6);

            int kPos = 56 + tableOffset + keyOff;
            int vPos = buf.Length - valOff;

            ulong oid = (kPos >= 0 && kPos + 8 <= buf.Length) ? BitConverter.ToUInt64(buf, kPos) : 0;
            ulong xid = (kPos >= 0 && kPos + 16 <= buf.Length) ? BitConverter.ToUInt64(buf, kPos + 8) : 0;

            ulong paddr = 0;
            if (vPos >= 0 && vPos + 16 <= buf.Length)
            {
                paddr = BitConverter.ToUInt64(buf, vPos + 8);
            }

            _output.WriteLine($"Entry #{i}: KeyOff={keyOff}, ValOff={valOff} -> OID=0x{oid:X} ({oid}), XID=0x{xid:X} => Paddr={paddr} (0x{paddr:X})");
        }
    }
}
