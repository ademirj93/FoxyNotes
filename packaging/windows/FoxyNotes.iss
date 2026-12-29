; Script do Instalador Windows (Inno Setup 7+) — FoxyNotes
; Preserva integralmente os dados do usuário em {localappdata}\FoxyNotes

#ifndef MyAppVersion
  #define MyAppVersion "1.0.3.4"
#endif

#ifndef PublishDir
  #define PublishDir "..\..\artifacts\windows\win-x64\publish"
#endif

#ifndef OutputDir
  #define OutputDir "..\..\artifacts\windows\win-x64\dist"
#endif

#ifndef MyArchMode
  #define MyArchMode "x64compatible"
#endif

#ifndef MyRidLabel
  #define MyRidLabel "win-x64"
#endif

[Setup]
AppId={{8E9A71B4-5C12-4F82-B329-7F1A22D40A99}
AppName=FoxyNotes
AppVersion={#MyAppVersion}
AppVerName=FoxyNotes {#MyAppVersion}
AppPublisher=FoxyNotes Contributors
DefaultDirName={autopf}\FoxyNotes
DefaultGroupName=FoxyNotes
DisableProgramGroupPage=yes
OutputDir={#OutputDir}
OutputBaseFilename=FoxyNotes-Setup-{#MyAppVersion}-{#MyRidLabel}
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed={#MyArchMode}
ArchitecturesInstallIn64BitMode={#MyArchMode}
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
CloseApplications=yes
RestartApplications=yes
UninstallDisplayIcon={app}\FoxyNotes.Desktop.exe
SetupLogging=yes
SetupIconFile=..\..\src\FoxyNotes.UI\Assets\foxynotes-icon.ico

[Languages]
Name: "brazilianportuguese"; MessagesFile: "compiler:Languages\BrazilianPortuguese.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\FoxyNotes"; Filename: "{app}\FoxyNotes.Desktop.exe"
Name: "{autodesktop}\FoxyNotes"; Filename: "{app}\FoxyNotes.Desktop.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\FoxyNotes.Desktop.exe"; Description: "{cm:LaunchProgram,FoxyNotes}"; Flags: nowait postinstall skipifsilent

; Nota: Nunca removemos {localappdata}\FoxyNotes no [UninstallDelete] para preservar notas, cadernos, anexos e backups locais.
