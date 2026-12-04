; Inno Setup script for Houston. Compile with:
;   ISCC /DAppVersion=1.2.3 /DSourceExe=<path to Houston.exe> /DOutputDir=<folder> installer\Houston.iss
; Installs for all users into Program Files: Houston runs with administrator rights through a
; scheduled task, so its executable must not be writable without them.

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#ifndef SourceExe
  #define SourceExe "..\out\runtime\Houston.exe"
#endif
#ifndef OutputDir
  #define OutputDir "..\dist"
#endif

[Setup]
; identifies the application across versions - never change it
AppId={{5B0E3C8A-6F1D-4C2B-9E7A-2D4F8B1C6A93}
AppName=Houston
AppVersion={#AppVersion}
AppPublisher=xelossan
AppPublisherURL=https://github.com/xelossan/Houston
AppSupportURL=https://github.com/xelossan/Houston/issues
DefaultDirName={autopf}\Houston
PrivilegesRequired=admin
DisableProgramGroupPage=yes
DisableDirPage=yes
DisableReadyPage=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
SetupIconFile=..\src\Houston\Assets\Houston.ico
UninstallDisplayIcon={app}\Houston.exe
UninstallDisplayName=Houston
WizardStyle=modern
Compression=lzma2
SolidCompression=yes
OutputDir={#OutputDir}
OutputBaseFilename=Houston-setup-x64
; Houston is stopped and started again by the code below
CloseApplications=no

[Files]
Source: "{#SourceExe}"; DestDir: "{app}"; DestName: "Houston.exe"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\Houston"; Filename: "{app}\Houston.exe"

[Run]
; with the installer's own rights, so that Houston runs elevated straight away (postinstall entries
; would otherwise run as the original, unelevated user, and Windows would ask a second time)
Filename: "{app}\Houston.exe"; Description: "{cm:LaunchProgram,Houston}"; Flags: nowait postinstall skipifsilent runascurrentuser

[Code]
const
  InstanceMutex = 'Houston.SingleInstance';

var
  WasRunning: Boolean;

procedure StopHouston;
var
  ResultCode, Attempt: Integer;
begin
  // the Apollo instances keep running; the new Houston takes them over
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/IM Houston.exe /F', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  // the executable stays locked for a moment after the process is gone
  for Attempt := 1 to 20 do
  begin
    if not CheckForMutexes(InstanceMutex) then Break;
    Sleep(100);
  end;
  Sleep(300);
end;

function HasDesktopRuntime: Boolean;
var
  FindRec: TFindRec;
begin
  Result := FindFirst(ExpandConstant('{commonpf64}\dotnet\shared\Microsoft.WindowsDesktop.App\10.*'), FindRec);
  if Result then FindClose(FindRec);
end;

function InitializeSetup: Boolean;
begin
  Result := True;
  if not HasDesktopRuntime then
    Result := SuppressibleMsgBox(
      'Houston needs the .NET 10 Desktop Runtime, which does not seem to be installed.' + #13#10 + #13#10 +
      'You can get it from https://dotnet.microsoft.com/download/dotnet/10.0 or with' + #13#10 +
      '"winget install Microsoft.DotNet.DesktopRuntime.10".' + #13#10 + #13#10 +
      'Install Houston anyway?', mbConfirmation, MB_YESNO, IDYES) = IDYES;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  WasRunning := CheckForMutexes(InstanceMutex);
  if WasRunning then
  begin
    StopHouston;
    if CheckForMutexes(InstanceMutex) then
      Result := 'Houston is running and could not be closed. Exit it from its tray icon and try again.';
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  ResultCode: Integer;
begin
  // an unattended upgrade should leave Houston running if it was running before
  if (CurStep = ssPostInstall) and WasRunning and WizardSilent then
    Exec(ExpandConstant('{app}\Houston.exe'), '--tray', '', SW_SHOWNORMAL, ewNoWait, ResultCode);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  ResultCode: Integer;
begin
  if CurUninstallStep <> usUninstall then Exit;

  if CheckForMutexes(InstanceMutex) then StopHouston;

  // the scheduled task; Apollo's instance configurations and %APPDATA%\Houston are left alone
  Exec(ExpandConstant('{sys}\schtasks.exe'), '/Delete /TN "Houston" /F', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
end;
