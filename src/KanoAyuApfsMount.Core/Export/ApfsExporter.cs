using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using KanoAyuApfsMount.Core.Parser;

namespace KanoAyuApfsMount.Core.Export;

/// <summary>
/// エクスポート進捗レポート
/// </summary>
public sealed record ExportProgress(string CurrentItem, long BytesCopied, long TotalBytes, int FilesCompleted);

/// <summary>
/// 大容量ファイル・フォルダ再帰対応のストリーミング抽出器（省メモリ設計）
/// </summary>
public static class ApfsExporter
{
    private const int ChunkSize = 512 * 1024; // 512 KB

    public static Task ExportFileAsync(
        ApfsVolume volume,
        ApfsInode inode,
        string destinationPath,
        IProgress<ExportProgress>? progress = null,
        CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            string? dir = Path.GetDirectoryName(destinationPath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            long totalSize = (long)inode.Size;
            long offset = 0;
            byte[] buffer = new byte[ChunkSize];

            using var outStream = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None, ChunkSize);

            while (offset < totalSize)
            {
                ct.ThrowIfCancellationRequested();

                int toRead = (int)Math.Min(buffer.Length, totalSize - offset);
                int read = volume.ReadFileData(inode, offset, buffer.AsSpan(0, toRead));
                if (read <= 0)
                {
                    break;
                }

                outStream.Write(buffer, 0, read);
                offset += read;
                progress?.Report(new ExportProgress(inode.Name, offset, totalSize, 0));
            }

            outStream.Flush();

            try
            {
                File.SetCreationTime(destinationPath, inode.CreatedTime);
                File.SetLastWriteTime(destinationPath, inode.ModifiedTime);
            }
            catch
            {
                // タイムスタンプ範囲外は無視
            }

            progress?.Report(new ExportProgress(inode.Name, offset, totalSize, 1));
        }, ct);
    }

    public static Task<int> ExportDirectoryAsync(
        ApfsVolume volume,
        ulong dirInodeId,
        string destinationFolder,
        IProgress<ExportProgress>? progress = null,
        CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            int count = 0;
            ExportDirRecursive(volume, dirInodeId, destinationFolder, ref count, progress, ct);
            return count;
        }, ct);
    }

    private static void ExportDirRecursive(
        ApfsVolume volume,
        ulong dirInodeId,
        string destDir,
        ref int completedFiles,
        IProgress<ExportProgress>? progress,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Directory.CreateDirectory(destDir);

        var children = volume.ListDirectory(dirInodeId);

        foreach (var entry in children)
        {
            ct.ThrowIfCancellationRequested();
            string targetPath = Path.Combine(destDir, entry.Name);

            if (entry.IsDirectory)
            {
                ExportDirRecursive(volume, entry.InodeId, targetPath, ref completedFiles, progress, ct);
                continue;
            }

            ApfsInode? inode = volume.GetInode(entry.InodeId);
            if (inode == null || inode.IsDirectory)
            {
                continue;
            }

            CopyFileSync(volume, inode, targetPath, ref completedFiles, progress, ct);
        }
    }

    private static void CopyFileSync(
        ApfsVolume volume,
        ApfsInode inode,
        string destinationPath,
        ref int completedFiles,
        IProgress<ExportProgress>? progress,
        CancellationToken ct)
    {
        long totalSize = (long)inode.Size;
        long offset = 0;
        byte[] buffer = new byte[ChunkSize];

        using var outStream = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None, ChunkSize);

        while (offset < totalSize)
        {
            ct.ThrowIfCancellationRequested();

            int toRead = (int)Math.Min(buffer.Length, totalSize - offset);
            int read = volume.ReadFileData(inode, offset, buffer.AsSpan(0, toRead));
            if (read <= 0)
            {
                break;
            }

            outStream.Write(buffer, 0, read);
            offset += read;
            progress?.Report(new ExportProgress(inode.Name, offset, totalSize, completedFiles));
        }

        completedFiles++;
        progress?.Report(new ExportProgress(inode.Name, offset, totalSize, completedFiles));
    }
}
