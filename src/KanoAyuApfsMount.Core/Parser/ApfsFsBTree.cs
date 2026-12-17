using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using KanoAyuApfsMount.Core.IO;
using KanoAyuApfsMount.Core.Structs;

namespace KanoAyuApfsMount.Core.Parser;

/// <summary>
/// APFS ファイルシステム B-Tree の O(log N) オンデマンド範囲クエリパーサー
/// </summary>
public sealed class ApfsFsBTree
{
    private const int MaxTreeDepth = 32;
    private const ulong ObjIdMask = 0x0FFFFFFFFFFFFFFFUL;

    private readonly BlockCache _cache;
    private readonly int _blockSize;
    private readonly ApfsObjectMap _volumeOmap;
    private readonly ulong _rootNodePhysBlock;
    private readonly ulong _maxXid;

    public ApfsFsBTree(
        BlockCache cache,
        int blockSize,
        ApfsObjectMap volumeOmap,
        ulong rootNodePhysBlock,
        ulong maxXid)
    {
        _cache = cache;
        _blockSize = blockSize;
        _volumeOmap = volumeOmap;
        _rootNodePhysBlock = rootNodePhysBlock;
        _maxXid = maxXid;
    }

    /// <summary>
    /// 指定された (ObjId, RecType) に一致する全レコードを B-Tree から高速収集する
    /// </summary>
    public List<ApfsRawRecord> QueryRecords(ulong targetObjId, byte targetRecType)
    {
        var results = new List<ApfsRawRecord>();

        if (_rootNodePhysBlock == 0)
        {
            return results;
        }

        SearchRecursive(_rootNodePhysBlock, targetObjId, targetRecType, results, 0);
        return results;
    }

    private void SearchRecursive(
        ulong nodePhysBlock,
        ulong targetObjId,
        byte targetRecType,
        List<ApfsRawRecord> results,
        int depth)
    {
        if (nodePhysBlock == 0 || depth > MaxTreeDepth)
        {
            return;
        }

        byte[]? node = _cache.ReadBlock(nodePhysBlock);
        if (node == null || node.Length < ApfsConstants.BtHeaderSize)
        {
            return;
        }

        ushort flags = BinaryPrimitives.ReadUInt16LittleEndian(node.AsSpan(32, 2));
        uint keyCount = BinaryPrimitives.ReadUInt32LittleEndian(node.AsSpan(36, 4));
        ushort tocOff = BinaryPrimitives.ReadUInt16LittleEndian(node.AsSpan(40, 2));
        ushort tocLen = BinaryPrimitives.ReadUInt16LittleEndian(node.AsSpan(42, 2));

        if (keyCount == 0)
        {
            return;
        }

        bool isRoot = (flags & ApfsConstants.BtNodeRoot) != 0;
        bool isLeaf = (flags & ApfsConstants.BtNodeLeaf) != 0;
        bool isFixed = (flags & ApfsConstants.BtNodeFixedKvSize) != 0;

        int tocStart = ApfsConstants.BtHeaderSize + tocOff;
        int keyBase = tocStart + tocLen;
        int valEnd = isRoot ? (_blockSize - ApfsConstants.BtInfoSize) : _blockSize;

        if (isLeaf)
        {
            CollectLeafMatches(node, tocStart, keyBase, valEnd, (int)keyCount, targetObjId, targetRecType, results);
            return;
        }

        DescendInternalNode(node, tocStart, keyBase, valEnd, (int)keyCount, isFixed, targetObjId, targetRecType, results, depth);
    }

    private void DescendInternalNode(
        byte[] node,
        int tocStart,
        int keyBase,
        int valEnd,
        int keyCount,
        bool isFixed,
        ulong targetObjId,
        byte targetRecType,
        List<ApfsRawRecord> results,
        int depth)
    {
        int stride = isFixed ? 4 : 8;
        int valOffDelta = isFixed ? 2 : 4;

        // 最初の候補インデックスを二分探索で特定し、重なり合う範囲だけ走査する
        int startIdx = FindFirstBranch(node, tocStart, stride, keyBase, keyCount, targetObjId, targetRecType);

        for (int i = startIdx; i < keyCount; i++)
        {
            int ep = tocStart + (i * stride);
            if (ep + stride > node.Length)
            {
                break;
            }

            ushort kOff = BinaryPrimitives.ReadUInt16LittleEndian(node.AsSpan(ep, 2));
            int kPos = keyBase + kOff;
            if (kPos + 8 > node.Length)
            {
                break;
            }

            int cmp = CompareKeyPrefix(node, kPos, targetObjId, targetRecType);
            if (cmp > 0 && i > startIdx)
            {
                break;
            }

            if (cmp > 0 && i == 0)
            {
                break;
            }

            ushort vOff = BinaryPrimitives.ReadUInt16LittleEndian(node.AsSpan(ep + valOffDelta, 2));
            int vPos = valEnd - vOff;
            if (vPos < 0 || vPos + 8 > node.Length)
            {
                continue;
            }

            ulong childVirtOid = BinaryPrimitives.ReadUInt64LittleEndian(node.AsSpan(vPos, 8));
            if (_volumeOmap.TryResolve(childVirtOid, _maxXid, out long childPhysBlock))
            {
                SearchRecursive((ulong)childPhysBlock, targetObjId, targetRecType, results, depth + 1);
            }
        }
    }

