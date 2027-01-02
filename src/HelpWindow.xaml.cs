using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using static TimeBackup.L10n;

namespace TimeBackup;

partial class HelpWindow : Window
{
    public HelpWindow()
    {
        InitializeComponent();
        ThemeManager.Attach(this);
        ApplyLanguage();
        Loaded+=(_,_)=>L10n.LanguageChanged+=ApplyLanguage;
        Closed+=(_,_)=>L10n.LanguageChanged-=ApplyLanguage;
    }

    void ApplyLanguage()
    {
        int selected=Topics.SelectedIndex>=0?Topics.SelectedIndex:0;
        Title=T("使用帮助","Help");
        FooterHint.Text=T("可以同时操作主窗口。按 Esc 关闭帮助。","You can keep using the main window while Help is open. Press Esc to close.");

        var headingStyle=(Style)Resources["Heading"];
        var bodyStyle=(Style)Resources["Body"];
        Topics.Items.Clear();

        void AddTopic(string header,string title,(string Sub,string Body)[] sections)
        {
            var stack=new StackPanel{Margin=new Thickness(20,16,20,20)};
            stack.Children.Add(new TextBlock{FontSize=20,FontWeight=FontWeights.SemiBold,TextWrapping=TextWrapping.Wrap,Text=title});
            foreach(var (sub,body) in sections){
                stack.Children.Add(new TextBlock{Style=headingStyle,Text=sub});
                stack.Children.Add(new TextBlock{Style=bodyStyle,Text=body});
            }
            var scroll=new ScrollViewer{
                VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,
                Content=stack
            };
            SmoothScroll.SetEnable(scroll,true);
            Topics.Items.Add(new TabItem{Header=header,Content=scroll});
        }

        AddTopic(
            T("第一次备份","First Backup"),
            T("把重要文件夹备份到另一块磁盘","Back up important folders to another drive"),
            [
                (T("1   添加或移出备份来源","1   Add or remove source folders"),
                 T("在主窗口点击「设置」，在左侧「备份来源」面板点击「＋ 添加文件夹」，选择文档、照片等本地 NTFS 文件夹。可以一次添加多个来源（支持多选移除或按 Delete 删除），注意各来源之间不要互相包含。移出某个文件夹只会停止后续备份，此前时间点里的历史备份仍会保留。有历史记录的已移除来源会标记「已停备」，可勾选「隐藏已停备」。拖动左侧文件夹到蓝线处松手即可保存显示顺序，按 Esc 取消。",
                   "Click Settings in the main window, then click \"＋ Add Folders\" on the left to choose local NTFS folders such as Documents or Photos. You can add multiple non-overlapping folders (multi-select or press Delete to remove). Removing a folder only stops future backups while keeping earlier snapshots intact; folders with retained history appear with a \"Stopped\" badge and can be hidden with \"Hide stopped\". Drag folders to the blue line to save their display order. Press Esc to cancel.")),
                (T("2   选择备份位置与计划","2   Choose backup location and schedule"),
                 T("在设置右侧「备份位置与计划」中，在另一块物理磁盘上新建专用的 NTFS 空文件夹（例如 E:\\ReFiles）作为目标位置，并按需设置备份频率、性能模式、空间上限、三类排除规则（文件名（通配符）如 *.tmp、table1.*、~$* 或 /mydb/table1.*，文件夹（全局）如 /target/ 或 /a/b/，以及资源管理器选定绝对路径的「指定路径」）、界面语言和占用文件处理方式。若以后旧备份盘快满了，可直接点「迁移到…」将全部历史快照和索引安全迁移到新磁盘，原目录保留不删。",
                   "On the right side of Settings, create a dedicated empty NTFS folder on another physical drive (for example E:\\ReFiles), then configure backup frequency, performance mode, storage cap, three-way exclusions (File Wildcards such as *.tmp, table1.*, ~$*, or /mydb/table1.*; Global Folders such as /target/ or /a/b/; and exact-path Specific Paths via File Explorer), UI language, and in-use file handling. If your backup drive runs low on space later, click \"Migrate…\" to safely move all snapshots and the index to a new drive while keeping the original folder untouched.")),
                (T("3   保存并试一次","3   Save and run your first backup"),
                 T("选择备份频率，点击「保存设置」和「立即备份」。完成后，右侧时间轴会出现新记录。选择一个样本文件，点「复制到…」，在独立目录打开副本核对内容。",
                   "Pick a schedule, click Save Settings, then click Back Up Now. Once finished, a new snapshot appears in the Timeline. Select a sample file, click \"Copy to…\", and open the restored copy in a separate folder to verify."))
            ]);

        AddTopic(
            T("找回文件","Restore Files"),
            T("复制旧版本，保留当前文件","Copy an older version without overwriting your current files"),
            [
                (T("按时间查找、排序与右键复制","Browse by time, sort, and right-click copy"),
                 T("比如早上保存的表格在下午被改错了。从左侧选择来源文件夹后，右侧时间轴会按该文件夹过滤；默认勾选的「仅看有变化」只显示当前文件夹真正发生增删改或异常的时间点。点击列头可按名称、修改时间或大小排序；也可以在文件上直接右键「打开」或「复制到…」。常用快捷键：Ctrl+F 筛选当前目录、Ctrl+K 全局搜索、F5 刷新、Alt+← 返回上一级。",
                   "If a spreadsheet was edited by mistake later in the day, select its source folder on the left and pick an earlier snapshot on the right (\"Changes only\" filters to snapshots where that specific folder had changes or issues). Click column headers to sort by Name, Modified, or Size, or right-click any item to Open or Copy to…. Shortcuts: Ctrl+F filters the current folder, Ctrl+K focuses Search All, F5 refreshes, and Alt+← navigates up.")),
                (T("直接打开旧版","Open an older version"),
                 T("在文件列表或全局搜索结果里双击文件，或选中一项按 Enter。程序会校验文件，用 Windows 默认应用打开只读临时副本。请用「另存为」保存修改。程序启动时会清理超过一天的临时副本。",
                   "Double-click a file in the timeline or search results, or select one and press Enter. Windows opens a verified, read-only temporary copy in the default app. Use Save As to keep edits. Copies older than a day are cleaned up at startup.")),
                (T("返回上一级","Navigate up"),
                 T("点击路径里的文件夹名可以直接跳回该层。也可以点「↑ 返回上一级」、按鼠标回退侧键或 Alt + ←。文件列表获得焦点时还可以按 Backspace。",
                   "Click any folder in the breadcrumb bar to jump directly to it. You can also click \"↑ Up\", press the mouse Back button, Alt + ←, or Backspace while the file list has focus.")),
                (T("复制到独立位置","Copy to a separate folder"),
                 T("勾选行左侧复选框（或按空格键）可独立多选要还原的文件和文件夹，互不影响单击高亮与双击预览；若未勾选复选框，也可以直接点击「复制到…」复制当前高亮项。目标目录不能与来源或备份位置重叠。遇到同名项时，选「是」会自动编号保留两份，选「否」会跳过整个同名项。",
                   "Use the left checkboxes (or Space) to independently multi-select files and folders for restore without interfering with row highlight or double-click preview; if nothing is checked, \"Copy to…\" copies the currently highlighted item. The destination cannot overlap any source or backup folder. When an item already exists, choosing Yes keeps both with an auto-numbered name; choosing No skips the existing item.")),
                (T("重装系统或更换电脑后从备份盘恢复","Recover from a backup drive after reinstalling Windows or switching PCs"),
                 T("所有历史文件、时间轴和索引都完整保存在备份盘中。在新电脑安装并打开 ReFilesForWindows 后，直接点击主界面或设置中的「从备份盘恢复…」，选中原备份盘里的专用文件夹即可进入仅恢复模式——无需先添加来源目录，也不会触发自动备份或清理，可直接按时间轴或全局搜索取回所有历史文件。",
                   "All backed-up files, timelines, and indexes live on the backup drive itself. After installing ReFilesForWindows on a new or reinstalled PC, click \"Restore from Backup Drive…\" on the main screen or in Settings and select your existing backup folder to open it in restore-only mode—no source folders required and no automatic backups or pruning will run."))
            ]);

        AddTopic(
            T("全局搜索","Global Search"),
            T("只记得文件名时怎么找","Find a file when you only remember its name"),
            [
                (T("跨文件夹和时间点搜索","Search across all folders and snapshots"),
                 T("在主窗口顶部输入文件名的一部分（或按 Ctrl+K），按回车。可在搜索窗口顶部按指定备份文件夹缩小范围，或勾选「完整文件名匹配」精确查找 a.txt。搜索覆盖保留的备份，范围仅限文件名。",
                   "Type part of a filename in the top search bar (or press Ctrl+K) and press Enter. Filter by a specific backup folder at the top of the Search dialog, or check \"Exact filename\" to match an exact name such as a.txt. Search scans all retained snapshots by filename.")),
                (T("区分同名文件和不同版本","Tell versions and duplicate names apart"),
                 T("先看原始路径，再看最近备份时间。同一路径连续多次备份内容相同，只显示最近一次。双击或点「打开」会直接打开只读临时副本且不关闭搜索窗口，便于连续对比多个版本。",
                   "Check Original Path first, then Latest Snapshot. Consecutive snapshots with identical content at the same path are collapsed into the most recent one. Double-clicking or clicking Open launches a verified read-only copy without closing Search so you can compare multiple versions in a row.")),
                (T("定位到时间轴与取回结果","Show in Timeline and restore"),
                 T("选中一行，核对下方的完整路径，可点击「定位到时间轴」让主窗口直接跳转到该时间点和目录并选中此文件，或直接点击「复制到…」取回该版本。结果每页 100 项；若只需筛选当前目录，可按 Ctrl+F 使用「当前筛选」。",
                   "Select a row, check the full path shown below the table, and click \"Show in Timeline\" to jump directly to that snapshot and folder in the main window, or click \"Copy to…\" to restore it directly. Results show 100 items per page; press Ctrl+F to filter only the current folder."))
            ]);

        AddTopic(
            T("自动备份","Auto Backup"),
            T("设置备份频率和后台运行方式","Configure schedules and background tray operation"),
            [
                (T("自动启动和定时备份","Auto-start and scheduled runs"),
                 T("勾选「开机自动启动」后，登录 Windows 时程序会进入托盘。如果同时启用了 VSS 且当前为管理员身份，程序会自动注册高权限登录任务，之后开机无需再次点击 UAC 弹窗即可直接进行 VSS 定时备份。「仅手动」不会定时执行。",
                   "Enable \"Start automatically at Windows sign-in\" to launch directly into the system tray. When VSS is also enabled while running as Administrator, ReFilesForWindows registers an elevated Windows logon task so future sign-ins run VSS schedules automatically without UAC prompts. \"Manual only\" disables automatic runs.")),
                (T("暂停、继续、异常日志和退出","Pause, resume, logs, and exit"),
                 T("关闭主窗口后，程序仍在托盘运行。右键托盘图标可以暂停、继续、查看异常日志或退出。退出后定时任务会停止。手动备份完成会提示结果；定时备份完全成功时保持安静，若出现部分文件未更新或整轮失败会通过托盘通知提醒。",
                   "Closing the window minimizes ReFilesForWindows to the tray. Right-click the tray icon to Pause, Resume, open Logs & Issues, or Exit. Manual backups show completion feedback; scheduled backups stay silent on full success and alert you via tray notifications on partial updates or failures.")),
                (T("选择性能模式","Choose a performance mode"),
                 T("日常办公可选「智能」，空闲时会提高速度。磁盘繁忙时选「轻量」，首次备份且电脑空闲时可选「高速」。每轮仍需扫描来源目录。",
                   "Use Smart for everyday work (faster when idle), Light when disk activity is heavy, or Fast for an initial backup when the PC is idle."))
            ]);

        AddTopic(
            T("空间与安全","Space & Safety"),
            T("管理备份空间，检查文件是否可读","Manage quota, verify integrity, and handle locked files"),
            [
                (T("增量备份","Incremental backups"),
                 T("首次完整复制，以后复用未变化的文件。修改后的文件整份保存，大文件支持断点续传。请勿手动删除备份目录中的文件，多个时间点可能共用它们。",
                   "The first run copies all files; later runs reuse unchanged files via the SQLite catalog. Modified files are stored whole, and large files support resumable checkpoints. Never manually delete files inside the backup repository, as multiple snapshots share them.")),
                (T("空间上限","Storage cap"),
                 T("0 表示不限。累计超限时，程序会从最早的时间点开始永久清理。若最新一份完整备份也放不下，本轮会失败并保留历史。临时写入仍需额外磁盘空间。",
                   "Set 0 for unlimited storage. Once the cap is exceeded, the oldest snapshots are permanently pruned. If even the latest snapshot cannot fit, the run stops and preserves existing history. Temporary staging requires extra free disk space.")),
                (T("检查完整性","Integrity verification"),
                 T("在右侧时间轴上右键任意记录选择「检查此时间点完整性」，或在「异常日志」窗口中点击「校验选中时间点」，可逐个核对索引和全部历史文件 SHA-256。备份以明文保存，请保护好备份磁盘，重要数据建议另留独立副本。",
                   "Right-click any snapshot in the Timeline and select \"Verify snapshot integrity\", or click \"Verify Snapshot\" in Logs & Issues, to verify the index and SHA-256 checksums of all stored files. Backups are stored unencrypted; protect the backup drive and keep an extra off-site copy of critical data.")),
                (T("文件被占用、异常日志与 VSS","Locked files, issue logs, and VSS"),
                 T("默认选择「跳过被占用文件」，无需管理员权限：单个文件被独占占用、权限不足或持续写入时，程序会自动短暂重试；仍无法读取时，已有历史版本的文件会沿用上次有效版本（绝不会误判为删除，也不会被配额清理误删），没有历史版本的新文件会跳过并记录。若目录无法读取、历史对象损坏或目标盘异常，整轮仍会停止以防漏备。时间轴绿点表示完整成功，橙点表示部分文件未更新，可在主窗口点击「异常日志」查看明细（备份盘断开时仍可查看本机失败日志）。如需备份正在使用的文件，可在设置右侧「占用文件」切换为「启用卷影快照（VSS）」，按提示以管理员身份重启即可。",
                   "By default, \"Skip in-use files\" is selected and requires no Administrator privileges: if an individual file is exclusively locked, unreadable, or continuously changing, ReFilesForWindows briefly retries and then isolates it—previously backed-up files carry forward their last valid version (never misclassified as deleted or prematurely pruned), while brand-new unreadable files are skipped and logged. Unreadable folders, corrupted historical objects, or destination errors still abort the round to prevent silent omissions. Green dots indicate full success and orange dots indicate partial updates; open Logs & Issues to inspect details (local failure logs remain readable even when the backup drive is offline). To back up in-use files, switch \"In-use files\" in Settings to \"Enable VSS\" and restart as Administrator when prompted."))
            ]);

        AddTopic(
            T("快捷键与技巧","Shortcuts & Tips"),
            T("高效操作、主题外观与常见问题","Keyboard shortcuts, appearance, migration, and FAQ"),
            [
                (T("常用快捷键","Keyboard shortcuts"),
                 T("• Ctrl + K 或 Ctrl + Shift + F：聚焦顶部全局搜索框\n• Ctrl + F：聚焦当前目录筛选框\n• F5：刷新历史时间轴与磁盘占用\n• F1：打开使用帮助\n• Space（空格键）：勾选 / 取消勾选当前高亮行\n• Enter：双击同效，进入文件夹或打开只读预览\n• Alt + ← / Backspace / 鼠标后退键：返回上一级目录\n• Delete：在「备份设置」或「编辑排除规则」列表中移除选中项\n• Esc：关闭帮助、日志或排除规则窗口",
                   "• Ctrl + K or Ctrl + Shift + F: Focus the Global Search bar\n• Ctrl + F: Focus the current-folder Filter box\n• F5: Refresh timeline and disk usage\n• F1: Open Help\n• Space: Check / uncheck the highlighted row\n• Enter: Enter folder or open verified read-only preview\n• Alt + ← / Backspace / Mouse Back: Navigate up one level\n• Delete: Remove selected items in Settings or Exclusion Rules\n• Esc: Close Help, Logs, or Exclusion Rules")),
                (T("深色模式与中英双语","Dark Mode & bilingual UI"),
                 T("程序默认自动跟随 Windows 系统外观与语言。在「设置」中可随时切换「跟随系统 / 浅色 / 深色」主题与「跟随系统 / 简体中文 / English」语言，标题栏、列表与所有弹窗均会立即生效，无需重启。",
                   "By default, ReFilesForWindows follows your Windows theme and UI language. Switch anytime in Settings between System / Light / Dark and Auto / Simplified Chinese / English—title bars, lists, and all dialogs update immediately without restarting.")),
                (T("仓库迁移与容量升级","Repository migration"),
                 T("当旧备份盘空间不足时，打开「设置」并点击备份位置右侧的「迁移到…」，选择新硬盘上的专用 NTFS 空目录即可。程序会校验所有历史文件、NTFS 命名流与异常日志并重建目标索引，完成后自动切换到新位置，且安全保留原仓库供复核。",
                   "Outgrowing your backup drive? Open Settings, click \"Migrate…\" next to the Backup Location, and pick an empty NTFS folder on the new drive. Every historical object, NTFS stream, and issue log is verified and re-indexed before switching over, while the original folder stays untouched.")),
                (T("为什么有时「新增 0」也会花几秒钟？","Why can an \"0 new\" run occasionally take a few seconds?"),
                 T("日常增量复用会核对 NTFS 文件身份与修改元数据，并借助 SQLite 校验缓存避免重复读取全部历史文件。为防止备份盘静默坏道，程序会把历史对象的 SHA-256 抽检自动分散在 7 至 28 天内的备份中；若同时命中一批到期复核对象，耗时略长属正常现象，复核完成后下轮即恢复秒级完成。",
                   "Routine incremental reuse compares NTFS file identity and metadata while using the SQLite verification cache to skip redundant reads. To catch silent disk corruption, SHA-256 rechecks of stored objects are staggered over 7 to 28 days; when a batch comes due, that run may take a few extra seconds before returning to near-instant speed."))
            ]);

        Topics.SelectedIndex=selected<Topics.Items.Count?selected:0;
    }

    void HelpKey(object sender,KeyEventArgs e)
    {
        if(e.Key==Key.Escape){e.Handled=true;Close();}
    }
}
