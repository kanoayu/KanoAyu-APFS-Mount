using System;
using System.Runtime.InteropServices;

namespace KanoAyuApfsMount.Core.Structs;

/// <summary>
/// 全APFSオブジェクト共通のオブジェクトヘッダー (obj_phys_t)
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 1)]
public struct ApfsObjectHeader
{
    public ulong Checksum;      // Fletcher64
    public ulong Oid;           // Object ID
    public ulong Xid;           // Transaction ID
    public uint Type;           // Object Type & Flags
    public uint SubType;        // Object SubType
}

/// <summary>
/// コンテナスーパーブロック (nx_superblock_t)
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 1)]
public struct ApfsContainerSuperblock
{
    public ApfsObjectHeader Header;
    public uint Magic;              // "NXSB"
    public uint BlockSize;          // 通常4096バイト
    public ulong BlockCount;
    public ulong Features;
    public ulong ReadonlyCompatibleFeatures;
    public ulong IncompatibleFeatures;
    
    public Guid Uuid;
    public ulong NextOid;
    public ulong NextXid;
    
    public uint CheckpointDescBlocks;
    public uint CheckpointDataBlocks;
    public ulong CheckpointDescBase;
    public ulong CheckpointDataBase;
    public uint CheckpointDescNext;
    public uint CheckpointDataNext;
    public uint CheckpointDescIndex;
    public uint CheckpointDescLen;
    public uint CheckpointDataIndex;
    public uint CheckpointDataLen;

    public ulong SpacemanOid;
    public ulong OmapOid;
    public ulong ReaperOid;
    public uint TestType;
    public uint MaxFileSystems;
    
    // Volume OIDs follows (MaxFileSystems entries)
}

/// <summary>
/// ボリュームスーパーブロック (apfs_superblock_t)
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 1)]
public struct ApfsVolumeSuperblock
{
    public ApfsObjectHeader Header;
    public uint Magic;              // "APFS"
    public uint FsIndex;
    public ulong Features;
    public ulong ReadonlyCompatibleFeatures;
    public ulong IncompatibleFeatures;
    public ulong UnparsableFeatures;

    public ulong RootTreeOid;
    public ulong ExtentRefTreeOid;
    public ulong SnapMetadataTreeOid;
    public ulong OmapOid;

    public ulong AllocBlocks;
    public ulong FormattedBy;
    public ulong ModifiedTime;

    public ulong NumFiles;
    public ulong NumDirectories;
    public ulong NumSymlinks;
    public ulong NumOtherFsobjs;
    public ulong NumSnapshots;

    public ulong TotalBlocksAlloced;
    public ulong TotalBlocksFreed;

    public Guid VolumeUuid;
    public ulong LastModTime;
    public uint Flags;
}

/// <summary>
/// オブジェクトマップ物理構造 (omap_phys_t)
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 1)]
public struct ApfsObjectMapPhys
{
    public ApfsObjectHeader Header;
    public uint Magic;              // "OMAP"
    public uint Flags;
    public uint SnapCount;
    public uint TreeType;
    public uint SnapshotTreeType;
    public ulong TreeOid;
    public ulong SnapshotTreeOid;
    public ulong MostRecentSnap;
    public ulong PendingRevertMin;
    public ulong PendingRevertMax;
}

/// <summary>
/// オブジェクトマップ Key / Value
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 1)]
public struct ApfsOmapKey
{
    public ulong Oid;
    public ulong Xid;
}

[StructLayout(LayoutKind.Sequential, Pack = 1)]
public struct ApfsOmapVal
{
    public uint Flags;
    public uint Size;
    public ulong Paddr;
}

/// <summary>
/// B-Tree ノード物理構造 (btree_node_phys_t)
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 1)]
public struct ApfsBtreeNodePhys
{
    public ApfsObjectHeader Header;
    public ushort Flags;            // Root=1, Leaf=2, FixedKV=4
    public ushort Level;
    public uint KeyCount;
    public ushort TableSpaceOffset;
    public ushort TableSpaceLen;
    public ushort FreeSpaceOffset;
    public ushort FreeSpaceLen;
}

/// <summary>
/// B-Tree ノードエントリ (Table of Contents)
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 1)]
public struct ApfsBtreeEntry
{
    public ushort KeyOffset;
    public ushort KeyLen;
    public ushort ValueOffset;
    public ushort ValueLen;
}
