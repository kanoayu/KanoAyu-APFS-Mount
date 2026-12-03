using System;
using System.Collections.Generic;
using KanoAyuApfsMount.Core.Enums;

namespace KanoAyuApfsMount.Core.Parser;

/// <summary>
/// ファイルデータのエクステント（物理ブロック配置）
/// </summary>
public sealed class ApfsExtent
{
    public ulong LogicalOffset { get; set; }
    public ulong PhysicalBlockNumber { get; set; }
    public ulong Length { get; set; }
}

/// <summary>
/// ディレクトリエントリ情報
/// </summary>
public sealed class ApfsDirEntry
{
    public ulong InodeId { get; set; }
    public string Name { get; set; } = string.Empty;
    public ApfsItemType ItemType { get; set; }
    public DateTime ModifiedTime { get; set; }
    public bool IsDirectory => ItemType == ApfsItemType.Directory;
}

/// <summary>
/// APFSのInode（ファイル/ディレクトリのメタデータ）
/// </summary>
public sealed class ApfsInode
{
    public ulong InodeId { get; set; }
    public ulong ParentId { get; set; }
    public string Name { get; set; } = string.Empty;
    public ApfsItemType ItemType { get; set; }
    public ulong Size { get; set; }
    public uint Mode { get; set; }
    public uint Uid { get; set; }
    public uint Gid { get; set; }

    public DateTime CreatedTime { get; set; }
    public DateTime ModifiedTime { get; set; }
    public DateTime AccessedTime { get; set; }

    public List<ApfsExtent> Extents { get; set; } = [];
    public List<ApfsDirEntry> Children { get; set; } = [];
    
    public byte[]? InlineData { get; set; }

    public bool IsDirectory => ItemType == ApfsItemType.Directory 
        || Children.Count > 0 
        || (Mode & 0xF000) == 0x4000 
        || (Mode & 0x000F) == 4
        || (ItemType != ApfsItemType.File && Children.Count > 0);
}
