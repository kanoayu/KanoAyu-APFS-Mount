using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using DokanNet;
using KanoAyuApfsMount.Core.Enums;
using KanoAyuApfsMount.Core.Parser;
using KanoAyuApfsMount.Core.SafeGuard;
using DokanFileAccess = DokanNet.FileAccess;

namespace KanoAyuApfsMount.Core.Vfs;

/// <summary>
/// Dokan 2 (v2.3+) 用 APFS 仮想ファイルシステム操作実装
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class ApfsDokanOperations : IDokanOperations
{
    private const DokanFileAccess WriteAccessMask =
        DokanFileAccess.WriteData |
        DokanFileAccess.AppendData |
        DokanFileAccess.WriteExtendedAttributes |
        DokanFileAccess.WriteAttributes |
        DokanFileAccess.Delete |
        DokanFileAccess.GenericWrite;

    private readonly ApfsVolume _volume;
    private readonly MountMode _mode;
    private readonly WriteOverlayStore? _overlay;
    private readonly Action<string, string>? _log;
    private readonly Action<string>? _onMounted;
    private readonly DirectorySecurity _dirSecurity;
    private readonly FileSecurity _fileSecurity;

    public ApfsDokanOperations(
        ApfsVolume volume,
        MountMode mode,
        WriteOverlayStore? overlay = null,
        Action<string, string>? log = null,
        Action<string>? onMounted = null)
    {
        _volume = volume;
        _mode = mode;
        _overlay = overlay;
        _log = log;
        _onMounted = onMounted;
        _dirSecurity = BuildDirectorySecurity(mode);
        _fileSecurity = BuildFileSecurity(mode);
    }

    public NtStatus CreateFile(
        string fileName,
        DokanFileAccess access,
        FileShare share,
        FileMode mode,
        FileOptions options,
        FileAttributes attributes,
        IDokanFileInfo info)
    {
        string normPath = WriteOverlayStore.NormalizePath(fileName);

        if (normPath == "\\")
        {
            info.IsDirectory = true;
            info.Context = new HandleContext(normPath, _volume.GetInode(Structs.ApfsConstants.RootDirInodeId), null, true);
            return DokanResult.Success;
        }

        if (_mode == MountMode.ReadOnly)
        {
            return OpenReadOnly(normPath, access, mode, info);
        }

        return OpenWithOverlay(normPath, access, mode, attributes, info);
    }

    private NtStatus OpenReadOnly(string normPath, DokanFileAccess access, FileMode mode, IDokanFileInfo info)
    {
        bool wantsWrite = (access & WriteAccessMask) != 0;
        bool isCreateOrTrunc = mode is FileMode.Create or FileMode.CreateNew or FileMode.Truncate or FileMode.Append;

        if (wantsWrite || isCreateOrTrunc)
        {
            return DokanResult.AccessDenied;
        }

        ApfsInode? inode = _volume.FindInodeByPath(normPath);
        if (inode == null)
        {
            return CheckParentExists(normPath) ? DokanResult.FileNotFound : DokanResult.PathNotFound;
        }

        if (info.IsDirectory && !inode.IsDirectory)
        {
            return DokanResult.NotADirectory;
        }

        info.IsDirectory = inode.IsDirectory;
        info.Context = new HandleContext(normPath, inode, null, inode.IsDirectory);
        return DokanResult.Success;
    }

    private NtStatus OpenWithOverlay(
        string normPath,
        DokanFileAccess access,
        FileMode mode,
        FileAttributes attributes,
        IDokanFileInfo info)
    {
        bool isDeleted = _overlay!.IsDeleted(normPath);
        bool hasOvFile = _overlay.HasOverlayFile(normPath, out string localPath);
        bool hasOvDir = _overlay.HasOverlayDirectory(normPath, out _);
        ApfsInode? baseInode = isDeleted ? null : _volume.FindInodeByPath(normPath);

        bool exists = hasOvFile || hasOvDir || baseInode != null;
        bool isDir = hasOvDir || (!hasOvFile && baseInode?.IsDirectory == true);
        bool requestsDir = info.IsDirectory || ((attributes & FileAttributes.Directory) != 0 && !exists);

        if (requestsDir)
        {
            return OpenOverlayDirectory(normPath, mode, exists, isDir, baseInode, info);
        }

        if (exists && isDir)
        {
            info.IsDirectory = true;
            info.Context = new HandleContext(normPath, baseInode, null, true);
            return DokanResult.Success;
        }

        return OpenOverlayFile(normPath, access, mode, exists, hasOvFile, localPath, baseInode, info);
    }

    private NtStatus OpenOverlayDirectory(
        string normPath,
        FileMode mode,
        bool exists,
        bool isDir,
        ApfsInode? baseInode,
        IDokanFileInfo info)
    {
        if (!ParentDirectoryExists(normPath))
        {
            return DokanResult.PathNotFound;
        }

        if (mode == FileMode.CreateNew)
        {
            if (exists)
            {
                return DokanResult.AlreadyExists;
            }

            _overlay!.CreateOverlayDirectory(normPath);
            info.IsDirectory = true;
            info.Context = new HandleContext(normPath, null, null, true);
            return DokanResult.Success;
        }

        if (mode == FileMode.OpenOrCreate)
        {
            if (exists && !isDir)
            {
                return DokanResult.NotADirectory;
            }

            if (!exists)
            {
                _overlay!.CreateOverlayDirectory(normPath);
            }

            info.IsDirectory = true;
            info.Context = new HandleContext(normPath, baseInode, null, true);
            return exists ? DokanResult.AlreadyExists : DokanResult.Success;
        }

        if (!exists)
        {
            return DokanResult.FileNotFound;
        }

        if (!isDir)
        {
            return DokanResult.NotADirectory;
        }

        info.IsDirectory = true;
        info.Context = new HandleContext(normPath, baseInode, null, true);
        return DokanResult.Success;
    }

    private NtStatus OpenOverlayFile(
        string normPath,
        DokanFileAccess access,
        FileMode mode,
        bool exists,
        bool hasOvFile,
        string localPath,
        ApfsInode? baseInode,
        IDokanFileInfo info)
    {
        if (!ParentDirectoryExists(normPath))
        {
            return DokanResult.PathNotFound;
        }

        if (mode == FileMode.CreateNew && exists)
        {
            return DokanResult.AlreadyExists;
        }

        if (mode is FileMode.Open or FileMode.Truncate && !exists)
        {
            return DokanResult.FileNotFound;
        }

        if (mode is FileMode.Create or FileMode.CreateNew or FileMode.Truncate)
        {
            string createdPath = _overlay!.CreateEmptyOverlayFile(normPath);
            info.Context = new HandleContext(normPath, baseInode, createdPath, false);
            return mode == FileMode.Create && exists ? DokanResult.AlreadyExists : DokanResult.Success;
        }

        // 遅延 CoW: Open / OpenOrCreate では元ファイルをコピーせず、実際の WriteFile / SetEndOfFile 時まで先送りする
        string? overlayPath = hasOvFile ? localPath : null;
        if (!exists && mode == FileMode.OpenOrCreate)
        {
            overlayPath = _overlay!.CreateEmptyOverlayFile(normPath);
        }

        info.Context = new HandleContext(normPath, baseInode, overlayPath, false);
        return DokanResult.Success;
    }

    public void Cleanup(string fileName, IDokanFileInfo info)
    {
        if (_mode != MountMode.ReadWriteOverlay || !info.DeletePending || _overlay == null)
        {
            return;
        }

        string normPath = WriteOverlayStore.NormalizePath(fileName);
        OverlayBasePresence presence = _volume.FindInodeByPath(normPath) != null
            ? OverlayBasePresence.ExistsInBase
            : OverlayBasePresence.OverlayOnly;

        _overlay.MarkDeleted(normPath, presence);
    }

    public void CloseFile(string fileName, IDokanFileInfo info)
    {
        info.Context = null;
    }

    public NtStatus ReadFile(string fileName, byte[] buffer, out int bytesRead, long offset, IDokanFileInfo info)
    {
        bytesRead = 0;
        var ctx = info.Context as HandleContext;

        if (ctx?.LocalOverlayPath != null && File.Exists(ctx.LocalOverlayPath))
        {
            using var fs = new FileStream(ctx.LocalOverlayPath, FileMode.Open, System.IO.FileAccess.Read, FileShare.ReadWrite);
            if (offset < fs.Length)
            {
                fs.Seek(offset, SeekOrigin.Begin);
                bytesRead = fs.Read(buffer, 0, buffer.Length);
            }

            return DokanResult.Success;
        }

        ApfsInode? inode = ctx?.BaseInode ?? _volume.FindInodeByPath(fileName);
        if (inode == null || inode.IsDirectory)
        {
            return DokanResult.FileNotFound;
        }

        bytesRead = _volume.ReadFileData(inode, offset, buffer.AsSpan());
        return DokanResult.Success;
    }

    public NtStatus WriteFile(string fileName, byte[] buffer, out int bytesWritten, long offset, IDokanFileInfo info)
    {
        bytesWritten = 0;

        if (_mode == MountMode.ReadOnly || _overlay == null)
        {
            return DokanResult.AccessDenied;
        }

        var ctx = info.Context as HandleContext;
        string path = ctx?.LocalOverlayPath ?? _overlay.EnsureWritableCopy(fileName, _volume, ctx?.BaseInode);
        if (ctx != null && ctx.LocalOverlayPath == null)
        {
            ctx.LocalOverlayPath = path;
        }

        using var fs = new FileStream(path, FileMode.OpenOrCreate, System.IO.FileAccess.Write, FileShare.ReadWrite);
        long writePos = info.WriteToEndOfFile ? fs.Length : offset;
        fs.Seek(writePos, SeekOrigin.Begin);
        fs.Write(buffer, 0, buffer.Length);
        bytesWritten = buffer.Length;
        return DokanResult.Success;
    }

    public NtStatus FlushFileBuffers(string fileName, IDokanFileInfo info) => DokanResult.Success;

    public NtStatus GetFileInformation(string fileName, out FileInformation fileInfo, IDokanFileInfo info)
    {
        string normPath = WriteOverlayStore.NormalizePath(fileName);

        if (normPath == "\\")
        {
            fileInfo = CreateRootFileInfo();
            return DokanResult.Success;
        }

        if (_overlay != null)
        {
            if (_overlay.IsDeleted(normPath) && !_overlay.HasOverlayFile(normPath, out _) && !_overlay.HasOverlayDirectory(normPath, out _))
            {
                fileInfo = default;
                return DokanResult.FileNotFound;
            }

            if (TryGetOverlayFileInfo(normPath, out fileInfo))
            {
                return DokanResult.Success;
            }
        }

        var ctx = info.Context as HandleContext;
        ApfsInode? inode = ctx?.BaseInode ?? _volume.FindInodeByPath(normPath);

        if (inode == null)
        {
            fileInfo = default;
            return DokanResult.FileNotFound;
        }

        fileInfo = BuildFileInfo(Path.GetFileName(normPath), inode);
        return DokanResult.Success;
    }

    public NtStatus FindFiles(string fileName, out IList<FileInformation> files, IDokanFileInfo info)
    {
        files = new List<FileInformation>();
        string normDir = WriteOverlayStore.NormalizePath(fileName);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (_overlay != null)
        {
            AddOverlayEntries(normDir, files, seen);
        }

        ApfsInode? dirInode = normDir == "\\"
            ? _volume.GetInode(Structs.ApfsConstants.RootDirInodeId)
            : _volume.FindInodeByPath(normDir);

        if (dirInode != null && dirInode.IsDirectory)
        {
            var entries = _volume.ListDirectory(dirInode.InodeId);
            foreach (var entry in entries)
            {
                string childPath = normDir == "\\" ? "\\" + entry.Name : normDir + "\\" + entry.Name;
                if (_overlay != null && _overlay.IsDeleted(childPath))
                {
                    continue;
                }

                if (!seen.Add(entry.Name))
                {
                    continue;
                }

                ApfsInode? childInode = _volume.GetInode(entry.InodeId);
                files.Add(childInode != null ? BuildFileInfo(entry.Name, childInode) : BuildDirEntryInfo(entry));
            }
        }

        return DokanResult.Success;
    }

    /// <summary>
    /// NotImplemented を返すことで dokan2.dll ネイティブの Windows カーネル準拠ワイルドカード処理を有効化する
    /// </summary>
    public NtStatus FindFilesWithPattern(string fileName, string searchPattern, out IList<FileInformation> files, IDokanFileInfo info)
    {
        files = [];
        return DokanResult.NotImplemented;
    }

    public NtStatus FindStreams(string fileName, out IList<FileInformation> streams, IDokanFileInfo info)
    {
        streams = [];
        return DokanResult.NotImplemented;
    }

    public NtStatus GetFileSecurity(string fileName, out FileSystemSecurity? security, AccessControlSections sections, IDokanFileInfo info)
    {
        string normPath = WriteOverlayStore.NormalizePath(fileName);
        var ctx = info.Context as HandleContext;
        bool isDir = normPath == "\\" || info.IsDirectory || ctx?.IsDirectory == true;

        security = isDir ? _dirSecurity : _fileSecurity;
        return DokanResult.Success;
    }

    public NtStatus SetFileSecurity(string fileName, FileSystemSecurity security, AccessControlSections sections, IDokanFileInfo info)
    {
        return _mode == MountMode.ReadOnly ? DokanResult.AccessDenied : DokanResult.NotImplemented;
    }

    public NtStatus GetVolumeInformation(
        out string volumeLabel,
        out FileSystemFeatures features,
        out string fileSystemName,
        out uint maximumComponentLength,
        IDokanFileInfo info)
    {
        volumeLabel = string.IsNullOrWhiteSpace(_volume.VolumeName) ? "APFS" : _volume.VolumeName;
        fileSystemName = "APFS";
        maximumComponentLength = 255;
        features = FileSystemFeatures.CasePreservedNames | FileSystemFeatures.UnicodeOnDisk;

        if (_mode == MountMode.ReadOnly)
        {
            features |= FileSystemFeatures.ReadOnlyVolume;
        }

        return DokanResult.Success;
    }

    public NtStatus GetDiskFreeSpace(
        out long freeBytesAvailable,
        out long totalNumberOfBytes,
        out long totalNumberOfFreeBytes,
        IDokanFileInfo info)
    {
        long total = Math.Max(4096L, _volume.TotalSizeBytes);
        long free = Math.Clamp(_volume.FreeSizeBytes, 0L, total);

        totalNumberOfBytes = total;
        freeBytesAvailable = free;
        totalNumberOfFreeBytes = free;
        return DokanResult.Success;
    }

    public NtStatus SetEndOfFile(string fileName, long length, IDokanFileInfo info)
    {
        if (_mode == MountMode.ReadOnly || _overlay == null)
        {
            return DokanResult.AccessDenied;
        }

        var ctx = info.Context as HandleContext;
        string path = ctx?.LocalOverlayPath ?? _overlay.EnsureWritableCopy(fileName, _volume, ctx?.BaseInode);
        if (ctx != null && ctx.LocalOverlayPath == null)
        {
            ctx.LocalOverlayPath = path;
        }

        using var fs = new FileStream(path, FileMode.OpenOrCreate, System.IO.FileAccess.Write, FileShare.ReadWrite);
        fs.SetLength(length);
        return DokanResult.Success;
    }

    public NtStatus SetAllocationSize(string fileName, long length, IDokanFileInfo info)
    {
        return _mode == MountMode.ReadOnly ? DokanResult.AccessDenied : DokanResult.Success;
    }

    public NtStatus SetFileAttributes(string fileName, FileAttributes attributes, IDokanFileInfo info)
    {
        if (_mode == MountMode.ReadOnly || _overlay == null)
        {
            return DokanResult.AccessDenied;
        }

        string normPath = WriteOverlayStore.NormalizePath(fileName);
        if (_overlay.HasOverlayFile(normPath, out string localFile))
        {
            try
            {
                File.SetAttributes(localFile, attributes);
            }
            catch
            {
                // 属性反映不可時は無視して継続
            }
        }

        return DokanResult.Success;
    }

    public NtStatus SetFileTime(string fileName, DateTime? creationTime, DateTime? lastAccessTime, DateTime? lastWriteTime, IDokanFileInfo info)
    {
        if (_mode == MountMode.ReadOnly || _overlay == null)
        {
            return DokanResult.AccessDenied;
        }

        string normPath = WriteOverlayStore.NormalizePath(fileName);
        if (_overlay.HasOverlayFile(normPath, out string localFile))
        {
            ApplyFileTimes(localFile, creationTime, lastAccessTime, lastWriteTime);
        }
        else if (_overlay.HasOverlayDirectory(normPath, out string localDir))
        {
            ApplyDirTimes(localDir, creationTime, lastAccessTime, lastWriteTime);
        }

        return DokanResult.Success;
    }

    public NtStatus DeleteFile(string fileName, IDokanFileInfo info)
    {
        return _mode == MountMode.ReadOnly ? DokanResult.AccessDenied : DokanResult.Success;
    }

    public NtStatus DeleteDirectory(string fileName, IDokanFileInfo info)
    {
        if (_mode == MountMode.ReadOnly)
        {
            return DokanResult.AccessDenied;
        }

        FindFiles(fileName, out var children, info);
        return children.Count > 0 ? DokanResult.DirectoryNotEmpty : DokanResult.Success;
    }

    public NtStatus MoveFile(string oldName, string newName, bool replace, IDokanFileInfo info)
    {
        if (_mode == MountMode.ReadOnly || _overlay == null)
        {
            return DokanResult.AccessDenied;
        }

        string oldNorm = WriteOverlayStore.NormalizePath(oldName);
        string newNorm = WriteOverlayStore.NormalizePath(newName);

        if (string.Equals(oldNorm, newNorm, StringComparison.OrdinalIgnoreCase))
        {
            return DokanResult.Success;
        }

        if (!ParentDirectoryExists(newNorm))
        {
            return DokanResult.PathNotFound;
        }

        bool newExists = PathExistsInView(newNorm, out bool newIsDir);
        if (newExists && (!replace || newIsDir))
        {
            return DokanResult.AlreadyExists;
        }

        ApfsInode? oldBase = _overlay.IsDeleted(oldNorm) ? null : _volume.FindInodeByPath(oldNorm);
        bool oldIsOvDir = _overlay.HasOverlayDirectory(oldNorm, out _);
        bool oldIsOvFile = _overlay.HasOverlayFile(oldNorm, out _);

        if (!oldIsOvDir && !oldIsOvFile && oldBase == null)
        {
            return DokanResult.FileNotFound;
        }

        OverlayBasePresence oldPresence = oldBase != null
            ? OverlayBasePresence.ExistsInBase
            : OverlayBasePresence.OverlayOnly;

        if (oldIsOvDir || (!oldIsOvFile && oldBase?.IsDirectory == true))
        {
            _overlay.MoveOverlayDirectory(oldNorm, newNorm, oldPresence);
            UpdateHandleContext(info.Context as HandleContext, newNorm, null);
            return DokanResult.Success;
        }

        string srcFile = _overlay.EnsureWritableCopy(oldNorm, _volume, oldBase);
        string dstFile = _overlay.MapToLocalPath(newNorm);
        string? parent = Path.GetDirectoryName(dstFile);

        if (!string.IsNullOrEmpty(parent))
        {
            Directory.CreateDirectory(parent);
        }

        File.Copy(srcFile, dstFile, replace);
        _overlay.MarkDeleted(oldNorm, oldPresence);
        UpdateHandleContext(info.Context as HandleContext, newNorm, dstFile);
        return DokanResult.Success;
    }

    public NtStatus LockFile(string fileName, long offset, long length, IDokanFileInfo info) => DokanResult.Success;

    public NtStatus UnlockFile(string fileName, long offset, long length, IDokanFileInfo info) => DokanResult.Success;

    public NtStatus Mounted(string mountPoint, IDokanFileInfo info)
    {
        _onMounted?.Invoke(mountPoint);
        _log?.Invoke("INFO", $"ドライブ {mountPoint} が Windows に正常マウントされました。");
        return DokanResult.Success;
    }

    public NtStatus Unmounted(IDokanFileInfo info)
    {
        _log?.Invoke("INFO", "APFS ドライブのアンマウントが完了しました。");
        return DokanResult.Success;
    }

    private bool ParentDirectoryExists(string normPath)
    {
        int lastSlash = normPath.LastIndexOf('\\');
        if (lastSlash <= 0)
        {
            return true;
        }

        string parent = normPath.Substring(0, lastSlash);
        return PathExistsInView(parent, out bool isDir) && isDir;
    }

    private bool PathExistsInView(string normPath, out bool isDir)
    {
        isDir = false;

        if (normPath == "\\")
        {
            isDir = true;
            return true;
        }

        if (_overlay != null)
        {
            if (_overlay.HasOverlayDirectory(normPath, out _))
            {
                isDir = true;
                return true;
            }

            if (_overlay.HasOverlayFile(normPath, out _))
            {
                return true;
            }

            if (_overlay.IsDeleted(normPath))
            {
                return false;
            }
        }

        ApfsInode? inode = _volume.FindInodeByPath(normPath);
        if (inode == null)
        {
            return false;
        }

        isDir = inode.IsDirectory;
        return true;
    }

    private bool CheckParentExists(string normPath) => ParentDirectoryExists(normPath);

    private static void UpdateHandleContext(HandleContext? ctx, string newPath, string? newLocalPath)
    {
        if (ctx == null)
        {
            return;
        }

        ctx.VirtualPath = newPath;
        ctx.LocalOverlayPath = newLocalPath;
    }

    private static DirectorySecurity BuildDirectorySecurity(MountMode mode)
    {
        var sec = new DirectorySecurity();
        var adminSid = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        var worldSid = new SecurityIdentifier(WellKnownSidType.WorldSid, null);

        sec.SetOwner(adminSid);
        sec.SetGroup(worldSid);

        FileSystemRights rights = mode == MountMode.ReadWriteOverlay
            ? FileSystemRights.FullControl
            : FileSystemRights.ReadAndExecute;

        sec.AddAccessRule(new FileSystemAccessRule(
            worldSid,
            rights,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None,
            AccessControlType.Allow));

        return sec;
    }

    private static FileSecurity BuildFileSecurity(MountMode mode)
    {
        var sec = new FileSecurity();
        var adminSid = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        var worldSid = new SecurityIdentifier(WellKnownSidType.WorldSid, null);

        sec.SetOwner(adminSid);
        sec.SetGroup(worldSid);

        FileSystemRights rights = mode == MountMode.ReadWriteOverlay
            ? FileSystemRights.FullControl
            : FileSystemRights.ReadAndExecute;

        sec.AddAccessRule(new FileSystemAccessRule(
            worldSid,
            rights,
            AccessControlType.Allow));

        return sec;
    }

    private static void ApplyFileTimes(string path, DateTime? create, DateTime? access, DateTime? write)
    {
        try
        {
            if (create.HasValue) File.SetCreationTime(path, create.Value);
            if (access.HasValue) File.SetLastAccessTime(path, access.Value);
            if (write.HasValue) File.SetLastWriteTime(path, write.Value);
        }
        catch
        {
            // 無効時刻は無視
        }
    }

    private static void ApplyDirTimes(string path, DateTime? create, DateTime? access, DateTime? write)
    {
        try
        {
            if (create.HasValue) Directory.SetCreationTime(path, create.Value);
            if (access.HasValue) Directory.SetLastAccessTime(path, access.Value);
            if (write.HasValue) Directory.SetLastWriteTime(path, write.Value);
        }
        catch
        {
            // 無効時刻は無視
        }
    }

    private FileInformation CreateRootFileInfo()
    {
        ApfsInode? root = _volume.GetInode(Structs.ApfsConstants.RootDirInodeId);
        return new FileInformation
        {
            FileName = "\\",
            Attributes = FileAttributes.Directory,
            CreationTime = root?.CreatedTime ?? _volume.LastModifiedTime,
            LastWriteTime = root?.ModifiedTime ?? _volume.LastModifiedTime,
            LastAccessTime = root?.AccessedTime ?? _volume.LastModifiedTime,
            Length = 0
        };
    }

    private FileInformation BuildFileInfo(string name, ApfsInode inode)
    {
        FileAttributes attrs = inode.IsDirectory ? FileAttributes.Directory : FileAttributes.Normal;

        if (_mode == MountMode.ReadOnly && !inode.IsDirectory)
        {
            attrs |= FileAttributes.ReadOnly;
        }

        if (inode.IsHidden)
        {
            attrs |= FileAttributes.Hidden;
        }

        return new FileInformation
        {
            FileName = name,
            Attributes = attrs,
            CreationTime = inode.CreatedTime,
            LastWriteTime = inode.ModifiedTime,
            LastAccessTime = inode.AccessedTime,
            Length = inode.IsDirectory ? 0 : (long)inode.Size
        };
    }

    private FileInformation BuildDirEntryInfo(ApfsDirEntry entry)
    {
        FileAttributes attrs = entry.IsDirectory ? FileAttributes.Directory : FileAttributes.Normal;

        if (_mode == MountMode.ReadOnly && !entry.IsDirectory)
        {
            attrs |= FileAttributes.ReadOnly;
        }

        if (entry.IsHidden)
        {
            attrs |= FileAttributes.Hidden;
        }

        return new FileInformation
        {
            FileName = entry.Name,
            Attributes = attrs,
            CreationTime = entry.DateAdded,
            LastWriteTime = entry.ModifiedTime,
            LastAccessTime = entry.ModifiedTime,
            Length = entry.IsDirectory ? 0 : (long)entry.Size
        };
    }

    private bool TryGetOverlayFileInfo(string normPath, out FileInformation fileInfo)
    {
        fileInfo = default;

        if (_overlay!.HasOverlayFile(normPath, out string localFile))
        {
            var fi = new FileInfo(localFile);
            fileInfo = new FileInformation
            {
                FileName = fi.Name,
                Attributes = fi.Attributes,
                CreationTime = fi.CreationTime,
                LastWriteTime = fi.LastWriteTime,
                LastAccessTime = fi.LastAccessTime,
                Length = fi.Length
            };
            return true;
        }

        if (_overlay.HasOverlayDirectory(normPath, out string localDir))
        {
            var di = new DirectoryInfo(localDir);
            fileInfo = new FileInformation
            {
                FileName = di.Name,
                Attributes = FileAttributes.Directory,
                CreationTime = di.CreationTime,
                LastWriteTime = di.LastWriteTime,
                LastAccessTime = di.LastAccessTime,
                Length = 0
            };
            return true;
        }

        return false;
    }

    private void AddOverlayEntries(string normDir, IList<FileInformation> files, HashSet<string> seen)
    {
        foreach (var entry in _overlay!.GetOverlayChildren(normDir))
        {
            if (!seen.Add(entry.Name))
            {
                continue;
            }

            bool isDir = entry is DirectoryInfo;
            files.Add(new FileInformation
            {
                FileName = entry.Name,
                Attributes = isDir ? FileAttributes.Directory : FileAttributes.Normal,
                CreationTime = entry.CreationTime,
                LastWriteTime = entry.LastWriteTime,
                LastAccessTime = entry.LastAccessTime,
                Length = entry is FileInfo fi ? fi.Length : 0
            });
        }
    }

    private static void CopyDirectoryRecursive(string srcDir, string dstDir)
    {
        Directory.CreateDirectory(dstDir);

        foreach (string file in Directory.GetFiles(srcDir))
        {
            File.Copy(file, Path.Combine(dstDir, Path.GetFileName(file)), true);
        }

        foreach (string sub in Directory.GetDirectories(srcDir))
        {
            CopyDirectoryRecursive(sub, Path.Combine(dstDir, Path.GetFileName(sub)));
        }
    }

    private sealed class HandleContext(string path, ApfsInode? baseInode, string? localOverlayPath, bool isDir)
    {
        public string VirtualPath { get; set; } = path;
        public ApfsInode? BaseInode { get; } = baseInode;
        public string? LocalOverlayPath { get; set; } = localOverlayPath;
        public bool IsDirectory { get; } = isDir;
    }
}
