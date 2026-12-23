#ifndef AppVersion
  #define AppVersion "0.1.0"
#endif

#define AppName "3rad"
#define AppPublisher "zmlsaggg"
#define BuildDir "..\\artifacts\\3rad"

[Setup]
AppId={{F11471B9-25EA-4AE8-98D1-3A4D0B000001}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppPublisher}
DefaultDirName={autopf}\3rad
DefaultGroupName=3rad
DisableProgramGroupPage=yes
DisableDirPage=auto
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

[Tasks]
Name: "desktopicon"; Description: "Создать ярлык на рабочем столе"; GroupDescription: "Дополнительные ярлыки:"; Flags: unchecked

[Files]
Source: "{#BuildDir}\*"; DestDir: "{app}"; Excludes: "runtime\*"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#BuildDir}\runtime\windowsdesktop-runtime-10.0.16-win-x64.exe"; DestDir: "{tmp}"; Flags: ignoreversion
Source: "{#BuildDir}\runtime\MicrosoftEdgeWebView2Setup.exe"; DestDir: "{tmp}"; Flags: ignoreversion
Source: "..\LICENSE"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\3rad"; Filename: "{app}\3rad.exe"; WorkingDir: "{app}"
Name: "{autodesktop}\3rad"; Filename: "{app}\3rad.exe"; WorkingDir: "{app}"; Tasks: desktopicon
Name: "{group}\Удалить 3rad"; Filename: "{uninstallexe}"

[Run]
Filename: "{tmp}\windowsdesktop-runtime-10.0.16-win-x64.exe"; Parameters: "/install /quiet /norestart"; StatusMsg: "Установка .NET 10 Desktop Runtime..."; Flags: waituntilterminated runhidden
Filename: "{tmp}\MicrosoftEdgeWebView2Setup.exe"; Parameters: "/silent /install"; StatusMsg: "Установка Microsoft Edge WebView2..."; Flags: waituntilterminated runhidden
Filename: "{app}\3rad.exe"; Description: "Запустить 3rad"; WorkingDir: "{app}"; Flags: postinstall nowait skipifsilent

[UninstallDelete]
Type: filesandordirs; Name: "{app}\extensions"

[Code]
procedure InitializeWizard;
begin
  if WizardForm.PrevAppDir <> '' then
  begin
    WizardForm.WelcomeLabel1.Caption := CustomMessage('WelcomeUpdateTitle');
    WizardForm.WelcomeLabel2.Caption := CustomMessage('WelcomeUpdateBody');
  end;
end;
