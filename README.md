<img src="src/ReFilesForWindowns.png" width="72" alt="蓝底红色 R 图标">

# ReFilesForWindows

Windows 11 上的本地文件夹备份工具。选好文件夹和备份位置后，程序可以在托盘里定时备份。需要旧文件时，沿时间轴找到那一版，复制到新位置即可。

**0.3.0 开发版** · Windows 11 x64 · .NET 10 WPF · SQLite · [MIT](LICENSE)

![时间轴、文件列表和备份来源，界面使用示例数据](docs/preview.png)

*界面使用示例数据。应用窗口和可执行文件沿用 ReFilesForWindowns 这一拼写。*

## 如何找回早上的表格

假设 8 点保存的 Excel 只有一行，9 点又加了一行。只要两次修改之间有一次成功备份，且该时间点仍然保留，下午就可以取出只有一行的版本。

1. 在右侧选择第二次修改前的时间点，左侧选择表格所在的来源。
2. 进入对应目录，勾选表格，点击「复制到…」，选择独立目录。
3. 打开副本核对内容。当前表格仍然保留两行。

## 从源码运行

安装 [.NET 10 SDK x64](https://dotnet.microsoft.com/download/dotnet/10.0) 和 [PowerShell 7](https://learn.microsoft.com/powershell/scripting/install/installing-powershell-on-windows)。构建脚本使用默认安装目录下的 SDK。

```powershell
git clone https://github.com/Echo65213/ReFilesForWindows.git
cd ReFilesForWindows
./build.ps1 -Test
./artifacts/ReFilesForWindowns.exe
```

`-Test` 会运行隔离回归测试，省略它即可只构建和打包。单文件 EXE 依赖 **.NET 10 Desktop Runtime x64**。SQLite 使用 Windows 自带的 `winsqlite3.dll`，无需安装数据库服务。

## 第一次备份

- 在设置中添加本地 NTFS 文件夹，选一个专用的 NTFS 空目录作为目标，建议放在另一块物理磁盘。
- 选择手动、每 15 / 30 / 60 分钟或每日备份，保存后点击「立即备份」。关闭主窗口后托盘继续运行，退出托盘后定时任务停止。
- 首次完整复制。以后每轮扫描来源，复用未变化的文件，修改后的文件整份保存。大文件支持断点续传。可选轻量、智能和高速模式。
- 空间上限默认 `0`，表示不限。开启后，累计用量超限时自动淘汰最早的时间点。若连最新一份完整备份都放不下，本轮会失败并保留历史。

> **数据安全**　备份以明文保存。请先用样本文件试备份、检查完整性并试取回，重要数据另留独立副本。没有 VSS，正在写入的多个文件无法保证时间一致。备份期间请保存并关闭重要文档。此版本不迁移早期仓库，不提供整机还原。

## 文档

- [操作指南、空间计算和 SQLite 索引重建](docs/guide.md)
- [性能记录与复测方法](docs/benchmarks.md)
- [更新记录](CHANGELOG.md) · [参与开发](CONTRIBUTING.md) · [安全问题](SECURITY.md) · [许可证](LICENSE)
