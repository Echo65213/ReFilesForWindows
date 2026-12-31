# 参与开发

用 Rider 或 Visual Studio 打开 `WindowsTimeMachine.slnx`。安装 .NET 10 SDK x64，在 Windows 本地 NTFS 卷上开发。项目本身无第三方 NuGet 依赖，`NuGet.Config` 仅保留官方 `nuget.org` 用于 `--self-contained` 打包时拉取官方 .NET 10 运行时包。

- `Core/` 负责文件扫描、复制、SQLite 索引、断点和配额。
- `src/` 包含 WPF 界面、托盘和计划任务。
- `tests/` 是可执行回归测试，`bench/` 是独立大文件测试。

提交前运行 `./build.ps1 -Test`。涉及清理、断点或索引的改动，请补充失败场景，核对旧时间点仍可读、共享对象未被提前回收。请使用合成数据和独立目录。

每个 PR 集中处理一项问题，说明复现方法、影响范围、测试结果和未验证项。请勿上传个人配置、真实备份或含私人路径的截图。贡献按 [MIT](LICENSE) 授权。

## 自动同步 Gitee 发行版

GitHub 仓库的 Actions 密钥 `GITEE_TOKEN` 需具备目标 Gitee 仓库的项目写入权限。仅在仓库密钥设置中保存令牌，勿写入 Git 地址、脚本、日志或 Issue。

1. 将发版提交推送到 GitHub 的 `main`，再推送对应的 `v主版本.次版本.修订号` 标签。Release 工作流完成 GitHub 正式发布后调用 Gitee 同步任务。
2. 同步任务下载 GitHub 已发布的两个 EXE 和 `SHA256SUMS.txt`，校验后以非强制方式同步主分支及该标签，创建缺少的 Gitee 发行版、上传附件，再从 Gitee 下载并校验。已有同名附件不会被覆盖。
3. 更新同步脚本或工作流并推送到 `main` 时会核对最新正式版。补发指定版本可打开 [Sync Gitee Release](https://github.com/Echo65213/ReFilesForWindows/actions/workflows/gitee.yml)，选择 **Run workflow** 和 `main`，填写标签。留空时同步最新正式版。

中途失败时先检查 Actions 日志。网络中断后可重跑同步任务，已经发布的 GitHub Release 无需重建。遇到分支分叉、标签冲突或附件校验失败，先核对两端内容，再决定如何处理。
