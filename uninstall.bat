@echo off
chcp 932 > nul
echo ===================================================
echo   KanoAyu APFS Mount 螳悟・繧｢繝ｳ繧､繝ｳ繧ｹ繝医・繝ｫ
echo ===================================================
echo.

:: 邂｡逅・・ｨｩ髯舌メ繧ｧ繝・け
net session >nul 2>&1
if %errorLevel% neq 0 (
    echo [繧ｨ繝ｩ繝ｼ] 邂｡逅・・→縺励※螳溯｡後＠縺ｦ縺上□縺輔＞縲・    echo 蜿ｳ繧ｯ繝ｪ繝・け縺励※縲檎ｮ｡逅・・→縺励※螳溯｡後阪ｒ驕ｸ謚槭＠縺ｦ縺上□縺輔＞縲・    pause
    exit /b 1
)

echo [1/4] 繧｢繝励Μ繧ｱ繝ｼ繧ｷ繝ｧ繝ｳ繧堤ｵゆｺ・＠縺ｦ縺・∪縺・..
taskkill /f /im KanoAyuApfsMount.App.exe > nul 2>&1

echo.
echo [2/4] 繝励Ο繧ｰ繝ｩ繝繝輔ぃ繧､繝ｫ繧貞炎髯､縺励※縺・∪縺・..
if exist "C:\Program Files\KanoAyu APFS Mount" (
    rd /s /q "C:\Program Files\KanoAyu APFS Mount"
    echo   -> C:\Program Files\KanoAyu APFS Mount 繧貞炎髯､縺励∪縺励◆縲・)

echo.
echo [3/4] 繧ｷ繝ｧ繝ｼ繝医き繝・ヨ繧貞炎髯､縺励※縺・∪縺・..
if exist "%APPDATA%\Microsoft\Windows\Start Menu\Programs\縺九・縺ゅｆTools\KanoAyu APFS Mount.lnk" (
    del /f /q "%APPDATA%\Microsoft\Windows\Start Menu\Programs\縺九・縺ゅｆTools\KanoAyu APFS Mount.lnk"
    echo   -> 繧ｹ繧ｿ繝ｼ繝医Γ繝九Η繝ｼ繧ｷ繝ｧ繝ｼ繝医き繝・ヨ繧貞炎髯､縺励∪縺励◆縲・)

echo.
echo [4/4] 險ｭ螳壹♀繧医・繝ｬ繧ｸ繧ｹ繝医Μ繧貞炎髯､縺励※縺・∪縺・..
if exist "%APPDATA%\KanoAyuApfsMount" rd /s /q "%APPDATA%\KanoAyuApfsMount"
reg delete "HKCU\Software\KanoAyuTools\KanoAyuApfsMount" /f > nul 2>&1

echo.
echo 繧｢繝ｳ繧､繝ｳ繧ｹ繝医・繝ｫ縺梧ｭ｣蟶ｸ縺ｫ螳御ｺ・＠縺ｾ縺励◆・・pause