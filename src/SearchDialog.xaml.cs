using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using static TimeBackup.L10n;

namespace TimeBackup;

partial class SearchDialog : Window
{
    const int Size=100;
    readonly Plan plan;
    int page;
    CancellationTokenSource? query;
    public bool OpenRequested {get;private set;}
    public SearchHit? Selected=>Results.SelectedItem as SearchHit;

    internal SearchDialog(Plan plan,string text)
    {
        this.plan=plan;
        InitializeComponent();
        ApplyLanguage();
        Keyword.Text=text;
        Closed+=(_,_)=>query?.Cancel();
        Loaded+=(_,_)=>{Keyword.Focus();Find(0);};
    }
    void ApplyLanguage()
    {
        Title=T("全局搜索","Search All");
        HeadingText.Text=T("所有备份文件夹 · 全部时间点","All Backup Folders · All Snapshots");
        SearchButton.Content=T("搜索","Search");
        Exact.Content=T("完整文件名匹配","Exact filename");
        Keyword.Tag=T("输入文件名关键词，按回车搜索…","Type filename keyword and press Enter…");
        CloseButton.Content=T("关闭","Close");
        OpenHit.Content=T("打开","Open");
        CopyHit.Content=T("复制到…","Copy to…");
        Prev.Content=T("上一页","Prev");
        Next.Content=T("下一页","Next");
        ColBackupTime.Header=T("最近备份时间","Latest Snapshot");
        ColFileName.Header=T("文件名","File Name");
        ColOriginalPath.Header=T("原始路径","Original Path");
        ColModified.Header=T("修改时间","Modified");
        ColSize.Header=T("大小","Size");
    }
    void ResetSearch(object sender,RoutedEventArgs e)
    {
        if(!IsLoaded)return;
        query?.Cancel();
        Results.ItemsSource=null;
        Next.IsEnabled=Prev.IsEnabled=false;
        Status.Text=T("输入文件名，按回车搜索","Enter a filename and press Enter to search");
    }
    void FindClick(object sender,RoutedEventArgs e)=>Find(0);
    void NextClick(object sender,RoutedEventArgs e)=>Find(page+1);
    void PrevClick(object sender,RoutedEventArgs e)=>Find(page-1);
    void SelectionChanged(object sender,SelectionChangedEventArgs e)=>OpenHit.IsEnabled=CopyHit.IsEnabled=Selected!=null;
    void OpenClick(object sender,RoutedEventArgs e)
    {
        if(Selected==null)return;
        OpenRequested=true;
        DialogResult=true;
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
    void Choose(object sender,RoutedEventArgs e){if(Selected!=null)DialogResult=true;}
    async void Find(int index)
    {
        ResetSearch(this,new RoutedEventArgs());
        string term=Keyword.Text.Trim();
        if(term.Length==0)return;
        using var pending=new CancellationTokenSource();
        query=pending;
        var ct=pending.Token;
        var exact=Exact.IsChecked==true;
        Status.Text=T("正在搜索…","Searching…");
        try{
            var hits=await Task.Run(()=>Engine.SearchHistory(plan,term,exact,index*Size,Size+1,ct),ct);
            if(ct.IsCancellationRequested)return;
            page=index;
            Prev.IsEnabled=page>0;
            Next.IsEnabled=hits.Length>Size;
            Results.ItemsSource=hits.Length>Size?hits[..Size]:hits;
            if(hits.Length>0)Results.ScrollIntoView(hits[0]);
            Status.Text=hits.Length==0
                ?T("没有匹配的文件","No matching files")
                :T($"第 {page+1} 页 · 本页 {Results.Items.Count} 项，已合并连续相同版本",$"Page {page+1} · {Results.Items.Count} items (consecutive identical versions merged)");
        }catch(Exception ex){if(!ct.IsCancellationRequested)Status.Text=T("搜索失败：","Search failed: ")+ex.Message;}
        finally{if(query==pending)query=null;}
    }
}
