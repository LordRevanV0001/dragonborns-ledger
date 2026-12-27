# Architecture

Dragonborn's Ledger is a read-only desktop browser for Skyrim Special Edition armor, weapon, and ammo leveled lists (`LVLI`) and single items. It pairs a WPF/WebView2 host with a pure C# record catalog and software renderer.

## Projects

The solution (`DragonbornsLedger.slnx`) has five projects:

| Project | Target | Responsibility |
| --- | --- | --- |
| `src/Core` (`DragonbornsLedger.Core`) | `net10.0` | Game source discovery, MO2/vanilla load order, BSA + loose virtual file system, record catalog, drop-chance and level-range math, SQLite persistence, session image storage, CSV/JSON export, logging, and usage monitoring. |
| `src/Render` (`DragonbornsLedger.Render`) | `net10.0-windows` | NIF scene extraction, skeleton pose loading, single-mip DDS texture decoding, and the multi-threaded C# software renderer (`SoftwareArmorRenderer`). |
| `src/App` (`DragonbornsLedger.App`) | `net10.0-windows` | WPF window with custom `WindowChrome` title bar, embedded WebView2 host (`MainWindow.xaml.cs`), and embedded frontend assets (`src/App/web/`) plus editable overhaul config (`src/App/data/delevel-overhauls.json`). |
| `src/Cli` (`DragonbornsLedger.Cli`) | `net10.0-windows` | Developer audit, benchmark, and contact-sheet CLI (`src/Cli/Program.cs`). Not included in end-user releases. |
| `tests/Core.Tests` (`DragonbornsLedger.Tests`) | `net10.0-windows` | xUnit tests covering load order, VFS, drop chances, full sets, framing/orientation, bulk text, storage, font compliance, source hygiene, and UI tooltip coverage. |

## From Picking a Folder to Seeing a Card

```mermaid
flowchart LR
    A["User picks folder or profile"] --> B["PlainSkyrimSource / Mo2Source"]
    B --> C["VirtualFileIndex + BsaArchiveIndex"]
    C --> D["SkyrimRecordCatalog (Mutagen overlay)"]
    D --> E["AppDatabase (list-index.db + user-edits.db)"]
    E --> F["MainWindow -> WebView2 (catalogLoaded)"]
    F --> G["User selects list or item"]
    G --> H["BuildListDetail / GetSingleItem"]
    H --> I["NifSceneExtractor + SkeletonPoseLoader"]
    I --> J["DdsTextureDecoder + SoftwareArmorRenderer"]
    J --> K["SessionImageStore (JPEG in session-images/)"]
    K --> L["Virtual cache host -> cardRendered / itemRendered"]
```

1. **Source resolution (`MainWindow`, `PlainSkyrimSource`, `Mo2Source`):** Builds an ordered list of `DataRoot` folders (highest priority first), active `PluginEntry` plugins, and active `ArchiveEntry` BSAs.
2. **Virtual file indexing (`VirtualFileIndex`, `BsaArchiveIndex`):** Scans top-level subdirectories across roots in parallel, merges them in priority order, and indexes BSA directory tables in parallel before merging in ascending archive order.
3. **Catalog loading (`SkyrimRecordCatalog`):** Stages localized `.strings`/`.dlstrings`/`.ilstrings` files, reads plugins sequentially in load order with Mutagen binary overlays, applies deletions, resolves armor/weapon/ammo records, and classifies leveled lists and single items.
4. **Local index update (`AppDatabase`):** Stores lightweight list summary metadata in `list-index.db` and loads favorites, custom aliases/descriptions, and settings from `user-edits.db`.
5. **UI publish (`MainWindow.PublishLoadedCatalog`):** Sends `catalogLoaded` to the WebView2 UI (`src/App/web/app.js`).
6. **On-demand rendering (`SoftwareArmorRenderer`, `SessionImageStore`):** When a list or item is opened, the host checks `SessionImageStore` first. Uncached cards render on background worker threads, save temporary JPEGs into `session-images/`, and serve them over an intercepted virtual host URL (`https://<cache-host>/<file>.jpg`).

## Threads and Concurrency

