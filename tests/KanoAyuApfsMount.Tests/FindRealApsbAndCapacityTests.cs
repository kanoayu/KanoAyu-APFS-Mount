using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using KanoAyuApfsMount.Core.IO;
using Xunit;
using Xunit.Abstractions;

namespace KanoAyuApfsMount.Tests;

public class FindRealApsbAndCapacityTests
{
    private readonly ITestOutputHelper _output;

    public FindRealApsbAndCapacityTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public void FindRealVolumeSuperblocksAndCapacity()
    {
        var disks = DriveEnumerator.GetPhysicalDisks();
        var target = disks.Find(d => d.Model.Contains("SSPS") || d.Model.Contains("I-O DATA") || d.SizeInBytes > 900L * 1024 * 1024 * 1024);
        if (target == null) { _output.WriteLine("APFS SSD not found"); return; }

        using var dev = new PhysicalDiskDevice(target.DeviceId, true);
        long partOffset = 209735680L;
        byte[] buf = new byte[4096];

        // 1. Container superblock から volume OIDs を読む
        dev.Read(partOffset, buf);
        uint blockSize = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(36, 4));
        ulong blockCount = BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(40, 8));
        _output.WriteLine($"Container: blockSize={blockSize}, blockCount={blockCount}");

        // nx_fs_oid array starts at offset 168 + 8 = 176 in some implementations
        // Actually the NXSB struct has:
        //   +152: nx_spaceman_oid
        //   +160: nx_omap_oid  
        //   +168: nx_reaper_oid
        //   +176: nx_test_type (4) + nx_max_file_systems (4)
        //   +184: nx_fs_oid[0] ... (array of volume OIDs)
        uint maxFs = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(180, 4));
        _output.WriteLine($"MaxFileSystems: {maxFs}");

        _output.WriteLine($"\n=== Volume OIDs from NXSB ===");
        for (int i = 0; i < Math.Min((int)maxFs, 10); i++)
        {
            ulong volOid = BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(184 + i * 8, 8));
            if (volOid > 0)
            {
                _output.WriteLine($"  Volume OID[{i}]: {volOid} (0x{volOid:X})");
            }
        }

        // 2. APSB magic (0x42535041) をブロック 1150000-1175000 で検索
        _output.WriteLine($"\n=== Scanning for APSB (magic=0x42535041) in checkpoint area ===");
        var apsbBlocks = new List<(ulong blk, ulong xid, string name)>();

        for (ulong blk = 1150000; blk <= 1175000; blk++)
        {
            long off = partOffset + (long)(blk * blockSize);
            int read = dev.Read(off, buf);
            if (read < blockSize) break;

            uint magic = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(32, 4));
            if (magic == 0x42535041) // "APSB"
            {
                ulong xid = BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(16, 8));
                
                // Read volume name from APSB
                // apfs_volname is at offset 0x2C0 (704) in the APSB, 256 bytes
                string volName = "";
                int nameOff = 704; // 0x2C0
                if (nameOff < buf.Length)
                {
                    int len = 0;
                    while (nameOff + len < buf.Length && buf[nameOff + len] != 0 && len < 255) len++;
                    if (len > 0)
                    {
                        volName = System.Text.Encoding.UTF8.GetString(buf, nameOff, len);
                    }
                }

                apsbBlocks.Add((blk, xid, volName));
                _output.WriteLine($"  Block {blk}: xid={xid}, name=\"{volName}\"");

                // Read capacity info from APSB
                // fs_reserve_block_count at offset 72
                // fs_quota_block_count at offset 80  
                // fs_alloc_count at offset 88
                ulong reserveBlocks = BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(72, 8));
                ulong quotaBlocks = BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(80, 8));
                ulong allocCount = BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(88, 8));
                ulong rootTreeOid = BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(136, 8));
                ulong omapOid = BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(128, 8));
                
                _output.WriteLine($"    reserve={reserveBlocks}, quota={quotaBlocks}, allocCount={allocCount}");
                _output.WriteLine($"    rootTreeOid=0x{rootTreeOid:X} ({rootTreeOid}), omapOid=0x{omapOid:X} ({omapOid})");

                // Also try Apple's actual APSB layout (different field offsets):
                // The header is 32 bytes, then magic(4) + fs_index(4) = 40
                // features(8) = 48, readonly(8) = 56, incompat(8) = 64
                // unmount_time(8) = 72, reserve_block_count(8) = 80
                // quota_block_count(8) = 88, alloc_count(8) = 96
                // ...
                // omap_oid at 104, root_tree_oid at 112 ... OR different?
                // Let me dump more fields
                _output.WriteLine($"    Raw dump of key offsets:");
                int[] offsets = [40, 48, 56, 64, 72, 80, 88, 96, 104, 112, 120, 128, 136, 144];
                foreach (int o in offsets)
                {
                    ulong val = BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(o, 8));
                    _output.WriteLine($"      +{o,3}: 0x{val:X16} ({val})");
                }
            }
        }

        // 3. Also scan blocks 0-100 for APSB
        _output.WriteLine($"\n=== Scanning first 100 blocks for APSB ===");
        for (ulong blk = 0; blk <= 100; blk++)
        {
            long off = partOffset + (long)(blk * blockSize);
            dev.Read(off, buf);
            uint magic = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(32, 4));
            if (magic == 0x42535041)
            {
                ulong xid = BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(16, 8));
                string volName = "";
                int nameOff = 704;
                int len = 0;
                while (nameOff + len < buf.Length && buf[nameOff + len] != 0 && len < 255) len++;
                if (len > 0) volName = System.Text.Encoding.UTF8.GetString(buf, nameOff, len);
                _output.WriteLine($"  Block {blk}: xid={xid}, name=\"{volName}\"");
            }
        }

        // 4. Spaceman capacity
        _output.WriteLine($"\n=== Spaceman capacity (block 1024) ===");
        dev.Read(partOffset + 1024L * blockSize, buf);
        ulong smTotalBlocks = BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(48, 8));
        ulong smFreeCount = BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(72, 8));
        _output.WriteLine($"  Total blocks: {smTotalBlocks} ({smTotalBlocks * blockSize / 1024.0 / 1024 / 1024:F2} GB)");
        _output.WriteLine($"  Free count (offset 72): {smFreeCount} ({smFreeCount * blockSize / 1024.0 / 1024 / 1024:F2} GB)");
        
        // More spaceman fields
        for (int o = 32; o <= 128; o += 8)
        {
            ulong val = BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(o, 8));
            _output.WriteLine($"  SM +{o,3}: 0x{val:X16} ({val})");
        }
    }
}
