<p align="center"><img src="src/ReFilesForWindows.png" width="76" alt="ReFilesForWindows icon"></p>

<h1 align="center">ReFilesForWindows</h1>

<p align="center"><strong>A lightweight, Time Machine-inspired incremental backup timeline for Windows folders</strong></p>
<p align="center">Pick the local NTFS folders that hold your documents, photos, and projects, and let the tray app back them up on a schedule.<br>When you need an older file, pick a point in time to preview a read-only copy or export it to a separate folder.</p>

<p align="center">
  <a href="https://github.com/Echo65213/ReFilesForWindows/releases/latest"><strong>⬇ Download Latest (v1.1.3)</strong></a> ·
  <a href="#key-features">✨ Features</a> ·
  <a href="#first-backup">🚀 Quick Start</a> ·
  <a href="#three-way-exclusion-rules">⚙ Exclusions</a> ·
  <a href="#screenshots">🖼 Screenshots</a> ·
  <a href="README.md">简体中文</a>
</p>

<p align="center">Windows 10 (1809+) / Windows 11 x64 · Local NTFS · Zero external DB services · Apache-2.0</p>

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/preview-dark.png">
    <img src="docs/preview.png" alt="Main window with source folders, a file list, and the backup timeline">
  </picture>
</p>

## Why ReFilesForWindows

Windows File History is fragmented and limited, while full-disk imaging suites often require background services, opaque archive containers, or complex setup. **ReFilesForWindows** focuses on the everyday need to keep **browsable, verifiable point-in-time history for your important local folders**:

- **Zero external dependencies & low background footprint**: Single-process WPF app + system tray using Windows' built-in `winsqlite3.dll` and `vssapi.dll`. Closing the window leaves the tray running quietly and trims background memory.
- **Never overwrites your working files**: Restores always copy to a separate folder. Double-clicking previews a SHA-256-verified read-only copy so your live files and historical objects are never modified in place.
- **Verifiable & recoverable anywhere**: File bodies and NTFS alternate data streams (ADS) are SHA-256 verified. Includes quota-based retention pruning, full repository migration to a new drive, and a **Restore-Only Mode** for mounting an existing backup drive on a new or freshly reinstalled PC.

## Download

