using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Documents;
using static TimeBackup.Storage;

namespace TimeBackup;

partial class MainWindow : Window
{
    readonly Program app;
    Snapshot? snapshot;
    Entry[] roots=[],entries=[];
    readonly List<string> path=[];
    int request,historyPage,page;
    const int PageSize=500,HistorySize=60;
    System.Threading.CancellationTokenSource? query;
    void StopQuery(){query?.Cancel();query?.Dispose();query=null;}
    bool loading;
    internal MainWindow(Program owner)
    {
        app=owner;
        InitializeComponent();
        Loaded+=(_,_)=>{app.Changed+=Refresh;LoadHistory();};
        Closed+=(_,_)=>{request++;StopQuery();app.Changed-=Refresh;};
    }
    void Refresh()
    {
        Mode.Text=app.Mode;State.Text=app.Message;
        Setup.IsEnabled=!app.Busy;
        SearchAll.IsEnabled=GlobalName.IsEnabled=Timeline.Items.Count>0;
        Run.Content=app.Busy?"取消任务":"立即备份";
        Run.IsEnabled=app.Busy||(!app.Paused&&app.Plan!=null);
        Pause.Content=app.Paused?"继续":"暂停";
        Copy.IsEnabled=!app.Busy&&!app.Paused&&Files.SelectedItems.Count>0;
        Verify.IsEnabled=!app.Busy&&!app.Paused&&roots.Length>0;
        Up.IsEnabled=snapshot!=null&&roots.Length>0&&path.Count>0;
    }
    public async void LoadHistory(bool paging=false)
    {
        var p=app.Plan;
        var prev=!paging&&(historyPage>0||Timeline.SelectedIndex>0)?snapshot?.Id:null;
        StopQuery();
        Older.IsEnabled=Newer.IsEnabled=false;
        loading=true;
        var seq=++request;
        Timeline.ItemsSource=null;
        Sources.ItemsSource=p?.Sources;
        roots=[];snapshot=null;
        Location.Text=p?.Target??"尚未设置";Space.Text="";
        Heading.Text="还没有备份";Details.Text="";ViewIssues.Visibility=Visibility.Collapsed;
        ShowEmpty(p==null?"在右上角设置中选择备份文件夹":"点击“立即备份”创建第一个时间点");
        Refresh();
        try{
            if(p==null)return;
            var offset=historyPage*HistorySize;
            var (snapshots,space)=await Task.Run(()=>{
                var history=History(p,offset).Take(HistorySize+1).ToArray();
                var free=new DriveInfo(p.Target[..3]).AvailableFreeSpace/1073741824d;
                var usage=p.QuotaBytes>0?$"已用 {UsedBytes(p)/1073741824d:0.###} GiB\n上限 {p.QuotaBytes/1073741824d:0.###} GiB":"未限制空间";
                return (history,$"磁盘可用 {free:N1} GiB\n{usage}");
            });
            if(seq!=request)return;
            if(historyPage>0&&snapshots.Length==0){historyPage=0;_ = Dispatcher.InvokeAsync(()=>LoadHistory(true));return;}
            Space.Text=space;
            Older.IsEnabled=snapshots.Length>HistorySize;
            Newer.IsEnabled=historyPage>0;
            Timeline.ItemsSource=snapshots.Take(HistorySize).ToArray();
            loading=false;
            if(snapshots.Length>0){Timeline.SelectedItem=snapshots.Take(HistorySize).FirstOrDefault(s=>s.Id==prev)??snapshots[0];Timeline.ScrollIntoView(Timeline.SelectedItem);}
        }catch(Exception ex){ShowEmpty(ex.Message);}
        finally{loading=false;}
    }
    void NewerClick(object sender,RoutedEventArgs e){historyPage--;LoadHistory(true);}
    void OlderClick(object sender,RoutedEventArgs e){historyPage++;LoadHistory(true);}
    void ShowEmpty(string text)
    {
        Next.IsEnabled=Prev.IsEnabled=false;entries=[];Files.ItemsSource=null;Empty.Text=text;Count.Text="";Refresh();
        Crumb.Inlines.Clear();
        Crumb.ToolTip=null;
        if(snapshot==null||roots.Length==0)return;
        Crumb.ToolTip="备份  ›  "+string.Join("  ›  ",path);
        for(int i=0;i<=path.Count;i++){
            string name=i==0?"备份":path[i-1];
            if(i==path.Count){Crumb.Inlines.Add(new Run(name));break;}
            int depth=i;
            var link=new Hyperlink(new Run(name));
            link.Click+=(_,_)=>ReturnTo(depth);
            Crumb.Inlines.Add(link);
            Crumb.Inlines.Add(new Run("  ›  "));
        }
    }
    async void TimeChanged(object sender,SelectionChangedEventArgs e)
    {
        if(loading||Timeline.SelectedItem is not Snapshot s)return;
        int seq=++request;
        StopQuery();snapshot=s;roots=[];
        Heading.Text=s.Start.ToLocalTime().ToString("yyyy 年 M 月 d 日   HH:mm:ss.fff");
        var vss=s.UsedVss?"  ·  VSS":"";
        Details.Text=s.Partial
            ?$"部分文件未更新  ·  新增 {s.Copied:N0}  ·  复用 {s.Linked:N0}  ·  沿用历史 {s.Carried:N0}  ·  未能备份 {s.Skipped:N0}  ·  写入 {s.Written/1048576d:N2} MB{vss}"
            :$"完整备份成功  ·  新增 {s.Copied:N0}  ·  复用 {s.Linked:N0}  ·  写入 {s.Written/1048576d:N2} MB{vss}";
        ViewIssues.Visibility=s.Partial?Visibility.Visible:Visibility.Collapsed;
        ShowEmpty("正在打开…");
        try{
            var data=await Task.Run(()=>Engine.Entries(Root(app.Plan!,s.Id),Engine.Top(s)).ToArray());
            if(seq!=request)return;
            roots=data;
            loading=true;
            Sources.ItemsSource=s.Plan.Sources;
            Sources.SelectedItem=s.Plan.Sources.FirstOrDefault(x=>x.Alias==path.FirstOrDefault());
            loading=false;
            if(path.Count==0)Browse();else if(Sources.SelectedItem==null)ShowEmpty("此时刻没有该来源，请选择其他文件夹");else Browse();
        }catch(Exception ex){if(seq==request)ShowEmpty(ex.Message);}
    }
    void SourceChanged(object sender,SelectionChangedEventArgs e)
    {
        if(loading||snapshot==null||Sources.SelectedItem is not Source source)return;
        path.Clear();path.Add(source.Alias);Browse();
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
    async void ReadPage(bool debounce)
    {
        if(snapshot==null)return;
        StopQuery();
        query=new();
        var ct=query.Token;
        int seq=++request;
        var plan=app.Plan!;var selected=snapshot;var parts=path.ToArray();
        var filter=Filter.Text;
        int offset=page*PageSize;
        ShowEmpty("读取中…");

        try{
            if(debounce)await Task.Delay(250,ct);
            var data=await Task.Run(()=>{
                var list=Engine.ListFolder(plan,selected,parts,ct,filter.Length==0?offset:0);
                if(filter.Length!=0)list=list.Where(x=>x.Name.Contains(filter,StringComparison.OrdinalIgnoreCase)).Skip(offset);
                return list.Take(PageSize+1).ToArray();
            },ct);
            if(seq!=request)return;
            Next.IsEnabled=data.Length>PageSize;
            Prev.IsEnabled=page>0;
            entries=data.Take(PageSize).ToArray();
            Files.ItemsSource=entries;
            if(entries.Length>0)Files.ScrollIntoView(entries[0]);
            Empty.Text=entries.Length==0?"当前没有匹配项目":"";
            Selection();
        }catch(OperationCanceledException) when(ct.IsCancellationRequested){}
        catch(Exception ex){if(seq==request)ShowEmpty(ex.Message);}
    }
    void Selection()
    {
        Count.Text=$"第 {page+1} 页 · 本页 {Files.Items.Count} 项    已选择 {Files.SelectedItems.Count} 项";
        All.IsChecked=Files.SelectedItems.Count==0?false:Files.SelectedItems.Count==Files.Items.Count?true:null;
        Refresh();
    }
    void SelectAllClick(object sender,RoutedEventArgs e){if(All.IsChecked==true)Files.SelectAll();else Files.UnselectAll();}
    void FilterChanged(object sender,TextChangedEventArgs e){if(!loading&&roots.Length>0){page=0;ReadPage(true);}}
    void FileChanged(object sender,SelectionChangedEventArgs e)=>Selection();
    void Enter(Entry item)
    {
        path.Add(item.Name);
        if(path.Count==1){loading=true;Sources.SelectedItem=snapshot!.Plan.Sources.Single(x=>x.Alias==item.Name);loading=false;}
        Browse();
    }
    void OpenFolder(object sender,MouseButtonEventArgs e)
    {
        if(((FrameworkElement)sender).DataContext is Entry {Folder:true} entry){e.Handled=true;Enter(entry);}
    }
    void FileKey(object sender,KeyEventArgs e)
    {
        if(e.Key==Key.Back){e.Handled=true;ReturnTo(path.Count-1);}
        if(e.Key==Key.Enter&&Files.SelectedItem is Entry {Folder:true} entry)Enter(entry);
    }
    void WindowMouseDown(object sender,MouseButtonEventArgs e)
    {
        if(e.ChangedButton!=MouseButton.XButton1)return;
        e.Handled=true;
        ReturnTo(path.Count-1);
    }
    void WindowKeyDown(object sender,KeyEventArgs e)
    {
        if(e.Key==Key.F1){e.Handled=true;if(!e.IsRepeat)ShowHelp();return;}
        if(e.Key!=Key.BrowserBack&&!(e.Key==Key.System&&e.SystemKey==Key.Left&&Keyboard.Modifiers==ModifierKeys.Alt))return;
        e.Handled=true;
        if(!e.IsRepeat)ReturnTo(path.Count-1);
    }
    void UpClick(object sender,RoutedEventArgs e)=>ReturnTo(path.Count-1);
    void ReturnTo(int depth)
    {
        if(!Up.IsEnabled||depth<0||depth>=path.Count)return;
        path.RemoveRange(depth,path.Count-depth);
        if(depth==0)Sources.SelectedIndex=-1;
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
    void SettingsClick(object sender,RoutedEventArgs e)=>Edit();
    public void Edit()
    {
        if(app.Busy||OwnedWindows.Cast<Window>().Any(w=>w is not HelpWindow and not LogWindow))return;
        var dialog=new SettingsDialog(app){Owner=this};
        if(dialog.ShowDialog()==true){path.Clear();historyPage=0;LoadHistory();}
    }
    void RunClick(object sender,RoutedEventArgs e){if(app.Busy)app.Cancel();else app.Backup();}
    void PauseClick(object sender,RoutedEventArgs e)=>app.TogglePause();
    void VerifyClick(object sender,RoutedEventArgs e)
    {
        var s=snapshot!;var items=roots;var plan=app.Plan!;
        app.Execute(engine=>{engine.Export(plan,s,[],items,null);return "当前时间点完整性检查通过";});
    }
    void CopyClick(object sender,RoutedEventArgs e)
    {
        var s=snapshot!;var p=app.Plan!;var items=Files.SelectedItems.Cast<Entry>().ToArray();var parts=path.ToArray();
        CopyItems(p,s,parts,items);
    }
    void SearchKey(object sender,KeyEventArgs e)
    {
        if(e.Key==Key.Enter){e.Handled=true;SearchClick(sender,e);}
    }
    void SearchClick(object sender,RoutedEventArgs e)
    {
        if(app.Plan is not Plan p)return;
        var dialog=new SearchDialog(p,GlobalName.Text){Owner=this};
        if(dialog.ShowDialog()==true&&dialog.Selected is SearchHit hit)
            CopyItems(p,hit.Snapshot,hit.Parts,[hit.Item]);
        GlobalName.Text=dialog.Keyword.Text;
    }
    void CopyItems(Plan p,Snapshot s,string[] parts,Entry[] items)
    {
        if(app.Busy||app.Paused){MessageBox.Show(this,"请等待当前任务完成或恢复运行后再复制。");return;}
        var picker=new Microsoft.Win32.OpenFolderDialog{Title="选择独立的复制目标文件夹"};
        if(picker.ShowDialog(this)!=true)return;
        var dest=picker.FolderName;
        var choice=MessageBox.Show(this,$"从 {s.Label} 复制 {items.Length} 项到：\n{dest}\n\n遇到同名项，是否保留两份？\n选择“否”将跳过同名项。","复制到其他位置",MessageBoxButton.YesNoCancel,MessageBoxImage.Question,MessageBoxResult.No);
        if(choice==MessageBoxResult.Cancel)return;
        app.Execute(engine=>{
            var result=engine.Export(p,s,parts,items,dest,choice==MessageBoxResult.Yes);
            return $"已复制 {result.Done} 项，跳过 {result.Skipped} 项";
        },copyDestination:dest);
    }
}
