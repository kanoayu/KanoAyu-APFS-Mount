namespace KanoAyuApfsMount.Core.Structs;

/// <summary>
/// APFS仕様定数定義
/// </summary>
public static class ApfsConstants
{
    public const uint MagicNxsb = 0x4253584E; // "NXSB"
    public const uint MagicApfs = 0x42535041; // "APSB" (APFS Volume SuperBlock)
    public const uint MagicApfsAlt = 0x53465041; // "APFS"
    public const uint MagicOmap = 0x50414D4F; // "OMAP"
    public const uint MagicCcmp = 0x504D4343; // "CCMP"
    public const uint MagicBtnd = 0x444E5442; // "BTND"
    public const uint MagicSpac = 0x53504143; // "SPAC"

    // オブジェクト種別
    public const uint ObjectTypeMask = 0x0000FFFF;
    public const uint ObjectTypeNxSuperblock = 0x00000001;
    public const uint ObjectTypeBtree = 0x00000002;
    public const uint ObjectTypeBtreeNode = 0x00000003;
    public const uint ObjectTypeSpaceman = 0x00000005;
    public const uint ObjectTypeOmap = 0x0000000B;
    public const uint ObjectTypeCheckpointMap = 0x0000000C;
    public const uint ObjectTypeFs = 0x0000000D;

    // レコード種別
    public const byte RecordTypeSnapMetadata = 0x10;
    public const byte RecordTypeExtent = 0x20;
    public const byte RecordTypeInode = 0x30;
    public const byte RecordTypeXattr = 0x40;
    public const byte RecordTypeSiblingLink = 0x50;
    public const byte RecordTypeDstreamId = 0x60;
    public const byte RecordTypeCryptoState = 0x70;
    public const byte RecordTypeFileExtent = 0x80;
    public const byte RecordTypeDirRecord = 0x90;
    public const byte RecordTypeDirStats = 0xA0;
    public const byte RecordTypeSnapName = 0xB0;
    public const byte RecordTypeSiblingMap = 0xC0;

    // ファイルモード
    public const uint ModeTypeMask = 0xF000;
    public const uint ModeTypeFifo = 0x1000;
    public const uint ModeTypeChr = 0x2000;
    public const uint ModeTypeDir = 0x4000;
    public const uint ModeTypeBlk = 0x6000;
    public const uint ModeTypeReg = 0x8000;
    public const uint ModeTypeLnk = 0xA000;
    public const uint ModeTypeSock = 0xC000;

    // GPT APFS パーティション GUID
    public static readonly Guid ApfsPartitionGuid = new("7C3457EF-0000-11AA-AA11-00306543ECAC");
}
