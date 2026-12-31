using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using static TimeBackup.L10n;

namespace TimeBackup;

partial class ExcludesDialog : Window
{
    sealed record RuleRow(string Pattern)
    {
        public bool IsDir=>Pattern.EndsWith('/')||Pattern.EndsWith('\\')||Pattern.StartsWith('/')||Pattern.StartsWith('\\');
        public string TypeBadge=>IsDir?T("仅目录","Folder"):T("文件/通配符","Wildcard");
    }

    readonly List<string> rules;
    string? editingOriginal;
    public string[] ResultRules=>rules.ToArray();

    internal ExcludesDialog(IEnumerable<string> initial)
    {
        rules=initial.Where(x=>!string.IsNullOrWhiteSpace(x))
            .Select(x=>x.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        InitializeComponent();
        ThemeManager.Attach(this);
        ApplyLanguage();
        RefreshList();
    }

    void ApplyLanguage()
    {
        Title=T("编辑排除规则","Edit Exclusion Rules");
        HeadingText.Text=T("排除规则列表（备份时跳过匹配的文件或文件夹）","Exclusion Rules (Skipped During Backup)");
        SearchBox.Tag=T("筛选列表中的规则…","Filter rules…");
        RuleInput.Tag=T("输入新规则，如 *.bak 或 dist/（支持分号批量添加）","Enter a rule, e.g. *.bak or dist/ (semicolon-separated OK)");
        NewButton.Content=T("新建","New");
        EditButton.Content=T("编辑","Edit");
        DeleteButton.Content=T("删除","Delete");
        DefaultsButton.Content=T("补全默认","Add Defaults");
        DefaultsButton.ToolTip=T("合并内置的常见临时文件、锁文件、编译与渲染缓存规则（不删除自定义项）","Merge built-in temp, lock, build, and render cache rules without removing custom entries");
        ClearAllButton.Content=T("清空全部","Clear All");
        CancelEditButton.Content=T("取消","Cancel");
        CancelButton.Content=T("取消","Cancel");
        OkButton.Content=T("确定","OK");
        SyntaxHint.Text=T("* 匹配任意字符，? 匹配单个字符，开头或末尾加 / 仅匹配文件夹。双击列表项可编辑。",
                          "* matches any characters, ? matches one character, leading or trailing / matches folders only. Double-click to edit.");
        UpdateEditModeUi();
    }

    void UpdateEditModeUi()
    {
        bool editing=editingOriginal!=null;
        CommitInputButton.Content=editing?T("保存修改","Save"):T("添加","Add");
        CancelEditButton.Visibility=editing?Visibility.Visible:Visibility.Collapsed;
    }

    void RefreshList(string? selectPattern=null)
    {
        var filter=SearchBox.Text.Trim();
        var visible=filter.Length==0
            ?rules
            :rules.Where(r=>r.Contains(filter,StringComparison.OrdinalIgnoreCase)).ToList();
        var rows=visible.Select(r=>new RuleRow(r)).ToArray();
        RulesList.ItemsSource=rows;
        CountText.Text=filter.Length==0
            ?T($"共 {rules.Count} 条规则",$"{rules.Count} rule(s)")
            :T($"显示 {rows.Length} / 共 {rules.Count} 条",$"Showing {rows.Length} of {rules.Count}");
        EmptyHint.Visibility=rows.Length==0?Visibility.Visible:Visibility.Collapsed;
        EmptyHint.Text=rules.Count==0
            ?T("当前没有任何排除规则，备份将包含所有文件。\n可在下方输入新规则，或点击右侧「补全默认」。",
               "No exclusion rules. All files will be backed up.\nAdd a rule below or click \"Add Defaults\" on the right.")
            :T("没有匹配的规则","No matching rules");
        ClearAllButton.IsEnabled=rules.Count>0;
        if(selectPattern!=null){
            var found=rows.FirstOrDefault(x=>string.Equals(x.Pattern,selectPattern,StringComparison.OrdinalIgnoreCase));
            if(found!=null){
                RulesList.SelectedItem=found;
                RulesList.ScrollIntoView(found);
            }
        }
        UpdateSelectionButtons();
    }

    void UpdateSelectionButtons()
    {
        EditButton.IsEnabled=RulesList.SelectedItems.Count==1;
        DeleteButton.IsEnabled=RulesList.SelectedItems.Count>0;
    }

    void SearchChanged(object sender,TextChangedEventArgs e)=>RefreshList();
    void SelectionChanged(object sender,SelectionChangedEventArgs e)=>UpdateSelectionButtons();

    void NewClick(object sender,RoutedEventArgs e)
    {
        editingOriginal=null;
        RuleInput.Clear();
        UpdateEditModeUi();
        RuleInput.Focus();
    }

    void BeginEditSelected()
    {
        if(RulesList.SelectedItems.Count!=1||RulesList.SelectedItem is not RuleRow row)return;
        editingOriginal=row.Pattern;
        RuleInput.Text=row.Pattern;
        RuleInput.SelectAll();
        RuleInput.Focus();
        UpdateEditModeUi();
    }

    void EditClick(object sender,RoutedEventArgs e)=>BeginEditSelected();
    void RulesDoubleClick(object sender,MouseButtonEventArgs e)=>BeginEditSelected();

    void CancelEditClick(object sender,RoutedEventArgs e)
    {
        editingOriginal=null;
        RuleInput.Clear();
        UpdateEditModeUi();
    }

    void CommitInputClick(object sender,RoutedEventArgs e)=>CommitInput();

    void CommitInput()
    {
        var parsed=Storage.ParseExcludes(RuleInput.Text);
        if(parsed.Length==0){
            RuleInput.Focus();
            return;
        }
        string lastAdded=parsed[^1];
        if(editingOriginal!=null){
            int idx=rules.FindIndex(r=>string.Equals(r,editingOriginal,StringComparison.OrdinalIgnoreCase));
            string replacement=parsed[0];
            bool duplicate=rules.Where((_,i)=>i!=idx).Any(r=>string.Equals(r,replacement,StringComparison.OrdinalIgnoreCase));
            if(duplicate){
                if(idx>=0)rules.RemoveAt(idx);
            }else if(idx>=0){
                rules[idx]=replacement;
            }else{
                rules.Add(replacement);
            }
            for(int i=1;i<parsed.Length;i++){
                if(!rules.Any(r=>string.Equals(r,parsed[i],StringComparison.OrdinalIgnoreCase)))
                    rules.Add(parsed[i]);
            }
            editingOriginal=null;
            lastAdded=replacement;
        }else{
            foreach(var item in parsed){
                if(!rules.Any(r=>string.Equals(r,item,StringComparison.OrdinalIgnoreCase)))
                    rules.Add(item);
            }
        }
        RuleInput.Clear();
        UpdateEditModeUi();
        RefreshList(lastAdded);
        RuleInput.Focus();
    }

    void RuleInputKeyDown(object sender,KeyEventArgs e)
    {
        if(e.Key==Key.Enter){
            e.Handled=true;
            CommitInput();
        }else if(e.Key==Key.Escape&&editingOriginal!=null){
            e.Handled=true;
            CancelEditClick(sender,e);
        }
    }

    void DeleteSelected()
    {
        var selected=RulesList.SelectedItems.Cast<RuleRow>().Select(x=>x.Pattern).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if(selected.Count==0)return;
        rules.RemoveAll(r=>selected.Contains(r));
        if(editingOriginal!=null&&selected.Contains(editingOriginal)){
            editingOriginal=null;
            RuleInput.Clear();
            UpdateEditModeUi();
        }
        RefreshList();
    }

    void DeleteClick(object sender,RoutedEventArgs e)=>DeleteSelected();

    void RulesKeyDown(object sender,KeyEventArgs e)
    {
        if(e.Key==Key.Delete){e.Handled=true;DeleteSelected();}
        else if(e.Key==Key.Enter&&RulesList.SelectedItems.Count==1){e.Handled=true;BeginEditSelected();}
    }

    void AddDefaultsClick(object sender,RoutedEventArgs e)
    {
        foreach(var item in Storage.DefaultExcludes){
            if(!rules.Any(r=>string.Equals(r,item,StringComparison.OrdinalIgnoreCase)))
                rules.Add(item);
        }
        RefreshList();
    }

    void ClearAllClick(object sender,RoutedEventArgs e)
    {
        if(rules.Count==0)return;
        if(MessageBox.Show(this,
            T("确定清空全部排除规则吗？清空后备份将包含所有文件（可随时点「补全默认」恢复）。",
              "Clear all exclusion rules? Backups will include all files (you can click \"Add Defaults\" anytime to restore)."),
            T("清空排除规则","Clear Exclusion Rules"),MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        rules.Clear();
        editingOriginal=null;
        RuleInput.Clear();
        UpdateEditModeUi();
        RefreshList();
    }

    void WindowKeyDown(object sender,KeyEventArgs e)
    {
        if(e.Key==Key.Escape&&editingOriginal==null){e.Handled=true;DialogResult=false;}
    }

    void OkClick(object sender,RoutedEventArgs e)
    {
        if(!string.IsNullOrWhiteSpace(RuleInput.Text))CommitInput();
        DialogResult=true;
    }
}
