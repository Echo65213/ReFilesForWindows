using System;
using System.IO;
using System.Linq;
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
    public string Message="请先在设置中添加来源和备份位置";
    public event Action? Changed;
    MainWindow? window;
    Forms.NotifyIcon? tray;
    CancellationTokenSource? cancel;
    readonly System.Windows.Threading.DispatcherTimer alarm=new();
    DateTime due;
    bool exiting;
    int failures;
    static string Settings=>Path.Combine(Home,"settings-v3.json");
    static string PauseFile=>Path.Combine(Home,"paused-v3");
    [STAThread]
    static void Main(string[] args)
    {
        using var gate=new Mutex(true,@"Local\TimeBackup_v01_"+Environment.UserName,out var first);
        using var show=new EventWaitHandle(false,EventResetMode.AutoReset,@"Local\TimeBackupShow_v01_"+Environment.UserName);
        if(!first){show.Set();return;}
        var app=new Program{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        var wait=ThreadPool.RegisterWaitForSingleObject(show,(_,_)=>app.Dispatcher.InvokeAsync(app.ShowWindow),null,-1,false);
        app.Startup+=(_,_)=>app.Start(args.Contains("--tray"));
        app.Run();
        wait.Unregister(null);
    }
    void Start(bool background)
    {
        var menu=new Forms.ContextMenuStrip();
        menu.Items.Add("打开 ReFilesForWindowns",null,(_,_)=>ShowWindow());
        menu.Items.Add("立即备份",null,(_,_)=>Backup());
        menu.Items.Add("异常日志",null,(_,_)=>{ShowWindow();window?.ShowLogs();});
        var pause=menu.Items.Add("暂停 / 继续",null,(_,_)=>TogglePause());
        menu.Items.Add("设置",null,(_,_)=>{ShowWindow();window?.Edit();});
        menu.Items.Add("退出",null,(_,_)=>{
            if(Busy&&MessageBox.Show("正在执行任务，取消任务并退出？","ReFilesForWindowns",MessageBoxButton.YesNo)!=MessageBoxResult.Yes)return;
            exiting=true;
            if(Busy)cancel!.Cancel();else Shutdown();
        });
        var iconStream=GetResourceStream(new Uri("ReFilesForWindowns.ico",UriKind.Relative)).Stream;
        var trayIcon=new System.Drawing.Icon(iconStream,Forms.SystemInformation.SmallIconSize);
        tray=new Forms.NotifyIcon{Icon=trayIcon,Text="ReFilesForWindowns",ContextMenuStrip=menu,Visible=true};
        tray.DoubleClick+=(_,_)=>ShowWindow();
        Exit+=(_,_)=>{tray.Dispose();trayIcon.Dispose();iconStream.Dispose();menu.Dispose();};
        alarm.Tick+=(_,_)=>{alarm.Stop();if(!Busy&&!Paused)Backup(scheduled:true);};
        try{
            Paused=File.Exists(PauseFile);
            if(File.Exists(Settings)){
                Plan=Read<Plan>(Settings);
                if(Plan.QuotaBytes<0||Plan.Sources.Length==0||Plan.Minutes is not (0 or 15 or 30 or 60 or 1440)||Plan.Hour is <0 or >23)
                    throw new IOException("配置格式不正确");
                Message="已加载计划";
                Schedule();
            }
        }catch(Exception e){Plan=null;Message="配置未加载："+e.Message;background=false;}
        if(!background)ShowWindow();
    }
    void ShowWindow()
    {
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
        try{
            using var key=Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
            if(p.Login)key.SetValue("ReFilesForWindowns","\""+Environment.ProcessPath+"\" --tray");
            else if(key.GetValue("ReFilesForWindowns") as string=="\""+Environment.ProcessPath+"\" --tray")key.DeleteValue("ReFilesForWindowns");
        }catch(Exception ex){Message+="，登录自启设置失败："+ex.Message;}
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
    public string Mode=>Paused?"已暂停":Busy?"任务执行中":Plan==null?"未配置":Plan.Minutes==0?"手动备份":"下次备份 "+due.ToString("MM/dd HH:mm");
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

    public void Backup(bool scheduled=false)
    {
        if(Plan==null){ShowWindow();window?.Edit();return;}
        var plan=Plan;
        Snapshot? produced=null;
        var runStart=DateTime.UtcNow;
        Execute(engine=>{
            try{
                var s=engine.Backup(plan);
                produced=s;
                var msg=engine.CacheWarning??(s.Partial
                    ?$"部分文件未更新 · 扫描 {s.Scanned:N0} · 新增 {s.Copied:N0} · 复用 {s.Linked:N0} · 沿用历史 {s.Carried:N0} · 未能备份 {s.Skipped:N0} · 写入 {FormatWritten(s.Written)}"
                    :$"完成 · 写入 {s.Written/1048576d:N1} MiB · 续传复用 {engine.ResumedBytes/1048576d:N1} MiB · 复用 {s.Linked:N0} 个 · 清理 {engine.RemovedSnapshots} 个时间点");
                TryRecordRun(new RunRecord(s.Start,s.End,plan.Target,s.Partial?"Partial":"Success",s.Id,
                    s.Scanned,s.Copied,s.Linked,s.Carried,s.Skipped,s.Written,s.UsedVss,msg));
                return msg;
            }catch(Exception ex) when(ex is not OperationCanceledException){
                TryRecordRun(new RunRecord(runStart,DateTime.UtcNow,plan.Target,"Failed","",0,0,0,0,0,0,plan.UseVss,ex.Message));
                throw;
            }
        },backup:true,notifyBackup:!scheduled,onBackupDone:(engine,msg)=>{
            if(produced is not Snapshot s)return;
            if(!s.Partial){
                if(scheduled)return;
                bool warning=engine.CacheWarning!=null;
                string title=warning?"备份完成，清理未完成":"备份完成";
                if(window!=null)MessageBox.Show(window,msg,title,MessageBoxButton.OK,warning?MessageBoxImage.Warning:MessageBoxImage.Information);
                else tray?.ShowBalloonTip(5000,title,msg,warning?Forms.ToolTipIcon.Warning:Forms.ToolTipIcon.Info);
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
    public async void Execute(Func<Engine,string> job,bool backup=false,string? copyDestination=null,bool notifyBackup=false,Action<Engine,string>? onBackupDone=null)
    {
        if(Busy||Paused)return;
        alarm.Stop();
        cancel=new();
        Message="正在准备…";
        Changed?.Invoke();
        var progress=new Progress<string>(name=>{if(Busy){Message="正在处理  ·  "+name;Changed?.Invoke();}});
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
            if(window==null)tray?.ShowBalloonTip(5000,"ReFilesForWindowns","任务失败，请打开程序查看详情。",Forms.ToolTipIcon.Warning);
            else if(!exiting)MessageBox.Show(window,Message,"ReFilesForWindowns",MessageBoxButton.OK,MessageBoxImage.Warning);
        }finally{
            cancel.Dispose();cancel=null;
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
