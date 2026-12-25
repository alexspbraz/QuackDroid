; Built by release.ps1: ISCC /DVersion=x.y.z /DStage=folder installer.iss
; For one user, without admin rights: the app updates itself by replacing its own exe, which needs a folder it may write to.
[Setup]
AppId={{7B1E6C2A-4F0D-4B7E-9C55-2D8A3E91F4B6}
AppName=QuackDroid
; No version number: it would go stale at the first self-update.
AppVerName=QuackDroid
AppPublisher=alexspbraz
AppPublisherURL=https://github.com/alexspbraz/QuackDroid
DefaultDirName={localappdata}\Programs\QuackDroid
PrivilegesRequired=lowest
AppMutex=QuackDroid
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
DisableProgramGroupPage=yes
LicenseFile={#Stage}\LICENSE
SetupIconFile=duck.ico
UninstallDisplayIcon={app}\QuackDroid.exe
WizardStyle=modern
; The language of Windows; asked only when it is neither of the two.
ShowLanguageDialog=auto
Compression=lzma2
SolidCompression=yes
OutputDir=..\dist
OutputBaseFilename=QuackDroid-{#Version}-setup

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "pt"; MessagesFile: "compiler:Languages\Portuguese.isl"

[CustomMessages]
en.Tools=Free tools QuackDroid uses, installed with Windows' own installer (winget):
en.Adb=adb, from Google: needed to talk to your device
en.Scrcpy=scrcpy: see and control the device's screen from this PC
en.Installing=Installing %1. Follow the window that opened.
pt.Tools=Ferramentas gratuitas que o QuackDroid usa, instaladas com o instalador do Windows (winget):
pt.Adb=adb, da Google: necessário para comunicar com o dispositivo
pt.Scrcpy=scrcpy: ver e controlar o ecrã do dispositivo a partir deste PC
pt.Installing=A instalar o %1. Siga a janela que se abriu.

[Tasks]
; Offered only when the app would not find them.
Name: "adb"; Description: "{cm:Adb}"; GroupDescription: "{cm:Tools}"; Check: NeedsAdb
Name: "scrcpy"; Description: "{cm:Scrcpy}"; GroupDescription: "{cm:Tools}"; Check: NeedsScrcpy
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; Flags: unchecked

[Files]
Source: "{#Stage}\QuackDroid.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#Stage}\README.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#Stage}\READMORE.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#Stage}\LICENSE"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#Stage}\dotnet-LICENSE.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#Stage}\dotnet-ThirdPartyNotices.txt"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\QuackDroid"; Filename: "{app}\QuackDroid.exe"
Name: "{autodesktop}\QuackDroid"; Filename: "{app}\QuackDroid.exe"; Tasks: desktopicon

[Run]
Filename: "{localappdata}\Microsoft\WindowsApps\winget.exe"; Parameters: "install --id Google.PlatformTools --exact --source winget"; StatusMsg: "{cm:Installing,adb}"; Tasks: adb; Flags: skipifsilent
Filename: "{localappdata}\Microsoft\WindowsApps\winget.exe"; Parameters: "install --id Genymobile.scrcpy --exact --source winget"; StatusMsg: "{cm:Installing,scrcpy}"; Tasks: scrcpy; Flags: skipifsilent
Filename: "{app}\QuackDroid.exe"; Description: "{cm:LaunchProgram,QuackDroid}"; Flags: nowait postinstall skipifsilent

; What an update left behind. Settings stay.
[UninstallDelete]
Type: files; Name: "{app}\QuackDroid.exe.old*"
Type: files; Name: "{app}\QuackDroid.exe.new"
Type: files; Name: "{localappdata}\QuackDroid\update\QuackDroid.exe*"

; The places the app itself looks in (Adb.cs, Mirror.cs).
[Code]
function HasWinget: Boolean;
begin
  Result := FileExists(ExpandConstant('{localappdata}\Microsoft\WindowsApps\winget.exe'));
end;

function HasFolder(const Pattern: String): Boolean;
var Found: TFindRec;
begin
  Result := FindFirst(ExpandConstant('{localappdata}\Microsoft\WinGet\Packages\') + Pattern, Found);
  if Result then FindClose(Found);
end;

// A scrcpy zip unzipped beside the app.
function HasUnzipped: Boolean;
var Found: TFindRec;
begin
  Result := FindFirst(ExpandConstant('{app}\scrcpy*'), Found);
  if Result then FindClose(Found);
end;

function NeedsAdb: Boolean;
begin
  Result := HasWinget and not FileExists(ExpandConstant('{localappdata}\Android\Sdk\platform-tools\adb.exe'))
    and not FileExists(ExpandConstant('{app}\platform-tools\adb.exe'))
    and not HasFolder('Google.PlatformTools*') and (FileSearch('adb.exe', GetEnv('PATH')) = '');
end;

function NeedsScrcpy: Boolean;
begin
  Result := HasWinget and not HasUnzipped and not FileExists(ExpandConstant('{localappdata}\Microsoft\WinGet\Links\scrcpy.exe'))
    and not HasFolder('Genymobile.scrcpy*') and (FileSearch('scrcpy.exe', GetEnv('PATH')) = '');
end;
