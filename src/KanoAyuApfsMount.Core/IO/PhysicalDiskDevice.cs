using System;
using System.Buffers;
using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace KanoAyuApfsMount.Core.IO;

/// <summary>
/// Windows 物理ドライブ (\\.\PhysicalDriveX) 専用の完全読み取り専用デバイス
/// </summary>
public sealed class PhysicalDiskDevice : IDiskDevice
{
    private const uint GenericRead = 0x80000000;
    private const uint FileShareRead = 0x00000001;
    private const uint FileShareWrite = 0x00000002;
    private const uint OpenExisting = 3;
    private const uint IoctlDiskGetDriveGeometryEx = 0x000700A0;

    private readonly SafeFileHandle _handle;
    private readonly object _syncLock = new();
    private bool _disposed;

    public string DevicePath { get; }

    public long Length { get; }

    public int SectorSize { get; }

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
    private static extern bool DeviceIoControl(
        SafeFileHandle hDevice,
        uint dwIoControlCode,
        IntPtr lpInBuffer,
        uint nInBufferSize,
        IntPtr lpOutBuffer,
        uint nOutBufferSize,
        out uint lpBytesReturned,
        IntPtr lpOverlapped);

    public PhysicalDiskDevice(string devicePath)
    {
        DevicePath = devicePath;

        _handle = CreateFile(
            devicePath,
            GenericRead,
            FileShareRead | FileShareWrite,
            IntPtr.Zero,
            OpenExisting,
            0,
            IntPtr.Zero);

        if (_handle.IsInvalid)
        {
            int error = Marshal.GetLastWin32Error();
            throw new Win32Exception(
                error,
                $"物理ドライブ '{devicePath}' を読み取り専用で開けませんでした (管理者権限が必要です。Win32Error={error})");
        }

        (Length, SectorSize) = QueryGeometry();
    }

    private unsafe (long DiskLength, int BytesPerSector) QueryGeometry()
    {
        int sectorSize = 512;
        long diskSize = 0;
        byte[] outBuf = new byte[256];

        fixed (byte* pOut = outBuf)
        {
            bool ok = DeviceIoControl(
                _handle,
                IoctlDiskGetDriveGeometryEx,
                IntPtr.Zero,
                0,
                (IntPtr)pOut,
                (uint)outBuf.Length,
                out _,
                IntPtr.Zero);

            if (ok)
            {
                sectorSize = (int)BinaryPrimitives.ReadUInt32LittleEndian(outBuf.AsSpan(20, 4));
                diskSize = (long)BinaryPrimitives.ReadUInt64LittleEndian(outBuf.AsSpan(24, 8));
            }
        }

        if (sectorSize is not (512 or 1024 or 2048 or 4096))
        {
            sectorSize = 512;
        }

        if (diskSize <= 0)
        {
            diskSize = 0;
        }

        return (diskSize, sectorSize);
    }

    /// <summary>
    /// セクター境界に自動アラインして物理ドライブから安全に読み出す
    /// </summary>
    public unsafe int Read(long offset, Span<byte> buffer)
    {
        if (_disposed || buffer.IsEmpty || offset < 0)
        {
            return 0;
        }

        lock (_syncLock)
        {
            int secSize = SectorSize > 0 ? SectorSize : 512;
            long alignedOffset = (offset / secSize) * secSize;
            int skipBytes = (int)(offset - alignedOffset);
            int totalNeeded = skipBytes + buffer.Length;
            int alignedLength = ((totalNeeded + secSize - 1) / secSize) * secSize;

            byte[] rented = ArrayPool<byte>.Shared.Rent(alignedLength);

            try
            {
                if (!SetFilePointerEx(_handle, alignedOffset, out _, 0))
                {
                    return 0;
                }

                fixed (byte* pBuf = rented)
                {
                    if (!ReadFile(_handle, (IntPtr)pBuf, (uint)alignedLength, out uint bytesRead, IntPtr.Zero))
                    {
                        return 0;
                    }

                    long available = (long)bytesRead - skipBytes;
                    if (available <= 0)
                    {
                        return 0;
                    }

                    int toCopy = (int)Math.Min(buffer.Length, available);
                    rented.AsSpan(skipBytes, toCopy).CopyTo(buffer);
                    return toCopy;
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(rented);
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _handle.Dispose();
    }
}
