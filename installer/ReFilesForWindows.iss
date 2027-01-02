; ReFilesForWindows Inno Setup 6 Bilingual Installer Script (zh-CN / en-US)
#ifndef AppVersion
  #define AppVersion "1.10.0"
#endif
#ifndef StageDir
  #define StageDir "..\artifacts\.installer-stage"
#endif
#ifndef OutputDir
  #define OutputDir "..\artifacts"
#endif

[Setup]
AppId={{8E3C6F2A-7B41-4F92-9A3D-1C5E8A2B7D40}
AppName=ReFilesForWindows
AppVersion={#AppVersion}
AppVerName=ReFilesForWindows {#AppVersion}
AppPublisher=Echo65213
AppPublisherURL=https://github.com/Echo65213/ReFilesForWindows
AppSupportURL=https://github.com/Echo65213/ReFilesForWindows/issues
DefaultDirName={autopf}\ReFilesForWindows
DefaultGroupName=ReFilesForWindows
DisableProgramGroupPage=yes
LicenseFile=..\LICENSE
OutputDir={#OutputDir}
OutputBaseFilename=ReFilesForWindows-{#AppVersion}-安装版
SetupIconFile=..\src\ReFilesForWindows.ico
UninstallDisplayIcon={app}\ReFilesForWindows.exe
UninstallDisplayName=ReFilesForWindows
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
ShowLanguageDialog=auto
LanguageDetectionMethod=uilanguage
CloseApplications=force
CloseApplicationsFilter=*.exe
RestartApplications=no

[Languages]
Name: "chinesesimplified"; MessagesFile: "compiler:Default.isl,ChineseSimplified.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[Messages]
english.WelcomeLabel2=This will install [name/ver] on your computer.%n%nThe .NET 10 runtime is bundled — no extra dependencies are required.%nUpgrading or uninstalling will never delete your existing backup history.
english.ConfirmUninstall=Are you sure you want to completely remove %1?%n%n(Only the application and startup entry will be removed; your backup repositories remain intact.)

[CustomMessages]
chinesesimplified.CreateDesktopIcon=创建桌面快捷方式
chinesesimplified.ShortcutsGroup=快捷方式：
chinesesimplified.UninstallShortcut=卸载 ReFilesForWindows
chinesesimplified.LaunchApp=立即启动 ReFilesForWindows
english.CreateDesktopIcon=Create a desktop shortcut
english.ShortcutsGroup=Additional shortcuts:
english.UninstallShortcut=Uninstall ReFilesForWindows
english.LaunchApp=Launch ReFilesForWindows

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:ShortcutsGroup}"

[Files]
Source: "{#StageDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\ReFilesForWindows"; Filename: "{app}\ReFilesForWindows.exe"
Name: "{group}\{cm:UninstallShortcut}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\ReFilesForWindows"; Filename: "{app}\ReFilesForWindows.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\ReFilesForWindows.exe"; Description: "{cm:LaunchApp}"; Flags: nowait postinstall skipifsilent

[Code]
procedure StopRunningApp();
var
  ResultCode: Integer;
begin
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/IM ReFilesForWindows.exe /F', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/IM ReFilesForWindowns.exe /F', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Sleep(400);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  StopRunningApp();
  Result := '';
end;

function InitializeUninstall(): Boolean;
begin
  StopRunningApp();
  Result := True;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  ResultCode: Integer;
begin
  if CurUninstallStep = usUninstall then
  begin
    RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'ReFilesForWindows');
    RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'ReFilesForWindowns');
    Exec(ExpandConstant('{sys}\schtasks.exe'), '/Delete /TN "ReFilesForWindows" /F', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  end;
end;
