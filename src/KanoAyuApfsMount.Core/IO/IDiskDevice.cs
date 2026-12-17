using System;

namespace KanoAyuApfsMount.Core.IO;

/// <summary>
/// 読み取り専用ブロックデバイス抽象インターフェース（物理ディスク保護のため書き込み不可）
/// </summary>
public interface IDiskDevice : IDisposable
{
    string DevicePath { get; }

    long Length { get; }

    int SectorSize { get; }

    int Read(long offset, Span<byte> buffer);
}
