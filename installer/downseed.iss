; Downseed for Windows: the installer.
;
; Inno Setup 6 compiles this on the Windows runner (.github/workflows/windows.yml) from the self-contained
; publish folder that the same job produces. Nothing here touches the app: the installer is the published
; folder, a Start Menu shortcut, an uninstall entry and an uninstaller.
;
; Why an installer and not MSIX, and what a first-time Windows user sees: docs/INSTALLER.md.

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#ifndef SourceDir
  #define SourceDir "..\publish"
#endif

#define AppName "Downseed"
#define AppExe "Downseed.exe"
#define AppPublisher "Ibrahem Mohsen"

; One file, the one the app project embeds as its own icon: the installer, the shortcuts and the app must not
; each carry a different picture of it. Paths here are relative to this script.
#define IconFile "..\src\Downseed.App\Assets\downseed.ico"

[Setup]
; Fixed for the life of the app. A different value here would install beside the old copy instead of over it.
AppId=Downseed
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppPublisher}
VersionInfoVersion={#AppVersion}
VersionInfoCompany={#AppPublisher}
VersionInfoDescription={#AppName} installer

; The setup .exe's own icon, and the icon Add or Remove Programs shows.
SetupIconFile={#IconFile}

; Per user, no admin prompt: the app is a download manager, not a service. %LOCALAPPDATA% is writable by the
; user, and the uninstall entry goes under HKCU, so an install never asks for elevation.
DefaultDirName={localappdata}\Programs\{#AppName}
DisableDirPage=auto
PrivilegesRequired=lowest
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
AllowNoIcons=yes

; Windows 10 1809 is the app's own floor (WinUI 3 on Windows App SDK).
MinVersion=10.0.17763
ArchitecturesAllowed=x64compatible

OutputDir=..\dist-installer
OutputBaseFilename=DownseedSetup-{#AppVersion}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern

UninstallDisplayName={#AppName}
UninstallDisplayIcon={app}\downseed.ico

; The app is a running process holding its own files: let Windows close it before overwriting.
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
; The whole publish folder. The app is self-contained, so there is no .NET or Windows App SDK runtime to
; install beside it, and no prerequisite step for the user.
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
; The shortcut icon is a real file beside the app, so the shortcut is right even before the .exe carries it.
Source: "{#IconFile}"; DestDir: "{app}"; DestName: "downseed.ico"; Flags: ignoreversion

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\{#AppExe}"; IconFilename: "{app}\downseed.ico"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; IconFilename: "{app}\downseed.ico"; Tasks: desktopicon

[Registry]
; The Explorer menu (main, 2026-12-23, feature 2): right-clicking a folder offers «نزّل بـDownseed», and the folder
; becomes the download folder. HKCU, not HKLM: it is the person's own menu, it never asks for elevation, and it is
; written and removed per user. uninsdeletekey is what makes the uninstall clean - a menu entry that outlives the app
; is a press that opens nothing.
Root: HKCU; Subkey: "Software\Classes\Directory\shell\Downseed"; ValueType: string; ValueName: ""; ValueData: "نزّل بـDownseed"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\Directory\shell\Downseed"; ValueType: string; ValueName: "Icon"; ValueData: "{app}\downseed.ico"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\Directory\shell\Downseed\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#AppExe}"" --folder ""%1"""; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\Directory\Background\shell\Downseed"; ValueType: string; ValueName: ""; ValueData: "نزّل بـDownseed"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\Directory\Background\shell\Downseed"; ValueType: string; ValueName: "Icon"; ValueData: "{app}\downseed.ico"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\Directory\Background\shell\Downseed\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#AppExe}"" --folder ""%V"""; Flags: uninsdeletekey

[Run]
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
; The app's own folder: settings.json and the queue. DelTree in the post-uninstall step below was the only thing
; removing it, and the check on 5851e29 found the folder still there after the uninstall - the code path returns a
; Boolean nobody reads. This entry is what Inno removes as part of the uninstall itself; the DelTree stays as the
; second attempt.
Type: filesandordirs; Name: "{localappdata}\{#AppName}"

[Code]
// What the app remembers between launches (settings.json) and its download queue live in
// %LOCALAPPDATA%\Downseed, beside the install folder rather than inside it. They go with the uninstall.
// The downloaded files themselves are in whatever folder the user picked, and are never touched.
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usPostUninstall then
    DelTree(ExpandConstant('{localappdata}\{#AppName}'), True, True, True);
end;
