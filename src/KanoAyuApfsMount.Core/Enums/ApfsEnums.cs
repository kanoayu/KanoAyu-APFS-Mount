namespace KanoAyuApfsMount.Core.Enums;

/// <summary>
/// マウント時の動作モード
/// </summary>
public enum MountMode
{
    /// <summary>
    /// 読み取り専用（物理ドライブ完全保護・推奨）
    /// </summary>
    ReadOnly = 0,

    /// <summary>
    /// 仮想書き込みオーバーレイ（物理ドライブは保護し差分をローカルへ保存）
    /// </summary>
    ReadWriteOverlay = 1
}

/// <summary>
/// APFS ファイルシステム上のアイテム種別
/// </summary>
public enum ApfsItemType
{
    Unknown = 0,
    File = 1,
    Directory = 2,
    SymbolicLink = 3,
    Special = 4
}

/// <summary>
/// コンテナの整合性状態
/// </summary>
public enum ContainerHealth
{
    Healthy = 0,
    ChecksumWarning = 1,
    Corrupted = 2
}

/// <summary>
/// 隠しファイル・ドットファイルの表示方針
/// </summary>
public enum HiddenItemPolicy
{
    ShowAll = 0,
    HideHidden = 1
}

/// <summary>
/// ブロック読み取り時のキャッシュ利用方針
/// </summary>
public enum CachePolicy
{
    UseCache = 0,
    BypassCache = 1
}

/// <summary>
/// Dokanドライバ導入時のインストーラー実行モード
/// </summary>
public enum DriverInstallChoice
{
    Interactive = 0,
    SilentMsi = 1
}

/// <summary>
/// パス解決時のオーバーレイ参照方針
/// </summary>
public enum OverlayLookupMode
{
    IncludeOverlay = 0,
    BaseApfsOnly = 1
}

/// <summary>
/// オーバーレイ削除・移動時のベース APFS 側の存在区分
/// </summary>
public enum OverlayBasePresence
{
    ExistsInBase = 0,
    OverlayOnly = 1
}

/// <summary>
/// Windows スタートアップ自動起動の設定状態
/// </summary>
public enum StartupState
{
    Disabled = 0,
    Enabled = 1
}

/// <summary>
/// アプリ起動時のメインウィンドウ表示モード
/// </summary>
public enum LaunchVisibility
{
    ShowWindow = 0,
    HiddenInTray = 1
}

/// <summary>
/// ウィンドウの閉じる操作時の挙動ポリシー
/// </summary>
public enum WindowClosePolicy
{
    HideToTray = 0,
    ExitApplication = 1
}

/// <summary>
/// タスクトレイメニュー用のアクティブマウント状態
/// </summary>
public enum TrayMountState
{
    NoActiveMounts = 0,
    HasActiveMounts = 1
}
