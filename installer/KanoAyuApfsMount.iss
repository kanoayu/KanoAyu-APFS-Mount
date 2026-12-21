; Inno Setup 6 Script for KanoAyu APFS Mount v2.0.2
#define MyAppName "KanoAyu APFS Mount"
#define MyAppVersion "2.0.3"
#define MyAppPublisher "KanoAyu / Hiyorin"
#define MyAppExeName "KanoAyuApfsMount.App.exe"
#define MyStartMenuGroup "かのあゆTools"
#define MyAutoStartTask "KanoAyuApfsMount_AutoStart"

[Setup]
AppId={{8F4B9E2A-7C34-4E11-AA11-00306543ECAC}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyStartMenuGroup}
DisableProgramGroupPage=yes
LicenseFile=..\LICENSE
InfoBeforeFile=..\Readme.txt
SetupIconFile=..\src\KanoAyuApfsMount.App\Assets\app.ico
OutputDir=..\dist
OutputBaseFilename=KanoAyuApfsMount_Setup_v{#MyAppVersion}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
UninstallDisplayIcon={app}\{#MyAppExeName}

[Languages]
Name: "japanese"; MessagesFile: "compiler:Languages\Japanese.isl"

[Tasks]
Name: "desktopicon"; Description: "デスクトップにショートカットを作成する"; GroupDescription: "追加タスク:"; Flags: unchecked
Name: "autostart"; Description: "Windows 起動時にタスクトレイ常駐（非表示）で自動起動する"; GroupDescription: "追加タスク:"; Flags: unchecked

[Files]
Source: "..\publish\win-x64\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\Readme.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\LICENSE"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\reset_settings.bat"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\uninstall.bat"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\docs\*"; DestDir: "{app}\docs"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{userprograms}\{#MyStartMenuGroup}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"; IconFilename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"; IconFilename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "schtasks.exe"; Parameters: "/Create /TN ""{#MyAutoStartTask}"" /TR ""\""{app}\{#MyAppExeName}\"" --startup"" /SC ONLOGON /RL HIGHEST /F"; Flags: runhidden waituntilterminated; Tasks: autostart
Filename: "{app}\{#MyAppExeName}"; Description: "{#MyAppName} を起動する"; Flags: nowait postinstall skipifsilent runascurrentuser

[UninstallRun]
Filename: "schtasks.exe"; Parameters: "/Delete /TN ""{#MyAutoStartTask}"" /F"; Flags: runhidden waituntilterminated; RunOnceId: "RemoveAutoStartTask"

[UninstallDelete]
Type: filesandordirs; Name: "{userappdata}\KanoAyuApfsMount"
Type: filesandordirs; Name: "{localappdata}\KanoAyuApfsMount"
