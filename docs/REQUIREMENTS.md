# KanoAyu APFS Mount v2.0.2 要件定義書

## 1. 背景と目的
旧バージョン (v1.x) では、特定物理ブロック範囲のハードコード、Volume OMAP 仮想 OID 解決の欠落、`j_inode_val_t` 拡張フィールド (`DSTREAM`) 未解析によるファイルサイズ切り上げ破損、および `DokanNet 2.3` と非互換な旧ドライバ (`v2.1.0`) の案内により、実機 APFS ドライブを正常にマウント・読み取りできない課題が存在した。

本プロジェクト (v2.0.0) では、**Apple File System (APFS) 公式リファレンス仕様に完全準拠したコアエンジンをゼロからフルスクラッチで再設計**し、大容量の実機 APFS ドライブを高速・正確かつ物理破損リスクゼロでマウント・閲覧・抽出できる Windows デスクトップアプリケーションを実現する。

---

## 2. 機能要件

### 2.1 ストレージ・パーティション検出要件
- 接続中の物理ディスク (`\\.\PhysicalDriveX`) を自動列挙し、`IOCTL_DISK_GET_DRIVE_LAYOUT_EX` および手動 GPT 解析（512B / 4096B セクタ両対応）によって APFS パーティション GUID (`7C3457EF-0000-11AA-AA11-00306543ECAC`) と `NXSB` スーパーブロックを正確に識別すること。
- ディスクイメージファイル (`.img`, `.raw`, `.dmg`, `.bin`) の直接オープンに対応し、圧縮形式 UDIF DMG (`koly` トレーラー) の場合は分かりやすい案内メッセージを表示すること。

### 2.2 APFS ファイルシステム解析要件
- **チェックポイント追跡**: Checkpoint Descriptor Ring を走査し、`Fletcher-64` チェックサム検証に合格する最新トランザクション (`o_xid`) の `nx_superblock_t` を選択すること。
- **Ephemeral Spaceman 容量算出**: `checkpoint_map_phys_t` を介して Ephemeral Spaceman オブジェクトを解決し、`SD_MAIN.sm_free_count` から正確な空き容量を取得すること。
- **多段 OMAP & オンデマンド FS B-Tree 検索**: 全ブロック総当たりスキャンを廃止し、Container OMAP / Volume OMAP B-Tree と File-System B-Tree を `O(log N)` 二分探索でオンデマンド解決すること。
- **正確なファイル属性・実データ復元**:
  - `j_inode_val_t` (92 bytes) および `xf_blob_t` (`INO_EXT_TYPE_DSTREAM`, `INO_EXT_TYPE_NAME`) から 1 バイト単位で正確なファイルサイズを復元すること。
  - クローンファイル対応のため `inode.PrivateId` をキーとして `APFS_TYPE_FILE_EXTENT` を解決すること。
  - スパースホール（未割当論理ギャップおよび `phys_block_num == 0`）を正確にゼロ埋めすること。
  - macOS 透過圧縮 (`UF_COMPRESSED` / `com.apple.decmpfs`: Zlib Type 3/4, LZVN Type 7/8) を自動展開すること。
  - macOS の UTF-8 NFD ファイル名を Windows 標準の NFC (`NormalizationForm.FormC`) へ正規化し、Windows 禁止文字を安全に置換すること。
  - FileVault 等の暗号化ボリューム (`APFS_FS_UNENCRYPTED` 未設定) を安全に検知しロック状態を表示すること。

### 2.3 Windows VFS ドライブマウント要件
- `DokanNet 2.3.0.3` と互換性のある公式 `Dokan v2.3.1.1000` ランタイムと連携し、未使用ドライブレター (`D:`〜`Z:`) にマウントできること。
- 公式 MSI ダウンロード時は必ず **SHA-256 ハッシュ検証**を行い、改ざんや破損のあるインストーラーを実行しないこと。
- マウント完了コールバック (`Mounted`) と OS 上のディレクトリ認識 (`Directory.Exists`) を確認してからマウント成功を通知すること。
- **2つの安全なマウントモード**:
  1. **読み取り専用モード（デフォルト・推奨）**: `DokanOptions.WriteProtection` による完全読み取り専用マウント。
  2. **仮想書き込みオーバーレイモード（非破壊 R/W）**: 物理ドライブには一切書き込まず、`%LOCALAPPDATA%\KanoAyuApfsMount\Overlays\<VolumeUUID>\` に変更差分を保存するサンドボックス R/W マウント。

### 2.4 内蔵 APFS エクスプローラー & ストリーミング抽出要件
- Dokan ドライバ未導入環境でもアプリ内でフォルダ階層移動（戻る / 上へ / ルート / 更新）、隠しファイル表示切替、キーワード検索ができ、仮想書き込みオーバーレイ上の新規フォルダ・ファイルも統合表示できること。
- 512KB チャンクのストリーミング I/O により、数 GB〜数十 GB の巨大ファイルやフォルダ階層全体でもメモリを圧迫せずローカルへ抽出（進捗・キャンセル対応）できること。

### 2.5 ユーザビリティ・スタートアップ起動要件
- 1080p / 150% DPI スケーリング等のノート PC 環境でもタスクバーからはみ出さないコンパクトな初期ウィンドウ (`960x580`) と自動画面収まり調整・リサイズ可能な2ペインを備えること。
- 管理者権限アプリを Windows ログオン時に UAC ブロックされず起動できる、タスクスケジューラ連携の「Windows 起動時に自動起動」オプションを提供すること。
- エクスプローラー・タスクバー・インストーラーで視認性の高いマルチ解像度特製アプリアイコンを備えること。

---

## 3. 非機能・品質要件
- **物理ディスク絶対保護**: `PhysicalDiskDevice` は OS API `CreateFile` に対して `GENERIC_READ` のみを要求し、物理セクタ書き込みコードを一切持たないこと。
- **対象環境**: Windows 10 / 11 (x64, ARM64), .NET 10.0 (`net10.0-windows`), WPF。
- **コーディング規約**: アローアンチパターン回避、早期リターン、簡潔な関数名（30文字未満）、フラグ引数における `bool` 排除と `enum` 使用、論理ブロック間の空行徹底。
