; Ґрунт Сканер — installer. Two modes (Inno Setup's own choice dialog):
;   all users (admin): Program Files, autostart for everyone in HKLM — the IT way;
;   only me (no admin): %LOCALAPPDATA%\Programs, autostart in HKCU — the tray can turn it off.
; The agent runs on .NET Framework 4.8 — part of Windows 10 (1903+) and 11: nothing else to install.
;
; Build (Windows, Inno Setup 6.4+ or 7), after `dotnet publish` into ..\out\agent:
;   iscc /DAppVersion=0.1.0 installer\GruntScanAgent.iss
; Deploy silently (Intune, PDQ, GPO startup script) — all users by default, /CURRENTUSER for only me:
;   GruntScanAgent-0.1.0-x64.exe /VERYSILENT /SUPPRESSMSGBOXES /NORESTART
; Exit code 1 without .NET Framework 4.8 (old Windows 10 that was never updated).

#ifndef AppVersion
  #error Pass the version: iscc /DAppVersion=<version>
#endif
#ifndef SourceDir
  ; `dotnet publish` output, relative to this script.
  #define SourceDir "..\out\agent"
#endif

#define AppExe "GruntScanAgent.exe"

[Setup]
; Never change: upgrades find the installed copy by it.
AppId={{9D04B081-BB4F-44A9-AA83-65E1834172C7}
AppName=Ґрунт Сканер
AppVersion={#AppVersion}
AppPublisher=Ґрунт
VersionInfoVersion={#AppVersion}
; {autopf}, {autoprograms}, HKA follow the mode: Program Files/HKLM or the user's profile/HKCU.
DefaultDirName={autopf}\Grunt\ScanAgent
; Fixed folder: [InstallDelete] below clears old DLLs in it.
DisableDirPage=yes
DisableProgramGroupPage=yes
PrivilegesRequired=admin
; Without admin rights "only me" installs into the profile; upgrades keep the mode they were installed in.
PrivilegesRequiredOverridesAllowed=dialog commandline
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
; The agent is stopped by [Code], not by Restart Manager.
CloseApplications=no
UninstallDisplayIcon={app}\{#AppExe}
SetupIconFile=..\src\GruntScan.Agent.Windows\Assets\icon.ico
UninstallDisplayName=Ґрунт Сканер
OutputDir=Output
OutputBaseFilename=GruntScanAgent-{#AppVersion}-x64
Compression=lzma2
SolidCompression=yes
WizardStyle=modern

[Languages]
Name: "uk"; MessagesFile: "compiler:Languages\Ukrainian.isl"

[InstallDelete]
; DLLs a previous version had and this one does not; *.json — the .NET 10 builds' runtimeconfig/deps (0.1.x).
Type: files; Name: "{app}\*.dll"
Type: files; Name: "{app}\*.json"

[Files]
; Separate DLLs on purpose (NAPS2.Sdk is LGPL — they stay replaceable); NAPS2.Worker.exe — 32-bit TWAIN.
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "THIRD-PARTY-NOTICES.txt"; DestDir: "{app}"; Flags: ignoreversion

[Registry]
; Start with Windows. All users: HKLM, the tray menu only shows it (Autostart.IsManaged);
; only me: HKCU, the same value the tray menu turns on and off.
Root: HKA; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "GruntScanAgent"; ValueData: """{app}\{#AppExe}"""; Flags: uninsdeletevalue

[Icons]
Name: "{autoprograms}\Ґрунт Сканер"; Filename: "{app}\{#AppExe}"

[Run]
; Installed by hand: start it now for the person at the keyboard. Silent installs: at next logon.
Filename: "{app}\{#AppExe}"; Description: "Запустити Ґрунт Сканер"; Flags: nowait postinstall skipifsilent runasoriginaluser

[Code]
// .NET Framework 4.8 or later: Release >= 528040 (Microsoft's documented detection key).
function HasNetFx48(): Boolean;
var
  Release: Cardinal;
begin
  Result := RegQueryDWordValue(HKLM, 'SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full', 'Release', Release)
    and (Release >= 528040);
end;

function InitializeSetup(): Boolean;
begin
  Result := HasNetFx48;
  if Result then
    Exit;
  // Only a Windows 10 older than 1903 that never got updates; it installs for the whole machine.
  SuppressibleMsgBox('Потрібен .NET Framework 4.8 — він є у Windows 10 (з версії 1903) і Windows 11.' + #13#10#13#10 +
    'Оновіть Windows або встановіть його з правами адміністратора:' + #13#10 +
    'https://dotnet.microsoft.com/download/dotnet-framework/net48', mbCriticalError, MB_OK, IDOK);
end;

// Running agents (any session) hold the files. Without admin rights only the user's own are ended. First politely: WM_CLOSE to the hidden window —
// the agent quits on it; then end whatever is left (other users' sessions).
procedure StopAgent;
var
  Code: Integer;
begin
  if Exec(ExpandConstant('{sys}\taskkill.exe'), '/IM {#AppExe}', '', SW_HIDE, ewWaitUntilTerminated, Code)
     and (Code = 0) then
    Sleep(2000);
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM {#AppExe}', '', SW_HIDE, ewWaitUntilTerminated, Code);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  StopAgent;
  Result := '';
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usUninstall then
    StopAgent;
end;
