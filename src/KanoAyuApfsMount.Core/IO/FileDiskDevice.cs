using System;
using System.IO;
using KanoAyuApfsMount.Core.Enums;

namespace KanoAyuApfsMount.Core.IO;

/// <summary>
/// ディスクイメージファイル（.raw, .img, .dmg等）用デバイス
/// </summary>
public sealed class FileDiskDevice : IDiskDevice
{
    private readonly FileStream _stream;
    private readonly object _syncLock = new();
    private DiskLockState _lockState = DiskLockState.Unlocked;

    public string DevicePath { get; }
    public long Length => _stream.Length;
    public int SectorSize => 512;
    public DiskLockState LockState => _lockState;
    public bool CanWrite => _stream.CanWrite;

    public FileDiskDevice(string filePath, bool readOnly)
    {
        DevicePath = filePath;

        FileAccess access = readOnly ? FileAccess.Read : FileAccess.ReadWrite;
        FileShare share = readOnly ? FileShare.ReadWrite : FileShare.Read;

        _stream = new FileStream(filePath, FileMode.Open, access, share, 4096, FileOptions.RandomAccess);
        _lockState = readOnly ? DiskLockState.SharedRead : DiskLockState.ExclusiveWrite;
    }

    public int Read(long offset, Span<byte> buffer)
    {
        lock (_syncLock)
        {
            if (offset >= _stream.Length)
            {
                return 0;
            }

            _stream.Seek(offset, SeekOrigin.Begin);
            return _stream.Read(buffer);
        }
    }

    public void Write(long offset, ReadOnlySpan<byte> buffer)
    {
        if (!CanWrite || _lockState == DiskLockState.SharedRead)
        {
            throw new InvalidOperationException("デバイスは読み取り専用です。");
        }

        lock (_syncLock)
        {
            _stream.Seek(offset, SeekOrigin.Begin);
            _stream.Write(buffer);
        }
    }

    public void Flush()
    {
        lock (_syncLock)
        {
            _stream.Flush(true);
        }
    }

    public void SetLockState(DiskLockState state)
    {
        _lockState = state;
    }

    public void Dispose()
    {
        _stream.Dispose();
    }
}
