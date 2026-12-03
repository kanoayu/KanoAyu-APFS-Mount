using System;
using System.Buffers.Binary;
using System.Linq;
using KanoAyuApfsMount.Core.IO;
using Xunit;
using Xunit.Abstractions;

namespace KanoAyuApfsMount.Tests;

public class VolumeCapacityDebugTests
{
    private readonly ITestOutputHelper _output;

    public VolumeCapacityDebugTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public void ReadVolumeCapacityFromSuperblock()
    {
        var disks = DriveEnumerator.GetPhysicalDisks();
        var target = disks.Find(d => d.Model.Contains("SSPS") || d.Model.Contains("I-O DATA") || d.SizeInBytes > 900L * 1024 * 1024 * 1024);
        if (target == null) { _output.WriteLine("APFS SSD not found"); return; }

        using var dev = new PhysicalDiskDevice(target.DeviceId, true);
        long partOffset = 209735680L;
        byte[] buf = new byte[4096];

        // Read container superblock (block 0)
        dev.Read(partOffset, buf);
        uint nxMagic = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(32, 4));
        uint blockSize = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(36, 4));
        ulong blockCount = BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(40, 8));
        _output.WriteLine($"Container: magic=0x{nxMagic:X8}, blockSize={blockSize}, blockCount={blockCount} ({blockCount * blockSize / 1024.0 / 1024 / 1024:F2} GB)");

        // Read volume superblock (block 1157592)
        long volOff = partOffset + 1157592L * 4096;
        dev.Read(volOff, buf);
        uint apfsMagic = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(32, 4));
        _output.WriteLine($"\nVolume block 1157592: magic=0x{apfsMagic:X8}");

        // Dump bytes around capacity fields
        _output.WriteLine($"\n=== Volume Superblock raw bytes ===");
        for (int off = 80; off <= 200; off += 8)
        {
            ulong val = BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(off, 8));
            _output.WriteLine($"  Offset {off,3}: 0x{val:X16} ({val})");
        }

        // APSB fields per Apple spec:
        // +0  obj_phys_t (32 bytes)
        // +32 magic (4)
        // +36 fs_index (4)
        // +40 features (8)
        // +48 readonly_compatible_features (8)
        // +56 incompatible_features (8)
        // +64 unmount_time (8)
        // +72 fs_reserve_block_count (8)
        // +80 fs_quota_block_count (8)
        // +88 fs_alloc_count (8)

        // Actually Apple APFS spec: apsb starts differently.
        // Let me read the actual Apple APFS reference offsets
        // obj_phys_t: checksum(8) + oid(8) + xid(8) + type(4) + subtype(4) = 32 bytes
        // apfs_magic: offset 32 (4 bytes)
        // apfs_fs_index: offset 36 (4 bytes)  
        // ...these don't match simple struct layout. Let me dump more carefully.

        // Volume name is at a fixed offset in APSB
        _output.WriteLine($"\n=== Looking for volume name ===");
        for (int p = 500; p < 1000 && p < buf.Length; p++)
        {
            if (buf[p] >= 0x20 && buf[p] < 0x7F)
            {
                int len = 0;
                while (p + len < buf.Length && buf[p + len] != 0 && buf[p + len] >= 0x20) len++;
                if (len >= 2)
                {
                    string s = System.Text.Encoding.UTF8.GetString(buf, p, len);
                    _output.WriteLine($"  Offset {p}: \"{s}\" (len={len})");
                    p += len;
                }
            }
        }

        // Spaceman data - need to find it from container
        // Read container spaceman OID
        dev.Read(partOffset, buf);
        ulong spacemanOid = BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(152, 8)); // offset for spaceman_oid in NXSB
        _output.WriteLine($"\n=== Container Spaceman OID: {spacemanOid} (0x{spacemanOid:X}) ===");

        // Also try to read total device size from spaceman
        // Spaceman block might be at spacemanOid directly
        if (spacemanOid > 0 && spacemanOid < blockCount)
        {
            long smOff = partOffset + (long)(spacemanOid * blockSize);
            dev.Read(smOff, buf);
            uint smType = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(24, 4));
            _output.WriteLine($"  Spaceman block type: 0x{smType:X8}");
            _output.WriteLine($"  Spaceman raw bytes:");
            for (int off = 32; off <= 200; off += 8)
            {
                ulong val = BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(off, 8));
                _output.WriteLine($"    Offset {off,3}: 0x{val:X16} ({val})");
            }
        }
    }
}