| v1.1.3 downloads | When to choose it |
| --- | --- |
| **Installer (Recommended)** · [Download EXE](https://github.com/Echo65213/ReFilesForWindows/releases/download/v1.1.3/ReFilesForWindows-1.1.3-Setup-win-x64.exe) | Bilingual (EN / ZH-CN) Inno Setup wizard with Start menu shortcuts and standard Windows uninstall. Cleans up startup entries on uninstall while **never deleting your backup repository**. |
| **Portable** · [Download EXE](https://github.com/Echo65213/ReFilesForWindows/releases/download/v1.1.3/ReFilesForWindows-1.1.3-Portable-win-x64.exe) | Single self-contained EXE you can place in any folder. Exit the running tray app before replacing the EXE when upgrading. |

Both editions bundle the .NET 10 runtime with no extra prerequisites. Open **Settings** to check the running version in the bottom-left footer.

[All releases](https://github.com/Echo65213/ReFilesForWindows/releases) · [SHA-256 manifest](https://github.com/Echo65213/ReFilesForWindows/releases/download/v1.1.3/SHA256SUMS.txt) · [Changelog](CHANGELOG.md)

> [!NOTE]
> Release binaries are unsigned. If Windows SmartScreen shows “Windows protected your PC,” verify that the file came from this repository's GitHub Release and check `SHA256SUMS.txt` using the command in the [FAQ](#faq).

## Key features

| Area | Highlights |
| --- | --- |
| **🕘 Per-source timeline** | Select a folder on the left to inspect its snapshots on the right. **Changes only** is enabled by default to skip unchanged rounds. Green dots mark full backups; orange dots mark partial updates. |
| **📦 File-level incremental & resume** | Copies the full folder tree once, then reuses unchanged files with zero extra writes (accelerated via NTFS identity + ChangeTime verification cache). Large files (≥ 64 MiB) checkpoint every 64 MiB for resumable uploads, and interrupted staging/resume leftovers are cleaned automatically. |
| **⏱ Tray scheduler** | Run every 15 or 30 minutes, hourly, daily at a chosen hour, or manually. Failed scheduled runs back off at 5 / 15 / 60 minutes; schedules missed during sleep or other active tasks automatically catch up after 30 seconds. |
| **🔎 Global cross-snapshot search** | Press `Ctrl + K` to search filenames across all retained snapshots with optional source filter and exact-name matching. Consecutive identical versions at the same path are collapsed; **Show in Timeline** jumps straight to the matching snapshot and folder. |
| **📄 Verified preview & separate export** | Double-click (or press `Enter`) to open a SHA-256-verified read-only temporary copy in the Windows default app; executables, scripts, and disk images (`.exe`, `.ps1`, `.bat`, `.iso`, etc.) are blocked from direct launch. Checkboxes support independent multi-select for **Copy to…**, with skip or numbered-copy conflict handling. |
| **🔄 Restore-only mode (new PC / OS reinstall)** | Click **Restore from Backup Drive…** to mount an existing backup repository without configuring sources first. Works even if the drive letter changed, automatically rebuilds a missing index from immutable logs, disables writes/schedules, and switches back to normal backups once you add sources in Settings. |
| **🔒 In-use files (Skip / VSS)** | Defaults to **Skip in-use files** (no Administrator required): retries locked or changing files briefly, then carries forward the last valid version for existing files (never treating them as deleted) or skips brand-new unreadable files with detailed logs. Switch to **Enable VSS** when you need to back up exclusively locked files. |
| **💽 Storage cap & drive migration** | Optional GiB quota (`0` = unlimited) prunes oldest snapshots on commit while preserving shared objects still referenced by newer snapshots. **Migrate…** verifies and copies all retained history, streams, and index to a new NTFS drive while leaving the original untouched. |
| **📋 Backup logs & integrity checks** | Open **Backup Logs** from the main window or tray to review run history, durations, and skipped/carried file details (local failure logs remain readable even when the backup drive is disconnected). Trigger full SHA-256 snapshot verification from the timeline context menu or Backup Logs. |
| **🎨 Bilingual UI & adaptive themes** | Instant English / Simplified Chinese switching; Light, Dark, or follow-Windows theme. Dual progress bars (overall file count + current file speed/percent) synced with the Windows taskbar; drag-and-drop source reordering and a **Hide stopped** toggle. |

## First backup

1. **Add source folders.** Open **Settings** and add one or more local NTFS folders under **Source Folders** (multi-select supported; folders must not contain one another).
2. **Pick a dedicated destination.** Create a dedicated empty NTFS folder on another physical drive (for example `E:\ReFiles`), then choose frequency, performance mode, storage cap, exclusion rules, and in-use file handling.
3. **Save and create your first snapshot.** Click **Save Settings**, then **Back Up Now**. Once finished, your first green snapshot appears on the timeline.
4. **Verify restore.** Check any file, click **Copy to…**, export it to a separate directory, and open the copy to confirm its contents.

> [!TIP]
> **Recovering on a new or freshly reinstalled PC**: Click **Restore from Backup Drive…** at the bottom of the main window or Settings to open an existing repository directly in read-only **Restore-Only Mode**—no source setup needed.

## Three-way exclusion rules

Settings and the **Edit Exclusion Rules** dialog split exclusions into three tabs (supporting semicolon batch-add, double-click inline editing, and preserved drafts/filters when switching tabs):

| Category | Scope | Examples | Notes |
| --- | --- | --- | --- |
| **File Wildcards** | Files (case-insensitive, supports `*` and `?`) | Suffix `*.tmp` · prefix `table1.*` / `~$*` · contains `*cache*` · exact `Thumbs.db` · folder-scoped `/mydb/table1.*` / `/src/*.txt` | Includes built-in temp/cache patterns; blocks universal patterns like `*`, `*.*`, `/*/*`, and `/*/*.*` that could empty backups |
| **Global Folders** | Matching folders at any depth across all sources | `/node_modules/`, `/target/`, `/*Cache*/`, nested `/a/b/` (does not skip `/c/b/`) | Defaults cover common dev/build caches (including `/target/`; `/out/` stays opt-in) and media preview caches; slashes are added automatically |
| **Specific Paths** | Only the exact absolute folder paths picked | Selected in File Explorer, e.g. `D:\Projects\Foo\out` | Skips that folder subtree without affecting same-named folders elsewhere |

## Typical workflow: recover an earlier spreadsheet

| Time | What happened |
| --- | --- |
| 08:00 | You saved `report.xlsx` with the original data. |
| 08:15 | The scheduled tray backup captured the 08:00 version. |
| 09:00 | You accidentally deleted a key sheet in `report.xlsx` and saved. |
| 09:15 | The next scheduled backup captured the modified file. |

Later that day, select the source folder and the **08:15** snapshot, double-click to preview, and use **Copy to…** to save a separate copy. If you forgot where the file lives, press `Ctrl + K` to search for `report.xlsx` and click **Show in Timeline**.

## Screenshots

| Global search | Backup settings (Dark mode) |
| :---: | :---: |
| ![Search results with a source selector and Show in Timeline action](docs/search.png) | ![Dark settings window showing source folders, schedule, and VSS](docs/settings-dark.png) |
| Search across all sources and snapshots, then jump to the timeline | Configure sources, schedule, quota, exclusions, and VSS in one place |

[Light main window](docs/preview.png) · [Dark main window](docs/preview-dark.png)

## Background operation and backup limits

| Performance mode | Target rate | Best for |
| --- | --- | --- |
| Light | 16 MiB/s | Video calls, media editing, or other disk-heavy work |
| Smart (default) | 64 MiB/s while active, 160 MiB/s when idle | Everyday scheduled backups |
| Fast | 320 MiB/s | Initial backups or large batches while the PC is idle |

Actual throughput depends on hardware and file layout. The engine uses streaming I/O, pooled buffers, 64 MiB resumable large-file checkpoints, SHA-256 verification, and a SQLite WAL v5 catalog.

- **In-use files & VSS.** **Skip in-use files** is the default and requires no Administrator rights: locked or changing files are retried briefly, then existing files carry forward their previous version while new unreadable files are skipped and logged in **Backup Logs**. Switch to **Enable VSS** (with Administrator elevation) when you need to capture on-disk content of exclusively locked files; with auto-start enabled, ReFilesForWindows registers an elevated logon task so future sign-ins run without UAC prompts.
- **Linked folders & special files.** Directory symlinks and NTFS junctions inside a source are silently and safely skipped (external targets are never traversed, and no spurious warnings or timeline changes are recorded). Source roots, destination, and repository paths strictly reject reparse points. Network shares, sparse/encrypted files, and dehydrated cloud-only placeholders are unsupported.
- **Storage quota & retention.** `0` means unlimited. Pruning runs on commit starting from the oldest snapshot, keeping shared objects referenced by newer snapshots until the last reference expires. If a run or even a single full snapshot cannot fit within the cap, the backup stops safely and keeps existing history. Leave extra free disk space for staging, large-file checkpoints, and SQLite WAL.
- **Storage & privacy.** Historical files are stored unencrypted for straightforward verification and independent recovery. Use a separate physical NTFS drive for hardware resilience, and protect sensitive drives with Windows ACLs or BitLocker.

[Technical and user guide (Chinese)](docs/guide.md) · [Benchmarks and reproduction steps (Chinese)](docs/benchmarks.md)

## FAQ

<details>
<summary><strong>How do I verify my download if Windows shows “Windows protected your PC”?</strong></summary>

Download the release binary and `SHA256SUMS.txt` from GitHub Releases, run the command below in your download folder, and verify that the hash matches the corresponding line in `SHA256SUMS.txt` before clicking **More info → Run anyway**:

```powershell
Get-FileHash -Algorithm SHA256 -LiteralPath '.\ReFilesForWindows-1.1.3-Setup-win-x64.exe'
```

Replace the filename if you downloaded the portable EXE, or build locally from source using the steps below.

</details>

<details>
<summary><strong>Can I still recover files after reinstalling Windows, switching PCs, or changing drive letters?</strong></summary>

Yes. Open ReFilesForWindows on the new system and click **Restore from Backup Drive…** to mount the existing backup folder in **Restore-Only Mode**. Repository verification uses volume/folder identity rather than a hardcoded drive letter, so browsing, global search, integrity verification, and exporting all work even if the drive moves from `E:` to `F:`. A missing SQLite index is rebuilt automatically from the immutable snapshot logs.

</details>

<details>
<summary><strong>Should I choose “Skip in-use files” or “Enable VSS”?</strong></summary>

Keep the default **Skip in-use files** for most workflows: no Administrator prompt is needed, locked files are briefly retried, existing files carry forward their last good version, and details are shown in **Backup Logs** until unlocked on a later round. Choose **Enable VSS** if you regularly need to back up continuously locked local files (such as active local database files or Outlook PST files).

</details>

<details>
<summary><strong>Do older versions survive source removal, upgrades, and uninstallation?</strong></summary>

Yes. Removing a source only stops future backups while retaining its historical snapshots (marked **Stopped** in the sidebar and optionally hidden) until pruned by your quota. Upgrading or uninstalling cleans up the app and startup entries without touching your backup repository.

</details>

<details>
<summary><strong>Why does a backup with zero new files still take time?</strong></summary>

Each run still scans source folders to detect changes, and periodic integrity re-verification of stored objects is staggered across 7–28 days so some runs read due objects for rechecking. File count, folder depth, and drive speed all affect scan duration.

</details>

<details>
<summary><strong>Which keyboard shortcuts are available?</strong></summary>

| Shortcut | Action |
| --- | --- |
| `Ctrl + K` / `Ctrl + Shift + F` | Focus global search |
| `Ctrl + F` | Filter the current folder |
| `Enter` | Enter a folder or open a verified read-only copy |
| `Alt + ←` / `Backspace` / mouse Back button | Go to the parent folder |
| `Space` | Toggle the selected row's checkbox |
| `F5` / `F1` | Refresh the timeline / open built-in help |

</details>

## Build from source

Requires Windows 10/11 x64, **.NET 10 SDK x64**, and **PowerShell 7** (plus **Inno Setup 6** for the installer). Built with WPF and Windows' system `winsqlite3.dll`, with no third-party NuGet business dependencies (self-contained publish restores Microsoft runtime packs from NuGet).

```powershell
git clone https://github.com/Echo65213/ReFilesForWindows.git
cd ReFilesForWindows
./build.ps1                   # Build self-contained portable EXE
./build.ps1 -Test -Installer  # Run full regression suite and build both editions
```

Output is written to `artifacts/`. Use `./build.ps1 -FrameworkDependent` for a smaller portable EXE on PCs with .NET 10 Desktop Runtime x64 already installed.

| Directory | Responsibility |
| --- | --- |
| `src/` | WPF UI, system tray, settings/dialogs, theming, and scheduler |
| `Core/` | Incremental engine, SQLite catalog, search, preview/export, VSS, retention, and migration |
| `tests/` and `bench/` | Automated regression suite and large-scale benchmarks |
| `installer/` | Bilingual Inno Setup 6 installer script |

## Project resources

- [Contribute](CONTRIBUTING.md) · [Report a bug](https://github.com/Echo65213/ReFilesForWindows/issues) · [Report a security issue privately](SECURITY.md)
- [Technical and user guide (Chinese)](docs/guide.md) · [Benchmarks (Chinese)](docs/benchmarks.md) · [Development history (Chinese)](docs/optimization-log.md) · [Changelog](CHANGELOG.md)

---

This project, including its name and icon, was created with AI assistance and is released as is under the **Apache-2.0** license. Commercial use and derivative works are permitted; please retain copyright and attribution notices when redistributing or deriving from this work. [Read the license](LICENSE) · [NOTICE](NOTICE)

> *Trademark notice: Time Machine is a registered trademark of Apple Inc. ReFilesForWindows is an independent open-source project and is not affiliated with Apple Inc. For name, icon, or copyright inquiries, contact `zhangfulei6521@163.com`.*
