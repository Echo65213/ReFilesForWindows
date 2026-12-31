<p align="center">
  <img src="src/ReFilesForWindows.png" width="76" alt="ReFilesForWindows icon">
</p>

<h1 align="center">ReFilesForWindows</h1>

<p align="center">
  <a href="README.md">简体中文</a> | <strong>English</strong>
</p>

<p align="center">
  A lightweight, zero-dependency local folder time-machine backup utility for Windows 10 &amp; Windows 11.<br>
  Automatically back up documents, photos, and project directories to another local NTFS drive, browse any point in time, search across all retained versions, and restore safely without overwriting live files.
</p>

<p align="center">
  <strong>1.0.4</strong> · Windows 10 (1809+) / 11 x64 · .NET 10 WPF · Native Windows SQLite (Zero NuGet deps) · <a href="LICENSE">MIT</a>
</p>

<p align="center">
  <a href="#screenshots">Screenshots</a> ·
  <a href="#key-features">Features</a> ·
  <a href="#first-backup">First Backup</a> ·
  <a href="#restoring--previewing-versions">Restore &amp; Preview</a> ·
  <a href="#global-search--shortcuts">Search &amp; Shortcuts</a> ·
  <a href="#locked-files--optional-vss">Locked Files &amp; VSS</a> ·
  <a href="#space-management--migration">Quota &amp; Migration</a> ·
  <a href="#faq">FAQ</a> ·
  <a href="#build--package-from-source">Build</a>
</p>

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/preview-dark.png">
    <img src="docs/preview.png" alt="ReFilesForWindows main window showing backup sources on the left, file list in the center, and timeline on the right">
  </picture>
</p>

<p align="center"><em>Screenshots use sample data. Both the app UI and installer support English &amp; Simplified Chinese plus Light / Dark / System themes with instant switching.</em></p>

---

## Key Features

| What you need | How ReFilesForWindows handles it |
| --- | --- |
| **Multi-folder unified backup** | Protect multiple local NTFS source folders in one dedicated repository on another drive. Browse every snapshot with its exact folder hierarchy, including empty folders and NTFS alternate data streams. |
| **Quiet tray scheduling** | Runs unobtrusively in the system tray (automatically releasing UI allocations and trimming idle working set when closed to tray) on a 15-min, 30-min, hourly, daily, or manual schedule—never conflicting with manual runs. |
| **Per-source smart timeline** | Selecting a folder on the left filters the timeline to that source; **Changes only** (on by default) jumps straight to snapshots where that specific folder changed. Removed sources with retained history are marked **Stopped** and can be hidden. |
| **Drag to reorder folders** | Drag a sidebar folder to the blue line and release to save the order locally. Move near the edges to scroll or press Esc to cancel. Your backup schedule and source list stay unchanged. |
| **Direct preview & safe restore** | Single-click to highlight, checkboxes for independent multi-select, and double-click (or `Enter`) to open a verified **read-only temporary copy** in Windows' default app. Restores always copy to a separate folder without touching live files. |
| **Global cross-snapshot search** | Search by filename across all sources and retained snapshots (Unicode case-insensitive, source filter, exact filename toggle), merging consecutive identical versions—with non-closing **Open** preview and **Show in Timeline** jump. |
| **Fast incremental + verified cache** | Copies full files on first run and reuses unchanged files afterward. SQLite's NTFS-change-keyed `verified` cache accelerates routine runs across all file sizes while staggering SHA-256 spot rechecks over 7–28 days against silent bit rot. |
| **Single-file fault isolation** | Exclusively locked, permission-denied, or continuously written files are briefly retried and isolated: existing files carry forward their last valid version (never misclassified as deleted), while brand-new unreadable files are skipped and logged in SQLite. |
| **Optional native Windows VSS** | Built-in native `vssapi.dll` non-persistent shadow copy support (Administrator required) for backing up files currently in use, paired with UAC-free elevated logon auto-start via Windows Task Scheduler. |
| **Pre-filled smart exclusions** | Ships with 70+ sensible defaults (temp downloads, Office/CAD locks, dev/IDE caches like `node_modules/`, `target/`, `out/`, `__pycache__/`, and media render caches), editable one by one in a dedicated dialog and compiled for O(1) scan matching. |
| **Quota pruning & safe migration** | Optional GiB quota prunes oldest snapshots while keeping shared objects referenced by newer snapshots. Click **Migrate…** in Settings to move and re-verify your entire repository onto a larger NTFS drive while keeping the original intact. |
| **Bilingual UI & Dark Mode** | Automatically follows Windows UI language (English / Simplified Chinese) and Light / Dark theme (including native DWM dark title bars), with instant switching in Settings. |

## Screenshots

