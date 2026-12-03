using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using KanoAyuApfsMount.Core.IO;
using KanoAyuApfsMount.Core.Parser;
using Xunit;

namespace KanoAyuApfsMount.Tests;

public class TreeTraverseDumpTests
{
    [Fact]
    public void DumpTreeDirRecords()
    {
        var disks = DriveEnumerator.GetPhysicalDisks();
        var target = disks.Find(d => d.Model.Contains("SSPS") || d.Model.Contains("I-O DATA") || d.SizeInBytes > 900L * 1024 * 1024 * 1024);
        if (target == null) return;

        using var dev = new PhysicalDiskDevice(target.DeviceId, true);
        long partOffset = 209735680L;

        using var sw = new StreamWriter(@"d:\Org_Apps\KanoAyu APFS Mount\treedump_out.txt", false, Encoding.UTF8);

        // OMAP
        var volOmap = new ApfsObjectMap(dev, partOffset, 4096, 1157158);
        volOmap.Initialize();

        var visited = new HashSet<ulong>();
        TraverseBlockDump(dev, partOffset, 1157160, volOmap, visited, sw, 0);
    }

    private void TraverseBlockDump(
        PhysicalDiskDevice dev,
        long partOffset,
        ulong blockNum,
        ApfsObjectMap volOmap,
        HashSet<ulong> visited,
        StreamWriter sw,
        int depth)
    {
        if (blockNum == 0 || !visited.Add(blockNum) || depth > 20) return;

        byte[] buf = new byte[4096];
        long off = partOffset + (long)(blockNum * 4096);
        dev.Read(off, buf);

        uint type = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(24, 4));
        uint rawType = type & 0xFFFF;
        if (rawType != 2 && rawType != 3) return;

        ushort flags = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(32, 2));
        ushort level = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(34, 2));
        uint keyCount = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(36, 4));
        ushort tableOffset = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(40, 2));
        ushort tableLen = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(42, 2));

        bool isLeaf = (flags & 0x0002) != 0 || level == 0;

        if (!isLeaf)
        {
            for (int p = buf.Length - 16; p >= 56; p -= 8)
            {
                ulong childOid = BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(p, 8));
                if (childOid > 0 && childOid < 200000000)
                {
                    ulong childBlock = volOmap.ResolvePaddr(childOid);
                    TraverseBlockDump(dev, partOffset, childBlock, volOmap, visited, sw, depth + 1);
                }
            }
            return;
        }

        // リーフ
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
            ulong objId = rawKey & 0x0FFFFFFFFFFFFFFFL;

            if (recType == 0x9) // DirRecord
            {
                string keyHex = BitConverter.ToString(buf, kPos, Math.Min((int)keyLen, buf.Length - kPos)).Replace("-", " ");
                ulong childId = (vPos + 8 <= buf.Length) ? BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(vPos, 8)) : 0;

                sw.WriteLine($"[DirRecord Block {blockNum}, Entry #{i}]: ParentId=#{objId}, ChildId=#{childId}, KeyLen={keyLen}");
                sw.WriteLine($"  KeyHex: [{keyHex}]");

                for (int o = 8; o <= 16; o++)
                {
                    int len = Math.Min((int)keyLen - o, buf.Length - (kPos + o));
                    if (kPos + o < buf.Length && len > 0)
                    {
                        string s = Encoding.UTF8.GetString(buf, kPos + o, len).TrimEnd('\0');
                        sw.WriteLine($"    +{o}: \"{s}\"");
                    }
                }
            }
            else if (recType == 0x3) // Inode
            {
                ulong parentId = (vPos + 8 <= buf.Length) ? BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(vPos, 8)) : 0;
                uint mode = (vPos + 64 <= buf.Length) ? BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(vPos + 60, 4)) : 0;
                sw.WriteLine($"[Inode Block {blockNum}, Entry #{i}]: InodeId=#{objId}, ParentId=#{parentId}, Mode=0x{mode:X4}");
            }
        }
    }
}
