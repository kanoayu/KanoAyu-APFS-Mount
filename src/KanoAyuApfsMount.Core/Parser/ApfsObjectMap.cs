using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using KanoAyuApfsMount.Core.IO;
using KanoAyuApfsMount.Core.Structs;

namespace KanoAyuApfsMount.Core.Parser;

/// <summary>
/// APFS Object Map (OMAP) B-Tree の O(log N) 仮想OID → 物理ブロック解決器
/// </summary>
public sealed class ApfsObjectMap
{
    private const int MaxTreeDepth = 32;

    private readonly BlockCache _cache;
    private readonly int _blockSize;
    private readonly ulong _omapPhysBlock;
    private readonly ConcurrentDictionary<ulong, long> _resolvedCache = new();

    public ulong TreeRootPhysBlock { get; private set; }

    public bool IsValid { get; private set; }

    public ApfsObjectMap(BlockCache cache, int blockSize, ulong omapPhysBlock)
    {
        _cache = cache;
        _blockSize = blockSize;
        _omapPhysBlock = omapPhysBlock;
    }

    public bool Initialize()
    {
        if (_omapPhysBlock == 0)
        {
            return false;
        }

        byte[]? block = _cache.ReadBlock(_omapPhysBlock);
        if (block == null || block.Length < 56)
        {
            return false;
        }

        uint objType = BinaryPrimitives.ReadUInt32LittleEndian(block.AsSpan(24, 4)) & ApfsConstants.ObjectTypeMask;
        if (objType != ApfsConstants.ObjOmap)
        {
            return false;
        }

        TreeRootPhysBlock = BinaryPrimitives.ReadUInt64LittleEndian(block.AsSpan(48, 8));
        IsValid = TreeRootPhysBlock > 0;
        return IsValid;
    }

    /// <summary>
    /// 仮想 OID と最大 XID から対応する物理ブロック番号を O(log N) で解決する
    /// </summary>
    public bool TryResolve(ulong targetOid, ulong maxXid, out long physBlock)
    {
        physBlock = 0;

        if (!IsValid || targetOid == 0)
        {
            return false;
        }

        if (_resolvedCache.TryGetValue(targetOid, out long cached))
        {
            physBlock = cached;
            return cached > 0;
        }

        long found = SearchNode(TreeRootPhysBlock, targetOid, maxXid, 0);
        if (found <= 0)
        {
            return false;
        }

        _resolvedCache[targetOid] = found;
        physBlock = found;
        return true;
    }

    private long SearchNode(ulong nodePhysBlock, ulong targetOid, ulong maxXid, int depth)
    {
        if (nodePhysBlock == 0 || depth > MaxTreeDepth)
        {
            return 0;
        }

        byte[]? node = _cache.ReadBlock(nodePhysBlock);
        if (node == null || node.Length < ApfsConstants.BtHeaderSize)
        {
            return 0;
        }

        ushort flags = BinaryPrimitives.ReadUInt16LittleEndian(node.AsSpan(32, 2));
        uint keyCount = BinaryPrimitives.ReadUInt32LittleEndian(node.AsSpan(36, 4));
        ushort tocOff = BinaryPrimitives.ReadUInt16LittleEndian(node.AsSpan(40, 2));
        ushort tocLen = BinaryPrimitives.ReadUInt16LittleEndian(node.AsSpan(42, 2));

        if (keyCount == 0)
        {
            return 0;
        }

        bool isRoot = (flags & ApfsConstants.BtNodeRoot) != 0;
        bool isLeaf = (flags & ApfsConstants.BtNodeLeaf) != 0;
        bool isFixed = (flags & ApfsConstants.BtNodeFixedKvSize) != 0;

        int tocStart = ApfsConstants.BtHeaderSize + tocOff;
        int keyBase = tocStart + tocLen;
        int valEnd = isRoot ? (_blockSize - ApfsConstants.BtInfoSize) : _blockSize;
        int entryStride = isFixed ? 4 : 8;

        int chosenIdx = FindFloorKeyIndex(node, tocStart, entryStride, keyBase, (int)keyCount, targetOid, maxXid);
        if (chosenIdx < 0)
        {
            return 0;
        }

        int chosenEntryPos = tocStart + (chosenIdx * entryStride);
        int valOffPos = chosenEntryPos + (isFixed ? 2 : 4);
        ushort valOff = BinaryPrimitives.ReadUInt16LittleEndian(node.AsSpan(valOffPos, 2));
        int valPos = valEnd - valOff;

        if (!isLeaf)
        {
            if (valPos < 0 || valPos + 8 > node.Length)
            {
                return 0;
            }

            ulong childBlock = BinaryPrimitives.ReadUInt64LittleEndian(node.AsSpan(valPos, 8));
            return SearchNode(childBlock, targetOid, maxXid, depth + 1);
        }

        return ExtractLeafPaddr(node, chosenEntryPos, keyBase, valPos, targetOid);
    }

    private static int FindFloorKeyIndex(
        byte[] node,
        int tocStart,
        int entryStride,
        int keyBase,
        int keyCount,
        ulong targetOid,
        ulong maxXid)
    {
        int low = 0;
        int high = keyCount - 1;
        int best = -1;

        while (low <= high)
        {
            int mid = low + ((high - low) / 2);
            int entryPos = tocStart + (mid * entryStride);

            if (entryPos + entryStride > node.Length)
            {
                break;
            }

            ushort keyOff = BinaryPrimitives.ReadUInt16LittleEndian(node.AsSpan(entryPos, 2));
            int keyPos = keyBase + keyOff;

            if (keyPos + 16 > node.Length)
            {
                break;
            }

            ulong oid = BinaryPrimitives.ReadUInt64LittleEndian(node.AsSpan(keyPos, 8));
            ulong xid = BinaryPrimitives.ReadUInt64LittleEndian(node.AsSpan(keyPos + 8, 8));

            bool isLeq = oid < targetOid || (oid == targetOid && xid <= maxXid);
            if (isLeq)
            {
                best = mid;
                low = mid + 1;
            }
            else
            {
                high = mid - 1;
            }
        }

        return best;
    }

    private static long ExtractLeafPaddr(byte[] node, int entryPos, int keyBase, int valPos, ulong targetOid)
    {
        if (valPos < 0 || valPos + 16 > node.Length)
        {
            return 0;
        }

        ushort keyOff = BinaryPrimitives.ReadUInt16LittleEndian(node.AsSpan(entryPos, 2));
        int keyPos = keyBase + keyOff;
        if (keyPos + 16 > node.Length)
        {
            return 0;
        }

        ulong foundOid = BinaryPrimitives.ReadUInt64LittleEndian(node.AsSpan(keyPos, 8));
        if (foundOid != targetOid)
        {
            return 0;
        }

        uint valFlags = BinaryPrimitives.ReadUInt32LittleEndian(node.AsSpan(valPos, 4));
        if ((valFlags & ApfsConstants.OmapValDeleted) != 0)
        {
            return 0;
        }

        return (long)BinaryPrimitives.ReadUInt64LittleEndian(node.AsSpan(valPos + 8, 8));
    }
}
