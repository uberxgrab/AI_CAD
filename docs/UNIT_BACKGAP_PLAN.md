# Back-to-back gap (`gap_back_mm`), hideable palette columns, total unit kW

Draft 07/12/2026, user answers recorded the same day (section 5). Steps B1-B5; progress in section 10. Builds on
`docs/UNIT_FACING_PLAN.md` (F0-F4: `row_facing`) and `docs/UNIT_SPACING_PLAN.md` (S0-S7: `wall_mm`, `gap_along_mm`, `gap_across_mm`,
`rows`). Style as those plans. Three independent parts: A = the new gap (B1, B2, B4), B = hide / show columns (B3), C = total kW column (B3, B4).

## 1. User request

A. "Add a variable for the distance between two rows of units when the two rows have their backs to each other (with more than 2 rows);
this variable has higher priority than the diffuser gap variable (`gap_across_mm`, column 'Gap W')." This REVERSES answer 2 of 06/12 in
`docs/UNIT_FACING_PLAN.md` ("no separate rear gap"; the plan was revised the same day to drop `gap_rear_mm`). Now the user wants it.

B. In the `HVACLOADUNITS` review palette: right-click on a column header shows a menu listing every column with a check mark to hide / show
it, plus "Hien tat ca" (show all). The choice is remembered across sessions.

C. A new read-only column with the ACTUAL total rated capacity of the units chosen for the room (the user declined a % column: only the
total kW), recomputed when model / count / family changes, also returned to the AI in `review_read`.

## 2. Current behaviour (facts, 07/12)

- `row_facing` `face` / `back` (F1): `DuctedPlacement.PlaceFacing` (`cad_addin/src/UnitAssemblyCore.cs` around line 1925, `RowSides` around 2048)
  places every gap between rows with ONE value, `gap_across_mm`, else `UnitSpacing.FacingGapMm` = 3000 (line 227). At a rear-to-rear pair
  the ducted measure is the diffusers BEHIND the body centre, else the nearest supply diffuser. Cassettes (`UnitPlacer` grid,
  `UnitPlacementCore.cs` around lines 1159-1330, `headUp` alternation at line 1332) use body edges; `gapAcross` 0 becomes 3000 at line 1223.
- Rear-to-rear pairs in rows 1..n: `back` pairs are rows 1-2, 3-4...; `face` pairs are rows 2-3, 4-5... (row 1 rear is on the wall side);
  `same` has none.
- Spacing keys travel through `RoomSpacing` (`UnitAssemblyCore.cs` around line 163), `SpacingValues` (line 199), `UnitSpacing.Resolve`
  (line 252; row > project settings > room-type profile > default, project value counts only when > 0), `UnitSettings`
  (`UnitPlacementCore.cs` around lines 447-606, file lines `gapacross=`, `row_facing=`), the dialog (`UnitPlacementForm.cs`, `PlaceUnitsOptions`
  lines 46-80, field around 213 and 513), `RoomUnitPlan` / `RoomUnitOverride` (`HvacPlaceUnits.cs` around 209-321), the review row
  (`LoadUnitsRow` `LoadUnitsCore.cs` lines 99-145, `HasSpacing` line 106; `LoadUnitsReview.cs` lines 54-63, 345-351, 1110), the draft tag
  and the bridge (`BridgeCore.cs` args lines 2576-2660, validation 2907-2983, ops 3062; `BridgeHandlers.cs` echo 1112 / 1178, op mapping 1234,
  project args 1884, rooms 1953, settings echo 2051). Every spacing key is its own review op (`set_wall`, `set_gap_along`, `set_gap_across`,
  `set_rows`, `set_facing`; `LoadUnitsCore.cs` around line 1186; the palette column to op map `LoadUnitsReview.cs` line 1949).
- Draft tag `HVACAI_LOADDRAFT` (`LoadUnitsTags.RoomValues`, `LoadUnitsCore.cs` lines 322-380): shorter tags stay valid; indexes 11-14 =
  wall, gap along, gap across, rows (-1 = not set), index 15 = facing code (F2). Reader `ReadRoom` (around lines 455-490) reads by length.
  The next free index is 16.
