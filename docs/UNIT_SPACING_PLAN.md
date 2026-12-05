# Unit spacing plan (wall distance, spacing along / across, rows)

Draft 05/12/2026; user answers recorded 05/12 (section 5). Steps S0-S9; progress in section 9. S0-S7 done, S8 (scenarios) and S9 (milestone run on machine Admin) pending. Style as `docs/UNIT_FAMILIES_PLAN.md`.

## 1. User request

1. Non-ducted units (cassette `FCU-CAS` / `IU-CAS`, wall `FCU-WALL` / `IU-WALL`, ceiling `IU-AP-TRAN`, floor standing `IU-TU-DUNG`):
   only two kinds of distance are needed: wall to unit, and unit to unit, in both directions (along and across the room).
2. Ducted units (`FCU-DUCT`, `IU-DUCT`, `IDU`): only diffuser to wall, and diffuser to diffuser, in both directions.
3. Is there an option to arrange units in several rows? If not, add one.

## 2. Current behaviour (facts)

- No multi-row or grid layout exists anywhere. Every family puts all units of a room in ONE row.
- Cassette (`UnitMount.Cassette`): `UnitPlacer.Place(polygon, count, width, height, clearance)` (`UnitPlacementCore.cs:906`) works in the frame
  of the dominant wall direction, cuts the long direction into `count` equal slabs (`:930-931`) and puts one unit at the roomiest point of
  each slab (`Find`, `:1002`). The spacing between units is therefore not a setting: it follows the slab. Only the wall clearance is a
  setting (`UnitSettings.Clearance`, default 600, 0-5000, `:367-383`; dialog key `clearance`, `:423`; MCP `clearance`). If it does not fit,
  the clearance falls back to 0 and the unit is flagged `Fits=false` (`:927`, `:941`).
- Wall / ceiling / floor families: `UnitWalls.Choose` picks ONE wall (next to WC / balcony, else exterior, else longest);
  `UnitWalls.PlaceBacked` (`UnitPlacementCore.cs:1323`) puts the `count` units back to the wall at `(k+0.5)/count * wall.Length`
  (`:1332`). No wall distance (the back touches the wall), no spacing setting. `UnitPlacer.UnitGap = 300` (`:836`) is used only for the
  `Fits` flag (`:1329`), not to place anything.
- Ducted / packaged: `DuctedPlacement.Place` (`UnitAssemblyCore.cs:1173`) uses the same single wall and the same `(k+0.5)/count` spread
  (`:1208`); the rearmost solid part of the assembly is `offset_mm` from the wall (`:1203`, `:1209`); the assembly is the template sample, so
  the diffusers are where the sample puts them, moved only by `flex_mm` (the diffuser at a flex end slides along the chord,
  `AssemblyPlacer.StretchFlex`, `:465-538`, flex 300-3000 mm clamped with a warning, `:483-494`) and `reach_mm` (rigid `REC_` duct lengthened first,
  then flex up to max 3000, `ToReach`, `:818-922`). Diffusers never move sideways; the spacing of the diffusers of one unit is fixed by
  the sample variant (1 / 2 / 4 diffusers). `AssemblyFit.Place` (`:721`) shortens rigid parts (to 200 mm, `MinRigidMm`) and flex when the room is
  shallow, and drops the box over a reducer.
- Several ducted units per room ARE supported (`count` from the load, `MaxUnitsPerRoom` 6, or `units` per room), but only side by side on the
  one wall, one assembly per unit; there is no check for assemblies overlapping each other, only `Fits` by width (`:1205`).
- Where the settings live today: `UnitSettings` dialog / bridge (`clearance`, `maxunits`, ...); `unit_profiles.json` per room type
  (`family, variant, flex_mm, offset_mm, reach_mm`); per room: `RoomUnitPlan` / review row `Family, Model, Units, Variant, FlexMm, OffsetMm,
  ReachMm` (`LoadUnitsCore.cs:86-90`), ops `set_offset` (0-5000, `:932`), `set_reach` (300-30000, `:952`), `set_flex`, `set_variant`, `move_part`;
  MCP `propose_units` / `propose_load_units` `rooms=[{room, family, model, units, variant, flex_mm, offset_mm, reach_mm}]`
  (`aitools/units.py:62-112`), `set_unit_profile`.

