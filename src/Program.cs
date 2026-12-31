using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Forms=System.Windows.Forms;
using Microsoft.Win32;
using static TimeBackup.Storage;

namespace TimeBackup;

sealed class Program : Application
{
    public Plan? Plan;
    public volatile bool Paused;
    public bool Busy=>cancel!=null;
    public string? ActiveTask {get;private set;}
    public bool IsScheduledBackup {get;private set;}
    public double? ProgressPercent {get;private set;}
    public string Message="请先在设置中添加来源和备份位置";
    public event Action? Changed;
    MainWindow? window;
    Forms.NotifyIcon? tray;
    CancellationTokenSource? cancel;
    Mutex? instanceGate;
    readonly System.Windows.Threading.DispatcherTimer alarm=new();
    DateTime due;
    bool exiting;
    int failures;
    static string Settings=>Path.Combine(Home,"settings-v3.json");
    static string PauseFile=>Path.Combine(Home,"paused-v3");
    static readonly Regex PercentRegex=new(@"^(\d+(?:\.\d+)?)%",RegexOptions.Compiled);
    const string RunKeyPath=@"Software\Microsoft\Windows\CurrentVersion\Run";
    const string RunValueName="ReFilesForWindows";
    const string LegacyRunValueName="ReFilesForWindowns";