| Light Mode Main Window | Dark Mode Main Window |
| :---: | :---: |
| ![Light mode main window](docs/preview.png) | ![Dark mode main window](docs/preview-dark.png) |

| Global Search (Source Filter, Preview & Show in Timeline) | Settings Dialog (Sources, Exclusions, Theme & VSS) |
| :---: | :---: |
| ![Global search dialog](docs/search.png) | ![Dark mode settings dialog](docs/settings-dark.png) |

## First Backup

Requires **Windows 10 (1809 or later) or Windows 11 x64** and local NTFS volumes. GitHub Releases ship two self-contained executables that bundle the .NET 10 runtime—no separate runtime install needed:

- **Standard Installer (Recommended)**: `ReFilesForWindows-1.0.4-Setup-win-x64.exe` (local build: `ReFilesForWindows-1.0.4-安装版.exe`)
- **Portable Single-File Edition**: `ReFilesForWindows-1.0.4-Portable-win-x64.exe` (local build: `ReFilesForWindows-1.0.4-免安装版.exe`)

> **Windows SmartScreen Notice**: ReFilesForWindows is a free, open-source personal project without a commercial code-signing certificate. When launching a newly downloaded release from a browser, Windows SmartScreen may show a "Windows protected your PC" warning. Verify the file hash against `SHA256SUMS.txt` on the Releases page, then click **More info → Run anyway** (or right-click → **Properties** → check **Unblock**)—or build locally from source with `./build.ps1`.

1. **Add source folders.** Open **Settings**, click **＋ Add Folders** in the left **Source Folders** panel, and pick one or more non-overlapping local NTFS directories (e.g., `D:\Documents`, `D:\Photos`). Removing a source stops future backups while retaining all earlier snapshots.
2. **Choose destination & schedule.** On the right panel, select a dedicated empty NTFS folder on another physical drive (e.g., `E:\ReFiles`), and configure frequency, speed mode, optional quota, exclusions, language/theme, and optional VSS.
3. **Create your first snapshot.** Click **Save Settings** → **Back Up Now**. Once finished, browse your new snapshot in the timeline.
4. **Verify a restore.** Check or right-click a sample file and choose **Copy to…** to export it to a separate directory (e.g., `D:\RestoreTest`), then open the copy to confirm.

Closing the main window keeps ReFilesForWindows running quietly in the system tray. Right-click the tray icon to open the window, back up now, inspect logs, pause/resume, or exit.

## Restoring & Previewing Versions

### Browse along the timeline

Suppose you save a spreadsheet at 08:00 and overwrite it by mistake at 09:00:

| Time | Action | Available in snapshots |
| --- | --- | --- |
| 08:00 | Save row 1 | Waiting for next backup |
| 08:15 | Backup succeeds | Workbook with row 1 |
| 09:00 | Add row 2 and save | Current file has 2 rows |
| 09:15 | Backup succeeds | Newer 2-row version + retained 08:15 version |

1. Pick the folder on the left and select **08:15** on the right timeline (**Changes only** skips unchanged rounds for that folder).
2. Single-click highlights a row, left checkboxes independently multi-select items, and clicking column headers sorts by Name, Modified, or Size.
3. Click **Copy to…** (or right-click) and choose a separate destination folder. On name conflicts, **Yes** keeps both with auto-numbering (`Report (2).xlsx`), and **No** skips existing items. Live files and repository objects are never modified.

### Open a historical read-only copy

**Double-click** any file in the timeline or global search results (or select and press `Enter`, or right-click → **Open**) to verify the stored object and launch a **read-only temporary copy** in Windows' default app. Use **Save As** to keep edits. Copies older than one day are cleaned up on startup (and immediately on launch failure). Executables, scripts, shortcuts, and disk images (`.exe`, `.ps1`, `.bat`, `.iso`, `.msix`, etc.) are blocked from direct preview—use **Copy to…** first.

## Global Search & Shortcuts

Type a filename keyword in the top search bar (or press `Ctrl + K`) and press Enter to search across **all sources and all retained snapshots**:

- Filter by a specific backup folder using the dropdown, or toggle **Exact filename** for exact matches.
- Consecutive snapshots with identical content (SHA-256 + NTFS streams) at the same path collapse into the most recent timestamp; edits, delete-and-recreate, and rollbacks appear separately.
- Click **Open** to preview and compare versions without closing Search, or **Show in Timeline** to jump directly to that snapshot, directory page, and file in the main window.

### Keyboard Shortcuts