## 3. Design

Four numbers describe a layout; the same four for every family (the meaning of "wall" and "unit" changes with the family).

| Setting | Key | Meaning | Default (ASSUMPTION) | Range |
| --- | --- | --- | --- | --- |
| Wall distance | `wall_mm` | minimum distance to every wall: non-ducted unit body edge; ducted nearest diffuser EDGE (see 3.3) | wall units 0 (backed); every other family 2000 (user, 05/12); gaps win on conflict | 0-5000 |
| Gap along | `gap_along_mm` | clear distance between neighbours in the same row: non-ducted unit edge to unit edge, ducted diffuser edge to diffuser edge | 0 = auto (equal spacing as today) | 0 or 300-10000 (as built: gaps in (0,300) are accepted with a warning in the dialog / review ops, refused in room items of the bridge and in Python) |
| Gap across | `gap_across_mm` | same, between rows | 0 = auto (equal spacing) | 0 or 300-10000 |
| Rows | `rows` | number of rows; 0 = auto | 0 | 0-10 (as built: 0 = auto only for cassettes; wall / ceiling / floor and ducted units use one row when rows is 0 or 1) |

`clearance` / `offset_mm` stay aliases. 0 = "as today" for the gaps and rows, so existing profiles and drawings change nothing. A value below 300 (`UnitGap`) is accepted but warned (as built: ducted units have no default wall distance, `wall_mm` unset keeps `offset_mm`, user answer 11).

### 3.1 Rows

- Fixed: `rows = n` gives n rows and `ceil(count / n)` columns; the last row has the remainder and is centred.
- (As built: auto rows apply to cassettes only; wall / ceiling / floor and ducted units take rows 0 as one row.) Auto (`rows = 0`, ASSUMPTION): 1 row when `count <= 3` or the room's long / short side ratio >= 2; otherwise
  `rows = round(sqrt(count * short / long))` limited to 1..count; columns = `ceil(count / rows)`.
- Grid frame: the room's dominant wall direction as `UnitPlacer.Place` uses (`DominantAngle`); "along" = the long axis of the room,
  "across" = the short axis (user answer 2).
- Non-ducted, wall families: rows run away from the chosen wall (row 1 on the wall, row 2 `depth + gap_across` further). Cassettes: the slab
  scheme (`Place`) becomes a grid of cells: the room's usable box (inside `wall_mm`) divided into `rows x cols` cells, each unit centred in
  its cell and searched with `Find` for the roomiest point; with a fixed gap the group is centred in the room and the pitch is
  `width + gap_along` / `height + gap_across`.
- Ducted: each row is one `DuctedPlacement` pass from the chosen wall; row r uses the rear distance `offset + r * (assembly depth + gap_across)`
  (all rows face the same way). All rows face the same way (user answer 4).

### 3.2 Non-ducted

`wall_mm` replaces `clearance` for cassettes (`clearance` stays as an alias: same value, same dialog key). Wall units keep the back on the wall
by default (`wall_mm` 0); a value above 0 lifts the unit off the wall (useful for floor standing units). `gap_along_mm` / `gap_across_mm`
replace the `(k+0.5)/count` spread when above 0; when 0 the old equal spread is used. If the pitch does not fit the wall / room: shrink the gap
down to 300, then keep the equal spread and flag `Fits=false` with the warning.

### 3.3 Ducted (diffusers)

- A diffuser position is the centre of the diffuser block (as `SupplyReach` measures, `UnitAssemblyCore.cs:798`); user answer 1: edge, round diffusers at quadrant points.
- Diffuser to wall: the unit's rear distance `offset_mm` is the old input. New: if `wall_mm` is given, `offset_mm` is DERIVED (not stored): place the
  assembly flat (as `DuctedPlacement.Place` already does at `:1192`), measure the distance from the rear of the assembly to the diffuser nearest the
  chosen wall in the flow direction, and set `offset = wall_mm_distance_to_diffuser - that distance`. So `wall_mm` and `offset_mm` are two ways
  to say the same thing: `wall_mm` wins when both are set (offset_mm stays the profile default); a negative result (the assembly would stick
  out behind the wall) is clamped to 0 with a warning.
