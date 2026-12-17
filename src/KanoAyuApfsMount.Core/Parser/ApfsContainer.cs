using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using KanoAyuApfsMount.Core.Checksum;
using KanoAyuApfsMount.Core.Enums;
using KanoAyuApfsMount.Core.IO;
using KanoAyuApfsMount.Core.Structs;

namespace KanoAyuApfsMount.Core.Parser;

/// <summary>
/// Apple APFS コンテナパーサー（Checkpoint Ring / Ephemeral Spaceman / Container OMAP 準拠）
/// </summary>
public sealed class ApfsContainer : IDisposable
{
    private readonly IDiskDevice _disk;
    private readonly long _baseOffset;
    private readonly List<ApfsVolume> _volumes = [];
    private readonly Dictionary<ulong, ulong> _ephemeralMap = [];

    private BlockCache? _cache;
    private ApfsObjectMap? _containerOmap;

    public int BlockSize { get; private set; } = 4096;

    public ulong TotalBlocks { get; private set; }

    public ulong FreeBlocks { get; private set; }

    public Guid ContainerUuid { get; private set; }

    public ulong ActiveXid { get; private set; }

    public ulong ActiveSuperblockBlock { get; private set; }

    public ulong Features { get; private set; }

    public ulong IncompatibleFeatures { get; private set; }

    public ulong SpacemanEphemeralOid { get; private set; }

    public ulong SpacemanPhysBlock { get; private set; }

    public ulong ContainerOmapPhysBlock { get; private set; }

    public ContainerHealth Health { get; private set; } = ContainerHealth.Corrupted;

    public IReadOnlyList<ApfsVolume> Volumes => _volumes;

    public long TotalSizeBytes => (long)TotalBlocks * BlockSize;

    public long FreeSizeBytes => (long)FreeBlocks * BlockSize;

    public ApfsContainer(IDiskDevice disk, long baseOffset)
    {
        _disk = disk;
        _baseOffset = baseOffset;
    }

    public bool Initialize()
    {
        byte[] block0 = new byte[4096];
        if (_disk.Read(_baseOffset, block0) < 4096)
        {
            Health = ContainerHealth.Corrupted;
            return false;
        }

        uint magic = BinaryPrimitives.ReadUInt32LittleEndian(block0.AsSpan(32, 4));
        if (magic != ApfsConstants.MagicNxsb)
        {
            Health = ContainerHealth.Corrupted;
            return false;
        }

        int parsedBlockSize = (int)BinaryPrimitives.ReadUInt32LittleEndian(block0.AsSpan(36, 4));
        if (parsedBlockSize < 4096 || parsedBlockSize > 65536 || (parsedBlockSize & (parsedBlockSize - 1)) != 0)
        {
            Health = ContainerHealth.Corrupted;
            return false;
        }

        BlockSize = parsedBlockSize;
        _cache = new BlockCache(_disk, _baseOffset, BlockSize);

        byte[]? activeNxsb = FindLatestCheckpointNxsb(block0, out ulong activeBlk, out bool checksumOk);
        if (activeNxsb == null)
        {
            Health = ContainerHealth.Corrupted;
            return false;
        }

        ActiveSuperblockBlock = activeBlk;
        Health = checksumOk ? ContainerHealth.Healthy : ContainerHealth.ChecksumWarning;
        ParseNxsbFields(activeNxsb);

        LoadCheckpointMap(activeNxsb);
        ReadSpacemanFreeBlocks();
        LoadVolumes(activeNxsb);

        return _volumes.Count > 0;
    }

    private byte[]? FindLatestCheckpointNxsb(byte[] block0, out ulong bestBlock, out bool checksumOk)
    {
        bestBlock = 0;
        checksumOk = Fletcher64.VerifyBlock(block0);

        byte[] bestBuf = block0;
        ulong bestXid = checksumOk ? BinaryPrimitives.ReadUInt64LittleEndian(block0.AsSpan(16, 8)) : 0;

        uint rawDescBlocks = BinaryPrimitives.ReadUInt32LittleEndian(block0.AsSpan(104, 4));
        bool isDescTree = (rawDescBlocks & 0x80000000U) != 0;
        uint descCount = rawDescBlocks & 0x7FFFFFFFU;
        ulong descBase = BinaryPrimitives.ReadUInt64LittleEndian(block0.AsSpan(112, 8));

        if (isDescTree || descCount == 0 || descCount > 65536)
        {
            return bestBuf;
        }

        for (uint i = 0; i < descCount; i++)
        {
            ulong blk = descBase + i;
            byte[]? candidate = _cache!.ReadBlock(blk, CachePolicy.BypassCache);
            if (candidate == null)
            {
                break;
            }

            uint objType = BinaryPrimitives.ReadUInt32LittleEndian(candidate.AsSpan(24, 4)) & ApfsConstants.ObjectTypeMask;
            if (objType != ApfsConstants.ObjNxSuperblock)
            {
                continue;
            }

            uint candMagic = BinaryPrimitives.ReadUInt32LittleEndian(candidate.AsSpan(32, 4));
            if (candMagic != ApfsConstants.MagicNxsb)
            {
                continue;
            }

            if (!Fletcher64.VerifyBlock(candidate))
            {
                continue;
            }

            ulong candXid = BinaryPrimitives.ReadUInt64LittleEndian(candidate.AsSpan(16, 8));
            if (candXid >= bestXid)
            {
                bestXid = candXid;
                bestBlock = blk;
                bestBuf = candidate;
                checksumOk = true;
            }
        }

        return bestBuf;
    }

