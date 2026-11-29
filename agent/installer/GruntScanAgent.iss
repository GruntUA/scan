; Ґрунт Сканер — installer. Two modes (Inno Setup's own choice dialog):
;   all users (admin): Program Files, autostart for everyone in HKLM — the IT way;
;   only me (no admin): %LOCALAPPDATA%\Programs, autostart in HKCU — the tray can turn it off.
; Framework-dependent agent: .NET Desktop Runtime 10 and ASP.NET Core Runtime 10 (x64) must be there.
;
; Build (Windows, Inno Setup 6.4+ or 7), after `dotnet publish` into ..\out\win-x64:
;   iscc /DAppVersion=0.1.0 installer\GruntScanAgent.iss
; Deploy silently (Intune, PDQ, GPO startup script) — all users by default, /CURRENTUSER for only me:
;   GruntScanAgent-0.1.0-x64.exe /VERYSILENT /SUPPRESSMSGBOXES /NORESTART
; Exit code 1 without the runtimes.

#ifndef AppVersion
  #error Pass the version: iscc /DAppVersion=<version>
#endif
#ifndef SourceDir
  ; `dotnet publish` output, relative to this script.
  #define SourceDir "..\out\win-x64"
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
UninstallDisplayName=Ґрунт Сканер
OutputDir=Output
OutputBaseFilename=GruntScanAgent-{#AppVersion}-x64
Compression=lzma2
SolidCompression=yes
WizardStyle=modern

[Languages]
Name: "uk"; MessagesFile: "compiler:Languages\Ukrainian.isl"

[InstallDelete]
; DLLs a previous version had and this one does not.
Type: files; Name: "{app}\*.dll"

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
// Global .NET install: InstallLocation from the registry (32-bit view, as the .NET installers
// write it), else Program Files\dotnet. Any 10.x satisfies the agent (rollForward: Minor).
function HasRuntime(const Framework: String): Boolean;
var
  Root: String;
  FindRec: TFindRec;
begin
  if not RegQueryStringValue(HKLM32, 'SOFTWARE\dotnet\Setup\InstalledVersions\x64', 'InstallLocation', Root) then
    Root := ExpandConstant('{commonpf64}\dotnet');
  Result := FindFirst(AddBackslash(Root) + 'shared\' + Framework + '\10.*', FindRec);
  if Result then
    FindClose(FindRec);
end;

function InitializeSetup(): Boolean;
var
  Missing: String;
begin
  Missing := '';
  if not HasRuntime('Microsoft.WindowsDesktop.App') then
    Missing := Missing + #13#10 + '• .NET Desktop Runtime 10 (x64)';
  if not HasRuntime('Microsoft.AspNetCore.App') then
    Missing := Missing + #13#10 + '• ASP.NET Core Runtime 10 (x64)';
  Result := Missing = '';
  if Result then
    Exit;
  // The runtimes install only for the whole machine: without admin rights, it's IT's job.
  if IsAdminInstallMode then
    Missing := 'Спершу встановіть:' + Missing + #13#10#13#10 + 'https://dotnet.microsoft.com/download/dotnet/10.0'
  else
    Missing := 'На комп''ютері немає:' + Missing + #13#10#13#10 +
      'Їх ставлять з правами адміністратора — зверніться до IT або запустіть інсталятор від адміністратора.';
  SuppressibleMsgBox(Missing, mbCriticalError, MB_OK, IDOK);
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
