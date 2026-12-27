# Contributing to Dragonborn's Ledger

Thank you for helping improve Dragonborn's Ledger.

## Code Rules

- **Keep core logic separate from UI:** Game-source parsing, VFS, record resolution, drop-chance math, storage, and diagnostics belong in `src/Core/`. Rendering lives in `src/Render/`. WPF, WebView2, and frontend assets live in `src/App/`.
- **Strict read-only guarantee:** Never write to, delete, or move anything inside a Skyrim install, mod folder, or Mod Organizer 2 directory. All writes go through `AppDatabase` or `SessionImageStore` inside the app data folder (or a path explicitly chosen in a Save dialog).
- **No hardcoded mod names, personal names, or local paths:** Keep tracked source, tests, and docs generic. Configurable overhaul badges belong in `src/App/data/delevel-overhauls.json`. `SourceHygieneTests` enforces this automatically.
- **Approved fonts only:** Frontend assets may ship only official SIL OFL 1.1 Barlow font files alongside `OFL.txt`. `FontComplianceTests` enforces this automatically.
- **Plain-word tooltips everywhere:** Every interactive control, filter, badge, and stat must include a plain-word explanation (`data-tip` in HTML or `ToolTip` in XAML). `TooltipCoverageTests` verifies this.
- **Zero warnings:** Keep `dotnet build DragonbornsLedger.slnx` and `dotnet test DragonbornsLedger.slnx` clean with 0 warnings and 0 errors.
- **Preserve shield orientation:** `TryComputeShieldOrientationMatrix` in `src/Render/SoftwareArmorRenderer.cs` is finalized; avoid changing it unless specifically requested.

## Adding a Test

Tests live in `tests/Core.Tests/` using xUnit:

1. Create a temporary directory per test class (and clean it up in `Dispose`) — never touch `%LOCALAPPDATA%\DragonbornsLedger\`, game folders, or MO2 folders.
2. For record/catalog tests, build a tiny synthetic plugin in memory with Mutagen (`new SkyrimMod(ModKey.FromNameAndExtension("Skyrim.esm"), SkyrimRelease.SkyrimSE)`), write it to the temp `Data` folder, and load it with `PlainSkyrimSource` + `VirtualFileIndex` + `SkyrimRecordCatalog`.
3. For geometry or renderer tests, pass synthetic vertex/triangle arrays directly into public or `internal` helpers (`DragonbornsLedger.Render` exposes internals to `DragonbornsLedger.Tests`).
4. Run `dotnet test DragonbornsLedger.slnx` and confirm all tests pass.

## Reporting a Bug

1. Open **Settings** in Dragonborn's Ledger and turn on **Troubleshooting log**.
2. Reproduce the problem once.
3. Click **Open log folder** and grab `app.log` (or use **Save report** for an anonymized snapshot). Paths, usernames, and computer names are automatically replaced with placeholders.
4. Open an issue with:
   - App version and Windows version.
   - Source type (Plain Skyrim Steam/GOG, or MO2).
   - Steps to reproduce, what you expected, and what happened instead.
   - The relevant lines from `app.log` (remember to turn the log back off afterward if you wish).