- Diffuser to diffuser: units are spaced so that the nearest diffusers of neighbours are `gap_along_mm` apart: pitch = (extent of the
  diffusers of one unit along the row, from the sample) + `gap_along_mm`, never less than the unit body width + `UnitGap`. The spacing between
  the diffusers INSIDE one unit IS also set (user answer 3): diffusers move like `move_part` + `reconnect_flex`, flex <= 3000 (warn), carried diffusers (S0) only
  along their rigid duct (sideways: warning), and two diffusers on opposite sides keep the unit centred.
- Across (between rows, or the distance diffuser to the front wall): the diffusers' position along the flow axis is `reach_mm` from the
  unit (rigid duct first, then flex <= 3000 as today); the rows are `gap_across_mm` apart measured diffuser to diffuser. When this needs more reach
  than the room or the 3000 mm flex allows, `ToReach` already stops and warns ("chua dat"): keep that, and add the warning with the gap actually reached.
- Flex <= 3000 and rigid ducts stay as they are: the new settings move the UNIT; only `reach_mm` (derived from the requested diffuser gap across
  or wall distance when `reach_mm` is not set) changes duct lengths, through the existing `AssemblyFit` code.

### 3.4 Interaction with existing settings

- `clearance` = alias of `wall_mm` for non-ducted (as built: default 2000, wall units 0, not 600); kept in the dialog, MCP and the bridge text (`clearance=`, `UnitSettings`).
- `offset_mm` stays (unit side, ducted); `wall_mm` (diffuser side) overrides it. `reach_mm` stays; when `gap_across_mm` or `wall_mm` need a reach it is used
  only if `reach_mm` is 0.
- `units` / `max_units` unchanged (how many). `rows` only arranges them.
- Precedence per room: review row value > project dialog value (> room type in `unit_profiles.json`) > default.

### 3.5 Conflicts and warnings (Vietnamese, in the review table and the dialog log)

Sample geometry is fixed; flex <= 3000 mm; diffusers inside the room; `AssemblyFit` shortening. Warnings: gap smaller than 300; grid does not fit the
room (gap shrunk to X, or units placed at the equal spread); `wall_mm` forces the assembly behind the wall (offset clamped to 0); the diffuser gap
needs a flex above 3000 (reach limited, the gap reached is shown); diffusers of a row outside the room; rows x columns does not match `units`
(the last row is partial); assemblies of neighbours overlap (new check in `AssemblyChecks`, ducted).

## 4. Settings: where each lives

- Project defaults: the placement dialog (`HVACPLACEUNITS` and the `HVACLOADUNITS` options): new fields "Wall mm", "Gap along mm", "Gap across mm",
  "Rows (0 auto)"; stored in the same bridge text as `clearance` (`UnitSettings`, keys `wall`, `gapalong`, `gapacross`, `rows`).
- Per room type: `unit_profiles.json` gets optional `wall_mm`, `gap_along_mm`, `gap_across_mm`, `rows` per profile (the file today holds only
  ducted profiles; non-ducted families take the new keys from a new optional top-level `layout` block per room type, ASSUMPTION: same file,
  same readers `AssemblyLibrary.ProfileFor` and `aitools/units.py`).
- Per room: review row fields + columns "Wall", "Gap L", "Gap W", "Rows" in `ReviewPalette.cs`, and ops `set_wall`, `set_gap_along`, `set_gap_across`,
  `set_rows` (0 or none = the profile / project value), checked as `set_offset` is (`LoadUnitsCore.cs:932`).
- MCP: see section 7.

## 5. User answers (05/12)

These replace the former open questions and override the ASSUMPTIONS above where they differ.

1. Diffuser-to-wall and diffuser-to-diffuser distances are measured to the diffuser EDGES; a round diffuser is measured at its quadrant points
   (so sections 3.3 "centre of the diffuser block" becomes "edge of the footprint").
2. "Along / across" = the room's long axis (also for ducted units).
3. Diffuser spacing also applies BETWEEN THE DIFFUSERS OF ONE UNIT, not only between units. Diffusers are moved and their flexible ducts redrawn the
   way `move_part` + `reconnect_flex` already do (`FlexDuctCore`); flex <= 3000 mm (warn beyond). A diffuser carried by a rigid duct (step S0) moves only
   along that duct; sideways is not possible: warning. RULE: when two supply (or two return) diffusers lie on opposite sides of the unit, the unit stays
   centred between them (equal distance), as when flexes are edited today (S3 checks what the existing flex edit does and reuses it).
