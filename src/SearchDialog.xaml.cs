using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using static TimeBackup.L10n;

namespace TimeBackup;

partial class SearchDialog : Window
{
    sealed record SourceFilterOption(Source? Source,bool Stopped)
    {
        public string Label=>Source==null
            ?T("全部文件夹","All Folders")
            :Stopped?T($"{Source.Alias}（已停备）",$"{Source.Alias} (Stopped)"):Source.Alias;
    }

    const int Size=100;
    readonly Program app;
    readonly Plan plan;
    readonly (Source Source,bool Stopped)[] allSources;
    readonly Action<SearchHit,Window> onOpen;
    readonly Action<SearchHit,Window> onCopy;
    int page;
    bool syncingSources,trackingTask;
    string searchStatus="";
    CancellationTokenSource? query;
    public bool LocateRequested {get;private set;}
    public SearchHit? Selected=>Results.SelectedItem as SearchHit;

    internal SearchDialog(Program app,Plan plan,(Source Source,bool Stopped)[] sources,string text,Action<SearchHit,Window> onOpen,Action<SearchHit,Window> onCopy)
    {
        this.app=app;
        this.plan=plan;
        allSources=sources;
        this.onOpen=onOpen;
        this.onCopy=onCopy;
        InitializeComponent();
        ThemeManager.Attach(this);
        BuildSourceFilter(null);
        ApplyLanguage();
        Keyword.Text=text;
        Loaded+=(_,_)=>{
            app.Changed+=OnAppChanged;
            L10n.LanguageChanged+=OnLanguageChanged;
            Keyword.Focus();
            Find(0);
        };
        Closed+=(_,_)=>{
            query?.Cancel();
            app.Changed-=OnAppChanged;
            L10n.LanguageChanged-=OnLanguageChanged;
        };
    }

    void BuildSourceFilter(Source? selected)
    {
        syncingSources=true;
        try{
            var items=new List<SourceFilterOption>{new(null,false)};
            foreach(var (src,stopped) in allSources)items.Add(new(src,stopped));
            SourceFilter.ItemsSource=items;
            SourceFilter.SelectedItem=selected==null
                ?items[0]
                :items.FirstOrDefault(x=>x.Source!=null&&SameSource(x.Source,selected))??items[0];
        }finally{
            syncingSources=false;
        }
    }

    static bool SameSource(Source a,Source b)=>
        (!string.IsNullOrEmpty(a.Identity)&&!string.IsNullOrEmpty(b.Identity)&&a.Identity==b.Identity)||
        string.Equals(a.Path,b.Path,StringComparison.OrdinalIgnoreCase);

    void OnLanguageChanged()
    {
        var current=(SourceFilter.SelectedItem as SourceFilterOption)?.Source;
        BuildSourceFilter(current);
        ApplyLanguage();
    }

    void OnAppChanged()
    {
        UpdateActionButtons();
        if(trackingTask){
            if(app.Busy){
                Status.Text=app.Message;
            }else{
                trackingTask=false;
                Status.Text=string.IsNullOrEmpty(app.Message)?searchStatus:app.Message;
            }
        }
    }

    void ApplyLanguage()
    {
        Title=T("全局搜索","Search All");
        HeadingText.Text=T("所有备份文件夹 · 全部时间点","All Backup Folders · All Snapshots");
        SearchButton.Content=T("搜索","Search");
        Exact.Content=T("完整文件名匹配","Exact filename");
        Keyword.Tag=T("输入文件名关键词，按回车搜索…","Type filename keyword and press Enter…");
        SourceFilter.ToolTip=T("按备份文件夹筛选搜索范围","Filter search scope by backup folder");
        CloseButton.Content=T("关闭","Close");
        LocateHit.Content=T("定位到时间轴","Show in Timeline");
        LocateHit.ToolTip=T("在主窗口中跳转到该时间点和目录并选中此文件","Jump to this snapshot and folder in the main window");
        OpenHit.Content=T("打开","Open");
        OpenHit.ToolTip=T("用默认应用打开只读副本（不关闭搜索窗口，便于连续对比版本）","Open a verified read-only copy in the default app without closing Search");
        CopyHit.Content=T("复制到…","Copy to…");
        Prev.Content=T("上一页","Prev");
        Next.Content=T("下一页","Next");
        ColBackupTime.Header=T("最近备份时间","Latest Snapshot");
        ColFileName.Header=T("文件名","File Name");
        ColOriginalPath.Header=T("原始路径","Original Path");
        ColModified.Header=T("修改时间","Modified");
        ColSize.Header=T("大小","Size");
        MenuOpenHit.Header=T("打开","Open");
        MenuLocateHit.Header=T("定位到时间轴","Show in Timeline");
        MenuCopyHit.Header=T("复制到…","Copy to…");
        MenuCopyPath.Header=T("复制原始路径","Copy original path");
    }

