#ifndef AppVersion
  #define AppVersion "0.1.0"
#endif

#define AppName "3rad"
#define AppPublisher "zmlsaggg"
#define BuildDir "..\artifacts\3rad"

[Setup]
AppId={{F11471B9-25EA-4AE8-98D1-3A4D0B000001}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppPublisher}
DefaultDirName={code:GetDefaultInstallDir}
DefaultGroupName=3rad
DisableProgramGroupPage=yes
DisableDirPage=no
UsePreviousAppDir=yes
UsePreviousGroup=yes
UsePreviousTasks=yes
Uninstallable=yes
PrivilegesRequired=admin
ArchitecturesAllowed=x64
ArchitecturesInstallIn64BitMode=x64
WizardStyle=modern
Compression=lzma2/ultra64
SolidCompression=yes
OutputDir=..\artifacts
OutputBaseFilename=3rad-Setup
SetupIconFile=..\src\3rad\branding\3rad.ico
UninstallDisplayIcon={app}\3rad.exe
SetupLogging=yes
CloseApplications=yes
CloseApplicationsFilter=*.exe,*.dll
RestartApplications=no
VersionInfoCompany={#AppPublisher}
VersionInfoDescription=3rad browser installer
VersionInfoProductName=3rad
VersionInfoProductVersion={#AppVersion}
VersionInfoVersion={#AppVersion}.0
LicenseFile=..\LICENSE

[Languages]
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
russian.WelcomeUpdateTitle=Обновление 3rad
russian.WelcomeUpdateBody=Будут обновлены только файлы программы. Ваши настройки, cookies, история, расширения и профиль останутся на месте.
english.WelcomeUpdateTitle=Update 3rad
english.WelcomeUpdateBody=Only application files will be updated. Your settings, cookies, history, extensions and browser profile will be kept.
russian.UpdateProgressTitle=Обновление 3rad
russian.UpdateProgressBody=Заменяем файлы программы. Ваш профиль и история браузера останутся без изменений.
english.UpdateProgressTitle=Updating 3rad
english.UpdateProgressBody=Replacing application files. Your browser profile and history will remain untouched.

[Tasks]
Name: "desktopicon"; Description: "Создать ярлык на рабочем столе"; GroupDescription: "Дополнительные ярлыки:"; Flags: unchecked

[Files]
Source: "{#BuildDir}\*"; DestDir: "{app}"; Excludes: "runtime\*"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#BuildDir}\runtime\windowsdesktop-runtime-10.0.16-win-x64.exe"; DestDir: "{tmp}"; Flags: ignoreversion
Source: "{#BuildDir}\runtime\MicrosoftEdgeWebView2Setup.exe"; DestDir: "{tmp}"; Flags: ignoreversion; Check: not IsWebView2RuntimeInstalled
Source: "..\LICENSE"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\3rad"; Filename: "{app}\3rad.exe"; WorkingDir: "{app}"
Name: "{autodesktop}\3rad"; Filename: "{app}\3rad.exe"; WorkingDir: "{app}"; Tasks: desktopicon
Name: "{group}\Удалить 3rad"; Filename: "{uninstallexe}"

[Run]
Filename: "{tmp}\windowsdesktop-runtime-10.0.16-win-x64.exe"; Parameters: "/install /quiet /norestart"; StatusMsg: "Установка .NET 10 Desktop Runtime..."; Flags: waituntilterminated runhidden
Filename: "{tmp}\MicrosoftEdgeWebView2Setup.exe"; Parameters: "/silent /install"; StatusMsg: "Установка Microsoft Edge WebView2..."; Flags: waituntilterminated runhidden; Check: not IsWebView2RuntimeInstalled
Filename: "{app}\3rad.exe"; Description: "Запустить 3rad"; WorkingDir: "{app}"; Flags: postinstall nowait skipifsilent

[UninstallDelete]
Type: filesandordirs; Name: "{app}\extensions"

[Code]
var
  DetectedInstallDir: string;
  DetectionCompleted: Boolean;
  IsUpdateInstallation: Boolean;

function Is3radInstallDir(const Candidate: string): Boolean;
begin
  Result := (Candidate <> '') and DirExists(Candidate) and
    FileExists(AddBackslash(Candidate) + '3rad.exe');
end;

function ReadInstallDirFromRegistry(RootKey: Integer): string;
var
  Candidate: string;
begin
  Result := '';

  if RegQueryStringValue(RootKey,
    'Software\Microsoft\Windows\CurrentVersion\Uninstall\{F11471B9-25EA-4AE8-98D1-3A4D0B000001}_is1',
    'InstallLocation', Candidate) and Is3radInstallDir(Candidate) then
  begin
    Result := Candidate;
    Exit;
  end;

  if RegQueryStringValue(RootKey,
    'Software\Microsoft\Windows\CurrentVersion\Uninstall\{F11471B9-25EA-4AE8-98D1-3A4D0B000001}_is1',
    'Inno Setup: App Path', Candidate) and Is3radInstallDir(Candidate) then
  begin
    Result := Candidate;
    Exit;
  end;

  if RegQueryStringValue(RootKey,
    'Software\Microsoft\Windows\CurrentVersion\App Paths\3rad.exe',
    '', Candidate) and FileExists(Candidate) then
    Result := ExtractFileDir(Candidate);
end;

function FindExistingInstallDir: string;
var
  Candidate: string;
begin
  Result := '';
  if not DetectionCompleted then
  begin
    if IsWin64 then
    begin
      Result := ReadInstallDirFromRegistry(HKLM64);
      if Result = '' then
        Result := ReadInstallDirFromRegistry(HKCU64);
      if Result = '' then
        Result := ReadInstallDirFromRegistry(HKLM32);
      if Result = '' then
        Result := ReadInstallDirFromRegistry(HKCU32);
    end
    else
    begin
      Result := ReadInstallDirFromRegistry(HKLM);
      if Result = '' then
        Result := ReadInstallDirFromRegistry(HKCU);
    end;

    if Result = '' then
    begin
      Candidate := ExpandConstant('{autopf}\3rad');
      if Is3radInstallDir(Candidate) then
        Result := Candidate;
    end;

    if Result = '' then
    begin
      Candidate := ExpandConstant('{autopf}');
      if Is3radInstallDir(Candidate) then
        Result := Candidate;
    end;

    if Result = '' then
    begin
      if Is3radInstallDir('D:\Program Files\3rad') then
        Result := 'D:\Program Files\3rad'
      else if Is3radInstallDir('D:\Program Files') then
        Result := 'D:\Program Files'
      else if Is3radInstallDir('C:\Program Files\3rad') then
        Result := 'C:\Program Files\3rad'
      else if Is3radInstallDir('C:\Program Files') then
        Result := 'C:\Program Files';
    end;

    DetectedInstallDir := Result;
    DetectionCompleted := True;
  end
  else
    Result := DetectedInstallDir;
end;

function GetDefaultInstallDir(Param: string): string;
begin
  Result := FindExistingInstallDir;
  if Result = '' then
    Result := ExpandConstant('{autopf}\3rad');
end;

function ShouldSkipPage(PageID: Integer): Boolean;
begin
  Result := (PageID = wpSelectDir) and (FindExistingInstallDir <> '');
end;

function IsWebView2RuntimeInstalledIn(RootKey: Integer): Boolean;
var
  Version: string;
begin
  Version := '';
  Result := RegQueryStringValue(RootKey,
    'Software\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}',
    'pv', Version) and (Version <> '') and (Version <> '0.0.0.0');
end;

function IsWebView2RuntimeInstalled: Boolean;
begin
  Result := False;

  { Check both registry views for machine-wide and per-user installations. }
  if IsWin64 then
  begin
    Result :=
      IsWebView2RuntimeInstalledIn(HKLM32) or
      IsWebView2RuntimeInstalledIn(HKCU32) or
      IsWebView2RuntimeInstalledIn(HKLM64) or
      IsWebView2RuntimeInstalledIn(HKCU64);
  end
  else
    Result :=
      IsWebView2RuntimeInstalledIn(HKLM) or
      IsWebView2RuntimeInstalledIn(HKCU);
end;

procedure InitializeWizard;
begin
  IsUpdateInstallation := FindExistingInstallDir <> '';
  if IsUpdateInstallation then
  begin
    WizardForm.Caption := CustomMessage('UpdateProgressTitle');
    WizardForm.WelcomeLabel1.Caption := CustomMessage('WelcomeUpdateTitle');
    WizardForm.WelcomeLabel2.Caption := CustomMessage('WelcomeUpdateBody');
  end;
end;

procedure CurPageChanged(CurPageID: Integer);
begin
  if IsUpdateInstallation and (CurPageID = wpInstalling) then
  begin
    WizardForm.PageNameLabel.Caption := CustomMessage('UpdateProgressTitle');
    WizardForm.PageDescriptionLabel.Caption := CustomMessage('UpdateProgressBody');
    WizardForm.Caption := CustomMessage('UpdateProgressTitle');
  end;
end;
