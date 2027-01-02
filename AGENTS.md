# ReFilesForWindows 项目协作指南

适用于工程根目录及子目录。本文按 `v1.1.0` 的代码核对。后续改动以当前工作树、构建脚本和测试为准，版本记录见 [CHANGELOG](CHANGELOG.md)。

## 开始工作

1. 查看 `git status --short --branch` 和任务涉及的差异，保留用户已有修改。只问原因或要求检查时只读。未经授权不提交、推送、打标签或发布。
2. 用 `WindowsTimeMachine.slnx` 打开工程。解决方案含 `Core`、`src`、`tests`，`bench` 单独运行。产品与程序集名为 `ReFilesForWindows`，命名空间和本机配置目录沿用 `TimeBackup`。保留旧拼写 `ReFilesForWindowns` 的兼容清理逻辑。
3. Windows 10 1809+ / 11 x64，C#、.NET 10、WPF、WinForms 托盘，系统 `winsqlite3.dll`。保持后台低干扰，优先复用现有系统能力。产品提供本地文件夹增量备份和独立目录取回，禁止覆盖原件或直接编辑历史对象。
4. 启动主程序可能读取真实计划、调度写入、清理预览或调整登录自启。开发验证使用合成数据和独立 NTFS 目录。涉及登录、提权、安装、托盘或真实 VSS 的验证用隔离账户或虚拟机。不要拿用户正在使用的仓库测试修复、配额、迁移或清理。

## 从哪里改

| 任务 | 先看这些入口 |
| --- | --- |
| 启动、托盘、调度、暂停、取消、任务反馈 | `src/Program.cs` 中的 `Main`、`Start`、`Apply`、`Schedule`、`Execute` |
| 备份计划、来源身份与仓库锁 | `src/SettingsDialog.xaml.cs` → `Core/Storage.cs` 的 `Configure`、`SameSource`、`WriterLock` |
| 排除规则 | `src/SettingsDialog.xaml.cs`、`src/ExcludesDialog.xaml.cs` → `Core/Storage.cs` 的规则校验与 `ExcludeMatcher` |
| 扫描、复用、续传、附加流、卷影快照 | `Core/Engine.cs` 的 `BackupCore`，配合 `Core/LargeFiles.cs`、`Core/NamedStreams.cs`、`Core/ShadowSet.cs` |
| 备份进度与任务栏 | `Core/Engine.cs` 的 `EmitProgress` → `src/Program.cs` 的 `Execute` → `src/MainWindow.xaml.cs` 中读取 `DetailedProgress` 的界面逻辑 |
| 索引、快照重放、配额、暂存和迁移 | `Core/DirectoryIndex.cs`、`Core/Retention.cs`、`Core/TemporaryTree.cs`、`Core/Migration.cs` |
| 仅恢复模式 | 主窗口和设置窗口的 `RestoreFromDriveClick` → `Core/Storage.cs` 的 `OpenExisting`、`HistorySources`，以及 `src/Program.cs` 的 `IsRestoreOnly` |
| 来源、时间轴、目录和全局搜索 | `src/MainWindow.xaml.cs`、`src/SearchDialog.xaml.cs` → `Core/HistorySearch.cs`、`Core/DirectoryIndex.cs`、`Engine.ListFolder` |
| 打开、复制、完整性检查 | 主窗口、搜索窗口和 `src/LogWindow.xaml.cs` → `Core/Preview.cs`、`Engine.Export` |
| 主题、滚动、语言和内置帮助 | `src/ThemeManager.cs`、`src/ThemeResources.xaml`、`src/SmoothScroll.cs`、`Core/Localization.cs`、`src/HelpWindow.xaml.cs` |

`Engine` 和 `DirectoryIndex` 都有跨文件的 `partial` 实现。改公共行为先查全部调用方，尤其是正常写入、故障重放、迁移重建这三条路径。

## 排除规则