| Shortcut | Action |
| --- | --- |
| `Ctrl + K` / `Ctrl + Shift + F` | Focus Global Search bar |
| `Ctrl + F` | Focus current-folder Filter box |
| `F5` | Refresh timeline and disk usage |
| `F1` | Open built-in Help |
| `Space` | Check / uncheck the highlighted row |
| `Enter` | Enter folder or open verified read-only copy |
| `Alt + ←` / `Backspace` / Mouse Back | Navigate up one folder |
| `Delete` | Remove selected items in Settings or Exclusion Rules |
| `Esc` | Close Help, Logs, or Exclusion Rules dialogs |

## Locked Files & Optional VSS

### Single-File Fault Isolation (Enabled by Default)

During background scheduled runs, individual files may be actively downloading or exclusively locked. ReFilesForWindows briefly retries each affected file; if it remains unreadable:

- **Previously backed-up files** carry forward their last valid version—**never misclassified as deleted** and protected from premature quota pruning.
- **Brand-new unreadable files** are skipped and logged in SQLite (`issues.jsonl` + `issues` table, preserved across index rebuilds).
- **Hard safety boundaries**: Unreadable folders, corrupted historical objects, disconnected backup drives, or out-of-space conditions abort and roll back the round to prevent silent omissions.

Timeline dots show **green** (full success) and **orange** (partial update). **Red** failure records are stored locally in `%LOCALAPPDATA%\TimeBackup\runs-v3.jsonl` so you can still inspect failure reasons in **Logs** even when the backup drive is offline.

### Optional Windows Volume Shadow Copy (VSS)

To back up files currently held open by other apps, enable **Enable Windows Volume Shadow Copy (VSS)** in Settings (or click the one-click Admin restart banner in the main window):

- Uses native Windows `vssapi.dll` non-persistent shadow copy sets (released automatically on completion or abort). Missing admin rights or snapshot failures report an explicit error instead of silently falling back.
- **UAC-free elevated auto-start**: Enabling both **Start automatically at Windows sign-in** and **VSS** while running as Administrator registers an elevated Windows Task Scheduler logon task so future logins launch straight into the tray with VSS ready—no UAC prompt on sign-in. Disabling either option or uninstalling removes the task automatically.
- Note: VSS snapshots on-disk state and cannot capture unsaved data existing only in application memory.

## Incremental Backup, Performance & Verification

| Performance Mode | Target Throughput | Best For |
| --- | --- | --- |
| **Light** | Up to 16 MiB/s | Video calls, editing, or heavy disk workloads |
| **Smart (Default)** | 64 MiB/s active, 160 MiB/s after 90s idle | Everyday quiet background backups |
| **Fast** | Up to 320 MiB/s | Initial full backups or bulk copies while idle |

- **Resumable large-file transfers**: Files 64 MiB and larger flush checkpoints every 64 MiB; interrupted runs verify the written prefix SHA-256 before resuming, and incomplete checkpoints never appear in the timeline.
- **Staggered integrity verification**: Newly stored payloads are read back for SHA-256 verification and recorded in the SQLite `verified` cache. Subsequent incremental reuses skip redundant disk reads while staggering periodic spot rechecks over 7–28 days. Right-click any snapshot in the timeline anytime to run a full read-only SHA-256 verification.
- See [Benchmarks & Reproduction (Chinese)](docs/benchmarks.md) for measured throughput and reproduction scripts.

## Space Management & Migration

- **Storage Cap (GiB)**: `0` means unlimited; decimals supported (min `0.001` GiB). Pruning runs when a new backup commits, removing the oldest snapshots first while retaining shared file objects still referenced by newer snapshots. If even a single full snapshot cannot fit, the run stops without deleting history. Keep extra free disk space for staging, checkpoints, and SQLite WAL logs.
- **Repository Migration**: Running low on space on your backup drive? Click **Migrate…** in Settings and select an empty NTFS folder on a new drive. ReFilesForWindows verifies and copies all objects, NTFS streams, and issue logs, rebuilds and checks the destination SQLite index, switches settings automatically, and **retains the original folder** until you verify everything yourself.

## FAQ

<details>
<summary><strong>1. Why can a "0 new" backup occasionally take a few seconds?</strong></summary>

Routine runs scan source folders to check NTFS file identity, size, and timestamps, skipping disk reads for unchanged historical objects that have a valid SQLite verification record. To detect silent drive corruption, SHA-256 rechecks of stored objects are staggered over 7–28 days—when a batch expires, that round takes a few extra seconds before returning to near-instant speed.
</details>

<details>
<summary><strong>2. Does removing a source folder, upgrading, or uninstalling delete my backups?</strong></summary>

**No.** Removing a source only stops future backups while keeping earlier snapshots intact. Upgrading or uninstalling removes only program binaries and startup entries, never your backup repository. Before upgrading, wait for active tasks to finish and exit the tray icon.
</details>

