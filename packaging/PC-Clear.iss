#ifndef Version
  #error Version must be supplied by Build-Release.ps1.
#endif
#ifndef AppFiles
  #error AppFiles must be supplied by Build-Release.ps1.
#endif

[Setup]
AppId={{2BFDAC28-059E-445D-BC79-6398483FCF14}
AppName=PC Clear
AppVersion={#Version}
AppPublisher=SpellbourneDZ
AppPublisherURL=https://github.com/SpellbourneDZ/pc-clear
AppSupportURL=https://github.com/SpellbourneDZ/pc-clear/issues
AppUpdatesURL=https://github.com/SpellbourneDZ/pc-clear/releases/latest
DefaultDirName={localappdata}\Programs\PC Clear
DefaultGroupName=PC Clear
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64os
ArchitecturesInstallIn64BitMode=x64os
MinVersion=10.0.14393
WizardStyle=modern dark
SetupIconFile=..\src\App.ico
UninstallDisplayName=PC Clear
UninstallDisplayIcon={app}\PC Clear.exe
OutputBaseFilename=PC-Clear-Setup-{#Version}-win-x64
Compression=lzma2
SolidCompression=yes
CloseApplications=yes
RestartApplications=no
VersionInfoVersion={#Version}
VersionInfoDescription=PC Clear Setup
VersionInfoProductName=PC Clear
VersionInfoCompany=SpellbourneDZ

[Languages]
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#AppFiles}\PC Clear.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#AppFiles}\ThirdPartyNotices.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#AppFiles}\DotNet-LICENSE.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#AppFiles}\DotNet-ThirdPartyNotices.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#AppFiles}\WindowsDesktop-LICENSE.txt"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\PC Clear"; Filename: "{app}\PC Clear.exe"; WorkingDir: "{app}"
Name: "{userdesktop}\PC Clear"; Filename: "{app}\PC Clear.exe"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\PC Clear.exe"; Description: "{cm:LaunchProgram,PC Clear}"; WorkingDir: "{app}"; Flags: nowait postinstall skipifsilent