- 三类规则分开编辑，设置页与编辑弹窗统一命名为「文件名（通配符）」「文件夹（全局）」「指定路径」（英文 `File Wildcards`、`Global Folders`、`Specific Paths`）。文件名、后缀和通用目录规则存入 `Plan.Excludes`，指定文件夹的规范化绝对路径存入 `Plan.ExcludedFolders`。`Excludes == null` 使用 `DefaultExcludes`，空数组保留用户主动清空的结果。当前默认列表不包含 `/target/` 与 `/out/`。
- 单段规则按名称匹配。多段规则从逻辑路径末尾逐段匹配，前导斜杠不代表备份来源根。例如 `/src/*.txt` 也会匹配更深层 `src` 目录直属的 `.txt` 文件。指定文件夹按绝对路径比较，命中目录时跳过整棵子树。
- 编辑和保存规则时复用 `ValidateFileExclude`、`ValidateDirNameExclude`、`NormalizeExcludedFolders` 与 `IsUniversalExclude`。保留对 `**`、空路径段、`.`、`..` 和可排除全部内容的规则（含 `/*/*`、`/*/*.*`）的提示或拦截。修改匹配行为时核对 `IsExcluded` 与预编译 `ExcludeMatcher` 的一致性。界面文案、帮助、文档与测试中的示例一律使用通用占位符（如 `table1.*`、`/mydb/table1.*`），禁止带入真实业务表名或个人路径。

## 备份写入顺序与失败边界

- 入口校验本地 NTFS、路径隔离、目录身份和仓库标识。持有目标目录句柄与写锁，复核来源身份。来源根、目标及仓库内部路径继续拒绝重解析点。占用文件处理为「跳过被占用文件 / 启用卷影快照（VSS）」互斥二选一，`Plan.UseVss` 默认为 `false`，首次配置固定默认选跳过（不按管理员身份隐式预勾选）。使用 VSS 需管理员权限，创建失败要明确报告。保留 COM 线程归属、超时和快照释放。
- `BackupCore` 建立暂存区并执行 `Recover` 和 `Collect`。每轮都会先用 `PrecheckDir` 遍历来源，统计未排除文件数，再用 `Walk` 正式扫描。配额大于零时，同一次预扫描估算来源正文大小下限，最终用量仍取决于对象、命名流、索引和日志。预扫描保留暂停与取消检查，且和 `Walk` 共用 `ExcludeMatcher`，以原始逻辑路径匹配规则，用 VSS 映射路径读取文件系统。
- **来源内部链接目录**先匹配排除规则。未排除的目录联接、目录符号链接等重解析点在预检与正式遍历时均静默跳过，不进入外部目标、不增加 `skipped` 也不记为异常（`Localization.cs` 保留历史「不支持的链接目录」英文映射）。文件重解析点走单文件处理。不能把普通目录读取失败一律当成可跳过的链接。
- `BackupFile` 对可重试问题分批处理，重试等待预算由本轮共享。区分确认删除与暂时无法读取。可隔离的文件异常有旧版本则沿用，无旧版本则跳过并写异常明细。仓库损坏、目标 I/O 错误、配额不足不能降为单文件警告。
- 增量单位为整个文件。正文与 NTFS 命名流都参与内容判断和校验。复用不可变历史对象前核对身份和状态。`verified` 也缓存小文件的校验结果，结合备份对象 ChangeTime 和 7–28 天复核时间使用。保留流式 I/O、池化缓冲、限速、暂停和取消检查。大文件断点以 64 MiB 为检查点间隔，续传先验证前缀，未提交断点不可出现在时间轴。`FinishCache` 删除 `.resume` 断点硬链接期间须用 `OpenReadAllowDelete` 锁住已发布对象并校验 `expectedFileId`，仅当清理前已命中校验缓存且硬链接数降为 1 时刷新 `verified` 时间戳；备份启动时由 `CleanInterruptedBackup` 回收中断残留的 `.staging` 与已发布 `.resume` 硬链接。
- 提交顺序为 `Begin → Walk → Seal → PlanRetention → 保存 snapshot.json → 复核仓库和取消状态 → MarkPending → Publish → Commit`。提交后再清标记并回收。此时清理发生 I/O 或权限错误应报告已提交且待清理，避免把已发布快照当作失败重试。
- 配额 `0` 表示不限。保存设置不触发淘汰。本轮变动或最少一份快照放不下时拒绝本轮。累计超限按最早时间点开始淘汰，最后一个引用消失后才能回收对象。磁盘还要给暂存、断点和 WAL 留余量。

