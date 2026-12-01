; Windows Sandbox Manager installer (Inno Setup 6+).
; Build from the repository root with:
;   ISCC.exe installer\wsm.iss
; The stage directory is produced by CI (see .github/workflows/ci.yml).

#define MyAppName "Windows Sandbox Manager"
#ifndef MyAppVersion
  #define MyAppVersion "0.1.0"
#endif
#define MyAppPublisher "WindowsSandboxManager"
#define MyAppExeName "Wsm.Ui.WinUI.exe"
#define StageDir "..\artifacts\stage"

[Setup]
AppId={{7B1B3C2E-9F4D-4B6A-9F7E-3D2E5C1A8B44}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={autopf}\WindowsSandboxManager
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
LicenseFile=..\LICENSE
OutputDir=..\artifacts\installer
OutputBaseFilename=wsm-setup-x64
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=admin
MinVersion=10.0.22000
UninstallDisplayIcon={app}\bin\ui\{#MyAppExeName}
CloseApplications=yes
RestartApplications=no

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Additional icons:"; Flags: unchecked

[Files]
Source: "{#StageDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\bin\ui\{#MyAppExeName}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\bin\ui\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\bin\ui\{#MyAppExeName}"; Description: "Launch {#MyAppName}"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
Type: filesandordirs; Name: "{app}\bin"
