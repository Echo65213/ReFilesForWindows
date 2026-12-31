using System;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
namespace TimeBackup;
partial class SettingsDialog : Window
{
    static readonly SolidColorBrush OkBg=Freeze(new SolidColorBrush(Color.FromRgb(236,253,245)));
    static readonly SolidColorBrush OkBorder=Freeze(new SolidColorBrush(Color.FromRgb(167,243,208)));
    static readonly SolidColorBrush OkFg=Freeze(new SolidColorBrush(Color.FromRgb(6,95,70)));
    static readonly SolidColorBrush WarnBg=Freeze(new SolidColorBrush(Color.FromRgb(255,251,235)));
    static readonly SolidColorBrush WarnBorder=Freeze(new SolidColorBrush(Color.FromRgb(253,230,138)));
    static readonly SolidColorBrush WarnFg=Freeze(new SolidColorBrush(Color.FromRgb(146,64,14)));
    static SolidColorBrush Freeze(SolidColorBrush b){b.Freeze();return b;}
    readonly Program app;
    static readonly int[] intervals=[0,15,30,60,1440];
    internal SettingsDialog(Program owner)
    {
        app=owner;
        InitializeComponent();
        var p=owner.Plan;
        Speed.ItemsSource=new[]{"智能 · 工作时 64，空闲时 160 MiB/s","轻量 · 最高 16 MiB/s","高速 · 最高 320 MiB/s，适合空闲时首备"};
        Speed.SelectedIndex=p?.Speed??0;
        Freq.ItemsSource=new[]{"仅手动","每 15 分钟","每 30 分钟","每小时","每天"};
        Hour.ItemsSource=Enumerable.Range(0,24).Select(i=>$"{i:00}:00");
        Hour.SelectedIndex=p?.Hour??20;
        Freq.SelectedIndex=Array.IndexOf(intervals,p?.Minutes??60);
        Login.IsChecked=p?.Login??false;
        UseVss.IsChecked=p?.UseVss??false;
        if(p!=null){
            Quota.Text=(p.QuotaBytes/1073741824m).ToString("0.########");
            Target.Text=p.Target;
            Excludes.Text=p.Excludes is {Length:>0}?string.Join("; ",p.Excludes):"";
            foreach(var s in p.Sources)Paths.Items.Add(s.Path);
        }
        UpdateSourceState();
        UpdateVssBanner();
    }
    void UpdateSourceState()
    {
        SourceCount.Text=$"已添加 {Paths.Items.Count} 个";
        EmptyPathsHint.Visibility=Paths.Items.Count==0?Visibility.Visible:Visibility.Collapsed;
        RemoveButton.IsEnabled=Paths.SelectedItems.Count>0;
    }
    void UpdateVssBanner()
    {
        if(UseVss.IsChecked!=true){VssAdminBanner.Visibility=Visibility.Collapsed;return;}
        VssAdminBanner.Visibility=Visibility.Visible;
        if(ShadowSet.IsElevated){
            VssAdminBanner.Background=OkBg;
            VssAdminBanner.BorderBrush=OkBorder;
            VssAdminText.Foreground=OkFg;
            VssAdminText.Text="✓ 当前已以管理员身份运行，保存后即可使用 VSS 卷影快照。";
            RestartAdminButton.Visibility=Visibility.Collapsed;
        }else{
            VssAdminBanner.Background=WarnBg;
            VssAdminBanner.BorderBrush=WarnBorder;
            VssAdminText.Foreground=WarnFg;
            VssAdminText.Text="当前未以管理员身份运行，启用 VSS 备份将会报错。";
            RestartAdminButton.Visibility=Visibility.Visible;
        }
    }
    void VssChanged(object sender,RoutedEventArgs e)=>UpdateVssBanner();
    void RestartAdminClick(object sender,RoutedEventArgs e)
    {
        if(MessageBox.Show(this,"将以管理员身份重新启动 ReFilesForWindows（如有未保存的修改请先保存）。是否继续？","以管理员身份重启",MessageBoxButton.YesNo,MessageBoxImage.Question)!=MessageBoxResult.Yes)return;
        if(!app.RestartAsAdmin())MessageBox.Show(this,"已取消管理员权限授权。","提示",MessageBoxButton.OK,MessageBoxImage.Information);
    }
    void ApplyExcludePreset(object sender,RoutedEventArgs e)
    {
        var merged=Storage.ParseExcludes(Excludes.Text+";*.tmp;*.crdownload;*.part;Thumbs.db;desktop.ini;node_modules/;.git/");
        Excludes.Text=string.Join("; ",merged);
    }
    void FrequencyChanged(object sender,SelectionChangedEventArgs e)=>Hour.Visibility=Freq.SelectedIndex==4?Visibility.Visible:Visibility.Collapsed;
    void PathsSelectionChanged(object sender,SelectionChangedEventArgs e)=>RemoveButton.IsEnabled=Paths.SelectedItems.Count>0;
    void PathsKey(object sender,KeyEventArgs e)
    {
        if(e.Key==Key.Delete&&Paths.SelectedItems.Count>0){e.Handled=true;RemoveSelected();}
    }
    void Add(object sender,RoutedEventArgs e)
    {
        var dialog=new OpenFolderDialog{Multiselect=true,Title="选择一个或多个来源"};
        if(dialog.ShowDialog(this)!=true)return;
        foreach(var path in dialog.FolderNames){
            if(!Paths.Items.Cast<string>().Any(x=>string.Equals(x,path,StringComparison.OrdinalIgnoreCase)))
                Paths.Items.Add(path);
        }
        UpdateSourceState();
    }
    void Remove(object sender,RoutedEventArgs e)=>RemoveSelected();
    void RemoveSelected()
    {
        var selected=Paths.SelectedItems.Cast<string>().ToArray();
        foreach(var item in selected)Paths.Items.Remove(item);
        UpdateSourceState();
    }
    void Pick(object sender,RoutedEventArgs e)
    {
        var dialog=new OpenFolderDialog{Title="选择专用空目录，或已有的 ReFilesForWindows 目录"};
        if(dialog.ShowDialog(this)==true)Target.Text=dialog.FolderName;
    }
    void OpenProject(object sender,System.Windows.Navigation.RequestNavigateEventArgs e)
    {
        e.Handled=true;
        try{
            Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri){UseShellExecute=true});
        }catch(System.ComponentModel.Win32Exception){
            MessageBox.Show(this,$"无法打开默认浏览器，请手动访问：\n{e.Uri}","GitHub 项目主页",MessageBoxButton.OK,MessageBoxImage.Warning);
        }
    }
    void SaveClick(object sender,RoutedEventArgs e)
    {
        try{
            if(app.Busy)throw new InvalidOperationException("请等待任务结束后再保存设置");
            if(app.Plan!=null&&Target.Text!=app.Plan.Target&&MessageBox.Show(this,"切换备份位置？旧快照保留在原位置，不会迁移。","确认",MessageBoxButton.YesNo)!=MessageBoxResult.Yes)return;
            if(!decimal.TryParse(Quota.Text,System.Globalization.NumberStyles.AllowDecimalPoint,System.Globalization.CultureInfo.CurrentCulture,out var gib)||gib<0||gib>8388608||gib is >0 and <0.001m)
                throw new InvalidOperationException("请输入 0 或 0.001 至 8388608 之间的 GiB 数值");
            long quota=(long)(gib*1073741824m);
            if(quota>0&&(quota!=app.Plan?.QuotaBytes||Target.Text!=app.Plan?.Target)&&
                MessageBox.Show(this,$"上限为 {gib} GiB。下次备份成功后，超限时将永久删除最早的时间点和不再使用的文件。是否启用？","确认自动清理",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
            var excludes=Storage.ParseExcludes(Excludes.Text);
            var p=Storage.Configure(Target.Text.Trim(),Paths.Items.Cast<string>(),intervals[Freq.SelectedIndex],Hour.SelectedIndex,Login.IsChecked==true) with {
                Speed=Speed.SelectedIndex,
                QuotaBytes=quota,
                UseVss=UseVss.IsChecked==true,
                Excludes=excludes.Length==0?null:excludes
            };
            if(app.Plan!=null&&string.Equals(app.Plan.Target,p.Target,StringComparison.OrdinalIgnoreCase)){
                var removed=app.Plan.Sources.Where(old=>!p.Sources.Any(cur=>cur.Identity==old.Identity||string.Equals(cur.Path,old.Path,StringComparison.OrdinalIgnoreCase))).ToArray();
                if(removed.Length>0){
                    var names=string.Join("\n",removed.Select(x=>$"• {x.Alias}（{x.Path}）"));
                    var tip=$"以下文件夹将停止后续备份：\n{names}\n\n此前时间点中已保存的历史备份仍会保留，可随时按时间轴或全局搜索取回；下次备份后的新时间点将不再包含这些目录。\n\n确认保存设置吗？";
                    if(MessageBox.Show(this,tip,"确认移出备份来源",MessageBoxButton.YesNo,MessageBoxImage.Information,MessageBoxResult.Yes)!=MessageBoxResult.Yes)return;
                }
            }
            app.Apply(p);
            DialogResult=true;
        }catch(Exception ex){MessageBox.Show(this,ex.Message,"无法保存设置");}
    }
}