## 索引恢复与仓库迁移

- `database/catalog.db` 使用 SQLite WAL，当前 `user_version=5`。`versions` 按 `[born, ended)` 表示版本区间。`snapshots` 保存快照头，`snapshot_sources` 保存逐来源变化，`issues` 保存异常。取消、异常或提前退出均须释放语句、事务和原生句柄。
- `Recover` 按发布标记和序号补齐已发布的快照。重建依赖 `snapshot.json`、`changes.jsonl` 及按需生成的 `baseline.jsonl`、`issues.jsonl`。保留身份、序号连续性和摘要校验。改格式时同时检查重放、淘汰后的基线、完整性检查和迁移。
- `MigrateCore` 要求独立空 NTFS 目录，先对原库调用 `Recover`，没有备份流程中的 `Collect`。复制仍被引用的对象，包括物理上存放在已淘汰时间点目录中的对象。重映射文件身份、重写日志摘要、重建并核对目标索引。
- 迁移发布依次移动 `versions`、`database`，最后移动 `repository.json`。失败回退须核对本轮已移动目录的身份，保留并发出现的其他文件。成功后才切换计划，不删除原仓库。

## 仅恢复模式

- 「从备份盘恢复…」调用 `Storage.OpenExisting`。它验证本地 NTFS、`repository.json` 和目录身份，并返回来源为空、无定时计划、不开启自启的 `Plan`。保持 `Configure` 对普通备份计划至少一个来源的要求。
- `Program.IsRestoreOnly` 以计划存在且来源为空为准。此模式支持历史浏览、全局搜索、校验、预览与复制。主窗口、托盘、定时和唤醒不得触发备份，`BackupCore` 也在获取写锁之前拒绝空来源。添加来源并应用设置后可继续备份。
- 正常浏览使用仓库索引，所有校验与读取路径一律以当前挂载的仓库 `target` 为准，禁止依赖历史快照头中的 `Plan.Target`。`OpenHistory` 和 `OpenReader` 统一处理缺失索引重建（建库前先写 `publishing` 标记）与 v3/v4 自动升级；以仅恢复模式挂载时同样要考虑这些写入，并保留相应的日志、标记和身份校验。

## 时间轴、搜索和取回

- `Storage.SameSource` 按非空身份相同或路径忽略大小写相同匹配来源。它用于历史关联，不能代替写入前的目录身份校验。移出计划只停止后续备份。保留未首备来源、停备来源和隐藏停备选项。
- 默认开启「仅看有变化」。`ComputeChangedSources` 先看 `Snapshot.HasChanges`，多来源再按版本起止与异常归属计算 `snapshot_sources.changed`。`HistoryPage` 和 `HistoryOffset` 要用一致的筛选规则。切换来源即使选中同一快照也需刷新目录，保留取消和请求序号保护。
- 当前筛选只查当前目录。`SearchHistory` 在保留历史中按文件名精确或包含匹配，可限定来源。同路径相邻版本的正文哈希、长度和命名流一致时只展示最近一次。不同路径、删除后重建、改回旧内容应保留独立结果。
- 目录、时间轴、搜索每页分别为 500、60、100 项。目录全选限当前页。`SearchDialog` 关闭前保存 `LocateTarget`，`LocateSearchHit` 必要时显示停备来源、放宽变化筛选，再用 `HistoryOffset` 和 `FindEntryOffset` 定位时间点与文件。定位与列表排序必须一致。
- 主窗口和搜索共用打开逻辑。先检查 `IsBlockedPreviewExtension`，再由 `PreparePreview` 经 `Export` 生成只读副本。提权时经 Explorer 交给桌面打开。保留静默任务 350 ms 进度延迟和失败反馈。启动时 `CleanPreviews` 按一天时限、身份和只读状态清理。禁止把仓库对象直接交给外部应用。
- `Export` 指定独立输出目录时复制，冲突只允许跳过或保留两份。输出为 `null` 时执行校验。时间轴和异常日志都能触发完整性检查。改动时核对部分成功提示、数量、目标路径和取消反馈。

## 后台进程与界面

