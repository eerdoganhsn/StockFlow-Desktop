#define AppName "StockFlow Desktop"
#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif

[Setup]
AppId={{5BC35DA9-12FF-422E-8D37-B5E1DD97725D}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher=StockFlow Desktop
VersionInfoVersion={#AppVersion}
DefaultDirName={localappdata}\Programs\StockFlow Desktop
DefaultGroupName={#AppName}
UninstallDisplayIcon={app}\StockFlow.Desktop.exe
SetupIconFile=..\assets\StockFlow.ico
OutputDir=..\artifacts\release
OutputBaseFilename=StockFlow Desktop Setup
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=lowest

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; Flags: unchecked

[Files]
Source: "..\artifacts\publish\win-x64\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\StockFlow.Desktop.exe"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\StockFlow.Desktop.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\StockFlow.Desktop.exe"; WorkingDir: "{app}"; Description: "Launch StockFlow Desktop and configure SQL Server"; Flags: nowait postinstall skipifsilent

[Messages]
WelcomeLabel2=StockFlow Desktop installs the Windows client and its .NET runtime.%n%nBefore first run, prepare a supported SQL Server database and a restricted login. See the installation guide included with the app.
