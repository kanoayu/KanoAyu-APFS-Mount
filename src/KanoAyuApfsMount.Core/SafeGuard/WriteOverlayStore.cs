using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using KanoAyuApfsMount.Core.Enums;
using KanoAyuApfsMount.Core.Parser;

namespace KanoAyuApfsMount.Core.SafeGuard;

/// <summary>
/// 物理APFSドライブへ一切書き込まずに差分をローカルへ保存する非破壊 CoW オーバーレイストア
/// </summary>
public sealed class WriteOverlayStore
{
    private readonly object _syncLock = new();
    private readonly string _rootDir;
    private readonly string _filesDir;
    private readonly string _stateFilePath;
    private OverlayState _state;

    public string OverlayRootPath => _rootDir;

    public WriteOverlayStore(Guid volumeUuid, string? customBaseDir = null)
    {
        string baseDir = customBaseDir ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "KanoAyuApfsMount",
            "Overlays");

        _rootDir = Path.Combine(baseDir, volumeUuid.ToString("N"));
        _filesDir = Path.Combine(_rootDir, "files");
        _stateFilePath = Path.Combine(_rootDir, "overlay_state.json");

        Directory.CreateDirectory(_filesDir);
        _state = LoadState();
    }

    public static string NormalizePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return "\\";
        }

        string cleaned = path.Replace('/', '\\').Trim();
        if (!cleaned.StartsWith('\\'))
        {
            cleaned = "\\" + cleaned;
        }

        if (cleaned.Length > 1 && cleaned.EndsWith('\\'))
        {
            cleaned = cleaned.TrimEnd('\\');
        }

        return cleaned;
    }

    public bool IsDeleted(string virtualPath)
    {
        string norm = NormalizePath(virtualPath);

        lock (_syncLock)
        {
            if (_state.DeletedPaths.Contains(norm))
            {
                return true;
            }

            foreach (string del in _state.DeletedPaths)
            {
                if (norm.StartsWith(del + "\\", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }
    }

    public bool HasOverlayFile(string virtualPath, out string localPath)
    {
        localPath = MapToLocalPath(virtualPath);
        return File.Exists(localPath);
    }

    public bool HasOverlayDirectory(string virtualPath, out string localPath)
    {
        localPath = MapToLocalPath(virtualPath);
        return Directory.Exists(localPath);
    }

    public string CreateEmptyOverlayFile(string virtualPath)
    {
        string norm = NormalizePath(virtualPath);
        string localPath = MapToLocalPath(norm);

        lock (_syncLock)
        {
            RemoveDeletedFlag(norm);

            string? parentDir = Path.GetDirectoryName(localPath);
            if (!string.IsNullOrEmpty(parentDir))
            {
                Directory.CreateDirectory(parentDir);
            }

            using var fs = new FileStream(localPath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite);
            return localPath;
        }
    }

    public string EnsureWritableCopy(string virtualPath, ApfsVolume baseVolume, ApfsInode? existingInode)
    {
        string norm = NormalizePath(virtualPath);
        string localPath = MapToLocalPath(norm);

        lock (_syncLock)
        {
            RemoveDeletedFlag(norm);

            string? parentDir = Path.GetDirectoryName(localPath);
            if (!string.IsNullOrEmpty(parentDir))
            {
                Directory.CreateDirectory(parentDir);
            }

            if (File.Exists(localPath))
            {
                return localPath;
            }

            using var fs = new FileStream(localPath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite);

            if (existingInode != null && !existingInode.IsDirectory && existingInode.Size > 0)
            {
                CopyBaseFileToStream(baseVolume, existingInode, fs);
            }

            return localPath;
        }
    }

    public void CreateOverlayDirectory(string virtualPath)
    {
        string norm = NormalizePath(virtualPath);
        string localPath = MapToLocalPath(norm);

        lock (_syncLock)
        {
            RemoveDeletedFlag(norm);
            Directory.CreateDirectory(localPath);
        }
    }

    public void MarkDeleted(string virtualPath, OverlayBasePresence presence = OverlayBasePresence.ExistsInBase)
    {
        string norm = NormalizePath(virtualPath);
        string localPath = MapToLocalPath(norm);

        lock (_syncLock)
        {
            if (File.Exists(localPath))
            {
                File.Delete(localPath);
            }
            else if (Directory.Exists(localPath))
            {
                Directory.Delete(localPath, true);
            }

            if (presence == OverlayBasePresence.ExistsInBase)
            {
                _state.DeletedPaths.Add(norm);
                SaveState();
            }
        }
    }

    public void MoveOverlayDirectory(
        string oldVirtualPath,
        string newVirtualPath,
        OverlayBasePresence oldPresence)
    {
        string oldNorm = NormalizePath(oldVirtualPath);
        string newNorm = NormalizePath(newVirtualPath);
        string oldLocal = MapToLocalPath(oldNorm);
        string newLocal = MapToLocalPath(newNorm);

        lock (_syncLock)
        {
            RemoveDeletedFlag(newNorm);

            string? newParent = Path.GetDirectoryName(newLocal);
            if (!string.IsNullOrEmpty(newParent))
            {
                Directory.CreateDirectory(newParent);
            }

            if (Directory.Exists(oldLocal))
            {
                if (!Directory.Exists(newLocal))
                {
                    Directory.Move(oldLocal, newLocal);
                }
                else
                {
                    MergeDirectoryContents(oldLocal, newLocal);
                    Directory.Delete(oldLocal, true);
                }
            }
            else
            {
                Directory.CreateDirectory(newLocal);
            }

            if (oldPresence == OverlayBasePresence.ExistsInBase)
            {
                _state.DeletedPaths.Add(oldNorm);
                SaveState();
            }
        }
    }

    private static void MergeDirectoryContents(string srcDir, string dstDir)
    {
        Directory.CreateDirectory(dstDir);

        foreach (string file in Directory.GetFiles(srcDir))
        {
            File.Copy(file, Path.Combine(dstDir, Path.GetFileName(file)), true);
        }

        foreach (string sub in Directory.GetDirectories(srcDir))
        {
            MergeDirectoryContents(sub, Path.Combine(dstDir, Path.GetFileName(sub)));
        }
    }

    public IReadOnlyList<FileSystemInfo> GetOverlayChildren(string virtualDirPath)
    {
        string localDir = MapToLocalPath(virtualDirPath);
        if (!Directory.Exists(localDir))
        {
            return [];
        }

        var dirInfo = new DirectoryInfo(localDir);
        return dirInfo.GetFileSystemInfos();
    }

    public int GetChangeCount()
    {
        lock (_syncLock)
        {
            int files = Directory.Exists(_filesDir)
                ? Directory.EnumerateFileSystemEntries(_filesDir, "*", SearchOption.AllDirectories).Count()
                : 0;

            return files + _state.DeletedPaths.Count;
        }
    }

    public void ResetAll()
    {
        lock (_syncLock)
        {
            if (Directory.Exists(_filesDir))
            {
                Directory.Delete(_filesDir, true);
            }

            Directory.CreateDirectory(_filesDir);
            _state = new OverlayState();
            SaveState();
        }
    }

    public string MapToLocalPath(string virtualPath)
    {
        string norm = NormalizePath(virtualPath);
        if (norm == "\\")
        {
            return _filesDir;
        }

        string relative = norm.TrimStart('\\');
        string combined = Path.GetFullPath(Path.Combine(_filesDir, relative));
        string fullRoot = Path.GetFullPath(_filesDir);

        if (!combined.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase))
        {
            throw new UnauthorizedAccessException("不正なパストラバーサルが検出されました。");
        }

        return combined;
    }

    private void RemoveDeletedFlag(string normPath)
    {
        bool changed = _state.DeletedPaths.Remove(normPath);
        string prefix = normPath + "\\";

        if (_state.DeletedPaths.RemoveWhere(p => p.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) > 0)
        {
            changed = true;
        }

        if (changed)
        {
            SaveState();
        }
    }

    private static void CopyBaseFileToStream(ApfsVolume volume, ApfsInode inode, Stream target)
    {
        byte[] buffer = new byte[262144];
        long offset = 0;
        long total = (long)inode.Size;

        while (offset < total)
        {
            int toRead = (int)Math.Min(buffer.Length, total - offset);
            int read = volume.ReadFileData(inode, offset, buffer.AsSpan(0, toRead));

            if (read <= 0)
            {
                break;
            }

            target.Write(buffer, 0, read);
            offset += read;
        }
    }

    private OverlayState LoadState()
    {
        try
        {
            if (!File.Exists(_stateFilePath))
            {
                return new OverlayState();
            }

            string json = File.ReadAllText(_stateFilePath);
            var loaded = JsonSerializer.Deserialize<OverlayState>(json);
            if (loaded == null)
            {
                return new OverlayState();
            }

            loaded.DeletedPaths = new HashSet<string>(loaded.DeletedPaths, StringComparer.OrdinalIgnoreCase);
            return loaded;
        }
        catch
        {
            return new OverlayState();
        }
    }

    private void SaveState()
    {
        try
        {
            string json = JsonSerializer.Serialize(_state, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(_stateFilePath, json);
        }
        catch
        {
            // 保存失敗時も動作継続
        }
    }

    private sealed class OverlayState
    {
        public HashSet<string> DeletedPaths { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }
}
