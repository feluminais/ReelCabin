; Inno Setup script for ReelCabin. Build it with scripts\Build-Installer.ps1, which publishes the app first and passes
; AppVersion (such as 0.1.0-beta), VersionNumber (0.1.0.0), SourceDir (the published folder) and OutputDir.

#ifndef AppVersion
  #error Pass /DAppVersion=... (scripts\Build-Installer.ps1 does).
#endif
#ifndef VersionNumber
  #define VersionNumber "0.0.0.0"
#endif
#ifndef SourceDir
  #error Pass /DSourceDir=... (scripts\Build-Installer.ps1 does).
#endif
#ifndef OutputDir
  #define OutputDir "..\artifacts"
#endif

[Setup]
AppId={{5E6296F9-320F-4736-A982-00DCBA33BA2C}
AppName=ReelCabin
AppVersion={#AppVersion}
AppVerName=ReelCabin {#AppVersion}
AppPublisher=feluminais
AppPublisherURL=https://github.com/feluminais/ReelCabin
AppSupportURL=https://github.com/feluminais/ReelCabin/issues
VersionInfoVersion={#VersionNumber}
; Per user: no administrator prompt. The program goes to %LOCALAPPDATA%\Programs\ReelCabin, apart from the data in
; %LOCALAPPDATA%\ReelCabin, so uninstalling never touches the library or settings.
PrivilegesRequired=lowest
DefaultDirName={autopf}\ReelCabin
DefaultGroupName=ReelCabin
DisableProgramGroupPage=yes
UninstallDisplayIcon={app}\ReelCabin.Desktop.exe
SetupIconFile=..\src\ReelCabin.Desktop\Assets\app.ico
LicenseFile=..\LICENSE
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19045
OutputDir={#OutputDir}
OutputBaseFilename=ReelCabin-{#AppVersion}-win-x64-setup
Compression=lzma2/ultra
SolidCompression=yes
WizardStyle=modern
; Stops a running ReelCabin (it may sit in the tray) before files are replaced, and starts it again after an update.
CloseApplications=yes
RestartApplications=yes

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Create a &desktop shortcut"; GroupDescription: "Shortcuts:"; Flags: unchecked

[InstallDelete]
; The AppId stays the same, so Setup upgrades the old installation in place.
Type: files; Name: "{app}\CozyCouch.Desktop.exe"
Type: files; Name: "{app}\CozyCouch.Desktop.dll"
Type: files; Name: "{app}\CozyCouch.Desktop.deps.json"
Type: files; Name: "{app}\CozyCouch.Desktop.runtimeconfig.json"
Type: files; Name: "{app}\CozyCouch.Core.dll"
Type: files; Name: "{app}\CozyCouch.Server.dll"
Type: files; Name: "{autoprograms}\CozyCouch.lnk"; Check: LegacyShortcutPointsHere(ExpandConstant('{autoprograms}\CozyCouch.lnk'))
Type: files; Name: "{autodesktop}\CozyCouch.lnk"; Check: LegacyShortcutPointsHere(ExpandConstant('{autodesktop}\CozyCouch.lnk'))

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\ReelCabin"; Filename: "{app}\ReelCabin.Desktop.exe"
Name: "{autodesktop}\ReelCabin"; Filename: "{app}\ReelCabin.Desktop.exe"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "ReelCabin"; ValueData: """{app}\ReelCabin.Desktop.exe"" --tray"; Flags: uninsdeletevalue; Check: HasLegacyRunEntry
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: none; ValueName: "CozyCouch"; Flags: deletevalue; Check: HasLegacyRunEntry

[Run]
Filename: "{app}\ReelCabin.Desktop.exe"; Description: "Start ReelCabin"; Flags: nowait postinstall skipifsilent

[Code]
function HasLegacyRunEntry: Boolean;
var
  Command: String;
begin
  Result := RegQueryStringValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'CozyCouch', Command)
    and (CompareText(Command, ExpandConstant('"{app}\CozyCouch.Desktop.exe" --tray')) = 0);
end;

function LegacyShortcutPointsHere(const ShortcutPath: String): Boolean;
var
  Shell, Shortcut: Variant;
  Target: String;
begin
  Result := False;
  if not FileExists(ShortcutPath) then Exit;
  try
    Shell := CreateOleObject('WScript.Shell');
    Shortcut := Shell.CreateShortcut(ShortcutPath);
    Target := Shortcut.TargetPath;
    Result := CompareText(Target, ExpandConstant('{app}\CozyCouch.Desktop.exe')) = 0;
  except
    Log('Could not read the old shortcut: ' + ShortcutPath);
  end;
end;
