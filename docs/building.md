# Building, Testing, and Releasing

## Requirements

- Windows 10 or 11 (x64)
- .NET 10 SDK (for building and testing from source)
- Microsoft Edge WebView2 Runtime (for running the desktop app; preinstalled on Windows 11)

## Build

From the repository root:

```powershell
dotnet build DragonbornsLedger.slnx
```

All projects build with zero warnings and zero errors.

## Run Unit Tests

```powershell
dotnet test DragonbornsLedger.slnx
```

You can also target the test project directly:

```powershell
dotnet test tests/Core.Tests/DragonbornsLedger.Tests.csproj
```

Tests use isolated temporary directories and do not modify your game folder, MO2 instance, or `%LOCALAPPDATA%\DragonbornsLedger\`.

## Run the Desktop App

```powershell
dotnet run --project src/App/DragonbornsLedger.App.csproj
```

## Developer CLI (`src/Cli`)

`src/Cli/Program.cs` provides audit and contact-sheet commands for developers. It reads a gitignored `.local/sources.json` file containing local game and MO2 paths:

```json
{
  "plainSkyrim": { "gameFolder": "C:\\Path\\To\\Skyrim Special Edition" },
  "mo2": {
    "instanceFolder": "C:\\Path\\To\\MO2",
    "profile": "Default"
  }
}
```

Available commands (`dotnet run --project src/Cli/DragonbornsLedger.Cli.csproj -- <command> [args]`):

| Command | Purpose |
| --- | --- |
| `audit-mixed` | Checks mixed armor/weapon/ammo leveled lists for unrepresented items. |
| `audit-jewelry [outCsv]` | Exports classified necklaces, rings, and circlets to CSV for review. |
| `inspect-ring [editorIds...]` | Prints PCA radius, offset, and angular sector metrics for rings. |
| `render-shield-sheet [outDir]` | Renders all unique winning shields to contact sheets plus a geometry report. |
| `render-clothes-jewelry-sheet [outDir]` | Renders a sample contact sheet of clothing and jewelry. |
| `render-weapon-sheet [outDir]` | Renders a 30-item weapon and ammo contact sheet. |
| `audit-weapons` | Counts weapon/ammo lists and unique models across Plain Skyrim and MO2. |
| `audit-pbr` | Checks sample sets for PBR vs classic texture usage. |
| `audit-zeroed` | Reports pieces lacking BodySlide zeroed `ShapeData` meshes. |
| `audit-levels` | Counts armor lists that vary by player level. |
| `inspect-set-bones` | Prints bone names and skinning metrics for sample sets. |
| `audit-skinning` | Runs skinned-vertex bone-distance checks across unique looks. |
| `inspect-lists` | Prints resolved details for target leveled lists. |
| `verify-lists` | Verifies leveled list parsing against active plugins. |
| `prove-finder` | Tests automatic Steam/GOG/MO2 source discovery. |
| `render-bench` | Benchmarks rendering speed and memory usage. |
| `scan-test-armors` | Scans test armor sets and reports skipped shapes. |

## Publishing a Release Build

### Self-contained single-file executable (no .NET install required)

```powershell
dotnet publish src/App/DragonbornsLedger.App.csproj `
  -c Release `
  -r win-x64 `
  --self-contained true `
  -p:PublishSingleFile=true `
  -p:EnableCompressionInSingleFile=true `
  -p:IncludeNativeLibrariesForSelfExtract=true `
  -o dist/DragonbornsLedger
```

### Framework-dependent single-file executable (requires .NET 10 Desktop Runtime)

```powershell
dotnet publish src/App/DragonbornsLedger.App.csproj `
  -c Release `
  -r win-x64 `
  --self-contained false `
  -p:PublishSingleFile=true `
  -p:IncludeNativeLibrariesForSelfExtract=true `
  -o dist/DragonbornsLedger-net10
```

### Release Zip Layout

To keep the release zip clean for end users, include only:

```text
DragonbornsLedger/
  DragonbornsLedger.exe
  README.txt
  docs/
    LICENSE
    THIRD-PARTY-NOTICES.txt
```

Exclude `*.pdb`, `*.xml`, logs, databases, test outputs, and `src/Cli`.
