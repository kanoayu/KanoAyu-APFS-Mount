namespace KanoAyuApfsMount.Core.Enums;

/// <summary>
/// マウント時の動作モード
/// </summary>
public enum MountMode
{
    /// <summary>
    /// 読み取り専用（最高安全レベル）
    /// </summary>
    ReadOnly,

    /// <summary>
    /// 安全な読み書きモード（CoW整合性保護）
    /// </summary>
    ReadWriteSafe,

    /// <summary>
    /// 強制読み取り専用（破損検出・非互換フラグ時）
    /// </summary>
    ForcedReadOnly
}

/// <summary>
/// APFSアイテムの種別
/// </summary>
public enum ApfsItemType
{
    Unknown = 0,
    File = 1,
    Directory = 2,
    SymbolicLink = 3,
    HardLink = 4,
    Fifo = 5,
    Socket = 6
}

/// <summary>
/// ドライブ整合性チェック結果
/// </summary>
public enum IntegrityStatus
{
    Valid,
    Warning,
    Corrupted,
    IncompatibleFeatures
}

/// <summary>
/// ディスク排他ロック状態
/// </summary>
public enum DiskLockState
{
    Unlocked,
    SharedRead,
    ExclusiveWrite
}
