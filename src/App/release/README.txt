Dragonborn's Ledger 1.0.0
=========================
Leveled list and item viewer for Skyrim SE/AE

This is an unofficial fan tool and is not affiliated with or endorsed by
Bethesda Softworks or ZeniMax Media.

WHAT IT DOES
------------
Dragonborn's Ledger is a read-only desktop browser for Skyrim Special Edition
and Anniversary Edition armor, weapon, ammo, clothing, shield, and jewelry
leveled lists (LVLI) and individual items. It reads your active plugins, BSAs,
and loose files directly, shows accurate drop chances and level ranges, lets
you keep your own aliases, descriptions, and favorites, and draws 3D previews
on demand with a built-in software renderer.

Your game folder, mods, plugins, and Mod Organizer 2 files are strictly
read-only and are never modified.

HOW TO START IT
---------------
1. Unzip the "DragonbornsLedger" folder to where the rest of your Skyrim tools
   live (for example, a tools folder on your drive). Do NOT unzip inside the
   Skyrim Data folder or Mod Organizer 2's mods folder.
2. Double-click DragonbornsLedger.exe.
   This release is self-contained: you do not need to install .NET separately.

HOW TO ADD AN MO2 OR SKYRIM FOLDER
----------------------------------
On first start, choose how you play Skyrim (Mod Organizer 2, or a plain Skyrim
install without MO2) and confirm the folder. The app looks for installed
copies automatically; you can also click Browse to pick any MO2 instance folder
or Skyrim Special Edition folder manually. Once set up, you can add or switch
sources at any time from the source dropdown in the top bar.

WHERE YOUR DATA AND LOGS ARE SAVED
----------------------------------
All settings, favorites, custom aliases and descriptions, cached list index,
backups, temporary session pictures, WebView2 profile, and optional logs are
stored in a "data" folder next to DragonbornsLedger.exe.

If that folder cannot be written (for example inside Program Files) or sits
inside a protected Skyrim or Mod Organizer 2 folder (mods, overwrite, profiles,
or the game folder), the app safely falls back to:
  %LOCALAPPDATA%\DragonbornsLedger\

Settings always shows which folder is in use, with an "Open data folder"
button. Temporary 3D preview pictures are deleted automatically when you close
the app (and any leftovers from a crash are cleaned up on the next start).

Note: Because DragonbornsLedger.exe is a single-file build, the .NET runtime
may unpack its native libraries to %TEMP%\.net\DragonbornsLedger\ while running.

HOW TO UPDATE
-------------
To update to a newer version, unpack the new zip over your existing
"DragonbornsLedger" folder, or extract the new version to a separate folder and
copy your "data" folder into it. The release zip never includes a "data" folder,
so your settings, favorites, aliases, and descriptions are preserved.

HOW TO REPORT A BUG
-------------------
1. Open Settings and turn on the "Troubleshooting log" switch (off by default).
2. Repeat the action that caused the problem.
3. Click "Open log folder" (or "Open data folder") and attach app.log to your
   report on Nexus Mods or GitHub (https://github.com/LordRevanV0001/dragonborns-ledger).

The log hides personal user and PC names from file paths, is capped at 5 MB,
and is never sent automatically by the app.

WINDOWS SMARTSCREEN NOTE
------------------------
DragonbornsLedger.exe is unsigned, so Windows Defender SmartScreen may show
"Windows protected your PC" on the first launch. Click "More info", then
"Run anyway" if you downloaded it from the official release page.

WEBVIEW2 RUNTIME
----------------
The app uses Microsoft Edge WebView2 Runtime (already installed on Windows 11
and most Windows 10 systems). If it is missing, the app offers to open the
official Microsoft download page:
https://developer.microsoft.com/en-us/microsoft-edge/webview2/

KNOWN LIMITS
------------
- A few odd or non-standard meshes may render at a strange angle.
- Items added dynamically at runtime by SPID, SkyPatcher, or Papyrus scripts
  are not shown. The viewer reads static plugin records only.
- In-game values (armor rating, weapon damage, and similar stats) can differ
  from the winning record values shown because of game settings, perks, or
  runtime patchers.

LICENSE & NOTICES
-----------------
Source code (GPL-3.0): https://github.com/LordRevanV0001/dragonborns-ledger

See the "docs" folder for:
- LICENSE                 (GNU General Public License v3.0)
- THIRD-PARTY-NOTICES.txt (third-party libraries and runtimes)
- OFL.txt                 (SIL Open Font License 1.1 for the Barlow fonts)
