@echo off
chcp 932 > nul
echo =========================================================
echo   KanoAyu APFS Mount v2.0.0 設定・オーバーレイ初期化
echo =========================================================
echo.

echo [1/3] ユーザー設定ファイルを削除しています...
if exist "%APPDATA%\KanoAyuApfsMount" (
    rd /s /q "%APPDATA%\KanoAyuApfsMount"
    echo   -^> %APPDATA%\KanoAyuApfsMount を削除しました。
) else (
    echo   -^> 設定フォルダーは存在しませんでした。
)

echo.
echo [2/3] 仮想書き込みオーバーレイ差分を削除しています...
if exist "%LOCALAPPDATA%\KanoAyuApfsMount" (
    rd /s /q "%LOCALAPPDATA%\KanoAyuApfsMount"
    echo   -^> %LOCALAPPDATA%\KanoAyuApfsMount を削除しました。
) else (
    echo   -^> オーバーレイフォルダーは存在しませんでした。
)

echo.
echo [3/3] レジストリ設定を削除しています...
reg delete "HKCU\Software\KanoAyuTools\KanoAyuApfsMount" /f > nul 2>&1
if %ERRORLEVEL% equ 0 (
    echo   -^> HKCU\Software\KanoAyuTools\KanoAyuApfsMount を削除しました。
) else (
    echo   -^> レジストリ設定は存在しませんでした。
)

echo.
echo 設定およびオーバーレイのリセットが完了しました！
pause