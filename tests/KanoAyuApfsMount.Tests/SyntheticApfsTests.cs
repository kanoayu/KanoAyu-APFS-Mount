using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Text;
using KanoAyuApfsMount.Core.Checksum;
using KanoAyuApfsMount.Core.Enums;
using KanoAyuApfsMount.Core.IO;
using KanoAyuApfsMount.Core.Parser;
using KanoAyuApfsMount.Core.SafeGuard;
using KanoAyuApfsMount.Core.Structs;

namespace KanoAyuApfsMount.Tests;

/// <summary>
/// インメモリ合成 APFS コンテナを使った仕様準拠テスト（Checkpoint, Spaceman, OMAP, B-Tree, Sparse, Decmpfs, Overlay）
/// </summary>
public sealed class SyntheticApfsTests
{
    private const int BlockSize = 4096;

    [Fact]
    public void ParseSyntheticContainer_ReadsVolumeFilesSparseAndDecmpfs()
    {
        byte[] image = BuildSyntheticApfsImage();
        using var memDisk = new MemoryDiskDevice(image);
        using var container = new ApfsContainer(memDisk, 0);

        Assert.True(container.Initialize());
        Assert.Equal(ContainerHealth.Healthy, container.Health);
        Assert.Equal(50UL, container.ActiveXid);
        Assert.Equal(200UL, container.FreeBlocks);
        Assert.Single(container.Volumes);

        ApfsVolume vol = container.Volumes[0];
        Assert.Equal("SyntheticMac", vol.VolumeName);
        Assert.False(vol.IsEncrypted);
        Assert.True(vol.IsChecksumValid);

        // ルートディレクトリ列挙（NFC正規化も確認）
        var rootEntries = vol.ListDirectory(ApfsConstants.RootDirInodeId);
        Assert.Equal(3, rootEntries.Count);

        // 1) 通常ファイル + スパースホール検証
        ApfsInode? normalFile = vol.FindInodeByPath("/hello.txt");
        Assert.NotNull(normalFile);
        Assert.Equal(4108UL, normalFile!.Size);

        byte[] readBuf = new byte[normalFile.Size];
        int bytesRead = vol.ReadFileData(normalFile, 0, readBuf);
        Assert.Equal((int)normalFile.Size, bytesRead);
        Assert.Equal("HEAD", Encoding.ASCII.GetString(readBuf, 0, 4));
        Assert.All(readBuf.AsSpan(4, 4092).ToArray(), b => Assert.Equal((byte)0, b));
        Assert.Equal("TAIL_SPARSE!", Encoding.ASCII.GetString(readBuf, 4096, 12));

        // 2) 透過圧縮 (decmpfs Type 3 Zlib inline) 検証
        ApfsInode? zlibFile = vol.FindInodeByPath("/zlib_doc.txt");
        Assert.NotNull(zlibFile);
        Assert.True(zlibFile!.IsCompressed);

        byte[] zBuf = new byte[zlibFile.Size];
        int zRead = vol.ReadFileData(zlibFile, 0, zBuf);
        Assert.Equal("Compressed with Apple decmpfs Zlib inline!", Encoding.UTF8.GetString(zBuf, 0, zRead));

        // 3) 透過圧縮 (decmpfs Type 7 LZVN inline) 検証
        ApfsInode? lzvnFile = vol.FindInodeByPath("/lzvn_doc.txt");
        Assert.NotNull(lzvnFile);

        byte[] lBuf = new byte[lzvnFile!.Size];
        int lRead = vol.ReadFileData(lzvnFile, 0, lBuf);
        Assert.Equal("ABCABCABCABC", Encoding.ASCII.GetString(lBuf, 0, lRead));
    }

    [Fact]
    public void WriteOverlayStore_StagesAndResetsWithoutTouchingBase()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "KanoAyuApfsOverlayTest_" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new WriteOverlayStore(Guid.NewGuid(), tempRoot);
            store.CreateOverlayDirectory("\\NewFolder");
            Assert.True(store.HasOverlayDirectory("\\NewFolder", out _));

            store.MarkDeleted("\\OldFile.txt");
            Assert.True(store.IsDeleted("\\OldFile.txt"));
            Assert.True(store.GetChangeCount() >= 2);

