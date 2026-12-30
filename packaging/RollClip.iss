#ifndef PackageDir
  #error PackageDir must point to the verified Windows publish directory
#endif
#ifndef ReleaseVersion
  #error ReleaseVersion must match the published app version
#endif

[Setup]
AppId={{E8123E32-E090-4A2A-8D8E-57F249584FD8}
AppName=RollClip
AppVersion={#ReleaseVersion}
AppPublisher=RollClip
AppPublisherURL=https://github.com/wozeky/RollClip
AppSupportURL=https://github.com/wozeky/RollClip/issues
AppUpdatesURL=https://github.com/wozeky/RollClip/releases
DefaultDirName={localappdata}\Programs\RollClip
DefaultGroupName=RollClip
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.22000
Compression=lzma2/fast
SolidCompression=yes
WizardStyle=modern
OutputBaseFilename=RollClip-Setup-win-x64
SetupIconFile=..\src\RollClip.App\Assets\RollClip.ico
LicenseFile=..\LICENSE
UninstallDisplayName=RollClip
UninstallDisplayIcon={app}\RollClip.exe
#ifdef NumericVersion
VersionInfoVersion={#NumericVersion}
#else
VersionInfoVersion={#ReleaseVersion}
#endif
VersionInfoProductName=RollClip
VersionInfoDescription=RollClip Windows Setup
AppMutex=Local\ClipBridge.Desktop
CloseApplications=yes
#ifdef SignedBuild
SignTool=rollclip
SignedUninstaller=yes
#endif

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "tr"; MessagesFile: "compiler:Languages\Turkish.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#PackageDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\RollClip"; Filename: "{app}\RollClip.exe"; WorkingDir: "{app}"
Name: "{autodesktop}\RollClip"; Filename: "{app}\RollClip.exe"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\RollClip.exe"; Description: "{cm:LaunchProgram,RollClip}"; Flags: nowait postinstall skipifsilent

[Code]
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usPostUninstall then
  begin
    RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'RollClip');
    RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'ClipBridge');
  end;
end;
