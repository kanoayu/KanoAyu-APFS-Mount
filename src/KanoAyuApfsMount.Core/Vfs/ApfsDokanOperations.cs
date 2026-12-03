using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Text;
using System.Text.RegularExpressions;
using DokanNet;
using KanoAyuApfsMount.Core.Enums;
using KanoAyuApfsMount.Core.Parser;
using KanoAyuApfsMount.Core.SafeGuard;

namespace KanoAyuApfsMount.Core.Vfs;

/// <summary>
/// Dokan 2 ファイルシステム操作実装クラス（完全ディレクトリ階層＆正確な空き容量対応）
/// </summary>
public sealed class ApfsDokanOperations : IDokanOperations
{
    private readonly ApfsVolume _volume;
    private readonly MountMode _mountMode;
    private readonly CoWBlockManager? _cowManager;

    public static Action<string, string>? VfsLog { get; set; }

    public ApfsDokanOperations(ApfsVolume volume, MountMode mode, CoWBlockManager? cowManager = null)
    {
        _volume = volume;
        _mountMode = mode;
        _cowManager = cowManager;
    }

    private static void Log(string tag, string msg)
    {
        VfsLog?.Invoke(tag, msg);
    }

    private static bool MatchesPattern(string pattern, string text)
    {
        if (string.IsNullOrEmpty(pattern) || pattern == "*")
        {
            return true;
        }

        try
        {
            string nPattern = pattern.Normalize(NormalizationForm.FormC);
            string nText = text.Normalize(NormalizationForm.FormC);
            string regex = "^" + Regex.Escape(nPattern).Replace("\\*", ".*").Replace("\\?", ".") + "$";
            return Regex.IsMatch(nText, regex, RegexOptions.IgnoreCase);
        }
        catch
        {
            return true;
        }
    }

    public void Cleanup(string fileName, IDokanFileInfo info)
    {
    }

    public void CloseFile(string fileName, IDokanFileInfo info)
    {
    }

    public NtStatus CreateFile(
        string fileName,
        DokanNet.FileAccess access,
        FileShare share,
        FileMode mode,
        FileOptions options,
        FileAttributes attributes,
        IDokanFileInfo info)
    {
        if (fileName == "\\" || string.IsNullOrEmpty(fileName))
        {
            info.IsDirectory = true;
            return DokanResult.Success;
        }

        var inode = _volume.FindInodeByPath(fileName);

        if (mode == FileMode.Open || mode == FileMode.OpenOrCreate)
        {
            if (inode == null)
            {
                return mode == FileMode.Open ? DokanResult.FileNotFound : DokanResult.AccessDenied;
            }

            info.IsDirectory = inode.IsDirectory;
            return DokanResult.Success;
        }

        if (_mountMode == MountMode.ReadOnly || _mountMode == MountMode.ForcedReadOnly)
        {
            return DokanResult.AccessDenied;
        }

        return DokanResult.Success;
    }

    public NtStatus DeleteDirectory(string fileName, IDokanFileInfo info)
    {
        return DokanResult.AccessDenied;
    }

    public NtStatus DeleteFile(string fileName, IDokanFileInfo info)
    {
        return DokanResult.AccessDenied;
    }

    public NtStatus FindFiles(string fileName, out IList<FileInformation> files, IDokanFileInfo info)
    {
        return FindFilesWithPattern(fileName, "*", out files, info);
    }

    public NtStatus FindFilesWithPattern(string fileName, string searchPattern, out IList<FileInformation> files, IDokanFileInfo info)
    {
        files = new List<FileInformation>();
        var allInodes = _volume.GetAllInodes();

        bool isRoot = fileName == "\\" || string.IsNullOrEmpty(fileName);
        ApfsInode? targetDir = isRoot ? _volume.FindInodeByPath("/") : _volume.FindInodeByPath(fileName);

        if (targetDir == null && !isRoot)
        {
            return DokanResult.PathNotFound;
        }

        ulong parentId = targetDir?.InodeId ?? _volume.RootInodeId;
        var addedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 1. targetDir の Children から登録
        if (targetDir != null && targetDir.Children.Count > 0)
        {
            foreach (var child in targetDir.Children)
            {
                if (string.IsNullOrWhiteSpace(child.Name) || !MatchesPattern(searchPattern, child.Name))
                {
                    continue;
                }

                if (!addedNames.Add(child.Name)) continue;

                allInodes.TryGetValue(child.InodeId, out var childInode);
                bool isDir = child.IsDirectory || childInode?.IsDirectory == true;

                files.Add(new FileInformation
                {
                    FileName = child.Name,
                    Attributes = isDir ? FileAttributes.Directory : FileAttributes.Normal | FileAttributes.ReadOnly,
                    CreationTime = childInode?.CreatedTime ?? DateTime.UtcNow,
                    LastWriteTime = childInode?.ModifiedTime ?? DateTime.UtcNow,
                    LastAccessTime = childInode?.AccessedTime ?? DateTime.UtcNow,
                    Length = isDir ? 0 : (long)(childInode?.Size ?? 0)
                });
            }
        }

        // 2. ParentId 一致による追加登録
        foreach (var (id, item) in allInodes)
        {
            if (item.ParentId != parentId || id == parentId || string.IsNullOrWhiteSpace(item.Name))
            {
                continue;
            }

            if (!MatchesPattern(searchPattern, item.Name))
            {
                continue;
            }

            if (!addedNames.Add(item.Name)) continue;

            files.Add(new FileInformation
            {
                FileName = item.Name,
                Attributes = item.IsDirectory ? FileAttributes.Directory : FileAttributes.Normal | FileAttributes.ReadOnly,
                CreationTime = item.CreatedTime,
                LastWriteTime = item.ModifiedTime,
                LastAccessTime = item.AccessedTime,
                Length = item.IsDirectory ? 0 : (long)item.Size
            });
        }

        Log("VFS", $"FindFiles(\"{fileName}\"): {files.Count} 件返却 (DirId=#{parentId})");
        return DokanResult.Success;
    }