    private static int FindFirstBranch(
        byte[] node,
        int tocStart,
        int stride,
        int keyBase,
        int keyCount,
        ulong targetObjId,
        byte targetRecType)
    {
        int low = 0;
        int high = keyCount - 1;
        int first = 0;

        while (low <= high)
        {
            int mid = low + ((high - low) / 2);
            int ep = tocStart + (mid * stride);

            if (ep + stride > node.Length)
            {
                break;
            }

            ushort kOff = BinaryPrimitives.ReadUInt16LittleEndian(node.AsSpan(ep, 2));
            int kPos = keyBase + kOff;

            if (kPos + 8 > node.Length)
            {
                break;
            }

            int cmp = CompareKeyPrefix(node, kPos, targetObjId, targetRecType);
            if (cmp < 0)
            {
                first = mid;
                low = mid + 1;
            }
            else
            {
                high = mid - 1;
            }
        }

        return first;
    }

    private static void CollectLeafMatches(
        byte[] node,
        int tocStart,
        int keyBase,
        int valEnd,
        int keyCount,
        ulong targetObjId,
        byte targetRecType,
        List<ApfsRawRecord> results)
    {
        int startIdx = FindFirstLeafMatch(node, tocStart, keyBase, keyCount, targetObjId, targetRecType);
        if (startIdx < 0)
        {
            return;
        }

        for (int i = startIdx; i < keyCount; i++)
        {
            int ep = tocStart + (i * 8);
            if (ep + 8 > node.Length)
            {
                break;
            }

            ushort kOff = BinaryPrimitives.ReadUInt16LittleEndian(node.AsSpan(ep, 2));
            ushort kLen = BinaryPrimitives.ReadUInt16LittleEndian(node.AsSpan(ep + 2, 2));
            ushort vOff = BinaryPrimitives.ReadUInt16LittleEndian(node.AsSpan(ep + 4, 2));
            ushort vLen = BinaryPrimitives.ReadUInt16LittleEndian(node.AsSpan(ep + 6, 2));

            int kPos = keyBase + kOff;
            int vPos = valEnd - vOff;

            if (kPos + 8 > node.Length || kPos + kLen > node.Length)
            {
                break;
            }

            int cmp = CompareKeyPrefix(node, kPos, targetObjId, targetRecType);
            if (cmp > 0)
            {
                break;
            }

            if (cmp != 0)
            {
                continue;
            }

            if (vPos < 0 || vPos + vLen > node.Length)
            {
                continue;
            }

            byte[] keyBytes = node.AsSpan(kPos, kLen).ToArray();
            byte[] valBytes = node.AsSpan(vPos, vLen).ToArray();
            results.Add(new ApfsRawRecord(keyBytes, valBytes));
        }
    }

    private static int FindFirstLeafMatch(
        byte[] node,
        int tocStart,
        int keyBase,
        int keyCount,
        ulong targetObjId,
        byte targetRecType)
    {
        int low = 0;
        int high = keyCount - 1;
        int found = -1;

        while (low <= high)
        {
            int mid = low + ((high - low) / 2);
            int ep = tocStart + (mid * 8);

            if (ep + 8 > node.Length)
            {
                break;
            }

            ushort kOff = BinaryPrimitives.ReadUInt16LittleEndian(node.AsSpan(ep, 2));
            int kPos = keyBase + kOff;

            if (kPos + 8 > node.Length)
            {
                break;
            }

            int cmp = CompareKeyPrefix(node, kPos, targetObjId, targetRecType);
            if (cmp == 0)
            {
                found = mid;
                high = mid - 1;
            }
            else if (cmp < 0)
            {
                low = mid + 1;
            }
            else
            {
                high = mid - 1;
            }
        }

        return found;
    }

    private static int CompareKeyPrefix(byte[] node, int keyPos, ulong targetObjId, byte targetRecType)
    {
        ulong rawHdr = BinaryPrimitives.ReadUInt64LittleEndian(node.AsSpan(keyPos, 8));
        ulong oid = rawHdr & ObjIdMask;
        byte recType = (byte)((rawHdr >> 60) & 0x0F);

        if (oid != targetObjId)
        {
            return oid < targetObjId ? -1 : 1;
        }

        if (recType != targetRecType)
        {
            return recType < targetRecType ? -1 : 1;
        }

        return 0;
    }
}
