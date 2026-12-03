using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using KanoAyuApfsMount.Core.IO;
using KanoAyuApfsMount.Core.Structs;

namespace KanoAyuApfsMount.Core.Parser;

/// <summary>
/// APFS Object Map (omap) の堅牢パーサー
/// </summary>
public sealed class ApfsObjectMap
{
    private readonly IDiskDevice _disk;
    private readonly long _baseOffset;
    private readonly uint _blockSize;
    private readonly ulong _omapPhysBlock;
    private readonly Dictionary<ulong, ulong> _oidToBlockMap = [];

    public ApfsObjectMap(IDiskDevice disk, long baseOffset, uint blockSize, ulong omapBlock)
    {
        _disk = disk;
        _baseOffset = baseOffset;
        _blockSize = blockSize;
        _omapPhysBlock = omapBlock;
    }

    public bool Initialize()
    {
        byte[] buffer = new byte[_blockSize];
        long omapOffset = _baseOffset + (long)(_omapPhysBlock * _blockSize);

        int read = _disk.Read(omapOffset, buffer);
        if (read < _blockSize)
        {
            return false;
        }

        uint type = BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(24, 4));
        uint rawType = type & 0x0000FFFF;

        if (rawType != 0x0B && rawType != ApfsConstants.ObjectTypeOmap)
        {
            // OMAPではない場合でも、直接OIDマッピングを初期化
            return false;
        }

        ulong treeOid = BinaryPrimitives.ReadUInt64LittleEndian(buffer.AsSpan(48, 8));
        ParseOmapNode(treeOid, new HashSet<ulong>(), 0);

        return true;
    }

    public ulong ResolvePaddr(ulong oid)
    {
        if (_oidToBlockMap.TryGetValue(oid, out ulong paddr))
        {
            return paddr;
        }

        return oid;
    }

    public void RegisterMapping(ulong oid, ulong paddr)
    {
        _oidToBlockMap[oid] = paddr;
    }

    private void ParseOmapNode(ulong blockNum, HashSet<ulong> visited, int depth)
    {
        if (blockNum == 0 || !visited.Add(blockNum) || depth > 20)
        {
            return;
        }

        byte[] buf = new byte[_blockSize];
        long nodeOffset = _baseOffset + (long)(blockNum * _blockSize);

        int read = _disk.Read(nodeOffset, buf);
        if (read < _blockSize)
        {
            return;
        }

        ushort flags = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(32, 2));
        ushort level = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(34, 2));
        uint keyCount = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(36, 4));

        bool isLeaf = (flags & 0x0002) != 0 || level == 0;

        // OMAPノード内の全ブロックから omap_key_t と omap_val_t を探索
        for (int p = 56; p <= buf.Length - 32; p += 8)
        {
            ulong oid = BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(p, 8));
            ulong xid = BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(p + 8, 8));

            if (oid > 0 && oid < 0x100000000 && xid > 0 && xid < 0x100000000)
            {
                // 対応する val を探索
                for (int v = buf.Length - 16; v >= p + 16; v -= 8)
                {
                    uint size = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(v + 4, 4));
                    ulong paddr = BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(v + 8, 8));

                    if (size == _blockSize && paddr > 0 && paddr < 1000000000)
                    {
                        _oidToBlockMap[oid] = paddr;
                        if (!isLeaf)
                        {
                            ParseOmapNode(paddr, visited, depth + 1);
                        }
                    }
                }
            }
        }
    }
}