- 主窗口关闭后托盘继续运行。手动和定时任务共用 `Program.Execute` 的互斥、暂停、取消、进度和收尾。`Schedule` 在无计划、仅恢复、手动模式、暂停或忙碌时不安排定时器。每日计划用本地时间，失败退避为 5、15、60 分钟。唤醒时已错过的任务延后 30 秒。
- 备份总进度按文件数显示，已处理数包括新复制、复用、沿用旧版本和因文件异常跳过的项。当前文件进度单独显示文件名、百分比与速度。任务栏同步总进度，预扫描使用不确定状态。保留 `EngineProgress.Scanning` 与 `Finalizing`，文件计数到 100% 后仍须等待快照提交成功才能报告备份完成。
- `Apply` 先保存计划并调度，再同步登录自启。同步失败应说明设置已保存。`SyncStartup` 通常使用当前用户 Run 项和 `--tray`。开启自启及 VSS 且已经提权时，改用 `schtasks.exe` 注册 `ReFilesForWindows` 高权限登录任务。调整时检查普通与提权模式切换、关闭自启、卸载及权限不足时的残留。
- `%LOCALAPPDATA%\TimeBackup` 存放 `settings-v3.json`、`runs-v3.jsonl`、`paused-v3`、`language-v3`、`theme-v3`、`source-order-v1.json`。本机运行记录与仓库快照异常分开维护。预览位于 `%TEMP%\ReFilesForWindows-Preview`。不要提交配置、私有路径、日志、数据库或打包产物。
- 用户文案使用 `L10n.T` 和现有语言切换机制，异常类型同步检查英文映射。共用控件样式（含 `TabControl`、`TabItem`、`RadioButton` 等）统一放入 `ThemeResources.xaml`，避免弹窗在深色模式下退回 WPF 默认浅色模板。检查浅色、深色、跟随系统、英文长文本、空提示命中测试、像素滚动和大列表虚拟化。关闭窗口释放绑定和事件订阅，保留 `TrimMemoryIfBackground` 的触发条件。大批量 I/O 不进入 UI 线程。

## 验证与交付

在 Windows 本地 NTFS 环境使用 .NET 10 SDK x64 和 PowerShell 7。按任务选择验证。文档改动核对引用与差异。代码改动先编译，核心行为改动运行可执行回归。

```powershell
dotnet build WindowsTimeMachine.slnx -c Release
dotnet tests/bin/Release/net10.0-windows/Tests.dll
```

`tests/Program.cs` 在临时目录创建 `TimeBackupTest_` 前缀的独立目录。测试需要可用空间及硬链接、NTFS 目录联接权限。追加 `--day` 会把无变化循环扩展到 96 轮。大规模测量另见 [性能复测](docs/benchmarks.md)。不要用常规回归推断真实 VSS、长期驻留、百万文件或百 GB 负载已经通过。

| 改动范围 | 至少核对 |
| --- | --- |
| 扫描和预检 | 来源根联接被拒绝，内部联接静默跳过且不产生异常或时间轴假变化。覆盖有无配额、三类排除规则、锁定文件及正常文件取回 |
| 双进度 | 核对预扫描、处理、提交、暂停和取消。排除项不计入总数，任务栏跟随总进度，处理到 100% 时仍区分提交状态 |
| 存储和淘汰 | 取消后旧版本可读，断点损坏能重写，共享对象未提前删除，重放后逐来源时间轴和异常一致 |
| 仅恢复 | 无效仓库和身份不匹配时拒绝打开。空来源无法启动备份，历史仍可浏览、搜索、校验和取回，缺失索引可安全重建 |
| 迁移 | 新库可重建和取回，旧库仍可读，失败不切换计划，不误删并发写入的文件 |
| 搜索和预览 | 同名跨路径、内容回退、仅命名流变化、跨页定位、停备来源、受限扩展名、预览清理 |
| 托盘和界面 | 切换来源时慢查询晚返回、关闭重开、暂停恢复、语言主题切换、定时与手动反馈 |

