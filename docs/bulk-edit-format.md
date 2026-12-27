# Bulk Edit Format (CSV and JSON)

Custom aliases and descriptions for leveled lists and single items can be edited individually in the UI or in bulk using CSV or JSON via `BulkUserTextService` (`src/Core/Storage/BulkUserTextService.cs`).

Every bulk reload (`ReloadEditableJson`) or CSV import (`ApplyCsvImport`) first writes a timestamped backup of existing edits and favorites to `%LOCALAPPDATA%\DragonbornsLedger\backups\user-texts-<timestamp>.json`.

## Editable JSON Format (`user-texts.json`)

Clicking **Open file** in Settings calls `BulkUserTextService.EnsureEditableJsonFile`, which creates `%LOCALAPPDATA%\DragonbornsLedger\user-texts.json` populated with all currently loaded leveled lists and single items.

```json
{
  "version": 1,
  "entries": [
    {
      "listKey": "00012345:Skyrim.esm",
      "plugin": "Skyrim.esm",
      "formId": "00012345",
      "editorId": "ExampleBanditGear",
      "originalName": "Example Bandit Gear",
      "alias": "Bandit Chest Armor",
      "description": "Common chest pieces worn by roadside bandits."
    }
  ]
}
```

When reloading (`ReloadEditableJson`), the parser also accepts:

- A top-level JSON array of entry objects.
- An object with an `"entries"` array (default) or an `"Edits"` array (bundle export format).

### Field Matching and Empty Values in JSON

Each entry is matched in order by:

1. `listKey` (or `ListKey`), matched case-insensitively against full FormKeys (`<FormID>:<OriginPlugin>` or `<FormID>:<WinningPlugin>`).
2. `formId` + `plugin`.
3. `editorId`.

If an entry's `alias` or `description` is omitted or empty/whitespace, **existing saved text is preserved** for safety. To clear an individual entry's custom text, use **Reset to default** in the UI editor.

## Bulk CSV Format

Clicking **Export** in Settings writes a UTF-8 file **with a BOM** (so Microsoft Excel opens non-ASCII characters correctly on double-click).

Header row:

```csv
plugin,FormID,editor ID,original name,alias,description
```

Example rows:

```csv
plugin,FormID,editor ID,original name,alias,description
Skyrim.esm,00012345,ExampleBanditGear,Example Bandit Gear,Bandit Chest Armor,Common chest pieces worn by roadside bandits.
ExampleMod.esp,00000801,ExGoldRing,Gold Ring,Merchant Signet,
```

### Accepted Header Aliases

`BulkUserTextService.PreviewCsvImport` matches columns case-insensitively:

- `plugin`
- `formid` or `form id`
- `editor id` or `editorid`
- `alias`, `custom name`, or `customname`
- `description`, `custom description`, or `customdescription`

At least one of the `alias` or `description` columns must exist in the header.

### Empty, Unknown, and Broken Rows

Before applying changes, `PreviewCsvImport` scans the file and reports counts (`totalRows`, `changedRows`, `unchangedRows`, `unknownRows`, `brokenRows`) plus up to 10 sample issue lines:

- **Blank rows:** Completely empty/whitespace lines are skipped silently.
- **Empty `alias` or `description` cell:** Changes nothing — the existing saved value for that field is kept.
- **Missing `alias`/`description` columns in header:** The entire import is rejected (`brokenRows` equals all data rows).
- **Row with fewer columns than the highest required identifier column, or with empty `plugin`, `FormID`, and `editor ID`:** Counted as **broken** and skipped.
- **Row whose identifiers do not match any loaded leveled list or single item:** Counted as **unknown** and skipped.
- **Row matching a target where neither field changes:** Counted as **unchanged**.

## Report CSV Format (Separate from Bulk Edit)

**Save report** (`CsvReportExporter.ExportListsToCsv` and `ExportSingleItemsToCsv`) creates read-only report spreadsheets (UTF-8 with BOM), never imported back:

- **Leveled list report columns:** `list alias`, `list name`, `list editor id`, `plugin`, `item`, `item editor id`, `item type`, `chance`, `times listed`, `level range`, `slot`, `armor rating`, `damage`, `speed`, `reach`, `stagger`, `critical damage`, `handedness`, `weight`, `value`, `enchantment`, `enchantment charge`, `ammo count`.
- **Single items report columns:** `alias`, `name`, `editor id`, `description`, `type`, `plugin`, `slot`, `armor rating`, `damage`, `speed`, `reach`, `stagger`, `critical damage`, `handedness`, `weight`, `value`, `enchantment`, `enchantment charge`, `containing lists`.
