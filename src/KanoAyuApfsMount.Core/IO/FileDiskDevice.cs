using System;
using System.Buffers.Binary;
using System.IO;
using KanoAyuApfsMount.Core.Structs;

namespace KanoAyuApfsMount.Core.IO;

/// <summary>
/// RAW / IMG / 非圧縮 DMG ディスクイメージ用デバイス（完全読み取り専用）
/// </summary>
public sealed class FileDiskDevice : IDiskDevice
{
    private readonly FileStream _stream;
    private readonly object _syncLock = new();
    private bool _disposed;

    public string DevicePath { get; }

    public long Length => _stream.Length;

    public int SectorSize => 512;

    public bool IsUdifTrailerPresent { get; }

    public FileDiskDevice(string filePath)
    {
        DevicePath = filePath;
        _stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        IsUdifTrailerPresent = DetectUdifTrailer();
    }

    private bool DetectUdifTrailer()
    {
        if (_stream.Length < 512)
        {
            return false;
        }

        byte[] header = new byte[4];
        _stream.Seek(_stream.Length - 512, SeekOrigin.Begin);
        int read = _stream.Read(header, 0, 4);

        if (read < 4)
        {
            return false;
        }

        uint sig = BinaryPrimitives.ReadUInt32BigEndian(header);
        return sig == ApfsConstants.MagicKolyBe;
    }

    public int Read(long offset, Span<byte> buffer)
    {
        if (_disposed || buffer.IsEmpty || offset < 0 || offset >= _stream.Length)
        {
            return 0;
        }

        lock (_syncLock)
        {
            _stream.Seek(offset, SeekOrigin.Begin);
            return _stream.Read(buffer);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _stream.Dispose();
    }
}