- **UI thread:** WPF `MainWindow` message loop, WebView2 hosting, custom title bar, file/folder dialogs, and `DispatcherTimer` for usage monitoring (`UsageMonitor`).
- **Source load task:** Runs `Mo2Source`/`PlainSkyrimSource`, `VirtualFileIndex`, `SkyrimRecordCatalog`, and `AppDatabase.SaveListIndex` inside `Task.Run` with cancellation support (`_sourceCts`).
- **Parallel indexing:** `VirtualFileIndex` enumerates root subdirectories with `Parallel.For`; `BsaArchiveIndex` parses archive directory tables with `Parallel.For`, then merges winners sequentially so order is deterministic.
- **Render workers:** Dedicated `BelowNormal`-priority background threads (`LLV-VisibleItemsWorker`, `LLV-ItemViewWorker`, and list render workers) serialized behind `_renderGate` so texture memory stays bounded. Inside `SoftwareArmorRenderer.RenderSingleAngleJpeg`, scanline bands and lighting render via `Parallel.For` capped at half the CPU cores (or `1` core when `SkyrimSE` is running, via `GetRenderCoreLimit`).
- **Idle cleanup timer:** Releases decoded texture caches and scratch buffers shortly after rendering stops.

## Caches

| Cache | Location | Scope |
| --- | --- | --- |
| Session profile cache (`_sessionProfileCache`) | In memory (`MainWindow`) | Holds at most one recently loaded `SkyrimRecordCatalog` matched by source ID and config-file fingerprint so switching back without changes skips reloading. |
| VFS winner cache (`_winnerCache`) | In memory (`VirtualFileIndex`) | Caches normalized relative path to winning `ResolvedAsset` (or `null`). |
| BodySlide zeroed-mesh map (`BodySlideProjectIndex`) | In memory, lazy (`VirtualFileIndex`) | Built on first zeroed-mesh lookup from `CalienteTools\BodySlide\SliderSets\*.osp`. |
| Skeleton pose cache (`SkeletonPoseLoader`) | In memory | Cached per `(SourceId, Gender)` pair. Cleared on temporary-data cleanup. |
| Decoded texture cache (`DdsTextureDecoder`) | In memory | FIFO-bounded (default `8` textures in `MainWindow`) and trimmed between cards. |
| Session JPEG images (`SessionImageStore`) | Disk (`session-images/pid-<id>-<rand>/`) | Temporary JPEGs for the active process, capped at 200 MB LRU, deleted on exit. |
| List index (`list-index.db`) | Disk (`AppDatabase`, in `data\` next to exe or `%LOCALAPPDATA%\DragonbornsLedger\` fallback) | Lightweight metadata only; no images are stored in SQLite. |

## Messages Between C# and the Web UI

All messages pass through WebView2's `postMessage` JSON bridge (`MainWindow.OnWebMessageReceived` and `handleHostMessage` in `src/App/web/app.js`).

### Web UI -> C#

- **Lifecycle and sources:** `ready`, `completeFirstStart`, `switchSource`, `reloadSource`, `cancelSourceLoad`, `browseSource`.
- **Lists and rendering:** `selectList`, `setVisibleCards`, `requestViews`, `retryCard`.
- **Single items:** `getItems`, `selectSingleItem`, `setVisibleItems`, `requestItemViews`.
- **User edits and favorites:** `toggleFavorite`, `saveEdit`, `saveSearchFields`, `exportEdits`, `importEdits`, `openBulkJson`, `reloadBulkJson`, `exportBulkCsv`, `previewBulkCsvImport`, `applyBulkCsvImport`, `cancelBulkCsvImport`.
- **Reports and settings:** `exportReportCsv`, `cancelReportExport`, `exportItemsCsv`, `saveReport`, `requestAppInfo`, `setTroubleshootingLog`, `setUsageWarnings`, `setUseBodySlideBuild`, `openLogFolder`, `openDataFolder`, `clearTempData`.

### C# -> Web UI

- **Startup and source loading:** `init`, `sourceLoadStart`, `sourceLoadProgress`, `sourceLoadCancelled`, `catalogLoaded`.
- **List/item details and renders:** `listDetail`, `cardState`, `cardViewState`, `cardRendered`, `listRenderProgress`, `singleItemsLoaded`, `singleItemDetail`, `itemViewState`, `itemRendered`.
- **Edits, status, and modals:** `favoriteUpdated`, `editSaved`, `editsReloaded`, `csvImportPreview`, `openSaveReportModal`, `reportProgress`, `openSettings`, `appInfo`, `tempDataCleared`, `status`, `usageWarning`.

## Embedded Assets

`DragonbornsLedger.App.csproj` embeds everything under `src/App/web/` and `src/App/data/` as manifest resources. `MainWindow` intercepts requests to the virtual web host and serves those resources directly from the assembly, so no loose web or font files are needed beside the executable.
