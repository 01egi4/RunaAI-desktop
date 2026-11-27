#ifndef AppVersion
  #error AppVersion must be supplied with /DAppVersion=x.y.z
#endif

[Setup]
AppId={{40CE703F-6E2C-43E3-9FA9-73AB9223E6EA}
AppName=RunaAI
AppVersion={#AppVersion}
AppPublisher=RunaAI
AppPublisherURL=https://github.com/01egi4/RunaAI-desktop
DefaultDirName={localappdata}\Programs\RunaAI
DefaultGroupName=RunaAI
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir=..\artifacts\installer
OutputBaseFilename=RunaAI-Setup-{#AppVersion}-win-x64
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
RestartApplications=no
UninstallDisplayIcon={app}\RunaAI.exe

[Files]
Source: "..\artifacts\publish\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\RunaAI"; Filename: "{app}\RunaAI.exe"

[Run]
Filename: "{app}\RunaAI.exe"; Description: "Launch RunaAI"; Flags: nowait postinstall skipifsilent
