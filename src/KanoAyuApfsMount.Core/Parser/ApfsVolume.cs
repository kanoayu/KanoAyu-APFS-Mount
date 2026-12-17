using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Text;
using KanoAyuApfsMount.Core.Checksum;
using KanoAyuApfsMount.Core.Enums;
using KanoAyuApfsMount.Core.IO;
using KanoAyuApfsMount.Core.Structs;

namespace KanoAyuApfsMount.Core.Parser;

/// <summary>
/// Apple APFS 仕様完全準拠のボリュームパーサー（O(log N) オンデマンド B-Tree 解析）
/// </summary>
public sealed class ApfsVolume
{
    private readonly BlockCache _cache;
    private readonly int _blockSize;
    private readonly ulong _apsbPhysBlock;
    private readonly ulong _containerXid;

    private ApfsObjectMap? _volumeOmap;
    private ApfsFsBTree? _fsTree;

    private readonly ConcurrentDictionary<ulong, ApfsInode> _inodeCache = new();
    private readonly ConcurrentDictionary<ulong, IReadOnlyList<ApfsDirEntry>> _dirCache = new();

    public string VolumeName { get; private set; } = "Untitled";

    public Guid VolumeUuid { get; private set; }

    public uint FsIndex { get; private set; }

    public ushort VolumeRole { get; private set; }

    public ulong Features { get; private set; }

    public ulong IncompatibleFeatures { get; private set; }

    public ulong FsFlags { get; private set; }

    public ulong AllocatedBlocks { get; private set; }

    public ulong ContainerTotalBlocks { get; }

    public ulong ContainerFreeBlocks { get; }

    public ulong NumFiles { get; private set; }

    public ulong NumDirectories { get; private set; }

    public ulong NumSnapshots { get; private set; }

    public ulong OmapPhysBlock { get; private set; }

    public ulong RootTreeVirtOid { get; private set; }

    public ulong RootTreePhysBlock { get; private set; }

    public DateTime LastModifiedTime { get; private set; }

    public bool IsEncrypted { get; private set; }

    public bool IsCaseInsensitive => (IncompatibleFeatures & ApfsConstants.ApfsIncompatCaseInsensitive) != 0;

    public bool IsChecksumValid { get; private set; }

    public bool IsValid { get; private set; }

    public long TotalSizeBytes => (long)ContainerTotalBlocks * _blockSize;

    public long FreeSizeBytes => (long)ContainerFreeBlocks * _blockSize;

    public long UsedVolumeBytes => (long)AllocatedBlocks * _blockSize;

    public string RoleDisplayName => VolumeRole switch
    {
        0 => "Data / Standard",
        1 => "System",
        2 => "User",
        4 => "Recovery",
        8 => "VM",
        16 => "Preboot",
        64 => "Data",
        _ => $"Role 0x{VolumeRole:X}"
    };

    public ApfsVolume(
        BlockCache cache,
        int blockSize,
        ulong apsbPhysBlock,
        ulong containerXid,
        ulong containerTotalBlocks,
        ulong containerFreeBlocks)
    {
        _cache = cache;
        _blockSize = blockSize;
        _apsbPhysBlock = apsbPhysBlock;
        _containerXid = containerXid;
        ContainerTotalBlocks = containerTotalBlocks;
        ContainerFreeBlocks = containerFreeBlocks;
    }

    public bool Initialize()
    {
        byte[]? buf = _cache.ReadBlock(_apsbPhysBlock);
        if (buf == null || buf.Length < 960)
        {
            return false;
        }

        uint magic = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(32, 4));
        if (magic != ApfsConstants.MagicApsb)
        {
            return false;
        }

        IsChecksumValid = Fletcher64.VerifyBlock(buf);
        ParseSuperblockFields(buf);

        if (IsEncrypted)
        {
            IsValid = true;
            return true;
        }

        _volumeOmap = new ApfsObjectMap(_cache, _blockSize, OmapPhysBlock);
        if (!_volumeOmap.Initialize())
        {
            return false;
        }

        if (!_volumeOmap.TryResolve(RootTreeVirtOid, _containerXid, out long rootPhys))
        {
            return false;
        }

