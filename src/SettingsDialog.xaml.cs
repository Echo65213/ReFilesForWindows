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
    readonly Program app;
    static readonly string appVersion=typeof(SettingsDialog).Assembly.GetName().Version!.ToString(3);
    static readonly int[] intervals=[0,15,30,60,1440];
    static readonly string[] langCodes=[L10n.Auto,L10n.Chinese,L10n.English];
    string[] currentExcludes;
    string[] currentExcludedFolders;
    bool syncingLang,openingRestore;
    public string? MigrationTarget {get;private set;}
    public bool RestoredFromDrive {get;private set;}

    internal SettingsDialog(Program owner)
    {
        app=owner;
        InitializeComponent();
        ThemeManager.Attach(this);
        var p=owner.Plan;
        Hour.ItemsSource=Enumerable.Range(0,24).Select(i=>$"{i:00}:00");
        Hour.SelectedIndex=p?.Hour??20;
        Login.IsChecked=p?.Login??false;
        bool useVss=p?.UseVss??false;
        SkipInUse.IsChecked=!useVss;
        UseVss.IsChecked=useVss;
        if(p!=null){
            Quota.Text=(p.QuotaBytes/1073741824m).ToString("0.########");
            Target.Text=p.Target;
            currentExcludes=p.Excludes!=null?p.Excludes.ToArray():Storage.DefaultExcludes.ToArray();
            currentExcludedFolders=Storage.NormalizeExcludedFolders(p.ExcludedFolders);
            foreach(var s in p.Sources)Paths.Items.Add(s.Path);
            bool restoreOnly=p.Sources.Length==0;
            Target.IsReadOnly=!restoreOnly;
            BrowseButton.Visibility=restoreOnly?Visibility.Visible:Visibility.Collapsed;
            MigrateButton.Visibility=restoreOnly?Visibility.Collapsed:Visibility.Visible;
            RestoreButton.Visibility=restoreOnly?Visibility.Visible:Visibility.Collapsed;
        }else{
            currentExcludes=Storage.DefaultExcludes.ToArray();
            currentExcludedFolders=[];
            BrowseButton.Visibility=Visibility.Visible;
            MigrateButton.Visibility=Visibility.Collapsed;
            RestoreButton.Visibility=Visibility.Visible;
        }
        ApplyLanguage(p?.Speed??0,Array.IndexOf(intervals,p?.Minutes??60));
        UpdateSourceState();
        UpdateVssBanner();
        SyncThemeButtons();
        Loaded+=(_,_)=>ThemeManager.ThemeChanged+=SyncThemeButtons;
        Closed+=(_,_)=>ThemeManager.ThemeChanged-=SyncThemeButtons;
    }

    void ApplyLanguage(int? speedIndex=null,int? freqIndex=null)
    {
        syncingLang=true;
        try{
            int curSpeed=speedIndex??(Speed.SelectedIndex>=0?Speed.SelectedIndex:0);
            int curFreq=freqIndex??(Freq.SelectedIndex>=0?Freq.SelectedIndex:3);
            Title=T("备份设置","Backup Settings");
            VersionText.Text=T($"版本 {appVersion}",$"Version {appVersion}");
            ProjectLinkText.Text=T("GitHub 项目主页 ↗","GitHub Project Page ↗");
            RestoreButton.Content=T("从备份盘恢复…","Restore from Backup Drive…");
            RestoreButton.ToolTip=T("直接打开已有备份盘浏览和取回历史文件（无需添加备份来源）","Open an existing backup drive to browse and recover files without adding source folders");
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
            MigrateButton.Content=T("迁移到…","Migrate…");
            MigrateButton.ToolTip=T("将当前备份仓库中的全部历史快照和索引完整迁移到新磁盘的新目录（原目录安全保留）","Migrate all historical snapshots and SQLite index to a new empty NTFS folder on another drive (original repository retained)");
            Target.Tag=T("选择专用 NTFS 空目录或已有备份目录","Select an empty NTFS folder or an existing repository");
            FreqLabel.Text=T("备份频率","Frequency");
            SpeedLabel.Text=T("性能模式","Performance");
            QuotaLabel.Text=T("空间上限","Storage Cap");
            QuotaHint.Text=T("GiB · 0 不限，支持小数","GiB · 0 = unlimited, decimals OK");
            ExcludesLabel.Text=T("文件名（通配符）","File Wildcards");
            EditExcludesButton.Content=T("编辑…","Edit…");
            EditExcludesButton.ToolTip=T("按前后缀、包含或路径通配符跳过文件（如 *.tmp、table1.*、~$*、/mydb/table1.*）","Manage prefix, suffix, contains & path file wildcards (e.g. *.tmp, table1.*, ~$*, /mydb/table1.*)");
            DirNameExcludesLabel.Text=T("文件夹（全局）","Global Folders");
            EditDirNameExcludesButton.Content=T("编辑…","Edit…");
            EditDirNameExcludesButton.ToolTip=T("按 /目录名/、/*Cache*/ 或 /a/b/ 格式全局跳过匹配文件夹（/a/b/ 不影响 /c/b/）","Manage /name/, /*Cache*/, or nested /a/b/ global folder rules (/a/b/ won't skip /c/b/)");
            ExcludedFoldersLabel.Text=T("指定路径","Specific Paths");
            EditExcludedFoldersButton.Content=T("选择…","Select…");
            EditExcludedFoldersButton.ToolTip=T("打开资源管理器选择要精准排除的具体绝对路径文件夹，不误伤其他同名目录","Pick exact folder paths in File Explorer to exclude without affecting same-named folders elsewhere");
            UpdateExcludesSummary();
            LanguageLabel.Text=T("界面语言","Language");
            LanguageHint.Text=T("切换立即生效","Applies immediately");
            ThemeLabel.Text=T("外观主题","Theme");
            ThemeAutoBtn.ToolTip=T("跟随系统主题","Follow Windows theme");
            ThemeLightBtn.ToolTip=T("浅色模式","Light mode");
            ThemeDarkBtn.ToolTip=T("深色模式","Dark mode");
            SyncThemeButtons();
            Login.Content=T("开机自动启动","Start automatically at Windows sign-in");
            InUseLabel.Text=T("占用文件","In-use files");
            SkipInUse.Content=T("跳过被占用文件","Skip in-use files");
            UseVss.Content=T("启用卷影快照（VSS）","Enable VSS");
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

    void SyncThemeButtons()
    {
        ThemeAutoBtn.IsChecked=ThemeManager.Preference==ThemeManager.Auto;
        ThemeLightBtn.IsChecked=ThemeManager.Preference==ThemeManager.Light;
        ThemeDarkBtn.IsChecked=ThemeManager.Preference==ThemeManager.Dark;
        ThemeModeText.Text=ThemeManager.Preference switch{
            ThemeManager.Light=>T("浅色模式","Light"),
            ThemeManager.Dark=>T("深色模式","Dark"),
            _=>ThemeManager.IsDark?T("跟随系统（深色）","System (Dark)"):T("跟随系统（浅色）","System (Light)")
        };
    }

    void ThemeOptionClick(object sender,RoutedEventArgs e)
    {
        string mode=sender==ThemeLightBtn?ThemeManager.Light:sender==ThemeDarkBtn?ThemeManager.Dark:ThemeManager.Auto;
        ThemeManager.SetTheme(mode,persist:true);
        SyncThemeButtons();
    }

    void UpdateSourceState()
    {
        SourceCount.Text=T($"已添加 {Paths.Items.Count} 个",$"{Paths.Items.Count} added");
        EmptyPathsHint.Visibility=Paths.Items.Count==0?Visibility.Visible:Visibility.Collapsed;
        RemoveButton.IsEnabled=Paths.SelectedItems.Count>0;
    }
    void UpdateVssBanner()
    {
        if(UseVss.IsChecked!=true){
            VssDescription.Text=T(
                "默认选项，无需管理员权限。遇到被其他程序独占占用的文件时，短暂重试后沿用旧版本或跳过并记入异常日志。",
                "Default, no administrator privileges needed. Exclusively locked files are retried briefly, then carried forward from history or skipped and logged.");
            VssAdminBanner.Visibility=Visibility.Collapsed;
            return;
        }
        VssDescription.Text=T(
            "通过 Windows 卷影快照备份已落盘的占用文件，需要以管理员身份运行；权限不足或快照失败时会报错并停止本轮。",
            "Back up on-disk in-use files via Windows Volume Shadow Copy (requires Administrator); fails the run if privileges are missing or VSS creation fails.");
        VssAdminBanner.Visibility=Visibility.Visible;
        if(ShadowSet.IsElevated){
            VssAdminBanner.SetResourceReference(Border.BackgroundProperty,"ToastBg");
            VssAdminBanner.SetResourceReference(Border.BorderBrushProperty,"ToastBorder");
            VssAdminText.SetResourceReference(TextBlock.ForegroundProperty,"ToastFg");
            VssAdminText.Text=T(
                "✓ 当前已以管理员身份运行，保存后即可使用 VSS 卷影快照（同时勾选开机自启时将自动配置免 UAC 高权限登录任务）。",
                "✓ Running as Administrator. Save settings to enable VSS (enabling auto-start also registers an elevated logon task without future UAC prompts).");
            RestartAdminButton.Visibility=Visibility.Collapsed;
        }else{
            VssAdminBanner.SetResourceReference(Border.BackgroundProperty,"WarnBg");
            VssAdminBanner.SetResourceReference(Border.BorderBrushProperty,"WarnBorder");
            VssAdminText.SetResourceReference(TextBlock.ForegroundProperty,"WarnFg");
            VssAdminText.Text=T("当前未以管理员身份运行，启用 VSS 需要以管理员身份重启。","Not running as Administrator. Restart elevated to use VSS.");
            RestartAdminButton.Visibility=Visibility.Visible;
        }
    }
    void VssChanged(object sender,RoutedEventArgs e)=>UpdateVssBanner();
    void RestartAdminClick(object sender,RoutedEventArgs e)
    {
        bool canEnableNow=app.Plan!=null&&!app.IsRestoreOnly;
        string prompt=canEnableNow
            ?T("将以管理员身份重新启动 ReFilesForWindows 并启用卷影快照（VSS）（其他未保存修改请先点「保存设置」）。是否继续？",
               "Restart ReFilesForWindows as Administrator and enable VSS? (Save any other changes first.) Continue?")
            :T("将以管理员身份重新启动 ReFilesForWindows，重启后请在「设置」中完成配置并保存。是否继续？",
               "Restart ReFilesForWindows as Administrator? Finish configuring and save in Settings after restart. Continue?");
        if(MessageBox.Show(this,prompt,T("以管理员身份重启","Restart as Administrator"),MessageBoxButton.YesNo,MessageBoxImage.Question)!=MessageBoxResult.Yes)return;
        if(!app.RestartAsAdmin(enableVss:canEnableNow&&!app.Plan!.UseVss))
            MessageBox.Show(this,T("已取消管理员权限授权。","Administrator elevation was cancelled."),T("提示","Notice"),MessageBoxButton.OK,MessageBoxImage.Information);
    }
    void UpdateExcludesSummary()
    {
        var fileRules=currentExcludes.Where(x=>!string.IsNullOrWhiteSpace(x)&&!Storage.IsDirNameExclude(x)).ToArray();
        var dirRules=currentExcludes.Where(Storage.IsDirNameExclude)
            .Select(Storage.NormalizeDirNameExclude)
            .Where(x=>!string.IsNullOrEmpty(x))
            .Select(x=>x!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if(fileRules.Length==0){
            ExcludesSummary.Text=T("未设置文件名（通配符）规则","No file wildcard rules");
            ExcludesSummary.ToolTip=null;
        }else{
            var preview=string.Join("; ",fileRules.Take(4));
            if(fileRules.Length>4)preview+=" …";
            ExcludesSummary.Text=T($"已启用 {fileRules.Length} 条：{preview}",$"{fileRules.Length} active: {preview}");
            ExcludesSummary.ToolTip=string.Join(Environment.NewLine,fileRules);
        }
        if(dirRules.Length==0){
            DirNameExcludesSummary.Text=T("未设置文件夹（全局）规则","No global folder rules");
            DirNameExcludesSummary.ToolTip=null;
        }else{
            var preview=string.Join("; ",dirRules.Take(4));
            if(dirRules.Length>4)preview+=" …";
            DirNameExcludesSummary.Text=T($"已启用 {dirRules.Length} 个：{preview}",$"{dirRules.Length} active: {preview}");
            DirNameExcludesSummary.ToolTip=string.Join(Environment.NewLine,dirRules);
        }
        if(currentExcludedFolders.Length==0){
            ExcludedFoldersSummary.Text=T("未设置指定路径","No specific paths excluded");
            ExcludedFoldersSummary.ToolTip=null;
        }else{
            var preview=currentExcludedFolders.Length==1
                ?currentExcludedFolders[0]
                :string.Join("; ",currentExcludedFolders.Take(2))+(currentExcludedFolders.Length>2?" …":"");
            ExcludedFoldersSummary.Text=T($"已排除 {currentExcludedFolders.Length} 个：{preview}",$"{currentExcludedFolders.Length} excluded: {preview}");
            ExcludedFoldersSummary.ToolTip=string.Join(Environment.NewLine,currentExcludedFolders);
        }
    }
    void OpenExcludesEditor(int initialTab)
    {
        var editor=new ExcludesDialog(currentExcludes,currentExcludedFolders,Paths.Items.Cast<string>(),initialTab){Owner=this};
        if(editor.ShowDialog()==true){
            currentExcludes=editor.ResultRules;
            currentExcludedFolders=editor.ResultFolders;
            UpdateExcludesSummary();
        }
    }
    void EditExcludesClick(object sender,RoutedEventArgs e)=>OpenExcludesEditor(0);
    void EditDirNameExcludesClick(object sender,RoutedEventArgs e)=>OpenExcludesEditor(1);
    void EditExcludedFoldersClick(object sender,RoutedEventArgs e)=>OpenExcludesEditor(2);
    void MigrateClick(object sender,RoutedEventArgs e)
    {
        if(app.Plan is not Plan plan)return;
        if(app.Busy){
            MessageBox.Show(this,T("请等待当前任务结束后再迁移备份仓库。","Please wait for the current task to finish before migrating."),T("任务正在进行中","Task in Progress"),MessageBoxButton.OK,MessageBoxImage.Information);
            return;
        }
        if(app.Paused){
            MessageBox.Show(this,T("当前已暂停任务，请先点击主窗口「继续」后再迁移。","Tasks are paused. Click Resume in the main window before migrating."),T("任务已暂停","Paused"),MessageBoxButton.OK,MessageBoxImage.Information);
            return;
        }
        var dialog=new OpenFolderDialog{Title=T("选择新的专用 NTFS 空文件夹作为迁移目标","Select a new empty NTFS folder as migration destination")};
        if(dialog.ShowDialog(this)!=true)return;
        var dest=dialog.FolderName;
        if(!System.IO.Directory.Exists(plan.Target)){
            var fallback=MessageBox.Show(this,
                T($"原备份位置（{plan.Target}）当前无法访问，无法迁移旧数据。\n\n是否直接将备份位置切换到新目录（{dest}）？点击「是」后请点「保存设置」生效。",
                  $"The current backup folder ({plan.Target}) is unavailable, so existing data cannot be migrated.\n\nSwitch the backup location directly to ({dest}) instead? Click Save Settings afterwards to apply."),
                T("原备份位置不可访问","Original Folder Unavailable"),MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No);
            if(fallback==MessageBoxResult.Yes)Target.Text=dest;
            return;
        }
        var confirm=MessageBox.Show(this,
            T($"即将把当前备份仓库的全部历史快照和索引完整迁移到：\n{dest}\n\n• 迁移期间可随时取消，保留原仓库（{plan.Target}）。\n• 迁移完成后将自动切换到新备份位置；确认无误后你可手动删除原目录以释放空间。\n\n是否立即开始迁移？",
              $"All historical snapshots and the SQLite index will be migrated to:\n{dest}\n\n• You can cancel anytime; the original folder ({plan.Target}) will be retained.\n• Settings will automatically switch to the new folder once complete. You may manually delete the old folder afterwards to free disk space.\n\nStart migration now?"),
            T("确认迁移备份仓库","Confirm Repository Migration"),MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.Yes);
        if(confirm!=MessageBoxResult.Yes)return;
        MigrationTarget=dest;
        DialogResult=true;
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
    async void RestoreFromDriveClick(object sender,RoutedEventArgs e)
    {
        if(app.Busy||openingRestore)return;
        var dialog=new OpenFolderDialog{Title=T("选择已有的 ReFilesForWindows 备份文件夹","Select an existing ReFilesForWindows backup folder")};
        var currentTarget=Target.Text.Trim();
        if(!string.IsNullOrEmpty(currentTarget)&&System.IO.Directory.Exists(currentTarget))
            dialog.InitialDirectory=currentTarget;
        if(dialog.ShowDialog(this)!=true)return;
        var folder=dialog.FolderName;
        openingRestore=true;
        RestoreButton.IsEnabled=SaveButton.IsEnabled=false;
        try{
            var plan=await System.Threading.Tasks.Task.Run(()=>Storage.OpenExisting(folder));
            if(!IsLoaded)return;
            app.Apply(plan);
            RestoredFromDrive=true;
            DialogResult=true;
        }catch(Exception ex){
            if(IsLoaded)MessageBox.Show(this,ex.Message,T("无法打开备份盘","Cannot Open Backup Drive"),MessageBoxButton.OK,MessageBoxImage.Warning);
        }finally{
            openingRestore=false;
            if(IsLoaded)RestoreButton.IsEnabled=SaveButton.IsEnabled=true;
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
            var quotaRaw=Quota.Text.Trim();
            if(!(decimal.TryParse(quotaRaw,System.Globalization.NumberStyles.AllowDecimalPoint,System.Globalization.CultureInfo.CurrentCulture,out var gib)||
                 decimal.TryParse(quotaRaw,System.Globalization.NumberStyles.AllowDecimalPoint,System.Globalization.CultureInfo.InvariantCulture,out gib))||
               gib<0||gib>8388608||gib is >0 and <0.001m)
                throw new InvalidOperationException(T("请输入 0 或 0.001 至 8388608 之间的 GiB 数值","Enter 0 or a GiB value between 0.001 and 8388608"));
            long quota=(long)(gib*1073741824m);
            if(quota>0&&(quota!=app.Plan?.QuotaBytes||Target.Text!=app.Plan?.Target)&&
                MessageBox.Show(this,
                    T($"上限为 {gib} GiB。下次备份成功后，超限时将永久删除最早的时间点和不再使用的文件。是否启用？",
                      $"Quota set to {gib} GiB. Once exceeded on future backups, the oldest snapshots and unreferenced files will be permanently deleted. Enable this quota?"),
                    T("确认自动清理","Confirm Auto-Pruning"),MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
            var excludes=currentExcludes;
            if(excludes.FirstOrDefault(Storage.IsUniversalExclude) is string unsafeRule)
                throw new InvalidOperationException(T("请先移除可能排除全部内容的规则：","Remove the rule that could exclude all content: ")+unsafeRule);
            var excludedFolders=Storage.NormalizeExcludedFolders(currentExcludedFolders);
            var p=Storage.Configure(Target.Text.Trim(),Paths.Items.Cast<string>(),intervals[Freq.SelectedIndex],Hour.SelectedIndex,Login.IsChecked==true) with {
                Speed=Speed.SelectedIndex,
                QuotaBytes=quota,
                UseVss=UseVss.IsChecked==true,
                Excludes=excludes,
                ExcludedFolders=excludedFolders
            };
            if(app.Plan!=null&&string.Equals(app.Plan.Target,p.Target,StringComparison.OrdinalIgnoreCase)){
                var removed=app.Plan.Sources.Where(old=>!p.Sources.Any(cur=>Storage.SameSource(cur,old))).ToArray();
                if(removed.Length>0){
                    var names=string.Join("\n",removed.Select(x=>T($"• {x.Alias}（{x.Path}）",$"• {x.Alias} ({x.Path})")));
                    var tip=T(
                        $"以下文件夹将停止后续备份：\n{names}\n\n此前时间点中已保存的历史备份仍会保留，可随时按时间轴或全局搜索取回；下次备份后的新时间点将不再包含这些目录。\n\n确认保存设置吗？",
                        $"The following folders will no longer be backed up:\n{names}\n\nExisting backups in earlier snapshots remain available via Timeline or Search All; future snapshots will omit these folders.\n\nSave these changes?");
                    if(MessageBox.Show(this,tip,T("确认移出备份来源","Confirm Removing Sources"),MessageBoxButton.YesNo,MessageBoxImage.Information,MessageBoxResult.Yes)!=MessageBoxResult.Yes)return;
                }
            }
            app.Apply(p);
            if(p.UseVss&&!ShadowSet.IsElevated&&
                MessageBox.Show(this,
                    T("设置已保存。启用卷影快照（VSS）需要以管理员身份运行，是否立即以管理员重启？",
                      "Settings saved. Volume Shadow Copy (VSS) requires Administrator privileges. Restart as Administrator now?"),
                    T("以管理员身份重启","Restart as Administrator"),MessageBoxButton.YesNo,MessageBoxImage.Question)==MessageBoxResult.Yes){
                if(!app.RestartAsAdmin())
                    MessageBox.Show(this,T("已取消管理员权限授权。","Administrator elevation was cancelled."),T("提示","Notice"),MessageBoxButton.OK,MessageBoxImage.Information);
            }
            DialogResult=true;
        }catch(Exception ex){MessageBox.Show(this,ex.Message,T("无法保存设置","Cannot Save Settings"));}
    }
}
