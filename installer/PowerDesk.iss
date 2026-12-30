; Compile with Inno Setup 6.7.4 after build.ps1. Keep this AppId stable across updates.
#define AppVersion "0.1.0"
#define Binary "..\dist\PowerDesk.exe"
#if GetVersionNumbersString(Binary) != AppVersion + ".0"
  #error The portable executable version does not match AppVersion
#endif

[Setup]
AppId={{B752EDED-1175-4487-8EBF-D96A5FF277B8}
AppName=PowerDesk
AppVersion={#AppVersion}
AppPublisher=PowerDesk contributors
VersionInfoVersion={#AppVersion}.0
VersionInfoProductName=PowerDesk
VersionInfoDescription=PowerDesk Setup
MinVersion=10.0
PrivilegesRequired=lowest
DefaultDirName={localappdata}\Programs\PowerDesk
DisableProgramGroupPage=yes
DisableDirPage=auto
UsePreviousAppDir=yes
UninstallDisplayIcon={app}\PowerDesk.exe
UninstallDisplayName=PowerDesk
OutputDir=..\dist
OutputBaseFilename=PowerDesk-Setup-{#AppVersion}
WizardStyle=modern
Compression=lzma2
SolidCompression=yes
CloseApplications=no
RestartApplications=no
ChangesEnvironment=no

[Files]
Source: "{#Binary}"; DestDir: "{app}"
Source: "..\LICENSE"; DestDir: "{app}"; DestName: "LICENSE.txt"; Flags: ignoreversion

[Icons]
Name: "{userprograms}\PowerDesk"; Filename: "{app}\PowerDesk.exe"; WorkingDir: "{app}"

[Code]
function InitializeSetup(): Boolean;
begin
  Result := IsDotNetInstalled(net48, 0);
  if not Result then
    SuppressibleMsgBox('PowerDesk requires .NET Framework 4.8 or later.', mbError, MB_OK, IDOK);
end;
