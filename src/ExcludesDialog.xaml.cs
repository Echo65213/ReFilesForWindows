using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using static TimeBackup.L10n;

namespace TimeBackup;

partial class ExcludesDialog : Window
{
    sealed record RuleRow(string Pattern,string TypeBadge,bool IsFolder);
    sealed class RulePage(bool isFolder,string[] defaults)
    {
        public readonly bool IsFolder=isFolder;
        public readonly string[] Defaults=defaults;
        public readonly List<string> Rules=[];
        public string Filter="",Draft="";
        public string? Original;
        public string[] Selection=[];
        public double ScrollOffset;
    }
    sealed record FolderRow(string FullPath,string StatusBadge)
    {
        public Visibility BadgeVisibility=>string.IsNullOrEmpty(StatusBadge)?Visibility.Collapsed:Visibility.Visible;
    }

    readonly RulePage[] rulePages=[new(false,Storage.DefaultFileExcludes),new(true,Storage.DefaultDirExcludes)];
    readonly List<string> folders=[];
    readonly string[] sourcePaths;
    int ruleTab;
    RulePage CurrentRules=>rulePages[ruleTab];
    List<string> fileRules=>rulePages[0].Rules;
    List<string> dirRules=>rulePages[1].Rules;

    public string[] ResultRules=>[..fileRules,..dirRules];
    public string[] ResultFolders=>folders.ToArray();

