; Per-user installer: no driver, service, or administrator rights required.
#ifndef SourceDir
  #error SourceDir must be passed by Build-Release.ps1
#endif
#ifndef IconFile
  #error IconFile must be passed by Build-Release.ps1
#endif

[Setup]
AppId={{B8B407D8-875D-4D74-A9E7-86EA7065352B}
AppName=EVOWORKS Control Beta
AppVersion=0.1.0-beta.3
AppPublisher=EVOWORKS Control community project
DefaultDirName={localappdata}\Programs\EVOWORKS Control
DefaultGroupName=EVOWORKS Control
DisableProgramGroupPage=yes
OutputBaseFilename=EvoworksControl-Beta-Setup
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
SetupIconFile={#IconFile}
PrivilegesRequired=lowest
ArchitecturesInstallIn64BitMode=x64compatible
CloseApplications=yes
RestartApplications=no
UninstallDisplayIcon={app}\EvoworksControl.exe
UninstallDisplayName=EVOWORKS Control Beta

[Files]
Source: "{#SourceDir}\EvoworksControl.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#SourceDir}\Definitions\evoworks-devices.json"; DestDir: "{app}\Definitions"; Flags: ignoreversion
Source: "{#SourceDir}\Definitions\EVO80_0924.json"; DestDir: "{app}\Definitions"; Flags: ignoreversion
Source: "installed.flag"; DestDir: "{app}"; Flags: ignoreversion

[InstallDelete]
; Remove retired shipped files before an in-place update. User profiles are
; intentionally preserved on update and removed only by UninstallDelete.
Type: filesandordirs; Name: "{app}\Definitions"

[UninstallDelete]
; The app is per-user and stores its local profiles/cache here. A real uninstall
; removes both the installed payload and the app-owned local state.
Type: filesandordirs; Name: "{app}"
Type: filesandordirs; Name: "{localappdata}\EVOWORKS Control"

[Registry]
; Installed copies start quietly at the current user's sign-in. The --startup
; argument prevents a window flash while keeping the companion's tray menu and
; device-change monitoring available. The value is removed on uninstall.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "EVOWORKS Control"; ValueData: """{app}\EvoworksControl.exe"" --startup"; Flags: uninsdeletevalue

[Tasks]
Name: "startmenuicon"; Description: "Create a Start Menu shortcut"; GroupDescription: "Shortcuts:"; Flags: checkedonce
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Shortcuts:"; Flags: unchecked

[Icons]
Name: "{group}\EVOWORKS Control"; Filename: "{app}\EvoworksControl.exe"; IconFilename: "{app}\EvoworksControl.exe"; Tasks: startmenuicon
Name: "{autodesktop}\EVOWORKS Control"; Filename: "{app}\EvoworksControl.exe"; IconFilename: "{app}\EvoworksControl.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\EvoworksControl.exe"; Description: "Launch EVOWORKS Control"; Flags: nowait postinstall skipifsilent

[Code]
procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssInstall then
  begin
    { A running installed instance normally minimizes to the tray on close.
      This marker makes it exit cleanly when Inno closes it for an update. }
    if DirExists(ExpandConstant('{app}')) then
      SaveStringToFile(ExpandConstant('{app}\update.pending'), 'update', False);
  end
  else if CurStep = ssPostInstall then
  begin
    DeleteFile(ExpandConstant('{app}\update.pending'));
  end;
end;

procedure DeinitializeSetup();
begin
  { Do not leave a failed or cancelled setup changing normal tray behavior. }
  DeleteFile(ExpandConstant('{app}\update.pending'));
end;