- Palette grid (`ReviewPalette.cs`, `LoadUnitsPalette`): column index constants lines 500-518 (`KeyColumn` 0 ... `GapAcrossColumn` 15,
  `RowsColumn` 16, `FacingColumn` 17, `FlagsColumn` 18); columns created around lines 600-627; `key` hidden at line 628; the fill weights
  array line 629 and read-only list line 632 are by index. `HVACREVIEW` room grid has only 5 columns (not touched).
- The model kW: `UnitModel.Kw` (`UnitPlacementCore.cs` line 17; catalog lists such as the FCU-CAS 2.8 ... 16 kW at lines 159-167, other
  families in `UnitCatalog`). A review row holds `Choice.Model` (one model for the room) and `Units` (the placed / drafted units);
  `review_read` already returns `units` (count) and `unit_kw` (model kW; `BridgeHandlers.cs` lines 1139-1141) but no total.
- No palette setting is persisted today. The add-in keeps user settings as small files `%APPDATA%\HvacAiCadAddin\<NAME>.settings` (text,
  `TestMode.LoadSettings(...)` hook so scripted tests do not touch the user's file: `HVACDUCT.settings`, `HVACDRAIN.settings`,
  `HVACDUCTLINE.settings`, `HVACAIBRIDGE.settings` in `BridgeCore.cs` line 1797).

## 3. Design

### 3.1 Part A: `gap_back_mm`

- New optional spacing key `gap_back_mm` (mm; 0 or 300-10000 like the other gaps; absent = not set). Applies to ducted units and cassettes
  only, as `row_facing`; ignored for the other families (the existing `FacingIgnoredNote` covers it) and when the facing is `same`.
- It applies to EVERY rear-to-rear pair (user answer 1): `back` from 2 rows (1-2, 3-4...), `face` from 3 rows (2-3, 4-5...). Front-to-front
  pairs and the wall distances are unchanged (they keep `gap_across_mm`, else 3000 mm, and `wall_mm`).
- Precedence of the gap at a rear pair: `gap_back_mm` (resolved by the levels of section 4) > `gap_across_mm` (resolved) > 3000 mm default
  of `face` / `back`. Not set at any level: exactly today's behaviour (also the spacing of `same`).
- Measurement (user answer 2): the clear distance between the nearest solid parts of the two rows on the rear side. For each row, the part
  of the assembly that reaches farthest toward the other row, i.e. the nearer one to the other row of (a) the unit body rear edge and
  (b) the diffuser / return grille edge behind it. This differs from F1 at the rear: F1 measured at the diffusers behind the body centre
  and, with none, at the nearest SUPPLY diffuser; the new key measures at whichever solid part is closest, body included. Cassettes: body
  edges (pipe side), as today. `gap_across_mm` keeps its F1 measure when it is the one used at a rear pair (no change of old drawings).
- Implementation shape: `RowSides` already returns front and back edges of a placed assembly; add the body rear edge to the rear
  computation of the new gap only (a second out value or a flag), and in `PlaceFacing` choose per pair which value and which measure to use;
  the re-measure loop on the placed assembly (up to three moves) stays. Cassette grid: the per-pair gap becomes
  `gapBack` for rear pairs, `gapAcross` for the others. Core tests in `tests/UnitCoreTests` (rows 2, 3, 4 for `back` and `face`, ducted and
  cassette, gap_back set / unset / with gap_across set, a unit with no rear diffuser, a unit with a grille deeper than the body).
- Warnings (Vietnamese, as F1): the existing "does not fit" ones; a note when `gap_back_mm` is set and the facing is `same` or one row
  ("gap_back_mm bo qua: khong co hai hang quay lung vao nhau").

### 3.2 Part B: hide / show columns

- Right-click on a column header of the `HVACLOADUNITS` grid: a `ContextMenuStrip` with one `ToolStripMenuItem` per column (header text,
  `Checked` = visible, `CheckOnClick`) and a last item "Hien tat ca". Hook `DataGridView.ColumnHeaderMouseClick` (right button) and show the
  menu at the cursor; the same event works on both CADs.
