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

public class CompleteBTreeDeepScanTests
{
    private readonly ITestOutputHelper _output;

    public CompleteBTreeDeepScanTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public void DeepScanAllBTreeNodes()
    {
        using var dev = new PhysicalDiskDevice(@"\\.\PHYSICALDRIVE3", true);
        long partOffset = 209735680L;

        // Volume OMAP: 1157158 (0x11A826)
        var volOmap = new ApfsObjectMap(dev, partOffset, 4096, 1157158);
        volOmap.Initialize();

        // Root Tree: Block 1157160 (0x11A828)
        _output.WriteLine("=== B-Tree 全ノードの再帰的ディープスキャン開始 ===");

        var visitedBlocks = new HashSet<ulong>();
        var allInodes = new Dictionary<ulong, (ulong parent, ulong size, uint mode, string name)>();
        var allDirEntries = new List<(ulong parentId, ulong childId, string name, uint type)>();
        var allExtents = new List<(ulong fileId, ulong logicalOff, ulong physBlock, ulong length)>();

        TraverseBlock(dev, partOffset, 1157160, volOmap, visitedBlocks, allInodes, allDirEntries, allExtents, 0);

        _output.WriteLine($"\n=== スキャン結果サマリー ===");
        _output.WriteLine($"訪問したB-Treeブロック数: {visitedBlocks.Count}");
        _output.WriteLine($"検出されたInode数: {allInodes.Count}");
        _output.WriteLine($"検出されたディレクトリエントリ(ファイル/フォルダ名)数: {allDirEntries.Count}");
        _output.WriteLine($"検出されたファイルエクステント数: {allExtents.Count}");

        _output.WriteLine("\n--- ディレクトリエントリ一覧 (実際のファイル・フォルダ名) ---");
        foreach (var (parent, child, name, type) in allDirEntries)
        {
            _output.WriteLine($"  Parent #{parent} -> Child #{child}: \"{name}\" (Type={type})");
        }

        _output.WriteLine("\n--- Inode一覧 ---");
        foreach (var (id, info) in allInodes)
        {
            _output.WriteLine($"  Inode #{id}: Parent=#{info.parent}, Size={info.size} bytes, Mode=0x{info.mode:X4}, Name=\"{info.name}\"");
        }
    }

    private void TraverseBlock(
        PhysicalDiskDevice dev,
        long partOffset,
        ulong blockNum,
        ApfsObjectMap volOmap,
        HashSet<ulong> visited,
        Dictionary<ulong, (ulong, ulong, uint, string)> inodes,
        List<(ulong, ulong, string, uint)> dirEntries,
        List<(ulong, ulong, ulong, ulong)> extents,
        int depth)
    {
        if (blockNum == 0 || !visited.Add(blockNum) || depth > 20)
        {
            return;
        }

        byte[] buf = new byte[4096];
        long off = partOffset + (long)(blockNum * 4096);
        int read = dev.Read(off, buf);
        if (read < 4096)
        {
            return;
        }

        uint type = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(24, 4));
        uint rawType = type & 0x0000FFFF;
        if (rawType != 2 && rawType != 3)
        {
            return;
        }

        ushort flags = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(32, 2));
        ushort level = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(34, 2));
        uint keyCount = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(36, 4));
        ushort tableOffset = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(40, 2));
        ushort tableLen = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(42, 2));

        bool isLeaf = (flags & 0x0002) != 0 || level == 0;

        _output.WriteLine($"[Level {level}] Block #{blockNum}: KeyCount={keyCount}, isLeaf={isLeaf}, TableOff={tableOffset}, TableLen={tableLen}");

        if (!isLeaf)
        {
            // 中間ノード
            for (uint i = 0; i < keyCount; i++)
            {
                int pPos = (int)(buf.Length - ((i + 1) * 8));
                if (pPos >= 0 && pPos + 8 <= buf.Length)
                {
                    ulong childOid = BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(pPos, 8));
                    if (childOid > 0 && childOid < 0x100000000)
                    {
                        ulong childBlock = volOmap.ResolvePaddr(childOid);
                        TraverseBlock(dev, partOffset, childBlock, volOmap, visited, inodes, dirEntries, extents, depth + 1);
                    }
                }
            }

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
                    if (childOid > 0 && childOid < 0x100000000)
                    {
                        ulong childBlock = volOmap.ResolvePaddr(childOid);
                        TraverseBlock(dev, partOffset, childBlock, volOmap, visited, inodes, dirEntries, extents, depth + 1);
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
            ulong objId = rawKey & 0x0FFFFFFFFFFFFFFFL;
            byte recType = (byte)((rawKey >> 60) & 0x0F);

            // Inode (0x30 = Type 3)
            if (recType == 0x3 && vPos + 84 <= buf.Length)
            {
                ulong parentId = BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(vPos, 8));
                uint mode = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(vPos + 60, 4));
                ulong size = (vPos + 92 <= buf.Length) ? BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(vPos + 84, 8)) : 0;

                string inodeName = string.Empty;
                if (valLen > 92)
                {
                    int xfOff = vPos + 92;
                    if (xfOff + 4 <= buf.Length)
                    {
                        ushort xfFlags = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(xfOff, 2));
                        ushort numXf = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(xfOff + 2, 2));
                        int xfEntryPos = xfOff + 4;
                        int xfDataPos = xfEntryPos + (numXf * 4);

                        for (int x = 0; x < numXf; x++)
                        {
                            if (xfEntryPos + 4 > buf.Length) break;
                            byte xType = buf[xfEntryPos];
                            byte xFlags = buf[xfEntryPos + 1];
                            ushort xLen = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(xfEntryPos + 2, 2));

                            if (xType == 0x01 && xfDataPos + xLen <= buf.Length)
                            {
                                inodeName = Encoding.UTF8.GetString(buf, xfDataPos, xLen).TrimEnd('\0');
                            }

                            xfEntryPos += 4;
                            xfDataPos += (xLen + 7) & ~7;
                        }
                    }
                }

                inodes[objId] = (parentId, size, mode, inodeName);
            }
            // ディレクトリエントリ (0x90 = Type 9)
            else if (recType == 0x9 && kPos + 8 < buf.Length && vPos + 8 <= buf.Length)
            {
                ushort nameLen = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(kPos + 8, 2));
                int namePos = kPos + 10;

                if (namePos + nameLen <= buf.Length && nameLen > 0 && nameLen < 512)
                {
                    string name = Encoding.UTF8.GetString(buf, namePos, nameLen).TrimEnd('\0');
                    ulong childId = BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(vPos, 8));
                    uint dType = (vPos + 10 <= buf.Length) ? (uint)BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(vPos + 8, 2)) : 0;

                    dirEntries.Add((objId, childId, name, dType));
                }
            }
            // ファイルエクステント (0x80 = Type 8)
            else if (recType == 0x8 && kPos + 16 <= buf.Length && vPos + 16 <= buf.Length)
            {
                ulong logicalOff = BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(kPos + 8, 8));
                ulong lenAndFlags = BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(vPos, 8));
                ulong physBlock = BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(vPos + 8, 8));
                ulong len = lenAndFlags & 0x00FFFFFFFFFFFFFFL;

                extents.Add((objId, logicalOff, physBlock, len));
            }
        }
    }
}
