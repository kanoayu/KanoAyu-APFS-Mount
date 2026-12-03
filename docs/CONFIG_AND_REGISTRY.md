# KanoAyu APFS Mount 設定ファイル・レジストリ仕様書

本ドキュメントでは、「KanoAyu APFS Mount」が使用する設定ファイルパス、レジストリキー、キャッシュおよび一時ファイルの配置場所を定義・説明します。

---

## 1. インストール先および実行環境

| 項目 | パス / 場所 | 説明 |
|---|---|---|
| **プログラム配置先** | `C:\Program Files\KanoAyu APFS Mount` | アプリケーションバイナリ一式（実行ファイル、DLL、依存ライブラリ） |
| **スタートメニュー** | `C:\Users\%USERNAME%\AppData\Roaming\Microsoft\Windows\Start Menu\Programs\かのあゆTools\KanoAyu APFS Mount.lnk` | かのあゆToolsショートカット |

---

## 2. ユーザー設定・データファイル

| 項目 | パス / 場所 | 説明 |
|---|---|---|
| **ユーザー設定ディレクトリ** | `C:\Users\%USERNAME%\AppData\Roaming\KanoAyuApfsMount` | アプリケーションのユーザー設定（マウント履歴、設定値） |
| **ローカルキャッシュ / ログ** | `C:\Users\%USERNAME%\AppData\Local\KanoAyuApfsMount` | 実行時ログ、一時キャッシュデータ |
| **一時展開 / ダウンロード** | `C:\Users\%USERNAME%\AppData\Local\Temp\DokanSetup.exe` | Dokan 2 自動ダウンロード時の一時インストーラー |

---

## 3. レジストリ使用状況

本アプリケーションはポータブル性およびシステム安全性を重視し、システムレジストリへの不正なキー登録や改変は行いません。必要に応じて以下のキーのみを参照・使用します。

| レジストリパス | 目的 | 操作種別 |
|---|---|---|
| `HKEY_LOCAL_MACHINE\SOFTWARE\Dokan` | Dokan 2 ドライバのインストール状況・バージョンの確認 | 読み取り専用 |
| `HKEY_CURRENT_USER\Software\KanoAyu\KanoAyuApfsMount` | （将来的な）UIテーマ設定やドライブレター保存用キー | 読み取り / 書き込み（オプション） |

---

## 4. クリーンアップ & リセット

開発環境のテスト後やアンインストール時にシステムをクリーンな状態に戻すため、以下のバッチファイルがプロジェクト直下に用意されています：
- **`reset_settings.bat`**: ユーザー設定およびキャッシュ、一時ファイルを安全にリセット（初期化）
- **`uninstall.bat`**: `C:\Program Files` のアプリ本体、スタートメニューのショートカット、設定、キャッシュを完全削除
