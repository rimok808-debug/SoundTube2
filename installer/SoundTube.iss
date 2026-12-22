#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif

[Setup]
AppId={{6F0B7C52-9D3A-4E1B-A5C8-2B7E41D90F13}
AppName=SoundTube
AppVersion={#AppVersion}
AppPublisher=SoundTube
DefaultDirName={autopf}\SoundTube
DisableProgramGroupPage=yes
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
OutputDir=..\out
OutputBaseFilename=SoundTube-Setup
SetupIconFile=..\assets\icon.ico
UninstallDisplayIcon={app}\SoundTube.exe
AppMutex=SoundTube.Single
Compression=lzma2
SolidCompression=yes
WizardStyle=modern

[Languages]
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"

[Files]
Source: "..\publish\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs
Source: "MicrosoftEdgeWebview2Setup.exe"; Flags: dontcopy

[Icons]
Name: "{autoprograms}\SoundTube"; Filename: "{app}\SoundTube.exe"
Name: "{autodesktop}\SoundTube"; Filename: "{app}\SoundTube.exe"

[Run]
Filename: "{app}\SoundTube.exe"; Description: "Запустить SoundTube"; Flags: nowait postinstall skipifsilent

[Code]
const
  Client = 'Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}';

function HasVersion(Root: Integer; Key: String): Boolean;
var V: String;
begin
  Result := RegQueryStringValue(Root, Key, 'pv', V) and (V <> '') and (V <> '0.0.0.0');
end;

function WebView2Installed: Boolean;
begin
  Result := HasVersion(HKLM, 'SOFTWARE\WOW6432Node\' + Client) or HasVersion(HKCU, 'Software\' + Client);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var Code: Integer;
begin
  Result := '';
  if WebView2Installed then exit;
  ExtractTemporaryFile('MicrosoftEdgeWebview2Setup.exe');
  if not Exec(ExpandConstant('{tmp}\MicrosoftEdgeWebview2Setup.exe'), '/silent /install', '', SW_HIDE, ewWaitUntilTerminated, Code)
     or not WebView2Installed then
    Result := 'Не удалось установить Microsoft WebView2 (код ' + IntToStr(Code) + '). Проверьте интернет и запустите установку снова.';
end;

procedure CurUninstallStepChanged(Step: TUninstallStep);
begin
  if Step <> usPostUninstall then exit;
  RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'SoundTube');
  if not UninstallSilent then
    if MsgBox('Удалить настройки, кэш и данные входа SoundTube?', mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
      DelTree(ExpandConstant('{localappdata}\SoundTube'), True, True, True);
end;
