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
    sealed record RuleRow(string Pattern,string TypeBadge);
    sealed record FolderRow(string FullPath,string StatusBadge)
    {
        public Visibility BadgeVisibility=>string.IsNullOrEmpty(StatusBadge)?Visibility.Collapsed:Visibility.Visible;
    }

    readonly List<string> fileRules=[];
    readonly List<string> dirRules=[];
    readonly List<string> folders=[];
    readonly string[] sourcePaths;
    string? editingFileOriginal,editingDirOriginal;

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
        ModeTabs.SelectedIndex=Math.Clamp(initialTab,0,2);
        ApplyLanguage();
        RefreshFileRules();
        RefreshDirRules();
        RefreshFoldersList();
        Closed+=(_,_)=>{
            FileRulesList.ItemsSource=null;
            DirRulesList.ItemsSource=null;
            FoldersList.ItemsSource=null;
        };
    }

    void ApplyLanguage()
    {
        Title=T("编辑排除规则","Edit Exclusion Rules");
        HeadingText.Text=T("排除规则（按文件名通配符、全局文件夹或指定路径跳过）","Exclusion Rules (File Wildcards, Global Folders, or Specific Paths)");

        FileSearchBox.Tag=T("筛选文件名或路径通配符规则…","Filter filename or path wildcard rules…");
        FileRuleInput.Tag=T("支持前后缀、包含与路径通配，如 *.bak、wos.*、~$*、*cache*、/mydb/wos.*（分号批量添加）","Prefix, suffix, contains & path wildcards: *.bak, wos.*, ~$*, *cache*, /mydb/wos.* (semicolon OK)");
        FileNewButton.Content=T("新建","New");
        FileEditButton.Content=T("编辑","Edit");
        FileDeleteButton.Content=T("删除","Delete");
        FileDefaultsButton.Content=T("恢复默认","Restore Defaults");
        FileDefaultsButton.ToolTip=T("将本页重置为程序内置的默认文件名（通配符）排除规则（不影响其他标签页）","Reset this tab to built-in default file wildcard rules (other tabs unaffected)");
        FileClearButton.Content=T("清空本页","Clear Tab");
        FileCancelEditButton.Content=T("取消","Cancel");

        DirSearchBox.Tag=T("筛选全局文件夹或多级目录规则…","Filter global or nested folder rules…");
        DirRuleInput.Tag=T("输入文件夹名或多级目录，如 /target/、/*Cache*/、/a/b/ 或 a/b（自动补齐前后 /）","Enter folder name or nested path, e.g. /target/, /*Cache*/, /a/b/, or a/b (auto-wrapped with /…/)");
        DirNewButton.Content=T("新建","New");
        DirEditButton.Content=T("编辑","Edit");
        DirDeleteButton.Content=T("删除","Delete");
        DirDefaultsButton.Content=T("恢复默认","Restore Defaults");
        DirDefaultsButton.ToolTip=T("将本页重置为程序内置的默认文件夹（全局）排除规则（不影响其他标签页）","Reset this tab to built-in default global folder rules (other tabs unaffected)");
        DirClearButton.Content=T("清空本页","Clear Tab");
        DirCancelEditButton.Content=T("取消","Cancel");

        FolderSearchBox.Tag=T("筛选已排除的指定路径…","Filter excluded specific paths…");
        AddFolderButton.Content=T("＋ 添加文件夹…","＋ Add Folder…");
        AddFolderButton.ToolTip=T("打开资源管理器选择要精准排除的具体文件夹路径（支持多选）","Open File Explorer to select exact folder paths to exclude (multi-select supported)");
        RemoveFolderButton.Content=T("移除选中","Remove");
        ClearFoldersButton.Content=T("清空本页","Clear Tab");

        CancelButton.Content=T("取消","Cancel");
        OkButton.Content=T("确定","OK");
        UpdateEditModeUi();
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
            2=>T("仅跳过此处选定的具体绝对路径文件夹及其子内容，不影响其他位置的同名目录。\n如需精准排除某目录下的文件（如单张表），请在「文件名（通配符）」写 /mydb/wos.*。",
                 "Skips only the exact absolute folder paths listed here (and their contents) without affecting same-named folders elsewhere.\nTo exclude files inside one folder, use File Wildcards such as /mydb/wos.*."),
            _=>T("支持 * 和 ?（不区分大小写），前后缀皆可：后缀 *.tmp · 前缀 wos.* / ~$* · 包含 *cache* · 精准 Thumbs.db\n限定目录：/mydb/wos.* 或 /src/*.txt（仅跳过该目录下匹配文件）；分号可批量添加，双击可编辑。",
                 "Supports * and ? (case-insensitive): suffix *.tmp · prefix wos.* / ~$* · contains *cache* · exact Thumbs.db\nFolder-scoped: /mydb/wos.* or /src/*.txt (matches only under that folder); semicolons batch-add, double-click to edit.")
        };
    }

    void ModeTabChanged(object sender,SelectionChangedEventArgs e)
    {
        if(!IsInitialized||e.Source!=ModeTabs)return;
        UpdateTabHeadersAndSummary();
    }

    void UpdateEditModeUi()
    {
        bool editFile=editingFileOriginal!=null;
        FileCommitButton.Content=editFile?T("保存修改","Save"):T("添加","Add");
        FileCancelEditButton.Visibility=editFile?Visibility.Visible:Visibility.Collapsed;

        bool editDir=editingDirOriginal!=null;
        DirCommitButton.Content=editDir?T("保存修改","Save"):T("添加","Add");
        DirCancelEditButton.Visibility=editDir?Visibility.Visible:Visibility.Collapsed;
    }

    // === Tab 1: File extensions / names ===

    void RefreshFileRules(string? selectPattern=null)
    {
        var filter=FileSearchBox.Text.Trim();
        var visible=filter.Length==0
            ?fileRules
            :fileRules.Where(r=>r.Contains(filter,StringComparison.OrdinalIgnoreCase)).ToList();
        var rows=visible.Select(r=>new RuleRow(
            r,
            r.Contains('/')
                ?T("路径通配符","Path Wildcard")
                :r.IndexOfAny(['*','?'])>=0
                    ?T("通配符","Wildcard")
                    :T("精准文件名","Exact Name")
        )).ToArray();
        FileRulesList.ItemsSource=rows;
        FileEmptyHint.Visibility=rows.Length==0?Visibility.Visible:Visibility.Collapsed;
        FileEmptyHint.Text=fileRules.Count==0
            ?T("当前没有任何文件名（通配符）排除规则。\n可在下方输入如 *.tmp、wos.*、~$* 或 /mydb/wos.*，或点击右侧「恢复默认」。",
               "No file wildcard rules.\nAdd patterns like *.tmp, wos.*, ~$*, or /mydb/wos.* below, or click \"Restore Defaults\" on the right.")
            :T("没有匹配的文件名或路径规则","No matching rules");
        FileClearButton.IsEnabled=fileRules.Count>0;
        FileDefaultsButton.IsEnabled=!IsSameRuleSet(fileRules,Storage.DefaultFileExcludes);
        if(selectPattern!=null){
            var found=rows.FirstOrDefault(x=>string.Equals(x.Pattern,selectPattern,StringComparison.OrdinalIgnoreCase));
            if(found!=null){
                FileRulesList.SelectedItem=found;
                FileRulesList.ScrollIntoView(found);
            }
        }
        UpdateFileButtons();
        UpdateTabHeadersAndSummary();
    }

    void UpdateFileButtons()
    {
        FileEditButton.IsEnabled=FileRulesList.SelectedItems.Count==1;
        FileDeleteButton.IsEnabled=FileRulesList.SelectedItems.Count>0;
    }

    void FileSearchChanged(object sender,TextChangedEventArgs e)=>RefreshFileRules();
    void FileSelectionChanged(object sender,SelectionChangedEventArgs e)=>UpdateFileButtons();

    void FileNewClick(object sender,RoutedEventArgs e)
    {
        editingFileOriginal=null;
        FileRuleInput.Clear();
        UpdateEditModeUi();
        FileRuleInput.Focus();
    }

    void BeginEditFile()
    {
        if(FileRulesList.SelectedItems.Count!=1||FileRulesList.SelectedItem is not RuleRow row)return;
        editingFileOriginal=row.Pattern;
        FileRuleInput.Text=row.Pattern;
        FileRuleInput.SelectAll();
        FileRuleInput.Focus();
        UpdateEditModeUi();
    }

    void FileEditClick(object sender,RoutedEventArgs e)=>BeginEditFile();
    void FileRulesDoubleClick(object sender,MouseButtonEventArgs e)=>BeginEditFile();

    void FileCancelEditClick(object sender,RoutedEventArgs e)
    {
        editingFileOriginal=null;
        FileRuleInput.Clear();
        UpdateEditModeUi();
    }

    void FileCommitClick(object sender,RoutedEventArgs e)=>CommitFileInput();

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

    bool CommitFileInput()
    {
        var parsed=Storage.ParseExcludes(FileRuleInput.Text);
        if(parsed.Length==0){
            FileRuleInput.Focus();
            return true;
        }
        var errors=new List<string>();
        string? lastFile=null,lastDir=null,lastFolder=null;
        if(editingFileOriginal!=null){
            int idx=fileRules.FindIndex(r=>string.Equals(r,editingFileOriginal,StringComparison.OrdinalIgnoreCase));
            string first=parsed[0];
            if(Storage.IsDirNameExclude(first)){
                var (normDir,err)=Storage.ValidateDirNameExclude(first);
                if(normDir==null){errors.Add($"{first}：{err}");}
                else{
                    if(idx>=0)fileRules.RemoveAt(idx);
                    if(!dirRules.Any(r=>string.Equals(r,normDir,StringComparison.OrdinalIgnoreCase)))
                        dirRules.Add(normDir);
                    lastDir=normDir;
                    editingFileOriginal=null;
                }
            }else{
                var (normFile,err)=Storage.ValidateFileExclude(first);
                if(normFile==null){errors.Add($"{first}：{err}");}
                else{
                    normFile=ConfirmBareExtension(normFile);
                    bool duplicate=fileRules.Where((_,i)=>i!=idx).Any(r=>string.Equals(r,normFile,StringComparison.OrdinalIgnoreCase));
                    if(duplicate){if(idx>=0)fileRules.RemoveAt(idx);}
                    else if(idx>=0)fileRules[idx]=normFile;
                    else fileRules.Add(normFile);
                    lastFile=normFile;
                    editingFileOriginal=null;
                }
            }
            for(int i=1;i<parsed.Length;i++)AddFileOrRoute(parsed[i],ref lastFile,ref lastDir,ref lastFolder,errors);
        }else{
            foreach(var item in parsed)AddFileOrRoute(item,ref lastFile,ref lastDir,ref lastFolder,errors);
        }
        if(errors.Count>0){
            MessageBox.Show(this,
                T($"以下规则写法不正确或无法生效，未添加：\n\n{string.Join("\n",errors)}",
                  $"The following rule(s) are invalid and were not added:\n\n{string.Join("\n",errors)}"),
                T("排除规则格式无效","Invalid Exclusion Rule"),MessageBoxButton.OK,MessageBoxImage.Warning);
        }
        if(errors.Count==0||lastFile!=null||lastDir!=null||lastFolder!=null)FileRuleInput.Clear();
        UpdateEditModeUi();
        RefreshFileRules(lastFile);
        if(lastDir!=null){
            RefreshDirRules(lastDir);
            if(lastFile==null)ModeTabs.SelectedIndex=1;
        }
        if(lastFolder!=null){
            RefreshFoldersList(lastFolder);
            if(lastFile==null&&lastDir==null)ModeTabs.SelectedIndex=2;
        }
        if(ModeTabs.SelectedIndex==0)FileRuleInput.Focus();
        return errors.Count==0;
    }

    void AddFileOrRoute(string item,ref string? lastFile,ref string? lastDir,ref string? lastFolder,List<string> errors)
    {
        if(Storage.NormalizeExcludedFolder(item) is string absFolder){
            if(sourcePaths.Any(src=>IsSubPathOf(src,absFolder))){
                errors.Add(T($"{item}：是备份来源根目录或其上级，无法排除",$"{item}: backup source root or parent cannot be excluded"));
                return;
            }
            if(!folders.Any(f=>string.Equals(f,absFolder,StringComparison.OrdinalIgnoreCase)))
                folders.Add(absFolder);
            lastFolder=absFolder;
            return;
        }
        if(Storage.IsDirNameExclude(item)){
            var (normDir,err)=Storage.ValidateDirNameExclude(item);
            if(normDir==null){errors.Add($"{item}：{err}");return;}
            if(!dirRules.Any(r=>string.Equals(r,normDir,StringComparison.OrdinalIgnoreCase)))
                dirRules.Add(normDir);
            lastDir=normDir;
            return;
        }
        var (normFile,fileErr)=Storage.ValidateFileExclude(item);
        if(normFile==null){errors.Add($"{item}：{fileErr}");return;}
        normFile=ConfirmBareExtension(normFile);
        if(!fileRules.Any(r=>string.Equals(r,normFile,StringComparison.OrdinalIgnoreCase)))
            fileRules.Add(normFile);
        lastFile=normFile;
    }

    void FileInputKeyDown(object sender,KeyEventArgs e)
    {
        if(e.Key==Key.Enter){e.Handled=true;CommitFileInput();}
        else if(e.Key==Key.Escape&&editingFileOriginal!=null){e.Handled=true;FileCancelEditClick(sender,e);}
    }

    void DeleteSelectedFileRules()
    {
        var selected=FileRulesList.SelectedItems.Cast<RuleRow>().Select(x=>x.Pattern).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if(selected.Count==0)return;
        fileRules.RemoveAll(r=>selected.Contains(r));
        if(editingFileOriginal!=null&&selected.Contains(editingFileOriginal)){
            editingFileOriginal=null;
            FileRuleInput.Clear();
            UpdateEditModeUi();
        }
        RefreshFileRules();
    }

    void FileDeleteClick(object sender,RoutedEventArgs e)=>DeleteSelectedFileRules();

    void FileRulesKeyDown(object sender,KeyEventArgs e)
    {
        if(e.Key==Key.Delete){e.Handled=true;DeleteSelectedFileRules();}
        else if(e.Key==Key.Enter&&FileRulesList.SelectedItems.Count==1){e.Handled=true;BeginEditFile();}
    }

    static bool IsSameRuleSet(List<string> current,string[] defaults)=>
        current.Count==defaults.Length&&
        defaults.All(d=>current.Any(r=>string.Equals(r,d,StringComparison.OrdinalIgnoreCase)));

    void FileAddDefaultsClick(object sender,RoutedEventArgs e)
    {
        if(IsSameRuleSet(fileRules,Storage.DefaultFileExcludes))return;
        if(fileRules.Count>0&&MessageBox.Show(this,
            T("确定将本页恢复为默认文件名（通配符）排除规则吗？本页的自定义修改将被替换（不影响其他标签页）。",
              "Restore this tab to built-in file wildcard defaults? Custom rules on this tab will be replaced (other tabs unaffected)."),
            T("恢复默认规则","Restore Defaults"),MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.Yes)!=MessageBoxResult.Yes)return;
        fileRules.Clear();
        fileRules.AddRange(Storage.DefaultFileExcludes);
        editingFileOriginal=null;
        FileRuleInput.Clear();
        UpdateEditModeUi();
        RefreshFileRules();
    }

    void FileClearClick(object sender,RoutedEventArgs e)
    {
        if(fileRules.Count==0)return;
        if(MessageBox.Show(this,
            T("确定清空本页全部文件名（通配符）规则吗？（不影响「文件夹（全局）」和「指定路径」，可随时点「恢复默认」还原。）",
              "Clear all file wildcard rules on this tab? (Global Folders and Specific Paths are not affected.)"),
            T("清空文件名规则","Clear File Rules"),MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        fileRules.Clear();
        editingFileOriginal=null;
        FileRuleInput.Clear();
        UpdateEditModeUi();
        RefreshFileRules();
    }

    // === Tab 2: Global folder-name rules (/name/) ===

    void RefreshDirRules(string? selectPattern=null)
    {
        var filter=DirSearchBox.Text.Trim();
        var visible=filter.Length==0
            ?dirRules
            :dirRules.Where(r=>r.Contains(filter,StringComparison.OrdinalIgnoreCase)).ToList();
        var rows=visible.Select(r=>new RuleRow(
            r,
            r.Trim('/').Contains('/')?T("多级目录","Nested Folder"):T("任意位置目录","Any Folder")
        )).ToArray();
        DirRulesList.ItemsSource=rows;
        DirEmptyHint.Visibility=rows.Length==0?Visibility.Visible:Visibility.Collapsed;
        DirEmptyHint.Text=dirRules.Count==0
            ?T("当前没有任何文件夹（全局）排除规则。\n可在下方输入如 /target/、/*Cache*/ 或 /a/b/（不匹配 /c/b/），或点击右侧「恢复默认」。",
               "No global folder rules.\nEnter names like /target/, /*Cache*/, or /a/b/ below (slashes are added automatically), or click \"Restore Defaults\".")
            :T("没有匹配的全局文件夹规则","No matching folder rules");
        DirClearButton.IsEnabled=dirRules.Count>0;
        DirDefaultsButton.IsEnabled=!IsSameRuleSet(dirRules,Storage.DefaultDirExcludes);
        if(selectPattern!=null){
            var found=rows.FirstOrDefault(x=>string.Equals(x.Pattern,selectPattern,StringComparison.OrdinalIgnoreCase));
            if(found!=null){
                DirRulesList.SelectedItem=found;
                DirRulesList.ScrollIntoView(found);
            }
        }
        UpdateDirButtons();
        UpdateTabHeadersAndSummary();
    }

    void UpdateDirButtons()
    {
        DirEditButton.IsEnabled=DirRulesList.SelectedItems.Count==1;
        DirDeleteButton.IsEnabled=DirRulesList.SelectedItems.Count>0;
    }

    void DirSearchChanged(object sender,TextChangedEventArgs e)=>RefreshDirRules();
    void DirSelectionChanged(object sender,SelectionChangedEventArgs e)=>UpdateDirButtons();

    void DirNewClick(object sender,RoutedEventArgs e)
    {
        editingDirOriginal=null;
        DirRuleInput.Clear();
        UpdateEditModeUi();
        DirRuleInput.Focus();
    }

    void BeginEditDir()
    {
        if(DirRulesList.SelectedItems.Count!=1||DirRulesList.SelectedItem is not RuleRow row)return;
        editingDirOriginal=row.Pattern;
        DirRuleInput.Text=row.Pattern;
        DirRuleInput.SelectAll();
        DirRuleInput.Focus();
        UpdateEditModeUi();
    }

    void DirEditClick(object sender,RoutedEventArgs e)=>BeginEditDir();
    void DirRulesDoubleClick(object sender,MouseButtonEventArgs e)=>BeginEditDir();

    void DirCancelEditClick(object sender,RoutedEventArgs e)
    {
        editingDirOriginal=null;
        DirRuleInput.Clear();
        UpdateEditModeUi();
    }

    void DirCommitClick(object sender,RoutedEventArgs e)=>CommitDirInput();

    static bool LooksLikeFileExtensionRule(string item)
    {
        if(item.EndsWith('/')||item.EndsWith('\\'))return false;
        var last=item.Split(['/','\\'],StringSplitOptions.RemoveEmptyEntries).LastOrDefault()??"";
        return last.StartsWith("*.",StringComparison.Ordinal)||(last.Contains('*')&&last.Contains('.'));
    }

    bool CommitDirInput()
    {
        var parsed=Storage.ParseExcludes(DirRuleInput.Text);
        if(parsed.Length==0){
            DirRuleInput.Focus();
            return true;
        }
        var errors=new List<string>();
        string? lastDir=null,lastFolder=null,lastFile=null;

        if(editingDirOriginal!=null){
            int idx=dirRules.FindIndex(r=>string.Equals(r,editingDirOriginal,StringComparison.OrdinalIgnoreCase));
            var first=parsed[0];
            if(LooksLikeFileExtensionRule(first)){
                errors.Add(T($"{first}：看起来是文件通配符（这里仅匹配文件夹，不会排除文件），请在「文件名（通配符）」页添加",
                             $"{first}: looks like a file wildcard (this tab matches folders only); add it in File Wildcards"));
            }else{
                var (normFirst,err)=Storage.ValidateDirNameExclude(first);
                if(normFirst==null){
                    errors.Add($"{first}：{err}");
                }else{
                    bool duplicate=dirRules.Where((_,i)=>i!=idx).Any(r=>string.Equals(r,normFirst,StringComparison.OrdinalIgnoreCase));
                    if(duplicate){if(idx>=0)dirRules.RemoveAt(idx);}
                    else if(idx>=0)dirRules[idx]=normFirst;
                    else dirRules.Add(normFirst);
                    lastDir=normFirst;
                    editingDirOriginal=null;
                }
            }
            for(int i=1;i<parsed.Length;i++)AddDirOrRoute(parsed[i],ref lastDir,ref lastFolder,ref lastFile,errors);
        }else{
            foreach(var item in parsed)AddDirOrRoute(item,ref lastDir,ref lastFolder,ref lastFile,errors);
        }

        if(errors.Count>0){
            MessageBox.Show(this,
                T($"以下目录规则写法不正确或无法生效，未添加：\n\n{string.Join("\n",errors)}",
                  $"The following folder rule(s) are invalid and were not added:\n\n{string.Join("\n",errors)}"),
                T("目录规则格式无效","Invalid Folder Rule"),MessageBoxButton.OK,MessageBoxImage.Warning);
        }
        if(errors.Count==0||lastDir!=null||lastFolder!=null||lastFile!=null)DirRuleInput.Clear();
        UpdateEditModeUi();
        RefreshDirRules(lastDir);
        if(lastFile!=null){
            RefreshFileRules(lastFile);
            if(lastDir==null&&lastFolder==null)ModeTabs.SelectedIndex=0;
        }
        if(lastFolder!=null){
            RefreshFoldersList(lastFolder);
            if(lastDir==null)ModeTabs.SelectedIndex=2;
        }
        if(ModeTabs.SelectedIndex==1)DirRuleInput.Focus();
        return errors.Count==0;
    }

    void AddDirOrRoute(string item,ref string? lastDir,ref string? lastFolder,ref string? lastFile,List<string> errors)
    {
        if(Storage.NormalizeExcludedFolder(item) is string absFolder){
            if(sourcePaths.Any(src=>IsSubPathOf(src,absFolder))){
                errors.Add(T($"{item}：是备份来源根目录或其上级，无法排除",$"{item}: backup source root or parent cannot be excluded"));
                return;
            }
            if(!folders.Any(f=>string.Equals(f,absFolder,StringComparison.OrdinalIgnoreCase)))
                folders.Add(absFolder);
            lastFolder=absFolder;
            return;
        }
        if(LooksLikeFileExtensionRule(item)){
            var (normFile,fileErr)=Storage.ValidateFileExclude(item);
            if(normFile!=null){
                var ask=MessageBox.Show(this,
                    T($"「{item}」看起来是文件通配符；当前页只匹配文件夹，写在这里不会排除文件。\n\n是否自动改为添加到「文件名（通配符）」标签页？",
                      $"\"{item}\" looks like a file wildcard. This tab matches folders only and won't exclude files.\n\nMove it to the File Wildcards tab instead?"),
                    T("规则类型提示","Rule Type Tip"),MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.Yes);
                if(ask==MessageBoxResult.Yes){
                    if(!fileRules.Any(r=>string.Equals(r,normFile,StringComparison.OrdinalIgnoreCase)))
                        fileRules.Add(normFile);
                    lastFile=normFile;
                    return;
                }
            }else{
                errors.Add($"{item}：{fileErr}");
                return;
            }
        }
        var (norm,err)=Storage.ValidateDirNameExclude(item);
        if(norm==null){
            errors.Add($"{item}：{err}");
            return;
        }
        if(!dirRules.Any(r=>string.Equals(r,norm,StringComparison.OrdinalIgnoreCase)))
            dirRules.Add(norm);
        lastDir=norm;
    }

    void DirInputKeyDown(object sender,KeyEventArgs e)
    {
        if(e.Key==Key.Enter){e.Handled=true;CommitDirInput();}
        else if(e.Key==Key.Escape&&editingDirOriginal!=null){e.Handled=true;DirCancelEditClick(sender,e);}
    }

    void DeleteSelectedDirRules()
    {
        var selected=DirRulesList.SelectedItems.Cast<RuleRow>().Select(x=>x.Pattern).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if(selected.Count==0)return;
        dirRules.RemoveAll(r=>selected.Contains(r));
        if(editingDirOriginal!=null&&selected.Contains(editingDirOriginal)){
            editingDirOriginal=null;
            DirRuleInput.Clear();
            UpdateEditModeUi();
        }
        RefreshDirRules();
    }

    void DirDeleteClick(object sender,RoutedEventArgs e)=>DeleteSelectedDirRules();

    void DirRulesKeyDown(object sender,KeyEventArgs e)
    {
        if(e.Key==Key.Delete){e.Handled=true;DeleteSelectedDirRules();}
        else if(e.Key==Key.Enter&&DirRulesList.SelectedItems.Count==1){e.Handled=true;BeginEditDir();}
    }

    void DirAddDefaultsClick(object sender,RoutedEventArgs e)
    {
        if(IsSameRuleSet(dirRules,Storage.DefaultDirExcludes))return;
        if(dirRules.Count>0&&MessageBox.Show(this,
            T("确定将本页恢复为默认文件夹（全局）排除规则吗？本页的自定义修改将被替换（不影响其他标签页）。",
              "Restore this tab to built-in global folder defaults? Custom rules on this tab will be replaced (other tabs unaffected)."),
            T("恢复默认规则","Restore Defaults"),MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.Yes)!=MessageBoxResult.Yes)return;
        dirRules.Clear();
        dirRules.AddRange(Storage.DefaultDirExcludes);
        editingDirOriginal=null;
        DirRuleInput.Clear();
        UpdateEditModeUi();
        RefreshDirRules();
    }

    void DirClearClick(object sender,RoutedEventArgs e)
    {
        if(dirRules.Count==0)return;
        if(MessageBox.Show(this,
            T("确定清空本页全部文件夹（全局）规则吗？（不影响「文件名（通配符）」和「指定路径」，可随时点「恢复默认」还原。）",
              "Clear all global folder rules on this tab? (File Wildcards and Specific Paths are not affected.)"),
            T("清空全局文件夹规则","Clear Global Folder Rules"),MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        dirRules.Clear();
        editingDirOriginal=null;
        DirRuleInput.Clear();
        UpdateEditModeUi();
        RefreshDirRules();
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
        if(e.Key==Key.Escape&&editingFileOriginal==null&&editingDirOriginal==null){e.Handled=true;DialogResult=false;}
    }

    void OkClick(object sender,RoutedEventArgs e)
    {
        if(!string.IsNullOrWhiteSpace(FileRuleInput.Text)){
            ModeTabs.SelectedIndex=0;
            if(!CommitFileInput())return;
        }
        if(!string.IsNullOrWhiteSpace(DirRuleInput.Text)){
            ModeTabs.SelectedIndex=1;
            if(!CommitDirInput())return;
        }
        DialogResult=true;
    }
}