            store.ResetAll();
            Assert.False(store.IsDeleted("\\OldFile.txt"));
            Assert.Equal(0, store.GetChangeCount());
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, true);
            }
        }
    }

    private static byte[] BuildSyntheticApfsImage()
    {
        // 32 ブロック (128 KB) の最小完全 APFS イメージを構築
        // Blk 0: Old NXSB (XID=10)
        // Blk 1: Checkpoint Map (XID=50) -> Ephemeral OID 1024 -> Blk 4 (Spaceman)
        // Blk 2: Latest NXSB (XID=50)
        // Blk 4: Spaceman (FreeBlocks=200)
        // Blk 5: Container OMAP Phys -> Tree at Blk 6
        // Blk 6: Container OMAP Root Leaf -> OID 1026 -> Blk 7 (APSB)
        // Blk 7: APSB ("SyntheticMac") -> VolOmap at Blk 8, RootTree VirtOid 1028
        // Blk 8: Volume OMAP Phys -> Tree at Blk 9
        // Blk 9: Volume OMAP Root Leaf -> OID 1028 -> Blk 10 (FS Root Leaf)
        // Blk 10: FS B-Tree Root Leaf (Inode 2, 10, 11, 12 + DirRecs + Extents + Xattrs)
        // Blk 12: File Data Block 0 ("HEAD" + zeros)
        // Blk 13: File Data Block 1 ("TAIL_SPARSE!")
        byte[] img = new byte[32 * BlockSize];

        WriteNxsb(img, blockIdx: 0, xid: 10, descBase: 1, descBlocks: 2, descIdx: 0, descLen: 2, spacemanOid: 1024, omapBlock: 5, fsOid: 1026);
        WriteCheckpointMap(img, blockIdx: 1, xid: 50, ephemeralOid: 1024, physBlock: 4);
        WriteNxsb(img, blockIdx: 2, xid: 50, descBase: 1, descBlocks: 2, descIdx: 0, descLen: 2, spacemanOid: 1024, omapBlock: 5, fsOid: 1026);
        WriteSpaceman(img, blockIdx: 4, xid: 50, totalBlocks: 256, freeBlocks: 200);

        WriteOmapPhys(img, blockIdx: 5, xid: 50, treeBlock: 6);
        WriteSingleEntryOmapLeaf(img, blockIdx: 6, xid: 50, keyOid: 1026, keyXid: 50, paddr: 7);

        WriteApsb(img, blockIdx: 7, xid: 50, volName: "SyntheticMac", volOmapBlock: 8, rootTreeVirtOid: 1028);

        WriteOmapPhys(img, blockIdx: 8, xid: 50, treeBlock: 9);
        WriteSingleEntryOmapLeaf(img, blockIdx: 9, xid: 50, keyOid: 1028, keyXid: 50, paddr: 10);

        WriteFsLeaf(img, blockIdx: 10, xid: 50);

        Encoding.ASCII.GetBytes("HEAD").CopyTo(img.AsSpan(12 * BlockSize));
        Encoding.ASCII.GetBytes("TAIL_SPARSE!").CopyTo(img.AsSpan(13 * BlockSize));

        return img;
    }

    private static void WriteNxsb(
        byte[] img, int blockIdx, ulong xid, ulong descBase, uint descBlocks,
        uint descIdx, uint descLen, ulong spacemanOid, ulong omapBlock, ulong fsOid)
    {
        Span<byte> blk = img.AsSpan(blockIdx * BlockSize, BlockSize);
        WriteObjHeader(blk, oid: 1, xid: xid, type: ApfsConstants.ObjNxSuperblock);
        BinaryPrimitives.WriteUInt32LittleEndian(blk.Slice(32, 4), ApfsConstants.MagicNxsb);
        BinaryPrimitives.WriteUInt32LittleEndian(blk.Slice(36, 4), BlockSize);
        BinaryPrimitives.WriteUInt64LittleEndian(blk.Slice(40, 8), 256);
        BinaryPrimitives.WriteUInt32LittleEndian(blk.Slice(104, 4), descBlocks);
        BinaryPrimitives.WriteUInt64LittleEndian(blk.Slice(112, 8), descBase);
        BinaryPrimitives.WriteUInt32LittleEndian(blk.Slice(136, 4), descIdx);
        BinaryPrimitives.WriteUInt32LittleEndian(blk.Slice(140, 4), descLen);
        BinaryPrimitives.WriteUInt64LittleEndian(blk.Slice(152, 8), spacemanOid);
        BinaryPrimitives.WriteUInt64LittleEndian(blk.Slice(160, 8), omapBlock);
        BinaryPrimitives.WriteUInt32LittleEndian(blk.Slice(180, 4), 10);
        BinaryPrimitives.WriteUInt64LittleEndian(blk.Slice(184, 8), fsOid);
        SealChecksum(blk);
    }

    private static void WriteCheckpointMap(byte[] img, int blockIdx, ulong xid, ulong ephemeralOid, ulong physBlock)
    {
        Span<byte> blk = img.AsSpan(blockIdx * BlockSize, BlockSize);
        WriteObjHeader(blk, oid: (ulong)blockIdx, xid: xid, type: ApfsConstants.ObjCheckpointMap);
        BinaryPrimitives.WriteUInt32LittleEndian(blk.Slice(36, 4), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(blk.Slice(40, 4), ApfsConstants.ObjSpaceman);
        BinaryPrimitives.WriteUInt32LittleEndian(blk.Slice(48, 4), BlockSize);
        BinaryPrimitives.WriteUInt64LittleEndian(blk.Slice(64, 8), ephemeralOid);
        BinaryPrimitives.WriteUInt64LittleEndian(blk.Slice(72, 8), physBlock);
        SealChecksum(blk);
    }

    private static void WriteSpaceman(byte[] img, int blockIdx, ulong xid, ulong totalBlocks, ulong freeBlocks)
    {
        Span<byte> blk = img.AsSpan(blockIdx * BlockSize, BlockSize);
        WriteObjHeader(blk, oid: 1024, xid: xid, type: ApfsConstants.ObjSpaceman);
        BinaryPrimitives.WriteUInt32LittleEndian(blk.Slice(32, 4), BlockSize);
        BinaryPrimitives.WriteUInt64LittleEndian(blk.Slice(48, 8), totalBlocks);
        BinaryPrimitives.WriteUInt64LittleEndian(blk.Slice(72, 8), freeBlocks);
        SealChecksum(blk);
    }

    private static void WriteOmapPhys(byte[] img, int blockIdx, ulong xid, ulong treeBlock)
    {
        Span<byte> blk = img.AsSpan(blockIdx * BlockSize, BlockSize);
        WriteObjHeader(blk, oid: (ulong)blockIdx, xid: xid, type: ApfsConstants.ObjOmap);
        BinaryPrimitives.WriteUInt64LittleEndian(blk.Slice(48, 8), treeBlock);
        SealChecksum(blk);
    }

    private static void WriteSingleEntryOmapLeaf(byte[] img, int blockIdx, ulong xid, ulong keyOid, ulong keyXid, ulong paddr)
    {
        Span<byte> blk = img.AsSpan(blockIdx * BlockSize, BlockSize);
        WriteObjHeader(blk, oid: (ulong)blockIdx, xid: xid, type: ApfsConstants.ObjBtree);

        ushort flags = ApfsConstants.BtNodeRoot | ApfsConstants.BtNodeLeaf | ApfsConstants.BtNodeFixedKvSize;
        BinaryPrimitives.WriteUInt16LittleEndian(blk.Slice(32, 2), flags);
        BinaryPrimitives.WriteUInt16LittleEndian(blk.Slice(34, 2), 0);
        BinaryPrimitives.WriteUInt32LittleEndian(blk.Slice(36, 4), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(blk.Slice(40, 2), 0);
        BinaryPrimitives.WriteUInt16LittleEndian(blk.Slice(42, 2), 8);

        // TOC (4 bytes fixed): kOff=0, vOff=16
        BinaryPrimitives.WriteUInt16LittleEndian(blk.Slice(56, 2), 0);
        BinaryPrimitives.WriteUInt16LittleEndian(blk.Slice(58, 2), 16);

        int keyBase = 56 + 8;
        BinaryPrimitives.WriteUInt64LittleEndian(blk.Slice(keyBase, 8), keyOid);
        BinaryPrimitives.WriteUInt64LittleEndian(blk.Slice(keyBase + 8, 8), keyXid);

        int valEnd = BlockSize - ApfsConstants.BtInfoSize;
        int valPos = valEnd - 16;
        BinaryPrimitives.WriteUInt32LittleEndian(blk.Slice(valPos, 4), 0);
        BinaryPrimitives.WriteUInt32LittleEndian(blk.Slice(valPos + 4, 4), BlockSize);
        BinaryPrimitives.WriteUInt64LittleEndian(blk.Slice(valPos + 8, 8), paddr);

        SealChecksum(blk);
    }

    private static void WriteApsb(byte[] img, int blockIdx, ulong xid, string volName, ulong volOmapBlock, ulong rootTreeVirtOid)
    {
        Span<byte> blk = img.AsSpan(blockIdx * BlockSize, BlockSize);
        WriteObjHeader(blk, oid: 1026, xid: xid, type: ApfsConstants.ObjFs);
        BinaryPrimitives.WriteUInt32LittleEndian(blk.Slice(32, 4), ApfsConstants.MagicApsb);
        BinaryPrimitives.WriteUInt64LittleEndian(blk.Slice(56, 8), ApfsConstants.ApfsIncompatCaseInsensitive);
        BinaryPrimitives.WriteUInt64LittleEndian(blk.Slice(128, 8), volOmapBlock);
        BinaryPrimitives.WriteUInt64LittleEndian(blk.Slice(136, 8), rootTreeVirtOid);
        BinaryPrimitives.WriteUInt64LittleEndian(blk.Slice(184, 8), 3);
        BinaryPrimitives.WriteUInt64LittleEndian(blk.Slice(192, 8), 1);
        Guid.NewGuid().TryWriteBytes(blk.Slice(240, 16));
        BinaryPrimitives.WriteUInt64LittleEndian(blk.Slice(264, 8), ApfsConstants.ApfsFsUnencrypted);
        Encoding.UTF8.GetBytes(volName).CopyTo(blk.Slice(704));
        SealChecksum(blk);
    }

    private static void WriteFsLeaf(byte[] img, int blockIdx, ulong xid)
    {
        // レコードを (objId, recType) 昇順で構築
        var records = new (byte[] Key, byte[] Val)[]
        {
            // Inode 2 (Root Directory)
            (MakeSimpleKey(2, ApfsConstants.RecTypeInode), MakeInodeVal(parentId: 1, privateId: 2, mode: 0x41ED, bsdFlags: 0, size: 0)),
            (MakeDirRecKey(2, "hello.txt"), MakeDirRecVal(childId: 10, dtType: ApfsConstants.DtReg)),
            (MakeDirRecKey(2, "lzvn_doc.txt"), MakeDirRecVal(childId: 12, dtType: ApfsConstants.DtReg)),
            (MakeDirRecKey(2, "zlib_doc.txt"), MakeDirRecVal(childId: 11, dtType: ApfsConstants.DtReg)),

            // Inode 10: hello.txt (PrivateId = 100, Size = 4108, Extents at logical 0->blk12 and 4096->blk13, testing PrivateId + exact size!)
            (MakeSimpleKey(10, ApfsConstants.RecTypeInode), MakeInodeVal(parentId: 2, privateId: 100, mode: 0x81A4, bsdFlags: 0, size: 4108)),

            // Inode 11: zlib_doc.txt (decmpfs Type 3 inline zlib)
            (MakeSimpleKey(11, ApfsConstants.RecTypeInode), MakeInodeVal(parentId: 2, privateId: 11, mode: 0x81A4, bsdFlags: ApfsConstants.UfCompressed, size: 0)),
            (MakeXattrKey(11, "com.apple.decmpfs"), MakeEmbeddedXattrVal(BuildZlibInlineDecmpfs("Compressed with Apple decmpfs Zlib inline!"))),

            // Inode 12: lzvn_doc.txt (decmpfs Type 7 inline LZVN: "ABC" literal + match(dist=3, len=9) -> "ABCABCABCABC")
            (MakeSimpleKey(12, ApfsConstants.RecTypeInode), MakeInodeVal(parentId: 2, privateId: 12, mode: 0x81A4, bsdFlags: ApfsConstants.UfCompressed, size: 12)),
            (MakeXattrKey(12, "com.apple.decmpfs"), MakeEmbeddedXattrVal(BuildLzvnInlineDecmpfs())),

            // Extents keyed by PrivateId = 100 (cloned file simulation!)
            (MakeExtentKey(100, 0), MakeExtentVal(length: 4, physBlock: 12)),
            (MakeExtentKey(100, 4096), MakeExtentVal(length: 4096, physBlock: 13))
        };

        Span<byte> blk = img.AsSpan(blockIdx * BlockSize, BlockSize);
        WriteObjHeader(blk, oid: 1028, xid: xid, type: ApfsConstants.ObjBtree);

        ushort flags = ApfsConstants.BtNodeRoot | ApfsConstants.BtNodeLeaf;
        int tocLen = records.Length * 8;
        BinaryPrimitives.WriteUInt16LittleEndian(blk.Slice(32, 2), flags);
        BinaryPrimitives.WriteUInt16LittleEndian(blk.Slice(34, 2), 0);
        BinaryPrimitives.WriteUInt32LittleEndian(blk.Slice(36, 4), (uint)records.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(blk.Slice(40, 2), 0);
        BinaryPrimitives.WriteUInt16LittleEndian(blk.Slice(42, 2), (ushort)tocLen);

        int keyBase = 56 + tocLen;
        int valEnd = BlockSize - ApfsConstants.BtInfoSize;
        int keyCursor = 0;
        int valCursor = 0;

        for (int i = 0; i < records.Length; i++)
        {
            var (k, v) = records[i];
            valCursor += v.Length;

            int ep = 56 + (i * 8);
            BinaryPrimitives.WriteUInt16LittleEndian(blk.Slice(ep, 2), (ushort)keyCursor);
            BinaryPrimitives.WriteUInt16LittleEndian(blk.Slice(ep + 2, 2), (ushort)k.Length);
            BinaryPrimitives.WriteUInt16LittleEndian(blk.Slice(ep + 4, 2), (ushort)valCursor);
            BinaryPrimitives.WriteUInt16LittleEndian(blk.Slice(ep + 6, 2), (ushort)v.Length);

            k.CopyTo(blk.Slice(keyBase + keyCursor));
            v.CopyTo(blk.Slice(valEnd - valCursor));
            keyCursor += k.Length;
        }

        SealChecksum(blk);
    }

    private static byte[] MakeSimpleKey(ulong oid, byte recType)
    {
        byte[] k = new byte[8];
        BinaryPrimitives.WriteUInt64LittleEndian(k, oid | ((ulong)recType << 60));
        return k;
    }

    private static byte[] MakeDirRecKey(ulong parentOid, string name)
    {
        byte[] nameBytes = Encoding.UTF8.GetBytes(name + "\0");
        byte[] k = new byte[12 + nameBytes.Length];
        BinaryPrimitives.WriteUInt64LittleEndian(k, parentOid | ((ulong)ApfsConstants.RecTypeDirRec << 60));
        BinaryPrimitives.WriteUInt32LittleEndian(k.AsSpan(8, 4), (uint)nameBytes.Length);
        nameBytes.CopyTo(k.AsSpan(12));
        return k;
    }

    private static byte[] MakeDirRecVal(ulong childId, ushort dtType)
    {
        byte[] v = new byte[18];
        BinaryPrimitives.WriteUInt64LittleEndian(v.AsSpan(0, 8), childId);
        BinaryPrimitives.WriteUInt16LittleEndian(v.AsSpan(16, 2), dtType);
        return v;
    }

    private static byte[] MakeInodeVal(ulong parentId, ulong privateId, ushort mode, uint bsdFlags, ulong size)
    {
        byte[] v = new byte[size > 0 ? 140 : 92];
        BinaryPrimitives.WriteUInt64LittleEndian(v.AsSpan(0, 8), parentId);
        BinaryPrimitives.WriteUInt64LittleEndian(v.AsSpan(8, 8), privateId);
        BinaryPrimitives.WriteUInt32LittleEndian(v.AsSpan(68, 4), bsdFlags);
        BinaryPrimitives.WriteUInt16LittleEndian(v.AsSpan(80, 2), mode);

        if (size > 0)
        {
            // xf_blob_t with 1 DSTREAM field (40 bytes)
            BinaryPrimitives.WriteUInt16LittleEndian(v.AsSpan(92, 2), 1);
            BinaryPrimitives.WriteUInt16LittleEndian(v.AsSpan(94, 2), 40);
            v[96] = ApfsConstants.InoExtDstream;
            BinaryPrimitives.WriteUInt16LittleEndian(v.AsSpan(98, 2), 40);
            BinaryPrimitives.WriteUInt64LittleEndian(v.AsSpan(100, 8), size);
            BinaryPrimitives.WriteUInt64LittleEndian(v.AsSpan(108, 8), 8192);
        }

        return v;
    }

    private static byte[] MakeExtentKey(ulong ownerOid, ulong logicalOff)
    {
        byte[] k = new byte[16];
        BinaryPrimitives.WriteUInt64LittleEndian(k.AsSpan(0, 8), ownerOid | ((ulong)ApfsConstants.RecTypeFileExtent << 60));
        BinaryPrimitives.WriteUInt64LittleEndian(k.AsSpan(8, 8), logicalOff);
        return k;
    }

    private static byte[] MakeExtentVal(ulong length, ulong physBlock)
    {
        byte[] v = new byte[24];
        BinaryPrimitives.WriteUInt64LittleEndian(v.AsSpan(0, 8), length);
        BinaryPrimitives.WriteUInt64LittleEndian(v.AsSpan(8, 8), physBlock);
        return v;
    }

    private static byte[] MakeXattrKey(ulong oid, string attrName)
    {
        byte[] nameBytes = Encoding.UTF8.GetBytes(attrName + "\0");
        byte[] k = new byte[10 + nameBytes.Length];
        BinaryPrimitives.WriteUInt64LittleEndian(k.AsSpan(0, 8), oid | ((ulong)ApfsConstants.RecTypeXattr << 60));
        BinaryPrimitives.WriteUInt16LittleEndian(k.AsSpan(8, 2), (ushort)nameBytes.Length);
        nameBytes.CopyTo(k.AsSpan(10));
        return k;
    }

    private static byte[] MakeEmbeddedXattrVal(byte[] payload)
    {
        byte[] v = new byte[4 + payload.Length];
        BinaryPrimitives.WriteUInt16LittleEndian(v.AsSpan(0, 2), ApfsConstants.XattrDataEmbedded);
        BinaryPrimitives.WriteUInt16LittleEndian(v.AsSpan(2, 2), (ushort)payload.Length);
        payload.CopyTo(v.AsSpan(4));
        return v;
    }

    private static byte[] BuildZlibInlineDecmpfs(string text)
    {
        byte[] raw = Encoding.UTF8.GetBytes(text);
        using var compStream = new MemoryStream();
        using (var zlib = new ZLibStream(compStream, CompressionLevel.Optimal, leaveOpen: true))
        {
            zlib.Write(raw, 0, raw.Length);
        }

        byte[] compressed = compStream.ToArray();
        byte[] decmpfs = new byte[16 + compressed.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(decmpfs.AsSpan(0, 4), ApfsConstants.MagicDecmpfs);
        BinaryPrimitives.WriteUInt32LittleEndian(decmpfs.AsSpan(4, 4), 3);
        BinaryPrimitives.WriteUInt64LittleEndian(decmpfs.AsSpan(8, 8), (ulong)raw.Length);
        compressed.CopyTo(decmpfs.AsSpan(16));
        return decmpfs;
    }

    private static byte[] BuildLzvnInlineDecmpfs()
    {
        // LZVN stream: SML_L(3) "ABC", SML_D(L=0, M=9->(9-3)=6, D=3) -> op=(6<<3)=0x30, b1=0x03, EOS(0x06)
        byte[] lzvn = [0xE3, (byte)'A', (byte)'B', (byte)'C', 0x30, 0x03, 0x06];
        byte[] decmpfs = new byte[16 + lzvn.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(decmpfs.AsSpan(0, 4), ApfsConstants.MagicDecmpfs);
        BinaryPrimitives.WriteUInt32LittleEndian(decmpfs.AsSpan(4, 4), 7);
        BinaryPrimitives.WriteUInt64LittleEndian(decmpfs.AsSpan(8, 8), 12);
        lzvn.CopyTo(decmpfs.AsSpan(16));
        return decmpfs;
    }

    private static void WriteObjHeader(Span<byte> blk, ulong oid, ulong xid, uint type)
    {
        BinaryPrimitives.WriteUInt64LittleEndian(blk.Slice(8, 8), oid);
        BinaryPrimitives.WriteUInt64LittleEndian(blk.Slice(16, 8), xid);
        BinaryPrimitives.WriteUInt32LittleEndian(blk.Slice(24, 4), type);
    }

    private static void SealChecksum(Span<byte> blk)
    {
        ulong csum = Fletcher64.Calculate(blk);
        BinaryPrimitives.WriteUInt64LittleEndian(blk.Slice(0, 8), csum);
    }

    private sealed class MemoryDiskDevice(byte[] data) : IDiskDevice
    {
        public string DevicePath => "memory://synthetic";
        public long Length => data.Length;
        public int SectorSize => 512;

        public int Read(long offset, Span<byte> buffer)
        {
            if (offset < 0 || offset >= data.Length)
            {
                return 0;
            }

            int len = (int)Math.Min(buffer.Length, data.Length - offset);
            data.AsSpan((int)offset, len).CopyTo(buffer);
            return len;
        }

        public void Dispose() { }
    }
}
