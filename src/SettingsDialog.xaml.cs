using System;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using static TimeBackup.L10n;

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
    static readonly string[] langCodes=[L10n.Auto,L10n.Chinese,L10n.English];
    bool syncingLang;

    internal SettingsDialog(Program owner)
    {
        app=owner;
        InitializeComponent();
        var p=owner.Plan;
        Hour.ItemsSource=Enumerable.Range(0,24).Select(i=>$"{i:00}:00");
        Hour.SelectedIndex=p?.Hour??20;
        Login.IsChecked=p?.Login??false;
        UseVss.IsChecked=p?.UseVss??false;
        if(p!=null){
            Quota.Text=(p.QuotaBytes/1073741824m).ToString("0.########");
            Target.Text=p.Target;
            Excludes.Text=p.Excludes!=null?string.Join("; ",p.Excludes):string.Join("; ",Storage.DefaultExcludes);
            foreach(var s in p.Sources)Paths.Items.Add(s.Path);
        }else{
            Excludes.Text=string.Join("; ",Storage.DefaultExcludes);
        }
        ApplyLanguage(p?.Speed??0,Array.IndexOf(intervals,p?.Minutes??60));
        UpdateSourceState();
        UpdateVssBanner();
    }

    void ApplyLanguage(int? speedIndex=null,int? freqIndex=null)
    {
        syncingLang=true;
        try{
            int curSpeed=speedIndex??(Speed.SelectedIndex>=0?Speed.SelectedIndex:0);
            int curFreq=freqIndex??(Freq.SelectedIndex>=0?Freq.SelectedIndex:3);
            Title=T("备份设置","Backup Settings");
            ProjectLinkText.Text=T("GitHub 项目主页 ↗","GitHub Project Page ↗");
            CancelButton.Content=T("取消","Cancel");
            SaveButton.Content=T("保存设置","Save Settings");
            SourcesHeading.Text=T("备份来源","Source Folders");
            AddButton.Content=T("＋ 添加文件夹","＋ Add Folders");
            RemoveButton.Content=T("移除选中项","Remove Selected");
            EmptyPathsHint.Text=T(
                "点击下方「＋ 添加文件夹」\n选择要保护的本地 NTFS 目录\n支持同时添加多个文件夹",
                "Click \"＋ Add Folders\" below\nto select local NTFS folders to protect.\nMultiple folders are supported.");
            PlanHeading.Text=T("备份位置与计划","Destination & Schedule");
            TargetLabel.Text=T("统一备份位置（专用 NTFS 文件夹）","Backup Location (Dedicated NTFS Folder)");
            BrowseButton.Content=T("浏览…","Browse…");
            Target.Tag=T("选择专用 NTFS 空目录或已有备份目录","Select an empty NTFS folder or an existing repository");
            FreqLabel.Text=T("备份频率","Frequency");
            SpeedLabel.Text=T("性能模式","Performance");
            QuotaLabel.Text=T("空间上限","Storage Cap");
            QuotaHint.Text=T("GiB · 0 不限，支持小数","GiB · 0 = unlimited, decimals OK");
            ExcludesLabel.Text=T("排除规则","Exclusions");
            ExcludePresetButton.Content=T("补全默认","Add Defaults");
            ExcludePresetButton.ToolTip=T("补全默认排除规则（临时下载、办公锁文件、常见语言编译与缓存、影音渲染缓存），不删除自定义项","Merge built-in exclusion rules (temp downloads, Office/CAD locks, dev build caches, media render caches) without removing custom rules");
            Excludes.Tag=T("已默认预填常见临时文件与缓存规则；分号分隔，目录仅匹配可在末尾加 /","Pre-filled with common temp/cache rules; semicolon-separated, add trailing / for folders only");
            Excludes.ToolTip=T("按文件或文件夹名通配符排除，目录仅匹配可在末尾加 /；清空保存即可不排除任何文件","Wildcards by file or folder name; add trailing / for folders only. Clear and save to exclude nothing.");
            LanguageLabel.Text=T("界面语言","Language");
            LanguageHint.Text=T("切换立即生效","Applies immediately");
            Login.Content=T("开机自动启动","Start automatically at Windows sign-in");
            UseVss.Content=T("启用 Windows 卷影快照（VSS）","Enable Windows Volume Shadow Copy (VSS)");
            VssDescription.Text=T(
                "支持备份正在使用的文件，需要以管理员身份运行。默认关闭；权限不足或快照失败时会报错并停止本轮。",
                "Back up files currently in use (requires Administrator). Off by default; fails the run if privileges are missing or VSS creation fails.");
            RestartAdminButton.Content=T("以管理员重启","Restart as Admin");
            QuotaNotice.Text=T(
                "设置上限后，空间不足会从最早的备份开始永久清理；若连一份完整快照也放不下，则停止备份并保留历史。临时写入需额外磁盘空间。",
                "When a quota is set, the oldest snapshots are permanently pruned once exceeded. If even one full snapshot cannot fit, the backup stops and keeps existing history. Temporary staging requires extra free disk space.");

            Speed.ItemsSource=IsEnglish
                ?new[]{"Smart · 64 MiB/s active, 160 MiB/s idle","Light · up to 16 MiB/s","Fast · up to 320 MiB/s (best for initial backup)"}
                :new[]{"智能 · 工作时 64，空闲时 160 MiB/s","轻量 · 最高 16 MiB/s","高速 · 最高 320 MiB/s，适合空闲时首备"};
            Speed.SelectedIndex=Math.Clamp(curSpeed,0,2);

            Freq.ItemsSource=IsEnglish
                ?new[]{"Manual only","Every 15 min","Every 30 min","Hourly","Daily"}
                :new[]{"仅手动","每 15 分钟","每 30 分钟","每小时","每天"};
            Freq.SelectedIndex=curFreq>=0&&curFreq<intervals.Length?curFreq:3;

            LanguageBox.ItemsSource=new[]{T("跟随系统 (Auto)","Auto (System)"),"简体中文","English"};
            int langIdx=Array.IndexOf(langCodes,L10n.Preference);
            LanguageBox.SelectedIndex=langIdx>=0?langIdx:0;

            Hour.Visibility=Freq.SelectedIndex==4?Visibility.Visible:Visibility.Collapsed;
            UpdateSourceState();
            UpdateVssBanner();
        }finally{
            syncingLang=false;
        }
    }

    void LanguageSelectionChanged(object sender,SelectionChangedEventArgs e)
    {
        if(syncingLang||LanguageBox.SelectedIndex<0||LanguageBox.SelectedIndex>=langCodes.Length)return;
        L10n.SetLanguage(langCodes[LanguageBox.SelectedIndex],persist:true);
        ApplyLanguage();
    }

    void UpdateSourceState()
    {
        SourceCount.Text=T($"已添加 {Paths.Items.Count} 个",$"{Paths.Items.Count} added");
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
            VssAdminText.Text=T("✓ 当前已以管理员身份运行，保存后即可使用 VSS 卷影快照。","✓ Running as Administrator. Save settings to enable VSS shadow copies.");
            RestartAdminButton.Visibility=Visibility.Collapsed;
        }else{
            VssAdminBanner.Background=WarnBg;
            VssAdminBanner.BorderBrush=WarnBorder;
            VssAdminText.Foreground=WarnFg;
            VssAdminText.Text=T("当前未以管理员身份运行，启用 VSS 备份将会报错。","Not running as Administrator. VSS backups will fail until restarted elevated.");
            RestartAdminButton.Visibility=Visibility.Visible;
        }
    }
    void VssChanged(object sender,RoutedEventArgs e)=>UpdateVssBanner();
    void RestartAdminClick(object sender,RoutedEventArgs e)
    {
        if(MessageBox.Show(this,
            T("将以管理员身份重新启动 ReFilesForWindows（如有未保存的修改请先保存）。是否继续？","Restart ReFilesForWindows as Administrator? (Save any changes first.) Continue?"),
            T("以管理员身份重启","Restart as Administrator"),MessageBoxButton.YesNo,MessageBoxImage.Question)!=MessageBoxResult.Yes)return;
        if(!app.RestartAsAdmin())
            MessageBox.Show(this,T("已取消管理员权限授权。","Administrator elevation was cancelled."),T("提示","Notice"),MessageBoxButton.OK,MessageBoxImage.Information);
    }
    void ApplyExcludePreset(object sender,RoutedEventArgs e)
    {
        var merged=Storage.ParseExcludes(Excludes.Text+";"+string.Join(";",Storage.DefaultExcludes));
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
        var dialog=new OpenFolderDialog{Multiselect=true,Title=T("选择一个或多个来源","Select one or more source folders")};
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
        var dialog=new OpenFolderDialog{Title=T("选择专用空目录，或已有的 ReFilesForWindows 目录","Select an empty NTFS folder or an existing ReFilesForWindows repository")};
        if(dialog.ShowDialog(this)==true)Target.Text=dialog.FolderName;
    }
    void OpenProject(object sender,System.Windows.Navigation.RequestNavigateEventArgs e)
    {
        e.Handled=true;
        try{
            Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri){UseShellExecute=true});
        }catch(System.ComponentModel.Win32Exception){
            MessageBox.Show(this,
                T($"无法打开默认浏览器，请手动访问：\n{e.Uri}",$"Unable to open the default browser. Please visit manually:\n{e.Uri}"),
                T("GitHub 项目主页","GitHub Project Page"),MessageBoxButton.OK,MessageBoxImage.Warning);
        }
    }
    void SaveClick(object sender,RoutedEventArgs e)
    {
        try{
            if(app.Busy)throw new InvalidOperationException(T("请等待任务结束后再保存设置","Wait for the current task to finish before saving settings"));
            if(app.Plan!=null&&Target.Text!=app.Plan.Target&&
                MessageBox.Show(this,
                    T("切换备份位置？旧快照保留在原位置，不会迁移。","Switch backup location? Existing snapshots remain in the old location and will not be moved."),
                    T("确认","Confirm"),MessageBoxButton.YesNo)!=MessageBoxResult.Yes)return;
            if(!decimal.TryParse(Quota.Text,System.Globalization.NumberStyles.AllowDecimalPoint,System.Globalization.CultureInfo.CurrentCulture,out var gib)||gib<0||gib>8388608||gib is >0 and <0.001m)
                throw new InvalidOperationException(T("请输入 0 或 0.001 至 8388608 之间的 GiB 数值","Enter 0 or a GiB value between 0.001 and 8388608"));
            long quota=(long)(gib*1073741824m);
            if(quota>0&&(quota!=app.Plan?.QuotaBytes||Target.Text!=app.Plan?.Target)&&
                MessageBox.Show(this,
                    T($"上限为 {gib} GiB。下次备份成功后，超限时将永久删除最早的时间点和不再使用的文件。是否启用？",
                      $"Quota set to {gib} GiB. Once exceeded on future backups, the oldest snapshots and unreferenced files will be permanently deleted. Enable this quota?"),
                    T("确认自动清理","Confirm Auto-Pruning"),MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
            var excludes=Storage.ParseExcludes(Excludes.Text);
            var p=Storage.Configure(Target.Text.Trim(),Paths.Items.Cast<string>(),intervals[Freq.SelectedIndex],Hour.SelectedIndex,Login.IsChecked==true) with {
                Speed=Speed.SelectedIndex,
                QuotaBytes=quota,
                UseVss=UseVss.IsChecked==true,
                Excludes=excludes
            };
            if(app.Plan!=null&&string.Equals(app.Plan.Target,p.Target,StringComparison.OrdinalIgnoreCase)){
                var removed=app.Plan.Sources.Where(old=>!p.Sources.Any(cur=>cur.Identity==old.Identity||string.Equals(cur.Path,old.Path,StringComparison.OrdinalIgnoreCase))).ToArray();
                if(removed.Length>0){
                    var names=string.Join("\n",removed.Select(x=>T($"• {x.Alias}（{x.Path}）",$"• {x.Alias} ({x.Path})")));
                    var tip=T(
                        $"以下文件夹将停止后续备份：\n{names}\n\n此前时间点中已保存的历史备份仍会保留，可随时按时间轴或全局搜索取回；下次备份后的新时间点将不再包含这些目录。\n\n确认保存设置吗？",
                        $"The following folders will no longer be backed up:\n{names}\n\nExisting backups in earlier snapshots remain available via Timeline or Search All; future snapshots will omit these folders.\n\nSave these changes?");
                    if(MessageBox.Show(this,tip,T("确认移出备份来源","Confirm Removing Sources"),MessageBoxButton.YesNo,MessageBoxImage.Information,MessageBoxResult.Yes)!=MessageBoxResult.Yes)return;
                }
            }
            app.Apply(p);
            DialogResult=true;
        }catch(Exception ex){MessageBox.Show(this,ex.Message,T("无法保存设置","Cannot Save Settings"));}
    }
}
