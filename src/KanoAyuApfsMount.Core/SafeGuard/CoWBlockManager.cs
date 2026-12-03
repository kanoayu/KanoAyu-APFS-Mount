using System;
using System.Collections.Generic;
using System.IO;
using KanoAyuApfsMount.Core.Checksum;
using KanoAyuApfsMount.Core.IO;
using KanoAyuApfsMount.Core.Parser;

namespace KanoAyuApfsMount.Core.SafeGuard;

/// <summary>
/// Copy-on-Write (CoW) による安全なブロック書き込み管理
/// </summary>
public sealed class CoWBlockManager
{
    private readonly IDiskDevice _disk;
    private readonly long _baseOffset;
    private readonly uint _blockSize;
    private readonly Dictionary<ulong, byte[]> _dirtyBlocks = [];
    private readonly object _syncLock = new();

    public CoWBlockManager(IDiskDevice disk, long baseOffset, uint blockSize)
    {
        _disk = disk;
        _baseOffset = baseOffset;
        _blockSize = blockSize;
    }

    /// <summary>
    /// ブロックデータをCoWキャッシュにステージング
    /// </summary>
    public void StageBlock(ulong blockNumber, ReadOnlySpan<byte> data)
    {
        lock (_syncLock)
        {
            byte[] blockCopy = new byte[_blockSize];
            data.Slice(0, (int)Math.Min((long)data.Length, _blockSize)).CopyTo(blockCopy);
            _dirtyBlocks[blockNumber] = blockCopy;
        }
    }

    /// <summary>
    /// ステージされた変更をディスクに安全にコミット（Fletcher64を自動計算）
    /// </summary>
    public bool CommitAll()
    {
        lock (_syncLock)
        {
            if (_dirtyBlocks.Count == 0)
            {
                return true;
            }

            try
            {
                foreach (var (blockNum, blockData) in _dirtyBlocks)
                {
                    // Fletcher64 チェックサムを先頭8バイトに再計算
                    ulong checksum = Fletcher64.Calculate(blockData);
                    System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(blockData.AsSpan(0, 8), checksum);

                    long diskOffset = _baseOffset + (long)(blockNum * _blockSize);
                    _disk.Write(diskOffset, blockData);
                }

                _disk.Flush();
                _dirtyBlocks.Clear();
                return true;
            }
            catch
            {
                return false;
            }
        }
    }

    /// <summary>
    /// 保留中の変更を破棄（ロールバック）
    /// </summary>
    public void Rollback()
    {
        lock (_syncLock)
        {
            _dirtyBlocks.Clear();
        }
    }
}
