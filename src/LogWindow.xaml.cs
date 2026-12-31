using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using static TimeBackup.Storage;
using static TimeBackup.L10n;

namespace TimeBackup;

partial class LogWindow : Window
{
    readonly Program app;
    string? focusSnapshotId;
    RunRecord[] allRuns=[];
    Dictionary<string,Snapshot> snapshotMap=[];
    int runsSeq,issuesSeq;

    internal LogWindow(Program owner,string? snapshotId=null)
    {
        app=owner;
        focusSnapshotId=snapshotId;
        InitializeComponent();
        ThemeManager.Attach(this);
        ApplyLanguage();
        Loaded+=(_,_)=>{app.Changed+=UpdateVerifyState;L10n.LanguageChanged+=OnLanguageChanged;LoadRunsAsync();};
        Closed+=(_,_)=>{runsSeq++;issuesSeq++;app.Changed-=UpdateVerifyState;L10n.LanguageChanged-=OnLanguageChanged;};
    }

    void OnLanguageChanged()
    {
        ApplyLanguage();
        LoadRunsAsync();
    }

    void ApplyLanguage()
    {
        Title=T("备份日志与异常明细","Backup Logs & Issues");
        MainHeading.Text=T("备份任务日志与异常明细","Backup Run Logs & Issue Details");
        OnlyAbnormal.Content=T("仅看异常 / 失败","Issues / failures only");
        VerifyRunButton.Content=T("校验选中时间点","Verify Snapshot");
        VerifyRunButton.ToolTip=T("逐个核对选中时间点的索引与全部历史文件 SHA-256","Verify index and SHA-256 checksums of all files in the selected snapshot");
        RefreshButton.Content=T("刷新","Refresh");
        CloseButton.Content=T("关闭","Close");
        RunsHeading.Text=T("任务记录（含本机保存的失败日志，备份盘断开时也可查看）","Backup runs (includes local failure logs even when the backup drive is offline)");
        ColStatus.Header=T("状态","Status");
        ColStartTime.Header=T("开始时间","Started");
        ColDuration.Header=T("耗时","Duration");
        ColCounts.Header=T("扫描 / 新增 / 复用","Scan / New / Reuse");
        ColIssues.Header=T("未更新","Unchanged/Skipped");
        ColWritten.Header=T("写入","Written");
        ColMessage.Header=T("说明","Summary");
        IssueHeading.Text=T("异常文件明细","Skipped / Unchanged File Details");
        ColSource.Header=T("来源","Source");
        ColPath.Header=T("文件路径","File Path");
        ColKind.Header=T("异常类型","Issue Type");
        ColAction.Header=T("处理结果","Outcome");
        ColReason.Header=T("原因详情","Details");
    }

    public void FocusSnapshot(string? snapshotId)
    {
        focusSnapshotId=snapshotId;
        LoadRunsAsync();
    }

    void LogKey(object sender,KeyEventArgs e)
    {
        if(e.Key==Key.Escape){e.Handled=true;Close();}
    }
    void RefreshClick(object sender,RoutedEventArgs e)=>LoadRunsAsync();
    void FilterChanged(object sender,RoutedEventArgs e)=>ApplyFilter();

    async void LoadRunsAsync()
    {
        var seq=++runsSeq;
        var plan=app.Plan;
        RepoSummary.Text=plan==null
            ?T("尚未配置备份位置，仅显示本机任务日志","Backup location not configured; showing local run logs only")
            :T($"当前仓库：{plan.Target}",$"Repository: {plan.Target}");
        IssueEmpty.Text=T("正在加载日志…","Loading logs…");
        IssuesGrid.ItemsSource=null;
        DetailBox.Text="";

        var (runs,map,repoWarning)=await Task.Run(()=>{
            string? warning=null;
            RunRecord[] local=[];
            try{local=LoadRuns(plan?.Target);}
            catch(Exception ex){
                warning=T("本机日志读取失败：","Failed to read local logs: ")+ex.Message;
            }
            var merged=new List<RunRecord>();
            var snapDict=new Dictionary<string,Snapshot>(StringComparer.Ordinal);
            if(plan!=null){
                try{
                    foreach(var s in History(plan).Take(200)){
                        snapDict[s.Id]=s;
                        var localMatch=local.FirstOrDefault(r=>r.SnapshotId==s.Id);
                        var msg=localMatch?.Message??(s.Partial?s.StatusText:(s.UsedVss?T("完整备份成功（VSS）","Full backup succeeded (VSS)"):T("完整备份成功","Full backup succeeded")));
                        merged.Add(new RunRecord(s.Start,s.End,plan.Target,s.Partial?"Partial":"Success",s.Id,
                            s.Scanned,s.Copied,s.Linked,s.Carried,s.Skipped,s.Written,s.UsedVss,msg));
                    }
                }catch(Exception ex){
                    warning+=T("当前无法读取备份仓库（仅显示本机记录）：","Unable to read backup repository (showing local logs only): ")+ex.Message;
                }
            }
            foreach(var r in local){
                if(r.SnapshotId.Length>0&&snapDict.ContainsKey(r.SnapshotId))continue;
                merged.Add(r);
            }
            merged.Sort((a,b)=>b.Start.CompareTo(a.Start));
            return (merged.ToArray(),snapDict,warning);
        });

        if(seq!=runsSeq)return;
        if(repoWarning!=null)RepoSummary.Text=repoWarning;
        snapshotMap=map;
        allRuns=runs;
        ApplyFilter();
    }

