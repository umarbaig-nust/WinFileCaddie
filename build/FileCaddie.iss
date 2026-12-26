; Built by build/build-release.ps1, which passes AppVersion.

#ifndef AppVersion
  #error Run build/build-release.ps1 instead of compiling this file directly.
#endif

[Setup]
AppId={{0D7C4F1E-5B0A-4C57-9E0B-6A1C2F9D8E34}
AppName=FileCaddie
AppVersion={#AppVersion}
AppVerName=FileCaddie {#AppVersion}
AppPublisher=FileCaddie contributors
VersionInfoVersion={#AppVersion}
LicenseFile=..\LICENSE
; For the current user only, so no administrator rights are needed.
PrivilegesRequired=lowest
DefaultDirName={autopf}\FileCaddie
DisableProgramGroupPage=yes
DisableDirPage=auto
MinVersion=10.0.14393
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
SetupIconFile=..\src\FileCaddie.App\Resources\FileCaddie.ico
UninstallDisplayIcon={app}\FileCaddie.exe
WizardStyle=modern
Compression=lzma2/max
SolidCompression=yes
OutputDir=..\artifacts\release
OutputBaseFilename=FileCaddie-{#AppVersion}-setup

[Tasks]
Name: sendto; Description: "Show FileCaddie in the Explorer ""Send to"" menu"

[Files]
Source: "..\artifacts\app\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs

[Icons]
Name: "{autoprograms}\FileCaddie"; Filename: "{app}\FileCaddie.exe"
Name: "{usersendto}\FileCaddie"; Filename: "{app}\FileCaddie.exe"; Tasks: sendto

[UninstallDelete]
; The app can add this shortcut too, after an installation without it.
Type: files; Name: "{usersendto}\FileCaddie.lnk"

[Run]
Filename: "{app}\FileCaddie.exe"; Description: "{cm:LaunchProgram,FileCaddie}"; Flags: nowait postinstall skipifsilent

[Code]
{ Asks a running FileCaddie to exit. It refuses while the user wants a transfer to continue. }
function CloseRunningApp: Boolean;
var
  ExitCode: Integer;
begin
  if CheckForMutexes('Local\FileCaddie') and FileExists(ExpandConstant('{app}\FileCaddie.exe')) then
    Exec(ExpandConstant('{app}\FileCaddie.exe'), '--exit', '', SW_SHOWNORMAL, ewWaitUntilTerminated, ExitCode);
  Result := not CheckForMutexes('Local\FileCaddie');
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  if not CloseRunningApp then
    Result := 'FileCaddie is still running. Right-click its icon in the taskbar corner, choose Exit, and try again.';
end;

function InitializeUninstall: Boolean;
begin
  Result := CloseRunningApp;
  if not Result then
    SuppressibleMsgBox('FileCaddie is still running. Right-click its icon in the taskbar corner, choose Exit, and try again.',
      mbError, MB_OK, IDOK);
end;
