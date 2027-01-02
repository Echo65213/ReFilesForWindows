using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Forms=System.Windows.Forms;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using static TimeBackup.Storage;
using static TimeBackup.L10n;

namespace TimeBackup;

sealed partial class Program : Application
{
    [GeneratedRegex(@"^(\d+(?:\.\d+)?)%")]
    private static partial Regex PercentRegex();
    [StructLayout(LayoutKind.Sequential)]
    struct SecurityAttributes { public int Length; public IntPtr Descriptor; public bool Inherit; }
    [DllImport("kernel32.dll")]
    static extern bool SetProcessWorkingSetSize(IntPtr proc,IntPtr min,IntPtr max);
    [DllImport("advapi32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern bool ConvertStringSecurityDescriptorToSecurityDescriptorW(string sddl,uint revision,out IntPtr descriptor,out uint size);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern SafeWaitHandle CreateEventW(ref SecurityAttributes attributes,bool manualReset,bool initialState,string name);
    [DllImport("kernel32.dll")]
    static extern IntPtr LocalFree(IntPtr handle);
    public Plan? Plan;
    public bool IsRestoreOnly=>Plan is {Sources.Length:0};
    public volatile bool Paused;
    public bool Busy=>cancel!=null;
    public string? ActiveTask {get;private set;}
    public bool IsBackupTask {get;private set;}
    public bool IsScheduledBackup {get;private set;}
    public bool QuietTask {get;private set;}
    public double? ProgressPercent {get;private set;}
    public EngineProgress? DetailedProgress {get;private set;}
    public string Message="";
    public event Action? Changed;
    MainWindow? window;
    Forms.NotifyIcon? tray;
    CancellationTokenSource? cancel;
    Mutex? instanceGate;
    readonly System.Windows.Threading.DispatcherTimer alarm=new();
    DateTime due;
    bool exiting;
    int failures;
    string? configError;
    static string Settings=>Path.Combine(Home,"settings-v3.json");
    static string PauseFile=>Path.Combine(Home,"paused-v3");
    public string? PendingNotice {get;set;}
    const string RunKeyPath=@"Software\Microsoft\Windows\CurrentVersion\Run";
    const string RunValueName="ReFilesForWindows";
    const string LegacyRunValueName="ReFilesForWindowns";
    const string ScheduledTaskName="ReFilesForWindows";

    [STAThread]
    static void Main(string[] args)
    {
        try{RunInstance(args);}
        catch(UnauthorizedAccessException ex) when(Current==null){
            L10n.Load(Home);
            MessageBox.Show(T("无法唤起已运行的程序，请从系统托盘打开，或以相同权限启动。","Cannot activate the running instance. Open it from the tray or start with the same privileges.")+
                Environment.NewLine+ex.Message,"ReFilesForWindows",MessageBoxButton.OK,MessageBoxImage.Warning);
        }
    }
    static EventWaitHandle CreateShowEvent(string eventName)
    {
        using var identity=WindowsIdentity.GetCurrent();
        var user=identity.User!;
        // Set both the user-only DACL and a Medium integrity SACL so a standard-privilege
        // launch can signal an elevated (VSS) instance across Windows MIC.
        if(ConvertStringSecurityDescriptorToSecurityDescriptorW($"D:P(A;;GA;;;{user.Value})S:(ML;;NW;;;ME)",1,out var sd,out _)){
            try{
                var sa=new SecurityAttributes{Length=Marshal.SizeOf<SecurityAttributes>(),Descriptor=sd};
                var handle=CreateEventW(ref sa,false,false,eventName);
                if(!handle.IsInvalid){
                    var ev=new EventWaitHandle(false,EventResetMode.AutoReset);
                    var prev=ev.SafeWaitHandle;
                    ev.SafeWaitHandle=handle;
                    prev.Dispose();
                    return ev;
                }
                handle.Dispose();
            }finally{LocalFree(sd);}
        }
        var security=new EventWaitHandleSecurity();
        security.AddAccessRule(new EventWaitHandleAccessRule(user,EventWaitHandleRights.FullControl,AccessControlType.Allow));
        return EventWaitHandleAcl.Create(false,EventResetMode.AutoReset,eventName,out _,security);
    }
    static void RunInstance(string[] args)
    {
        bool waitRestart=args.Contains("--wait-restart");
        string mutexName=@"Local\TimeBackup_v01_"+Environment.UserName;
        string eventName=@"Local\TimeBackupShow_v01_"+Environment.UserName;
        Mutex? gate=null;
        bool first=false;
        for(int attempt=0;attempt<(waitRestart?50:1);attempt++){
            try{gate=new Mutex(true,mutexName,out first);}
            catch(UnauthorizedAccessException){break;}
            if(first)break;
            gate.Dispose();
            gate=null;
            if(waitRestart)Thread.Sleep(100);
        }
        if(!first){
            for(int attempt=0;attempt<10;attempt++){
                if(EventWaitHandleAcl.TryOpenExisting(eventName,EventWaitHandleRights.Modify,out var existing)){
                    using(existing)existing.Set();
                    return;
                }
                Thread.Sleep(50);
            }
            L10n.Load(Home);
            throw new UnauthorizedAccessException(T("无法访问窗口通知事件","Window notification event unavailable"));
        }
        using var show=CreateShowEvent(eventName);
        var app=new Program{ShutdownMode=ShutdownMode.OnExplicitShutdown,instanceGate=gate};
        var wait=ThreadPool.RegisterWaitForSingleObject(show,(_,_)=>app.Dispatcher.InvokeAsync(app.ShowWindow),null,-1,false);
        app.Startup+=(_,_)=>app.Start(args.Contains("--tray"),args.Contains("--enable-vss"));
        try{app.Run();}
        finally{
            wait.Unregister(null);
            app.ReleaseInstanceGate();
        }
    }
    void ReleaseInstanceGate()
    {
        if(instanceGate==null)return;
        try{instanceGate.ReleaseMutex();}catch{}
        instanceGate.Dispose();
        instanceGate=null;
    }
    public string ScheduleStatus
    {
        get{
            if(Plan==null&&!string.IsNullOrEmpty(configError))return T("配置未加载：","Failed to load settings: ")+configError;
            if(Plan==null)return T("请先在设置中添加来源和备份位置","Open Settings to add source folders and a backup location");
            if(IsRestoreOnly)return T("仅恢复模式 · 可浏览和取回历史文件，在设置中添加来源后可继续备份","Restore-only mode · Browse and recover files; add sources in Settings to resume backups");
            if(Paused)return T("自动备份已暂停","Automatic backup paused");
            return Plan.Minutes switch{
                0=>T("当前为手动备份模式","Manual backup mode"),
                15=>T("自动备份已开启 · 每 15 分钟","Auto backup active · Every 15 min"),
                30=>T("自动备份已开启 · 每 30 分钟","Auto backup active · Every 30 min"),
                60=>T("自动备份已开启 · 每小时","Auto backup active · Hourly"),
                1440=>T($"自动备份已开启 · 每天 {Plan.Hour:00}:00",$"Auto backup active · Daily at {Plan.Hour:00}:00"),
                _=>T("自动备份已开启","Auto backup active")
            };
        }
    }
    void OnLanguageChanged()=>Changed?.Invoke();
    void Start(bool background,bool enableVss)
    {
        L10n.Load(Home);
        ThemeManager.Initialize(Home);
        _=Task.Run(Engine.CleanPreviews);
        L10n.LanguageChanged+=OnLanguageChanged;
        var menu=new Forms.ContextMenuStrip();
        var openItem=menu.Items.Add("",null,(_,_)=>ShowWindow());
        var backupItem=menu.Items.Add("",null,(_,_)=>Backup());
        var logsItem=menu.Items.Add("",null,(_,_)=>{ShowWindow();window?.ShowLogs();});
        var pauseItem=menu.Items.Add("",null,(_,_)=>TogglePause());
        var settingsItem=menu.Items.Add("",null,(_,_)=>{ShowWindow();window?.Edit();});
        var exitItem=menu.Items.Add("",null,(_,_)=>{
            if(Busy&&MessageBox.Show(T("正在执行任务，取消任务并退出？","A task is currently running. Cancel it and exit?"),"ReFilesForWindows",MessageBoxButton.YesNo)!=MessageBoxResult.Yes)return;
            exiting=true;
            if(Busy)cancel!.Cancel();else Shutdown();
        });
        menu.Opening+=(_,_)=>{
            openItem.Text=T("打开 ReFilesForWindows","Open ReFilesForWindows");
            backupItem.Enabled=!Busy&&!Paused&&Plan!=null&&!IsRestoreOnly;
            backupItem.Text=Busy?T($"正在执行{ActiveTask??"任务"}…",$"Running {ActiveTask??"task"}…"):T("立即备份","Back Up Now");
            logsItem.Text=T("备份日志","Backup Logs");
            pauseItem.Text=Paused?T("继续任务","Resume"):T("暂停任务","Pause");
            settingsItem.Text=T("设置","Settings");
            settingsItem.Enabled=!Busy;
            exitItem.Text=T("退出","Exit");
        };
        System.Drawing.Icon trayIcon;
        using(var iconStream=GetResourceStream(new Uri("ReFilesForWindows.ico",UriKind.Relative)).Stream)
            trayIcon=new System.Drawing.Icon(iconStream,Forms.SystemInformation.SmallIconSize);
        tray=new Forms.NotifyIcon{Icon=trayIcon,Text="ReFilesForWindows",ContextMenuStrip=menu,Visible=true};
        tray.DoubleClick+=(_,_)=>ShowWindow();
        SystemEvents.PowerModeChanged+=OnPowerModeChanged;
        Exit+=(_,_)=>{ThemeManager.Shutdown();SystemEvents.PowerModeChanged-=OnPowerModeChanged;L10n.LanguageChanged-=OnLanguageChanged;alarm.Stop();tray.Visible=false;tray.Dispose();trayIcon.Dispose();menu.Dispose();};
        alarm.Tick+=(_,_)=>{alarm.Stop();if(!Busy&&!Paused)Backup(scheduled:true);};
        try{
            Paused=File.Exists(PauseFile);
            if(File.Exists(Settings)){
                Plan=Read<Plan>(Settings);
                if(Plan.Sources==null||Plan.QuotaBytes<0||Plan.Minutes is not (0 or 15 or 30 or 60 or 1440)||Plan.Hour is <0 or >23)
                    throw new IOException(T("配置格式不正确","Invalid settings format"));
                if(enableVss&&ShadowSet.IsElevated&&!Plan.UseVss&&!IsRestoreOnly){
                    Plan=Plan with {UseVss=true};
                    Save(Settings,Plan);
                    PendingNotice=T("已以管理员身份启用卷影快照（VSS）","Windows Volume Shadow Copy (VSS) enabled with Administrator privileges");
                }
                if(Plan.Login&&!IsRestoreOnly){
                    string? warning;
                    try{warning=SyncStartup(true,Plan.UseVss,onLaunch:true);}
                    catch(Exception ex){
                        warning=T("登录自启设置失败：","Startup configuration failed: ")+ex.Message;
                    }
                    if(warning!=null)tray.ShowBalloonTip(5000,"ReFilesForWindows",warning,Forms.ToolTipIcon.Warning);
                }
                Schedule();
            }
        }catch(Exception e){Plan=null;configError=e.Message;background=false;}
        if(!background)ShowWindow();
    }
    static int RunSchtasks(params string[] arguments)
    {
        var psi=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"schtasks.exe")){
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true
        };
        foreach(var a in arguments)psi.ArgumentList.Add(a);
        using var proc=Process.Start(psi)??throw new IOException("schtasks.exe failed to start");
        if(!proc.WaitForExit(10000)){
            try{proc.Kill();}catch{}
            throw new IOException(T("配置高权限计划任务超时","Timed out configuring elevated startup task"));
        }
        return proc.ExitCode;
    }
    static void InstallElevatedStartupTask(string exePath)
    {
        var sid=System.Security.Principal.WindowsIdentity.GetCurrent().User?.Value
            ??throw new IOException(T("无法读取当前用户身份","Unable to resolve current user SID"));
        string escSid=System.Security.SecurityElement.Escape(sid)??sid;
        string escExe=System.Security.SecurityElement.Escape(exePath)??exePath;
        string xml=$"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <Triggers>
                <LogonTrigger>
                  <Enabled>true</Enabled>
                  <UserId>{escSid}</UserId>
                </LogonTrigger>
              </Triggers>
              <Principals>
                <Principal id="Author">
                  <UserId>{escSid}</UserId>
                  <LogonType>InteractiveToken</LogonType>
                  <RunLevel>HighestAvailable</RunLevel>
                </Principal>
              </Principals>
              <Settings>
                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <AllowHardTerminate>false</AllowHardTerminate>
                <StartWhenAvailable>true</StartWhenAvailable>
                <AllowStartOnDemand>true</AllowStartOnDemand>
                <Enabled>true</Enabled>
                <Hidden>false</Hidden>
                <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
              </Settings>
              <Actions Context="Author">
                <Exec>
                  <Command>{escExe}</Command>
                  <Arguments>--tray</Arguments>
                </Exec>
              </Actions>
            </Task>
            """;
        var xmlPath=Path.Combine(Path.GetTempPath(),"ReFilesForWindows-task-"+Guid.NewGuid().ToString("N")+".xml");
        try{
            File.WriteAllText(xmlPath,xml,System.Text.Encoding.Unicode);
            if(RunSchtasks("/Create","/TN",ScheduledTaskName,"/XML",xmlPath,"/F")!=0)
                throw new IOException(T("注册高权限开机任务失败","Failed to register elevated logon task"));
        }finally{
            try{if(File.Exists(xmlPath))File.Delete(xmlPath);}catch{}
        }
    }
    static bool IsCurrentUser(string? owner,WindowsIdentity identity)
    {
        if(string.IsNullOrWhiteSpace(owner))return false;
        var currentSid=identity.User;
        if(currentSid!=null&&string.Equals(owner,currentSid.Value,StringComparison.OrdinalIgnoreCase))return true;
        if(string.Equals(owner,identity.Name,StringComparison.OrdinalIgnoreCase))return true;
        if(currentSid!=null){
            try{
                if(owner.StartsWith("S-1-",StringComparison.OrdinalIgnoreCase))
                    return new SecurityIdentifier(owner).Equals(currentSid);
                return ((SecurityIdentifier)new NTAccount(owner).Translate(typeof(SecurityIdentifier))).Equals(currentSid);
            }catch(Exception ex) when(ex is IdentityNotMappedException or ArgumentException or SystemException){}
        }
        return false;
    }
    static bool ReconcileStartupTask(bool keepElevated)
    {
        // The scheduler API distinguishes a missing task from access denied without parsing localized output.
        dynamic scheduler=Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service",true)!)!;
        scheduler.Connect();
        dynamic folder=scheduler.GetFolder(@"\");
        try{
            dynamic task=folder.GetTask(ScheduledTaskName);
            string? owner=task.Definition.Principal.UserId;
            using var identity=WindowsIdentity.GetCurrent();
            if(!IsCurrentUser(owner,identity))
                throw new IOException(T("同名登录任务属于其他用户，无法修改","The logon task belongs to another user"));
            if(keepElevated&&string.Equals((string)task.Definition.Actions.Item(1).Path,Environment.ProcessPath,StringComparison.OrdinalIgnoreCase))
                return true;
            folder.DeleteTask(ScheduledTaskName,0);
        }catch(Exception ex) when(ex.HResult==unchecked((int)0x80070002)){
            // Already absent.
        }catch(Exception ex) when(ex is UnauthorizedAccessException or COMException){
            throw new IOException(keepElevated
                ?T("无法访问高权限登录任务，请以管理员身份重新保存设置。","Cannot access the elevated logon task. Save settings again as administrator.")
                :T("无法移除高权限登录任务，请以管理员身份重新保存设置。","Cannot remove the elevated logon task. Save settings again as administrator."),ex);
        }
        return false;
    }
    static string? SyncStartup(bool enabled,bool useVss,bool onLaunch=false)
    {
        if(string.IsNullOrWhiteSpace(Environment.ProcessPath))return null;
        string expected="\""+Environment.ProcessPath+"\" --tray";
        using var key=Registry.CurrentUser.CreateSubKey(RunKeyPath);
        if(key.GetValue(LegacyRunValueName)!=null)key.DeleteValue(LegacyRunValueName,false);
        if(enabled&&useVss){
            bool elevated=ShadowSet.IsElevated;
            if(elevated)InstallElevatedStartupTask(Environment.ProcessPath);
            if(elevated||ReconcileStartupTask(true)){
                key.DeleteValue(RunValueName,false);
                return null;
            }
        }
        if(enabled){
            if(!string.Equals(key.GetValue(RunValueName) as string,expected,StringComparison.OrdinalIgnoreCase))
                key.SetValue(RunValueName,expected);
        }else{
            key.DeleteValue(RunValueName,false);
        }
        // Routine launches at standard privilege can maintain the Run entry.
        // Clean up a previous elevated task when saving settings or running elevated.
        if(enabled&&useVss||onLaunch&&!ShadowSet.IsElevated)return null;
        try{ReconcileStartupTask(false);}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or COMException){
            var status=enabled?T("普通登录自启项已更新。","The standard logon entry was updated.")
                :T("普通登录自启项已关闭。","The standard logon entry was disabled.");
            return status+Environment.NewLine+ex.Message;
        }
        return null;
    }
    public bool RestartAsAdmin(bool enableVss=false)
    {
        if(Busy||string.IsNullOrWhiteSpace(Environment.ProcessPath))return false;
        try{
            string args=enableVss?"--wait-restart --enable-vss":"--wait-restart";
            Process.Start(new ProcessStartInfo(Environment.ProcessPath,args){UseShellExecute=true,Verb="runas"});
            exiting=true;
            ReleaseInstanceGate();
            Shutdown();
            return true;
        }catch(Win32Exception ex) when(ex.NativeErrorCode==1223){
            return false;
        }
    }
    void TrimMemoryIfBackground()
    {
        if(exiting||window!=null||Busy)return;
        _=Task.Run(()=>{
            GC.Collect(GC.MaxGeneration,GCCollectionMode.Optimized,blocking:false);
            try{
                using var proc=Process.GetCurrentProcess();
                SetProcessWorkingSetSize(proc.Handle,(IntPtr)(-1),(IntPtr)(-1));
            }catch{}
        });
    }
    void ShowWindow()
    {
        if(exiting)return;
        if(window==null){
            window=new MainWindow(this);
            window.Closed+=(_,_)=>{window=null;TrimMemoryIfBackground();};
            window.Show();
        }
        if(window.WindowState==WindowState.Minimized)window.WindowState=WindowState.Normal;
        window.Activate();
    }
    public void Apply(Plan p,bool preserveSchedule=false)
    {
        Directory.CreateDirectory(Home);
        Save(Settings,p);
        Plan=p;
        if(!preserveSchedule)failures=0;
        configError=null;
        Schedule(preserveSchedule);
        string? warning;
        try{warning=SyncStartup(p.Login,p.UseVss);}
        catch(Exception ex){
            warning=T("登录自启设置失败：","Startup configuration failed: ")+ex.Message;
        }
        if(warning!=null){
            var message=T("设置已保存。","Settings saved.")+Environment.NewLine+warning;
            if(window!=null)MessageBox.Show(window,message,"ReFilesForWindows",MessageBoxButton.OK,MessageBoxImage.Warning);
            else MessageBox.Show(message,"ReFilesForWindows",MessageBoxButton.OK,MessageBoxImage.Warning);
        }
        Changed?.Invoke();
    }
    public void TogglePause()
    {
        try{
            Directory.CreateDirectory(Home);
            if(Paused)File.Delete(PauseFile);else File.WriteAllText(PauseFile,"1");
            Paused=!Paused;
            if(Paused)alarm.Stop();else Schedule();
            Changed?.Invoke();
        }catch(Exception ex){MessageBox.Show(ex.Message);}
    }
    public string IdleMode=>Paused
        ?T("已暂停","Paused")
        :Plan==null?T("未配置","Not configured")
        :IsRestoreOnly?T("仅恢复","Restore only")
        :Plan.Minutes==0?T("手动备份","Manual only")
        :T("下次备份 ","Next backup ")+due.ToString("MM/dd HH:mm");
    public string Mode=>Paused
        ?(Busy?T($"已暂停（{ActiveTask??"任务"}）",$"Paused ({ActiveTask??"task"})"):T("已暂停","Paused"))
        :Busy?T($"正在执行{ActiveTask??"任务"}…",$"Running {ActiveTask??"task"}…")
        :IdleMode;
    void OnPowerModeChanged(object sender,PowerModeChangedEventArgs e)
    {
        if(e.Mode!=PowerModes.Resume)return;
        Dispatcher.InvokeAsync(()=>{
            if(exiting||Plan==null||IsRestoreOnly||Plan.Minutes==0||Paused||Busy)return;
            Schedule(preserve:true);
            Changed?.Invoke();
        });
    }
    void Schedule(bool preserve=false)
    {
        alarm.Stop();
        if(Plan==null||IsRestoreOnly||Plan.Minutes==0||Paused||Busy)return;
        var now=DateTime.Now;
        if(preserve&&due!=default){
            if(due<=now)due=now.AddSeconds(30);
        }else{
            due=Plan.Minutes==1440?now.Date.AddHours(Plan.Hour):now.AddMinutes(Plan.Minutes);
            if(due<=now)due=due.AddDays(1);
            if(failures>0)due=now.AddMinutes(failures==1?5:failures==2?15:60);
        }
        alarm.Interval=due-now;
        alarm.Start();
    }
    public void Cancel(){cancel?.Cancel();Message=T("正在取消…","Cancelling…");Changed?.Invoke();}
    static void TryRecordRun(RunRecord record)
    {
        try{RecordRun(record);}catch{}
    }

    static string BuildRunLogNote(Snapshot s,Engine engine)
    {
        var parts=new List<string>{
            s.Partial?s.StatusText:(s.UsedVss?T("完整备份成功（VSS）","Full backup succeeded (VSS)"):T("完整备份成功","Full backup succeeded"))
        };
        if(s.Partial&&s.UsedVss)parts.Add("VSS");
        if(engine.ResumedBytes>0)parts.Add(T($"续传复用 {engine.ResumedBytes/1048576d:N1} MiB",$"Resumed {engine.ResumedBytes/1048576d:N1} MiB"));
        if(engine.RemovedSnapshots>0)parts.Add(T($"清理 {engine.RemovedSnapshots} 个旧时间点",$"Pruned {engine.RemovedSnapshots} old snapshots"));
        if(engine.CacheWarning!=null)parts.Add(engine.CacheWarning);
        return string.Join(" · ",parts);
    }

    public void MigrateRepository(string newTarget)
    {
        if(Busy){
            if(window!=null)
                MessageBox.Show(window,T($"当前正在执行{ActiveTask??"任务"}，请等待完成后再迁移。",$"A task ({ActiveTask??"task"}) is running. Wait for it to finish before migrating."),T("任务正在进行中","Task in Progress"),MessageBoxButton.OK,MessageBoxImage.Information);
            return;
        }
        if(Paused){
            if(window!=null)
                MessageBox.Show(window,T("当前已暂停任务，请先点击「继续」后再迁移。","Tasks are paused. Click Resume before migrating."),T("任务已暂停","Paused"),MessageBoxButton.OK,MessageBoxImage.Information);
            return;
        }
        if(Plan is not Plan current)return;
        string oldTarget=current.Target;
        Plan? migrated=null;
        Execute(engine=>{
            migrated=engine.Migrate(current,newTarget);
            return T($"已迁移至 {migrated.Target}",$"Migrated to {migrated.Target}");
        },taskName:T("迁移备份仓库","Repository migration"),backup:false,onBackupDone:(_,msg)=>{
            if(migrated is not Plan nextPlan)return;
            Apply(nextPlan,preserveSchedule:true);
            window?.ResetAndLoadHistory();
            var detail=T(
                $"备份仓库已完整迁移并自动切换到新位置：\n{nextPlan.Target}\n\n所有历史时间点、文件版本与索引均已校验保留。\n原备份目录（{oldTarget}）未被删除，确认浏览和取回正常后，可自行手动删除原目录释放旧盘空间。",
                $"Backup repository has been migrated and activated at:\n{nextPlan.Target}\n\nAll snapshots, versions, and the SQLite index are intact.\nThe original folder ({oldTarget}) was retained; after verifying everything works, you may manually delete it to reclaim disk space.");
            string title=T("备份仓库迁移完成","Migration Complete");
            if(window!=null)MessageBox.Show(window,detail,title,MessageBoxButton.OK,MessageBoxImage.Information);
            else tray?.ShowBalloonTip(5000,title,msg,Forms.ToolTipIcon.Info);
        });
    }

    public void Backup(bool scheduled=false)
    {
        if(Busy){
            if(!scheduled&&window!=null)
                MessageBox.Show(window,
                    T($"当前正在执行{ActiveTask??"备份任务"}，请等待完成后再手动备份。",$"A task ({ActiveTask??"backup"}) is already running. Wait for it to finish before starting a manual backup."),
                    T("任务正在进行中","Task in Progress"),MessageBoxButton.OK,MessageBoxImage.Information);
            return;
        }
        if(Paused){
            if(!scheduled&&window!=null)
                MessageBox.Show(window,
                    T("当前已暂停任务，请先点击「继续」后再执行备份。","Backups are paused. Click Resume before running a backup."),
                    T("任务已暂停","Paused"),MessageBoxButton.OK,MessageBoxImage.Information);
            return;
        }
        if(Plan==null||IsRestoreOnly){
            if(scheduled)return;
            ShowWindow();window?.Edit();return;
        }
        var plan=Plan;
        Snapshot? produced=null;
        var runStart=DateTime.UtcNow;
        Execute(engine=>{
            try{
                var s=engine.Backup(plan);
                produced=s;
                var logNote=BuildRunLogNote(s,engine);
                TryRecordRun(new RunRecord(s.Start,s.End,plan.Target,s.Partial?"Partial":"Success",s.Id,
                    s.Scanned,s.Copied,s.Linked,s.Carried,s.Skipped,s.Written,s.UsedVss,logNote));
                return engine.CacheWarning??(s.Partial
                    ?T(
                        $"部分文件未更新 · 新增 {s.Copied:N0} · 复用 {s.Linked:N0} · 沿用历史 {s.Carried:N0} · 未能备份 {s.Skipped:N0} · 写入 {FormatWritten(s.Written)}",
                        $"Partial backup · New {s.Copied:N0} · Reused {s.Linked:N0} · Kept {s.Carried:N0} · Skipped {s.Skipped:N0} · Written {FormatWritten(s.Written)}")
                    :T(
                        $"备份完成 · 新增 {s.Copied:N0} · 复用 {s.Linked:N0} · 写入 {FormatWritten(s.Written)} · 耗时 {FormatDuration(s.End-s.Start)}"+(engine.RemovedSnapshots>0?$" · 清理 {engine.RemovedSnapshots} 个时间点":""),
                        $"Backup done · New {s.Copied:N0} · Reused {s.Linked:N0} · Written {FormatWritten(s.Written)} · {FormatDuration(s.End-s.Start)}"+(engine.RemovedSnapshots>0?$" · Pruned {engine.RemovedSnapshots}":"")));
            }catch(Exception ex) when(ex is not OperationCanceledException){
                TryRecordRun(new RunRecord(runStart,DateTime.UtcNow,plan.Target,"Failed","",0,0,0,0,0,0,plan.UseVss,ex.Message));
                throw;
            }
        },taskName:scheduled?T("定时备份","Scheduled backup"):T("手动备份","Manual backup"),backup:true,scheduled:scheduled,notifyBackup:!scheduled,onBackupDone:(engine,msg)=>{
            if(produced is not Snapshot s)return;
            if(!s.Partial){
                if(scheduled){
                    if(engine.CacheWarning!=null)
                        tray?.ShowBalloonTip(5000,"ReFilesForWindows",engine.CacheWarning,Forms.ToolTipIcon.Warning);
                    return;
                }
                if(engine.CacheWarning!=null){
                    string warnTitle=T("备份完成，有警告","Backup Finished with Warnings");
                    if(window!=null)MessageBox.Show(window,msg,warnTitle,MessageBoxButton.OK,MessageBoxImage.Warning);
                    else tray?.ShowBalloonTip(5000,warnTitle,msg,Forms.ToolTipIcon.Warning);
                }else if(window!=null){
                    window.ShowToast(msg);
                }else{
                    tray?.ShowBalloonTip(4000,T("备份完成","Backup Complete"),msg,Forms.ToolTipIcon.Info);
                }
                return;
            }
            var detail=T(
                $"本次扫描：{s.Scanned:N0} 个文件\n"+
                $"新增备份：{s.Copied:N0} 个 · 增量复用：{s.Linked:N0} 个\n"+
                $"沿用历史版本：{s.Carried:N0} 个 · 未能备份：{s.Skipped:N0} 个\n"+
                $"本次写入：{FormatWritten(s.Written)} · 备份耗时：{FormatDuration(s.End-s.Start)}"+
                (engine.CacheWarning!=null?$"\n\n{engine.CacheWarning}":""),
                $"Scanned: {s.Scanned:N0} files\n"+
                $"New: {s.Copied:N0} · Reused: {s.Linked:N0}\n"+
                $"Kept previous: {s.Carried:N0} · Skipped: {s.Skipped:N0}\n"+
                $"Written: {FormatWritten(s.Written)} · Duration: {FormatDuration(s.End-s.Start)}"+
                (engine.CacheWarning!=null?$"\n\n{engine.CacheWarning}":""));
            string partialTitle=T("备份完成，部分文件未更新","Backup Completed with Skipped Files");
            if(!scheduled&&window!=null){
                var ask=MessageBox.Show(window,detail+T("\n\n是否立即查看异常详情？","\n\nOpen issue details now?"),partialTitle,MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.Yes);
                if(ask==MessageBoxResult.Yes)window.ShowLogs(s.Id);
            }else{
                tray?.ShowBalloonTip(5000,partialTitle,
                    T($"沿用历史 {s.Carried} 个，未能备份 {s.Skipped} 个，请打开备份日志查看详情。",$"Kept previous: {s.Carried}, skipped: {s.Skipped}. Open Backup Logs for details."),
                    Forms.ToolTipIcon.Warning);
            }
        });
    }
    public void VerifySnapshot(Plan plan,Snapshot snapshot,LogWindow? log=null)
    {
        Execute(engine=>{
            var items=Engine.Entries(Root(plan,snapshot.Id),Engine.Top(snapshot)).ToArray();
            engine.Export(plan,snapshot,[],items,null);
            return T($"时间点 {snapshot.Label} 完整性检查通过",$"Snapshot {snapshot.Label} integrity check passed");
        },taskName:T("完整性检查","Integrity check"),dialogOwner:log,onBackupDone:(_,msg)=>{
            if(log is {IsLoaded:true})MessageBox.Show(log,msg,T("完整性检查","Integrity Check"),MessageBoxButton.OK,MessageBoxImage.Information);
            else if(window!=null)window.ShowToast(msg);
            else tray?.ShowBalloonTip(4000,T("完整性检查","Integrity Check"),msg,Forms.ToolTipIcon.Info);
        });
    }

    public async void Execute(Func<Engine,string> job,string? taskName=null,bool backup=false,bool scheduled=false,string? copyDestination=null,bool notifyBackup=false,Action<Engine,string>? onBackupDone=null,Window? dialogOwner=null,bool quiet=false)
    {
        if(Busy||Paused)return;
        string activeName=taskName??T("任务","task");
        alarm.Stop();
        var currentTask=cancel=new CancellationTokenSource();
        ActiveTask=activeName;
        IsBackupTask=backup;
        IsScheduledBackup=backup&&scheduled;
        QuietTask=quiet;
        ProgressPercent=null;
        DetailedProgress=null;
        Message=T($"正在准备{activeName}…",$"Preparing {activeName}…");
        Changed?.Invoke();
        var progress=new Progress<string>(name=>{
            if(cancel!=currentTask)return;
            var m=PercentRegex().Match(name);
            ProgressPercent=m.Success&&double.TryParse(m.Groups[1].Value,CultureInfo.InvariantCulture,out var pct)?Math.Clamp(pct,0,100):null;
            Message=name;
            Changed?.Invoke();
        });
        var detailed=backup?new Progress<EngineProgress>(info=>{
            if(cancel!=currentTask)return;
            DetailedProgress=info;
            ProgressPercent=info.OverallPercent;
            Message=info.Message;
            Changed?.Invoke();
        }):null;
        var engine=new Engine(cancel.Token,backup?_=>{}:((IProgress<string>)progress).Report,()=>Paused){
            DetailedProgress=detailed==null?null:((IProgress<EngineProgress>)detailed).Report
        };
        string? summary=null,failure=null;
        bool succeeded=false;
        Window? ResolveOwner()=>dialogOwner is {IsLoaded:true}?dialogOwner:window;
        try{
            Message=await Task.Run(()=>job(engine));
            succeeded=true;
            if(backup)failures=0;
            if(copyDestination!=null)summary=T($"{Message}\n\n目标文件夹：\n{copyDestination}",$"{Message}\n\nDestination folder:\n{copyDestination}");
            else if(notifyBackup&&onBackupDone==null)summary=Message;
        }catch(OperationCanceledException ex){
            Message=backup?T("已取消，完整快照不受影响，大文件断点保留供重试","Cancelled. Existing snapshots are intact and large-file checkpoints are preserved."):T("已取消","Cancelled");
            if(ex.InnerException is OperationCanceledException)failure=Message=ex.Message;
        }
        catch(Exception ex){
            if(backup)failures++;
            Message=T("任务失败：","Task failed: ")+ex.Message;
            failure=Message;
        }finally{
            cancel.Dispose();cancel=null;
            ActiveTask=null;
            IsBackupTask=false;
            IsScheduledBackup=false;
            QuietTask=false;
            ProgressPercent=null;
            DetailedProgress=null;
            if(exiting)Shutdown();
            else {Schedule(!backup);Changed?.Invoke();if(backup)window?.LoadHistory();TrimMemoryIfBackground();}
        }
        if(failure!=null&&!exiting){
            var owner=ResolveOwner();
            if(scheduled||owner==null)tray?.ShowBalloonTip(5000,"ReFilesForWindows",T("任务失败，请打开程序查看详情。","Task failed. Open ReFilesForWindows for details."),Forms.ToolTipIcon.Warning);
            else MessageBox.Show(owner,failure,"ReFilesForWindows",MessageBoxButton.OK,MessageBoxImage.Warning);
        }
        if(succeeded&&!exiting){
            var owner=ResolveOwner();
            if(onBackupDone!=null){
                try{onBackupDone(engine,Message);}
                catch(Exception ex){
                    Message=T("任务已执行，更新设置或界面失败：","Task finished, settings or UI update failed: ")+ex.Message;
                    Changed?.Invoke();
                    if(owner!=null)MessageBox.Show(owner,Message,"ReFilesForWindows",MessageBoxButton.OK,MessageBoxImage.Warning);
                    else tray?.ShowBalloonTip(5000,"ReFilesForWindows",Message,Forms.ToolTipIcon.Warning);
                }
                return;
            }
            if(summary!=null){
                bool warning=notifyBackup&&engine.CacheWarning!=null;
                string title=notifyBackup?(warning?T("备份完成，有警告","Backup Finished with Warnings"):T("备份完成","Backup Complete")):T("复制完成","Copy Complete");
                if(owner!=null)MessageBox.Show(owner,summary,title,MessageBoxButton.OK,warning?MessageBoxImage.Warning:MessageBoxImage.Information);
                else tray?.ShowBalloonTip(5000,title,Message,warning?Forms.ToolTipIcon.Warning:Forms.ToolTipIcon.Info);
            }
        }
    }
}
