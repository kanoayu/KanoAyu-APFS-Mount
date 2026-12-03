using System;
using System.Buffers.Binary;
using System.IO;
using System.Text;
using KanoAyuApfsMount.Core.IO;
using Xunit;

namespace KanoAyuApfsMount.Tests;

public class AbsoluteFileDumpTests
{
    [Fact]
    public void DumpToFile()
    {
        var disks = DriveEnumerator.GetPhysicalDisks();
        var target = disks.Find(d => d.Model.Contains("SSPS") || d.Model.Contains("I-O DATA") || d.SizeInBytes > 900L * 1024 * 1024 * 1024);
        if (target == null) return;

        using var dev = new PhysicalDiskDevice(target.DeviceId, true);
        long partOffset = 209735680L;
        byte[] buf = new byte[4096];
        int count = 0;

        using var sw = new StreamWriter(@"d:\Org_Apps\KanoAyu APFS Mount\dirdump_out.txt", false, Encoding.UTF8);

        for (ulong blk = 1; blk <= 500; blk++)
        {
            long off = partOffset + (long)(blk * 4096);
            dev.Read(off, buf);

            uint type = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(24, 4));
            uint rawType = type & 0xFFFF;
            if (rawType != 2 && rawType != 3) continue;

            ushort flags = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(32, 2));
            ushort level = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(34, 2));
            uint keyCount = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(36, 4));
            ushort tableOffset = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(40, 2));
            ushort tableLen = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(42, 2));

            bool isLeaf = (flags & 0x0002) != 0 || level == 0;
            if (!isLeaf) continue;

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

                if (recType == 0x9)
                {
                    ulong parentId = rawKey & 0x0FFFFFFFFFFFFFFFL;
                    ulong childId = (vPos + 8 <= buf.Length) ? BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(vPos, 8)) : 0;

                    string keyHex = BitConverter.ToString(buf, kPos, Math.Min((int)keyLen, buf.Length - kPos)).Replace("-", " ");
                    sw.WriteLine($"[Blk {blk}, TOC #{i}]: ParentId=#{parentId}, ChildId=#{childId}, KeyLen={keyLen}");
                    sw.WriteLine($"  KeyHex: [{keyHex}]");

                    for (int o = 8; o <= 16; o++)
                    {
                        if (kPos + o < buf.Length)
                        {
                            string s = Encoding.UTF8.GetString(buf, kPos + o, Math.Min(keyLen - o, buf.Length - (kPos + o))).TrimEnd('\0');
                            sw.WriteLine($"    +{o}: \"{s}\"");
                        }
                    }

                    count++;
                    if (count >= 15) return;
                }
            }
        }
    }
}
