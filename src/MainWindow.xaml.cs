using System;
using System.Collections.Generic;
using System.IO;
using System.Diagnostics;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Documents;
using System.Windows.Media;
using static TimeBackup.Storage;
using static TimeBackup.L10n;

namespace TimeBackup;

partial class MainWindow : Window
{
    sealed class FileRow(Entry entry) : INotifyPropertyChanged
    {
        static readonly PropertyChangedEventArgs IsCheckedArgs=new(nameof(IsChecked));
        bool isChecked;
        public Entry Entry {get;}=entry;
        public string Name=>Entry.Name;
        public bool Folder=>Entry.Folder;
        public string Time=>Entry.Time;
        public string Size=>Entry.Size;
        public bool IsChecked
        {
            get=>isChecked;
            set{if(isChecked!=value){isChecked=value;PropertyChanged?.Invoke(this,IsCheckedArgs);}}
        }
        public event PropertyChangedEventHandler? PropertyChanged;
    }
    sealed record SourceItem(Source Source,bool Stopped)
    {
        public string Alias=>Source.Alias;
        public string Path=>Source.Path;
        public string StoppedBadge=>T("已停备","Stopped");
        public string Tip=>Description+T("\n拖动调整顺序","\nDrag to reorder");
        string Description=>Stopped
            ?T($"{Source.Path}\n（已从当前计划移出，仅保留此前已备份的历史时间点）",$"{Source.Path}\n(Removed from current plan; earlier historical snapshots are kept)")
            :Source.Path;
    }
    static readonly SolidColorBrush ModeBusyBrush=Freeze(new SolidColorBrush(Color.FromRgb(43,134,219)));
    static readonly SolidColorBrush ModeIdleBrush=Freeze(new SolidColorBrush(Color.FromRgb(25,135,84)));
    static readonly SolidColorBrush ModePausedBrush=Freeze(new SolidColorBrush(Color.FromRgb(245,158,11)));
    static SolidColorBrush Freeze(SolidColorBrush b){b.Freeze();return b;}
    readonly Program app;
    readonly System.Windows.Threading.DispatcherTimer toastTimer=new(){Interval=TimeSpan.FromSeconds(5)};
    readonly System.Windows.Threading.DispatcherTimer progressDelayTimer=new(){Interval=TimeSpan.FromMilliseconds(350)};
    Snapshot? snapshot;
    bool hasHistory;
    Entry[] roots=[];
    FileRow[] rows=[];
    SourceItem[] currentSources=[],visibleSources=[];
    SourceItem? activeSource;
    readonly List<string> path=[];
    double? lastFreeGiB,lastQuotaGiB;
    long? lastUsedBytes;
    int request,historyPage,page,sortField;
    bool sortDesc;
    string? pendingLocateFile;
    const int PageSize=500,HistorySize=60;
    System.Threading.CancellationTokenSource? query;
    void StopQuery(){query?.Cancel();query?.Dispose();query=null;}
    bool loading,busyVisuals,openingRestore;
    internal MainWindow(Program owner)
    {
        app=owner;
        InitializeComponent();
        ThemeManager.Attach(this);
        ApplyLanguage();
        toastTimer.Tick+=(_,_)=>{toastTimer.Stop();ToastBanner.Visibility=Visibility.Collapsed;UpdateVssBanner();};
        progressDelayTimer.Tick+=(_,_)=>{progressDelayTimer.Stop();if(app.Busy){busyVisuals=true;Refresh();}};
        Sources.LostMouseCapture+=(_,_)=>{if(pressedSource!=null)EndSourceDrag();};
        Deactivated+=(_,_)=>EndSourceDrag();
        sourceScroll.Tick+=(_,_)=>{
            var point=Mouse.GetPosition(Sources);
            if(SourceSlot(point)<0||SmoothScroll.ResolveScrollViewer(Sources) is not ScrollViewer viewer)return;
            if(point.Y<24)viewer.ScrollToVerticalOffset(viewer.VerticalOffset-14);
            else if(point.Y>Sources.ActualHeight-24)viewer.ScrollToVerticalOffset(viewer.VerticalOffset+14);
        };
        Loaded+=(_,_)=>{
            try{
                if(File.Exists(SourceOrderFile))sourceOrder=Read<string[]>(SourceOrderFile);
            }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException){
                MessageBox.Show(this,T("无法读取文件夹顺序：","Could not read folder order: ")+ex.Message,
                    "ReFilesForWindows",MessageBoxButton.OK,MessageBoxImage.Warning);
            }
            app.Changed+=Refresh;L10n.LanguageChanged+=OnLanguageChanged;ThemeManager.ThemeChanged+=Refresh;
            LoadHistory();
            if(!string.IsNullOrEmpty(app.PendingNotice)){
                var notice=app.PendingNotice;
                app.PendingNotice=null;
                ShowToast(notice);
            }
        };
        Closed+=(_,_)=>{
            EndSourceDrag();toastTimer.Stop();progressDelayTimer.Stop();request++;StopQuery();
            app.Changed-=Refresh;L10n.LanguageChanged-=OnLanguageChanged;ThemeManager.ThemeChanged-=Refresh;
            Files.ItemsSource=null;Timeline.ItemsSource=null;Sources.ItemsSource=null;
            rows=[];roots=[];currentSources=[];visibleSources=[];snapshot=null;activeSource=null;
        };
    }
    static Source? FindSourceInSnapshot(Snapshot s,Source target)=>
        s.Plan.Sources.FirstOrDefault(x=>SameSource(x,target));

    void OnLanguageChanged()
    {
        ApplyLanguage();
        RenderSpace();
        RenderSnapshotHeader();
        RenderBreadcrumb();
        if(snapshot==null){
            Location.Text=app.Plan?.Target??T("尚未设置","Not configured");
            Empty.Text=EmptyTimelineMessage();
        }else if(rows.Length==0&&roots.Length>0){
            Empty.Text=T("当前没有匹配项目","No matching items");
        }
        loading=true;
        var prevSource=activeSource;
        var prevSnap=Timeline.SelectedItem;
        RebuildSourceUi(prevSource);
        if(Timeline.ItemsSource is Snapshot[] snaps){
            Timeline.ItemsSource=null;
            Timeline.ItemsSource=snaps;
            Timeline.SelectedItem=prevSnap;
        }
        loading=false;
        if(rows.Length>0)Selection();
        else Refresh();
    }
    string EmptyTimelineMessage()
    {
        if(app.Plan==null)return T("尚未配置备份计划。\n可点击下方「配置新备份」保护文件夹，或直接「从备份盘恢复…」读取已有备份盘。","No backup plan configured yet.\nClick \"Set Up Backup\" to protect folders, or \"Restore from Backup Drive…\" to open an existing repository.");
        if(app.IsRestoreOnly&&!hasHistory)return T("该备份目录中暂无历史快照。可点击「设置」更换备份盘，或添加来源开始备份。","No historical snapshots found in this folder. Open Settings to choose another backup drive or add source folders.");
        if(OnlyChanged.IsChecked==true)return T("该文件夹没有包含文件变化的时间点，可取消勾选「仅看有变化」","No snapshots with file changes for this folder. Uncheck 'Changes only' to view all.");
        if(activeSource!=null&&hasHistory)
            return T($"「{activeSource.Alias}」尚未生成备份，点击“立即备份”即可创建第一个时间点",$"\"{activeSource.Alias}\" has no snapshots yet. Click \"Back Up Now\" to create its first snapshot.");
        return T("点击“立即备份”创建第一个时间点","Click \"Back Up Now\" to create your first snapshot");
    }
    void ApplyLanguage()
    {
        Setup.Content=T("⚙  设置","⚙  Settings");
        EmptySetupButton.Content=T("配置新备份","Set Up Backup");
        EmptyRestoreButton.Content=T("从备份盘恢复…","Restore from Backup Drive…");
        SearchAll.Content=T("全局搜索","Search All");
        GlobalName.Tag=T("搜索所有备份文件夹和时间点中的文件名…","Search filenames across all folders and snapshots…");
        GlobalName.ToolTip=T("输入文件名，按回车搜索所有文件夹和时间点 (Ctrl+K)","Type a filename and press Enter to search all folders and snapshots (Ctrl+K)");
        HelpButtonText.Text=T("使用帮助","Help");
        HelpButton.ToolTip=T("使用帮助 (F1)","Help (F1)");
        AutomationProperties.SetName(HelpButton,T("使用帮助","Help"));
        LogsButton.Content=T("异常日志","Logs");
        LogsButton.ToolTip=T("查看备份任务日志、异常明细与完整性校验","View backup run logs, skipped-file details, and integrity verification");
        CancelTask.Content=T("取消任务","Cancel");
        FoldersTitle.Text=T("备份文件夹","Backup Folders");
        LocationTitle.Text=T("备份位置","Backup Location");
        TimelineTitle.Text=T("◷   时间轴","◷   Timeline");
        OnlyChanged.Content=T("仅看有变化","Changes only");
        OnlyChanged.ToolTip=T("仅显示当前选中文件夹发生增删改或异常的时间点","Show only snapshots where the selected folder had changes or issues");
        Newer.Content=T("较新","Newer");
        Older.Content=T("较早","Older");
        MenuVerifySnapshot.Header=T("检查此时间点完整性","Verify snapshot integrity");
        MenuSnapshotLogs.Header=T("查看异常明细","View issue details");
        Copy.Content=T("复制到…","Copy to…");
        Up.Content=T("↑ 返回上一级","↑ Up");
        Up.ToolTip=T("鼠标回退键或 Alt + ←","Mouse Back button or Alt + ←");
        FilterLabel.Text=T("当前筛选  ","Filter  ");
        Filter.Tag=T("筛选当前目录…","Filter current folder…");
        Filter.ToolTip=T("筛选当前文件夹 (Ctrl+F)","Filter items in this folder (Ctrl+F)");
        Prev.Content=T("上一页","Prev");
        Next.Content=T("下一页","Next");
        All.ToolTip=T("全选本页","Select all on page");
        MenuOpen.Header=T("打开","Open");
        MenuCopyName.Header=T("复制名称","Copy name");
        UpdateSortHeaders();
    }
    void UpdateSortHeaders()
    {
        string arrow=sortDesc?" ↓":" ↑";
        SortNameBtn.Content=T("名称","Name")+(sortField==0?arrow:"");
        SortTimeBtn.Content=T("修改时间","Modified")+(sortField==1?arrow:"");
        SortSizeBtn.Content=T("大小","Size")+(sortField==2?arrow:"");
    }
    static string FormatSpaceSize(long bytes)
    {
        if(bytes<1048576)return $"{bytes/1024d:0.#} KB";
        if(bytes<1073741824)return $"{bytes/1048576d:0.##} MB";
        return $"{bytes/1073741824d:0.##} GiB";
    }
    void RenderSpace()
    {
        if(lastFreeGiB is not double free){Space.Text="";return;}
        var usedText=FormatSpaceSize(lastUsedBytes??0);
        if(lastQuotaGiB is >0){
            Space.Text=T(
                $"已用 {usedText} / 上限 {lastQuotaGiB:0.###} GiB\n磁盘可用 {free:N1} GiB",
                $"Used {usedText} / Cap {lastQuotaGiB:0.###} GiB\nDisk free {free:N1} GiB");
        }else{
            Space.Text=T(
                $"已用 {usedText} / 可用 {free:N1} GiB\n未限制空间",
                $"Used {usedText} / Free {free:N1} GiB\nUnlimited quota");
        }
    }
    void RenderSnapshotHeader()
    {
        if(snapshot is not Snapshot s){
            Heading.Text=activeSource!=null
                ?activeSource.Alias
                :T("还没有备份","No backups yet");
            Details.Text=activeSource!=null
                ?T("该文件夹暂无匹配的历史时间点","No matching snapshots for this folder")
                :"";
            return;
        }
        Heading.Text=IsEnglish
            ?s.Start.ToLocalTime().ToString("yyyy-MM-dd   HH:mm:ss.fff")
            :s.Start.ToLocalTime().ToString("yyyy 年 M 月 d 日   HH:mm:ss.fff");
        var vss=s.UsedVss?"  ·  VSS":"";
        var writtenText=FormatWritten(s.Written);
        Details.Text=s.Partial
            ?T(
                $"部分文件未更新  ·  新增 {s.Copied:N0}  ·  复用 {s.Linked:N0}  ·  沿用历史 {s.Carried:N0}  ·  未能备份 {s.Skipped:N0}  ·  写入 {writtenText}{vss}",
                $"Partial backup  ·  New {s.Copied:N0}  ·  Reused {s.Linked:N0}  ·  Kept {s.Carried:N0}  ·  Skipped {s.Skipped:N0}  ·  Written {writtenText}{vss}")
            :T(
                $"完整备份成功  ·  新增 {s.Copied:N0}  ·  复用 {s.Linked:N0}  ·  写入 {writtenText}{vss}",
                $"Full backup succeeded  ·  New {s.Copied:N0}  ·  Reused {s.Linked:N0}  ·  Written {writtenText}{vss}");
    }
    void RenderBreadcrumb()
    {
        Crumb.Inlines.Clear();
        Crumb.ToolTip=null;
        if(snapshot==null||roots.Length==0)return;
        string rootLabel=T("备份","Backup");
        Crumb.ToolTip=path.Count==0?rootLabel:rootLabel+"  ›  "+string.Join("  ›  ",path);
        for(int i=0;i<=path.Count;i++){
            string name=i==0?rootLabel:path[i-1];
            if(i==path.Count){Crumb.Inlines.Add(new Run(name));break;}
            int depth=i;
            var link=new Hyperlink(new Run(name));
            link.SetResourceReference(TextElement.ForegroundProperty,"AccentBrush");
            link.Click+=(_,_)=>ReturnTo(depth);
            Crumb.Inlines.Add(link);
            Crumb.Inlines.Add(new Run("  ›  "));
        }
    }
    public void ShowToast(string text)
    {
        ToastText.Text="✓  "+text;
        ToastBanner.Visibility=Visibility.Visible;
        VssBanner.Visibility=Visibility.Collapsed;
        toastTimer.Stop();
        toastTimer.Start();
    }
    void DismissToastClick(object sender,RoutedEventArgs e){toastTimer.Stop();ToastBanner.Visibility=Visibility.Collapsed;UpdateVssBanner();}
    void UpdateVssBanner()
    {
        bool showBusy=app.Busy&&(busyVisuals||app.Paused);
        if(showBusy||ShadowSet.IsElevated||ToastBanner.Visibility==Visibility.Visible||app.IsRestoreOnly){
            VssBanner.Visibility=Visibility.Collapsed;
            return;
        }
        bool vssEnabled=app.Plan is {UseVss:true};
        if(vssEnabled){
            VssBanner.SetResourceReference(Border.BackgroundProperty,"WarnBg");
            VssBanner.SetResourceReference(Border.BorderBrushProperty,"WarnBorder");
            VssBannerText.SetResourceReference(TextBlock.ForegroundProperty,"WarnFg");
            VssBannerText.Text=T(
                "当前计划已启用卷影快照（VSS），但程序未以管理员身份运行，备份将会报错。",
                "VSS is enabled in your plan, but the app is not running as Administrator—backups will fail.");
            VssBannerAction.Content=T("立即以管理员重启","Restart as Admin");
            VssBannerDismiss.Visibility=Visibility.Collapsed;
            VssBanner.Visibility=Visibility.Visible;
            return;
        }
        if(app.VssTipDismissed){
            VssBanner.Visibility=Visibility.Collapsed;
            return;
        }
        VssBanner.SetResourceReference(Border.BackgroundProperty,"ProgressBg");
        VssBanner.SetResourceReference(Border.BorderBrushProperty,"ProgressBorder");
        VssBannerText.SetResourceReference(TextBlock.ForegroundProperty,"ProgressTitleFg");
        VssBannerDismiss.SetResourceReference(Control.ForegroundProperty,"ProgressDetailFg");
        VssBannerText.Text=T(
            "开启卷影快照（VSS）可备份正在使用的文件（需管理员权限；开启自启后以后开机免弹窗）。",
            "Enable Volume Shadow Copy (VSS) to back up in-use files (requires Admin; auto-start runs elevated without UAC prompts).");
        VssBannerAction.Content=T("以管理员重启并开启","Restart as Admin & Enable");
        VssBannerDismiss.Content=T("暂不需要","Not now");
        VssBannerDismiss.Visibility=Visibility.Visible;
        VssBanner.Visibility=Visibility.Visible;
    }
    void VssBannerActionClick(object sender,RoutedEventArgs e)
    {
        if(app.Busy)return;
        bool enableVss=app.Plan is not {UseVss:true};
        if(!app.RestartAsAdmin(enableVss))
            MessageBox.Show(this,T("已取消管理员权限授权。","Administrator elevation was cancelled."),T("提示","Notice"),MessageBoxButton.OK,MessageBoxImage.Information);
    }
    void VssBannerDismissClick(object sender,RoutedEventArgs e)=>app.DismissVssTip();
    void Refresh()
    {
        if(app.Busy){
            if(!busyVisuals){
                if(!app.QuietTask||app.Paused){
                    progressDelayTimer.Stop();
                    busyVisuals=true;
                }else if(!progressDelayTimer.IsEnabled){
                    progressDelayTimer.Start();
                }
            }
        }else{
            progressDelayTimer.Stop();
            busyVisuals=false;
        }
        bool showBusy=app.Busy&&(busyVisuals||app.Paused);
        Mode.Text=showBusy?app.Mode:app.IdleMode;
        State.Text=app.ScheduleStatus;
        if(app.Paused){
            ModeDot.Fill=ModePausedBrush;
            Mode.Foreground=ModePausedBrush;
        }else if(showBusy){
            ModeDot.Fill=ModeBusyBrush;
            Mode.Foreground=ModeBusyBrush;
        }else{
            ModeDot.Fill=ModeIdleBrush;
            Mode.SetResourceReference(TextBlock.ForegroundProperty,"FgSecondary");
        }
        Setup.IsEnabled=!showBusy&&!openingRestore;
        EmptyActions.Visibility=app.Plan==null&&!showBusy?Visibility.Visible:Visibility.Collapsed;
        EmptySetupButton.IsEnabled=EmptyRestoreButton.IsEnabled=!showBusy&&!openingRestore;
        SearchAll.IsEnabled=GlobalName.IsEnabled=hasHistory;
        Run.Content=T("立即备份","Back Up Now");
        Run.IsEnabled=!showBusy&&!app.Paused&&app.Plan!=null&&!app.IsRestoreOnly;
        Run.ToolTip=showBusy
            ?T($"正在执行{app.ActiveTask??"任务"}，请等待完成后再操作",$"Running {app.ActiveTask??"task"}; please wait until it finishes")
            :app.IsRestoreOnly?T("当前为仅恢复模式，如需备份请先在设置中添加来源文件夹","Restore-only mode; add source folders in Settings to run backups")
            :app.Paused?T("任务已暂停，请先点击「继续」","Paused; click Resume first"):null;
        Pause.Content=app.Paused?T("继续","Resume"):T("暂停","Pause");
        int checkedCount=rows.Count(r=>r.IsChecked);
        bool hasActive=Files.SelectedItem is FileRow;
        Copy.Content=checkedCount>0?T($"复制到… ({checkedCount})",$"Copy to… ({checkedCount})"):T("复制到…","Copy to…");
        Copy.IsEnabled=!showBusy&&!app.Paused&&(checkedCount>0||hasActive);
        Up.IsEnabled=snapshot!=null&&roots.Length>0&&path.Count>0;
        if(showBusy){
            ToastBanner.Visibility=Visibility.Collapsed;
            ProgressBanner.Visibility=Visibility.Visible;
            ProgressTitle.Text=app.Paused
                ?T($"任务已暂停（{app.ActiveTask??"任务"}）",$"Task paused ({app.ActiveTask??"task"})")
                :T($"正在执行{app.ActiveTask??"任务"}…",$"Running {app.ActiveTask??"task"}…");
            if(app.IsBackupTask){
                FileProgressPanel.Visibility=Visibility.Visible;
                FileProgressTitle.Text=T("当前文件","Current file");
                var dp=app.DetailedProgress;
                if(dp==null){
                    ProgressDetail.Text=app.Message;
                    TaskProgress.IsIndeterminate=!app.Paused;
                    TaskProgress.Value=0;
                    FileProgressDetail.Text=T("正在准备…","Preparing…");
                    FileProgress.IsIndeterminate=false;
                    FileProgress.Value=0;
                    TaskbarProgress.ProgressState=app.Paused
                        ?System.Windows.Shell.TaskbarItemProgressState.Paused
                        :System.Windows.Shell.TaskbarItemProgressState.Indeterminate;
                }else if(dp.Scanning){
                    ProgressDetail.Text=dp.Message;
                    TaskProgress.IsIndeterminate=!app.Paused;
                    TaskProgress.Value=0;
                    FileProgressDetail.Text=string.IsNullOrEmpty(dp.CurrentFile)
                        ?T("等待开始处理文件…","Waiting to process files…")
                        :dp.CurrentFile;
                    FileProgress.IsIndeterminate=false;
                    FileProgress.Value=0;
                    TaskbarProgress.ProgressState=app.Paused
                        ?System.Windows.Shell.TaskbarItemProgressState.Paused
                        :System.Windows.Shell.TaskbarItemProgressState.Indeterminate;
                }else if(dp.Finalizing){
                    ProgressDetail.Text=dp.TotalFiles>0
                        ?T($"文件进度 {dp.DoneFiles:N0} / {dp.TotalFiles:N0}（100%）",$"Files {dp.DoneFiles:N0} / {dp.TotalFiles:N0} (100%)")
                        :dp.Message;
                    TaskProgress.IsIndeterminate=false;
                    TaskProgress.Value=100;
                    FileProgressDetail.Text=dp.Message;
                    FileProgress.IsIndeterminate=!app.Paused;
                    FileProgress.Value=100;
                    TaskbarProgress.ProgressState=app.Paused
                        ?System.Windows.Shell.TaskbarItemProgressState.Paused
                        :System.Windows.Shell.TaskbarItemProgressState.Normal;
                    TaskbarProgress.ProgressValue=1d;
                }else{
                    double overall=dp.TotalFiles>0?(dp.OverallPercent??0):100;
                    ProgressDetail.Text=dp.TotalFiles>0
                        ?T($"文件进度 {dp.DoneFiles:N0} / {dp.TotalFiles:N0}（{overall:F1}%）",$"Files {dp.DoneFiles:N0} / {dp.TotalFiles:N0} ({overall:F1}%)")
                        :T("共 0 个文件","0 files");
                    TaskProgress.IsIndeterminate=false;
                    TaskProgress.Value=overall;
                    if(app.Paused){
                        TaskbarProgress.ProgressState=System.Windows.Shell.TaskbarItemProgressState.Paused;
                    }else{
                        TaskbarProgress.ProgressState=System.Windows.Shell.TaskbarItemProgressState.Normal;
                        TaskbarProgress.ProgressValue=overall/100d;
                    }
                    if(dp.FilePercent is double fp){
                        FileProgress.IsIndeterminate=false;
                        FileProgress.Value=fp;
                        FileProgressDetail.Text=string.IsNullOrEmpty(dp.CurrentFile)
                            ?dp.Message
                            :dp.SpeedMiBps>=0.05
                                ?$"{fp:F1}% · {dp.SpeedMiBps:F1} MiB/s · {dp.CurrentFile}"
                                :$"{fp:F1}% · {dp.CurrentFile}";
                    }else{
                        FileProgress.IsIndeterminate=false;
                        FileProgress.Value=0;
                        FileProgressDetail.Text=string.IsNullOrEmpty(dp.CurrentFile)?dp.Message:dp.CurrentFile;
                    }
                }
            }else{
                FileProgressPanel.Visibility=Visibility.Collapsed;
                FileProgress.IsIndeterminate=false;
                FileProgress.Value=0;
                ProgressDetail.Text=app.Message;
                if(app.Paused){
                    TaskProgress.IsIndeterminate=false;
                    TaskProgress.Value=app.ProgressPercent??0;
                    TaskbarProgress.ProgressState=System.Windows.Shell.TaskbarItemProgressState.Paused;
                }else if(app.ProgressPercent is double pct){
                    TaskProgress.IsIndeterminate=false;
                    TaskProgress.Value=pct;
                    TaskbarProgress.ProgressState=System.Windows.Shell.TaskbarItemProgressState.Normal;
                    TaskbarProgress.ProgressValue=pct/100d;
                }else{
                    TaskProgress.IsIndeterminate=true;
                    TaskbarProgress.ProgressState=System.Windows.Shell.TaskbarItemProgressState.Indeterminate;
                }
            }
        }else{
            ProgressBanner.Visibility=Visibility.Collapsed;
            FileProgressPanel.Visibility=Visibility.Collapsed;
            TaskProgress.IsIndeterminate=false;
            TaskProgress.Value=0;
            FileProgress.IsIndeterminate=false;
            FileProgress.Value=0;
            TaskbarProgress.ProgressState=System.Windows.Shell.TaskbarItemProgressState.None;
        }
        UpdateVssBanner();
    }
    public void ResetAndLoadHistory(){activeSource=null;path.Clear();historyPage=0;LoadHistory();}
    public async void LoadHistory(bool paging=false)
    {
        var p=app.Plan;
        var prevSnapId=!paging&&(historyPage>0||Timeline.SelectedIndex>0)?snapshot?.Id:null;
        var prevSource=activeSource;
        StopQuery();
        Older.IsEnabled=Newer.IsEnabled=false;
        loading=true;
        var seq=++request;
        Timeline.ItemsSource=null;
        hasHistory=false;
        roots=[];snapshot=null;
        lastFreeGiB=lastQuotaGiB=null;lastUsedBytes=null;
        Location.Text=p?.Target??T("尚未设置","Not configured");Space.Text="";
        currentSources=(p?.Sources??[]).Select(s=>new SourceItem(s,false)).ToArray();
        RebuildSourceUi(prevSource);
        RenderSnapshotHeader();
        ShowEmpty(p==null
            ?EmptyTimelineMessage()
            :T("正在读取备份记录…","Loading backup history…"));
        Refresh();
        try{
            if(p==null)return;
            query=new();
            var ct=query.Token;
            var (any,free,usedBytes,quota,mergedSources)=await Task.Run(()=>{
                var sources=HistorySources(p,ct);
                var freeVal=new DriveInfo(p.Target[..3]).AvailableFreeSpace/1073741824d;
                var usedVal=UsedBytes(p);
                var quotaVal=p.QuotaBytes/1073741824d;
                // Default order before applying the local sidebar preference.
                var list=new List<SourceItem>(p.Sources.Select(s=>new SourceItem(s,false)));
                foreach(var src in sources){
                    if(!list.Any(existing=>SameSource(existing.Source,src)))
                        list.Add(new SourceItem(src,true));
                }
                return (sources.Length>0,freeVal,usedVal,quotaVal,list.ToArray());
            },ct);
            if(seq!=request)return;
            hasHistory=any;
            lastFreeGiB=free;lastUsedBytes=usedBytes;lastQuotaGiB=quota;
            RenderSpace();
            currentSources=mergedSources;
            RebuildSourceUi(prevSource);
            loading=false;
            BindTimelineForActiveSource(prevSnapId);
        }catch(Exception ex){
            if(seq==request)ShowEmpty(ex.Message);
        }finally{
            if(seq==request)loading=false;
        }
    }
    static readonly string SourceOrderFile=System.IO.Path.Combine(Home,"source-order-v1.json");
    string[] sourceOrder=[];
    SourceItem? pressedSource;
    Point sourcePress;
    readonly System.Windows.Threading.DispatcherTimer sourceScroll=new(){Interval=TimeSpan.FromMilliseconds(40)};

    void SourceDown(object sender,MouseButtonEventArgs e)
    {
        if(loading||visibleSources.Length<2||FindListBoxItem(e.OriginalSource as DependencyObject)?.DataContext is not SourceItem item)return;
        // Defer selection until release so dragging another row leaves the open folder intact.
        if(!Sources.CaptureMouse())return;
        e.Handled=true;
        pressedSource=item;
        sourcePress=e.GetPosition(Sources);
    }

    void SourceMove(object sender,MouseEventArgs e)
    {
        if(pressedSource==null)return;
        e.Handled=true;
        if(e.LeftButton!=MouseButtonState.Pressed){EndSourceDrag();return;}
        var point=e.GetPosition(Sources);
        if(!sourceScroll.IsEnabled){
            if(Math.Abs(point.Y-sourcePress.Y)<SystemParameters.MinimumVerticalDragDistance&&
               Math.Abs(point.X-sourcePress.X)<SystemParameters.MinimumHorizontalDragDistance)return;
            sourceScroll.Start();
        }
        SourceSlot(point);
    }

    int SourceSlot(Point point)
    {
        if(!new Rect(Sources.RenderSize).Contains(point)){
            SourceMarker.Visibility=Visibility.Collapsed;
            Sources.Cursor=Cursors.No;
            return -1;
        }
        Sources.Cursor=Cursors.SizeNS;
        // Rows use pixel scrolling. Compare their actual midpoints in viewport coordinates.
        int slot=0,limit=visibleSources.Length;
        double y=0;
        while(slot<limit){
            int mid=(slot+limit)/2;
            if(Sources.ItemContainerGenerator.ContainerFromIndex(mid) is not ListBoxItem row){
                SourceMarker.Visibility=Visibility.Collapsed;
                return -1;
            }
            y=row.TranslatePoint(new Point(),Sources).Y;
            if(point.Y<y+row.ActualHeight/2)limit=mid;
            else {slot=mid+1;y+=row.ActualHeight;}
        }
        SourceMarker.Margin=new Thickness(0,Math.Clamp(y-1,0,Math.Max(0,Sources.ActualHeight-2)),0,0);
        SourceMarker.Visibility=Visibility.Visible;
        return slot;
    }

    void EndSourceDrag()
    {
        pressedSource=null;
        sourceScroll.Stop();
        SourceMarker.Visibility=Visibility.Collapsed;
        Sources.Cursor=null;
        if(Sources.IsMouseCaptured)Sources.ReleaseMouseCapture();
    }

    void SourceUp(object sender,MouseButtonEventArgs e)
    {
        if(pressedSource is not SourceItem item)return;
        e.Handled=true;
        var point=e.GetPosition(Sources);
        bool dragged=sourceScroll.IsEnabled;
        int slot=dragged?SourceSlot(point):-1;
        EndSourceDrag();
        if(!dragged){
            var row=FindListBoxItem(Sources.InputHitTest(point) as DependencyObject);
            if(row?.DataContext is SourceItem clicked&&clicked==item){
                Sources.SelectedItem=item;
                row.Focus();
            }
            return;
        }
        MoveSource(item,slot);
    }

    void MoveSource(SourceItem item,int slot)
    {
        int from=Array.IndexOf(visibleSources,item);
        if(slot<0||from<0)return;
        if(slot>from)slot--;
        if(slot==from)return;
        var ordered=visibleSources.ToList();
        ordered.RemoveAt(from);
        ordered.Insert(slot,item);
        // Keep hidden stopped sources in their slots and leave Plan.Sources untouched.
        int next=0;
        bool hidden=visibleSources.Length!=currentSources.Length;
        var ids=currentSources.Select(s=>s.Stopped&&hidden
            ?s.Source.Identity:ordered[next++].Source.Identity).ToArray();
        try{
            Directory.CreateDirectory(Home);
            Save(SourceOrderFile,ids);
        }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){
            MessageBox.Show(this,T("无法保存文件夹顺序：","Could not save folder order: ")+ex.Message,
                "ReFilesForWindows",MessageBoxButton.OK,MessageBoxImage.Warning);
            return;
        }
        sourceOrder=ids;
        loading=true;
        try{RebuildSourceUi(activeSource);}
        finally{loading=false;}
        Sources.ScrollIntoView(item);
    }

    void RebuildSourceUi(SourceItem? preferred)
    {
        EndSourceDrag();
        if(sourceOrder.Length>0){
            var rank=new Dictionary<string,int>(StringComparer.Ordinal);
            for(int i=0;i<sourceOrder.Length;i++)
                if(!string.IsNullOrEmpty(sourceOrder[i]))rank.TryAdd(sourceOrder[i],i);
            currentSources=currentSources.OrderBy(s=>rank.GetValueOrDefault(s.Source.Identity,int.MaxValue)).ToArray();
        }
        int stoppedCount=currentSources.Count(x=>x.Stopped);
        HideStopped.Visibility=!app.IsRestoreOnly&&stoppedCount>0?Visibility.Visible:Visibility.Collapsed;
        HideStopped.Content=T($"隐藏已停备 ({stoppedCount})",$"Hide stopped ({stoppedCount})");
        bool hide=HideStopped.Visibility==Visibility.Visible&&HideStopped.IsChecked==true;
        visibleSources=hide?currentSources.Where(x=>!x.Stopped).ToArray():currentSources;
        Sources.ItemsSource=visibleSources;
        SourceItem? chosen=null;
        if(preferred!=null)chosen=visibleSources.FirstOrDefault(x=>SameSource(x.Source,preferred.Source));
        chosen??=visibleSources.FirstOrDefault();
        activeSource=chosen;
        Sources.SelectedItem=chosen;
    }
    async void BindTimelineForActiveSource(string? preferredSnapshotId=null)
    {
        if(app.Plan is not Plan plan)return;
        StopQuery();
        var seq=++request;
        query=new();
        var ct=query.Token;
        var source=activeSource?.Source;
        bool changes=OnlyChanged.IsChecked==true;
        int index=historyPage;
        Older.IsEnabled=Newer.IsEnabled=false;
        snapshot=null;roots=[];
        Timeline.ItemsSource=null;
        RenderSnapshotHeader();
        ShowEmpty(T("正在读取备份记录…","Loading backup history…"));
        Snapshot[] data;
        try{
            data=await Task.Run(()=>HistoryPage(plan,source,changes,index*HistorySize,HistorySize+1,ct),ct);
        }catch(Exception ex){
            if(seq==request)ShowEmpty(ex.Message);
            return;
        }
        if(seq!=request)return;
        if(index>0&&data.Length==0){
            historyPage=0;
            BindTimelineForActiveSource(preferredSnapshotId);
            return;
        }
        var pageItems=data.Take(HistorySize).ToArray();
        Older.IsEnabled=data.Length>HistorySize;
        Newer.IsEnabled=index>0;
        loading=true;
        Timeline.SelectedIndex=-1;
        Timeline.ItemsSource=pageItems;
        snapshot=null;roots=[];
        Snapshot? chosen=pageItems.Length>0
            ?(preferredSnapshotId!=null?pageItems.FirstOrDefault(s=>s.Id==preferredSnapshotId):null)??pageItems[0]
            :null;
        if(chosen!=null){
            Timeline.SelectedItem=chosen;
            Timeline.ScrollIntoView(chosen);
        }
        loading=false;
        if(chosen!=null){
            OpenSnapshot(chosen);
        }else{
            RenderSnapshotHeader();
            ShowEmpty(EmptyTimelineMessage());
        }
    }
    void OnlyChangedClick(object sender,RoutedEventArgs e){if(loading)return;historyPage=0;BindTimelineForActiveSource(snapshot?.Id);}
    void NewerClick(object sender,RoutedEventArgs e){if(historyPage>0){historyPage--;BindTimelineForActiveSource();}}
    void OlderClick(object sender,RoutedEventArgs e){historyPage++;BindTimelineForActiveSource();}
    void ShowEmpty(string text)
    {
        Next.IsEnabled=Prev.IsEnabled=false;rows=[];Files.ItemsSource=null;All.IsChecked=false;Empty.Text=text;Count.Text="";Refresh();
        RenderBreadcrumb();
    }
    void TimeChanged(object sender,SelectionChangedEventArgs e)
    {
        if(loading||Timeline.SelectedItem is not Snapshot s)return;
        OpenSnapshot(s);
    }
    async void OpenSnapshot(Snapshot s)
    {
        int seq=++request;
        StopQuery();
        query=new();
        var ct=query.Token;
        snapshot=s;roots=[];
        RenderSnapshotHeader();
        ShowEmpty(T("正在打开…","Opening…"));
        try{
            var data=await Task.Run(()=>Engine.Entries(Root(app.Plan!,s.Id),Engine.Top(s),ct).ToArray(),ct);
            if(seq!=request)return;
            roots=data;
            if(activeSource!=null){
                var srcInSnap=FindSourceInSnapshot(s,activeSource.Source);
                if(srcInSnap!=null){
                    if(path.Count==0)path.Add(srcInSnap.Alias);
                    else path[0]=srcInSnap.Alias;
                }
            }
            Browse();
        }catch(OperationCanceledException) when(ct.IsCancellationRequested){}
        catch(Exception ex){if(seq==request)ShowEmpty(ex.Message);}
    }
    void HideStoppedChanged(object sender,RoutedEventArgs e)
    {
        if(loading)return;
        var prev=activeSource;
        loading=true;
        RebuildSourceUi(prev);
        loading=false;
        if(activeSource==null||prev==null||!SameSource(activeSource.Source,prev.Source)){
            path.Clear();
            historyPage=0;
            BindTimelineForActiveSource();
        }
    }
    void SourceChanged(object sender,SelectionChangedEventArgs e)
    {
        if(loading||Sources.SelectedItem is not SourceItem source)return;
        if(activeSource!=null&&SameSource(activeSource.Source,source.Source)&&path.Count>0)return;
        activeSource=source;
        path.Clear();
        path.Add(source.Alias);
        historyPage=0;
        BindTimelineForActiveSource(snapshot?.Id);
    }
    void Browse()
    {
        page=0;
        loading=true;
        Filter.Clear();
        loading=false;
        ReadPage(false);
    }
    void PreviousClick(object sender,RoutedEventArgs e){page--;ReadPage(false);}
    void NextClick(object sender,RoutedEventArgs e){page++;ReadPage(false);}
    void SortNameClick(object sender,RoutedEventArgs e)=>SetSort(0);
    void SortTimeClick(object sender,RoutedEventArgs e)=>SetSort(1);
    void SortSizeClick(object sender,RoutedEventArgs e)=>SetSort(2);
    void SetSort(int field)
    {
        if(sortField==field)sortDesc=!sortDesc;
        else {sortField=field;sortDesc=field!=0;}
        UpdateSortHeaders();
        page=0;
        if(snapshot!=null&&roots.Length>0)ReadPage(false);
    }
    async void ReadPage(bool debounce)
    {
        if(snapshot==null)return;
        StopQuery();
        query=new();
        var ct=query.Token;
        int seq=++request;
        var plan=app.Plan!;var selected=snapshot;var parts=path.ToArray();
        var filter=Filter.Text;
        int sort=sortField;
        bool descending=sortDesc;
        string? locateName=pendingLocateFile;
        pendingLocateFile=null;
        int targetPage=page;
        ShowEmpty(T("读取中…","Loading…"));

        try{
            if(debounce)await Task.Delay(250,ct);
            var (resolvedPage,data)=await Task.Run(()=>{
                int pIndex=targetPage;
                if(!string.IsNullOrEmpty(locateName)){
                    int idx=Engine.FindEntryOffset(plan,selected,parts,locateName,ct,filter,sort,descending);
                    if(idx>=0)pIndex=idx/PageSize;
                }
                int offset=pIndex*PageSize;
                var items=Engine.ListFolder(plan,selected,parts,ct,offset,PageSize+1,filter,sort,descending).ToArray();
                return (pIndex,items);
            },ct);
            if(seq!=request)return;
            page=resolvedPage;
            Next.IsEnabled=data.Length>PageSize;
            Prev.IsEnabled=page>0;
            rows=data.Take(PageSize).Select(e=>new FileRow(e)).ToArray();
            ScrollViewer.SetCanContentScroll(Files,rows.Length>200);
            Files.ItemsSource=rows;
            if(!string.IsNullOrEmpty(locateName)&&
               rows.FirstOrDefault(x=>string.Equals(x.Name,locateName,StringComparison.Ordinal)) is FileRow located){
                Files.SelectedItem=located;
                Files.ScrollIntoView(located);
            }else if(rows.Length>0){
                Files.ScrollIntoView(rows[0]);
            }
            Empty.Text=rows.Length==0?T("当前没有匹配项目","No matching items"):"";
            Selection();
        }catch(OperationCanceledException) when(ct.IsCancellationRequested){}
        catch(Exception ex){if(seq==request)ShowEmpty(ex.Message);}
    }
    FileRow[] CheckedRows()=>rows.Where(r=>r.IsChecked).ToArray();
    Entry[] CopyTargets(bool contextMenu=false)
    {
        var checkedItems=CheckedRows();
        if(contextMenu){
            if(Files.SelectedItem is FileRow active){
                if(active.IsChecked&&checkedItems.Length>1)return checkedItems.Select(r=>r.Entry).ToArray();
                return [active.Entry];
            }
            return checkedItems.Select(r=>r.Entry).ToArray();
        }
        if(checkedItems.Length>0)return checkedItems.Select(r=>r.Entry).ToArray();
        return Files.SelectedItem is FileRow single?[single.Entry]:[];
    }
    void Selection()
    {
        int checkedCount=rows.Count(r=>r.IsChecked);
        bool hasActive=Files.SelectedItem is FileRow;
        Count.Text=checkedCount>0
            ?T($"第 {page+1} 页 · 本页 {rows.Length} 项    已勾选 {checkedCount} 项",$"Page {page+1} · {rows.Length} items    {checkedCount} checked")
            :hasActive
                ?T($"第 {page+1} 页 · 本页 {rows.Length} 项    已选中 1 项",$"Page {page+1} · {rows.Length} items    1 selected")
                :T($"第 {page+1} 页 · 本页 {rows.Length} 项",$"Page {page+1} · {rows.Length} items");
        All.IsChecked=rows.Length==0||checkedCount==0?false:checkedCount==rows.Length?true:null;
        Refresh();
    }
    void FileCheckClick(object sender,RoutedEventArgs e)=>Selection();
    void SelectAllClick(object sender,RoutedEventArgs e)
    {
        bool checkAll=rows.Any(r=>!r.IsChecked);
        foreach(var r in rows)r.IsChecked=checkAll;
        Selection();
    }
    void FilterChanged(object sender,TextChangedEventArgs e){if(!loading&&roots.Length>0){page=0;ReadPage(true);}}
    void FileChanged(object sender,SelectionChangedEventArgs e)=>Selection();
    void Enter(Entry item)
    {
        path.Add(item.Name);
        if(path.Count==1&&snapshot!=null){
            var matchedSnapSrc=snapshot.Plan.Sources.FirstOrDefault(x=>string.Equals(x.Alias,item.Name,StringComparison.OrdinalIgnoreCase));
            var found=matchedSnapSrc!=null?visibleSources.FirstOrDefault(x=>SameSource(x.Source,matchedSnapSrc)):null;
            if(found!=null){
                activeSource=found;
                loading=true;
                Sources.SelectedItem=found;
                loading=false;
                historyPage=0;
                BindTimelineForActiveSource(snapshot.Id);
                return;
            }
        }
        Browse();
    }
    static bool HasVisualAncestor<T>(DependencyObject? obj) where T : DependencyObject
    {
        while(obj!=null){
            if(obj is T)return true;
            obj=VisualTreeHelper.GetParent(obj);
        }
        return false;
    }
    void FilesLeftClick(object sender,MouseButtonEventArgs e)
    {
        var source=e.OriginalSource as DependencyObject;
        if(HasVisualAncestor<CheckBox>(source)||HasVisualAncestor<System.Windows.Controls.Primitives.ScrollBar>(source))return;
        var item=FindListBoxItem(source);
        if(item==null){
            Files.SelectedItem=null;
            return;
        }
        if(item.DataContext is not FileRow row)return;
        if(!ReferenceEquals(Files.SelectedItem,row))Files.SelectedItem=row;
        if(e.ClickCount==2){
            e.Handled=true;
            OpenItem(row.Entry);
        }
    }
    static ListBoxItem? FindListBoxItem(DependencyObject? obj)
    {
        while(obj!=null&&obj is not ListBoxItem)obj=VisualTreeHelper.GetParent(obj);
        return obj as ListBoxItem;
    }
    void FilesRightClick(object sender,MouseButtonEventArgs e)
    {
        var item=FindListBoxItem(e.OriginalSource as DependencyObject);
        if(item?.DataContext is FileRow row)Files.SelectedItem=row;
    }
    void FileMenuOpened(object sender,RoutedEventArgs e)
    {
        var active=Files.SelectedItem as FileRow;
        MenuOpen.Visibility=active==null?Visibility.Collapsed:Visibility.Visible;
        MenuOpen.Header=active is {Folder:true}?T("打开文件夹","Open folder"):T("打开","Open");
        MenuOpen.IsEnabled=active is {Folder:true}||(!app.Busy&&!app.Paused);
        var targets=CopyTargets(contextMenu:true);
        MenuCopySelected.IsEnabled=!app.Busy&&!app.Paused&&targets.Length>0;
        MenuCopySelected.Header=targets.Length>1
            ?T($"复制已勾选的 {targets.Length} 项到…",$"Copy {targets.Length} checked items to…")
            :T("复制到…","Copy to…");
        MenuCopyName.IsEnabled=targets.Length>0;
    }
    void MenuOpenClick(object sender,RoutedEventArgs e)
    {
        if(Files.SelectedItem is FileRow row)OpenItem(row.Entry);
    }
    void OpenItem(Entry item)
    {
        if(item.Folder){Enter(item);return;}
        if(snapshot!=null&&app.Plan!=null)OpenVersion(app.Plan,snapshot,path.ToArray(),item);
    }
    void OpenVersion(Plan plan,Snapshot version,string[] parts,Entry item,Window? owner=null)
    {
        var dialogOwner=owner??this;
        if(app.Busy||app.Paused){
            MessageBox.Show(dialogOwner,T("请等待当前任务完成或恢复运行后再打开文件。","Wait for the current task to finish or resume before opening a file."));
            return;
        }
        if(Engine.IsBlockedPreviewExtension(item.Name)){
            MessageBox.Show(dialogOwner,T("该文件可能运行程序或自动挂载。请先使用「复制到…」取回文件，再自行打开。",
                "This file may run code or mount an image. Use Copy to… and open the exported file separately."));
            return;
        }
        app.Execute(engine=>{
            string file=engine.PreparePreview(plan,version,parts,item);
            try{
                var start=new ProcessStartInfo(file){UseShellExecute=true};
                if(ShadowSet.IsElevated){
                    // Hand off to the logged-in desktop instead of launching an editor as administrator.
                    start=new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe"));
                    start.ArgumentList.Add(file);
                }
                using var launched=Process.Start(start);
            }catch(Win32Exception ex) when(ex.NativeErrorCode==1155){
                Engine.DiscardPreview(file);
                throw new IOException(T("请先在 Windows 中为此文件类型设置默认应用，或使用「复制到…」。",
                    "Choose a default app for this file type in Windows, or use Copy to…"),ex);
            }catch{
                Engine.DiscardPreview(file);
                throw;
            }
            return "";
        },taskName:T("打开历史文件","Open historical file"),dialogOwner:owner,quiet:true);
    }
    void MenuCopyNameClick(object sender,RoutedEventArgs e)
    {
        var names=CopyTargets(contextMenu:true).Select(x=>x.Name).ToArray();
        if(names.Length>0)try{Clipboard.SetText(string.Join(Environment.NewLine,names));}catch{}
    }
    void TimelineRightClick(object sender,MouseButtonEventArgs e)
    {
        var item=FindListBoxItem(e.OriginalSource as DependencyObject);
        if(item!=null&&!item.IsSelected)item.IsSelected=true;
    }
    void TimelineMenuOpened(object sender,RoutedEventArgs e)
    {
        MenuVerifySnapshot.IsEnabled=!app.Busy&&!app.Paused&&snapshot!=null&&roots.Length>0;
        MenuSnapshotLogs.IsEnabled=snapshot!=null;
        MenuSnapshotLogs.Visibility=snapshot is {Partial:true}?Visibility.Visible:Visibility.Collapsed;
    }
    void VerifyTimelineClick(object sender,RoutedEventArgs e)
    {
        if(snapshot is not Snapshot s||app.Plan is not Plan plan||roots.Length==0)return;
        var items=roots;
        app.Execute(engine=>{
            engine.Export(plan,s,[],items,null);
            return T($"时间点 {s.Label} 完整性检查通过",$"Snapshot {s.Label} integrity check passed");
        },taskName:T("完整性检查","Integrity check"),onBackupDone:(_,msg)=>ShowToast(msg));
    }
    void FileKey(object sender,KeyEventArgs e)
    {
        if(e.Key==Key.Back){e.Handled=true;ReturnTo(path.Count-1);return;}
        if(e.Key==Key.Space&&Files.SelectedItem is FileRow row){
            e.Handled=true;
            if(!e.IsRepeat){row.IsChecked=!row.IsChecked;Selection();}
            return;
        }
        if(e.Key==Key.Enter&&Files.SelectedItem is FileRow enterRow){
            e.Handled=true;
            if(!e.IsRepeat)OpenItem(enterRow.Entry);
        }
    }
    void WindowMouseDown(object sender,MouseButtonEventArgs e)
    {
        if(e.ChangedButton!=MouseButton.XButton1)return;
        e.Handled=true;
        ReturnTo(path.Count-1);
    }
    void WindowKeyDown(object sender,KeyEventArgs e)
    {
        if(pressedSource!=null&&e.Key==Key.Escape){EndSourceDrag();e.Handled=true;return;}
        if(e.Key==Key.F1){e.Handled=true;if(!e.IsRepeat)ShowHelp();return;}
        if(e.Key==Key.F5&&Keyboard.Modifiers==ModifierKeys.None){
            e.Handled=true;
            if(!e.IsRepeat&&!app.Busy&&app.Plan!=null)LoadHistory();
            return;
        }
        if(Keyboard.Modifiers==ModifierKeys.Control&&e.Key==Key.F){
            e.Handled=true;
            Filter.Focus();
            Filter.SelectAll();
            return;
        }
        if((Keyboard.Modifiers==ModifierKeys.Control&&e.Key==Key.K)||
           (Keyboard.Modifiers==(ModifierKeys.Control|ModifierKeys.Shift)&&e.Key==Key.F)){
            e.Handled=true;
            if(GlobalName.IsEnabled){GlobalName.Focus();GlobalName.SelectAll();}
            return;
        }
        if(e.Key!=Key.BrowserBack&&!(e.Key==Key.System&&e.SystemKey==Key.Left&&Keyboard.Modifiers==ModifierKeys.Alt))return;
        e.Handled=true;
        if(!e.IsRepeat)ReturnTo(path.Count-1);
    }
    void UpClick(object sender,RoutedEventArgs e)=>ReturnTo(path.Count-1);
    void ReturnTo(int depth)
    {
        if(!Up.IsEnabled||depth<0||depth>=path.Count)return;
        path.RemoveRange(depth,path.Count-depth);
        if(depth==0){
            activeSource=null;
            loading=true;
            Sources.SelectedIndex=-1;
            loading=false;
            BindTimelineForActiveSource(snapshot?.Id);
            return;
        }
        Browse();
    }
    void HelpClick(object sender,RoutedEventArgs e)=>ShowHelp();
    void LogsClick(object sender,RoutedEventArgs e)=>ShowLogs(snapshot is {Partial:true}?snapshot.Id:null);
    void ViewIssuesClick(object sender,RoutedEventArgs e)=>ShowLogs(snapshot?.Id);
    public void ShowLogs(string? snapshotId=null)
    {
        var logWin=OwnedWindows.OfType<LogWindow>().FirstOrDefault();
        if(logWin==null){new LogWindow(app,snapshotId){Owner=this}.Show();return;}
        logWin.FocusSnapshot(snapshotId);
        if(logWin.WindowState==WindowState.Minimized)logWin.WindowState=WindowState.Normal;
        logWin.Activate();
    }
    void ShowHelp()
    {
        var help=OwnedWindows.OfType<HelpWindow>().FirstOrDefault();
        if(help==null){new HelpWindow{Owner=this}.Show();return;}
        if(help.WindowState==WindowState.Minimized)help.WindowState=WindowState.Normal;
        help.Activate();
    }
    async void RestoreFromDriveClick(object sender,RoutedEventArgs e)
    {
        if(app.Busy||openingRestore)return;
        var picker=new Microsoft.Win32.OpenFolderDialog{Title=T("选择已有的 ReFilesForWindows 备份文件夹","Select an existing ReFilesForWindows backup folder")};
        if(picker.ShowDialog(this)!=true)return;
        var folder=picker.FolderName;
        openingRestore=true;
        Refresh();
        try{
            var plan=await Task.Run(()=>OpenExisting(folder));
            if(!IsLoaded)return;
            app.Apply(plan);
            ResetAndLoadHistory();
            ShowToast(T($"已打开备份盘（仅恢复模式）：{plan.Target}",$"Opened backup drive (restore-only): {plan.Target}"));
        }catch(Exception ex){
            if(IsLoaded)MessageBox.Show(this,ex.Message,T("无法打开备份盘","Cannot Open Backup Drive"),MessageBoxButton.OK,MessageBoxImage.Warning);
        }finally{
            openingRestore=false;
            if(IsLoaded)Refresh();
        }
    }
    void SettingsClick(object sender,RoutedEventArgs e)=>Edit();
    public void Edit()
    {
        if(app.Busy||openingRestore||OwnedWindows.Cast<Window>().Any(w=>w is not HelpWindow and not LogWindow))return;
        var dialog=new SettingsDialog(app){Owner=this};
        if(dialog.ShowDialog()==true){
            if(dialog.MigrationTarget is string target){
                app.MigrateRepository(target);
                return;
            }
            if(dialog.RestoredFromDrive){
                ResetAndLoadHistory();
                if(app.Plan!=null)ShowToast(T($"已打开备份盘（仅恢复模式）：{app.Plan.Target}",$"Opened backup drive (restore-only): {app.Plan.Target}"));
                return;
            }
            path.Clear();historyPage=0;LoadHistory();
        }
    }
    void RunClick(object sender,RoutedEventArgs e)=>app.Backup();
    void CancelClick(object sender,RoutedEventArgs e)=>app.Cancel();
    void PauseClick(object sender,RoutedEventArgs e)=>app.TogglePause();
    void CopyClick(object sender,RoutedEventArgs e)=>RunCopyTargets(contextMenu:false);
    void MenuCopyClick(object sender,RoutedEventArgs e)=>RunCopyTargets(contextMenu:true);
    void RunCopyTargets(bool contextMenu)
    {
        if(snapshot is not Snapshot s||app.Plan is not Plan p)return;
        var items=CopyTargets(contextMenu);
        if(items.Length==0)return;
        CopyItems(p,s,path.ToArray(),items);
    }
    void SearchKey(object sender,KeyEventArgs e)
    {
        if(e.Key==Key.Enter){e.Handled=true;SearchClick(sender,e);}
    }
    void SearchClick(object sender,RoutedEventArgs e)
    {
        if(app.Plan is not Plan p)return;
        var sourceList=currentSources.Select(s=>(s.Source,s.Stopped)).ToArray();
        var dialog=new SearchDialog(
            app,p,sourceList,GlobalName.Text,
            (hit,owner)=>OpenVersion(p,hit.Snapshot,hit.Parts,hit.Item,owner),
            (hit,owner)=>CopyItems(p,hit.Snapshot,hit.Parts,[hit.Item],owner)){Owner=this};
        if(dialog.ShowDialog()==true&&dialog.LocateTarget is SearchHit located){
            LocateSearchHit(located);
        }
        GlobalName.Text=dialog.Keyword.Text;
    }
    async void LocateSearchHit(SearchHit hit)
    {
        if(app.Plan is not Plan plan)return;
        var hitSrc=hit.Parts.Length>0
            ?hit.Snapshot.Plan.Sources.FirstOrDefault(x=>string.Equals(x.Alias,hit.Parts[0],StringComparison.OrdinalIgnoreCase))
            :null;
        SourceItem? targetItem=hitSrc!=null?currentSources.FirstOrDefault(x=>SameSource(x.Source,hitSrc)):null;
        if(targetItem!=null){
            loading=true;
            if(targetItem.Stopped&&HideStopped.IsChecked==true)HideStopped.IsChecked=false;
            RebuildSourceUi(targetItem);
            loading=false;
        }
        StopQuery();
        var seq=++request;
        query=new();
        var ct=query.Token;
        bool wantChanges=OnlyChanged.IsChecked==true;
        var filterSource=activeSource?.Source;
        try{
            var (offset,turnOffChanges)=await Task.Run(()=>{
                int off=HistoryOffset(plan,filterSource,wantChanges,hit.Snapshot.Id,ct);
                if(off>=0)return (off,false);
                if(wantChanges){
                    int allOff=HistoryOffset(plan,filterSource,false,hit.Snapshot.Id,ct);
                    if(allOff>=0)return (allOff,true);
                }
                return (-1,false);
            },ct);
            if(seq!=request)return;
            if(offset<0){
                ShowEmpty(T("未在当前时间轴中找到该历史快照","Snapshot was not found in the current timeline"));
                return;
            }
            if(turnOffChanges){
                loading=true;
                OnlyChanged.IsChecked=false;
                loading=false;
            }
            historyPage=offset/HistorySize;
            path.Clear();
            path.AddRange(hit.Parts);
            pendingLocateFile=hit.Item.Name;
            BindTimelineForActiveSource(hit.Snapshot.Id);
        }catch(OperationCanceledException) when(ct.IsCancellationRequested){}
        catch(Exception ex){if(seq==request)ShowEmpty(ex.Message);}
    }
    void CopyItems(Plan p,Snapshot s,string[] parts,Entry[] items,Window? owner=null)
    {
        var dialogOwner=owner??this;
        if(app.Busy||app.Paused){MessageBox.Show(dialogOwner,T("请等待当前任务完成或恢复运行后再复制。","Please wait for the current task to finish or resume before copying."));return;}
        var picker=new Microsoft.Win32.OpenFolderDialog{Title=T("选择独立的复制目标文件夹","Select a separate destination folder")};
        if(picker.ShowDialog(dialogOwner)!=true)return;
        var dest=picker.FolderName;
        var choice=MessageBox.Show(dialogOwner,
            T($"从 {s.Label} 复制 {items.Length} 项到：\n{dest}\n\n遇到同名项，是否保留两份？\n选择“否”将跳过同名项。",
              $"Copy {items.Length} item(s) from {s.Label} to:\n{dest}\n\nKeep both copies if a file or folder already exists?\nChoose \"No\" to skip existing items."),
            T("复制到其他位置","Copy to Folder"),MessageBoxButton.YesNoCancel,MessageBoxImage.Question,MessageBoxResult.No);
        if(choice==MessageBoxResult.Cancel)return;
        app.Execute(engine=>{
            var result=engine.Export(p,s,parts,items,dest,choice==MessageBoxResult.Yes);
            return T($"已复制 {result.Done} 项，跳过 {result.Skipped} 项",$"Copied {result.Done} item(s), skipped {result.Skipped}");
        },taskName:T("复制文件","Copy files"),copyDestination:dest,dialogOwner:owner);
    }
}
