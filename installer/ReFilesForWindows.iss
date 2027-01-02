; ReFilesForWindows Inno Setup 6 Bilingual Installer Script (zh-CN / en-US)
#ifndef AppVersion
  #define AppVersion "1.1.1"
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
chinesesimplified.CloseApp=请从托盘退出 ReFilesForWindows 后重试。如程序以管理员身份运行，请使用相同权限。
english.CloseApp=Exit ReFilesForWindows from the tray and retry. If it is running as administrator, use the same privileges.
chinesesimplified.TaskWarning=无法确认高权限登录任务已清除。请以管理员身份检查任务计划程序中的 ReFilesForWindows。
english.TaskWarning=Could not confirm removal of the elevated logon task. Check ReFilesForWindows in Task Scheduler as administrator.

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
function StopRunningApp(): Boolean;
var
  ResultCode: Integer;
  AppName: String;
  I: Integer;
begin
  Result := False;
  for I := 0 to 1 do
  begin
    if I = 0 then AppName := 'ReFilesForWindows.exe'
    else AppName := 'ReFilesForWindowns.exe';
    if not Exec(ExpandConstant('{sys}\taskkill.exe'), '/IM ' + AppName + ' /F', '', SW_HIDE, ewWaitUntilTerminated, ResultCode) then Exit;
    { 128 means no matching process. }
    if (ResultCode <> 0) and (ResultCode <> 128) then Exit;
  end;
  Sleep(400);
  Result := True;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  if StopRunningApp() then Result := ''
  else Result := CustomMessage('CloseApp');
end;

function InitializeUninstall(): Boolean;
begin
  Result := StopRunningApp();
  if not Result then SuppressibleMsgBox(CustomMessage('CloseApp'), mbError, MB_OK, IDOK);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Scheduler, Folder, Task: Variant;
  TaskExists: Boolean;
begin
  if CurUninstallStep = usUninstall then
  begin
    RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'ReFilesForWindows');
    RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'ReFilesForWindowns');
    TaskExists := RegKeyExists(HKLM64, 'SOFTWARE\Microsoft\Windows NT\CurrentVersion\Schedule\TaskCache\Tree\ReFilesForWindows');
    try
      Scheduler := CreateOleObject('Schedule.Service');
      Scheduler.Connect();
      Folder := Scheduler.GetFolder('\');
      Task := Folder.GetTask('ReFilesForWindows');
      TaskExists := True;
      if (Task.Definition.Actions.Count >= 1) and
         (CompareText(Task.Definition.Actions.Item(1).Path, ExpandConstant('{app}\ReFilesForWindows.exe')) = 0) then
        Folder.DeleteTask('ReFilesForWindows', 0);
    except
      Log(GetExceptionMessage);
      if TaskExists then
        SuppressibleMsgBox(CustomMessage('TaskWarning'), mbError, MB_OK, IDOK);
    end;
  end;
end;
