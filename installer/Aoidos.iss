#ifndef AppVersion
  #define AppVersion "0.6.0"
#endif
#ifndef SourceDir
  #define SourceDir "..\dist\Aoidos-win-x64"
#endif
#ifndef OutputDir
  #define OutputDir "..\dist"
#endif

[Setup]
AppId={{8D6E4A7C-92F1-4E53-9C4B-3F7A21E0A1D0}
AppName=Aoidos
AppVersion={#AppVersion}
AppVerName=Aoidos {#AppVersion}
AppPublisher=IanShinju
AppPublisherURL=https://github.com/IanShinju/Aoidos
AppSupportURL=https://github.com/IanShinju/Aoidos/issues
AppUpdatesURL=https://github.com/IanShinju/Aoidos/releases
DefaultDirName={localappdata}\Programs\Aoidos
DefaultGroupName=Aoidos
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir={#OutputDir}
OutputBaseFilename=Aoidos-Setup-win-x64
SetupIconFile=..\assets\aoidos.ico
UninstallDisplayIcon={app}\Aoidos.exe
UninstallDisplayName=Aoidos
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
CloseApplications=force
RestartApplications=no

[Languages]
Name: "brazilianportuguese"; MessagesFile: "compiler:Languages\BrazilianPortuguese.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\Aoidos"; Filename: "{app}\Aoidos.exe"; IconFilename: "{app}\Aoidos.exe"
Name: "{autodesktop}\Aoidos"; Filename: "{app}\Aoidos.exe"; IconFilename: "{app}\Aoidos.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\Aoidos.exe"; Description: "{cm:LaunchProgram,Aoidos}"; Flags: nowait postinstall skipifsilent
