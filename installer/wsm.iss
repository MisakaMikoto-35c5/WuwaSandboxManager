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

[Code]
const
  AgentServiceName = 'WsmAgent';

function InitializeSetup(): Boolean;
begin
  Result := IsAdmin;
  if not Result then
    MsgBox('Windows Sandbox Manager must be installed with administrator privileges.',
      mbError, MB_OK);
end;

function InitializeUninstall(): Boolean;
begin
  Result := IsAdmin;
  if not Result then
    MsgBox('Windows Sandbox Manager must be uninstalled with administrator privileges.',
      mbError, MB_OK);
end;

{ Stop an agent left by a previous version. The new CLI waits for the service
  to stop; the sc.exe fallback covers upgrades from versions that predate the
  tray/service work. }
procedure StopExistingAgent();
var
  ResultCode: Integer;
begin
  if FileExists(ExpandConstant('{app}\bin\wsm.exe')) then
    Exec(ExpandConstant('{app}\bin\wsm.exe'), 'service stop',
      ExpandConstant('{app}\bin'), SW_HIDE, ewWaitUntilTerminated, ResultCode)
  else
    Exec('sc.exe', 'stop WsmAgent', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  ResultCode: Integer;
begin
  StopExistingAgent();
  { Give the old service/tray a moment to release the executable before the
    file copy; the post-install --force pass can then recreate the service. }
  Exec('cmd.exe', '/c ping -n 4 127.0.0.1 >nul', '',
    SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Result := '';
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  ResultCode: Integer;
begin
  if CurStep = ssPostInstall then
  begin
    if (not Exec(ExpandConstant('{app}\bin\wsm.exe'), 'service install --force',
        ExpandConstant('{app}\bin'), SW_HIDE, ewWaitUntilTerminated, ResultCode))
       or (ResultCode <> 0) then
      RaiseException('Failed to install the WsmAgent service. Run ' +
        '{app}\bin\wsm.exe service install --force from an elevated prompt for details.');

    if (not Exec(ExpandConstant('{app}\bin\wsm.exe'), 'service start',
        ExpandConstant('{app}\bin'), SW_HIDE, ewWaitUntilTerminated, ResultCode))
       or (ResultCode <> 0) then
      RaiseException('The WsmAgent service was installed but could not be started. ' +
        'Run sc.exe start WsmAgent from an elevated prompt.');
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  ResultCode: Integer;
begin
  if CurUninstallStep = usUninstall then
  begin
    Exec(ExpandConstant('{app}\bin\wsm.exe'), 'service stop',
      ExpandConstant('{app}\bin'), SW_HIDE, ewWaitUntilTerminated, ResultCode);
    Exec(ExpandConstant('{app}\bin\wsm.exe'), 'service uninstall',
      ExpandConstant('{app}\bin'), SW_HIDE, ewWaitUntilTerminated, ResultCode);
    Exec('taskkill.exe', '/F /IM Wsm.Service.Host.exe', '',
      SW_HIDE, ewWaitUntilTerminated, ResultCode);
  end;
end;