        RootTreePhysBlock = (ulong)rootPhys;
        _fsTree = new ApfsFsBTree(_cache, _blockSize, _volumeOmap, RootTreePhysBlock, _containerXid);
        IsValid = true;
        return true;
    }

    private void ParseSuperblockFields(byte[] buf)
    {
        FsIndex = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(36, 4));
        Features = BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(40, 8));
        IncompatibleFeatures = BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(56, 8));
        AllocatedBlocks = BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(88, 8));
        OmapPhysBlock = BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(128, 8));
        RootTreeVirtOid = BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(136, 8));
        NumFiles = BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(184, 8));
        NumDirectories = BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(192, 8));
        NumSnapshots = BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(216, 8));
        VolumeUuid = new Guid(buf.AsSpan(240, 16));
        LastModifiedTime = UnixNanoToDateTime(BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(256, 8)));
        FsFlags = BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(264, 8));
        VolumeRole = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(696, 2));

        IsEncrypted = (FsFlags & ApfsConstants.ApfsFsUnencrypted) == 0;
        VolumeName = ReadNullTermUtf8(buf.AsSpan(704, Math.Min(256, buf.Length - 704)));

        if (string.IsNullOrWhiteSpace(VolumeName))
        {
            VolumeName = $"APFS Volume {FsIndex}";
        }
    }

    /// <summary>
    /// 指定 Inode ID のメタデータを B-Tree からオンデマンド取得する
    /// </summary>
    public ApfsInode? GetInode(ulong inodeId)
    {
        if (IsEncrypted || _fsTree == null)
        {
            return null;
        }

        if (_inodeCache.TryGetValue(inodeId, out var cached))
        {
            return cached;
        }

        var records = _fsTree.QueryRecords(inodeId, ApfsConstants.RecTypeInode);
        if (records.Count == 0)
        {
            return null;
        }

        ApfsInode? parsed = ParseInodeRecord(inodeId, records[0].Value);
        if (parsed == null)
        {
            return null;
        }

        if (parsed.IsCompressed && parsed.Size == 0)
        {
            TryPopulateDecmpfsSize(parsed);
        }

        _inodeCache[inodeId] = parsed;
        return parsed;
    }

    /// <summary>
    /// 指定ディレクトリ Inode ID の直下エントリ一覧をオンデマンド取得する
    /// </summary>
    public IReadOnlyList<ApfsDirEntry> ListDirectory(ulong dirInodeId)
    {
        if (IsEncrypted || _fsTree == null)
        {
            return [];
        }

        if (_dirCache.TryGetValue(dirInodeId, out var cached))
        {
            return cached;
        }

        var records = _fsTree.QueryRecords(dirInodeId, ApfsConstants.RecTypeDirRec);
        var entries = new List<ApfsDirEntry>(records.Count);

        foreach (var rec in records)
        {
            ApfsDirEntry? entry = ParseDirRecord(dirInodeId, rec.Key, rec.Value);
            if (entry != null)
            {
                entries.Add(entry);
            }
        }

        entries.Sort(CompareDirEntries);
        _dirCache[dirInodeId] = entries;
        return entries;
    }

    /// <summary>
    /// ルート "/" からの相対パス（"/" または "\" 区切り）で Inode を O(depth) 解決する
    /// </summary>
    public ApfsInode? FindInodeByPath(string path)
    {
        if (IsEncrypted || _fsTree == null)
        {
            return null;
        }

        if (string.IsNullOrEmpty(path) || path == "/" || path == "\\")
        {
            return GetInode(ApfsConstants.RootDirInodeId);
        }

        string[] segments = path.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
        {
            return GetInode(ApfsConstants.RootDirInodeId);
        }

        ulong currentId = ApfsConstants.RootDirInodeId;
        string matchedName = "/";

        foreach (string seg in segments)
        {
            string normSeg = seg.Normalize(NormalizationForm.FormC);
            var children = ListDirectory(currentId);
            ApfsDirEntry? match = FindMatchingEntry(children, normSeg);

            if (match == null)
            {
                return null;
            }

            currentId = match.InodeId;
            matchedName = match.Name;
        }

        ApfsInode? inode = GetInode(currentId);
        if (inode != null && string.IsNullOrEmpty(inode.Name))
        {
            inode.Name = matchedName;
        }

        return inode;
    }

    /// <summary>
    /// ファイル実データを指定オフセットから読み出す（スパース・透過圧縮・PrivateId対応）
    /// </summary>
    public int ReadFileData(ApfsInode inode, long offset, Span<byte> destination)
    {
        if (IsEncrypted || _fsTree == null || inode.IsDirectory || destination.IsEmpty)
        {
            return 0;
        }

        if (offset < 0 || offset >= (long)inode.Size)
        {
            return 0;
        }

        int maxToRead = (int)Math.Min(destination.Length, (long)inode.Size - offset);
        if (maxToRead <= 0)
        {
            return 0;
        }

        if (inode.IsCompressed)
        {
            byte[]? decompressed = EnsureDecompressedData(inode);
            if (decompressed != null)
            {
                int avail = Math.Min(maxToRead, Math.Max(0, decompressed.Length - (int)offset));
                if (avail > 0)
                {
                    decompressed.AsSpan((int)offset, avail).CopyTo(destination);
                }

                return avail;
            }
        }

        var extents = GetOrLoadExtents(inode);
        return ReadFromExtents(extents, offset, destination.Slice(0, maxToRead));
    }

    /// <summary>
    /// シンボリックリンクのリンク先文字列を取得する
    /// </summary>
    public string? ReadSymlinkTarget(ulong inodeId)
    {
        byte[]? data = ReadXattrBytes(inodeId, "com.apple.fs.symlink");
        if (data == null || data.Length == 0)
        {
            return null;
        }

        return ReadNullTermUtf8(data);
    }

    private IReadOnlyList<ApfsExtent> GetOrLoadExtents(ApfsInode inode)
    {
        if (inode.CachedExtents != null)
        {
            return inode.CachedExtents;
        }

        ulong extentOwnerId = inode.PrivateId > 0 ? inode.PrivateId : inode.InodeId;
        var list = QueryExtentsByOwner(extentOwnerId);
        inode.CachedExtents = list;
        return list;
    }

    private List<ApfsExtent> QueryExtentsByOwner(ulong ownerObjId)
    {
        var records = _fsTree!.QueryRecords(ownerObjId, ApfsConstants.RecTypeFileExtent);
        var list = new List<ApfsExtent>(records.Count);

        foreach (var rec in records)
        {
            if (rec.Key.Length < 16 || rec.Value.Length < 16)
            {
                continue;
            }

            ulong logicalOff = BinaryPrimitives.ReadUInt64LittleEndian(rec.Key.AsSpan(8, 8));
            ulong lenAndFlags = BinaryPrimitives.ReadUInt64LittleEndian(rec.Value.AsSpan(0, 8));
            ulong physBlock = BinaryPrimitives.ReadUInt64LittleEndian(rec.Value.AsSpan(8, 8));
            ulong cryptoId = rec.Value.Length >= 24
                ? BinaryPrimitives.ReadUInt64LittleEndian(rec.Value.AsSpan(16, 8))
                : 0;

            ulong length = lenAndFlags & 0x00FFFFFFFFFFFFFFUL;
            if (length == 0)
            {
                continue;
            }

            list.Add(new ApfsExtent
            {
                LogicalOffset = logicalOff,
                PhysicalBlockNumber = physBlock,
                Length = length,
                CryptoId = cryptoId
            });
        }

        list.Sort((a, b) => a.LogicalOffset.CompareTo(b.LogicalOffset));
        return list;
    }

    private int ReadFromExtents(IReadOnlyList<ApfsExtent> extents, long offset, Span<byte> target)
    {
        target.Clear();
        int totalProcessed = 0;
        long cursor = offset;
        int remaining = target.Length;

        if (extents.Count == 0)
        {
            return target.Length;
        }

        int idx = FindFirstExtentIndex(extents, (ulong)cursor);

        while (remaining > 0 && idx < extents.Count)
        {
            var ext = extents[idx];
            long extStart = (long)ext.LogicalOffset;
            long extEnd = extStart + (long)ext.Length;

            if (extEnd <= cursor)
            {
                idx++;
                continue;
            }

            if (extStart > cursor)
            {
                int holeBytes = (int)Math.Min(remaining, extStart - cursor);
                totalProcessed += holeBytes;
                cursor += holeBytes;
                remaining -= holeBytes;
                continue;
            }

            long offsetInExt = cursor - extStart;
            int chunk = (int)Math.Min(remaining, (long)ext.Length - offsetInExt);

            if (ext.PhysicalBlockNumber > 0)
            {
                long containerByteOff = ((long)ext.PhysicalBlockNumber * _blockSize) + offsetInExt;
                _cache.ReadRawRange(containerByteOff, target.Slice(totalProcessed, chunk));
            }

            totalProcessed += chunk;
            cursor += chunk;
            remaining -= chunk;
            idx++;
        }

        return target.Length;
    }

    private static int FindFirstExtentIndex(IReadOnlyList<ApfsExtent> extents, ulong offset)
    {
        int low = 0;
        int high = extents.Count - 1;
        int result = extents.Count;

        while (low <= high)
        {
            int mid = low + ((high - low) / 2);
            ulong extEnd = extents[mid].LogicalOffset + extents[mid].Length;

            if (extEnd > offset)
            {
                result = mid;
                high = mid - 1;
            }
            else
            {
                low = mid + 1;
            }
        }

        return result;
    }

    private byte[]? EnsureDecompressedData(ApfsInode inode)
    {
        if (inode.CachedDecompressedData != null)
        {
            return inode.CachedDecompressedData;
        }

        byte[]? decmpfs = ReadXattrBytes(inode.InodeId, "com.apple.decmpfs");
        if (decmpfs == null)
        {
            return null;
        }

        byte[]? rsrcFork = ReadXattrBytes(inode.InodeId, "com.apple.ResourceFork");
        byte[]? decoded = DecmpfsDecompressor.Decompress(decmpfs, rsrcFork ?? ReadOnlySpan<byte>.Empty);

        if (decoded != null)
        {
            inode.CachedDecompressedData = decoded;
            inode.Size = (ulong)decoded.Length;
        }

        return decoded;
    }

    private void TryPopulateDecmpfsSize(ApfsInode inode)
    {
        byte[]? decmpfs = ReadXattrBytes(inode.InodeId, "com.apple.decmpfs");
        if (decmpfs != null && DecmpfsDecompressor.TryReadUncompressedSize(decmpfs, out ulong uncompSize))
        {
            inode.Size = uncompSize;
        }
    }

    private byte[]? ReadXattrBytes(ulong inodeId, string attrName)
    {
        var records = _fsTree!.QueryRecords(inodeId, ApfsConstants.RecTypeXattr);

        foreach (var rec in records)
        {
            if (rec.Key.Length < 10 || rec.Value.Length < 4)
            {
                continue;
            }

            ushort nameLen = BinaryPrimitives.ReadUInt16LittleEndian(rec.Key.AsSpan(8, 2));
            int availLen = Math.Min((int)nameLen, rec.Key.Length - 10);
            if (availLen <= 0)
            {
                continue;
            }

            string name = ReadNullTermUtf8(rec.Key.AsSpan(10, availLen));
            if (!string.Equals(name, attrName, StringComparison.Ordinal))
            {
                continue;
            }

            ushort flags = BinaryPrimitives.ReadUInt16LittleEndian(rec.Value.AsSpan(0, 2));
            ushort xdataLen = BinaryPrimitives.ReadUInt16LittleEndian(rec.Value.AsSpan(2, 2));

            if ((flags & ApfsConstants.XattrDataEmbedded) != 0)
            {
                int copyLen = Math.Min((int)xdataLen, rec.Value.Length - 4);
                return copyLen > 0 ? rec.Value.AsSpan(4, copyLen).ToArray() : [];
            }

            if ((flags & ApfsConstants.XattrDataStream) != 0 && rec.Value.Length >= 20)
            {
                ulong xattrObjId = BinaryPrimitives.ReadUInt64LittleEndian(rec.Value.AsSpan(4, 8));
                ulong streamSize = BinaryPrimitives.ReadUInt64LittleEndian(rec.Value.AsSpan(12, 8));
                if (streamSize == 0 || streamSize > 128UL * 1024 * 1024)
                {
                    return null;
                }

                byte[] buf = new byte[(int)streamSize];
                var extents = QueryExtentsByOwner(xattrObjId);
                ReadFromExtents(extents, 0, buf);
                return buf;
            }
        }

        return null;
    }

    private static ApfsInode? ParseInodeRecord(ulong inodeId, byte[] val)
    {
        if (val.Length < 92)
        {
            return null;
        }

        ulong parentId = BinaryPrimitives.ReadUInt64LittleEndian(val.AsSpan(0, 8));
        ulong privateId = BinaryPrimitives.ReadUInt64LittleEndian(val.AsSpan(8, 8));
        ulong createNano = BinaryPrimitives.ReadUInt64LittleEndian(val.AsSpan(16, 8));
        ulong modNano = BinaryPrimitives.ReadUInt64LittleEndian(val.AsSpan(24, 8));
        ulong changeNano = BinaryPrimitives.ReadUInt64LittleEndian(val.AsSpan(32, 8));
        ulong accessNano = BinaryPrimitives.ReadUInt64LittleEndian(val.AsSpan(40, 8));
        uint bsdFlags = BinaryPrimitives.ReadUInt32LittleEndian(val.AsSpan(68, 4));
        uint uid = BinaryPrimitives.ReadUInt32LittleEndian(val.AsSpan(72, 4));
        uint gid = BinaryPrimitives.ReadUInt32LittleEndian(val.AsSpan(76, 4));
        ushort mode = BinaryPrimitives.ReadUInt16LittleEndian(val.AsSpan(80, 2));
        ulong uncompSize = BinaryPrimitives.ReadUInt64LittleEndian(val.AsSpan(84, 8));

        ParseInodeXFields(val, out string xfName, out ulong dstreamSize, out ulong allocSize);

        ApfsItemType itemType = (mode & ApfsConstants.SIfmt) switch
        {
            ApfsConstants.SIfdir => ApfsItemType.Directory,
            ApfsConstants.SIfreg => ApfsItemType.File,
            ApfsConstants.SIflnk => ApfsItemType.SymbolicLink,
            _ => ApfsItemType.Special
        };

        ulong finalSize = dstreamSize > 0 ? dstreamSize : uncompSize;
        string cleanName = string.IsNullOrEmpty(xfName) ? string.Empty : SanitizeWinName(xfName.Normalize(NormalizationForm.FormC));

        return new ApfsInode
        {
            InodeId = inodeId,
            ParentId = parentId,
            PrivateId = privateId,
            Name = cleanName,
            ItemType = itemType,
            Size = itemType == ApfsItemType.Directory ? 0 : finalSize,
            AllocatedSize = allocSize,
            Mode = mode,
            BsdFlags = bsdFlags,
            Uid = uid,
            Gid = gid,
            CreatedTime = UnixNanoToDateTime(createNano),
            ModifiedTime = UnixNanoToDateTime(modNano),
            ChangedTime = UnixNanoToDateTime(changeNano),
            AccessedTime = UnixNanoToDateTime(accessNano)
        };
    }

    private static void ParseInodeXFields(byte[] val, out string name, out ulong dstreamSize, out ulong allocSize)
    {
        name = string.Empty;
        dstreamSize = 0;
        allocSize = 0;

        if (val.Length < 96)
        {
            return;
        }

        ushort numExts = BinaryPrimitives.ReadUInt16LittleEndian(val.AsSpan(92, 2));
        int headersEnd = 96 + (numExts * 4);

        if (numExts == 0 || headersEnd > val.Length)
        {
            return;
        }

        int dataOff = headersEnd;

        for (int i = 0; i < numExts; i++)
        {
            int hdrPos = 96 + (i * 4);
            byte xType = val[hdrPos];
            ushort xSize = BinaryPrimitives.ReadUInt16LittleEndian(val.AsSpan(hdrPos + 2, 2));

            if (dataOff + xSize > val.Length)
            {
                break;
            }

            if (xType == ApfsConstants.InoExtName && xSize > 0)
            {
                name = ReadNullTermUtf8(val.AsSpan(dataOff, xSize));
            }
            else if (xType == ApfsConstants.InoExtDstream && xSize >= 16)
            {
                dstreamSize = BinaryPrimitives.ReadUInt64LittleEndian(val.AsSpan(dataOff, 8));
                allocSize = BinaryPrimitives.ReadUInt64LittleEndian(val.AsSpan(dataOff + 8, 8));
            }

            int alignedSize = (xSize + 7) & ~7;
            dataOff += alignedSize;
        }
    }

    private ApfsDirEntry? ParseDirRecord(ulong parentId, byte[] key, byte[] val)
    {
        if (key.Length < 11 || val.Length < 18)
        {
            return null;
        }

        string rawName = ExtractDirKeyName(key);
        if (string.IsNullOrEmpty(rawName))
        {
            return null;
        }

        ulong childId = BinaryPrimitives.ReadUInt64LittleEndian(val.AsSpan(0, 8));
        ulong dateAddedNano = BinaryPrimitives.ReadUInt64LittleEndian(val.AsSpan(8, 8));
        ushort flags = BinaryPrimitives.ReadUInt16LittleEndian(val.AsSpan(16, 2));

        ApfsItemType itemType = (flags & ApfsConstants.DrecTypeMask) switch
        {
            ApfsConstants.DtDir => ApfsItemType.Directory,
            ApfsConstants.DtReg => ApfsItemType.File,
            ApfsConstants.DtLnk => ApfsItemType.SymbolicLink,
            _ => ApfsItemType.Special
        };

        string nfcName = rawName.Normalize(NormalizationForm.FormC);
        string winName = SanitizeWinName(nfcName);

        return new ApfsDirEntry
        {
            InodeId = childId,
            ParentId = parentId,
            RawName = rawName,
            Name = winName,
            ItemType = itemType,
            DateAdded = UnixNanoToDateTime(dateAddedNano),
            ModifiedTime = UnixNanoToDateTime(dateAddedNano),
            IsHidden = winName.StartsWith('.')
        };
    }

    private static string ExtractDirKeyName(byte[] key)
    {
        if (key.Length >= 12)
        {
            uint lenAndHash = BinaryPrimitives.ReadUInt32LittleEndian(key.AsSpan(8, 4));
            int hashedNameLen = (int)(lenAndHash & 0x3FF);

            if (hashedNameLen > 0 && 12 + hashedNameLen == key.Length)
            {
                return ReadNullTermUtf8(key.AsSpan(12, hashedNameLen));
            }
        }

        ushort plainNameLen = BinaryPrimitives.ReadUInt16LittleEndian(key.AsSpan(8, 2));
        int avail = Math.Min((int)plainNameLen, key.Length - 10);
        return avail > 0 ? ReadNullTermUtf8(key.AsSpan(10, avail)) : string.Empty;
    }

    private static ApfsDirEntry? FindMatchingEntry(IReadOnlyList<ApfsDirEntry> entries, string normSegment)
    {
        foreach (var entry in entries)
        {
            if (string.Equals(entry.Name, normSegment, StringComparison.OrdinalIgnoreCase))
            {
                return entry;
            }
        }

        return null;
    }

    private static int CompareDirEntries(ApfsDirEntry a, ApfsDirEntry b)
    {
        if (a.IsDirectory != b.IsDirectory)
        {
            return a.IsDirectory ? -1 : 1;
        }

        return StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name);
    }

    private static string SanitizeWinName(string name)
    {
        var sb = new StringBuilder(name.Length);

        foreach (char c in name)
        {
            sb.Append(c switch
            {
                ':' => '：',
                '*' => '＊',
                '?' => '？',
                '"' => '”',
                '<' => '＜',
                '>' => '＞',
                '|' => '｜',
                '/' => '／',
                '\\' => '＼',
                _ => c
            });
        }

        return sb.ToString();
    }

    private static string ReadNullTermUtf8(ReadOnlySpan<byte> bytes)
    {
        int nulIdx = bytes.IndexOf((byte)0);
        ReadOnlySpan<byte> slice = nulIdx >= 0 ? bytes.Slice(0, nulIdx) : bytes;
        return Encoding.UTF8.GetString(slice);
    }

    private static DateTime UnixNanoToDateTime(ulong nanoSec)
    {
        if (nanoSec == 0)
        {
            return DateTime.UnixEpoch;
        }

        try
        {
            long ticks = (long)(nanoSec / 100);
            return DateTime.UnixEpoch.AddTicks(ticks).ToLocalTime();
        }
        catch
        {
            return DateTime.UnixEpoch;
        }
    }
}
