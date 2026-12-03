# KanoAyu APFS Mount プロジェクト概要

## 1. プロジェクト目的
macOS環境でフォーマットされたAPFSストレージ（Mac用外付けSSD/HDD、バックアップ用ドライブ、USBメモリ等）をWindows PCに接続した際、Windows標準では認識できずアクセスできないという課題を解決する。
本プロジェクトでは、読み取りだけでなく書き込みにも対応しつつ、CoW（Copy-on-Write）やトランザクション整合性を厳守した多層セーフガードにより「大切なSSD/HDDが絶対に壊れない」安全・安心なマウント環境を提供する。

---

## 2. システムアーキテクチャ

```
+-------------------------------------------------------------+
|               KanoAyu APFS Mount (WPF GUI)                  |
|  - ドライブ自動スキャン     - マウント / アンマウント制御    |
|  - 内蔵ファイルブラウザ    - リアルタイム整合性ログモニター   |
+-------------------------------------------------------------+
                              |
                              v
+-------------------------------------------------------------+
|              KanoAyuApfsMount.Core (エンジン)                |
|  +---------------------+   +-----------------------------+  |
|  |   APFS Parser Layer |   |      ApfsSafetyGuard        |  |
|  | - Container (NXSB)  |   | - 非互換フラグ検知          |  |
|  | - Volume (APFS)     |   | - 暗号化保護                |  |
|  | - Object Map (OMAP) |   | - 破損スーパーブロック検知  |  |
|  | - B-Tree / Inode    |   +-----------------------------+  |
|  +---------------------+   +-----------------------------+  |
|                            |      CoWBlockManager        |  |
|  +---------------------+   | - トランザクションコミット  |  |
|  |   Fletcher64 Engine |   | - Fletcher64自動再計算      |  |
|  +---------------------+   +-----------------------------+  |
+-------------------------------------------------------------+
                              |
       +----------------------+----------------------+
       |                                             |
       v                                             v
+-----------------------------+               +--------------+
| DokanNet (仮想VFSブリッジ)  |               | Raw Disk I/O |
|  - ドライブレター割り当て   |               | Physical /   |
|  - Windows エクスプローラー |               | File Image   |
+-----------------------------+               +--------------+
```

---

## 3. ディレクトリ構成
```
d:\Org_Apps\KanoAyu APFS Mount\
├── src\
│   ├── KanoAyuApfsMount.App\       # WPF GUI アプリケーション
│   │   ├── Models\                 # UIモデル (DisplayVolumeItem, LogItem)
│   │   ├── ViewModels\             # MVVM ViewModel (MainViewModel)
│   │   ├── MainWindow.xaml         # メイン画面デザイン (Dark Modern Theme)
│   │   └── MainWindow.xaml.cs
│   └── KanoAyuApfsMount.Core\      # APFSコアライブラリ
│       ├── Checksum\               # Fletcher64チェックサム計算
│       ├── Enums\                  # MountMode, ApfsItemType, IntegrityStatus
│       ├── IO\                     # IDiskDevice, PhysicalDiskDevice, FileDiskDevice, PartitionScanner, DriveEnumerator
│       ├── Parser\                 # ApfsContainer, ApfsVolume, ApfsBTree, ApfsObjectMap, ApfsInode
│       ├── SafeGuard\              # ApfsSafetyGuard, CoWBlockManager
│       ├── Structs\                # APFSバイナリ構造体・定数
│       └── Vfs\                    # ApfsDokanOperations, ApfsMountManager
├── tests\
│   └── KanoAyuApfsMount.Tests\     # xUnit単体テストプロジェクト
├── docs\                           # ドキュメント一式
├── KanoAyuApfsMount.slnx           # ソリューションファイル
└── Readme.txt                      # アプリ配布用説明書
```
