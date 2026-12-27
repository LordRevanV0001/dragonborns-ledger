# Data and Privacy

Dragonborn's Ledger is strictly read-only toward Skyrim Special Edition, mods, plugins, and Mod Organizer 2 files (`StoragePathGuard` refuses to store app data inside any protected game or MO2 folder).

## Files Written by the App

By default, all persistent and temporary app files live in a portable **`data\` folder next to `DragonbornsLedger.exe`** (resolved from `Environment.ProcessPath` by `DataDirectoryResolver`, never the single-file extraction folder in `%TEMP%`).

You can place the tool inside an MO2 tools subfolder (for example `MO2\tools\DragonbornsLedger\`). `StoragePathGuard` and `Mo2Source` allow `data\` there, while still refusing to write inside MO2's `mods`, `overwrite`, or `profiles` directories or the Skyrim game folder (using the paths from `ModOrganizer.ini`).

If the portable `data\` folder is not writable (for example inside `Program Files`) or sits inside a protected game or MO2 folder, the app falls back to **`%LOCALAPPDATA%\DragonbornsLedger\`** and shows the reason once. **Settings** always displays the active data folder with an **Open data folder** button.

Note: the single-file executable bundles native runtime libraries that the .NET runtime may unpack into `%TEMP%\.net\DragonbornsLedger\` while running.

| Path (under the active data folder) | Purpose | Owner Class | Deleted When |
| --- | --- | --- | --- |
| `user-edits.db` (plus `-wal` / `-shm`) | Favorites, custom aliases and descriptions, UI settings, `troubleshootingLogEnabled`, `usageWarningsEnabled`, `useBodySlideBuild`, `searchFields`, `firstStartCompleted`, `lastExportDirectory`, `savedSourceFolders`, and `lastSourceId`. | `AppDatabase`, `ExportFolderHelper`, `SavedSourcesStore` | Kept across sessions and never deleted by **Clear**. |
| `list-index.db` (plus `-wal` / `-shm`) | Lightweight metadata cache for leveled lists (no images). | `AppDatabase` | Kept for faster inspection; deleted by **Clear** in Settings. |
| `strings-cache\` | Staged copies of localized `.strings`, `.dlstrings`, and `.ilstrings` files extracted for Mutagen. | `SkyrimRecordCatalog` | Refreshed when source file metadata changes; kept between runs unless manually deleted. |
| `session-images\pid-<id>-<rand>\` | Temporary rendered JPEG previews and `session.lock`. Capped at 200 MB LRU (never evicts pictures currently on screen). | `SessionImageStore` | Deleted when the app closes. Leftover folders from crashes are deleted on the next start after confirming the exclusive `session.lock` is released (live sibling instances are never touched). |
| `app.log` | Troubleshooting log (errors, anonymized memory/CPU samples, version, OS, GPU, source kind, plugin count). Capped at 5 MB (trims to newest half). | `AppLogger` | **Not written at all** while the Troubleshooting log switch is off (default). Deleted/emptied by **Clear** in Settings. |
| `user-texts.json` | Editable bulk text export created when you click **Open file** in Settings. | `BulkUserTextService` | Kept until you delete it. |
| `backups\user-texts-<timestamp>.json` | Automatic timestamped UTF-8 BOM backup created before reloading `user-texts.json` or applying a CSV import. | `BulkUserTextService` | Kept until you delete it. |
| `webview2\` | Microsoft Edge WebView2 user profile folder. | `MainWindow` | Managed by WebView2. |

User-chosen exports (CSV reports, bulk CSV exports, JSON edit exports, and anonymized diagnostic `.txt` reports) are written only to the path you pick in the Save dialog. Export dialogs default to **Documents** and remember the last export folder separately from **Browse**.

### First-Start Migration

On first start, if `data\user-edits.db` does not exist yet, `LegacyDataMigrator.MigrateToPortableIfNeeded` performs a one-time **non-destructive copy** of `user-edits.db` (plus `-wal`/`-shm`) and `user-texts.json` from `%LOCALAPPDATA%\DragonbornsLedger\` if present, or otherwise from `%LOCALAPPDATA%\LeveledListViewer\`. Existing files are never overwritten, and the old folders are never modified or deleted.

Logs and diagnostic reports always anonymize personal paths regardless of which drive or folder the app runs from.

## What the Log and Reports Contain

`AppLogger.AnonymizeText` strips identifying details before writing lines to `app.log` or building an anonymized diagnostic report:

- Replaces your user profile directory and any `X:\Users\<name>` segment with `<USER_PROFILE>`.
- Replaces your Windows username with `<USER>`.
- Replaces your computer name with `<PC>`.
- Replaces any remaining absolute Windows drive path with `<PATH>`.

Nothing in `app.log`, diagnostic reports, or CSV reports is ever uploaded or sent automatically.

## Resource Usage Warnings

`UsageMonitor` checks total memory and CPU across all app processes (including WebView2 child processes) every 5 seconds. It shows a non-blocking warning bar at most once per session per category if:

- Total memory exceeds **2 GB** for **30 seconds**.
- Total CPU exceeds **25%** for **60 seconds** while idle, or **60%** for **60 seconds** while drawing.

Warnings can be disabled in Settings (`usageWarningsEnabled`).

## Network Use

**The app itself sends nothing.**

- All fonts (`src/App/web/fonts/`), HTML, CSS, JavaScript, and icons are embedded inside the application and served locally via WebView2's virtual host interception.
- No telemetry, analytics, update checks, or crash reports are sent by Dragonborn's Ledger.
- External navigation, child frames, new windows, and external drag-and-drop are blocked in WebView2, incoming web messages are accepted only from the app's own virtual host, and a strict Content-Security-Policy restricts page loads to the app and local picture cache hosts.
- **External runtime note:** The Microsoft Edge WebView2 Runtime is an external Microsoft component and may contact Microsoft on its own (for example, for runtime updates or SmartScreen/reputation services). Dragonborn's Ledger disables WebView2 URL reputation checking (`IsReputationCheckingRequired = false`).
- The **only** external URL in the codebase is Microsoft's official WebView2 download page (`https://developer.microsoft.com/en-us/microsoft-edge/webview2/`), opened in your default browser **only** if the WebView2 Runtime is missing and you click Yes in the prompt (`MainWindow.xaml.cs`).
