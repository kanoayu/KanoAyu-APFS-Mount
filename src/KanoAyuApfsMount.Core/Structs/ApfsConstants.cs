using System;

namespace KanoAyuApfsMount.Core.Structs;

/// <summary>
/// Apple File System (APFS) リファレンス仕様の定数定義
/// </summary>
public static class ApfsConstants
{
    // マジックナンバー (Little-Endian)
    public const uint MagicNxsb = 0x4253584E;     // "NXSB" (Container Superblock)
    public const uint MagicApsb = 0x42535041;     // "APSB" (Volume Superblock)
    public const uint MagicDecmpfs = 0x636D7066;  // "fpmc" (com.apple.decmpfs)
    public const uint MagicKolyBe = 0x6B6F6C79;   // "koly" (UDIF DMG trailer, Big-Endian)

    // オブジェクトタイプ下位16bit
    public const uint ObjectTypeMask = 0x0000FFFF;
    public const uint ObjNxSuperblock = 0x0001;
    public const uint ObjBtree = 0x0002;
    public const uint ObjBtreeNode = 0x0003;
    public const uint ObjSpaceman = 0x0005;
    public const uint ObjOmap = 0x000B;
    public const uint ObjCheckpointMap = 0x000C;
    public const uint ObjFs = 0x000D;

    // B-Tree ノードフラグ
    public const ushort BtNodeRoot = 0x0001;
    public const ushort BtNodeLeaf = 0x0002;
    public const ushort BtNodeFixedKvSize = 0x0004;
    public const int BtHeaderSize = 56;
    public const int BtInfoSize = 40;

    // OMAP 値フラグ
    public const uint OmapValDeleted = 0x00000001;
    public const uint OmapValEncrypted = 0x00000004;

    // FS B-Tree レコード種別 (上位4bit)
    public const byte RecTypeSnapMeta = 0x1;
    public const byte RecTypeExtent = 0x2;
    public const byte RecTypeInode = 0x3;
    public const byte RecTypeXattr = 0x4;
    public const byte RecTypeSiblingLink = 0x5;
    public const byte RecTypeDstreamId = 0x6;
    public const byte RecTypeCryptoState = 0x7;
    public const byte RecTypeFileExtent = 0x8;
    public const byte RecTypeDirRec = 0x9;
    public const byte RecTypeDirStats = 0xA;
    public const byte RecTypeSnapName = 0xB;
    public const byte RecTypeSiblingMap = 0xC;

    // Inode 拡張フィールド種別 (x_field_t.x_type)
    public const byte InoExtName = 4;
    public const byte InoExtDstream = 8;
    public const byte InoExtSparseBytes = 13;

    // Xattr フラグ (j_xattr_val_t.flags)
    public const ushort XattrDataStream = 0x0001;
    public const ushort XattrDataEmbedded = 0x0002;

    // POSIX モードマスク (j_inode_val_t.mode)
    public const ushort SIfmt = 0xF000;
    public const ushort SIfdir = 0x4000;
    public const ushort SIfreg = 0x8000;
    public const ushort SIflnk = 0xA000;

    // DirRec タイプマスク (j_drec_val_t.flags & 0x0F)
    public const ushort DrecTypeMask = 0x000F;
    public const ushort DtDir = 4;
    public const ushort DtReg = 8;
    public const ushort DtLnk = 10;

    // BSD フラグ (j_inode_val_t.bsd_flags)
    public const uint UfCompressed = 0x00000020;
    public const uint UfHidden = 0x00008000;

    // ボリュームフラグ (apfs_superblock_t.apfs_fs_flags)
    public const ulong ApfsFsUnencrypted = 0x00000001;

    // ボリューム非互換機能フラグ (apfs_superblock_t.apfs_incompatible_features)
    public const ulong ApfsIncompatCaseInsensitive = 0x00000001;
    public const ulong ApfsIncompatNormInsensitive = 0x00000008;

    // ルートディレクトリ固定 Inode ID
    public const ulong RootDirInodeId = 2;

    // GPT APFS コンテナパーティションタイプ GUID
    public static readonly Guid ApfsPartitionGuid = new("7C3457EF-0000-11AA-AA11-00306543ECAC");
}
