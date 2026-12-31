; ReFilesForWindows Inno Setup 6 中文安装脚本
#ifndef AppVersion
  #define AppVersion "0.3.0"
#endif
#ifndef StageDir
  #define StageDir "..\artifacts\installer-stage"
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
OutputBaseFilename=ReFilesForWindows-Setup-{#AppVersion}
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
CloseApplications=force
CloseApplicationsFilter=*.exe
RestartApplications=no

[Languages]
Name: "chinesesimplified"; MessagesFile: "compiler:Default.isl"

[Messages]
SetupWindowTitle=安装 — %1
UninstallAppFullTitle=卸载 %1
ButtonNext=下一步(&N) >
ButtonBack=< 上一步(&B)
ButtonInstall=立即安装(&I)
ButtonFinish=完成(&F)
ButtonCancel=取消
ButtonYes=是(&Y)
ButtonNo=否(&N)
ButtonBrowse=浏览(&R)…
WelcomeLabel1=欢迎安装 [name]
WelcomeLabel2=即将安装 [name/ver] 到您的电脑。%n%n本安装包已内置 .NET 10 运行环境，无需额外安装依赖。%n升级或卸载不会删除您已保存的历史备份文件。
WizardLicense=许可协议
LicenseLabel=继续安装前，请阅读以下 MIT 开源许可协议。
LicenseAccepted=我同意此协议(&A)
LicenseNotAccepted=我不同意此协议(&D)
WizardSelectDir=选择安装位置
SelectDirDesc=您想将 [name] 安装在哪里？
SelectDirLabel3=安装程序将把 [name] 安装到以下文件夹。
SelectDirBrowseLabel=点击「下一步」继续，或点击「浏览」选择其他安装目录。
DiskSpaceMBLabel=至少需要 [mb] MB 可用磁盘空间。
WizardSelectTasks=选择附加任务
SelectTasksDesc=安装程序还可以同时为您完成以下设置：
SelectTasksLabel2=勾选您希望在安装 [name] 时执行的附加任务，然后点击「下一步」。
WizardReady=准备安装
ReadyLabel1=安装程序现已准备好在您的电脑上安装 [name]。
ReadyLabel2a=点击「立即安装」开始安装，或点击「上一步」修改设置。
WizardInstalling=正在安装
InstallingLabel=正在安装 [name]，请稍候…
FinishedHeadingLabel=[name] 安装完成
FinishedLabelNoIcons=已在您的电脑上安装 [name]。
FinishedLabel=已在您的电脑上安装 [name]。您可以通过桌面或开始菜单快捷方式启动它。
ClickFinish=点击「完成」退出安装向导。
RunEntryShellExec=立即启动 %1
ConfirmUninstall=确定要卸载 %1 吗？%n%n（仅移除软件本身和开机自启项，您的历史备份数据会完整保留。）
UninstallStatusLabel=正在卸载 %1，请稍候…
UninstalledAll=%1 已成功从您的电脑移除。
ExitSetupTitle=退出安装
ExitSetupMessage=安装尚未完成。如果现在退出，程序将不会被安装。%n%n确定要退出吗？

[Tasks]
Name: "desktopicon"; Description: "创建桌面快捷方式"; GroupDescription: "快捷方式："

[Files]
Source: "{#StageDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\ReFilesForWindows"; Filename: "{app}\ReFilesForWindows.exe"
Name: "{group}\卸载 ReFilesForWindows"; Filename: "{uninstallexe}"
Name: "{autodesktop}\ReFilesForWindows"; Filename: "{app}\ReFilesForWindows.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\ReFilesForWindows.exe"; Description: "立即启动 ReFilesForWindows"; Flags: nowait postinstall skipifsilent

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
begin
  if CurUninstallStep = usUninstall then
  begin
    RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'ReFilesForWindows');
    RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'ReFilesForWindowns');
  end;
end;
