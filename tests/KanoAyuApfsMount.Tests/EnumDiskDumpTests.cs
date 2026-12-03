using System;
using System.Buffers.Binary;
using System.IO;
using System.Text;
using KanoAyuApfsMount.Core.IO;
using Xunit;
using Xunit.Abstractions;

namespace KanoAyuApfsMount.Tests;

public class EnumDiskDumpTests
{
    private readonly ITestOutputHelper _output;

    public EnumDiskDumpTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public void TestEnumAndDump()
    {
        var disks = DriveEnumerator.GetPhysicalDisks();
        _output.WriteLine($"Disks Count: {disks.Count}");
        foreach (var d in disks)
        {
            _output.WriteLine($"Disk: {d.DeviceId}, Model: {d.Model}, Size: {d.SizeInBytes} ({d.FormattedSize})");
        }

        foreach (var d in disks)
        {
            if (d.SizeInBytes < 100L * 1024 * 1024 * 1024) continue;

            using var dev = new PhysicalDiskDevice(d.DeviceId, true);
            var parts = PartitionScanner.ScanPartitions(dev);
            _output.WriteLine($"Disk {d.DeviceId} has {parts.Count} APFS partitions");

            foreach (var p in parts)
            {
                _output.WriteLine($"  Part #{p.PartitionIndex}: Start={p.StartOffset}, Size={p.SizeInBytes}");

                // スキャン
                byte[] buf = new byte[4096];
                int drecCount = 0;
                for (ulong blk = 1; blk <= 500; blk++)
                {
                    long off = p.StartOffset + (long)(blk * 4096);
                    dev.Read(off, buf);

                    uint type = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(24, 4));
                    uint rawType = type & 0xFFFF;
                    if (rawType != 2 && rawType != 3) continue;

                    ushort flags = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(32, 2));
                    ushort level = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(34, 2));
                    uint keyCount = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(36, 4));
                    ushort tableOffset = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(40, 2));
                    ushort tableLen = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(42, 2));

                    if ((flags & 0x0002) == 0 && level > 0) continue;

                    int tocStart = 56 + tableOffset;
                    for (int i = 0; i < keyCount; i++)
                    {
                        int entryPos = tocStart + (i * 8);
                        if (entryPos + 8 > buf.Length) break;

                        short keyOff = BinaryPrimitives.ReadInt16LittleEndian(buf.AsSpan(entryPos, 2));
                        short keyLen = BinaryPrimitives.ReadInt16LittleEndian(buf.AsSpan(entryPos + 2, 2));
                        short valOff = BinaryPrimitives.ReadInt16LittleEndian(buf.AsSpan(entryPos + 4, 2));
                        short valLen = BinaryPrimitives.ReadInt16LittleEndian(buf.AsSpan(entryPos + 6, 2));

                        int kPos = 56 + tableOffset + tableLen + keyOff;
                        int vPos = buf.Length - valOff;

                        if (kPos < 0 || kPos + 8 > buf.Length || vPos < 0 || vPos > buf.Length)
                        {
                            kPos = 56 + tableOffset + keyOff;
                            if (kPos < 0 || kPos + 8 > buf.Length) continue;
                        }

                        ulong rawKey = BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(kPos, 8));
                        byte recType = (byte)((rawKey >> 60) & 0x0F);

                        if (recType == 0x9) // DirRecord
                        {
                            ulong parentId = rawKey & 0x0FFFFFFFFFFFFFFFL;
                            ulong childId = (vPos + 8 <= buf.Length) ? BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(vPos, 8)) : 0;

                            string keyHex = BitConverter.ToString(buf, kPos, Math.Min((int)keyLen, buf.Length - kPos)).Replace("-", " ");
                            _output.WriteLine($"[Blk {blk}, #{i}]: ParentId=#{parentId}, ChildId=#{childId}, KeyLen={keyLen}");
                            _output.WriteLine($"  KeyHex: [{keyHex}]");

                            for (int offTest = 8; offTest <= 16; offTest++)
                            {
                                if (kPos + offTest < buf.Length)
                                {
                                    string s = Encoding.UTF8.GetString(buf, kPos + offTest, Math.Min(keyLen - offTest, buf.Length - (kPos + offTest))).TrimEnd('\0');
                                    _output.WriteLine($"    +{offTest}: \"{s}\"");
                                }
                            }

                            drecCount++;
                            if (drecCount >= 20) break;
                        }
                    }

                    if (drecCount >= 20) break;
                }
            }
        }
    }
}
