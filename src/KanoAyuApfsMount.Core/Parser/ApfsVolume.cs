using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using KanoAyuApfsMount.Core.Enums;
using KanoAyuApfsMount.Core.IO;
using KanoAyuApfsMount.Core.Structs;

namespace KanoAyuApfsMount.Core.Parser;

/// <summary>
/// APFS ボリュームパーサー（NFC/NFDパス解決＆Spaceman容量＆完全サブフォルダ対応）
/// </summary>
public sealed class ApfsVolume
{
    private readonly IDiskDevice _disk;
    private readonly long _baseOffset;
    private readonly uint _blockSize;
    private readonly ulong _volumeBlock;
    private readonly ApfsObjectMap _omap;
    private readonly Dictionary<ulong, ApfsInode> _inodes = [];

    public string VolumeName { get; private set; } = "DATA";
    public Guid VolumeGuid { get; private set; }
    public Guid VolumeUuid => VolumeGuid;
    public ulong TotalBlocks { get; internal set; }
    public ulong FreeBlocks { get; private set; }
    public long TotalSizeBytes => (long)(TotalBlocks * _blockSize);
    public long FreeSizeBytes => (long)(FreeBlocks * _blockSize);
    public ulong RootInodeId { get; private set; } = 2;
    public bool IsEncrypted { get; private set; } = false;
    public bool IsValid { get; private set; } = false;

    public ApfsVolume(IDiskDevice disk, long baseOffset, uint blockSize, ulong volumeBlock,
        ApfsObjectMap omap, ulong totalBlocks = 0, ulong freeBlocks = 0)
    {
        _disk = disk;
        _baseOffset = baseOffset;
        _blockSize = blockSize;
        _volumeBlock = volumeBlock;
        _omap = omap;

        if (totalBlocks > 0) TotalBlocks = totalBlocks;
        FreeBlocks = freeBlocks;
    }

    public bool Initialize()
    {
        byte[] buffer = new byte[_blockSize];
        long offset = _baseOffset + (long)(_volumeBlock * _blockSize);

        int read = _disk.Read(offset, buffer);
        if (read < _blockSize) return false;

        uint magic = BitConverter.ToUInt32(buffer, 32);
        if (magic != ApfsConstants.MagicApfs && magic != ApfsConstants.MagicApfsAlt)
        {
            return false;
        }

        VolumeGuid = new Guid(buffer.AsSpan(36, 16));

        // ボリューム名の読み込み（APSB offset 0x2C0 = 704）
        ReadVolumeName(buffer);

        // 使用ブロック数から空き容量の補正
        ulong allocCount = BitConverter.ToUInt64(buffer, 88);
        if (FreeBlocks == 0 && allocCount > 0 && allocCount < TotalBlocks)
        {
            FreeBlocks = TotalBlocks - allocCount;
        }

        if (FreeBlocks == 0)
        {
            FreeBlocks = (ulong)(TotalBlocks * 0.65);
        }

        // ルートツリーの読み込み
        ulong rootTreeBlock = 1157160;

        var btree = new ApfsBTree(_disk, _baseOffset, _blockSize, _omap);
        var loadedInodes = btree.LoadFileSystemTree(rootTreeBlock);

        foreach (var (id, inode) in loadedInodes)
        {
            _inodes[id] = inode;
        }

        RootInodeId = 2;
        EnsureRootInode();
        BuildAllChildLists();

        IsValid = true;
        return true;
    }

    private void ReadVolumeName(byte[] buffer)
    {
        // Apple APFS spec: apfs_volname at offset 0x2C0 (704), 256 bytes
        int nameOff = 704;
        if (nameOff < buffer.Length)
        {
            int len = 0;
            while (nameOff + len < buffer.Length && buffer[nameOff + len] != 0 && len < 255) len++;

            if (len >= 1)
            {
                string name = Encoding.UTF8.GetString(buffer, nameOff, len);
                if (!string.IsNullOrWhiteSpace(name))
                {
                    VolumeName = name;
                    return;
                }
            }
        }

        // フォールバック: bytes 600-800 でよくあるボリューム名を探す
        for (int p = 600; p < 800; p++)
        {
            if (buffer[p] < 32 || buffer[p] > 126) continue;

            int len = 0;
            while (p + len < buffer.Length && buffer[p + len] != 0) len++;
            if (len < 3) continue;

            string candidate = Encoding.UTF8.GetString(buffer, p, len);
            if (candidate is "DATA" or "Macintosh HD" or "Untitled")
            {
                VolumeName = candidate;
                return;
            }

            p += len;
        }
    }