    private void ParseNxsbFields(byte[] nxsb)
    {
        ActiveXid = BinaryPrimitives.ReadUInt64LittleEndian(nxsb.AsSpan(16, 8));
        TotalBlocks = BinaryPrimitives.ReadUInt64LittleEndian(nxsb.AsSpan(40, 8));
        Features = BinaryPrimitives.ReadUInt64LittleEndian(nxsb.AsSpan(48, 8));
        IncompatibleFeatures = BinaryPrimitives.ReadUInt64LittleEndian(nxsb.AsSpan(64, 8));
        ContainerUuid = new Guid(nxsb.AsSpan(72, 16));
        SpacemanEphemeralOid = BinaryPrimitives.ReadUInt64LittleEndian(nxsb.AsSpan(152, 8));
        ContainerOmapPhysBlock = BinaryPrimitives.ReadUInt64LittleEndian(nxsb.AsSpan(160, 8));
    }

    private void LoadCheckpointMap(byte[] nxsb)
    {
        uint rawDescBlocks = BinaryPrimitives.ReadUInt32LittleEndian(nxsb.AsSpan(104, 4));
        if ((rawDescBlocks & 0x80000000U) != 0)
        {
            return;
        }

        uint descBlocks = rawDescBlocks & 0x7FFFFFFFU;
        ulong descBase = BinaryPrimitives.ReadUInt64LittleEndian(nxsb.AsSpan(112, 8));
        uint descIndex = BinaryPrimitives.ReadUInt32LittleEndian(nxsb.AsSpan(136, 4));
        uint descLen = BinaryPrimitives.ReadUInt32LittleEndian(nxsb.AsSpan(140, 4));

        if (descBlocks == 0 || descLen == 0)
        {
            return;
        }

        for (uint i = 0; i < descLen; i++)
        {
            ulong blk = descBase + ((descIndex + i) % descBlocks);
            byte[]? cpm = _cache!.ReadBlock(blk, CachePolicy.BypassCache);
            if (cpm == null || cpm.Length < 40)
            {
                continue;
            }

            uint objType = BinaryPrimitives.ReadUInt32LittleEndian(cpm.AsSpan(24, 4)) & ApfsConstants.ObjectTypeMask;
            if (objType != ApfsConstants.ObjCheckpointMap)
            {
                continue;
            }

            uint count = BinaryPrimitives.ReadUInt32LittleEndian(cpm.AsSpan(36, 4));
            for (uint m = 0; m < count; m++)
            {
                int off = 40 + ((int)m * 40);
                if (off + 40 > cpm.Length)
                {
                    break;
                }

                ulong oid = BinaryPrimitives.ReadUInt64LittleEndian(cpm.AsSpan(off + 24, 8));
                ulong paddr = BinaryPrimitives.ReadUInt64LittleEndian(cpm.AsSpan(off + 32, 8));

                if (oid > 0 && paddr > 0)
                {
                    _ephemeralMap[oid] = paddr;
                }
            }
        }
    }

    private void ReadSpacemanFreeBlocks()
    {
        if (SpacemanEphemeralOid == 0 || !_ephemeralMap.TryGetValue(SpacemanEphemeralOid, out ulong smPhys))
        {
            return;
        }

        SpacemanPhysBlock = smPhys;
        byte[]? sm = _cache!.ReadBlock(smPhys, CachePolicy.BypassCache);
        if (sm == null || sm.Length < 80)
        {
            return;
        }

        uint objType = BinaryPrimitives.ReadUInt32LittleEndian(sm.AsSpan(24, 4)) & ApfsConstants.ObjectTypeMask;
        if (objType != ApfsConstants.ObjSpaceman)
        {
            return;
        }

        // spaceman_phys_t.sm_dev[SD_MAIN] (offset 48) -> sm_free_count (+24 = offset 72)
        FreeBlocks = BinaryPrimitives.ReadUInt64LittleEndian(sm.AsSpan(72, 8));
    }

    private void LoadVolumes(byte[] nxsb)
    {
        _containerOmap = new ApfsObjectMap(_cache!, BlockSize, ContainerOmapPhysBlock);
        if (!_containerOmap.Initialize())
        {
            return;
        }

        uint maxFs = BinaryPrimitives.ReadUInt32LittleEndian(nxsb.AsSpan(180, 4));
        int maxSlots = Math.Min((int)maxFs, (BlockSize - 184) / 8);

        for (int i = 0; i < maxSlots; i++)
        {
            ulong fsVirtOid = BinaryPrimitives.ReadUInt64LittleEndian(nxsb.AsSpan(184 + (i * 8), 8));
            if (fsVirtOid == 0)
            {
                continue;
            }

            if (!_containerOmap.TryResolve(fsVirtOid, ActiveXid, out long apsbPhysBlock))
            {
                continue;
            }

            var volume = new ApfsVolume(
                _cache!,
                BlockSize,
                (ulong)apsbPhysBlock,
                ActiveXid,
                TotalBlocks,
                FreeBlocks);

            if (volume.Initialize())
            {
                _volumes.Add(volume);
            }
        }
    }

    public void Dispose()
    {
        _disk.Dispose();
    }
}
