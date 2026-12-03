# KanoAyu APFS Mount 仕様書

## 1. モジュール仕様

### 1.1 Core モジュール (`KanoAyuApfsMount.Core`)

#### 1.1.1 `Fletcher64`
- **概要**: APFSの全オブジェクトヘッダーに付与される 64-bit Fletcher チェックサムを計算・検証。
- **メソッド**:
  - `ulong Calculate(ReadOnlySpan<byte> blockData)`: 4096バイト等のブロックデータからチェックサムを算出。
  - `bool VerifyBlock(ReadOnlySpan<byte> blockData)`: ヘッダー内のチェックサムと実データを比較検証。

#### 1.1.2 `ApfsContainer` & `ApfsVolume`
- **概要**: APFSコンテナ（NXSB）およびボリューム（APFS）のバイナリ構造をパース。
- **プロパティ**:
  - `ContainerUuid`, `VolumeUuid`: GUID
  - `TotalBlocks`, `AllocatedBlocks`, `FreeBlocks`: 容量情報
  - `IncompatibleFeatures`: 非互換フラグ
  - `IsEncrypted`: 暗号化状態
- **メソッド**:
  - `ApfsInode? FindInodeByPath(string path)`: パス文字列からInodeメタデータを解決。
  - `int ReadFileData(ApfsInode inode, long offset, Span<byte> buffer)`: エクステント情報からブロック実データを読み出し。

#### 1.1.3 `ApfsSafetyGuard` & `CoWBlockManager`
- **破損防止ロジック**:
  1. `ValidateWriteSafety()`:
     - コンテナ破損チェック
     - `IncompatibleFeatures != 0` の場合は強制Read-Only
     - 暗号化ボリュームは書き込み遮断
     - 空きブロック残量検証
  2. `CoWBlockManager`:
     - 変更ブロックをバッファにステージング
     - コミット時に Fletcher64 を再計算して安全に書き込み・フラッシュ

#### 1.1.4 `ApfsMountManager` & `ApfsDokanOperations`
- **概要**: DokanNet 2.3 を通じて Windows の I/O リクエストを APFS 操作に変換。
- **対応操作**:
  - ファイル/ディレクトリ一覧取得 (`FindFiles`, `FindFilesWithPattern`)
  - ファイル属性・サイズ取得 (`GetFileInformation`, `GetVolumeInformation`, `GetDiskFreeSpace`)
  - ファイル読み取り (`ReadFile`)
  - キャッシュフラッシュ & 安全なアンマウント (`FlushFileBuffers`, `Unmounted`)

---

## 2. GUI アプリケーション仕様 (`KanoAyuApfsMount.App`)

### 2.1 メイン画面構成
- **ツールバー**:
  - ドライブ再スキャン (`ScanDrivesCommand`)
  - ディスクイメージ手動選択 (`OpenDiskImageCommand`)
  - ドライブレター選択コンボボックス (利用可能な空きレター `D:` ~ `Z:` を自動検出)
  - 動作モード選択 (`ReadOnly` / `ReadWriteSafe`)
  - 「マウント開始」「安全にアンマウント」「エクスプローラーで開く」
- **ボリューム一覧ペイン**:
  - 検出された APFS ボリュームのカード表示（名称、容量、UUID、暗号化、マウント状態）
- **タブコンテンツ**:
  - **内蔵APFSファイルブラウザー**: ディレクトリ階層探索、Windowsローカルへのファイル抽出
  - **リアルタイムログ**: I/O 操作履歴、警告、エラー、チェックサム結果表示
- **ステータスバー**:
  - セーフガード稼働状態、現在のマウント状況
