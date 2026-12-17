using System;
using System.Collections.Generic;
using KanoAyuApfsMount.Core.Enums;

namespace KanoAyuApfsMount.Core.IO;

/// <summary>
/// メタデータ・B-Treeノード読み取り高速化用のスレッドセーフ LRU ブロックキャッシュ
/// </summary>
public sealed class BlockCache
{
    private readonly IDiskDevice _disk;
    private readonly long _baseOffset;
    private readonly int _blockSize;
    private readonly int _maxBlocks;
    private readonly object _syncLock = new();
    private readonly Dictionary<ulong, LinkedListNode<CacheEntry>> _map = [];
    private readonly LinkedList<CacheEntry> _lruList = new();

    public BlockCache(IDiskDevice disk, long baseOffset, int blockSize, int maxBlocks = 4096)
    {
        _disk = disk;
        _baseOffset = baseOffset;
        _blockSize = blockSize;
        _maxBlocks = Math.Max(64, maxBlocks);
    }

    /// <summary>
    /// 指定ブロックを読み出す（キャッシュヒット時はディスクI/Oゼロ）
    /// </summary>
    public byte[]? ReadBlock(ulong blockNumber, CachePolicy policy = CachePolicy.UseCache)
    {
        if (policy == CachePolicy.UseCache)
        {
            lock (_syncLock)
            {
                if (_map.TryGetValue(blockNumber, out var existing))
                {
                    _lruList.Remove(existing);
                    _lruList.AddFirst(existing);
                    return existing.Value.Data;
                }
            }
        }

        byte[] buffer = new byte[_blockSize];
        long byteOffset = _baseOffset + ((long)blockNumber * _blockSize);
        int read = _disk.Read(byteOffset, buffer);

        if (read < _blockSize)
        {
            return null;
        }

        if (policy == CachePolicy.BypassCache)
        {
            return buffer;
        }

        InsertEntry(blockNumber, buffer);
        return buffer;
    }

    /// <summary>
    /// 複数ブロックにまたがるファイル実データをディスクから直接一括読み出しする
    /// </summary>
    public int ReadRawRange(long containerByteOffset, Span<byte> destination)
    {
        if (destination.IsEmpty || containerByteOffset < 0)
        {
            return 0;
        }

        return _disk.Read(_baseOffset + containerByteOffset, destination);
    }

    private void InsertEntry(ulong blockNumber, byte[] data)
    {
        lock (_syncLock)
        {
            if (_map.TryGetValue(blockNumber, out var existing))
            {
                existing.Value.Data = data;
                _lruList.Remove(existing);
                _lruList.AddFirst(existing);
                return;
            }

            if (_map.Count >= _maxBlocks && _lruList.Last != null)
            {
                var tail = _lruList.Last;
                _lruList.RemoveLast();
                _map.Remove(tail.Value.BlockNumber);
            }

            var node = new LinkedListNode<CacheEntry>(new CacheEntry(blockNumber, data));
            _lruList.AddFirst(node);
            _map[blockNumber] = node;
        }
    }

    private sealed class CacheEntry(ulong blockNumber, byte[] data)
    {
        public ulong BlockNumber { get; } = blockNumber;
        public byte[] Data { get; set; } = data;
    }
}
