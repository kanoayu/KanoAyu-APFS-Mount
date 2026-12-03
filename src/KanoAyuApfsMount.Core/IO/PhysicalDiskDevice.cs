using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using KanoAyuApfsMount.Core.Enums;
using Microsoft.Win32.SafeHandles;

namespace KanoAyuApfsMount.Core.IO;

/// <summary>
/// Windows物理ディスク (\\.\PhysicalDriveX) 用デバイス（完全セクタアラインメント対応）
/// </summary>
public sealed class PhysicalDiskDevice : IDiskDevice
{
    private const uint GenericRead = 0x80000000;
    private const uint GenericWrite = 0x40000000;
    private const uint FileShareRead = 0x00000001;
    private const uint FileShareWrite = 0x00000002;
    private const uint OpenExisting = 3;
    private const uint IoctlDiskGetDriveGeometryEx = 0x000700A0;

    private readonly SafeFileHandle _handle;
    private readonly object _syncLock = new();
    private DiskLockState _lockState;
    private readonly long _diskLength;
    private readonly int _sectorSize;

    public string DevicePath { get; }
    public long Length => _diskLength;
    public int SectorSize => _sectorSize;
    public DiskLockState LockState => _lockState;
    public bool CanWrite => _lockState == DiskLockState.ExclusiveWrite;

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Auto)]
    private static extern SafeFileHandle CreateFile(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        IntPtr lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetFilePointerEx(
        SafeFileHandle hFile,
        long liDistanceToMove,
        out long lpNewFilePointer,
        uint dwMoveMethod);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ReadFile(
        SafeFileHandle hFile,
        IntPtr lpBuffer,
        uint nNumberOfBytesToRead,
        out uint lpNumberOfBytesRead,
        IntPtr lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool WriteFile(
        SafeFileHandle hFile,
        IntPtr lpBuffer,
        uint nNumberOfBytesToWrite,
        out uint lpNumberOfBytesWritten,
        IntPtr lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool FlushFileBuffers(SafeFileHandle hFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(
        SafeFileHandle hDevice,
        uint dwIoControlCode,
        IntPtr lpInBuffer,
        uint nInBufferSize,
        IntPtr lpOutBuffer,
        uint nOutBufferSize,
        out uint lpBytesReturned,
        IntPtr lpOverlapped);

    public PhysicalDiskDevice(string devicePath, bool readOnly)
    {
        DevicePath = devicePath;

        uint desiredAccess = GenericRead;
        uint shareMode = FileShareRead | FileShareWrite;

        if (!readOnly)
        {
            desiredAccess |= GenericWrite;
        }

        _handle = CreateFile(
            devicePath,
            desiredAccess,
            shareMode,
            IntPtr.Zero,
            OpenExisting,
            0,
            IntPtr.Zero);

        if (_handle.IsInvalid)
        {
            int error = Marshal.GetLastWin32Error();
            throw new Win32Exception(error, $"物理ディスク '{devicePath}' を開けませんでした (管理者権限が必要です。Error: {error})");
        }

        _lockState = readOnly ? DiskLockState.SharedRead : DiskLockState.ExclusiveWrite;
        (_diskLength, _sectorSize) = QueryGeometry();
    }

    private unsafe (long Length, int SectorSize) QueryGeometry()
    {
        int sectorSize = 512;
        long length = 0;

        byte[] outBuf = new byte[256];
        fixed (byte* pOut = outBuf)
        {
            if (DeviceIoControl(_handle, IoctlDiskGetDriveGeometryEx, IntPtr.Zero, 0, (IntPtr)pOut, (uint)outBuf.Length, out _, IntPtr.Zero))
            {
                // DISK_GEOMETRY_EX 構造体:
                // offset 0: Cylinders (LARGE_INTEGER = 8 bytes)
                // offset 8: MediaType (DWORD = 4 bytes)
                // offset 12: TracksPerCylinder (DWORD = 4 bytes)
                // offset 16: SectorsPerTrack (DWORD = 4 bytes)
                // offset 20: BytesPerSector (DWORD = 4 bytes)  <-- 正しいオフセット！
                // offset 24: DiskSize (LARGE_INTEGER = 8 bytes) <-- 正しいオフセット！
                sectorSize = (int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(outBuf.AsSpan(20, 4));
                length = (long)System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(outBuf.AsSpan(24, 8));
            }
        }

        // セクタサイズの妥当性チェック
        if (sectorSize != 512 && sectorSize != 1024 && sectorSize != 2048 && sectorSize != 4096)
        {
            sectorSize = 512;
        }

        if (length <= 0)
        {
            length = 2L * 1024 * 1024 * 1024 * 1024; // 2TB Default
        }

        return (length, sectorSize);
    }

    /// <summary>
    /// セクター境界に揃えた安全な読み出し
    /// </summary>
    public unsafe int Read(long offset, Span<byte> buffer)
    {
        if (buffer.Length == 0)
        {
            return 0;
        }

        lock (_syncLock)
        {
            int sectorSize = _sectorSize > 0 ? _sectorSize : 512;
            long alignedOffset = (offset / sectorSize) * sectorSize;
            int offsetInSector = (int)(offset - alignedOffset);

            int totalNeeded = offsetInSector + buffer.Length;
            int alignedLength = ((totalNeeded + sectorSize - 1) / sectorSize) * sectorSize;

            byte[] alignedBuffer = new byte[alignedLength];

            if (!SetFilePointerEx(_handle, alignedOffset, out _, 0))
            {
                return 0;
            }

            fixed (byte* pBuf = alignedBuffer)
            {
                if (!ReadFile(_handle, (IntPtr)pBuf, (uint)alignedLength, out uint bytesRead, IntPtr.Zero))
                {
                    return 0;
                }

                int available = (int)Math.Max(0, (long)bytesRead - offsetInSector);
                int toCopy = Math.Min(buffer.Length, available);

                if (toCopy > 0)
                {
                    alignedBuffer.AsSpan(offsetInSector, toCopy).CopyTo(buffer);
                    return toCopy;
                }
            }

            return 0;
        }
    }

    /// <summary>
    /// セクター境界に揃えた安全な書き込み
    /// </summary>
    public unsafe void Write(long offset, ReadOnlySpan<byte> buffer)
    {
        if (!CanWrite)
        {
            throw new InvalidOperationException("物理ディスクは読み取り専用で開かれています。");
        }

        if (buffer.Length == 0)
        {
            return;
        }

        lock (_syncLock)
        {
            int sectorSize = _sectorSize > 0 ? _sectorSize : 512;
            long alignedOffset = (offset / sectorSize) * sectorSize;
            int offsetInSector = (int)(offset - alignedOffset);

            int totalNeeded = offsetInSector + buffer.Length;
            int alignedLength = ((totalNeeded + sectorSize - 1) / sectorSize) * sectorSize;

            byte[] alignedBuffer = new byte[alignedLength];

            // 境界外の部分を一度読み込み（Read-Modify-Write）
            if (offsetInSector > 0 || buffer.Length < alignedLength)
            {
                if (SetFilePointerEx(_handle, alignedOffset, out _, 0))
                {
                    fixed (byte* pBuf = alignedBuffer)
                    {
                        ReadFile(_handle, (IntPtr)pBuf, (uint)alignedLength, out _, IntPtr.Zero);
                    }
                }
            }

            buffer.CopyTo(alignedBuffer.AsSpan(offsetInSector, buffer.Length));

            if (!SetFilePointerEx(_handle, alignedOffset, out _, 0))
            {
                throw new IOException("シークに失敗しました。");
            }

            fixed (byte* pBuf = alignedBuffer)
            {
                if (!WriteFile(_handle, (IntPtr)pBuf, (uint)alignedLength, out _, IntPtr.Zero))
                {
                    int err = Marshal.GetLastWin32Error();
                    throw new Win32Exception(err, "物理ディスクへの書き込みに失敗しました。");
                }
            }
        }
    }

    public void Flush()
    {
        lock (_syncLock)
        {
            FlushFileBuffers(_handle);
        }
    }

    public void SetLockState(DiskLockState state)
    {
        _lockState = state;
    }

    public void Dispose()
    {
        _handle.Dispose();
    }
}
