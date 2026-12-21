@echo off
chcp 932 > nul
echo =========================================================
echo   KanoAyu APFS Mount v2.0.2 完全アンインストール
echo =========================================================
echo.

net session > nul 2>&1
if %ERRORLEVEL% neq 0 (
    echo [エラー] 管理者権限が必要です。
    echo このバッチファイルを右クリックし「管理者として実行」してください。
    pause
    exit /b 1
)

echo [1/5] アプリケーションを終了しています...
taskkill /f /im KanoAyuApfsMount.App.exe > nul 2>&1

echo.
echo [2/5] 自動起動タスク（タスクスケジューラ）を削除しています...
schtasks /Delete /TN "KanoAyuApfsMount_AutoStart" /F > nul 2>&1

echo.
echo [3/5] プログラム本体を削除しています...
if exist "C:\Program Files\KanoAyu APFS Mount\unins000.exe" (
    "C:\Program Files\KanoAyu APFS Mount\unins000.exe" /VERYSILENT /NORESTART
)
if exist "C:\Program Files\KanoAyu APFS Mount" (
    rd /s /q "C:\Program Files\KanoAyu APFS Mount"
    echo   -^> C:\Program Files\KanoAyu APFS Mount を削除しました。
) else (
    echo   -^> インストール先フォルダーは既に削除済みです。
)

echo.
echo [4/5] スタートメニューショートカットを削除しています...
if exist "%APPDATA%\Microsoft\Windows\Start Menu\Programs\かのあゆTools\KanoAyu APFS Mount.lnk" (
    del /f /q "%APPDATA%\Microsoft\Windows\Start Menu\Programs\かのあゆTools\KanoAyu APFS Mount.lnk"
    echo   -^> かのあゆTools ショートカットを削除しました。
) else (
    echo   -^> ショートカットは存在しませんでした。
)

echo.
echo [5/5] 設定・オーバーレイ・レジストリを削除しています...
if exist "%APPDATA%\KanoAyuApfsMount" rd /s /q "%APPDATA%\KanoAyuApfsMount"
if exist "%LOCALAPPDATA%\KanoAyuApfsMount" rd /s /q "%LOCALAPPDATA%\KanoAyuApfsMount"
reg delete "HKCU\Software\KanoAyuTools\KanoAyuApfsMount" /f > nul 2>&1

echo.
echo KanoAyu APFS Mount のアンインストールが完了しました！
pause