4. Several rows of ducted units: all facing the same direction.
5. `rows`: both. 0 = automatic from the room shape, n = fixed number of rows. No per-row unit count.
6. "Which wall is diffuser-to-wall measured to": the user answered "bo viec set" (drop the setting): there is no choice of wall; `wall_mm` is a
   MINIMUM distance to every wall of the room (confirmed by the user 05/12).
7. `clearance` / `offset_mm` stay as aliases of the new setting (old calls keep working).
8. Defaults: wall-mounted units `wall_mm` = 0; every other family `wall_mm` = 2000 mm. When the wall distance conflicts with the unit-to-unit or
   diffuser-to-diffuser gaps, the GAPS WIN: the wall distance is reduced and a warning goes into the review table.
9. Wall units on several walls: out of scope.
10. New requirement: the "Var." column of the HVACLOADUNITS review palette (`ReviewPalette.cs`) offers a DROP-DOWN of the variants available for that row's
    model (from the assembly library read from the template), not free typing. `review_edit` `set_variant` and `propose_*` `rooms[].variant` refuse an unknown
    variant and return the list of valid ones; `review_read` rows return the available variants so the AI can choose (step S4a).
11. (05/12, after S4) Defaults stay as built: non-ducted `wall_mm` 2000 (wall units 0, back on the wall); ducted units have NO default wall distance: when
    `wall_mm` is not set at any level, the old `offset_mm` places the unit ("giu nguyen nhu ban dau"; a 6000 mm default was considered and dropped). User wording: "ducted units need NO default wall distance; the 2000 mm wall value is a minimum, used only when the user or the AI asks for it".

Folded into the design: 3.1 grid frame = long axis; 3.3 uses diffuser edges, also inside one unit (moved with the `move_part` / `reconnect_flex` code, flex
<= 3000, carried diffusers only along their duct, opposite diffusers keep the unit centred); 3.4 aliases kept; default table `wall_mm` 0 (wall units) and 2000
(others); gaps override `wall_mm`; ducted rows face one direction; no wall choice.

## 6. AutoCAD and ZWCAD

S0 is in the CAD-free core only (`UnitAssemblyCore.cs`; the writer reads the new `on` field only through the placed result). The core is CAD-free (`UnitPlacementCore.cs`, `UnitAssemblyCore.cs`, `LoadUnitsCore.cs`); the same sources build for ZWCAD through `ZwMap.targets`,
no `#if ZWCAD` expected. Dialog fields and palette columns are WinForms code shared by both (as the existing columns). Scripted scenarios,
written only in the last test step and run on BOTH CADs (`tests/Scripted`, `tests/Zw`): `units_grid_cassette` (2 rows x 3 in a deep room, gaps checked in
the committed blocks), `units_wall_gap` (wall units with a gap, back off the wall), `units_ducted_gap` (two ducted units with a diffuser gap,
`wall_mm`), `units_ducted_rows` (two rows), `loadunits_set_rows` (review ops `set_rows`, `set_gap_along`). Placement is read back from the committed
blocks and the `HVACAI_UNITPART` diffusers.

## 7. AI host

- `propose_units` / `propose_load_units`: new optional per-room keys `wall_mm`, `gap_along_mm`, `gap_across_mm`, `rows` (in `rooms=[...]`, validated in
  `aitools/units.py` with the ranges of section 3) and the same four as project defaults next to `clearance` (which stays). `set_unit_profile` takes them per room type.
- `review_edit` ops (`review_edit` on a window the AI opened or the user opened by hand): `set_wall`, `set_gap_along`, `set_gap_across`, `set_rows`;
  `review_read` returns the four values (as built: the reached gaps are not returned). `move_unit` is unchanged (a manual move overrides the grid for that unit).