`./build.ps1` 生成自包含免安装版。`-Test` 运行回归后**继续打包**，`-Installer` 还需 Inno Setup 6，`-FrameworkDependent` 的免安装版依赖目标机 .NET 10 Desktop Runtime x64。首次发布可能从 NuGet 官方源还原运行时。不要覆盖用户正在运行的 `artifacts/` 产物。安装脚本会调用 `taskkill /F`，不要在真实备份运行时试装。

## 发版与 GitHub Release 流程

仅在获用户明确授权发版时执行。普通 push/PR 仅触发 `Windows` CI；正式 Release 由推送 `v*` 标签自动触发 `.github/workflows/release.yml` 在 GitHub Actions（`windows-latest`）构建、测试并发布。

### 1. 同步版本号与文档

同步以下位置的目标版本号或发布说明：

1. `src/TimeBackup.csproj`：`<Version>`
2. `build.ps1`：默认 `$version`
3. `installer/ReFilesForWindows.iss`：`#define AppVersion`（**必须保持 UTF-8 with BOM**，否则中文安装向导会乱码）
4. `.github/workflows/windows.yml`：上传产物路径中的版本号
5. `.github/workflows/release.yml`：`### 本版本亮点 / What's New in $tag` 区块的当前版本更新说明
6. `CHANGELOG.md`、`README.md`、`README.en.md`、`docs/guide.md`

### 2. 发版前静态检查（防 CI 失败）

- **PowerShell 字符串转义陷阱**：`.github/workflows/release.yml` 使用 `shell: pwsh`。双引号字符串中**禁止写 `\"`**（PowerShell 的转义符是反引号 `` ` ``，不是 `\`），英文引号直接写单引号 `'...'` 或 `` `" ``；字面 `$`（如 `~$*`）必须转义为 `` `$ ``，字面反引号必须双写为 `` `` ``。
- **校验 `release.yml` 语法与 `.iss` BOM**：改完上述文件后、提交推送前，在本地执行校验：
  - 使用 `[System.Management.Automation.Language.Parser]::ParseInput` 检查 `.github/workflows/release.yml` 中每段 `run: |` 的 PowerShell 脚本，确认语法错误数为 `0`。
  - 检查 `installer/ReFilesForWindows.iss` 前 3 字节为 `0xEF 0xBB 0xBF`（UTF-8 BOM）。

### 3. 本地测试与打包

1. 确认本次要生成或覆盖的产物没有运行。已有旧版本可保留。
2. 运行 `./build.ps1 -Test -Installer`，确认构建和回归测试通过，并核对 `artifacts/` 中本次版本的 `ReFilesForWindows-<ver>-免安装版.exe` 与 `ReFilesForWindows-<ver>-安装版.exe`。

### 4. 提交、打标签与推送

1. 检查 `git status --short --branch` 与 `git diff --stat`，确认未混入 `artifacts/` 或本机私有文件。
2. 提交到 `main` 并打标签，**同时推送分支和标签**（漏推任一都会导致远端版本不一致或不触发 Release）：

```powershell
git commit -m "发布 v<ver>：<简要说明>"
git tag v<ver>
git push origin main
git push origin refs/tags/v<ver>
```

### 5. 若 `Release` 工作流失败，修复并重新触发

- 先核对失败步骤、运行对应的提交 SHA，以及同名 Release 是否存在、是否公开、附件是否齐全。
- 同一提交上的临时失败，可在确认没有同名 Release 冲突后重跑失败的工作流。需要变更源码或构建脚本时，重跑旧标签仍会构建该标签原来的提交。
- 保留已公开的标签和附件。已有公开版本需要更正时，按新版本发布。若未公开的发布确需移动标签、删除残缺 Release 或替换附件，先取得具体授权。

### 6. 发布后验收

等待 GitHub Actions 运行结束，核对以下项目后再宣告发布成功：

- `Release` 工作流（对应 `v<ver>` 最新提交 SHA）与 `Windows` 工作流均为 `completed / success`。
- GitHub `releases/tag/v<ver>` 已公开（非 Draft），且完整包含 3 个附件：`ReFilesForWindows-<ver>-Setup-win-x64.exe`、`ReFilesForWindows-<ver>-Portable-win-x64.exe`、`SHA256SUMS.txt`。

交付时说明实际修改、验证结果和未验证项。区分源码核对、编译、回归、真实运行和已发布状态。
