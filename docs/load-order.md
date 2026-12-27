# Load Order and Asset Resolution

Dragonborn's Ledger reads Skyrim Special Edition installs and Mod Organizer 2 (MO2) instances strictly read-only. This document explains how plugins, archives, loose files, localized strings, and BodySlide meshes are ordered and resolved.

## Finding Game Sources

- **Plain Skyrim (`PlainSkyrimSource.DiscoverInstalls`):** Uses `GameFinder` to check Steam (app ID `489830`) and GOG (game ID `1711230643`) registry entries, then scans fixed drives for common Steam and GOG install folders containing `SkyrimSE.exe`.
- **Mod Organizer 2 (`Mo2Source.DiscoverGlobalInstances`):** Scans `%LOCALAPPDATA%\ModOrganizer` for subdirectories containing `ModOrganizer.ini` whose `gameName` is blank or contains `Skyrim`.
- **User-added folders (`SavedSourcesStore`):** Portable MO2 instances and custom Skyrim installs picked with **Browse** are saved in `user-edits.db` under `app_settings` key `savedSourceFolders` and reloaded on startup whenever the folder still exists.

## Plugin Order

Both `PlainSkyrimSource` and `Mo2Source` build the active plugin list with `SkyrimLoadOrderHelper`:

1. **Base masters:** `Skyrim.esm`, `Update.esm`, `Dawnguard.esm`, `HearthFires.esm`, `Dragonborn.esm` (in that exact order, if present).
2. **Creation Club list:** Reads `Skyrim.ccc` in the game folder and adds any listed `.esm`/`.esp`/`.esl` plugins that exist.
3. **Plain Skyrim `plugins.txt`:** Reads `%LOCALAPPDATA%\Skyrim Special Edition\plugins.txt` (or `Skyrim Special Edition GOG\plugins.txt` when a `goggame-*.info` file exists). Only entries prefixed with `*` are added.
4. **MO2 `loadorder.txt` and `plugins.txt`:** Reads the selected profile's `loadorder.txt` and `plugins.txt` to order active plugins.
5. **Deduplication:** Each plugin name is added once (case-insensitive).

When multiple MO2 mods contain a plugin with the same filename, `SkyrimLoadOrderHelper.CollectRootFiles` keeps the first copy seen while scanning `DataRoots` from highest priority to lowest.

## Winning Records and Deleted Records

`SkyrimRecordCatalog.LoadSinglePlugin` iterates through active plugins in ascending load order using Mutagen's `SkyrimMod.CreateFromBinaryOverlay`.

- Each plugin overwrites earlier entries with the same `FormKey` in the catalog dictionaries (`_lvlis`, `_armors`, `_weapons`, `_ammo`, `_projectiles`, `_keywords`, `_txsts`, `_armas`, `_mgefs`, `_enchs`, `_globals`, `_headParts`, `_races`). The last active plugin to define or override a record wins.
- When an override sets `IsDeleted`, the record's `FormKey` is added to the plugin's local delete list and removed from the winning dictionary when the plugin commits. A deleted override never lets an earlier plugin's version remain active.

## Plugins That Fail to Load

`LoadSinglePlugin` retries transient read failures up to 3 times. All additions and deletions for a plugin are staged into local dictionaries and lists first, and merged into the catalog only after the entire plugin parses cleanly. If a plugin fails all attempts:

- Nothing from that plugin is merged (no half-loaded records).
- The failure is recorded via `AppLogger.LogSkippedPlugin` and counted in `CatalogStats.SkippedPlugins`.
- Loading continues with the remaining plugins.

## Loose Files vs BSA Archives

Asset resolution is implemented in `VirtualFileIndex` and `BsaArchiveIndex`:

1. **Loose files always beat BSAs.** `VirtualFileIndex.Resolve` checks matching `DataRoot` folders from highest priority to lowest first.
2. **Archive order (`SkyrimLoadOrderHelper.BuildArchiveOrder`):**
   - Loads `sResourceArchiveList` and `sResourceArchiveList2` from the effective INI (or `DefaultResourceArchives` if both are empty).
   - Then appends `<PluginStem>.bsa` and `<PluginStem> - Textures.bsa` for each active plugin in load order.
   - `BsaArchiveIndex` merges archive entries in ascending archive order, so later archives overwrite earlier ones.
3. **Skip rules:** Files ending with MO2's `skip_file_suffixes` (default `.mohidden`) and directories listed in `skip_directories` (default `.git`) are ignored.

## MO2 Priority and Overwrite

`Mo2Source.BuildDataRoots` builds `DataRoots` from highest priority to lowest:

1. `overwrite` directory (highest priority).
2. Enabled mods from the profile's `modlist.txt` (lines starting with `+`, skipping `*_separator` entries). MO2 writes the highest-priority mod at the top of `modlist.txt`, so the file is read top-to-bottom.
3. Base game `Data` folder (lowest priority).

For INI settings (`sLanguage`, `sResourceArchiveList`, `sResourceArchiveList2`), `Mo2Source.LoadEffectiveSkyrimIni` overlays `Skyrim_Default.ini` with either the profile's local `skyrim.ini`/`skyrimcustom.ini`/`initweaks.ini` (when `profile_local_inis` or `LocalSettings` is enabled) or the user's `Documents\My Games\Skyrim Special Edition` INIs.

## Localized Strings

`SkyrimRecordCatalog` resolves the effective game language from `sLanguage` (default `ENGLISH`) and stages matching `.strings`, `.dlstrings`, and `.ilstrings` files from loose files and BSAs into a local `strings-cache/` folder inside the app data folder before passing `StringsFolderOverride` to Mutagen. Cached string files are refreshed when source file metadata changes.

## BodySlide Zeroed Meshes

By default (`UseBodySlideBuild = false`), Dragonborn's Ledger displays armor and bodies with BodySlide sliders at `0` rather than a user's built preset.

`BodySlideProjectIndex` lazily parses `CalienteTools\BodySlide\SliderSets\*.osp` across `DataRoots` in priority order, mapping built output mesh paths (`<OutputPath>\<OutputFile>.nif`, or `_0.nif` and `_1.nif` when `GenWeights="true"`) back to their winning source NIF under `CalienteTools\BodySlide\ShapeData\`.

When resolving a zeroed mesh (`VirtualFileIndex.ResolveZeroedMesh`):

1. **ShapeData source:** If `BodySlideProjectIndex` has a mapping for the requested path, use the winning `ShapeData` NIF.
2. **Original mod mesh:** Otherwise resolve the mesh while skipping any `DataRoot` whose name contains both `bodyslide` and `output` (`IsBuiltOutfitOutputRoot`).
3. **Fallback:** Only if neither exists, fall back to the normal VFS winner.

Turning on **Use my BodySlide build** in Settings bypasses zeroed resolution and uses the normal VFS winner directly.