- `review_read` rows return the available variants; `review_edit` `set_variant` and `rooms[].variant` refuse an unknown variant with the valid list (S4a).
- Update the `mcp_server.py` docstrings and the Vietnamese brief generated by `hosts/setup-ai-hosts.ps1` (rerun it; test `tests/test_ai_hosts.py`).
  What the user does in CAD: nothing new; selection, the review window, Commit / Cancel and the Yes/No stay the user's; the AI only proposes the numbers.

## 8. Steps

No new `.cs` file is needed: the grid helper goes into `UnitPlacementCore.cs` as a static class beside `UnitPlacer` (a new file only if it grows
past about 300 lines, then it needs approval). Files likely to change: `UnitPlacementCore.cs`, `UnitAssemblyCore.cs`, `LoadUnitsCore.cs`, `HvacPlaceUnits.cs`,
`ReviewPalette.cs`, `BridgeHandlers.cs`, `unit_profiles.json`, `aitools/units.py`, `aitools` cad tools, `mcp_server.py`, `hosts/`, the tests of the touched core.

| Step | Content | Checks |
| --- | --- | --- |
| S0 | Sample reader and placement (`UnitAssemblyCore.cs`): diffusers recognised by name ("diffuser", "linear", "grill"), claimed when they touch any found part, `on` = rigid duct carrying a diffuser; ExtendRigid / TrimRigid / AssemblyFit / ToReach / `keep_diffusers` move it with the duct end | `-Only Unit,Load`, add-in build |
| S1 | Grid helper (core): rows / columns (auto and fixed), pitch from gaps, cells; unit tests of the arithmetic | `run-core-tests.ps1 -Only Unit` |
| S2 | Non-ducted: cassette grid in `UnitPlacer.Place`, `PlaceBacked` rows and wall gap; `wall_mm` / `clearance` alias; defaults 0 (wall) / 2000; `UnitSettings` keys | `-Only Unit,Load` |
| S3 | Ducted: diffuser edges, pitch from the diffuser extent, diffusers inside one unit moved with the `move_part` / `reconnect_flex` code (centred unit between opposite diffusers, carried diffusers along their duct only), derived offset from `wall_mm`, rows (same direction), gaps win over the wall distance, neighbour overlap check, warnings | `-Only Unit` |
S3 is split (05/12): S3a = between units, rows, wall distance, overlap check (done); S3b = diffusers inside one unit (`move_part` / `reconnect_flex` code, centred unit, carried diffusers).
| S4 | Review rows, ops `set_wall` / `set_gap_along` / `set_gap_across` / `set_rows`, profile keys in `unit_profiles.json` and `RoomAssemblyProfile` | `-Only Unit,Load` + Python unittest |
| S4a | Variant drop-down: palette "Var." column lists the variants of the row's model; `set_variant` and `rooms[].variant` refuse unknown values with the valid list; `review_read` rows return the available variants | `-Only Load`, Python unittest |
| S5 | Dialog fields (`HVACPLACEUNITS`, `HVACLOADUNITS`) and palette columns, bridge settings text | build both csproj; core tests |
| S6 | Python: `aitools/units.py`, `set_unit_profile`, `propose_*` params, `mcp_server.py` docstrings, host brief via `setup-ai-hosts.ps1` | `venv\Scripts\python.exe -m unittest tests.test_aitools tests.test_bridge tests.test_ai_hosts` |
| S7 | Docs: plan progress, one line in CLAUDE.md, `docs/COMMANDS.md`, new manual checks in `docs/MANUAL_TESTS.md` | none |
| S8 | Scripted scenarios (section 6, plus a variant drop-down / unknown-variant case), written and run on AutoCAD and ZWCAD | the scenarios only |
| S9 | Milestone: one full two-CAD run on machine Admin (may be merged with P5 of `docs/AI_EDIT_FLEX_PLAN.md`) | `run-zw-tests.ps1 -Suite all` + AutoCAD scripted |

During S0-S7 only C# core tests and Python unittest run; scenarios are written and run only in S8.

## 9. Progress

