# KanoAyu APFS Mount v2.0.3 詳細仕様書

## 1. APFS コアエンジン仕様 (`KanoAyuApfsMount.Core`)

### 1.1 ディスク I/O およびキャッシュ層 (`IO`)
- **`PhysicalDiskDevice`**:
  - Win32 `CreateFile` を `GENERIC_READ (0x80000000)`、`FILE_SHARE_READ | FILE_SHARE_WRITE` でオープン。
  - `IOCTL_DISK_GET_DRIVE_GEOMETRY_EX` の offset 20 (`BytesPerSector`) と offset 24 (`DiskSize`) から物理ジオメトリを取得。
  - `ArrayPool<byte>.Shared` を用いたセクタ境界アライン読み取りを実装し、生ディスクへの書き込み手段を物理的に排除。
- **`BlockCache`**:
  - コンテナの `BlockSize`（標準 4,096 Bytes）単位で最大 4,096 ブロック（16 MB）を保持するスレッドセーフ LRU キャッシュ。
  - OMAP および FS B-Tree の上位ノードをメモリ上に保持し、HDD におけるランダムシークを最小化する。

### 1.2 コンテナ & チェックポイント解析 (`ApfsContainer`)
1. パーティション先頭（Block 0）の `nx_superblock_t` (`Magic == "NXSB"`) を検証。
2. `nx_xp_desc_base` (offset 112) から `nx_xp_desc_blocks` (offset 104) ブロック分の Checkpoint Descriptor Ring を走査し、`Fletcher64.VerifyBlock` が真となる最大 `o_xid` (offset 16) のスーパーブロックをアクティブとして採用。
3. `nx_xp_desc_index` (offset 136) と `nx_xp_desc_len` (offset 140) から `checkpoint_map_phys_t` (`ObjType == 0x0C`) を解析し、Ephemeral OID → 物理ブロック番号マップを構築。
4. `nx_spaceman_oid` (offset 152) を解決して `spaceman_phys_t` の offset 72 (`SD_MAIN.sm_free_count`) から正確な空きブロック数を取得。
5. `nx_omap_oid` (offset 160) のコンテナ OMAP B-Tree を通じて `nx_fs_oid[]` (offset 184〜) の各ボリューム仮想 OID を物理ブロックへ変換し、`ApfsVolume` を初期化する。

### 1.3 OMAP & ファイルシステム B-Tree (`ApfsObjectMap`, `ApfsFsBTree`)
- **B-Tree ノード構造**:
  - `BTNODE_ROOT (0x0001)` 時は末尾 40 bytes の `btree_info_t` を除いた `BlockSize - 40` を値領域終端 (`valEnd`) とし、非ルートノードでは `BlockSize` を終端とする。
  - `BTNODE_FIXED_KV_SIZE (0x0004)` 時は 4 bytes TOC (`kvoff_t`)、可変長時は 8 bytes TOC (`kvloc_t`) を使用。
- **`ApfsObjectMap.TryResolve(targetOid, maxXid)`**:
  - `(oid < targetOid) || (oid == targetOid && xid <= maxXid)` を満たす最大キーを二分探索で選択し、`OMAP_VAL_DELETED (0x1)` でない物理アドレス `paddr` を解決。
- **`ApfsFsBTree.QueryRecords(targetObjId, targetRecType)`**:
  - キー先頭 8 bytes (`objId = hdr & 0x0FFFFFFFFFFFFFFFUL`, `recType = (hdr >> 60) & 0x0F`) に基づく二分探索＋範囲走査を行い、内部ノードの子仮想 OID を都度 Volume OMAP で物理ブロックへ変換してリーフを辿る。

### 1.4 ボリューム・Inode・透過圧縮 (`ApfsVolume`, `DecmpfsDecompressor`)
- **`apfs_superblock_t` 主要オフセット**:
  - `AllocBlocks`: 88, `OmapPhysBlock`: 128, `RootTreeVirtOid`: 136, `NumFiles`: 184, `NumDirectories`: 192, `VolumeUuid`: 240 (16B), `LastModTime`: 256, `FsFlags`: 264 (`& 0x01 == 0` で暗号化判定), `VolumeRole`: 696, `VolumeName`: 704 (256B UTF-8)。