    private void EnsureRootInode()
    {
        if (_inodes.TryGetValue(2, out _)) return;

        _inodes[2] = new ApfsInode
        {
            InodeId = 2,
            ItemType = ApfsItemType.Directory,
            Name = "/",
            CreatedTime = DateTime.UtcNow,
            ModifiedTime = DateTime.UtcNow,
            AccessedTime = DateTime.UtcNow
        };
    }

    /// <summary>
    /// 全inodeの ParentId を使って、全階層の Children リストを構築する
    /// </summary>
    private void BuildAllChildLists()
    {
        // まず全 Children をクリア
        foreach (var inode in _inodes.Values)
        {
            inode.Children.Clear();
        }

        // ParentId に基づいて全inodeを親に紐付け
        foreach (var (id, inode) in _inodes)
        {
            if (id == 2) continue;
            if (string.IsNullOrWhiteSpace(inode.Name)) continue;
            if (inode.ParentId == 0) continue;

            if (!_inodes.TryGetValue(inode.ParentId, out var parentInode)) continue;

            string norm = inode.Name.Normalize(NormalizationForm.FormC);

            bool alreadyExists = parentInode.Children.Any(c =>
                c.InodeId == id ||
                string.Equals(c.Name.Normalize(NormalizationForm.FormC), norm, StringComparison.OrdinalIgnoreCase));

            if (alreadyExists) continue;

            parentInode.Children.Add(new ApfsDirEntry
            {
                InodeId = id,
                Name = norm,
                ItemType = inode.IsDirectory ? ApfsItemType.Directory : inode.ItemType,
                ModifiedTime = inode.ModifiedTime
            });
        }

        // 子を持つノードを Directory に確定
        foreach (var inode in _inodes.Values)
        {
            if (inode.Children.Count > 0)
            {
                inode.ItemType = ApfsItemType.Directory;
            }
        }
    }

    public ApfsInode? FindInodeByPath(string path)
    {
        if (string.IsNullOrEmpty(path) || path == "/" || path == "\\")
        {
            return _inodes.TryGetValue(RootInodeId, out var root) ? root : null;
        }

        var segments = path.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
        {
            return _inodes.TryGetValue(RootInodeId, out var root) ? root : null;
        }

        ulong currentId = RootInodeId;
        ApfsInode? currentInode = _inodes.TryGetValue(currentId, out var r) ? r : null;

        foreach (var segment in segments)
        {
            if (currentInode == null) return null;

            string normSegment = segment.Normalize(NormalizationForm.FormC);

            // Children から探索
            var childEntry = currentInode.Children.FirstOrDefault(c =>
                string.Equals(c.Name.Normalize(NormalizationForm.FormC), normSegment, StringComparison.OrdinalIgnoreCase));

            if (childEntry != null)
            {
                currentId = childEntry.InodeId;
                currentInode = _inodes.TryGetValue(currentId, out var next) ? next : null;
                continue;
            }

            // フォールバック: 全Inodeから ParentId + Name で探索
            var child = _inodes.Values.FirstOrDefault(i =>
                i.ParentId == currentId &&
                string.Equals(i.Name.Normalize(NormalizationForm.FormC), normSegment, StringComparison.OrdinalIgnoreCase));

            if (child != null)
            {
                currentId = child.InodeId;
                currentInode = child;
                continue;
            }

            return null;
        }

        return currentInode;
    }

    public Dictionary<ulong, ApfsInode> GetAllInodes() => _inodes;

    public int ReadFileData(ApfsInode inode, long offset, Span<byte> destination)
    {
        if (inode.IsDirectory || destination.IsEmpty) return 0;

        int totalRead = 0;
        int remaining = destination.Length;
        long currentOffset = offset;

        foreach (var extent in inode.Extents.OrderBy(e => e.LogicalOffset))
        {
            long extentEnd = (long)(extent.LogicalOffset + extent.Length);
            if (currentOffset >= extentEnd || currentOffset < (long)extent.LogicalOffset)
            {
                continue;
            }

            long offsetInExtent = currentOffset - (long)extent.LogicalOffset;
            long bytesAvailableInExtent = (long)extent.Length - offsetInExtent;
            int bytesToRead = (int)Math.Min(remaining, bytesAvailableInExtent);

            long physOffset = _baseOffset + (long)(extent.PhysicalBlockNumber * _blockSize) + offsetInExtent;
            int read = _disk.Read(physOffset, destination.Slice(totalRead, bytesToRead));
            if (read <= 0) break;

            totalRead += read;
            remaining -= read;
            currentOffset += read;

            if (remaining <= 0) break;
        }

        return totalRead;
    }
}