- Never listed: `key` (always hidden internal), `Room` and `Warnings` (always visible, so a row is always identifiable and a warning is
  never lost; decision 1 of section 11). All other columns, `Type`, `Model`, `n` and the new ones included, can be hidden.
- Hidden columns keep their data and their edit ops (AI `review_edit`, `review_read` and Commit are unaffected: a pure view).
- Persistence: a new small file `%APPDATA%\HvacAiCadAddin\HVACLOADUNITS.settings` next to the others, one line `hidden_columns=wall,gapalong`
  (grid column NAMES, not indexes, so the column inserts of B3 and later do not break it; unknown names ignored). Read when the palette is
  built, written on every change; reading and writing go through the same `TestMode.LoadSettings` style hook so scripted runs never touch the
  user's file. The pure part (parse / serialize / apply a set of names) goes in a small class inside the existing
  `cad_addin/src/ReviewPalette.cs` (decision 2 of section 11; no new `.cs` file), kept free of CAD calls.
- Hiding a column gives its width to the others (`AutoSizeColumnsMode.Fill`, weights stay). The column index constants (lines 500-518) stay
  the identity inside the code; the file stores names only.

### 3.3 Part C: total kW column

- New read-only grid column `unitkw`, header "Tong kW" (decision 3 of section 11), placed after "Units" (before Family). Value = `Choice.Model.Kw` x number
  of units of the row (one model per room, so it is always model x count; with a pinned model the pinned model's kW), shown with one decimal
  (e.g. `3 x 5.6 = 16.8`: only the total `16.8` as the user asked). Empty when the room has no units / no choice (skipped, not cooled).
- Recomputed in the same refresh that fills the grid row (model, count, family and Auto model changes already rebuild the row), no separate
  event.
- Core: one function `LoadUnitsRow.UnitKwTotal` (or a static helper in `LoadUnitsCore.cs`) used by the palette and the bridge; core test.
- `review_read` rows: `unit_kw_total` (kW, 3 decimals, next to `unit_kw` at `BridgeHandlers.cs` line 1141; absent without a choice).

### 3.4 The draft tag (index 16)

`HVACAI_LOADDRAFT` value index 16 = `gap_back_mm` (-1 = not set), after the facing code at 15. Rules:
- the builder writes 17 values only when `GapBackMm` is set (`HasSpacing` includes it); the facing at 15 is then always written (0 when not
  set), so the position is fixed; rows without a back gap keep their old 15 / 16-value tags byte for byte;
- the reader (`ReadRoom`) reads index 16 only when present, so every older tag still reads;
- checklist (the Gap L / Gap W / Rows bug of 05/12 was a field missing from `LoadUnitsReview.WithAssembly`): builder
  (`LoadUnitsTags.RoomValues`), CAD writer (`WithAssembly`, `LoadUnitsReview.cs` line 1110), reader (`ReadRoom`), round-trip test (set only
  `GapBackMm`, set everything, set nothing), review ops (`set_gap_back`, undo / redo copies of the row in `LoadUnitsCore.cs` line 145),
  bridge echo (`review_read`, project and `rooms[]` echo).
- The review op: the existing pattern is one op per key, so add `set_gap_back` (value 0 or 300-10000, empty clears) next to
  `set_gap_across`; extending an existing op would break the pattern and the palette column to op map.

## 4. Settings: where `gap_back_mm` lives

Same levels and precedence as plan S / F (`UnitSpacing.Resolve`): review row / room item > project settings > room-type profile > default.

| Level | `gap_back_mm` |
| --- | --- |
| room-type profile (`unit_profiles.json`, `set_unit_profile`) | optional key `gap_back_mm` (also in the `layout` block like the others) |
| project settings (`HVACPLACEUNITS` dialog, `UnitSettings` file) | numeric field "Back gap" (0 = not set), file line `gapback=` |
| review row (`HVACLOADUNITS` palette) | column "Gap B" after "Gap W", op `set_gap_back` |
| draft tag `HVACAI_LOADDRAFT` | value index 16 (section 3.4) |
| bridge (`propose_units`, `propose_load_units`) | project arg `gap_back_mm` and `rooms[].gap_back_mm` (0 or 300-10000, room item 1-299 refused like the others); echoed in the settings and rows |
| default | not set: `gap_across_mm`, else 3000 mm |

Resolution inside `Resolve`: `v.GapBackMm` by the levels above; the consumer then uses `GapBackMm > 0 ? GapBackMm : GapAcrossMm` (already
resolved, incl. the 3000 default) at rear pairs.

## 5. User answers (07/12)

1. The back gap applies to EVERY rear-to-rear pair: `back` from 2 rows (rows 1-2, 3-4...), `face` from 3 rows (rows 2-3, 4-5...). Not set:
   today's behaviour. Front-to-front pairs and wall distances unchanged.
2. Measured between the two rows from the nearer of the unit body rear edge or the diffuser / grille edge, i.e. the clear distance between
   the nearest solid parts of the two rows on the rear side. Cassettes: body edges (pipe side), as today.
3. Name `gap_back_mm`, palette column "Gap B" after "Gap W"; same precedence levels as the other spacing keys.
4. Ducted units and cassettes only (as `row_facing`).
5. Columns: right-click header menu with check marks and "Hien tat ca"; remembered across sessions; only the `HVACLOADUNITS` grid.
6. Total kW column only (no % column), read-only, after n / Units, also in `review_read`.

## 6. AutoCAD and ZWCAD

Geometry is in the CAD-free cores (`UnitAssemblyCore.cs`, `UnitPlacementCore.cs`, `LoadUnitsCore.cs`); the dialog and the palette are WinForms
shared by both; `ContextMenuStrip` on `DataGridView.ColumnHeaderMouseClick` works in both hosts; the same sources build for ZWCAD through
`ZwMap.targets`, no `#if ZWCAD` expected. The settings file is plain `System.IO`. Build the AutoCAD add-in on machine PC after each C#
step. ZWCAD is not installed on machine PC: its build and the scenario runs happen on machine Admin (P5 / S9 run). A header right-click
menu is a real-mouse feature: manual test in both CADs (no automated test).

## 7. AI host

- Part A: `propose_units` / `propose_load_units` `gap_back_mm` (project default and `rooms[]`, validated in `aitools/units.py`:
  `SPACING_FIELDS`, `spacing_values`, `project_spacing`, `room_options`; `cad_tools.py` `_spacing_args` and the op list at line 1052);
  `set_unit_profile` / `get_unit_profiles` key `gap_back_mm`; `review_edit` op `set_gap_back` (value 0 or 300-10000, none clears);
  `review_read` rows return `gap_back_mm` (the row's own value). Update the `mcp_server.py` docstrings (lines ~496-562, 597-612, 652-674 and
  the host brief line ~795) and rerun `hosts/setup-ai-hosts.ps1` (test `tests/test_ai_hosts.py`).
- Part C: `review_read` rows return `unit_kw_total`; docstring line.
- Part B: no AI host change (a pure view of the user's palette; the AI keeps reading every field whatever is hidden).
- What the user does in CAD: nothing new (selection, review window, Commit / Cancel, Yes/No stay the user's).

## 8. Steps

| Step | What | Files |
| --- | --- | --- |
| B1 | Core `gap_back_mm`: `RoomSpacing` / `SpacingValues` / `UnitSettings` (`gapback=`) / profile key, `UnitSpacing.Resolve`; rear-pair gap and measure (3.1) in `DuctedPlacement.PlaceFacing` / `RowSides` and the cassette grid; note for `same` / one row. UnitCoreTests (section 3.1 cases). | `UnitAssemblyCore.cs`, `UnitPlacementCore.cs`, `tests/UnitCoreTests` |
| B2 | Review window, dialog, bridge: draft tag index 16 (checklist 3.4), op `set_gap_back`, palette column "Gap B", `HVACPLACEUNITS` field, `RoomUnitPlan` / `RoomUnitOverride`, bridge args / validation / echo, `unit_kw_total` helper in the core. LoadCoreTests, BridgeCoreTests. | `LoadUnitsCore.cs`, `LoadUnitsReview.cs`, `ReviewPalette.cs`, `UnitPlacementForm.cs`, `HvacPlaceUnits.cs`, `BridgeCore.cs`, `BridgeHandlers.cs` |
| B3 | Palette: header right-click menu (Room and Warnings not listed) + remembered hidden columns (settings class in `ReviewPalette.cs` + `HVACLOADUNITS.settings`), read-only "Tong kW" column after Units (shifts the column index constants and the weights / read-only arrays; fix the palette test driver and any test using column indexes). Test of the kW total (core); the settings class is checked by the palette test driver where it can be. | `ReviewPalette.cs` (settings class inside it, no new `.cs` file), tests |
| B4 | AI host (section 7). `tests.test_bridge`, `tests.test_ai_hosts`, `tests.test_aitools`. | `aitools/`, `mcp_server.py`, `hosts/` |
| B5 | Scenarios `units_ducted_rows_back_gap`, `units_ducted_rows_face_gap` (3 rows), `units_cassette_rows_back_gap`, `loadunits_set_gap_back` written, not run (Admin, with P5 / S9); docs: this plan's progress, `docs/COMMANDS.md`, one `CLAUDE.md` line, `docs/MANUAL_TESTS.md` T118 and up (highest now T117; check the number before writing: back gap in CAD with 2 and 3 rows, header right-click menu in AutoCAD and ZWCAD, hidden columns survive a restart, Tong kW after changing model / count). | `tests/Scripted`, docs |

## 9. Tests

During B1-B4 only the C# core tests (Unit, Load, Bridge) and the Python tests run; no AutoCAD / ZWCAD run (usage rule of 04/12). The scenarios
and the CAD builds of ZWCAD run on machine Admin only. The C# of B1-B3 goes to an Opus agent with the checklist of 3.4; every agent diff is
reviewed in the main thread. Rerun only the failing suite after a fix.

## 10. Progress

- 07/12: plan written, user answers recorded (section 5). Reverses answer 2 of 06/12 of `docs/UNIT_FACING_PLAN.md`.
- 07/12: user approved the plan and answered the open questions (section 11).
- 07/12 B1 done: `RoomSpacing` / `RoomAssemblyProfile` / `SpacingValues.GapBackMm`, `UnitSettings.GapBackMm` (line `gapback=` written only when
  set), `UnitSpacing.Resolve`, `IsRearPair` / `HasRearPair` / `GapBackIgnoredNote`; ducted `PlaceFacing` per-pair gap and measure with
  `RowSides` out `solidBack` = min(body rear edge, rear diffuser edges); cassette grid per-pair gaps (`UnitGrid.PitchGaps`, scaled together
  when too shallow, at least 300). Trivial pass-through of `spacing.GapBackMm` at the two placement calls of `HvacPlaceUnits.PlaceRoom` (so
  the settings file / profile key already act). UnitCoreTests 36036 passed (3 cultures), Load 1800, Bridge 3066; AutoCAD add-in builds.
  The repository samples exercise the body edge (unit without a rear diffuser) and the grille edge; no sample has a grille in front of the
  body rear edge (the `RowSides` formula is checked directly).
- 07/12 B2 done: `LoadUnitsRow` / `RoomUnitPlan` / `RoomUnitOverride.GapBackMm`; draft tag index 16 (builder `LoadUnitsTags.RoomValues`: 17 values only
  when set, the facing at 15 then written as -1 when not set, not 0, so a back gap alone does not pin the facing to `same`; CAD writer
  `WithAssembly`; reader `ReadRoom`; round trip tested with only the back gap, everything and nothing; 15 / 16-value tags unchanged); op
  `set_gap_back` (`CheckSpacing`, `CloneValues`, palette `SetGapBack`, review script); palette column "Gap B" (index 16; Rows 17, Huong 18,
  Warnings 19; no test driver or scenario used a raw index); `HVACPLACEUNITS` field "Back gap mm (0 not set)" (`UnitSettings.TryApplyGapBackText`);
  bridge `gap_back_mm` in the project args and `rooms[]` (0 or 300-10000), echoed in the settings and rows only when set (older echoes
  unchanged), `review_read` rows `gap_back_mm` and `unit_kw_total` (`LoadUnitsRow.UnitKwTotal`, part C helper). `set_gap_back` is NOT yet in
  the bridge `review_edit` op list: `test_bridge` checks it equals `aitools` `LOAD_UNITS_REVIEW_OPS`, so both lists change together in B4.
  Core tests Load 1899, Unit 36057, Bridge 3090 passed; `tests.test_bridge` 56 OK; AutoCAD add-in builds.
- 07/12 B3 done (`ReviewPalette.cs` only, plus checks in `ReviewRuntimeTest.cs`): column "Tong kW" (`unitkw`, `UnitKwColumn` 9, read-only,
  `UnitKwTotal` with one decimal, empty without a choice / skipped / not cooled; Family 10 ... Gap B 17, Rows 18, Huong 19, Warnings 20; every
  use goes through the constants, no test or scenario used a raw index). Header right-click `ContextMenuStrip` (key / Room / Warnings not
  listed; stays open while ticking, "Hien tat ca" closes it); `LoadUnitsColumnSettings` (Parse / Serialize / Load / Save, no CAD call, never
  throws) in `ReviewPalette.cs` with `HVACLOADUNITS.settings`; test mode goes through `TestMode.LoadSettings` and never writes. Applied when
  the palette is built. `ReviewPalette.cs` is linked into no core test project (WinForms), so the settings class is checked in the headless
  runtime test (`ReviewRuntimeTest` D1: parse / serialize / corrupt text), not run now. Core tests Load 1899, Unit 36057, Bridge 3090
  passed; `tests.test_bridge` 56 OK; AutoCAD add-in builds. Manual: T121-T124 (header menu on AutoCAD and ZWCAD, hidden columns
  survive a restart, "Hien tat ca", Tong kW after model / count / family edits, hiding the column of the current cell).
- 07/12 B4 done (AI host): `gap_back_mm` (0 or 300-10000) in `aitools/units.py` (`SPACING_FIELDS`, `spacing_values`, `project_spacing`, `room_options`, `set_profile` with the `layout` block), `cad_tools.py` (`_spacing_args`, `propose_units`, `propose_load_units`, `set_unit_profile`, op `set_gap_back` in `LOAD_UNITS_REVIEW_OPS` and in `BridgeReviewOpArgs.LoadUnitsOps`), `mcp_server.py` docstrings (also `unit_kw_total` / `gap_back_mm` in `review_read`) and the host-brief line (kept under the 14000-byte test limit). Tests: 4 new in `test_aitools` / `test_bridge`; Python 165 OK; Load 1899, Bridge 3090; add-in builds. The host folder of machine Admin must be regenerated with `hosts/setup-ai-hosts.ps1` to carry the new brief line.
- 08/12 B5 done: scenarios `units_ducted_rows_back_gap`, `units_ducted_rows_face_gap` (3 rows), `units_cassette_rows_back_gap` (settings `gapback=4000`) and `loadunits_set_gap_back` (review ops set_facing back + set_gap_back 4000) written and registered in `Scenarios.cs`, NOT run (machine Admin, with P5 / S9); expectations hold counts / rotations only, positions and gaps to be filled from the first Admin run. Manual T118-T124 in `docs/MANUAL_TESTS.md`. Host folder of Admin to regenerate with `hosts/setup-ai-hosts.ps1`.

## 11. Decisions on the former open questions (user 07/12)

1. Hideable columns: `Room` and `Warnings` are always visible (not listed in the menu); every other column, `Type`, `Model` and `n`
   included, can be hidden.
2. The column-visibility settings code (parse / serialize / apply hidden column names) goes into the existing `cad_addin/src/ReviewPalette.cs`;
   no new `.cs` file.
3. Headers "Gap B" and "Tong kW" are kept.
4. Rear measure at a rear pair with `gap_back_mm` set: the nearest solid part wins (the unit body rear edge or the diffuser / grille edge,
   whichever is nearer the other row), as section 3.1; not "grille first, body as fallback".
