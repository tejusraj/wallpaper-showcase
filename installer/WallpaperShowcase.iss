; Inno Setup 6 script for Wallpaper Showcase
; Builds a professional Windows Setup wizard with drive/folder selection, Start Menu & Desktop shortcuts,
; optional Sign-in startup, Windows Installed Apps uninstaller, and graceful upgrade handling.

#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif

#define AppName "Wallpaper Showcase"
#define AppExeName "WallpaperShowcase.exe"
#define AppPublisher "tejusraj"
#define AppURL "https://github.com/tejusraj/wallpaper-showcase"

[Setup]
AppId={{8F6D3C1A-4A5E-4D1B-9B72-7C91E32084F2}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppPublisher}
AppPublisherURL={#AppURL}
AppSupportURL={#AppURL}/issues
AppUpdatesURL={#AppURL}/releases
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableWelcomePage=yes
DisableProgramGroupPage=yes
DisableReadyPage=yes
DisableDirPage=no
AllowNoIcons=yes
; Per-user install with zero UAC popup and immediate Destination Folder screen.
PrivilegesRequired=lowest
OutputDir=..\release
OutputBaseFilename=WallpaperShowcase-Setup-{#AppVersion}
SetupIconFile=..\src\WallpaperShowcase\Assets\app.ico
UninstallDisplayIcon={app}\{#AppExeName}
UninstallDisplayName={#AppName}
WizardStyle=modern dark
WizardImageFile=wizard-side.bmp
WizardSmallImageFile=wizard-small.bmp
WizardImageStretch=yes
Compression=lzma2/max
SolidCompression=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
CloseApplications=yes

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: checkedonce
Name: "startup"; Description: "Start {#AppName} quietly in the system tray when I sign in"; GroupDescription: "Windows startup:"; Flags: checkedonce

[Files]
Source: "..\dist\{#AppExeName}"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\README.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\LICENSE"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExeName}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExeName}"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "WallpaperShowcase"; ValueData: """{app}\{#AppExeName}"" --tray"; Flags: uninsdeletevalue; Tasks: startup

[Run]
Filename: "{app}\{#AppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(AppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
Type: filesandordirs; Name: "{userappdata}\WallpaperShowcase"

[Code]
procedure StopRunningApp(const ExePath: String);
var
  ResultCode: Integer;
begin
  // Try graceful --quit first so the tray icon disappears cleanly with no ghost icon.
  if (ExePath <> '') and FileExists(ExePath) then
  begin
    Exec(ExePath, '--quit', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
    Sleep(350);
  end;
  // Fallback in case an older version without --quit is running.
  Exec('taskkill.exe', '/F /IM WallpaperShowcase.exe', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  StopRunningApp(ExpandConstant('{app}\{#AppExeName}'));
  Result := '';
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usUninstall then
  begin
    StopRunningApp(ExpandConstant('{app}\{#AppExeName}'));
  end
  else if CurUninstallStep = usPostUninstall then
  begin
    // Always remove the Windows sign-in startup entry even if it was toggled inside Settings after install.
    RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'WallpaperShowcase');
  end;
end;
