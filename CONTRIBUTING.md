# 参与开发

用 Rider 或 Visual Studio 打开 `WindowsTimeMachine.slnx`。安装 .NET 10 SDK x64，在 Windows 本地 NTFS 卷上开发。项目本身无第三方 NuGet 依赖，`NuGet.Config` 仅保留官方 `nuget.org` 用于 `--self-contained` 打包时拉取官方 .NET 10 运行时包。

- `Core/` 负责文件扫描、复制、SQLite 索引、断点和配额。
- `src/` 包含 WPF 界面、托盘和计划任务。
- `tests/` 是可执行回归测试，`bench/` 是独立大文件测试。

提交前运行 `./build.ps1 -Test`。涉及清理、断点或索引的改动，请补充失败场景，核对旧时间点仍可读、共享对象未被提前回收。请使用合成数据和独立目录。

每个 PR 集中处理一项问题，说明复现方法、影响范围、测试结果和未验证项。请勿上传个人配置、真实备份或含私人路径的截图。贡献按 [Apache-2.0](LICENSE) 授权。
