using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace TimeBackup;

partial class SearchDialog : Window
{
    const int Size=100;
    readonly Plan plan;
    int page;
    CancellationTokenSource? query;
    public SearchHit? Selected=>Results.SelectedItem as SearchHit;

    internal SearchDialog(Plan plan,string text)
    {
        this.plan=plan;
        InitializeComponent();
        Keyword.Text=text;
        Closed+=(_,_)=>query?.Cancel();
        Loaded+=(_,_)=>{Keyword.Focus();Find(0);};
    }
    void ResetSearch(object sender,RoutedEventArgs e)
    {
        if(!IsLoaded)return;
        query?.Cancel();
        Results.ItemsSource=null;
        Next.IsEnabled=Prev.IsEnabled=false;
        Status.Text="输入文件名，按回车搜索";
    }
    void FindClick(object sender,RoutedEventArgs e)=>Find(0);
    void NextClick(object sender,RoutedEventArgs e)=>Find(page+1);
    void PrevClick(object sender,RoutedEventArgs e)=>Find(page-1);
    void SelectionChanged(object sender,SelectionChangedEventArgs e)=>CopyHit.IsEnabled=Selected!=null;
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
        Status.Text="正在搜索…";
        try{
            var hits=await Task.Run(()=>Engine.SearchHistory(plan,term,exact,index*Size,Size+1,ct),ct);
            if(ct.IsCancellationRequested)return;
            page=index;
            Prev.IsEnabled=page>0;
            Next.IsEnabled=hits.Length>Size;
            Results.ItemsSource=hits.Length>Size?hits[..Size]:hits;
            if(hits.Length>0)Results.ScrollIntoView(hits[0]);
            Status.Text=hits.Length==0?"没有匹配的文件":$"第 {page+1} 页 · 本页 {Results.Items.Count} 项，已合并连续相同版本";
        }catch(Exception ex){if(!ct.IsCancellationRequested)Status.Text="搜索失败："+ex.Message;}
        finally{if(query==pending)query=null;}
    }
}
