# Drop Chances and Level Ranges

Drop chance math lives in `DropChanceCalculator` (`src/Core/Records/DropChanceCalculator.cs`). List expansion, nested chance combination, level-range grouping, and full-set analysis live in `SkyrimRecordCatalog` (`src/Core/Records/SkyrimRecordCatalog.cs`).

## Rules and Worked Examples

### 1. Pick-one vs `Use All`

Every `LVLI` record is either pick-one (default) or `Use All` (flag `LeveledItem.Flag.UseAll`).

- **Pick-one:** One eligible entry is chosen uniformly at random. If an item appears `k` times among `n` eligible entries, its base chance is `k / n`.
- **`Use All`:** Every eligible entry drops when the list succeeds. Each eligible entry gets `100%` of the list's non-none chance.

**Example:** List `BanditGear` has 4 eligible entries: `Iron Helmet` (x1), `Iron Boots` (x1), `Steel Cuirass` (x2).
- Without `Use All`: `Iron Helmet` = `25%`, `Iron Boots` = `25%`, `Steel Cuirass` = `50%`.
- With `Use All`: all three are `100%` (shown as `Always`).

### 2. `Chance None`

Before rolling entries, Skyrim checks the list's `Chance None` value (`0`–`100%`). The effective drop base is `100 - ChanceNone`.

**Example:** `RareAmuletList` has `ChanceNone = 90` and 1 entry (`Amulet of Example`).
- Base chance = `100 - 90 = 10%`.
- Even with `Use All`, the result is `10%`, not `Always`.

### 3. Global `Chance None`

A list can reference a `GLOB` record instead of a fixed `Chance None` byte (`ChanceNoneGlobalKey`).

- If the winning `GLOB` value is present in `_globals`, it is clamped to `0`–`100%` and used like a static `Chance None`.
- If the `GLOB` cannot be resolved, `ChanceNoneUnknown = true` and drop chance is returned as `null`. The UI displays **`Unknown`**, never `Always`.

**Example:** `GlobalLootList` references `MyChanceNoneGlobal = 75`. Effective base chance = `100 - 75 = 25%`.

### 4. `Calculate From All Levels`

Flag `LeveledItem.Flag.CalculateFromAllLevelsLessThanOrEqualPlayer` controls which entries with `entry.Level <= playerLevel` are eligible:

- **Flag ON (or `Use All` ON):** All entries with `entry.Level <= playerLevel` are eligible.
- **Flag OFF (and `Use All` OFF):** Only entries within `iLevItemLevelDifferenceMax` below the highest eligible entry level (`maxEligible`) are eligible: `entry.Level >= maxEligible - levelDifferenceMax`.

### 5. `iLevItemLevelDifferenceMax`

`SkyrimRecordCatalog` reads the winning value of the `GMST` game setting `iLevItemLevelDifferenceMax` (default `0` if absent).

**Example:** `SwordList` (flag OFF) has `Iron Sword` (Lv 1), `Steel Sword` (Lv 8), `Orcish Sword` (Lv 12). Player level is `15`, so `maxEligible = 12`.
- If `iLevItemLevelDifferenceMax = 0`: only `Orcish Sword` (Lv 12) is eligible (`100%`).
- If `iLevItemLevelDifferenceMax = 5`: entries from Lv `7` to `12` are eligible (`Steel Sword` `50%`, `Orcish Sword` `50%`).

### 6. Nested Lists

`DropChanceCalculator.CombineNestedChance` multiplies parent and child percentages: `parent * child / 100`.

For linked-list cards in `BuildListDetail`, `SkyrimRecordCatalog.ComputeListAnyDropChancePercent` computes the chance that a child list yields **at least one** item:

- If a child list is `Use All`: `ownDrop * (1 - ∏(1 - subDrop_i / 100))`.
- If a child list is pick-one: `ownDrop * average(subDrop_i)`.
- If the child list (or any nested eligible sublist) has an unresolved global `Chance None`, the result is `null` (`Unknown`).

**Example:** `SoldierGear` (`Use All`, `ChanceNone = 0`) contains `Symbol10` (`ChanceNone = 90`, 8 amulets).
- Entry chance in `SoldierGear` = `100%`.
- Child list's chance to drop anything = `10%`.
- Combined linked-card chance = `100% × 10% = 10%`.

### 7. Full Sets and Enchanted Piece Breakdown

`BuildFullSetCard` detects complete outfit sublists (`Use All` lists with at most one competing base piece per body slot; shields are split out as separate cards). For each piece slot, `AnalyzeSetPartEntry` inspects the entry or sublist:

- Shows the chance of a plain piece, an enchanted piece, or missing (due to sublist `Chance None`).
- At the set level, reports the chance that at least one piece is enchanted: `1 - ∏(1 - pieceEnch_i / 100)`.

**Example:** A 4-piece set where each slot is `95%` plain and `5%` enchanted has a `1 - 0.95^4 ≈ 18.5%` chance that at least one piece is enchanted.

### 8. Level Ranges

`ComputeLevelRanges` groups adjacent player levels that yield identical eligible sets into range buttons (for example `[1–9]`, `[10–35]`, `[36 and up]`). A list with only one range hides the level bar; more than `6` ranges switches to a dropdown. Lists open on the highest range by default.

## What Is Approximated

- **Runtime systems:** Perks, quest scripts, SKSE plugins, encounter zones, and runtime patchers can change `GLOB` values, drop rates, or NPC levels dynamically. Those runtime changes are not simulated.
- **CSV report depth cap:** `SkyrimRecordCatalog.CollectReportItems` stops recursing past depth `16` (and guards cycles with a `visiting` set).
- **Duplicate item rows across branches in CSV:** `CollectReportItems` sums branch probabilities clamped at `100%` (`Math.Min(1.0, cur.Prob + weight)`). When two independent `Use All` branches can both drop the exact same `FormKey`, this is an upper-bound approximation rather than `1 - ∏(1 - p_i)`.
- **Independent picks across slots:** Set-level "at least one enchanted" assumes each slot's sublist rolls independently.
