@echo off
chcp 932 > nul
echo ===================================================
echo   KanoAyu APFS Mount 險ｭ螳壹Μ繧ｻ繝・ヨ
echo ===================================================
echo.

echo [1/2] 險ｭ螳壹ヵ繧｡繧､繝ｫ繧貞炎髯､縺励※縺・∪縺・..
if exist "%APPDATA%\KanoAyuApfsMount" (
    rd /s /q "%APPDATA%\KanoAyuApfsMount"
    echo   -> 險ｭ螳壹ヵ繧ｩ繝ｫ繝繝ｼ繧貞炎髯､縺励∪縺励◆縲・) else (
    echo   -> 險ｭ螳壹ヵ繧ｩ繝ｫ繝繝ｼ縺ｯ蟄伜惠縺励∪縺帙ｓ縺ｧ縺励◆縲・)

echo.
echo [2/2] 繝ｬ繧ｸ繧ｹ繝医Μ險ｭ螳壹ｒ蜑企勁縺励※縺・∪縺・..
reg delete "HKCU\Software\KanoAyuTools\KanoAyuApfsMount" /f > nul 2>&1
if %ERRORLEVEL% equ 0 (
    echo   -> 繝ｬ繧ｸ繧ｹ繝医Μ險ｭ螳壹ｒ蜑企勁縺励∪縺励◆縲・) else (
    echo   -> 繝ｬ繧ｸ繧ｹ繝医Μ險ｭ螳壹・蟄伜惠縺励∪縺帙ｓ縺ｧ縺励◆縲・)

echo.
echo 險ｭ螳壹・繝ｪ繧ｻ繝・ヨ縺悟ｮ御ｺ・＠縺ｾ縺励◆・・pause