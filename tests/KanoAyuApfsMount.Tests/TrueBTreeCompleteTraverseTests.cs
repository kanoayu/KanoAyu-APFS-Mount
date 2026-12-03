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

public class TrueBTreeCompleteTraverseTests
{
    private readonly ITestOutputHelper _output;

    public TrueBTreeCompleteTraverseTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public void TraverseCompleteBTreeViaTOC()
    {
        var disks = DriveEnumerator.GetPhysicalDisks();
        var target = disks.Find(d => d.Model.Contains("SSPS") || d.Model.Contains("I-O DATA") || d.SizeInBytes > 900L * 1024 * 1024 * 1024);
        if (target == null) return;

        using var dev = new PhysicalDiskDevice(target.DeviceId, true);
        long partOffset = 209735680L;

        var volOmap = new ApfsObjectMap(dev, partOffset, 4096, 1157158);
        volOmap.Initialize();

        var visited = new HashSet<ulong>();
        var parentMap = new Dictionary<ulong, List<(ulong childId, string name, uint type)>>();
        var inodes = new Dictionary<ulong, (ulong parent, ulong size, uint mode)>();

        TraverseNodeViaToc(dev, partOffset, 1157160, volOmap, visited, parentMap, inodes, 0);

        _output.WriteLine($"\n=== B-Tree完全走査完了 ===");
        _output.WriteLine($"訪問ノード数: {visited.Count}");
        _output.WriteLine($"発見された親ディレクトリ数: {parentMap.Count}");
        _output.WriteLine($"発見されたInode数: {inodes.Count}");

        // サブフォルダー（147, 669015 等）の直下アイテムを確認！
        ulong[] rootSubFolders = [2, 147, 669015, 425908, 142, 148, 143, 144, 554057, 2805, 136, 466109, 137, 535156, 575088];
        foreach (ulong folderId in rootSubFolders)
        {
            if (parentMap.TryGetValue(folderId, out var children))
            {
                _output.WriteLine($"\n📁 Folder Inode #{folderId} ({children.Count} children):");
                foreach (var c in children.Take(10))
                {
                    _output.WriteLine($"   -> [{ (c.type == 4 ? "DIR" : "FILE") }] #{c.childId}: \"{c.name}\"");
                }
            }
            else
            {
                _output.WriteLine($"\n📁 Folder Inode #{folderId}: 子レコード無し");
            }
        }
    }

    private void TraverseNodeViaToc(
        PhysicalDiskDevice dev,
        long partOffset,
        ulong blockNum,
        ApfsObjectMap volOmap,
        HashSet<ulong> visited,
        Dictionary<ulong, List<(ulong, string, uint)>> parentMap,
        Dictionary<ulong, (ulong, ulong, uint)> inodes,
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
            // 中間ノード: TOCの各エントリから子ノードポインタを取得
            int tocStart = 56 + tableOffset;
            for (int i = 0; i < keyCount; i++)
            {
                int entryPos = tocStart + (i * 8);
                if (entryPos + 8 > buf.Length) break;

                short valOff = BinaryPrimitives.ReadInt16LittleEndian(buf.AsSpan(entryPos + 4, 2));
                int vPos = buf.Length - valOff;

                if (vPos >= 0 && vPos + 8 <= buf.Length)
                {
                    ulong childOid = BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(vPos, 8));
                    if (childOid > 0 && childOid < 200000000)
                    {
                        ulong childBlock = volOmap.ResolvePaddr(childOid);
                        TraverseNodeViaToc(dev, partOffset, childBlock, volOmap, visited, parentMap, inodes, depth + 1);
                    }
                }
            }

            // 固定長KV中間ノード対応: ブロック末尾からのポインタ
            for (uint i = 0; i < keyCount; i++)
            {
                int pPos = buf.Length - (int)((i + 1) * 8);
                if (pPos >= 0 && pPos + 8 <= buf.Length)
                {
                    ulong childOid = BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(pPos, 8));
                    if (childOid > 0 && childOid < 200000000)
                    {
                        ulong childBlock = volOmap.ResolvePaddr(childOid);
                        TraverseNodeViaToc(dev, partOffset, childBlock, volOmap, visited, parentMap, inodes, depth + 1);
                    }
                }
            }

            return;
        }

        // リーフノード
        int leafTocStart = 56 + tableOffset;
        for (int i = 0; i < keyCount; i++)
        {
            int entryPos = leafTocStart + (i * 8);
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

            if (recType == 0x9 && kPos + 12 <= buf.Length && vPos + 8 <= buf.Length)
            {
                ushort nameLen = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(kPos + 8, 2));
                int namePos = kPos + 12;
                int actualLen = Math.Min((int)nameLen, buf.Length - namePos);
                if (keyLen > 12) actualLen = Math.Min(actualLen, keyLen - 12);

                if (actualLen > 0)
                {
                    string name = Encoding.UTF8.GetString(buf, namePos, actualLen).TrimEnd('\0');
                    ulong childId = BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(vPos, 8));
                    uint dType = (vPos + 10 <= buf.Length) ? (uint)BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(vPos + 8, 2)) : 0;

                    if (!parentMap.TryGetValue(objId, out var list))
                    {
                        list = new List<(ulong, string, uint)>();
                        parentMap[objId] = list;
                    }
                    list.Add((childId, name, dType));
                }
            }
            else if (recType == 0x3 && vPos + 84 <= buf.Length)
            {
                ulong parentId = BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(vPos, 8));
                uint mode = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(vPos + 60, 4));
                ulong size = (vPos + 92 <= buf.Length) ? BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(vPos + 84, 8)) : 0;
                inodes[objId] = (parentId, size, mode);
            }
        }
    }
}