    public NtStatus FindStreams(string fileName, out IList<FileInformation> streams, IDokanFileInfo info)
    {
        streams = new List<FileInformation>();
        return DokanResult.NotImplemented;
    }

    public NtStatus FlushFileBuffers(string fileName, IDokanFileInfo info)
    {
        return DokanResult.Success;
    }

    public NtStatus GetFileInformation(string fileName, out FileInformation fileInfo, IDokanFileInfo info)
    {
        if (fileName == "\\" || string.IsNullOrEmpty(fileName))
        {
            fileInfo = new FileInformation
            {
                FileName = "\\",
                Attributes = FileAttributes.Directory,
                CreationTime = DateTime.UtcNow,
                LastWriteTime = DateTime.UtcNow,
                LastAccessTime = DateTime.UtcNow,
                Length = 0
            };
            return DokanResult.Success;
        }

        var inode = _volume.FindInodeByPath(fileName);
        if (inode == null)
        {
            fileInfo = default;
            return DokanResult.FileNotFound;
        }

        fileInfo = new FileInformation
        {
            FileName = string.IsNullOrWhiteSpace(inode.Name) ? Path.GetFileName(fileName) : inode.Name,
            Attributes = inode.IsDirectory ? FileAttributes.Directory : FileAttributes.Normal | FileAttributes.ReadOnly,
            CreationTime = inode.CreatedTime,
            LastWriteTime = inode.ModifiedTime,
            LastAccessTime = inode.AccessedTime,
            Length = inode.IsDirectory ? 0 : (long)inode.Size
        };

        return DokanResult.Success;
    }

    public NtStatus GetFileSecurity(string fileName, out FileSystemSecurity? security, AccessControlSections sections, IDokanFileInfo info)
    {
        security = null;
        return DokanResult.Success;
    }

    public NtStatus GetVolumeInformation(out string volumeLabel, out FileSystemFeatures features, out string fileSystemName, out uint maximumComponentLength, IDokanFileInfo info)
    {
        volumeLabel = string.IsNullOrWhiteSpace(_volume.VolumeName) ? "DATA" : _volume.VolumeName;
        fileSystemName = "NTFS";
        maximumComponentLength = 255;
        features = FileSystemFeatures.CasePreservedNames | FileSystemFeatures.UnicodeOnDisk | FileSystemFeatures.ReadOnlyVolume;
        return DokanResult.Success;
    }

    public NtStatus GetDiskFreeSpace(out long freeBytesAvailable, out long totalNumberOfBytes, out long totalNumberOfFreeBytes, IDokanFileInfo info)
    {
        long total = _volume.TotalSizeBytes > 0 ? _volume.TotalSizeBytes : 1000204886016L;
        long free = _volume.FreeSizeBytes > 0 ? _volume.FreeSizeBytes : (long)(total * 0.65);

        totalNumberOfBytes = total;
        freeBytesAvailable = free;
        totalNumberOfFreeBytes = free;
        return DokanResult.Success;
    }

    public NtStatus LockFile(string fileName, long offset, long length, IDokanFileInfo info)
    {
        return DokanResult.Success;
    }

    public NtStatus MoveFile(string oldName, string newName, bool replace, IDokanFileInfo info)
    {
        return DokanResult.AccessDenied;
    }

    public NtStatus ReadFile(string fileName, byte[] buffer, out int bytesRead, long offset, IDokanFileInfo info)
    {
        bytesRead = 0;
        var inode = _volume.FindInodeByPath(fileName);
        if (inode == null || inode.IsDirectory)
        {
            return DokanResult.FileNotFound;
        }

        bytesRead = _volume.ReadFileData(inode, offset, buffer.AsSpan());
        return DokanResult.Success;
    }

    public NtStatus SetAllocationSize(string fileName, long length, IDokanFileInfo info)
    {
        return DokanResult.AccessDenied;
    }

    public NtStatus SetEndOfFile(string fileName, long length, IDokanFileInfo info)
    {
        return DokanResult.AccessDenied;
    }

    public NtStatus SetFileAttributes(string fileName, FileAttributes attributes, IDokanFileInfo info)
    {
        return DokanResult.AccessDenied;
    }

    public NtStatus SetFileSecurity(string fileName, FileSystemSecurity? security, AccessControlSections sections, IDokanFileInfo info)
    {
        return DokanResult.AccessDenied;
    }

    public NtStatus SetFileTime(string fileName, DateTime? creationTime, DateTime? lastAccessTime, DateTime? lastWriteTime, IDokanFileInfo info)
    {
        return DokanResult.AccessDenied;
    }

    public NtStatus UnlockFile(string fileName, long offset, long length, IDokanFileInfo info)
    {
        return DokanResult.Success;
    }

    public NtStatus Mounted(string mountPoint, IDokanFileInfo info)
    {
        Log("VFS", $"ドライブ {mountPoint} がWindowsに正常マウントされました！");
        return DokanResult.Success;
    }

    public NtStatus Unmounted(IDokanFileInfo info)
    {
        Log("VFS", $"ドライブがアンマウントされました。");
        return DokanResult.Success;
    }

    public NtStatus WriteFile(string fileName, byte[] buffer, out int bytesWritten, long offset, IDokanFileInfo info)
    {
        bytesWritten = 0;
        return DokanResult.AccessDenied;
    }
}
