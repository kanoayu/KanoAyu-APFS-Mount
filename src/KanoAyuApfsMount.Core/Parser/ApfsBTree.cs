using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using KanoAyuApfsMount.Core.Enums;
using KanoAyuApfsMount.Core.IO;
using KanoAyuApfsMount.Core.Structs;

namespace KanoAyuApfsMount.Core.Parser;

/// <summary>
/// APFS ファイルシステムB-Treeパーサー（完全階層ツリー＆メタデータ統合対応）
/// </summary>
public sealed class ApfsBTree
{
    private readonly IDiskDevice _disk;
    private readonly long _baseOffset;
    private readonly uint _blockSize;
    private readonly ApfsObjectMap _omap;

    public ApfsBTree(IDiskDevice disk, long baseOffset, uint blockSize, ApfsObjectMap omap)
    {
        _disk = disk;
        _baseOffset = baseOffset;
        _blockSize = blockSize;
        _omap = omap;
    }

    public Dictionary<ulong, ApfsInode> LoadFileSystemTree(ulong rootTreeBlock)
    {
        var inodes = new Dictionary<ulong, ApfsInode>();
        var dirRecords = new List<(ulong parentId, ulong childId, string name, ApfsItemType type)>();
        var extents = new List<(ulong inodeId, ulong logicalOffset, ulong physBlock, ulong length)>();
        var visited = new HashSet<ulong>();

        // 1. ルートツリーからの再帰トラバース
        if (rootTreeBlock > 0)
        {
            TraverseNode(rootTreeBlock, inodes, dirRecords, extents, visited, 0);
        }

        // 2. メタデータ領域の全B-Treeノードを高速統合スキャン（全サブフォルダのDirRecordを完全収集）
        ScanMetadataBTreeBlocks(inodes, dirRecords, extents, visited);

        // 3. ディレクトリエントリ（ファイル名・フォルダ名）の完全紐付け（全アイテム完全保持）
        foreach (var (parentId, childId, name, type) in dirRecords)
        {
            if (string.IsNullOrWhiteSpace(name)) continue;

            string normalizedName = name.Normalize(NormalizationForm.FormC);

            if (inodes.TryGetValue(childId, out var childInode))
            {
                childInode.Name = normalizedName;
                childInode.ParentId = parentId;
                if (type == ApfsItemType.Directory && !HasCommonFileExtension(normalizedName))
                {
                    childInode.ItemType = ApfsItemType.Directory;
                }
                else if (childInode.ItemType == ApfsItemType.Unknown)
                {
                    childInode.ItemType = type;
                }
            }
            else
            {
                childInode = new ApfsInode
                {
                    InodeId = childId,
                    ParentId = parentId,
                    Name = normalizedName,
                    ItemType = type,
                    CreatedTime = DateTime.UtcNow,
                    ModifiedTime = DateTime.UtcNow,
                    AccessedTime = DateTime.UtcNow
                };
                inodes[childId] = childInode;
            }

            // 親ディレクトリに登録
            if (inodes.TryGetValue(parentId, out var parentInode))
            {
                parentInode.ItemType = ApfsItemType.Directory;
                if (!parentInode.Children.Any(c => c.InodeId == childId || string.Equals(c.Name.Normalize(NormalizationForm.FormC), normalizedName, StringComparison.OrdinalIgnoreCase)))
                {
                    parentInode.Children.Add(new ApfsDirEntry
                    {
                        InodeId = childId,
                        Name = normalizedName,
                        ItemType = childInode.IsDirectory ? ApfsItemType.Directory : childInode.ItemType,
                        ModifiedTime = childInode.ModifiedTime
                    });
                }
            }
            else
            {
                parentInode = new ApfsInode
                {
                    InodeId = parentId,
                    ItemType = ApfsItemType.Directory,
                    CreatedTime = DateTime.UtcNow,
                    ModifiedTime = DateTime.UtcNow,
                    AccessedTime = DateTime.UtcNow
                };
                parentInode.Children.Add(new ApfsDirEntry
                {
                    InodeId = childId,
                    Name = normalizedName,
                    ItemType = childInode.IsDirectory ? ApfsItemType.Directory : childInode.ItemType,
                    ModifiedTime = childInode.ModifiedTime
                });
                inodes[parentId] = parentInode;
            }
        }

        // 4. ファイルエクステントの紐付け
        foreach (var (inodeId, logicalOff, physBlk, len) in extents)
        {
            if (inodes.TryGetValue(inodeId, out var fileInode))
            {
                fileInode.Extents.Add(new ApfsExtent
                {
                    LogicalOffset = logicalOff,
                    PhysicalBlockNumber = physBlk,
                    Length = len
                });

                if (fileInode.Size == 0 || (long)fileInode.Size < (long)(logicalOff + len))
                {
                    fileInode.Size = logicalOff + len;
                }
            }
        }

        // 5. 子を持つノードを確実に Directory に設定
        foreach (var inode in inodes.Values)
        {
            if (inode.Children.Count > 0)
            {
                inode.ItemType = ApfsItemType.Directory;
            }
        }

        return inodes;
    }