    internal ExcludesDialog(IEnumerable<string> initialRules,IEnumerable<string>? initialFolders=null,IEnumerable<string>? sources=null,int initialTab=0)
    {
        foreach(var raw in initialRules){
            if(string.IsNullOrWhiteSpace(raw))continue;
            var item=raw.Trim();
            if(Storage.IsDirNameExclude(item)){
                var normDir=Storage.NormalizeDirNameExclude(item);
                if(normDir!=null&&!dirRules.Any(r=>string.Equals(r,normDir,StringComparison.OrdinalIgnoreCase)))
                    dirRules.Add(normDir);
            }else{
                var normFile=Storage.NormalizeFileExclude(item)??item;
                if(!fileRules.Any(r=>string.Equals(r,normFile,StringComparison.OrdinalIgnoreCase)))
                    fileRules.Add(normFile);
            }
        }
        folders.AddRange(Storage.NormalizeExcludedFolders(initialFolders));
        sourcePaths=(sources??[]).Select(Storage.NormalizeExcludedFolder)
            .Where(x=>!string.IsNullOrEmpty(x))
            .Select(x=>x!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        InitializeComponent();
        ThemeManager.Attach(this);
        ApplyLanguage();
        RefreshRules();
        ModeTabs.SelectedIndex=Math.Clamp(initialTab,0,2);
        RefreshFoldersList();
        Closed+=(_,_)=>{
            RulesList.ItemsSource=null;
            FoldersList.ItemsSource=null;
        };
    }

    void ApplyLanguage()
    {
        Title=T("编辑排除规则","Edit Exclusion Rules");
        HeadingText.Text=T("排除规则（按文件名通配符、全局文件夹或指定路径跳过）","Exclusion Rules (File Wildcards, Global Folders, or Specific Paths)");

        NewButton.Content=T("新建","New");
        EditButton.Content=T("编辑","Edit");
        DeleteButton.Content=T("删除","Delete");
        DefaultsButton.Content=T("恢复默认","Restore Defaults");
        ClearButton.Content=T("清空本页","Clear Tab");
        CancelEditButton.Content=T("取消","Cancel");

        FolderSearchBox.Tag=T("筛选已排除的指定路径…","Filter excluded specific paths…");
        AddFolderButton.Content=T("＋ 添加文件夹…","＋ Add Folder…");
        AddFolderButton.ToolTip=T("打开资源管理器选择要精准排除的具体文件夹路径（支持多选）","Open File Explorer to select exact folder paths to exclude (multi-select supported)");
        RemoveFolderButton.Content=T("移除选中","Remove");
        ClearFoldersButton.Content=T("清空本页","Clear Tab");

        CancelButton.Content=T("取消","Cancel");
        OkButton.Content=T("确定","OK");
        UpdateRuleMode();
        UpdateTabHeadersAndSummary();
    }

    void UpdateTabHeadersAndSummary()
    {
        ExtensionsTab.Header=T($"文件名（通配符） ({fileRules.Count})",$"File Wildcards ({fileRules.Count})");
        DirNamesTab.Header=T($"文件夹（全局） ({dirRules.Count})",$"Global Folders ({dirRules.Count})");
        FoldersTab.Header=T($"指定路径 ({folders.Count})",$"Specific Paths ({folders.Count})");
        CountText.Text=T($"{fileRules.Count} 条文件名 · {dirRules.Count} 个全局文件夹 · {folders.Count} 个指定路径",
                         $"{fileRules.Count} file · {dirRules.Count} global folder · {folders.Count} specific path");
        SyntaxHint.Text=ModeTabs.SelectedIndex switch{
            1=>T("对所有来源生效，支持单级（/node_modules/、/target/）、通配（/*Cache*/）或多级目录（/a/b/，不匹配 /c/b/），自动补齐前后 /。\n只想跳过某一个绝对路径请切到「指定路径」；分号可批量添加，双击可编辑。",
                 "Applies across all sources: single (/node_modules/, /target/), wildcard (/*Cache*/), or nested (/a/b/, skips /c/b/); slashes added automatically.\nUse Specific Paths for one exact folder path; semicolons batch-add, double-click to edit."),
            2=>T("仅跳过此处选定的具体绝对路径文件夹及其子内容，不影响其他位置的同名目录。\n如需精准排除某目录下的文件（如单张表），请在「文件名（通配符）」写 /mydb/table1.*。",
                 "Skips only the exact absolute folder paths listed here (and their contents) without affecting same-named folders elsewhere.\nTo exclude files inside one folder, use File Wildcards such as /mydb/table1.*."),
            _=>T("支持 * 和 ?（不区分大小写），前后缀皆可：后缀 *.tmp · 前缀 table1.* / ~$* · 包含 *cache* · 精准 Thumbs.db\n限定目录：/mydb/table1.* 或 /src/*.txt（仅跳过该目录下匹配文件）；分号可批量添加，双击可编辑。",
                 "Supports * and ? (case-insensitive): suffix *.tmp · prefix table1.* / ~$* · contains *cache* · exact Thumbs.db\nFolder-scoped: /mydb/table1.* or /src/*.txt (matches only under that folder); semicolons batch-add, double-click to edit.")
        };
    }

    void ModeTabChanged(object sender,SelectionChangedEventArgs e)
    {
        if(!IsInitialized||e.Source!=ModeTabs||RuleEditor==null)return;
        int next=ModeTabs.SelectedIndex;
        if(next>=0&&next<rulePages.Length&&next!=ruleTab){
            RememberRulePage();
            ((TabItem)ModeTabs.Items[ruleTab]).Content=null;
            ruleTab=next;
            ((TabItem)ModeTabs.Items[ruleTab]).Content=RuleEditor;
            RuleInput.Text=CurrentRules.Draft;
            RuleSearchBox.Text=CurrentRules.Filter;
            UpdateRuleMode();
            RefreshRules(restoreSelection:true,restoreScroll:true);
        }
        UpdateTabHeadersAndSummary();
    }

    void RememberRulePage()
    {
        CurrentRules.Draft=RuleInput.Text;
        CurrentRules.Filter=RuleSearchBox.Text;
        CurrentRules.Selection=RulesList.SelectedItems.Cast<RuleRow>().Select(r=>r.Pattern).ToArray();
        CurrentRules.ScrollOffset=SmoothScroll.ResolveScrollViewer(RulesList)?.VerticalOffset??0;
    }

    void UpdateRuleMode()
    {
        bool editing=CurrentRules.Original!=null;
        CommitButton.Content=editing?T("保存修改","Save"):T("添加","Add");
        CancelEditButton.Visibility=editing?Visibility.Visible:Visibility.Collapsed;
        RuleSearchBox.Tag=CurrentRules.IsFolder
            ?T("筛选全局文件夹或多级目录规则…","Filter global folder or nested directory rules…")
            :T("筛选文件名或路径通配符规则…","Filter filename or path wildcard rules…");
        RuleInput.Tag=CurrentRules.IsFolder
            ?T("输入文件夹名或多级目录，如 /target/、/*Cache*/、/a/b/ 或 a/b（自动补齐前后 /）","Enter folder name or nested path, e.g. /target/, /*Cache*/, /a/b/, or a/b (auto-wrapped in /…/)")
            :T("支持前后缀、包含与路径通配，如 *.bak、table1.*、~$*、*cache*、/mydb/table1.*（分号批量添加）","Prefix, suffix, contains & path wildcards: *.bak, table1.*, ~$*, *cache*, /mydb/table1.* (semicolon OK)");
        DefaultsButton.ToolTip=CurrentRules.IsFolder
            ?T("将本页重置为程序内置的默认文件夹（全局）排除规则（不影响其他标签页）","Reset this tab to built-in default global folder rules (other tabs unaffected)")
            :T("将本页重置为程序内置的默认文件名（通配符）排除规则（不影响其他标签页）","Reset this tab to built-in default file wildcard rules (other tabs unaffected)");
    }

    void RefreshRules(bool restoreSelection=false,bool restoreScroll=false)
    {
        var page=CurrentRules;
        var filter=RuleSearchBox.Text.Trim();
        var rows=page.Rules.Where(r=>filter.Length==0||r.Contains(filter,StringComparison.OrdinalIgnoreCase))
            .Select(r=>new RuleRow(r,page.IsFolder
                ?(r.Trim('/').Contains('/')?T("多级目录","Nested Folder"):T("任意位置目录","Any Folder"))
                :r.Contains('/')?T("路径通配符","Path Wildcard")
                    :r.IndexOfAny(['*','?'])>=0?T("通配符","Wildcard"):T("精准文件名","Exact Name"),page.IsFolder)).ToArray();
        RulesList.ItemsSource=rows;
        EmptyHint.Visibility=rows.Length==0?Visibility.Visible:Visibility.Collapsed;
        EmptyHint.Text=page.IsFolder
            ?page.Rules.Count==0
                ?T("当前没有任何文件夹（全局）排除规则。\n可在下方输入如 /target/、/*Cache*/ 或 /a/b/（不匹配 /c/b/），或点击右侧「恢复默认」。",
                   "No global folder rules.\nEnter names like /target/, /*Cache*/, or /a/b/ below (slashes are added automatically), or click \"Restore Defaults\".")
                :T("没有匹配的全局文件夹规则","No matching folder rules")
            :page.Rules.Count==0
                ?T("当前没有任何文件名（通配符）排除规则。\n可在下方输入如 *.tmp、table1.*、~$* 或 /mydb/table1.*，或点击右侧「恢复默认」。",
                   "No file wildcard rules.\nAdd patterns like *.tmp, table1.*, ~$*, or /mydb/table1.* below, or click \"Restore Defaults\" on the right.")
                :T("没有匹配的文件名或路径规则","No matching rules");
        ClearButton.IsEnabled=page.Rules.Count>0;
        DefaultsButton.IsEnabled=!IsSameRuleSet(page.Rules,page.Defaults);
        if(restoreScroll)SmoothScroll.ResolveScrollViewer(RulesList)?.ScrollToVerticalOffset(page.ScrollOffset);
        if(restoreSelection){
            var selected=rows.Where(r=>page.Selection.Contains(r.Pattern,StringComparer.OrdinalIgnoreCase)).ToArray();
            foreach(var row in selected)RulesList.SelectedItems.Add(row);
            if(selected.Length>0)RulesList.ScrollIntoView(selected[0]);
        }
        UpdateRuleButtons();
        UpdateTabHeadersAndSummary();
    }

    void RuleSearchChanged(object sender,TextChangedEventArgs e)
    {
        if(IsInitialized)RefreshRules();
    }
    void RuleSelectionChanged(object sender,SelectionChangedEventArgs e)=>UpdateRuleButtons();
    void UpdateRuleButtons()
    {
        EditButton.IsEnabled=RulesList.SelectedItems.Count==1;
        DeleteButton.IsEnabled=RulesList.SelectedItems.Count>0;
    }

    void NewRuleClick(object sender,RoutedEventArgs e)
    {
        CancelRuleEditClick(sender,e);
        RuleInput.Focus();
    }
    void EditRuleClick(object sender,RoutedEventArgs e)
    {
        if(RulesList.SelectedItems.Count!=1||RulesList.SelectedItem is not RuleRow row)return;
        CurrentRules.Original=row.Pattern;
        RuleInput.Text=row.Pattern;
        RuleInput.SelectAll();
        RuleInput.Focus();
        UpdateRuleMode();
    }
    void RulesDoubleClick(object sender,MouseButtonEventArgs e)=>EditRuleClick(sender,e);
    void CancelRuleEditClick(object sender,RoutedEventArgs e)
    {
        CurrentRules.Original=null;
        RuleInput.Clear();
        UpdateRuleMode();
    }
    void CommitRulesClick(object sender,RoutedEventArgs e)=>CommitRules();
    void RuleInputKeyDown(object sender,KeyEventArgs e)
    {
        if(e.Key==Key.Enter){e.Handled=true;CommitRules();}
    }

    (int Tab,string? Rule,string? Error) ResolveRule(string input,bool editing)
    {
        if(!editing&&Storage.NormalizeExcludedFolder(input) is string folder){
            if(sourcePaths.Any(src=>IsSubPathOf(src,folder)))
                return (2,null,T("是备份来源根目录或其上级，无法排除","Backup source root or parent cannot be excluded"));
            return (2,folder,null);
        }
        if(CurrentRules.IsFolder){
            if(!editing&&LooksLikeFileExtensionRule(input)){
                var (fileRule,fileError)=Storage.ValidateFileExclude(input);
                if(fileRule==null)return (0,null,fileError);
                if(MessageBox.Show(this,T($"「{input}」看起来是文件通配符。是否添加到「文件名（通配符）」？",
                    $"\"{input}\" looks like a file wildcard. Move it to the File Wildcards tab?"),
                    T("规则类型提示","Rule Type Tip"),MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.Yes)==MessageBoxResult.Yes)
                    return (0,fileRule,null);
            }
            var (folderRule,folderError)=Storage.ValidateDirNameExclude(input);
            return (1,folderRule,folderError);
        }
        if(Storage.IsDirNameExclude(input)){
            var (folderRule,folderError)=Storage.ValidateDirNameExclude(input);
            return (1,folderRule,folderError);
        }
        var (rule,error)=Storage.ValidateFileExclude(input);
        return (0,rule==null?null:ConfirmBareExtension(rule),error);
    }

    bool CommitRules()
    {
        var parsed=Storage.ParseExcludes(RuleInput.Text);
        if(parsed.Length==0){RuleInput.Focus();return true;}
        var errors=new List<string>();
        var lastAdded=new string?[3];
        for(int i=0;i<parsed.Length;i++){
            var original=i==0?CurrentRules.Original:null;
            var (tab,rule,error)=ResolveRule(parsed[i],original!=null);
            if(rule==null){
                errors.Add($"{parsed[i]}：{error}");
                continue;
            }

            var target=tab==2?folders:rulePages[tab].Rules;
            int index=original==null?-1:CurrentRules.Rules.FindIndex(r=>string.Equals(r,original,StringComparison.OrdinalIgnoreCase));
            if(index>=0&&tab==ruleTab){
                if(target.Where((_,row)=>row!=index).Contains(rule,StringComparer.OrdinalIgnoreCase))target.RemoveAt(index);
                else target[index]=rule;
            }else{
                if(index>=0)CurrentRules.Rules.RemoveAt(index);
                if(!target.Contains(rule,StringComparer.OrdinalIgnoreCase))target.Add(rule);
            }
            if(original!=null)CurrentRules.Original=null;
            lastAdded[tab]=rule;
        }
        if(errors.Count>0){
            MessageBox.Show(this,T($"以下规则写法不正确或无法生效，未添加：\n\n{string.Join("\n",errors)}",
                $"The following rules are invalid and were not added:\n\n{string.Join("\n",errors)}"),
                T("排除规则格式无效","Invalid Exclusion Rule"),MessageBoxButton.OK,MessageBoxImage.Warning);
        }
        if(CurrentRules.Original==null&&(errors.Count==0||lastAdded.Any(rule=>rule!=null)))RuleInput.Clear();
        for(int tab=0;tab<rulePages.Length;tab++)
            if(lastAdded[tab] is string added)rulePages[tab].Selection=[added];
        UpdateRuleMode();
        RefreshRules(restoreSelection:lastAdded[ruleTab]!=null);
        if(lastAdded[2]!=null)RefreshFoldersList(lastAdded[2]);

        int otherTab=1-ruleTab;
        if(lastAdded[ruleTab]==null){
            if(ruleTab==0&&lastAdded[otherTab]!=null)ModeTabs.SelectedIndex=otherTab;
            else if(lastAdded[2]!=null)ModeTabs.SelectedIndex=2;
            else if(lastAdded[otherTab]!=null)ModeTabs.SelectedIndex=otherTab;
        }
        if(ModeTabs.SelectedIndex==ruleTab)RuleInput.Focus();
        return errors.Count==0;
    }

    void DeleteRuleClick(object sender,RoutedEventArgs e)
    {
        var selected=RulesList.SelectedItems.Cast<RuleRow>().Select(r=>r.Pattern).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if(selected.Count==0)return;
        CurrentRules.Rules.RemoveAll(selected.Contains);
        if(CurrentRules.Original is string original&&selected.Contains(original))CancelRuleEditClick(sender,e);
        RefreshRules();
    }
    void RulesKeyDown(object sender,KeyEventArgs e)
    {
        if(e.Key==Key.Delete){e.Handled=true;DeleteRuleClick(sender,e);}
        else if(e.Key==Key.Enter&&RulesList.SelectedItems.Count==1){e.Handled=true;EditRuleClick(sender,e);}
    }

    void RestoreRuleDefaultsClick(object sender,RoutedEventArgs e)
    {
        if(IsSameRuleSet(CurrentRules.Rules,CurrentRules.Defaults))return;
        if(CurrentRules.Rules.Count>0&&MessageBox.Show(this,
            T("确定恢复本页的默认排除规则吗？本页自定义规则将被替换。","Restore this tab to its defaults? Custom rules on this tab will be replaced."),
            T("恢复默认规则","Restore Defaults"),MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.Yes)!=MessageBoxResult.Yes)return;
        CurrentRules.Rules.Clear();
        CurrentRules.Rules.AddRange(CurrentRules.Defaults);
        CancelRuleEditClick(sender,e);
        RefreshRules();
    }

    void ClearRulesClick(object sender,RoutedEventArgs e)
    {
        if(CurrentRules.Rules.Count==0)return;
        if(MessageBox.Show(this,T("确定清空本页规则吗？可随时恢复默认。","Clear the rules on this tab? You can restore the defaults at any time."),
            T("清空本页规则","Clear Tab Rules"),MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        CurrentRules.Rules.Clear();
        CancelRuleEditClick(sender,e);
        RefreshRules();
    }

    static readonly HashSet<string> KnownDotFiles=new(StringComparer.OrdinalIgnoreCase){
        ".DS_Store",".gitignore",".gitattributes",".gitmodules",".env",".editorconfig",".npmrc",".yarnrc",".htaccess",".dockerignore",".npmignore",".prettierrc",".eslintrc"
    };

    string ConfirmBareExtension(string pattern)
    {
        if(!pattern.StartsWith('.')||pattern.IndexOfAny(['*','?','/','\\'])>=0||KnownDotFiles.Contains(pattern))
            return pattern;
        if(pattern.Length is <2 or >8)return pattern;
        var suggested="*"+pattern;
        var ask=MessageBox.Show(this,
            T($"你输入的「{pattern}」前面缺少 *，它只会匹配文件名恰好叫「{pattern}」的文件，不会排除所有 {suggested} 文件。\n\n是否自动改为「{suggested}」？（点「否」将按原样保留「{pattern}」）",
              $"\"{pattern}\" has no leading *, so it only matches a file literally named \"{pattern}\" rather than all {suggested} files.\n\nChange it to \"{suggested}\"? (Click No to keep \"{pattern}\" as-is.)"),
            T("通配符写法提示","Wildcard Tip"),MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.Yes);
        return ask==MessageBoxResult.Yes?suggested:pattern;
    }

    static bool IsSameRuleSet(List<string> current,string[] defaults)=>
        current.Count==defaults.Length&&
        defaults.All(d=>current.Any(r=>string.Equals(r,d,StringComparison.OrdinalIgnoreCase)));

    static bool LooksLikeFileExtensionRule(string item)
    {
        if(item.EndsWith('/')||item.EndsWith('\\'))return false;
        var last=item.Split(['/','\\'],StringSplitOptions.RemoveEmptyEntries).LastOrDefault()??"";
        return last.StartsWith("*.",StringComparison.Ordinal)||(last.Contains('*')&&last.Contains('.'));
    }

    // === Tab 3: Specific absolute folder paths ===

    string BuildFolderBadge(string folderPath)
    {
        if(!Directory.Exists(folderPath))
            return T("路径不存在","Missing");
        if(sourcePaths.Length==0)return "";
        var matchedSource=sourcePaths.FirstOrDefault(src=>IsSubPathOf(folderPath,src));
        if(matchedSource!=null){
            var alias=Path.GetFileName(matchedSource);
            return string.IsNullOrEmpty(alias)?"":T($"位于 {alias}",$"In {alias}");
        }
        return T("未在当前来源中","Outside sources");
    }

    static bool IsSubPathOf(string child,string parent)
    {
        if(string.Equals(child,parent,StringComparison.OrdinalIgnoreCase))return true;
        var prefix=parent.EndsWith('\\')?parent:parent+"\\";
        return child.StartsWith(prefix,StringComparison.OrdinalIgnoreCase);
    }

    void RefreshFoldersList(string? selectFolder=null)
    {
        var filter=FolderSearchBox.Text.Trim();
        var visible=filter.Length==0
            ?folders
            :folders.Where(f=>f.Contains(filter,StringComparison.OrdinalIgnoreCase)).ToList();
        var rows=visible.Select(f=>new FolderRow(f,BuildFolderBadge(f))).ToArray();
        FoldersList.ItemsSource=rows;
        FoldersEmptyHint.Visibility=rows.Length==0?Visibility.Visible:Visibility.Collapsed;
        FoldersEmptyHint.Text=folders.Count==0
            ?T("当前未指定要排除的文件夹。\n点击右侧「＋ 添加文件夹…」，在资源管理器中选中具体目录并确定即可精准排除。",
               "No specific folders excluded yet.\nClick \"＋ Add Folder…\" on the right to pick exact folders in File Explorer.")
            :T("没有匹配的文件夹路径","No matching folder paths");
        ClearFoldersButton.IsEnabled=folders.Count>0;

        if(selectFolder!=null){
            var found=rows.FirstOrDefault(x=>string.Equals(x.FullPath,selectFolder,StringComparison.OrdinalIgnoreCase));
            if(found!=null){
                FoldersList.SelectedItem=found;
                FoldersList.ScrollIntoView(found);
            }
        }
        UpdateFolderSelectionButtons();
        UpdateTabHeadersAndSummary();
    }

    void UpdateFolderSelectionButtons()
    {
        RemoveFolderButton.IsEnabled=FoldersList.SelectedItems.Count>0;
    }

    void FolderSearchChanged(object sender,TextChangedEventArgs e)=>RefreshFoldersList();
    void FoldersSelectionChanged(object sender,SelectionChangedEventArgs e)=>UpdateFolderSelectionButtons();

    void AddFolderClick(object sender,RoutedEventArgs e)
    {
        var dialog=new OpenFolderDialog{
            Multiselect=true,
            Title=T("选择要排除的文件夹（支持多选，按绝对路径精准排除）","Select folders to exclude by exact path (multi-select supported)")
        };
        var initialDir=sourcePaths.FirstOrDefault(Directory.Exists);
        if(!string.IsNullOrEmpty(initialDir))dialog.InitialDirectory=initialDir;
        if(dialog.ShowDialog(this)!=true)return;

        string? lastAdded=null;
        var blockedRoots=new List<string>();
        foreach(var raw in dialog.FolderNames){
            var normalized=Storage.NormalizeExcludedFolder(raw);
            if(string.IsNullOrEmpty(normalized))continue;
            var hitSource=sourcePaths.FirstOrDefault(src=>IsSubPathOf(src,normalized));
            if(hitSource!=null){
                blockedRoots.Add(normalized);
                continue;
            }
            if(!folders.Any(f=>string.Equals(f,normalized,StringComparison.OrdinalIgnoreCase)))
                folders.Add(normalized);
            lastAdded=normalized;
        }
        if(blockedRoots.Count>0){
            MessageBox.Show(this,
                T($"以下目录是当前备份来源本身或其上级目录，无法作为子目录排除：\n{string.Join("\n",blockedRoots)}\n\n请进入备份来源内部选择要跳过的具体子文件夹；如需停备整个来源，请在「备份设置」左侧移出。",
                  $"The following folder(s) are a backup source root or its parent and cannot be excluded here:\n{string.Join("\n",blockedRoots)}\n\nSelect a specific subfolder inside a source instead, or remove the source folder in Backup Settings."),
                T("无法排除来源根目录","Cannot Exclude Source Root"),MessageBoxButton.OK,MessageBoxImage.Information);
        }
        RefreshFoldersList(lastAdded);
    }

    void RemoveSelectedFolders()
    {
        var selected=FoldersList.SelectedItems.Cast<FolderRow>().Select(x=>x.FullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if(selected.Count==0)return;
        folders.RemoveAll(f=>selected.Contains(f));
        RefreshFoldersList();
    }

    void RemoveFolderClick(object sender,RoutedEventArgs e)=>RemoveSelectedFolders();

    void FoldersKeyDown(object sender,KeyEventArgs e)
    {
        if(e.Key==Key.Delete){e.Handled=true;RemoveSelectedFolders();}
    }

    void ClearFoldersClick(object sender,RoutedEventArgs e)
    {
        if(folders.Count==0)return;
        if(MessageBox.Show(this,
            T("确定清空本页全部指定路径吗？（不影响「文件名（通配符）」和「文件夹（全局）」。）",
              "Clear all specific excluded paths? (File Wildcards and Global Folders are not affected.)"),
            T("清空指定路径","Clear Specific Paths"),MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        folders.Clear();
        RefreshFoldersList();
    }

    void WindowKeyDown(object sender,KeyEventArgs e)
    {
        if(e.Key!=Key.Escape)return;
        e.Handled=true;
        int editTab=rulePages[1].Original!=null&&(ModeTabs.SelectedIndex==1||rulePages[0].Original==null)?1:0;
        var page=rulePages[editTab];
        if(page.Original==null)DialogResult=false;
        else if(editTab==ruleTab)CancelRuleEditClick(sender,e);
        else {page.Original=null;page.Draft="";}
    }

    void OkClick(object sender,RoutedEventArgs e)
    {
        RememberRulePage();
        for(int tab=0;tab<rulePages.Length;tab++){
            if(string.IsNullOrWhiteSpace(rulePages[tab].Draft))continue;
            ModeTabs.SelectedIndex=tab;
            if(!CommitRules())return;
        }
        DialogResult=true;
    }
}
