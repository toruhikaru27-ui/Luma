#ifndef PayloadDir
  #define PayloadDir "publish\win-x64"
#endif

[Setup]
AppId={{AAE95B58-EF39-4B5D-9507-5B0A6BE572DD}
AppName=Luma
AppVersion=0.1.3
DefaultDirName={localappdata}\Programs\Luma
DefaultGroupName=Luma
DisableDirPage=no
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
AppMutex=Local\Luma.Brightness
SetupIconFile=tray.ico
UninstallDisplayIcon={app}\Luma.exe
OutputDir=..
OutputBaseFilename=Luma-Setup-x64
Compression=lzma2
SolidCompression=yes
WizardStyle=modern

[Languages]
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"

[Files]
Source: "{#PayloadDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{userprograms}\Luma"; Filename: "{app}\Luma.exe"; WorkingDir: "{app}"

[Code]
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  PreviousDir: String;
begin
  Result := '';
  if RegQueryStringValue(HKCU,
    'Software\Microsoft\Windows\CurrentVersion\Uninstall\{AAE95B58-EF39-4B5D-9507-5B0A6BE572DD}_is1',
    'InstallLocation', PreviousDir) then
    if FileExists(AddBackslash(PreviousDir) + 'Luma.exe') and
      (CompareText(RemoveBackslashUnlessRoot(PreviousDir), RemoveBackslashUnlessRoot(WizardDirValue)) <> 0) then
      Result := 'Чтобы установить Luma в другую папку, сначала удалите предыдущую версию через параметры Windows. Настройки яркости сохранятся.';
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  StartupCommand: String;
  RunKey: String;
begin
  if CurUninstallStep = usPostUninstall then
  begin
    RunKey := 'Software\Microsoft\Windows\CurrentVersion\Run';
    if RegQueryStringValue(HKCU, RunKey, 'Luma', StartupCommand) then
      if CompareText(StartupCommand, '"' + ExpandConstant('{app}\Luma.exe') + '"') = 0 then
        RegDeleteValue(HKCU, RunKey, 'Luma');
  end;
end;
