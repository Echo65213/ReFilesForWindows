<img src="src/ReFilesForWindows.png" width="72" alt="Blue rounded square icon with a red letter R">

# ReFilesForWindows

[简体中文](README.md) | **English**

ReFilesForWindows is a local folder time-machine backup utility for Windows 10 and Windows 11. After backing up your documents, photos, and project folders to another drive, you can browse past folder states along a timeline or search across all retained snapshots by filename. Selected versions are restored to a separate directory without modifying your current files.

**0.9.5** · Windows 10 (1809+) / 11 x64 · .NET 10 WPF · SQLite · [MIT](LICENSE)

[First Backup](#first-backup) · [Restoring Previous Versions](#restoring-previous-versions) · [Global Search](#global-search) · [Space Management](#space-management) · [Build & Package](#build--package-from-source)

![Main window showing backup sources on the left, file list in the center, and timeline on the right](docs/preview.png)

*Screenshots use sample data. The application UI and installer support both English and Simplified Chinese (auto-detected from Windows UI language, with instant switching in Settings).*

## Open a historical file

Double-click a file in the timeline or global search results, or select one and press Enter (single-click selects a row cleanly, checkboxes toggle independent multi-select, and opening from Search keeps the search window open so you can compare versions or jump directly to the timeline). The file list also supports right-click → Open. Windows opens a verified, read-only temporary copy in the default app. Use Save As to keep edits. The app cleans up read-only copies older than a day on startup (and immediately on launch failure). Use Copy to… for executables, shortcuts, disk images and certain scripts.

To update from 0.8.0 / 0.7.0, let any active task finish, exit from the tray and run the installer or replace the portable executable. Your plan and existing repository carry over.

## Upgrading from 0.6.3

Exit the old tray process and allow extra space for the one-time SQLite schema upgrade to version 5. Use 0.7.0 or later to access the upgraded repository. The first reuse of older objects requires an extra checksum read.

New payloads are read back and verified with SHA-256. Reuse checks NTFS change metadata and revalidates missing, changed or expired verification records. Rechecks are staggered over 7 to 28 days and run on reuse. Historical snapshots support on-demand verification. Invalid checkpoints may be retained as `.orphan` files in `.resume`.

## Key Features

| What you want to do | How ReFilesForWindows handles it |
| --- | --- |
| Protect multiple folders together | Add multiple local NTFS source folders into one dedicated backup repository. Browse every snapshot with its exact folder structure at that point in time. |
| Back up automatically while working | Runs quietly in the system tray on a 15-minute, 30-minute, hourly, or daily schedule, or on demand. Scheduled and manual runs never conflict. |
| Recover deleted or overwritten files | Pick any snapshot before the deletion or edit and copy a single file, multiple items, or an entire folder tree (including empty folders) to an independent directory. |
| Find a file by name only | Global search scans across all retained snapshots and sources, distinguishes same-named files by original path, and restores any version directly from search results. |
| Avoid redundant writes | Performs a full copy on the first run and reuses unchanged files afterward. Filter the timeline with "Only Changed" to jump straight to snapshots with additions, edits, or deletions. |
| Handle locked or active files safely | Single-file fault isolation with brief automatic retries: if a file remains exclusively locked or continuously modified, existing files keep their last valid historical version (never misclassified as deleted), while brand-new unreadable files are skipped and logged in SQLite. |
| Optional native Windows VSS | Supports opting into native Windows Volume Shadow Copy Service (`vssapi.dll`, off by default, administrator privileges required) to back up in-use files. |
| Exclude temporary or cache files | Pre-filled with sensible defaults covering temp downloads, Office/CAD lock files, common language build/IDE caches (`node_modules/`, `__pycache__/`, `obj/`, `*.pyc`, `*.class`, etc.), and video/photo render caches (`CacheClip/`, `*Previews.lrdata/`, etc.) — editable anytime. |
| Control backup disk usage | Optional GiB quota automatically prunes the oldest snapshots when exceeded while retaining any file objects still referenced by newer snapshots. |
| Verify backup readability | Run read-only integrity verification (SQLite index, delta/issue logs, and full SHA-256 verification of stored files and NTFS streams) from the timeline context menu or the Backup Logs window. |
| Bilingual UI & Dark Mode | Automatically follows your Windows UI language (English / Simplified Chinese) and Light / Dark theme, with instant live switching in Settings (including native dark title bars). |
| Safe repository migration | Outgrowing your backup drive? Click **Migrate…** in Settings to copy all snapshots, NTFS streams, issue logs, and rebuild the SQLite index on a new empty NTFS folder while retaining the original repository. |

## First Backup

Requires **Windows 10 (1809 or later) or Windows 11 x64** (primarily tested on Windows 11 x64). Release packages include both a **Standard Installer** (`ReFilesForWindows-0.9.5-安装版.exe`) and a **Portable Single-File Edition** (`ReFilesForWindows-0.9.5-免安装版.exe`). Both bundle the .NET 10 runtime and work out of the box without installing .NET Desktop Runtime. If you downloaded the source code, follow [Build & Package from Source](#build--package-from-source).

1. **Add or remove sources.** Open **Settings**, click **Add Folder** in the left **Backup Sources** panel, and select local NTFS directories such as `D:\Documents` and `D:\Photos`. Source folders must not overlap each other. Removing a source stops future backups while preserving all previously saved history (stopped sources move to the bottom of the sidebar with a badge and can be hidden).
2. **Choose destination & schedule.** On the right panel, select a dedicated empty NTFS folder on another physical drive (e.g., `E:\ReFiles`), configure schedule, performance mode, optional space quota, exclusion rules, and optional VSS. The destination must not overlap any source.
3. **Auto-start & tray mode.** For daily work, "Every 15 minutes" with "Smart" speed is a good starting point. Enabling auto-start launches the app into the system tray on sign-in.
4. **Create your first snapshot.** Click **Save Settings** → **Back Up Now**. A live progress bar tracks the run (and mirrors progress onto the Windows taskbar icon).
5. **Test a restore.** Right-click or check a sample file and copy it to a separate directory (e.g., `D:\RestoreTest`), then open the copy to verify. To verify an entire snapshot, right-click any timeline entry or use **Verify Selected Snapshot** in the **Logs** window.

Closing the main window keeps the app running in the system tray. Right-click the tray icon to pause, resume, inspect logs, or exit.

## Restoring Previous Versions

### Browse along the timeline

Suppose you write an Excel workbook in the morning and realize in the afternoon you need the version before an edit:

| Time | Action | Available in snapshots |
| --- | --- | --- |
| 08:00 | Save row 1 | Waiting for next backup |
| 08:15 | Backup succeeds | Workbook with row 1 |
| 09:00 | Add row 2 and save | Current file has 2 rows |
| 09:15 | Backup succeeds | Newer 2-row version, plus the retained 08:15 version |

Select **08:15** on the right timeline (toggle **Only Changed** to skip unchanged snapshots), pick the source on the left, sort columns by name/date/size if needed, and copy the file to an independent folder. Your live file remains untouched.

### Name conflicts during restore

- Choose **Yes** to keep both copies with automatic numbering (e.g., `Report (2).xlsx`).
- Choose **No** to skip conflicting items (conflicting folders are skipped as a whole without merging).

## Global Search

Type a filename fragment in the top search bar and press Enter. ReFilesForWindows searches across **all sources and all retained snapshots**.

![Global search dialog matching a.txt across multiple paths and snapshots](docs/search.png)

- Toggle **Exact Filename Match** when searching for an exact name like `a.txt`.
- Consecutive identical snapshots of the same path are collapsed to the most recent timestamp; any change in file contents or NTFS alternate data streams creates a separate entry.
- Hover over any cell to see the full untruncated path or filename, select a row, and click **Copy to…** to restore that exact version.

## Incremental Backup & Performance

Every backup scans the configured sources, reusing unchanged files and storing modified files as new objects. Large files (64 MiB and above) support crash-safe **resumable transfers** flushed in 64 MiB checkpoints with prefix SHA-256 verification.

| Performance Mode | Target Throughput | Best For |
| --- | --- | --- |
| Light | 16 MiB/s | Video calls, editing, or heavy disk workloads |
| Smart | 64 MiB/s active, 160 MiB/s after 90s idle | Everyday background backups |
| High | 320 MiB/s | Initial full backups or bulk copies while idle |

Throughput automatically throttles when system memory or CPU is under pressure. See [Benchmarks & Reproduction](docs/benchmarks.md) for details.

## Space Management

Set **Space Quota** in GiB (decimals allowed; `0` means unlimited). Pruning runs only when a new backup commits:

| Scenario | Behavior |
| --- | --- |
| A single snapshot alone exceeds the quota | Rejects the current run and preserves all existing history |
| Cumulative usage exceeds the quota | Permanently prunes oldest snapshots until within quota |
| Shared files referenced by newer snapshots | Retained on disk until the last referencing snapshot expires |

> **Keep extra free disk space.** The quota tracks logical repository size (stored objects, SQLite pages, and recovery logs). Temporary staging, resume checkpoints, and SQLite WAL files require additional free space on the backup drive.

## Data Safety & Limitations

- Backups are stored unencrypted on local NTFS storage. Protect the backup drive with OS permissions or BitLocker/disk encryption, and keep an independent copy for critical data.
- Supports NTFS alternate data streams (including `Zone.Identifier`); restore files with streams to an NTFS destination.
- **Single-file fault isolation**: Exclusively locked, permission-denied, or continuously written files are retried briefly; if still unreadable, previously backed-up files retain their last valid historical version (protected from deletion and quota pruning), and brand-new unreadable files are skipped and recorded in SQLite (`issues.jsonl` + `issues` table, preserved across index rebuilds). Whole-directory read failures, corrupted historical objects, disconnected backup drives, or out-of-space errors always abort and roll back the round.
- Timeline dots show **green** (complete success) or **orange** (partial update). Open **Logs** to view all runs—including **red** failure records saved locally (`%LOCALAPPDATA%\TimeBackup\runs-v3.jsonl`) so failure reasons remain accessible even when the backup drive is disconnected.
- **Optional native VSS**: Off by default. Uses native `vssapi.dll` non-persistent shadow copy sets (released automatically on completion or abort) and requires running as Administrator. VSS cannot capture unsaved data that exists only in application memory.
- Designed for file and folder recovery, not bare-metal OS imaging. Never manually edit or delete files inside the backup repository directory.
- See [User & Technical Guide (Chinese)](docs/guide.md) for full storage format and SQLite index recovery details.

## Build & Package from Source

Install [.NET 10 SDK x64](https://dotnet.microsoft.com/download/dotnet/10.0) and [PowerShell 7](https://learn.microsoft.com/powershell/scripting/install/installing-powershell-on-windows) on Windows. The first self-contained build downloads Microsoft's official .NET 10 Windows runtime packs from `nuget.org` and caches them locally.

```powershell
git clone https://github.com/Echo65213/ReFilesForWindows.git
cd ReFilesForWindows

# 1. Build & package the Portable Single-File Edition (default, self-contained .NET 10)
./build.ps1

# 2. Run all regression tests and also build the Windows Installer (requires Inno Setup 6)
winget install JRSoftware.InnoSetup
./build.ps1 -Test -Installer

# 3. Launch the portable executable directly
./artifacts/ReFilesForWindows-0.9.5-免安装版.exe
```

- **Portable Single-File Edition**: `artifacts/ReFilesForWindows-0.9.5-免安装版.exe` — self-contained single executable for Windows 10 (1809+) / 11 x64, no .NET runtime installation required. Exit any running tray instance before overwriting with a newer build.
- **Standard Installer**: `artifacts/ReFilesForWindows-0.9.5-安装版.exe` — built with [Inno Setup 6](installer/ReFilesForWindows.iss); bundles .NET 10, supports custom install directory, desktop & Start Menu shortcuts, standard Windows uninstall (preserving user backups and cleaning startup entries), and automatically stops running tray instances during upgrade/uninstall. Every GitHub push also runs the full regression suite and uploads both packages as GitHub Actions artifacts.
- To build a tiny (~1 MB) framework-dependent executable when `.NET 10 Desktop Runtime x64` is already installed, run `./build.ps1 -FrameworkDependent`.
- Uses Windows' built-in `winsqlite3.dll` with zero third-party NuGet package dependencies.

## Documentation

- [User & Technical Guide (Chinese)](docs/guide.md)
- [Benchmarks & Reproduction (Chinese)](docs/benchmarks.md)
- [Changelog](CHANGELOG.md) · [Contributing](CONTRIBUTING.md) · [Security](SECURITY.md) · [License](LICENSE)

## Open Source & Copyright Notice

- This project is open-sourced under the [MIT License](LICENSE) and provided "AS IS", without warranty of any kind.
- This software is a **Vibe Coding (AI-assisted development)** project. **Both the software name and application icon were designed with AI assistance**, with no intention to infringe any trademark, copyright, or other intellectual property rights of any individual, organization, or third-party product.
- If you believe the name, icon, or any part of this project infringes your rights, please contact **zhangfulei6521@163.com** and it will be modified or removed promptly upon verification.
