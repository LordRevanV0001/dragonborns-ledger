# Dragonborn's Ledger (1.0.0)

**Leveled list and item viewer for Skyrim SE/AE**

This app was made with AI (Claude and Gemini) under my planning, direction and testing.

This is an unofficial fan tool and is not affiliated with or endorsed by Bethesda Softworks or ZeniMax Media.

A read-only desktop browser for Skyrim Special Edition armor, weapon, and ammo leveled lists (`LVLI`) and single items. It reads your active plugins, BSAs, and loose files directly from a Plain Skyrim install or a Mod Organizer 2 profile, resolves winning records and textures, and draws 3D previews on demand using a built-in pure C# software renderer.

The app never modifies your game folder, mods, plugins, or Mod Organizer 2 files.

## Features

- **Armorer's catalogue layout:** Solid forged-iron interface with a custom title bar (drag to move, double-click to maximize, Windows 11 Snap Layouts, native edge resize, taskbar-safe maximize across monitors).
- **Accurate drop chances & level ranges:** Supports `Use All`, `Chance None` (static or global), `Calculate from all levels`, and `iLevItemLevelDifferenceMax`. Lists that change with level display plain range buttons (or a dropdown when there are more than 6 ranges) and a collapsed "Not at this level" section.
- **Full-set detection & enchantment breakdowns:** Distinguishes real outfits from merchant stock, separates shields, labels missing slots, and computes per-piece and at-least-one-piece enchantment chances across nested sublists.
- **De-leveled overhaul badges:** Editable `src/App/data/delevel-overhauls.json` lets you configure plugin badges without changing source code.
- **Session-only on-demand previews:** Renders front view first when you open a list (side/back only when requested), keeps pictures in a temporary session folder (200 MB LRU cap), and deletes them when closing. Leftover folders from crashes are cleaned up on the next start.
- **Plain-word tooltips everywhere:** Every control, filter, badge, and stat shows its description on mouse hover and keyboard focus.
- **Privacy-first troubleshooting log:** Disabled by default. When enabled in Settings, logs errors and anonymized resource samples locally (capped at 5 MB, never transmitted). Non-blocking warning bars notify once per session if all app processes stay above 2 GB RAM or high CPU.

## What It Reads (and Writes)

- **Reads (strictly read-only):** Your Skyrim Special Edition `Data` folder and/or your Mod Organizer 2 instance folder (`profiles`, `mods`, `overwrite`, `ModOrganizer.ini`).
- **Writes (inside the app's own `data\` folder next to `DragonbornsLedger.exe`, or `%LOCALAPPDATA%\DragonbornsLedger\` if that folder is read-only or inside a protected game/MO2 folder):**
  - `user-edits.db` — favorites, custom names/descriptions, and settings.
  - `list-index.db` — small cached index of leveled list metadata.
  - `session-images/pid-<id>-<rand>/` — temporary JPEG previews deleted on exit (200 MB LRU cap; crash leftovers cleaned on next start).
  - `strings-cache/` — staged localized `.strings`/`.dlstrings`/`.ilstrings` files.
  - `user-texts.json` and `backups/` — optional bulk edit JSON file and timestamped backups.
  - `app.log` — written only while the Troubleshooting log switch is turned on (max 5 MB).
  - `webview2/` — WebView2 user profile.
  - Note: for single-file builds, the .NET runtime may also unpack native libraries into `%TEMP%\.net\DragonbornsLedger\` while running.

## Prerequisites

- Windows 10/11 (x64)
- Microsoft Edge WebView2 Runtime (preinstalled on Windows 11 and most Windows 10 systems; if missing, the app offers to open the official Microsoft download page)
- For the **framework-dependent** zip only: .NET 10 Desktop Runtime (x64). The **self-contained** zip needs no .NET install.
- To build from source: .NET 10 SDK

## Windows SmartScreen Warning

Release zips are currently unsigned, so Windows Defender SmartScreen may show **"Windows protected your PC"** the first time you run `DragonbornsLedger.exe`. Click **More info**, then **Run anyway** if you downloaded the zip from the official release page.

## Build and Run

```powershell
# Build the whole solution
dotnet build DragonbornsLedger.slnx

# Run the unit test suite
dotnet test tests/Core.Tests/DragonbornsLedger.Tests.csproj

# Run the desktop app
dotnet run --project src/App/DragonbornsLedger.App.csproj
```

## Project Layout

- `src/Core/` — Game sources (`PlainSkyrimSource`, `Mo2Source`), BSA + loose VFS, record catalog, drop-chance & level-range calculator, SQLite storage, session picture store, diagnostics, and usage monitor.
- `src/Render/` — `NifSceneExtractor` (with bone skinning & per-vertex bone-distance audit), `SkeletonPoseLoader`, streaming single-mip `DdsTextureDecoder`, and `SoftwareArmorRenderer` (GGX/PBR/classic/skin/effect).
- `src/App/` — WPF + WebView2 host, forged-iron `WindowChrome` title bar, editable `data/delevel-overhauls.json`, and frontend assets in `web/` (using only official SIL OFL 1.1 Barlow fonts).
- `src/Cli/` — Developer verification and audit CLI.
- `tests/Core.Tests/` — Unit tests covering VFS, source hygiene, font compliance, tooltip coverage, drop chances, level ranges, full sets, session cleanup, and usage warnings.

## Documentation

- [Architecture](docs/architecture.md) — projects, folder-to-card flow, threads, caches, and C# ↔ Web UI messages.
- [Load Order and Asset Resolution](docs/load-order.md) — source discovery, plugin order, deleted/failed plugins, BSAs vs loose files, localized strings, and BodySlide zeroed meshes.
- [Drop Chances and Level Ranges](docs/drop-chances.md) — `Use All`, `Chance None`, globals, level difference, nested lists, full sets, and approximations.
- [Renderer](docs/renderer.md) — mesh-to-JPEG pipeline, skinning, DDS decoding, GGX lighting, PBR vs classic, transparency/glow, framing, and orientation rules.
- [Data and Privacy](docs/data-and-privacy.md) — every file written, cleanup rules, log anonymization, resource warnings, and network use.
- [Bulk Edit Format](docs/bulk-edit-format.md) — JSON and CSV bulk edit formats, report CSV columns, and handling of empty/unknown/broken rows.
- [Building, Testing, and Releasing](docs/building.md) — requirements, build/test/CLI commands, and release packaging.
- [Contributing](CONTRIBUTING.md) — code rules, adding tests, and reporting bugs.
- [Changelog](CHANGELOG.md) — release history.

## Contributing

1. Fork or branch from `main`.
2. Keep core logic in `src/Core/` separate from UI code in `src/App/`.
3. Never hardcode mod names, personal names, or local file paths in tracked source (use `src/App/data/` for configurable data).
4. Ensure every interactive control includes a plain-word tooltip (`data-tip` in HTML or `ToolTip` in XAML).
5. Run `dotnet build DragonbornsLedger.slnx` and `dotnet test` with zero C# or analyzer warnings before opening a pull request.

## License

Distributed under the **GNU General Public License v3.0 (GPL-3.0)** — see [LICENSE](LICENSE). Third-party font, library, and runtime licenses are listed in [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt) (fonts under `web/fonts/` remain under the SIL Open Font License 1.1 in `web/fonts/OFL.txt`).
