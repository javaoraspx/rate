#ifndef APP_VERSION
  #define APP_VERSION "1.4.4"
#endif

[Setup]
AppId={{8E6B0A0E-6E9B-4C2A-9E4B-2B6C1B0D7A11}
AppName=RateMonitor
AppVersion={#APP_VERSION}
AppVerName=RateMonitor v{#APP_VERSION}
AppPublisher=javaoraspx
AppPublisherURL=https://github.com/javaoraspx/rate
AppSupportURL=https://github.com/javaoraspx/rate
DefaultDirName={autopf}\RateMonitor
DefaultGroupName=RateMonitor
DisableProgramGroupPage=yes
OutputDir=..\installer-output
OutputBaseFilename=RateMonitor-Setup-v{#APP_VERSION}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=admin
ArchitecturesAllowed=x64
ArchitecturesInstallIn64BitMode=x64
CloseApplications=yes
UninstallDisplayName=RateMonitor

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Additional icons:"; Flags: unchecked

[Files]
Source: "..\bin\Release\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs; Excludes: "*.pdb,*.xml"
Source: "..\RateMonitor.ico"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\RateMonitor"; Filename: "{app}\RateMonitor.exe"; IconFilename: "{app}\RateMonitor.ico"
Name: "{autodesktop}\RateMonitor"; Filename: "{app}\RateMonitor.exe"; IconFilename: "{app}\RateMonitor.ico"; Tasks: desktopicon

[Run]
Filename: "{app}\RateMonitor.exe"; Description: "Launch RateMonitor"; Flags: nowait postinstall skipifsilent
