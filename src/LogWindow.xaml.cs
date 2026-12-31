using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using static TimeBackup.Storage;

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
        Loaded+=(_,_)=>{app.Changed+=UpdateVerifyState;LoadRunsAsync();};
        Closed+=(_,_)=>{runsSeq++;issuesSeq++;app.Changed-=UpdateVerifyState;};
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
        RepoSummary.Text=plan==null?"尚未配置备份位置，仅显示本机任务日志":$"当前仓库：{plan.Target}";
        IssueEmpty.Text="正在加载日志…";
        IssuesGrid.ItemsSource=null;
        DetailBox.Text="";

        var (runs,map,repoWarning)=await Task.Run(()=>{
            var local=LoadRuns(plan?.Target);
            var merged=new List<RunRecord>();
            var snapDict=new Dictionary<string,Snapshot>(StringComparer.Ordinal);
            string? warning=null;
            if(plan!=null){
                try{
                    foreach(var s in History(plan).Take(200)){
                        snapDict[s.Id]=s;
                        var localMatch=local.FirstOrDefault(r=>r.SnapshotId==s.Id);
                        var msg=localMatch?.Message??(s.Partial?s.StatusText:(s.UsedVss?"完整备份成功（VSS）":"完整备份成功"));
                        merged.Add(new RunRecord(s.Start,s.End,plan.Target,s.Partial?"Partial":"Success",s.Id,
                            s.Scanned,s.Copied,s.Linked,s.Carried,s.Skipped,s.Written,s.UsedVss,msg));
                    }
                }catch(Exception ex){
                    warning="当前无法读取备份仓库（仅显示本机记录）："+ex.Message;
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
            IssueHeading.Text="异常文件明细";
            IssueEmpty.Text=OnlyAbnormal.IsChecked==true?"没有异常或失败记录":"还没有备份任务记录";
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
            return $"时间点 {s.Label} 完整性检查通过";
        },taskName:"完整性检查");
    }
    async void RunSelected(object sender,SelectionChangedEventArgs e)
    {
        UpdateVerifyState();
        if(Runs.SelectedItem is not RunRecord run){
            IssuesGrid.ItemsSource=null;
            IssueEmpty.Text="请选择上方一条任务记录";
            DetailBox.Text="";
            return;
        }
        DetailBox.Text=$"[{run.StatusLabel}] {run.TimeText} · {run.Message}";
        if(run.Status=="Failed"){
            IssuesGrid.ItemsSource=null;
            IssueHeading.Text=$"任务失败详情 · {run.TimeText}";
            IssueEmpty.Text=$"整轮备份失败（未生成快照）：\n{run.Message}";
            return;
        }
        if(run.Carried==0&&run.Skipped==0){
            IssuesGrid.ItemsSource=null;
            IssueHeading.Text=$"异常文件明细 · {run.TimeText}";
            IssueEmpty.Text="本轮为完整备份成功，没有跳过或未更新的文件。";
            return;
        }
        if(app.Plan is not Plan plan||string.IsNullOrEmpty(run.SnapshotId)){
            IssuesGrid.ItemsSource=null;
            IssueHeading.Text=$"异常文件明细 · {run.TimeText}";
            IssueEmpty.Text="无法定位该时间点的备份仓库。";
            return;
        }
        var seq=++issuesSeq;
        IssueHeading.Text=$"异常文件明细 · {run.TimeText}（沿用历史 {run.Carried}，未能备份 {run.Skipped}）";
        IssuesGrid.ItemsSource=null;
        IssueEmpty.Text="正在读取 SQLite 异常明细…";
        try{
            var items=await Task.Run(()=>Issues(plan,run.SnapshotId));
            if(seq!=issuesSeq)return;
            IssuesGrid.ItemsSource=items;
            IssueEmpty.Text=items.Length==0?"该时间点没有异常明细记录":"";
            if(items.Length>0)IssuesGrid.ScrollIntoView(items[0]);
        }catch(Exception ex){
            if(seq==issuesSeq)IssueEmpty.Text="读取异常明细失败："+ex.Message;
        }
    }

    void IssueSelected(object sender,SelectionChangedEventArgs e)
    {
        if(IssuesGrid.SelectedItem is BackupIssue issue)
            DetailBox.Text=$"[{issue.Action} · {issue.Kind}] {issue.Path}\n原因：{issue.Reason}";
    }
}