    [STAThread]
    static void Main(string[] args)
    {
        bool waitRestart=args.Contains("--wait-restart");
        string mutexName=@"Local\TimeBackup_v01_"+Environment.UserName;
        Mutex? gate=null;
        bool first=false;
        for(int attempt=0;attempt<(waitRestart?50:1);attempt++){
            gate=new Mutex(true,mutexName,out first);
            if(first)break;
            gate.Dispose();
            gate=null;
            if(waitRestart)Thread.Sleep(100);
        }
        using var show=new EventWaitHandle(false,EventResetMode.AutoReset,@"Local\TimeBackupShow_v01_"+Environment.UserName);
        if(!first){show.Set();return;}
        var app=new Program{ShutdownMode=ShutdownMode.OnExplicitShutdown,instanceGate=gate};
        var wait=ThreadPool.RegisterWaitForSingleObject(show,(_,_)=>app.Dispatcher.InvokeAsync(app.ShowWindow),null,-1,false);
        app.Startup+=(_,_)=>app.Start(args.Contains("--tray"));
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
    void Start(bool background)
    {
        var menu=new Forms.ContextMenuStrip();
        menu.Items.Add("打开 ReFilesForWindows",null,(_,_)=>ShowWindow());
        var backupItem=menu.Items.Add("立即备份",null,(_,_)=>Backup());
        menu.Items.Add("异常日志",null,(_,_)=>{ShowWindow();window?.ShowLogs();});
        var pauseItem=menu.Items.Add("暂停 / 继续",null,(_,_)=>TogglePause());
        var settingsItem=menu.Items.Add("设置",null,(_,_)=>{ShowWindow();window?.Edit();});
        menu.Items.Add("退出",null,(_,_)=>{
            if(Busy&&MessageBox.Show("正在执行任务，取消任务并退出？","ReFilesForWindows",MessageBoxButton.YesNo)!=MessageBoxResult.Yes)return;
            exiting=true;
            if(Busy)cancel!.Cancel();else Shutdown();
        });
        menu.Opening+=(_,_)=>{
            backupItem.Enabled=!Busy&&!Paused&&Plan!=null;
            backupItem.Text=Busy?$"正在执行{ActiveTask??"任务"}…":"立即备份";
            pauseItem.Text=Paused?"继续任务":"暂停任务";
            settingsItem.Enabled=!Busy;
        };
        System.Drawing.Icon trayIcon;
        using(var iconStream=GetResourceStream(new Uri("ReFilesForWindows.ico",UriKind.Relative)).Stream)
            trayIcon=new System.Drawing.Icon(iconStream,Forms.SystemInformation.SmallIconSize);
        tray=new Forms.NotifyIcon{Icon=trayIcon,Text="ReFilesForWindows",ContextMenuStrip=menu,Visible=true};
        tray.DoubleClick+=(_,_)=>ShowWindow();
        Exit+=(_,_)=>{alarm.Stop();tray.Visible=false;tray.Dispose();trayIcon.Dispose();menu.Dispose();};
        alarm.Tick+=(_,_)=>{alarm.Stop();if(!Busy&&!Paused)Backup(scheduled:true);};
        try{
            Paused=File.Exists(PauseFile);
            if(File.Exists(Settings)){
                Plan=Read<Plan>(Settings);
                if(Plan.QuotaBytes<0||Plan.Sources.Length==0||Plan.Minutes is not (0 or 15 or 30 or 60 or 1440)||Plan.Hour is <0 or >23)
                    throw new IOException("配置格式不正确");
                if(Plan.Login)TrySyncStartup(true);
                Message="已加载计划";
                Schedule();
            }
        }catch(Exception e){Plan=null;Message="配置未加载："+e.Message;background=false;}
        if(!background)ShowWindow();
    }
    static void SyncStartup(bool enabled)
    {
        if(string.IsNullOrWhiteSpace(Environment.ProcessPath))return;
        string expected="\""+Environment.ProcessPath+"\" --tray";
        using var key=Registry.CurrentUser.CreateSubKey(RunKeyPath);
        if(key.GetValue(LegacyRunValueName)!=null)key.DeleteValue(LegacyRunValueName,false);
        if(enabled){
            if(!string.Equals(key.GetValue(RunValueName) as string,expected,StringComparison.OrdinalIgnoreCase))
                key.SetValue(RunValueName,expected);
        }else if(key.GetValue(RunValueName)!=null){
            key.DeleteValue(RunValueName,false);
        }
    }
    static void TrySyncStartup(bool enabled)
    {
        try{SyncStartup(enabled);}catch{}
    }
    public bool RestartAsAdmin()
    {
        if(Busy||string.IsNullOrWhiteSpace(Environment.ProcessPath))return false;
        try{
            Process.Start(new ProcessStartInfo(Environment.ProcessPath,"--wait-restart"){UseShellExecute=true,Verb="runas"});
            exiting=true;
            ReleaseInstanceGate();
            Shutdown();
            return true;
        }catch(Win32Exception ex) when(ex.NativeErrorCode==1223){
            return false;
        }
    }
    void ShowWindow()
    {
        if(exiting)return;
        if(window==null){
            window=new MainWindow(this);
            window.Closed+=(_,_)=>window=null;
            window.Show();
        }
        if(window.WindowState==WindowState.Minimized)window.WindowState=WindowState.Normal;
        window.Activate();
    }
    public void Apply(Plan p)
    {
        Directory.CreateDirectory(Home);
        Save(Settings,p);
        Plan=p; failures=0;
        Message="设置已保存";
        Schedule();
        try{SyncStartup(p.Login);}
        catch(Exception ex){Message+="，登录自启设置失败："+ex.Message;}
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
    public string Mode=>Paused?(Busy?$"已暂停（{ActiveTask??"任务"}）":"已暂停"):Busy?$"正在执行{ActiveTask??"任务"}…":Plan==null?"未配置":Plan.Minutes==0?"手动备份":"下次备份 "+due.ToString("MM/dd HH:mm");
    void Schedule(bool preserve=false)
    {
        alarm.Stop();
        if(Plan==null||Plan.Minutes==0||Paused||Busy)return;
        var now=DateTime.Now;
        if(preserve&&due>now){alarm.Interval=due-now;alarm.Start();return;}
        due=Plan.Minutes==1440?now.Date.AddHours(Plan.Hour):now.AddMinutes(Plan.Minutes);
        if(due<=now)due=due.AddDays(1);
        if(failures>0)due=now.AddMinutes(failures==1?5:failures==2?15:60);
        alarm.Interval=due-now;
        alarm.Start();
    }
    public void Cancel(){cancel?.Cancel();Message="正在取消…";Changed?.Invoke();}
    static void TryRecordRun(RunRecord record)
    {
        try{RecordRun(record);}catch{}
    }
    static string FormatWritten(long bytes)=>bytes<1048576?$"{bytes/1024d:N1} KB":bytes<1073741824?$"{bytes/1048576d:N2} MB":$"{bytes/1073741824d:N2} GB";
    static string FormatDuration(TimeSpan d)=>d.TotalSeconds<1?"<1 秒":d.TotalMinutes<1?$"{(int)Math.Round(d.TotalSeconds)} 秒":$"{(int)d.TotalMinutes} 分 {d.Seconds} 秒";

    static string BuildRunLogNote(Snapshot s,Engine engine)
    {
        if(engine.CacheWarning!=null)return engine.CacheWarning;
        var parts=new List<string>{s.Partial?s.StatusText:(s.UsedVss?"完整备份成功（VSS）":"完整备份成功")};
        if(s.Partial&&s.UsedVss)parts.Add("VSS");
        if(engine.ResumedBytes>0)parts.Add($"续传复用 {engine.ResumedBytes/1048576d:N1} MiB");
        if(engine.RemovedSnapshots>0)parts.Add($"清理 {engine.RemovedSnapshots} 个旧时间点");
        return string.Join(" · ",parts);
    }

    public void Backup(bool scheduled=false)
    {
        if(Busy){
            if(!scheduled&&window!=null)
                MessageBox.Show(window,$"当前正在执行{ActiveTask??"备份任务"}，请等待完成后再手动备份。","任务正在进行中",MessageBoxButton.OK,MessageBoxImage.Information);
            return;
        }
        if(Paused){
            if(!scheduled&&window!=null)
                MessageBox.Show(window,"当前已暂停任务，请先点击「继续」后再执行备份。","任务已暂停",MessageBoxButton.OK,MessageBoxImage.Information);
            return;
        }
        if(Plan==null){ShowWindow();window?.Edit();return;}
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
                    ?$"部分文件未更新 · 新增 {s.Copied:N0} · 复用 {s.Linked:N0} · 沿用历史 {s.Carried:N0} · 未能备份 {s.Skipped:N0} · 写入 {FormatWritten(s.Written)}"
                    :$"备份完成 · 新增 {s.Copied:N0} · 复用 {s.Linked:N0} · 写入 {FormatWritten(s.Written)} · 耗时 {FormatDuration(s.End-s.Start)}"+(engine.RemovedSnapshots>0?$" · 清理 {engine.RemovedSnapshots} 个时间点":""));
            }catch(Exception ex) when(ex is not OperationCanceledException){
                TryRecordRun(new RunRecord(runStart,DateTime.UtcNow,plan.Target,"Failed","",0,0,0,0,0,0,plan.UseVss,ex.Message));
                throw;
            }
        },taskName:scheduled?"定时备份":"手动备份",backup:true,scheduled:scheduled,notifyBackup:!scheduled,onBackupDone:(engine,msg)=>{
            if(produced is not Snapshot s)return;
            if(!s.Partial){
                if(scheduled)return;
                if(engine.CacheWarning!=null){
                    if(window!=null)MessageBox.Show(window,msg,"备份完成，清理未完成",MessageBoxButton.OK,MessageBoxImage.Warning);
                    else tray?.ShowBalloonTip(5000,"备份完成，清理未完成",msg,Forms.ToolTipIcon.Warning);
                }else if(window!=null){
                    window.ShowToast(msg);
                }else{
                    tray?.ShowBalloonTip(4000,"备份完成",msg,Forms.ToolTipIcon.Info);
                }
                return;
            }
            var detail=
                $"本次扫描：{s.Scanned:N0} 个文件\n"+
                $"新增备份：{s.Copied:N0} 个 · 增量复用：{s.Linked:N0} 个\n"+
                $"沿用历史版本：{s.Carried:N0} 个 · 未能备份：{s.Skipped:N0} 个\n"+
                $"本次写入：{FormatWritten(s.Written)} · 备份耗时：{FormatDuration(s.End-s.Start)}"+
                (engine.CacheWarning!=null?$"\n\n{engine.CacheWarning}":"");
            if(!scheduled&&window!=null){
                var ask=MessageBox.Show(window,detail+"\n\n是否立即查看异常详情？","备份完成，部分文件未更新",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.Yes);
                if(ask==MessageBoxResult.Yes)window.ShowLogs(s.Id);
            }else{
                tray?.ShowBalloonTip(5000,"备份完成，部分文件未更新",$"沿用历史 {s.Carried} 个，未能备份 {s.Skipped} 个，请打开异常日志查看详情。",Forms.ToolTipIcon.Warning);
            }
        });
    }
    public async void Execute(Func<Engine,string> job,string taskName="任务",bool backup=false,bool scheduled=false,string? copyDestination=null,bool notifyBackup=false,Action<Engine,string>? onBackupDone=null)
    {
        if(Busy||Paused)return;
        alarm.Stop();
        cancel=new();
        ActiveTask=taskName;
        IsScheduledBackup=backup&&scheduled;
        ProgressPercent=null;
        Message=$"正在准备{taskName}…";
        Changed?.Invoke();
        var progress=new Progress<string>(name=>{
            if(!Busy)return;
            var m=PercentRegex.Match(name);
            ProgressPercent=m.Success&&double.TryParse(m.Groups[1].Value,CultureInfo.InvariantCulture,out var pct)?Math.Clamp(pct,0,100):null;
            Message=name;
            Changed?.Invoke();
        });
        var engine=new Engine(cancel.Token,((IProgress<string>)progress).Report,()=>Paused);
        string? summary=null;
        bool succeeded=false;
        try{
            Message=await Task.Run(()=>job(engine));
            succeeded=true;
            if(backup)failures=0;
            if(copyDestination!=null)summary=$"{Message}\n\n目标文件夹：\n{copyDestination}";
            else if(notifyBackup&&onBackupDone==null)summary=Message;
        }catch(OperationCanceledException){Message="已取消，完整快照不受影响，大文件断点保留供重试";}
        catch(Exception ex){
            if(backup)failures++;
            Message="任务失败："+ex.Message;
            if(window==null)tray?.ShowBalloonTip(5000,"ReFilesForWindows","任务失败，请打开程序查看详情。",Forms.ToolTipIcon.Warning);
            else if(!exiting)MessageBox.Show(window,Message,"ReFilesForWindows",MessageBoxButton.OK,MessageBoxImage.Warning);
        }finally{
            cancel.Dispose();cancel=null;
            ActiveTask=null;
            IsScheduledBackup=false;
            ProgressPercent=null;
            if(exiting)Shutdown();
            else {Schedule(!backup);Changed?.Invoke();if(backup)window?.LoadHistory();}
        }
        if(succeeded&&!exiting){
            if(onBackupDone!=null){onBackupDone(engine,Message);return;}
            if(summary!=null){
                bool warning=notifyBackup&&engine.CacheWarning!=null;
                string title=notifyBackup?(warning?"备份完成，清理未完成":"备份完成"):"复制完成";
                if(window!=null)MessageBox.Show(window,summary,title,MessageBoxButton.OK,warning?MessageBoxImage.Warning:MessageBoxImage.Information);
                else tray?.ShowBalloonTip(5000,title,Message,warning?Forms.ToolTipIcon.Warning:Forms.ToolTipIcon.Info);
            }
        }
    }
}