    void ApplyFilter()
    {
        var list=OnlyAbnormal.IsChecked==true?allRuns.Where(r=>r.Status!="Success").ToArray():allRuns;
        Runs.ItemsSource=list;
        if(list.Length==0){
            IssuesGrid.ItemsSource=null;
            IssueHeading.Text=T("异常文件明细","Skipped / Unchanged File Details");
            IssueEmpty.Text=OnlyAbnormal.IsChecked==true
                ?T("没有异常或失败记录","No issue or failure records")
                :T("还没有备份任务记录","No backup run records yet");
            DetailBox.Text="";
            return;
        }
        RunRecord? target=null;
        if(!string.IsNullOrEmpty(focusSnapshotId))
            target=list.FirstOrDefault(r=>r.SnapshotId==focusSnapshotId);
        target??=list.FirstOrDefault(r=>r.Status!="Success")??list[0];
        focusSnapshotId=null;
        Runs.SelectedItem=target;
        Runs.ScrollIntoView(target);
    }

    void UpdateVerifyState()
    {
        VerifyRunButton.IsEnabled=!app.Busy&&!app.Paused&&app.Plan!=null&&Runs.SelectedItem is RunRecord r&&r.Status!="Failed"&&snapshotMap.ContainsKey(r.SnapshotId);
    }
    void VerifyRunClick(object sender,RoutedEventArgs e)
    {
        if(app.Plan is not Plan plan||Runs.SelectedItem is not RunRecord r||!snapshotMap.TryGetValue(r.SnapshotId,out var s))return;
        app.Execute(engine=>{
            var items=Engine.Entries(Root(plan,s.Id),Engine.Top(s)).ToArray();
            engine.Export(plan,s,[],items,null);
            return T($"时间点 {s.Label} 完整性检查通过",$"Snapshot {s.Label} integrity check passed");
        },taskName:T("完整性检查","Integrity check"),dialogOwner:this,onBackupDone:(_,msg)=>
            MessageBox.Show(this,msg,T("完整性检查","Integrity Check"),MessageBoxButton.OK,MessageBoxImage.Information));
    }
    async void RunSelected(object sender,SelectionChangedEventArgs e)
    {
        UpdateVerifyState();
        if(Runs.SelectedItem is not RunRecord run){
            IssuesGrid.ItemsSource=null;
            IssueEmpty.Text=T("请选择上方一条任务记录","Select a backup run above");
            DetailBox.Text="";
            return;
        }
        DetailBox.Text=$"[{run.StatusLabel}] {run.TimeText} · {run.Message}";
        if(run.Status=="Failed"){
            IssuesGrid.ItemsSource=null;
            IssueHeading.Text=T($"任务失败详情 · {run.TimeText}",$"Failure Details · {run.TimeText}");
            IssueEmpty.Text=T($"整轮备份失败（未生成快照）：\n{run.Message}",$"Backup failed (no snapshot created):\n{run.Message}");
            return;
        }
        if(run.Carried==0&&run.Skipped==0){
            IssuesGrid.ItemsSource=null;
            IssueHeading.Text=T($"异常文件明细 · {run.TimeText}",$"File Issue Details · {run.TimeText}");
            IssueEmpty.Text=T("本轮为完整备份成功，没有跳过或未更新的文件。","Full backup succeeded with no skipped or unchanged files.");
            return;
        }
        if(app.Plan is not Plan plan||string.IsNullOrEmpty(run.SnapshotId)){
            IssuesGrid.ItemsSource=null;
            IssueHeading.Text=T($"异常文件明细 · {run.TimeText}",$"File Issue Details · {run.TimeText}");
            IssueEmpty.Text=T("无法定位该时间点的备份仓库。","Unable to locate the backup repository for this snapshot.");
            return;
        }
        var seq=++issuesSeq;
        IssueHeading.Text=T(
            $"异常文件明细 · {run.TimeText}（沿用历史 {run.Carried}，未能备份 {run.Skipped}）",
            $"File Issue Details · {run.TimeText} ({run.Carried} kept previous, {run.Skipped} skipped)");
        IssuesGrid.ItemsSource=null;
        IssueEmpty.Text=T("正在读取 SQLite 异常明细…","Loading issue details from SQLite…");
        try{
            var items=await Task.Run(()=>Issues(plan,run.SnapshotId));
            if(seq!=issuesSeq)return;
            ScrollViewer.SetCanContentScroll(IssuesGrid,items.Length>200);
            IssuesGrid.ItemsSource=items;
            IssueEmpty.Text=items.Length==0?T("该时间点没有异常明细记录","No issue details recorded for this snapshot"):"";
            if(items.Length>0)IssuesGrid.ScrollIntoView(items[0]);
        }catch(Exception ex){
            if(seq==issuesSeq)IssueEmpty.Text=T("读取异常明细失败：","Failed to read issue details: ")+ex.Message;
        }
    }

    void IssueSelected(object sender,SelectionChangedEventArgs e)
    {
        if(IssuesGrid.SelectedItem is BackupIssue issue)
            DetailBox.Text=T($"[{issue.ActionDisplay} · {issue.KindDisplay}] {issue.Path}\n原因：{issue.Reason}",
                             $"[{issue.ActionDisplay} · {issue.KindDisplay}] {issue.Path}\nReason: {issue.Reason}");
    }
}
