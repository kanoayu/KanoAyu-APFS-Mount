# KanoAyu APFS Mount v2.0.0 プロジェクト概要

## 1. プロジェクトの位置づけ
「KanoAyu APFS Mount」は、Mac で使用している外付け APFS SSD/HDD やディスクイメージを Windows PC 上でそのままドライブレター（`Z:\` 等）としてマウント、または内蔵エクスプローラーから高速に閲覧・抽出するための Windows ネイティブ GUI ツールである。

v2.0.0 では旧版の設計上の欠陥をすべて刷新し、Apple 公式 APFS 仕様書に基づく仮想オブジェクトマップ（OMAP）解決とオンデマンド B-Tree 検索エンジンを一から実装した。

---

## 2. システムアーキテクチャ

```mermaid
flowchart TD
    UI["KanoAyuApfsMount.App (WPF Dark Modern UI)"]
    VM["MainViewModel / AppSettingsService"]
    MM["ApfsMountManager / ApfsDokanOperations"]
    EXP["ApfsExporter (512KB Streaming Extractor)"]
    OV["WriteOverlayStore (Non-Destructive CoW Sandbox)"]
    VOL["ApfsVolume / DecmpfsDecompressor (Zlib & LZVN)"]
    BT["ApfsFsBTree / ApfsObjectMap (O(log N) Binary Search)"]
    CONT["ApfsContainer (Checkpoint Ring & Fletcher-64 & Spaceman)"]
    CACHE["BlockCache (Thread-Safe 16MB LRU Cache)"]
    DISK["PhysicalDiskDevice (GENERIC_READ Only) / FileDiskDevice"]

    UI --> VM
    VM --> MM
    VM --> EXP
    MM --> OV
    MM --> VOL
    EXP --> VOL
    VOL --> BT
    BT --> CONT
    CONT --> CACHE
    CACHE --> DISK
```

---

## 3. ディレクトリ構成

```text
d:\Org_Apps\KanoAyu APFS Mount\
├── src\
│   ├── KanoAyuApfsMount.Core\           # APFS コアエンジン (.NET 10)
│   │   ├── Checksum\Fletcher64.cs       # Fletcher-64 チェックサム検証
│   │   ├── Enums\ApfsEnums.cs           # 明確な意図を持つ列挙型定義
│   │   ├── Export\ApfsExporter.cs       # 省メモリストリーミング抽出器
│   │   ├── IO\                          # 読み取り専用ディスクI/O・GPTスキャナ・LRUキャッシュ
│   │   ├── Parser\                      # Container, OMAP, FS B-Tree, Volume, Decmpfs(Zlib/LZVN)
│   │   ├── SafeGuard\WriteOverlayStore.cs # 非破壊ローカル書き込みオーバーレイ層
│   │   ├── Structs\ApfsConstants.cs     # Apple APFS 仕様定数
│   │   └── Vfs\                         # Dokan 2.3 VFS 実装 & SHA-256検証付きランタイム導入支援
│   └── KanoAyuApfsMount.App\            # WPF デスクトップ GUI (.NET 10 Windows)
│       ├── Converters\UiConverters.cs   # UI バインディングコンバータ群
│       ├── Models\UiModels.cs           # ボリュームカード・ファイル一覧・診断モデル
│       ├── Services\AppSettingsService.cs # JSON設定 & HKCUレジストリ管理
│       ├── ViewModels\MainViewModel.cs  # メイン画面 MVVM ロジック
│       ├── MainWindow.xaml(.cs)         # ダークモダン UI
│       └── app.manifest                 # 管理者昇格・PerMonitorV2 DPI 設定
├── tests\
│   └── KanoAyuApfsMount.Tests\          # xUnit 単体・合成イメージ・実機検証テスト
├── installer\
│   └── KanoAyuApfsMount.iss             # Inno Setup 6 インストーラースクリプト
├── docs\                                # 要件定義・概要・仕様・設定レジストリ・作業ステータス
├── dist\                                # インストーラー & 配布用 ZIP パッケージ出力先
├── Readme.txt                           # 配布用取扱説明書
├── LICENSE                              # MIT ライセンス & OSS 表記
├── reset_settings.bat                   # 設定・オーバーレイ初期化バッチ (Shift-JIS)
└── uninstall.bat                        # 完全アンインストールバッチ (Shift-JIS)
```
