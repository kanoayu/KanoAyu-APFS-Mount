using System;
using System.Collections.Generic;
using KanoAyuApfsMount.Core.Enums;

namespace KanoAyuApfsMount.Core.Parser;

/// <summary>
/// B-Tree リーフから抽出された生の Key / Value ペア
/// </summary>
public readonly struct ApfsRawRecord(byte[] key, byte[] value)
{
    public byte[] Key { get; } = key;

    public byte[] Value { get; } = value;
}

/// <summary>
/// ファイル実データの論理オフセットと物理ブロックの対応
/// </summary>
public sealed class ApfsExtent
{
    public ulong LogicalOffset { get; init; }

    public ulong PhysicalBlockNumber { get; init; }

    public ulong Length { get; init; }

    public ulong CryptoId { get; init; }
}

/// <summary>
/// ディレクトリ内の1エントリ情報
/// </summary>
public sealed class ApfsDirEntry
{
    public ulong InodeId { get; init; }

    public ulong ParentId { get; init; }

    public string RawName { get; init; } = string.Empty;

    public string Name { get; init; } = string.Empty;

    public ApfsItemType ItemType { get; init; }

    public DateTime DateAdded { get; init; }

    public ulong Size { get; set; }

    public DateTime ModifiedTime { get; set; }

    public bool IsHidden { get; set; }

    public bool IsDirectory => ItemType == ApfsItemType.Directory;
}

/// <summary>
/// APFS 拡張属性 (xattr)
/// </summary>
public sealed class ApfsXattr
{
    public string Name { get; init; } = string.Empty;

    public bool IsDataStream { get; init; }

    public byte[]? EmbeddedData { get; init; }

    public ulong StreamObjId { get; init; }

    public ulong StreamSize { get; init; }
}

/// <summary>
/// APFS Inode (ファイル / ディレクトリ / シンボリックリンクのメタデータ)
/// </summary>
public sealed class ApfsInode
{
    public ulong InodeId { get; init; }

    public ulong ParentId { get; init; }

    public ulong PrivateId { get; init; }

    public string Name { get; set; } = string.Empty;

    public ApfsItemType ItemType { get; init; }

    public ulong Size { get; set; }

    public ulong AllocatedSize { get; init; }

    public ushort Mode { get; init; }

    public uint BsdFlags { get; init; }

    public uint Uid { get; init; }

    public uint Gid { get; init; }

    public DateTime CreatedTime { get; init; }

    public DateTime ModifiedTime { get; init; }

    public DateTime ChangedTime { get; init; }

    public DateTime AccessedTime { get; init; }

    public IReadOnlyList<ApfsExtent>? CachedExtents { get; set; }

    public byte[]? CachedDecompressedData { get; set; }

    public bool IsDirectory => ItemType == ApfsItemType.Directory;

    public bool IsCompressed => (BsdFlags & Structs.ApfsConstants.UfCompressed) != 0;

    public bool IsHidden => (BsdFlags & Structs.ApfsConstants.UfHidden) != 0 || Name.StartsWith('.');
}