- **`j_inode_val_t` & `xf_blob_t`**:
  - `ParentId` (0), `PrivateId` (8), 各種ナノ秒タイムスタンプ (16..48), `BsdFlags` (68), `Mode` (80, `ushort`), `UncompressedSize` (84)。
  - offset 92 以降の `xf_blob_t` を 8 バイト境界アライン (`(xSize + 7) & ~7`) で走査し、`INO_EXT_TYPE_DSTREAM (8)` から実ファイルサイズを取得。
- **ファイル読み取り**:
  - `UF_COMPRESSED (0x20)` 設定時は `com.apple.decmpfs` / `com.apple.ResourceFork` 拡張属性から Zlib (Type 3/4) および LZVN (Type 7/8) を自動デコード。
  - 通常ファイルは `inode.PrivateId` の `APFS_TYPE_FILE_EXTENT (0x8)` を二分探索し、スパースホールを `0x00` 埋めしつつ `inode.Size` で厳密にクランプして返却。

### 1.5 Dokan VFS & 仮想書き込みオーバーレイ (`Vfs`, `WriteOverlayStore`)
- `GetFileSecurity` では非昇格の Windows エクスプローラーからも書き込み・フォルダ作成ができるよう、`WorldSid (Everyone)` に対して `ReadWriteOverlay` 時は `FullControl`、`ReadOnly` 時は `ReadAndExecute` を許可する正式な `DirectorySecurity` / `FileSecurity` を返却する。
- `FindStreams` および `FindFilesWithPattern` は `DokanResult.NotImplemented` を返し、`dokan2.dll` ネイティブの Windows カーネル準拠ワイルドカードエンジン (`DokanIsNameInExpression`) を利用する。
- `MountMode.ReadWriteOverlay` 時はすべての作成・変更・リネーム・削除操作を `%LOCALAPPDATA%\KanoAyuApfsMount\Overlays\<VolumeUUID>\` に遅延 CoW ルーティングし、物理ディスクへの書き込みをゼロに保つ。

---

## 2. GUI アプリケーション仕様 (`KanoAyuApfsMount.App`)
- **初期ウィンドウ＆アイコン**: 初期サイズ `960x580`（最小 `780x480`）、起動時に `SystemParameters.WorkArea` の 90%×88% 以内へ自動収まり調整。マルチ解像度 (`256/64/48/32/16`) の特製アイコン (`Assets/app.ico`) を組み込み。
- **ヘッダー**: Windows 自動起動トグル（タスクスケジューラ `\KanoAyuApfsMount_AutoStart` 登録）、Dokan 2 (v2.3.1.1000) 稼働ステータス表示、ワンクリック導入ボタン、再スキャン、イメージオープン。
- **マウント制御バー**: 空きドライブレター選択 (`Z:`〜`D:`)、マウント方式選択（読み取り専用 / 仮想書き込みオーバーレイ）、マウント、解除、エクスプローラー起動、差分フォルダ表示・消去。
- **内蔵エクスプローラー**: 戻る / 上へ / ルート / 更新、隠し項目切替、インクリメンタル検索、**オーバーレイ差分フォルダ／ファイルの統合表示**、ファイル・フォルダ再帰ストリーミング保存（進捗バー・キャンセル対応）。
- **詳細診断タブ**: NXSB / Checkpoint XID / Spaceman / OMAP / APSB / Fletcher-64 検証結果の一覧表示。
- **スタートアップ非表示常駐 & タスクトレイ (`TrayIconService`, `App.xaml.cs`)**:
  - `--startup` / `--tray` / `--minimized` 引数で起動された場合、`MainWindow.Show()` を呼ばず完全非表示でタスクトレイに常駐。
  - `Shell_NotifyIconW` + `ExtractIconExW` + `uxtheme.dll` ダーク対応右クリックメニュー（表示／隠す／全ドライブアンマウント／終了）および `TaskbarCreated` 再登録を実装。
  - 名前付き Mutex + `EventWaitHandle` により二重起動を防止し、常駐中に再起動された場合は既存ウィンドウを前面表示。
  - 自動起動オンまたはマウント中に「×」ボタン／「📥 トレイ」を押した場合はトレイへ非表示格納。
- **終了時安全処理**: トレイメニュー「終了」または未マウント＋自動起動オフでの「×」時に非同期で全アンマウントと設定保存・トレイアイコン削除を実行。