- S0 done 05/12: `UnitAssemblyCore.cs` (`IsDiffuserName`, named diffusers claimed from any found part, `AssemblyPart.On`, `AssemblyFit.Downstream(sample, ...)`, `RigidCapacity`, `ForUnitMove`); `UnitCoreTests` cases `DiffuserNameAndCarrierCase`, `CarriedDiffuserPlacementCase`; template golden unchanged (38 samples, none carried); manual T92. Not done: `move_part` sideways of a carried diffuser (S3 warns).
- S1 done 05/12: `UnitPlacementCore.cs` new `UnitGrid` (+ `GridCell`): `Shape`, `RowCounts`, `Pitch` (gap / shrink to 300 / equal-spread fallback with fits=false), `Cells`, `ValidGap/ValidRows/ValidWall`, `DefaultWallMm`; not wired in yet (S2/S3). `UnitCoreTests` case `UnitGridCase`; Unit core suite passes (3 locales).
- S2 done 05/12: non-ducted placement uses the grid. `UnitSettings` gets `WallMm` (-1 = family default via `WallFor`: 0 wall units, 2000 others), `GapAlongMm`, `GapAcrossMm`, `Rows`; `Clearance` is a property aliasing `WallMm`; text keys `wall`/`gapalong`/`gapacross`/`rows` (`clearance=` still read, now serialised as `wall=`). `UnitPlacer.Place(..., wall, gapAlong, gapAcross, rows)` (cells + `Find`, or pitch when a gap is set) and `UnitWalls.PlaceBacked(..., wallMm, gapAlong, gapAcross, rows, polygon)` (rows=0 means one row there); old overloads kept. Conflicts: wall down to 0, then gap down to 300, then equal spread with `Fits=false`; Vietnamese warnings in `PlacedUnitPose.Warning` (first unit) flow into `PlannedUnit.Warnings`. The placement dialog keeps WallMm unset unless the user changes the shown value (S5 adds fields). `UnitCoreTests`: 4 new cases; no old expectation changed (old overloads untouched).
- S3a done 05/12: `DuctedPlacement.Place(..., reachMm, wallMm, gapAlongMm, gapAcrossMm, rows)` (old overload kept; the new one delegates to it when wall = -1, gaps 0, rows <= 1). Diffuser EDGES (`AssemblyChecks.DiffuserBox`, plan-view bounding box). `wall_mm` set: offset derived = wall_mm - (rear to nearest diffuser edge), clamped to 0 with a warning; `AssemblyChecks.WallDistance` warns for any diffuser edge nearer than wall_mm to any wall (nothing moved). Gap along: pitch = max(diffuser extent + gap, body width + 300), group centred; conflict order end-wall distance, gap down to 300, equal spread with `Fits=false`. Rows (rows > 1; 0/1 = one row): same direction, row rear = previous row front diffuser edge + gap_across (0 = assembly depth + 300). New check `AssemblyChecks.AssembliesOverlap` (warning on the later unit); warnings in `DuctedPlacement.Warnings` -> `PlannedUnit.Warnings`. `HvacPlaceUnits.PlaceRoom` passes `settings.WallMm` raw (-1 keeps the profile / explicit `offset_mm` as today, so the 2000 default of `WallFor` is NOT yet applied to ducted units), gaps and rows. Tests: `DuctedSpacingCase`; golden unchanged.

- S3b done 05/12: `AssemblySpread.Apply` (UnitAssemblyCore.cs) spaces the diffusers of one ducted unit (same role, same row) so the clear gap between EDGES is `gap_along_mm`; it works on a copy of the sample (diffuser offset / footprint along local X, flex redrawn with FlexDuctCore) before `AssemblyFit`, called first in the S3a `DuctedPlacement.Place` overload so the pitch uses the extent after the move; row centred on the unit when it has diffusers on both sides; flex <= 3000 else spread limited with a warning giving the gap reached; a row with a carried diffuser (`On`) is left unchanged with a warning (the other diffusers of that row do not move either); the row of units is centred on the diffuser group centre when gap_along > 0. Test `InUnitDiffuserGapCase`.
- S4 done 05/12: per-room `WallMm` / `GapAlongMm` / `GapAcrossMm` / `Rows` (nullable) on `LoadUnitsRow` (also in the `HVACAI_LOADDRAFT` tag, indices 12-15), `RoomUnitPlan`, `RoomUnitOverride`; review ops `set_wall` (0-5000), `set_gap_along` / `set_gap_across` (0 or 300-10000, (0,300) accepted), `set_rows` (whole 0-10), null/negative clears (`LoadUnitsModel.CheckSpacing`); bridge room items `wall_mm`, `gap_along_mm`, `gap_across_mm`, `rows` (stricter: gaps (0,300) refused); `review_read` rows return the set values (reached gaps not yet); `unit_profiles.json` profile keys + optional top-level `layout` block (`RoomSpacing`, `ProfileFile.SpacingFor`); precedence in the pure `UnitSpacing.Resolve` (row > project > room type > default). The ducted default wall stays today's `offset_mm` behaviour (`UnitSpacing.DuctedDefaultWallMm = -1`; user decision 05/12, section 5 item 11). No palette columns / dialog fields (S5), no MCP docstrings (S6; `aitools/cad_tools.py` op list only).

