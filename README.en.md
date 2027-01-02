<p align="center"><img src="src/ReFilesForWindows.png" width="76" alt="ReFilesForWindows icon"></p>

<h1 align="center">ReFilesForWindows</h1>

<p align="center"><strong>A lightweight Time Machine-style backup timeline for your Windows folders</strong></p>
<p align="center">A Windows Time Machine alternative for local NTFS folders: pick the folders that hold your documents, photos, and projects, and let the tray app run incremental backups on a schedule.<br>When you need an older file, pick a point in time and open or copy that version.</p>

<p align="center">
  <a href="https://github.com/Echo65213/ReFilesForWindows/releases/latest"><strong>⬇ Download the latest release</strong></a> ·
  <a href="#first-backup">🚀 Quick start</a> ·
  <a href="#screenshots">🖼 Screenshots</a> ·
  <a href="README.md">简体中文</a>
</p>

<p align="center">Windows 10 (1809+) / Windows 11 x64 · Local NTFS drives · Apache-2.0 license</p>

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/preview-dark.png">
    <img src="docs/preview.png" alt="Main window with source folders, a file list, and the backup timeline">
  </picture>
</p>

## Download

| v1.1.3 downloads | When to choose it |
| --- | --- |
| **Installer** · [Download EXE](https://github.com/Echo65213/ReFilesForWindows/releases/download/v1.1.3/ReFilesForWindows-1.1.3-Setup-win-x64.exe) | Use the Start menu to open the app and Windows Settings to uninstall it. |
| **Portable** · [Download EXE](https://github.com/Echo65213/ReFilesForWindows/releases/download/v1.1.3/ReFilesForWindows-1.1.3-Portable-win-x64.exe) | Try the app with a single EXE or run it from a folder of your choice. |

Both editions include the .NET 10 runtime. Before upgrading, wait for any backup to finish and exit the old version from the system tray. Then run the new installer or replace the portable EXE. The footer in Settings shows the version currently running.

[All releases](https://github.com/Echo65213/ReFilesForWindows/releases) · [SHA-256 manifest](https://github.com/Echo65213/ReFilesForWindows/releases/download/v1.1.3/SHA256SUMS.txt) · [Changelog](CHANGELOG.md)

> [!NOTE]
> The release binaries are unsigned. If Windows shows “Windows protected your PC,” confirm that the download came from this repository's GitHub Release and compare it against `SHA256SUMS.txt`. See the [FAQ](#faq) for the verification command.

## Key features

| Feature | How you use it |
| --- | --- |
| **🕘 Timeline per source** | Choose a folder on the left to see its snapshots on the right. **Changes only** is enabled by default to help you find the backups where that source changed. |
| **📦 File-level incremental backup** | The first backup copies the full folder tree. Subsequent backups reuse unchanged files. A change to a large file creates a new complete version of that file. |
| **⏱ Scheduled backups in the tray** | Back up every 15 or 30 minutes, every hour, daily at a chosen time, or manually. Closing the window leaves the tray running. Sign-in launch, pause, and resume are available. |
| **🔎 Search across folders and snapshots** | Find a file by name across retained history. Narrow the search to a source or match the full filename. Consecutive identical versions at the same path appear once. |
| **📄 Open or copy an older file** | Double-click to open a verified read-only copy in the Windows default app. Use **Copy to…** to keep a separate copy, or **Restore from Backup Drive…** on a new PC to mount an existing drive right away. |
| **🗂 Organize sources** | Drag folders in the sidebar to reorder them. Release to save the display order or press Esc to cancel. Removed sources with retained history are marked **Stopped** and can be hidden. |
| **💽 Set a storage cap and migrate** | Set a quota in GiB to prune the oldest snapshots when needed. Use **Migrate…** to copy and verify the repository and rebuild its index on a new drive. |
| **⚙ Exclusions, themes, and language** | Split into File Wildcards (`*.tmp`, `table1.*`, `/mydb/table1.*`), Global Folders (`/target/`, `/a/b/`), and Specific Paths picked in File Explorer. Supports dual progress bars, Simplified Chinese or English, and Light, Dark, or the Windows theme. |

## First backup

1. **Add source folders.** In **Settings → Source Folders**, choose one or more folders on local NTFS drives. Choose sources that do not contain one another.
2. **Pick a destination.** Create a dedicated empty NTFS directory on another physical drive, such as `E:\ReFiles`. Choose a schedule, speed mode, and optional storage cap.
3. **Make the first snapshot.** Save the plan and click **Back Up Now**. When the backup finishes, select its entry on the timeline and check the file list.
4. **Try getting a file back.** Select a file, use **Copy to…** to save it to a separate folder, and open the copy to confirm its contents.

## Get back an older Excel file

| Time | What happened |
| --- | --- |
| 08:00 | You saved `report.xlsx` with one row of data. |
| 08:15 | The scheduled backup captured the one-row version. |
| 09:00 | You added a second row and saved the same file. |
| 09:15 | The next backup captured the two-row version. |

Later that day, choose the source folder and the **08:15** snapshot, then use **Copy to…**. If you forgot where the file lives, press `Ctrl + K`, search for `report.xlsx`, and choose **Show in Timeline** on the version you want.

> [!TIP]
> Double-click for a quick look. To keep editing, use **Copy to…** or **Save As** in the default app. If a destination file already has the same name, you can skip it or keep both with a numbered copy. Executables, scripts, and disk images must be copied out first.

## Screenshots

| Global search | Backup settings |
| :---: | :---: |
| ![Search results with a source selector and Show in Timeline action](docs/search.png) | ![Dark settings window showing source folders, schedule, and VSS](docs/settings-dark.png) |
| Find past versions and jump to their snapshots | Manage sources, schedule, storage cap, and VSS in one window |

[Light main window](docs/preview.png) · [Dark main window](docs/preview-dark.png)

## Background operation and backup limits

| Speed mode | Target rate | When to use it |
| --- | --- | --- |
| Light | 16 MiB/s | During calls, editing, or other disk-heavy work |
| Smart (default) | 64 MiB/s while active, 160 MiB/s when idle | Routine scheduled backups |
| Fast | 320 MiB/s | Initial backups or large batches while the PC is idle |

Actual throughput varies with your hardware and files. The engine uses streaming I/O, resumable large-file writes, and SHA-256 verification. SQLite tracks snapshots, file versions, and verification state. To verify a snapshot, use its timeline context menu.

- **Files in use.** The app retries briefly. If a file is still unreadable, the backup carries forward a previously saved version when available. New unreadable files are skipped and recorded. Enable VSS as administrator to capture on-disk content from exclusively locked files.
- **Linked folders.** Directory symlinks and NTFS junctions inside a source are skipped and recorded. Source roots, destination and repository paths must pass reparse-point checks. Network shares and cloud-only placeholders are unsupported.
- **Storage and retention.** A quota of `0` means unlimited. Pruning starts with the oldest snapshots when a backup commits. Objects referenced by newer snapshots are retained. The run stops if a full snapshot cannot fit. Leave disk space for temporary writes and resumable copies.
- **Backup drives.** Repository files are stored unencrypted. Keeping the backup on a separate physical drive reduces single-drive failure risk. Windows permissions or BitLocker can protect the backup drive.

[Technical and user guide (Chinese)](docs/guide.md) · [Benchmarks and reproduction steps (Chinese)](docs/benchmarks.md)

## FAQ

<details>
<summary><strong>How do I verify my download if Windows shows “Windows protected your PC”?</strong></summary>

Download the app and `SHA256SUMS.txt` from the GitHub Release. Run this command in your download folder and compare the output with the checksum next to the matching filename in the manifest. If the hashes differ, download the file again from the release page.

```powershell
Get-FileHash -Algorithm SHA256 -LiteralPath '.\ReFilesForWindows-1.1.3-Setup-win-x64.exe'
```

Replace the example filename with the file you downloaded. A matching checksum confirms the file matches the release manifest. You can also build the installer locally using the instructions below.

</details>

<details>
<summary><strong>Do older versions survive source removal, upgrades, and uninstallation?</strong></summary>

Removing a source stops future backups of that folder. Retained snapshots remain accessible from the timeline and from search until pruned by the quota policy. The backup repository is preserved when upgrading or uninstalling. See the [guide](docs/guide.md) for index upgrade details when coming from an older version.

</details>

<details>
<summary><strong>Why does a backup with zero new files still take time?</strong></summary>

Each run scans the source directories. Verification of stored objects is spread across runs, so a run can take longer when some objects are due for rechecking. File count, folder depth, and disk speed also matter.

</details>

<details>
<summary><strong>Which keyboard shortcuts are available?</strong></summary>

| Shortcut | Action |
| --- | --- |
| `Ctrl + K` / `Ctrl + Shift + F` | Focus global search |
| `Ctrl + F` | Filter the current folder |
| `Enter` | Enter a folder or open a historical copy |
| `Alt + ←` / `Backspace` / mouse Back button | Go to the parent folder |
| `Space` | Toggle the selected row's checkbox |
| `F5` / `F1` | Refresh the timeline / open built-in help |

</details>

## Build from source

Use .NET 10 SDK x64 and PowerShell 7 on Windows. Inno Setup 6 is needed for the installer. Self-contained packaging can restore Microsoft runtime packs from NuGet. The app uses WPF and the Windows-provided `winsqlite3.dll`.

```powershell
git clone https://github.com/Echo65213/ReFilesForWindows.git
cd ReFilesForWindows
./build.ps1              # Build a self-contained portable EXE
./build.ps1 -Test -Installer  # Run regression checks and build both editions
```

Output goes to `artifacts/`. Use `./build.ps1 -FrameworkDependent` to build a portable edition for PCs with the .NET 10 Desktop Runtime x64 already installed.

| Directory | Responsibility |
| --- | --- |
| `src/` | WPF UI, system tray, settings, and scheduling |
| `Core/` | Backup, timeline, search, export, VSS, quotas, and migration |
| `tests/` and `bench/` | Regression checks and capacity benchmarks |
| `installer/` | Inno Setup configuration |

## Project resources

- [Contribute](CONTRIBUTING.md) · [Report a bug](https://github.com/Echo65213/ReFilesForWindows/issues) · [Report a security issue privately](SECURITY.md)
- [Technical and user guide](docs/guide.md) · [Development history](docs/optimization-log.md) · [Changelog](CHANGELOG.md)

This project, including its name and icon, was created with AI assistance. It is distributed as is under the Apache-2.0 license; please retain attribution and copyright notices when redistributing or creating derivative works. For questions about the name, icon, or copyright, contact `zhangfulei6521@163.com`. [Read the license](LICENSE) · [NOTICE](NOTICE)
