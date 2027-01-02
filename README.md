<p align="center"><img src="src/ReFilesForWindows.png" width="76" alt="ReFilesForWindows 图标"></p>

<h1 align="center">ReFilesForWindows</h1>

<p align="center"><strong>Windows 下的轻量级「时间机器」（Time Machine for Windows）—— 给本地文件夹一条可以回看的时间轴</strong></p>
<p align="center">类似 macOS Time Machine 体验的 Windows 本地 NTFS 定时增量备份工具：选好工作文档、照片和项目目录，交给托盘自动备份。<br>需要找回旧文件时，选一个时间点，预览或复制当时的版本。</p>

<p align="center">
  <a href="https://github.com/Echo65213/ReFilesForWindows/releases/latest"><strong>⬇ 下载最新版</strong></a> ·
  <a href="#第一次备份">🚀 快速上手</a> ·
  <a href="#界面一览">🖼 界面一览</a> ·
  <a href="README.en.md">English</a>
</p>

<p align="center">Windows 10（1809+）/ Windows 11 x64 · 本地 NTFS · Apache-2.0 开源</p>

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/preview-dark.png">
    <img src="docs/preview.png" alt="主窗口左侧是备份文件夹，中间是文件列表，右侧是时间轴">
  </picture>
</p>

## 下载

