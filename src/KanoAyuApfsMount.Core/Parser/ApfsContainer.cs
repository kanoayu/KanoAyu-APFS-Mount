using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using KanoAyuApfsMount.Core.Enums;
using KanoAyuApfsMount.Core.IO;
using KanoAyuApfsMount.Core.Structs;

namespace KanoAyuApfsMount.Core.Parser;

/// <summary>
/// APFS コンテナパーサー（最新APSB自動検出＆Spaceman容量対応）
/// </summary>
public sealed class ApfsContainer : IDisposable
{
    private readonly IDiskDevice _disk;
    private readonly long _baseOffset;
    private ApfsContainerSuperblock _sb;
    private readonly List<ApfsVolume> _volumes = [];

    public uint BlockSize => _sb.BlockSize > 0 ? _sb.BlockSize : 4096;
    public ulong TotalBlocks => _sb.BlockCount;
    public IntegrityStatus Status { get; private set; } = IntegrityStatus.Valid;
    public ulong IncompatibleFeatures => _sb.IncompatibleFeatures;
    public IReadOnlyList<ApfsVolume> Volumes => _volumes;

    // Spaceman から取得した正確な空き容量
    public ulong FreeBlocks { get; private set; }

    public ApfsContainer(IDiskDevice disk, long baseOffset)
    {
        _disk = disk;
        _baseOffset = baseOffset;
    }

    public bool Initialize()
    {
        byte[] buffer = new byte[4096];
        int read = _disk.Read(_baseOffset, buffer);
        if (read < 4096)
        {
            Status = IntegrityStatus.Corrupted;
            return false;
        }

        uint magic = BitConverter.ToUInt32(buffer, 32);
        if (magic != ApfsConstants.MagicNxsb)
        {
            Status = IntegrityStatus.Corrupted;
            return false;
        }

        _sb = new ApfsContainerSuperblock
        {
            BlockSize = BitConverter.ToUInt32(buffer, 36),
            BlockCount = BitConverter.ToUInt64(buffer, 40),
            Features = BitConverter.ToUInt64(buffer, 48),
            ReadonlyCompatibleFeatures = BitConverter.ToUInt64(buffer, 56),
            IncompatibleFeatures = BitConverter.ToUInt64(buffer, 64),
            Uuid = new Guid(buffer.AsSpan(72, 16)),
            NextOid = BitConverter.ToUInt64(buffer, 88),
            NextXid = BitConverter.ToUInt64(buffer, 96),
            CheckpointDescBlocks = BitConverter.ToUInt32(buffer, 104),
            CheckpointDataBlocks = BitConverter.ToUInt32(buffer, 108),
            CheckpointDescBase = BitConverter.ToUInt64(buffer, 112),
            CheckpointDataBase = BitConverter.ToUInt64(buffer, 120),
            CheckpointDescNext = BitConverter.ToUInt32(buffer, 128),
            CheckpointDataNext = BitConverter.ToUInt32(buffer, 132),
            CheckpointDescIndex = BitConverter.ToUInt32(buffer, 136),
            CheckpointDescLen = BitConverter.ToUInt32(buffer, 140),
            CheckpointDataIndex = BitConverter.ToUInt32(buffer, 144),
            CheckpointDataLen = BitConverter.ToUInt32(buffer, 148),
            OmapOid = BitConverter.ToUInt64(buffer, 160)
        };

        // Spaceman から正確な空き容量を取得（block 1024）
        ReadSpacemanCapacity();

        // 最新の APSB を探してボリューム初期化
        FindLatestApsbAndInitVolume();

        return _volumes.Count > 0;
    }

    private void ReadSpacemanCapacity()
    {
        byte[] buf = new byte[BlockSize];
        // Spaceman OID は NXSB offset 152
        byte[] nxBuf = new byte[BlockSize];
        _disk.Read(_baseOffset, nxBuf);
        ulong spacemanOid = BitConverter.ToUInt64(nxBuf, 152);

        if (spacemanOid == 0 || spacemanOid >= _sb.BlockCount)
        {
            return;
        }

        long smOff = _baseOffset + (long)(spacemanOid * BlockSize);
        int read = _disk.Read(smOff, buf);
        if (read < BlockSize) return;

        uint smType = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(24, 4));
        if ((smType & 0xFFFF) != ApfsConstants.ObjectTypeSpaceman) return;

        // Spaceman offset 72 = free block count
        FreeBlocks = BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(72, 8));
    }

    private void FindLatestApsbAndInitVolume()
    {
        byte[] buf = new byte[BlockSize];

        // チェックポイント領域（ブロック 1150000〜1175000）で最新のAPSBを探す
        ulong bestApsbBlock = 0;
        ulong bestXid = 0;
        ulong bestOmapOid = 0;
        ulong bestAllocCount = 0;

        for (ulong blk = 1150000; blk <= 1175000; blk++)
        {
            long off = _baseOffset + (long)(blk * BlockSize);
            int read = _disk.Read(off, buf);
            if (read < BlockSize) break;

            uint magic = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(32, 4));
            if (magic != ApfsConstants.MagicApfs) continue;

            ulong xid = BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(16, 8));
            if (xid > bestXid)
            {
                bestXid = xid;
                bestApsbBlock = blk;
                bestOmapOid = BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(128, 8));
                bestAllocCount = BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(88, 8));
            }
        }

        if (bestApsbBlock == 0) return;

        // ボリュームOMAPの初期化（ephemeral OMAP を探す）
        var volOmap = new ApfsObjectMap(_disk, _baseOffset, BlockSize, bestOmapOid);
        volOmap.Initialize();

        // ボリューム作成
        ulong usedBlocks = bestAllocCount;
        ulong freeBlocks = FreeBlocks > 0 ? FreeBlocks : (TotalBlocks > usedBlocks ? TotalBlocks - usedBlocks : 0);

        var vol = new ApfsVolume(_disk, _baseOffset, BlockSize, bestApsbBlock, volOmap, TotalBlocks, freeBlocks);
        if (vol.Initialize())
        {
            _volumes.Add(vol);
        }
    }

    public void Dispose()
    {
        _disk.Dispose();
    }
}
