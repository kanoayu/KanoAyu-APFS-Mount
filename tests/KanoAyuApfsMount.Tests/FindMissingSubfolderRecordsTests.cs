using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using KanoAyuApfsMount.Core.IO;
using Xunit;
using Xunit.Abstractions;

namespace KanoAyuApfsMount.Tests;

public class FindMissingSubfolderRecordsTests
{
    private readonly ITestOutputHelper _output;

    public FindMissingSubfolderRecordsTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public void ScanForSubfolderChildren()
    {
        var disks = DriveEnumerator.GetPhysicalDisks();
        var target = disks.Find(d => d.Model.Contains("SSPS") || d.Model.Contains("I-O DATA") || d.SizeInBytes > 900L * 1024 * 1024 * 1024);
        if (target == null) return;

        using var dev = new PhysicalDiskDevice(target.DeviceId, true);
        long partOffset = 209735680L;

        _output.WriteLine("=== メタデータ領域（チェックポイントおよびブロック 1000000〜1200000）の全B-Treeノードスキャン ===");

        ulong[] targetParents = [147, 669015, 425908, 142, 148, 143, 144, 554057, 2805, 136, 466109, 137, 535156, 575088];
        var foundChildren = new Dictionary<ulong, List<(ulong childId, string name, ulong blockNum)>>();

        byte[] buf = new byte[4096];
        int btreeCount = 0;

        // ボリューム周辺（ブロック 1150000 〜 1180000）をスキャン
        for (ulong blk = 1150000; blk <= 1180000; blk++)
        {
            long off = partOffset + (long)(blk * 4096);
            int read = dev.Read(off, buf);
            if (read < 4096) break;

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

            btreeCount++;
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

                if (recType == 0x9 && targetParents.Contains(objId))
                {
                    ushort nameLen = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(kPos + 8, 2));
                    int namePos = kPos + 12;
                    int actualLen = Math.Min((int)nameLen, buf.Length - namePos);
                    if (keyLen > 12) actualLen = Math.Min(actualLen, keyLen - 12);

                    if (actualLen > 0)
                    {
                        string name = Encoding.UTF8.GetString(buf, namePos, actualLen).TrimEnd('\0');
                        ulong childId = BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(vPos, 8));

                        if (!foundChildren.TryGetValue(objId, out var list))
                        {
                            list = new List<(ulong, string, ulong)>();
                            foundChildren[objId] = list;
                        }
                        list.Add((childId, name, blk));
                    }
                }
            }
        }

        _output.WriteLine($"スキャン完了: BTreeリーフノード数={btreeCount}, ヒットした親フォルダー数={foundChildren.Count}");
        foreach (var (parent, children) in foundChildren)
        {
            _output.WriteLine($"\n📁 Folder #{parent} ({children.Count} children found in blocks):");
            foreach (var c in children.Take(15))
            {
                _output.WriteLine($"   -> Child #{c.childId}: \"{c.name}\" (at Block {c.blockNum})");
            }
        }
    }
}