<details>
<summary><strong>3. What should I know when upgrading from 0.6.3 or 0.7.0 / 0.8.0?</strong></summary>

Exit the previous tray instance first. Upgrades from `0.7.0` / `0.8.0` carry over your plan and repository seamlessly. Upgrading from `0.6.3` triggers a one-time SQLite schema upgrade to version 5 (allow extra free space and use `0.7.0+` afterwards).
</details>

<details>
<summary><strong>4. Why are local NTFS drives required (no network shares or cloud placeholders)?</strong></summary>

ReFilesForWindows relies on NTFS file identity (`VolumeSerial + FileId + ChangeTime`), hard-link checkpoint commits, reparse-point safety boundaries, and NTFS alternate data streams (`Zone.Identifier`) for tamper-resistant incremental verification. Backups are stored unencrypted; protect your backup drive with OS permissions or BitLocker.
</details>

<details>
<summary><strong>5. Why does Windows show a blue "Windows protected your PC" SmartScreen warning on downloaded installers?</strong></summary>

Browsers attach a Mark-of-the-Web (`Zone.Identifier`) stream to downloaded executables. Because this personal open-source project does not purchase a commercial Authenticode code-signing certificate, newly published release hashes do not yet have SmartScreen reputation. You can:
1. Verify the downloaded EXE against `SHA256SUMS.txt` on the GitHub Releases page;
2. Click **More info → Run anyway** (or right-click the file → **Properties** → check **Unblock** before running);
3. Or clone this repository and run `./build.ps1 -Installer` to compile your own local package from source.
</details>

## Build & Package from Source

Install [.NET 10 SDK x64](https://dotnet.microsoft.com/download/dotnet/10.0) and [PowerShell 7](https://learn.microsoft.com/powershell/scripting/install/installing-powershell-on-windows) on Windows. The first self-contained publish downloads Microsoft's official .NET 10 Windows runtime packs from `nuget.org` and caches them locally.

```powershell
git clone https://github.com/Echo65213/ReFilesForWindows.git
cd ReFilesForWindows

# 1. Build & package Portable Single-File Edition (self-contained .NET 10)
./build.ps1

# 2. Run all regression tests and also build the Windows Installer (requires Inno Setup 6)
winget install JRSoftware.InnoSetup
./build.ps1 -Test -Installer

# 3. Compile and run isolated regression tests only
dotnet build WindowsTimeMachine.slnx -c Release
dotnet tests/bin/Release/net10.0-windows/Tests.dll
```

- Run `./build.ps1 -FrameworkDependent` to build a ~1 MB executable when `.NET 10 Desktop Runtime x64` is already installed.
- Uses Windows' built-in `winsqlite3.dll` with **zero third-party NuGet dependencies**.

### Project Structure

| Path | Responsibility |
| --- | --- |
| `Core/` | Backup engine (`Engine.cs`, `LargeFiles.cs`, `NamedStreams.cs`, `Preview.cs`, `ShadowSet.cs`, `Migration.cs`), SQLite catalog & search (`DirectoryIndex.cs`, `HistorySearch.cs`, `Retention.cs`), NTFS identity/exclusions/locking (`Storage.cs`, `TemporaryTree.cs`), and localization (`Localization.cs`) |
| `src/` | WPF main window (`MainWindow`), tray & scheduler (`Program.cs`), settings & exclusion editor (`SettingsDialog`, `ExcludesDialog`), global search (`SearchDialog`), logs (`LogWindow`), built-in help (`HelpWindow`), shared theme & pixel scrolling (`ThemeManager.cs`, `ThemeResources.xaml`, `SmoothScroll.cs`) |
| `tests/` & `bench/` | Isolated temp-directory regression suite and large-file benchmark harness |
| `installer/` | Bilingual (EN / ZH-CN) Inno Setup 6 installer script |

## Documentation

- [Project Optimization Log (Chinese — Full Milestone History)](docs/optimization-log.md)
- [Technical & Operations Guide (Chinese)](docs/guide.md)
- [Benchmarks & Reproduction (Chinese)](docs/benchmarks.md)
- [Changelog](CHANGELOG.md) · [Contributing](CONTRIBUTING.md) · [Security](SECURITY.md) · [License](LICENSE)

## Open Source & Copyright Notice

- This project is open-sourced under the [MIT License](LICENSE) and provided "AS IS", without warranty of any kind.
- This software is a **Vibe Coding (AI-assisted development)** project. **Both the software name and application icon were designed with AI assistance**, with no intention to infringe any trademark, copyright, or other intellectual property rights of any individual, organization, or third-party product.
- If you believe the name, icon, or any part of this project infringes your rights, please contact **zhangfulei6521@163.com** and it will be modified or removed promptly upon verification.