    void UpdateActionButtons()
    {
        bool hasSelection=Selected!=null;
        bool canRun=hasSelection&&!app.Busy&&!app.Paused;
        LocateHit.IsEnabled=hasSelection;
        OpenHit.IsEnabled=canRun;
        CopyHit.IsEnabled=canRun;
    }

    void SetSearchStatus(string text)
    {
        searchStatus=text;
        if(!trackingTask)Status.Text=text;
    }

    void ResetSearch(object sender,RoutedEventArgs e)
    {
        if(!IsLoaded)return;
        query?.Cancel();
        Results.ItemsSource=null;
        Next.IsEnabled=Prev.IsEnabled=false;
        UpdateActionButtons();
        SetSearchStatus(T("输入文件名，按回车搜索","Enter a filename and press Enter to search"));
    }

    void SourceFilterChanged(object sender,SelectionChangedEventArgs e)
    {
        if(!IsLoaded||syncingSources)return;
        if(Keyword.Text.Trim().Length>0)Find(0);
    }

    void FindClick(object sender,RoutedEventArgs e)=>Find(0);
    void NextClick(object sender,RoutedEventArgs e)=>Find(page+1);
    void PrevClick(object sender,RoutedEventArgs e)=>Find(page-1);
    void SelectionChanged(object sender,SelectionChangedEventArgs e)=>UpdateActionButtons();

    void LocateClick(object sender,RoutedEventArgs e)
    {
        if(Selected==null)return;
        LocateRequested=true;
        DialogResult=true;
    }

    void OpenClick(object sender,RoutedEventArgs e)
    {
        if(Selected is not SearchHit hit)return;
        trackingTask=true;
        onOpen(hit,this);
        if(!app.Busy)trackingTask=false;
        UpdateActionButtons();
    }

    void Choose(object sender,RoutedEventArgs e)
    {
        if(Selected is not SearchHit hit)return;
        trackingTask=true;
        onCopy(hit,this);
        if(!app.Busy)trackingTask=false;
        UpdateActionButtons();
    }

    void CopyPathClick(object sender,RoutedEventArgs e)
    {
        if(Selected is not SearchHit hit)return;
        try{Clipboard.SetText(hit.FullPath);}catch{}
    }

    void ResultRightClick(object sender,MouseButtonEventArgs e)
    {
        if(e.OriginalSource is DependencyObject source&&
           ItemsControl.ContainerFromElement(Results,source) is DataGridRow row){
            Results.SelectedItem=row.Item;
        }
    }

    void ResultMenuOpened(object sender,RoutedEventArgs e)
    {
        bool hasSelection=Selected!=null;
        bool canRun=hasSelection&&!app.Busy&&!app.Paused;
        MenuOpenHit.IsEnabled=canRun;
        MenuLocateHit.IsEnabled=hasSelection;
        MenuCopyHit.IsEnabled=canRun;
        MenuCopyPath.IsEnabled=hasSelection;
    }

    void ResultKey(object sender,KeyEventArgs e)
    {
        if(e.Key!=Key.Enter)return;
        e.Handled=true;
        if(!e.IsRepeat)OpenClick(sender,e);
    }

    void ResultDoubleClick(object sender,MouseButtonEventArgs e)
    {
        if(e.ChangedButton!=MouseButton.Left||e.OriginalSource is not DependencyObject source||
           ItemsControl.ContainerFromElement(Results,source) is not DataGridRow row)return;
        e.Handled=true;
        Results.SelectedItem=row.Item;
        OpenClick(sender,e);
    }

    async void Find(int index)
    {
        ResetSearch(this,new RoutedEventArgs());
        string term=Keyword.Text.Trim();
        if(term.Length==0)return;
        using var pending=new CancellationTokenSource();
        query=pending;
        var ct=pending.Token;
        var exact=Exact.IsChecked==true;
        var filterSource=(SourceFilter.SelectedItem as SourceFilterOption)?.Source;
        SetSearchStatus(T("正在搜索…","Searching…"));
        try{
            var hits=await Task.Run(()=>Engine.SearchHistory(plan,term,exact,index*Size,Size+1,ct,filterSource),ct);
            if(ct.IsCancellationRequested)return;
            page=index;
            Prev.IsEnabled=page>0;
            Next.IsEnabled=hits.Length>Size;
            Results.ItemsSource=hits.Length>Size?hits[..Size]:hits;
            if(hits.Length>0)Results.ScrollIntoView(hits[0]);
            UpdateActionButtons();
            SetSearchStatus(hits.Length==0
                ?T("没有匹配的文件","No matching files")
                :T($"第 {page+1} 页 · 本页 {Results.Items.Count} 项，已合并连续相同版本",$"Page {page+1} · {Results.Items.Count} items (consecutive identical versions merged)"));
        }catch(Exception ex){if(!ct.IsCancellationRequested)SetSearchStatus(T("搜索失败：","Search failed: ")+ex.Message);}
        finally{if(query==pending)query=null;}
    }
}