| v1.1.3 下载 | 怎么选 |
| --- | --- |
| **安装版** · [下载 EXE](https://github.com/Echo65213/ReFilesForWindows/releases/download/v1.1.3/ReFilesForWindows-1.1.3-Setup-win-x64.exe) | 想通过开始菜单打开、在 Windows 设置中卸载，选这个版本。 |
| **免安装版** · [下载 EXE](https://github.com/Echo65213/ReFilesForWindows/releases/download/v1.1.3/ReFilesForWindows-1.1.3-Portable-win-x64.exe) | 想先试用，或把程序放到自己选的目录，下载单个 EXE 即可运行。 |

两个版本都内置 .NET 10 运行时。升级前等备份结束，从系统托盘退出旧版，再覆盖安装或替换免安装 EXE。打开「设置」，在窗口底部可以看到当前运行的版本。

[所有发行版](https://github.com/Echo65213/ReFilesForWindows/releases) · [SHA-256 校验清单](https://github.com/Echo65213/ReFilesForWindows/releases/download/v1.1.3/SHA256SUMS.txt) · [版本更新记录](CHANGELOG.md)

> [!NOTE]
> 安装包未做代码签名。若 Windows 显示「Windows 已保护你的电脑」，先确认文件来自此仓库的 GitHub Release，再核对 `SHA256SUMS.txt`。具体方法见下方[常见问题](#常见问题)。

## 主要功能

| 功能 | 日常怎么用 |
| --- | --- |
| **🕘 按来源看时间轴** | 左侧选一个文件夹，右侧就显示这个来源的备份记录。「仅看有变化」默认开启，方便跳到有更新的时间点。 |
| **📦 文件级增量备份** | 首次复制完整目录，之后复用未变化的文件。某个大文件有变化时，会为该文件保存一个完整版本。 |
| **⏱ 托盘自动备份** | 每 15 或 30 分钟、每小时、每天指定时间，也可以仅手动备份。关闭窗口后托盘继续工作，支持登录自启、暂停和继续。 |
| **🔎 跨文件夹和时间点搜索** | 输入文件名即可查找仓库中的历史版本。可以按来源筛选，也可以精确匹配完整文件名。同一路径连续相同的版本合并显示。 |
| **📄 打开或复制旧文件** | 双击用 Windows 默认应用打开经校验的只读临时副本。需要把文件带走时，勾选后使用「复制到…」。重装或换电脑后可直接点「从备份盘恢复…」挂载旧盘取回。 |
| **🗂 整理备份来源** | 拖动左侧文件夹可以调整顺序，松手后自动保存，按 Esc 可以取消。移除已有历史的来源会标为「已停备」，可从侧栏隐藏。 |
| **💽 控制空间、迁移仓库** | 给仓库设置 GiB 上限，累计超限时从最早的时间点淘汰。换盘时使用「迁移到…」，复制并校验历史、重建索引。 |
| **⚙ 排除规则、主题与语言** | 支持「文件名（通配符）」（前后缀/路径如 `*.tmp`、`table1.*`、`/mydb/table1.*`）、「文件夹（全局）」（如 `/target/`、`/a/b/`）与「指定路径」三类排除。界面支持双进度条、简体中文、英文和跟随系统的浅色或深色主题。 |

## 第一次备份

1. **添加来源。** 在「设置 → 备份来源」选择要保护的本地 NTFS 文件夹。可同时添加多个目录，来源之间不能互相包含。
2. **选备份位置。** 在另一块物理磁盘上准备一个专用 NTFS 空目录，例如 `E:\ReFiles`。按需设置频率、性能模式和空间上限。
3. **建立第一个时间点。** 保存设置，点击「立即备份」。完成后选中右侧的时间点，查看文件是否齐全。
4. **试着取回一份。** 勾选一个文件，点「复制到…」，选一个独立目录并打开副本确认内容。

## 从时间轴找回一份 Excel

| 时间 | 发生了什么 |
| --- | --- |
| 08:00 | 保存 `报表.xlsx`，里面有一行数据。 |
| 08:15 | 定时备份成功，保存了一行数据的版本。 |
| 09:00 | 在同一文件里添加第二行并保存。 |
| 09:15 | 定时备份成功，生成两行数据的新版本。 |

下午要找回早上的内容，选中来源和 **08:15** 的时间点，再点击「复制到…」。如果忘了文件在哪个目录，按 `Ctrl + K` 搜索 `报表.xlsx`，找到目标版本后点「定位到时间轴」。

> [!TIP]
> 双击适合快速查看。需要继续编辑时，用「复制到…」或在默认应用中「另存为」。遇到同名文件，可以跳过或自动编号保留两份。可执行文件、脚本和磁盘镜像等类型需要先复制，再自行决定是否打开。

## 界面一览

| 全局搜索 | 备份设置 |
| :---: | :---: |
| ![全局搜索窗口，可按来源筛选和定位时间轴](docs/search.png) | ![深色设置窗口，可管理备份来源、计划和卷影快照](docs/settings-dark.png) |
| 按来源查找同名文件和历史版本 | 在一个窗口配置来源、频率、空间上限和 VSS |

[查看浅色主界面](docs/preview.png) · [查看深色主界面](docs/preview-dark.png)

## 后台运行与备份边界

| 性能模式 | 目标速率 | 什么时候用 |
| --- | --- | --- |
| 轻量 | 16 MiB/s | 开会、剪辑或运行其他磁盘密集任务时 |
| 智能（默认） | 活动时 64 MiB/s，空闲时 160 MiB/s | 日常定时备份 |
| 高速 | 320 MiB/s | 空闲时做首次备份或处理大批文件 |

实际速度取决于设备和文件分布。引擎使用流式读写、大文件断点续传和 SHA-256 校验。SQLite 记录时间点、文件版本与校验状态，可以从时间轴右键发起完整性检查。

- **文件占用。** 程序会有限重试。仍读不到时，有历史的文件沿用旧版本，新文件跳过并记入异常日志。需要备份独占打开的文件时，可以用管理员权限开启 VSS。VSS 读取已写入磁盘的内容。
- **链接目录。** 来源内部的符号链接和 NTFS 联接目录会跳过并记录。来源根、目标和仓库路径仍要求通过重解析点检查。网络共享和云同步占位文件不受支持。
- **容量与保留。** 空间上限 `0` 表示不限。清理在备份提交时生效，从最早的时间点开始。仍被新时间点引用的文件会保留。放不下一份完整快照时，本轮会停止。磁盘还要给临时写入和断点留出空间。
- **备份介质。** 仓库内容以明文存储。将备份放到独立物理磁盘可降低单盘故障的风险，也可用本机权限或 BitLocker 保护备份盘。

[技术与操作指南](docs/guide.md) · [性能记录与复测方法](docs/benchmarks.md)

## 常见问题

<details>
<summary><strong>蓝框写着「Windows 已保护你的电脑」，怎么核对下载包？</strong></summary>

在 GitHub Release 下载程序和 `SHA256SUMS.txt`，然后在下载目录运行以下命令。把输出和清单中同名文件的校验值逐字比对。发现不一致时，请重新从发布页下载。

```powershell
Get-FileHash -Algorithm SHA256 -LiteralPath '.\ReFilesForWindows-1.1.3-Setup-win-x64.exe'
```

将示例文件名换成实际下载的文件名。校验值用于确认文件与发布清单一致。需要在本机生成安装包时，也可以按下文从源码构建。

</details>

<details>
<summary><strong>移出来源、升级或卸载后，旧版本还在吗？</strong></summary>

移出来源只停止后续备份。已有快照仍能在时间轴和搜索结果里找到，直至被配额策略淘汰。正常覆盖升级和卸载会保留备份仓库。老版本的 SQLite 索引升级要求见[操作指南](docs/guide.md)。

</details>

<details>
<summary><strong>为什么没有新增文件，备份还是需要时间？</strong></summary>

程序每轮仍需扫描来源目录。历史对象的校验会分散到不同轮次，遇到需要复核的文件时会增加读盘时间。文件数量、目录深度及备份盘速度都会影响这一过程。

</details>

<details>
<summary><strong>有哪些常用快捷键？</strong></summary>

| 快捷键 | 作用 |
| --- | --- |
| `Ctrl + K` / `Ctrl + Shift + F` | 聚焦全局搜索 |
| `Ctrl + F` | 筛选当前目录 |
| `Enter` | 进入文件夹或打开历史副本 |
| `Alt + ←` / `Backspace` / 鼠标后退键 | 返回上一级 |
| `Space` | 勾选或取消勾选 |
| `F5` / `F1` | 刷新时间轴 / 打开使用帮助 |

</details>

## 从源码构建

在 Windows 上准备 .NET 10 SDK x64 和 PowerShell 7。生成安装版还需 Inno Setup 6。自包含打包可从官方 NuGet 源还原运行时，项目使用 WPF 和 Windows 自带的 `winsqlite3.dll`。

```powershell
git clone https://github.com/Echo65213/ReFilesForWindows.git
cd ReFilesForWindows
./build.ps1              # 生成自包含免安装版
./build.ps1 -Test -Installer  # 回归检查，生成免安装版与安装版
```

产物位于 `artifacts/`。在已安装 .NET 10 Desktop Runtime x64 的电脑上，也可用 `./build.ps1 -FrameworkDependent` 生成免安装版。

| 目录 | 职责 |
| --- | --- |
| `src/` | WPF 界面、系统托盘、设置和调度 |
| `Core/` | 备份、时间轴、搜索、取回、VSS、配额和仓库迁移 |
| `tests/` 与 `bench/` | 自动回归检查与容量测试 |
| `installer/` | Inno Setup 安装配置 |

## 项目资料

- [参与开发](CONTRIBUTING.md) · [反馈问题](https://github.com/Echo65213/ReFilesForWindows/issues) · [私下报告安全问题](SECURITY.md)
- [技术与操作指南](docs/guide.md) · [项目优化日志](docs/optimization-log.md) · [更新记录](CHANGELOG.md)

本项目使用 AI 辅助开发，软件名称与图标采用 AI 辅助设计。按 Apache-2.0 许可证发布，项目按原样提供。分发或二次开发请按协议保留来源与版权声明。名称、图标或版权相关问题可联系 `zhangfulei6521@163.com`。[查看许可证](LICENSE) · [来源声明](NOTICE)