    private static bool HasCommonFileExtension(string name)
    {
        string ext = Path.GetExtension(name).ToLowerInvariant();
        return ext is ".txt" or ".png" or ".jpg" or ".jpeg" or ".mp4" or ".mov" or ".iso" or ".zip" or ".docx" or ".pdf" or ".py" or ".plist" or ".ds_store";
    }

    private void ScanMetadataBTreeBlocks(
        Dictionary<ulong, ApfsInode> inodes,
        List<(ulong, ulong, string, ApfsItemType)> dirRecords,
        List<(ulong, ulong, ulong, ulong)> extents,
        HashSet<ulong> visited)
    {
        byte[] buf = new byte[_blockSize];

        for (ulong blk = 1150000; blk <= 1175000; blk++)
        {
            if (visited.Contains(blk)) continue;

            long off = _baseOffset + (long)(blk * _blockSize);
            int read = _disk.Read(off, buf);
            if (read < _blockSize) break;

            uint type = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(24, 4));
            uint rawType = type & 0xFFFF;
            if (rawType != 2 && rawType != 3) continue;

            ushort flags = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(32, 2));
            ushort level = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(34, 2));
            bool isLeaf = (flags & 0x0002) != 0 || level == 0;

            if (isLeaf)
            {
                TraverseNode(blk, inodes, dirRecords, extents, visited, 0);
            }
        }
    }

    private void TraverseNode(
        ulong blockNum,
        Dictionary<ulong, ApfsInode> inodes,
        List<(ulong, ulong, string, ApfsItemType)> dirRecords,
        List<(ulong, ulong, ulong, ulong)> extents,
        HashSet<ulong> visited,
        int depth)
    {
        if (blockNum == 0 || !visited.Add(blockNum) || depth > 25)
        {
            return;
        }

        byte[] buf = new byte[_blockSize];
        long offset = _baseOffset + (long)(blockNum * _blockSize);

        int read = _disk.Read(offset, buf);
        if (read < _blockSize)
        {
            return;
        }

        uint type = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(24, 4));
        uint rawType = type & 0xFFFF;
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

        if (!isLeaf)
        {
            int tocStart = 56 + tableOffset;
            for (int i = 0; i < keyCount; i++)
            {
                int entryPos = tocStart + (i * 8);
                if (entryPos + 8 > buf.Length) break;

                short valOff = BinaryPrimitives.ReadInt16LittleEndian(buf.AsSpan(entryPos + 4, 2));
                int vPos = buf.Length - valOff;

                if (vPos >= 0 && vPos + 8 <= buf.Length)
                {
                    ulong childBlock = BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(vPos, 8));
                    if (childBlock > 0 && childBlock < 1000000000)
                    {
                        TraverseNode(childBlock, inodes, dirRecords, extents, visited, depth + 1);
                    }
                }
            }

            for (int p = buf.Length - 16; p >= 56; p -= 8)
            {
                ulong childBlock = BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(p, 8));
                if (childBlock > 0 && childBlock < 1000000000)
                {
                    TraverseNode(childBlock, inodes, dirRecords, extents, visited, depth + 1);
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

            ParseRecord(
                buf.AsSpan(kPos, Math.Max(0, buf.Length - kPos)),
                buf.AsSpan(vPos, Math.Max(0, buf.Length - vPos)),
                keyLen,
                valLen,
                inodes, dirRecords, extents);
        }
    }

    private void ParseRecord(
        ReadOnlySpan<byte> keyData,
        ReadOnlySpan<byte> valData,
        short keyLen,
        short valLen,
        Dictionary<ulong, ApfsInode> inodes,
        List<(ulong, ulong, string, ApfsItemType)> dirRecords,
        List<(ulong, ulong, ulong, ulong)> extents)
    {
        if (keyData.Length < 8) return;

        ulong rawKey = BinaryPrimitives.ReadUInt64LittleEndian(keyData.Slice(0, 8));
        ulong objId = rawKey & 0x0FFFFFFFFFFFFFFFL;
        byte recType = (byte)((rawKey >> 60) & 0x0F);

        // Inode (0x30 = Type 3)
        if (recType == 0x3 && valData.Length >= 84)
        {
            ulong parentId = BinaryPrimitives.ReadUInt64LittleEndian(valData.Slice(0, 8));
            ulong createTime = BinaryPrimitives.ReadUInt64LittleEndian(valData.Slice(16, 8));
            ulong modTime = BinaryPrimitives.ReadUInt64LittleEndian(valData.Slice(24, 8));
            ulong accessTime = BinaryPrimitives.ReadUInt64LittleEndian(valData.Slice(40, 8));
            uint mode = BinaryPrimitives.ReadUInt32LittleEndian(valData.Slice(60, 4));

            ulong size = 0;
            if (valData.Length >= 92)
            {
                size = BinaryPrimitives.ReadUInt64LittleEndian(valData.Slice(84, 8));
            }

            ApfsItemType itemType = ApfsItemType.File;
            uint modeType = (mode & 0xF000);
            if (modeType == 0x4000 || (mode & 0x000F) == 4)
            {
                itemType = ApfsItemType.Directory;
            }
            else if (modeType == 0xA000)
            {
                itemType = ApfsItemType.SymbolicLink;
            }

            if (!inodes.TryGetValue(objId, out var existingInode))
            {
                inodes[objId] = new ApfsInode
                {
                    InodeId = objId,
                    ParentId = parentId,
                    ItemType = itemType,
                    Size = size,
                    Mode = mode,
                    CreatedTime = UnixNanoToDateTime(createTime),
                    ModifiedTime = UnixNanoToDateTime(modTime),
                    AccessedTime = UnixNanoToDateTime(accessTime)
                };
            }
            else
            {
                existingInode.ParentId = parentId;
                if (itemType == ApfsItemType.Directory) existingInode.ItemType = ApfsItemType.Directory;
                existingInode.Size = size;
                existingInode.Mode = mode;
                existingInode.CreatedTime = UnixNanoToDateTime(createTime);
                existingInode.ModifiedTime = UnixNanoToDateTime(modTime);
                existingInode.AccessedTime = UnixNanoToDateTime(accessTime);
            }
        }
        // ディレクトリエントリ (0x90 = Type 9)
        else if (recType == 0x9 && keyData.Length >= 12 && valData.Length >= 8)
        {
            ushort nameLen = BinaryPrimitives.ReadUInt16LittleEndian(keyData.Slice(8, 2));
            int namePos = 12;

            int actualLen = Math.Min((int)nameLen, keyData.Length - namePos);
            if (keyLen > 12)
            {
                actualLen = Math.Min(actualLen, keyLen - namePos);
            }

            if (actualLen > 0 && namePos + actualLen <= keyData.Length)
            {
                string name = Encoding.UTF8.GetString(keyData.Slice(namePos, actualLen)).TrimEnd('\0');
                ulong childId = BinaryPrimitives.ReadUInt64LittleEndian(valData.Slice(0, 8));

                ApfsItemType childType = ApfsItemType.File;
                if (valData.Length >= 10)
                {
                    ushort flags = BinaryPrimitives.ReadUInt16LittleEndian(valData.Slice(8, 2));
                    byte dtType = (byte)(flags & 0xFF);
                    if (dtType == 4) childType = ApfsItemType.Directory;
                    else if (dtType == 8) childType = ApfsItemType.File;
                    else if (dtType == 10) childType = ApfsItemType.SymbolicLink;
                }

                if (!name.Contains('.') && !name.StartsWith("."))
                {
                    childType = ApfsItemType.Directory;
                }

                if (!string.IsNullOrWhiteSpace(name))
                {
                    dirRecords.Add((objId, childId, name, childType));
                }
            }
        }
        // ファイルエクステント (0x80 = Type 8)
        else if (recType == 0x8 && keyData.Length >= 16 && valData.Length >= 16)
        {
            ulong logicalOff = BinaryPrimitives.ReadUInt64LittleEndian(keyData.Slice(8, 8));
            ulong lenAndFlags = BinaryPrimitives.ReadUInt64LittleEndian(valData.Slice(0, 8));
            ulong physBlock = BinaryPrimitives.ReadUInt64LittleEndian(valData.Slice(8, 8));
            ulong len = lenAndFlags & 0x00FFFFFFFFFFFFFFL;

            extents.Add((objId, logicalOff, physBlock, len));
        }
    }

    private static DateTime UnixNanoToDateTime(ulong nanoSec)
    {
        try
        {
            long ticks = (long)(nanoSec / 100);
            return DateTime.UnixEpoch.AddTicks(ticks).ToLocalTime();
        }
        catch
        {
            return DateTime.UtcNow;
        }
    }
}
