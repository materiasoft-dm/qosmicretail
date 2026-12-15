; Windows installer for the Mercurius app (Inno Setup 6), built by .github/workflows/app-build.yml
; from the published app folder. Installs for the current user only (no administrator needed) into
; %LOCALAPPDATA%\Programs\Mercurius, with Start menu and desktop shortcuts. Upgrading installs over
; the old version; the app's own data (sign-in, unsent sales, saved data) is in its data folder and
; is kept, also on uninstall (removing it could lose sales that were never sent).
; The app turns on "open when Windows starts" itself on its first run (HKCU\...\Run\Mercurius); the
; uninstaller removes that entry.
; Not code-signed: Windows SmartScreen asks once ("More info" -> "Run anyway").
;
;   iscc /DAppVersion=1.0.5 /DSourceDir=..\..\out\win /DOutputDir=..\..\out Mercurius.iss

#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif
#ifndef SourceDir
  #define SourceDir "..\..\out\win"
#endif
#ifndef OutputDir
  #define OutputDir "..\..\out"
#endif

[Setup]
AppId={{6C1F3B0E-5B7E-4C55-9E1D-3A8E2C7B9D41}
AppName=Mercurius
AppVersion={#AppVersion}
AppVerName=Mercurius {#AppVersion}
AppPublisher=MateriaSoft
DefaultDirName={localappdata}\Programs\Mercurius
DisableProgramGroupPage=yes
DisableDirPage=yes
PrivilegesRequired=lowest
OutputDir={#OutputDir}
OutputBaseFilename=Mercurius-Setup-{#AppVersion}
SetupIconFile=mercurius.ico
UninstallDisplayIcon={app}\Mercurius.App.exe
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
CloseApplications=yes

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Shortcuts:"

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[InstallDelete]
; Files of the previous version that this one no longer has.
Type: filesandordirs; Name: "{app}\*"

[Icons]
Name: "{userprograms}\Mercurius"; Filename: "{app}\Mercurius.App.exe"
Name: "{userdesktop}\Mercurius"; Filename: "{app}\Mercurius.App.exe"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueName: "Mercurius"; ValueType: none; Flags: uninsdeletevalue dontcreatekey

[Run]
Filename: "{app}\Mercurius.App.exe"; Description: "Open Mercurius"; Flags: nowait postinstall skipifsilent
; An update started from inside the app (AppUpdater runs this installer with /SILENT): open it again.
Filename: "{app}\Mercurius.App.exe"; Flags: nowait; Check: WizardSilent