- S4a done 05/12: the Var. column of the HVACLOADUNITS palette is a per-row drop-down ("auto" + `AssemblyLibrary.VariantsFor(family, model)`, refreshed at each Fill; read-only for non-assembly rows; no free typing); core op `set_variant` refuses an unlisted variant with the valid list (`LoadUnitsModel.LibraryProvider` / `VariantsFor`; no library or no known model: accepted as before); `review_read` rows carry `variants`. propose_load_units `rooms[].variant` is checked by that op refusal (listed under room_options_refused); propose_units keeps `Pick`'s nearest-variant fallback with a warning (no model known at argument time). Manual check: in HVACLOADUNITS pick a ducted row, open Var., see auto + the model's variants, change Model/Family and see the list change (add to T92 later).
- S5 done 05/12: placement dialog (`HVACPLACEUNITS`; `HVACLOADUNITS` has no dialog of its own, it reads the remembered `UnitSettings` or the bridge args) has "Wall mm (clearance)" (WallMm stays -1 unless changed or already set), "Gap along mm (0 auto)", "Gap across mm (0 auto)", "Rows (0 auto)", validated and stored by the pure `UnitSettings.TryApplySpacingText` (gap 0 or 300-10000, (0,300) accepted with a message, rows whole 0-10; Save drops nothing now). HVACLOADUNITS palette: columns Wall, Gap L, Gap W, Rows after Reach mm (`FlagsColumn` 13 -> 17; bold = the room's own value, else the effective value row > project > room type > default, 0 of a gap / rows shown "auto"; empty clears; editable where Model / n are) through `SetWall` / `SetGapAlong` / `SetGapAcross` / `SetRows` -> ops `set_wall` / `set_gap_along` / `set_gap_across` / `set_rows` (test-mode `SimulateEdit` handles them); hint label updated; bridge `settings` echo of `propose_units` / `propose_load_units` carries `wall_mm`, `gap_along_mm`, `gap_across_mm`, `rows` (MCP params stay S6; the settings text already had the keys since S2). Manual check (WinForms, not tested): HVACPLACEUNITS shows the four fields, a gap of 200 warns on OK, 6000 wall is refused and the values come back next run; HVACLOADUNITS: type 1500 in Wall of a row, it turns bold and the units move; clear the cell and it returns to the effective value (add to T92).
- S6 done 05/12: MCP side. `propose_units` / `propose_load_units` take `wall_mm`, `gap_along_mm`, `gap_across_mm`, `rows` (project defaults; `clearance` stays, alias of `wall_mm`, both given and different = error; gap in (0,300), wall over 5000, rows over 10 refused in Python like the bridge's room items); `rooms[]` items take the same four; `set_unit_profile` writes them on the profile (ducted) AND in the top-level `layout` block (other families), `get_unit_profiles` shows them (null = not set). C# (small): the bridge did not accept the project args, so `BridgeUnitsArgs` / `BridgeLoadUnitsArgs` got `wall_mm` / `gap_along_mm` / `gap_across_mm` / `rows`, validated in `CheckUnits`, applied to `UnitSettings` in `BridgeHandlers`; BridgeCoreTests extended. Docstrings, server brief and Vietnamese brief updated (brief stays under the 14000-byte test limit). Tests: test_aitools, test_bridge, test_ai_hosts (needs PSExecutionPolicyPreference=Bypass here) and the Bridge core suite pass; no CAD run.
- S7 done 05/12: docs
- Fix 05/12: legacy clearance applies to non-ducted only; ducted wall only from wall/wall_mm
