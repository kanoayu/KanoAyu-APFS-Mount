# KanoAyu APFS Mount v2.0.3 設定ファイル・登録レジストリ仕様書

本ドキュメントでは、「KanoAyu APFS Mount」が使用するインストール先、設定ファイル、ローカルキャッシュ／オーバーレイ領域、およびレジストリキーの仕様を定義する。

---

## 1. インストール先・ショートカット配置

| 項目 | パス | 説明 |
|---|---|---|
| **アプリ本体配置先** | `C:\Program Files\KanoAyu APFS Mount` | 実行ファイル (`KanoAyuApfsMount.App.exe`)、DLL、ドキュメント、管理バッチ一式 |
| **スタートメニュー** | `C:\Users\kanon\AppData\Roaming\Microsoft\Windows\Start Menu\Programs\かのあゆTools\KanoAyu APFS Mount.lnk` | 「かのあゆTools」フォルダー内の起動ショートカット |

---

## 2. 設定ファイル・オーバーレイデータ保存先

| 項目 | パス | 説明 |
|---|---|---|
| **ユーザー設定ファイル** | `%APPDATA%\KanoAyuApfsMount\settings.json` | 優先ドライブレター (`PreferredDriveLetter`)、既定マウントモード (`DefaultMountMode`)、隠しファイル表示設定 (`HiddenItemPolicy`)、前回開いたイメージフォルダパスを JSON 形式で保存 |
| **仮想書き込みオーバーレイ** | `%LOCALAPPDATA%\KanoAyuApfsMount\Overlays\<VolumeUUID>\` | 「仮想書き込みオーバーレイ」モード使用時の変更ファイル (`files\`) および削除状態 (`overlay_state.json`) の保存先 |
| **一時インストーラー** | `%TEMP%\Dokan_x64.msi` または `Dokan_ARM64.msi` | Dokan 2 ワンクリック導入時のみ一時作成され、導入完了後に自動削除される |

---

## 3. 登録・参照レジストリ情報

| レジストリキー | 値の名前 (型) | 用途・操作種別 |
|---|---|---|
| `HKEY_CURRENT_USER\Software\KanoAyuTools\KanoAyuApfsMount` | `Version` (`REG_SZ`)<br>`PreferredDriveLetter` (`REG_SZ`)<br>`DefaultMountMode` (`REG_SZ`)<br>`HiddenItemPolicy` (`REG_SZ`)<br>`StartupOption` (`REG_SZ`)<br>`LastUpdatedUtc` (`REG_SZ`) | アプリのバージョン・ユーザー設定・自動起動状態の同期記録（`reset_settings.bat` / `uninstall.bat` で完全削除） |
| `HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{8F4B9E2A-7C34-4E11-AA11-00306543ECAC}_is1` | Inno Setup 標準アンインストール情報 | Inno Setup インストーラー経由でインストールした場合に登録され、アンインストール時に自動削除される |

---

## 4. Windows タスクスケジューラ登録情報（自動起動オプション）

本アプリは物理ドライブ読み取りのため管理者権限 (`requireAdministrator`) が必要なため、Windows ログオン時に UAC でブロックされないよう、自動起動オプション有効時のみタスクスケジューラへ登録する。

| 項目 | 内容 |
|---|---|
| **タスク名** | `\KanoAyuApfsMount_AutoStart` |
| **トリガー** | 現在ユーザーのログオン時（5秒遅延） |
| **実行レベル** | 最高特権 (`TASK_RUNLEVEL_HIGHEST`)、バッテリー動作時も許可、実行時間無制限 (`PT0S`) |
| **実行コマンド** | `C:\Program Files\KanoAyu APFS Mount\KanoAyuApfsMount.App.exe --startup`（ウィンドウ非表示・タスクトレイ常駐起動） |
| **削除方法** | アプリ内「🚀 自動起動」チェックを外す、または `reset_settings.bat` / `uninstall.bat` / アンインストーラー実行で自動削除 |

---

## 5. リセット・アンインストール用バッチファイル（Shift-JIS / CP932）

- **`reset_settings.bat`**:
  - `%APPDATA%\KanoAyuApfsMount`（設定 JSON）の削除
  - `%LOCALAPPDATA%\KanoAyuApfsMount`（仮想書き込みオーバーレイ差分）の削除
  - `HKCU\Software\KanoAyuTools\KanoAyuApfsMount` レジストリキーの削除
  - タスクスケジューラ `KanoAyuApfsMount_AutoStart` の削除
- **`uninstall.bat`（要管理者権限）**:
  - 実行中の `KanoAyuApfsMount.App.exe` プロセス停止
  - タスクスケジューラ `KanoAyuApfsMount_AutoStart` の削除
  - Inno Setup アンインストーラー (`unins000.exe`) が存在する場合はサイレント実行、および `C:\Program Files\KanoAyu APFS Mount` フォルダーの完全削除
  - `%APPDATA%\Microsoft\Windows\Start Menu\Programs\かのあゆTools\KanoAyu APFS Mount.lnk` ショートカット削除
  - 上記設定ファイル・オーバーレイ領域・レジストリキーの完全削除
