; NewStart-Setup.exe, built by build.ps1 with Inno Setup 6:
;   ISCC.exe /DAppVersion=1.0.0 installer.iss
; It installs the single-file NewStart.exe from dist\ for the current user only, so it never
; asks for admin rights. The app's own updater runs it with /VERYSILENT, and it starts
; NewStart again when it is done.

#ifndef AppVersion
  #error Pass the version: ISCC.exe /DAppVersion=1.2.3 installer.iss
#endif

[Setup]
; Never change AppId: it is how a new version finds the one it replaces
AppId={{FC600E2F-C5A7-4327-9D30-59DAFCE6D744}
AppName=NewStart
AppVersion={#AppVersion}
AppVerName=NewStart {#AppVersion}
AppPublisher=Nvnx
AppPublisherURL=https://github.com/Nvnx/NewStart
AppSupportURL=https://github.com/Nvnx/NewStart
AppUpdatesURL=https://github.com/Nvnx/NewStart/releases
AppCopyright=Copyright (C) 2026 Nvnx. All rights reserved.
VersionInfoVersion={#AppVersion}
DefaultDirName={localappdata}\Programs\NewStart
DisableDirPage=yes
DisableProgramGroupPage=yes
DisableReadyPage=yes
PrivilegesRequired=lowest
LicenseFile=LICENSE.txt
OutputDir=dist
OutputBaseFilename=NewStart-Setup
SetupIconFile=NewStart\Resources\NewStart.ico
UninstallDisplayIcon={app}\NewStart.exe
UninstallDisplayName=NewStart
WizardStyle=modern
Compression=lzma2/max
SolidCompression=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
; NewStart is closed in PrepareToInstall below; the restart manager would only ask again
CloseApplications=no

[Tasks]
Name: "startup"; Description: "Start NewStart when I sign in"

[Files]
Source: "dist\NewStart.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "LICENSE.txt"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{userprograms}\NewStart"; Filename: "{app}\NewStart.exe"

[Registry]
; The same Run entry the app's own "Start when I sign in" writes. Only on a fresh install, so
; an update leaves it however the user has set it since.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; \
    ValueName: "NewStart"; ValueData: """{app}\NewStart.exe"""; Tasks: startup; Check: IsFreshInstall

[Run]
Filename: "{app}\NewStart.exe"; Description: "Start NewStart"; Flags: nowait postinstall skipifsilent
; An update from inside the app is silent: start the new version straight away
Filename: "{app}\NewStart.exe"; Flags: nowait; Check: WizardSilent

[Code]
const
  InstanceMutex     = 'Local\NewStart.SingleInstance';
  ExitEvent         = 'Local\NewStart.Exit';
  EVENT_MODIFY_STATE = $0002;

var
  FreshInstall: Boolean;

function OpenEvent(dwDesiredAccess: DWORD; bInheritHandle: BOOL; lpName: String): THandle;
  external 'OpenEventW@kernel32.dll stdcall';
function SetEvent(hEvent: THandle): BOOL;
  external 'SetEvent@kernel32.dll stdcall';
function CloseHandle(hObject: THandle): BOOL;
  external 'CloseHandle@kernel32.dll stdcall';

function InitializeSetup(): Boolean;
begin
  // Read before this setup writes its own entry
  FreshInstall := not RegKeyExists(HKCU,
    'Software\Microsoft\Windows\CurrentVersion\Uninstall\{FC600E2F-C5A7-4327-9D30-59DAFCE6D744}_is1');
  Result := True;
end;

function IsFreshInstall(): Boolean;
begin
  Result := FreshInstall;
end;

{ Asks a running NewStart to exit the way its tray Exit does, which hands the shell its
  Start window back. Only a copy that will not go in ten seconds is killed, and then
  --repair gives back anything it was holding. }
procedure CloseNewStart();
var
  Handle: THandle;
  Tries, Code: Integer;
  Exe: String;
begin
  if not CheckForMutexes(InstanceMutex) then Exit;

  Handle := OpenEvent(EVENT_MODIFY_STATE, False, ExitEvent);
  if Handle <> 0 then
  begin
    SetEvent(Handle);
    CloseHandle(Handle);
  end;

  Tries := 0;
  while CheckForMutexes(InstanceMutex) and (Tries < 40) do
  begin
    Sleep(250);
    Tries := Tries + 1;
  end;

  if CheckForMutexes(InstanceMutex) then
  begin
    Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM NewStart.exe', '', SW_HIDE,
         ewWaitUntilTerminated, Code);
    Sleep(800);

    Exe := ExpandConstant('{app}\NewStart.exe');
    if FileExists(Exe) then
      Exec(Exe, '--repair --quiet', '', SW_HIDE, ewWaitUntilTerminated, Code);
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  CloseNewStart();
  Result := '';
end;

function InitializeUninstall(): Boolean;
begin
  CloseNewStart();
  Result := True;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Command: String;
begin
  // The Run entry, whether the setup or the app wrote it, but only while it is this copy's
  if CurUninstallStep = usUninstall then
    if RegQueryStringValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'NewStart', Command) then
      if Pos(Lowercase(ExpandConstant('{app}')), Lowercase(Command)) > 0 then
        RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'NewStart');
end;
