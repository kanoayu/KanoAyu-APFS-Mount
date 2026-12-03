using System;
using System.IO;
using KanoAyuApfsMount.Core.Enums;

namespace KanoAyuApfsMount.Core.IO;

/// <summary>
/// ディスクデバイス抽象インターフェース
/// </summary>
public interface IDiskDevice : IDisposable
{
    string DevicePath { get; }
    long Length { get; }
    int SectorSize { get; }
    DiskLockState LockState { get; }
    bool CanWrite { get; }

    int Read(long offset, Span<byte> buffer);
    void Write(long offset, ReadOnlySpan<byte> buffer);
    void Flush();
    void SetLockState(DiskLockState state);
}
