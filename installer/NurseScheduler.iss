; Inno Setup script for the NurseScheduler Windows installer.
; Built by .github/workflows/installer.yml. Values below can be overridden
; on the command line, e.g. iscc /DAppVersion=1.2.3 /DRid=win-arm64

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#ifndef Rid
  #define Rid "win-x64"
#endif
#ifndef SourceDir
  #define SourceDir "..\publish\" + Rid
#endif
#ifndef OutputDir
  #define OutputDir "..\artifacts"
#endif

#define AppName "NurseScheduler"
#define AppExeName "NurseScheduler.exe"
#define AppPublisher "bytecakelake"

[Setup]
; Keep AppId fixed across releases so upgrades replace the existing install.
AppId={{6B1F4E2A-8C3D-4B7E-9A51-2D7C0E9F3A18}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppPublisher}
AppPublisherURL=https://github.com/bytecakelake/Nurse-Scheduler
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
; Per-user install without admin rights (matches NurseScheduler.parcel).
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
#if Rid == "win-arm64"
ArchitecturesAllowed=arm64
ArchitecturesInstallIn64BitMode=arm64
#else
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
#endif
MinVersion=10.0
OutputDir={#OutputDir}
OutputBaseFilename={#AppName}-{#AppVersion}-{#Rid}-setup
SetupIconFile=..\NurseScheduler\Assets\avalonia-logo.ico
UninstallDisplayIcon={app}\{#AppExeName}
LicenseFile=..\LICENSE
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
#if FileExists(AddBackslash(CompilerPath) + "Languages\Korean.isl")
Name: "korean"; MessagesFile: "compiler:Languages\Korean.isl"
#endif

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
; Ship the whole NativeAOT publish folder: the exe plus native libraries
; (OR-Tools, SQLite, Skia, HarfBuzz). Debug symbols are left out.
Source: "{#SourceDir}\*"; DestDir: "{app}"; Excludes: "*.pdb"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\LICENSE"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\NOTICE"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\THIRD_PARTY_NOTICES.md"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\{#AppExeName}"
Name: "{group}\{cm:UninstallProgram,{#AppName}}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExeName}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent
; In-app auto-update runs this installer with /SILENT /RELAUNCH=1, so relaunch the app when that install finishes.
; Other silent installs (e.g. admin deployment) do not pass /RELAUNCH=1 and do not start the app.
; runasoriginaluser keeps the app from starting elevated after an all-users install.
Filename: "{app}\{#AppExeName}"; Flags: nowait runasoriginaluser; Check: WizardSilent and ShouldRelaunch

; The staff database lives in %LOCALAPPDATA%\NurseScheduler and is
; intentionally kept on uninstall so roster data is not lost.

[Code]
function ShouldRelaunch: Boolean;
begin
  Result := ExpandConstant('{param:RELAUNCH|0}') = '1';
end;
