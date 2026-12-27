# Changelog

All notable changes to Dragonborn's Ledger are documented in this file.

## 1.0.0

Initial public release of Dragonborn's Ledger — a read-only leveled list and item viewer for Skyrim SE/AE (GPL-3.0).

### Highlights

- **Leveled lists and single items:** Browse winning armor, weapon, ammo, clothing, shield, and jewelry leveled lists (`LVLI`) as well as individual items across Plain Skyrim installs and Mod Organizer 2 profiles.
- **Pure C# software 3D renderer:** Draws armor sets (male/female views, zeroed BodySlide base meshes by default), weapons, ammo, shields, clothing, and jewelry on demand with PBR, classic, skin, transparency, and glow support. Previews are kept in memory/session storage only and deleted on exit.
- **Accurate drop chances and level ranges:** Handles `Use All`, `Chance None` (static and global), `Calculate from all levels`, `iLevItemLevelDifferenceMax`, nested lists, and per-piece/overall enchantment breakdowns.
- **Portable `data\` folder:** Stores databases, settings, aliases, favorites, backups, session images, WebView2 profile, and optional troubleshooting logs in `data\` next to `DragonbornsLedger.exe` (with `%LOCALAPPDATA%\DragonbornsLedger\` fallback if read-only or inside a protected game/MO2 folder).
- **Custom notes and bulk editing:** Supports user aliases, descriptions, favorites, configurable search toggles, JSON/CSV bulk edit with preview and backups, and CSV reports for individual lists or all lists.
- **Hardening and privacy:** Strict relative-path checks for plugins, NIFs, and `.osp` files; locked-down WebView2 navigation and Content-Security-Policy; CSV formula escaping on export with exact round-trip unescaping on import; opt-in anonymized troubleshooting log (off by default, capped at 5 MB, never transmitted).
