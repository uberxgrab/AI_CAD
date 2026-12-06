# Facing of unit rows (`row_facing`)

Draft 06/12/2026, user answers recorded the same day (section 5). Steps F0-F4; progress in section 10. Builds on
`docs/UNIT_SPACING_PLAN.md` (S0-S7: `wall_mm`, `gap_along_mm`, `gap_across_mm`, `rows`). Style as that plan.

## 1. User request

"In the indoor-unit placement, with two or more rows, the program puts them head of one row to tail of the next. Add an option for rows
to face each other in pairs." The user also asked for the opposite (back to back).

## 2. Current behaviour (facts, 06/12)

- Ducted units (`DuctedPlacement.Place`, spacing overload, `cad_addin/src/UnitAssemblyCore.cs` around line 1720): every row has the same
  rotation `wall.SupplyRotation` (supply side, block +Y, into the room). Row r+1 is placed `gap_across_mm` beyond the front-most diffuser
  edge of row r. So the supply side of row 1 faces the rear of row 2. This followed the user's answer 4 of 05/12 ("all facing the same direction").
- Cassettes (`UnitPlacer` grid, `cad_addin/src/UnitPlacementCore.cs` around line 1075): every unit gets `Rotation = angle` (dominant wall direction).
- Cassette blocks of the template (`FCU-CAS-*`, `IU-CAS *`, changed by the user 06/12, read from a DXF copy): body 950 x 950 at x 0..950,
  y -475..475; the insertion point (0, 0) is the middle of the body's -X edge and is the pipe connection (user answer 06/12); a pipe stub is
  drawn toward -X to x = -185. The code still assumes the OLD block: base point at the middle of the top edge, body centre (0, -475)
  (`UnitCatalog`, `UnitPlacementCore.cs` around line 80, `CentreY = -475` for FCU-CAS and IU-CAS) and the route-draft ports refrigerant
  (475, -300) / drain (475, -650) leaving +X (`RoutePorts.DefaultRules`, `RouteDraftCore.cs` around line 2298). Placed cassettes are
  therefore offset by (475, 475) rotated until F0.
- Turning a unit today: only the AI tool `move_unit` (`rotation`, one committed unit with its assembly, Yes/No in CAD) or the user's CAD `ROTATE`.
  The `HVACLOADUNITS` op `move_unit` does not turn.

## 3. Design

### 3.1 The setting

`row_facing` = `same` | `face` | `back`; default `same` (the behaviour of section 2, so nothing changes for old drawings, profiles and calls).

- `same`: all rows as today.
- `face`: rows alternate (heads of a pair toward each other). Row 1 turns its rear to the chosen wall as today. Row 2 is turned 180 degrees, so rows 1 and 2 face each other.
  Row 3 is as row 1 (its rear against the rear of row 2), row 4 as row 2, and so on. With an odd count, the last row follows the alternation.
- `back`: rows alternate the other way. Row 1 is turned 180 degrees (supply toward the chosen wall), row 2 as today: rows 1 and 2 are back to
  back, blowing toward the two sides. Row 3 as row 1, and so on.

"Head" / front and "rear" / tail:
- ducted units: front = the supply side (block +Y, the side of the supply diffusers); rear = the opposite side;
- cassettes: rear = the pipe-connection side, the block's -X edge where the insertion point is (user answers 06/12); front = the +X edge.
  In `face` / `back` the cassettes are turned so that this axis runs across the rows (pipe sides of a `back` pair toward each other: one
  shared pipe / drain route between them; `face`: pipe sides away from each other). In `same` they keep today's rotation (the room's
  dominant wall angle).

### 3.2 How each clear distance is measured (user answers 06/12)

One setting for every gap between rows: `gap_across_mm` (no separate rear gap). When it is not set: `same` keeps today's automatic
spacing; `face` and `back` use 3000 mm.

| Between | Ducted units | Cassettes |
| --- | --- | --- |
| two fronts (`face` pair) | the supply diffuser EDGES of the two rows (answer 1 of 05/12: edges, round diffusers at quadrant points) | the body edges |
| two rears (`back` pair, or between pairs of `face`) | the edges of the diffusers BEHIND the units (return grilles); a row with no diffuser behind the unit: its nearest supply diffuser | the body edges (pipe sides) |
| the wall and a row whose front faces it (`back`) | `wall_mm` to the supply diffuser edges | `wall_mm` to the body |
| the wall and a row whose rear faces it (`same`, `face`) | as today: `wall_mm` to the nearest diffuser edge when set, else `offset_mm` from the rear of the assembly | as today (grid, `wall_mm`) |
| the far wall | not set: the existing room checks warn when an assembly leaves the room | as today |

`back` with no `wall_mm` set at any level (ducted units have no default wall distance, answer 11 of 05/12): the group of rows is centred across
the room depth (the back-to-back pair in the middle, blowing to both walls). `face` with no `wall_mm`: row 1 at `offset_mm` as today.

### 3.3 Cassettes

Cassettes keep their grid (plan S2: cells, `gap_along_mm`, `gap_across_mm` body to body, `wall_mm`). `row_facing` turns them so the pipe
axis (block X) runs across the rows and alternates it per row; with a fixed `gap_across_mm` (or the 3000 mm of `face` / `back`) the rows
are that far apart body to body.

### 3.4 Warnings (Vietnamese, in the review table and the dialog log, as plan S)

- The rows do not fit the room depth: the existing "chua dat" / outside-the-room warnings, with the gap reached.
- `row_facing` on a family it does not apply to (wall, ceiling-suspended, floor standing): ignored with a note (user answer 4).

## 4. Settings: where each lives

Same levels and precedence as plan S (`RoomSpacing`, `UnitAssemblyCore.cs` around line 216): review row / room item > project settings > room-type
profile > default.

| Level | `row_facing` |
| --- | --- |
| room-type profile (`unit_profiles.json`, `set_unit_profile`) | optional key |
| project settings (`HVACPLACEUNITS` dialog, settings file) | drop-down Same / Face / Back |
| review row (`HVACLOADUNITS` palette) | column "Huong" (drop-down) |
| draft tag `HVACAI_LOADDRAFT` | value index 15 (0 same, 1 face, 2 back) |

Draft-tag checklist (the Gap L / Gap W / Rows bug of 05/12 was a field missing from `LoadUnitsReview.WithAssembly`): builder
(`LoadUnitsTags.RoomValues`), CAD writer (`WithAssembly`), reader (`ReadRoom`, offset +1), round-trip test, review ops, bridge echo.

## 5. User answers (06/12)

1. Make both `face` and `back`.
2. No separate rear gap: `gap_across_mm` serves `face` and `back`, default 3000 mm there. Ducted units measure at diffuser edges (rule of
   05/12), at the rear the diffusers behind the unit, else the nearest supply diffuser; cassettes measure body edges (section 3.2).
3. No button / op to turn one unit by 180 degrees in the review window.
4. Only ducted units and cassettes.
5. Cassette pipe connection = the block insertion point; the user moved the insertion point in the template (06/12): the tail of a cassette is
   that side (section 2, F0).

## 6. AutoCAD and ZWCAD

The geometry is in the CAD-free cores (`UnitAssemblyCore.cs`, `UnitPlacementCore.cs`, `LoadUnitsCore.cs`); dialog and palette are WinForms
shared by both; the same sources build for ZWCAD through `ZwMap.targets`, no `#if ZWCAD` expected. The writer already inserts rotated
assemblies (mirror / rotation in `AssemblyPlacer.Place`), so no new insert code. Build the AutoCAD add-in on machine PC after each C#
step; the ZWCAD build and the scenarios run on machine Admin.

## 7. AI host

- `propose_units` / `propose_load_units`: `rooms[].row_facing` (`same` / `face` / `back`) and the same as a project default next to the
  spacing keys (validated in `aitools/units.py`).
- `set_unit_profile`: the key per room type.
- `review_edit` op `set_facing`; `review_read` rows return the value.
- Update the `mcp_server.py` docstrings and rerun `hosts/setup-ai-hosts.ps1` (test `tests/test_ai_hosts.py`).
- What the user does in CAD: nothing new (selection, the review window, Commit / Cancel and Yes/No stay the user's).

## 8. Steps

| Step | What | Files |
| --- | --- | --- |
| F0 | Follow the new cassette blocks: footprint of FCU-CAS / IU-CAS read from the block definition in the drawing (the body outline), the catalog value (new: centre (475, 0)) only as fallback, so drawings that still hold the OLD block definition place correctly too; route-draft default ports at the insertion point leaving -X; commit the user's template change; update the expectations that hold cassette positions (core tests now, scripted expectations written for the Admin run). | `UnitPlacementCore.cs`, `UnitPlacementWriter.cs` / `LoadUnitsReview.cs` (where the footprint is read), `RouteDraftCore.cs`, `BridgeHandlers.cs` (port note), tests |
| F1 | Core: rotation per row for `face` / `back` (ducted and cassettes), row positions with `gap_across_mm` (3000 mm default for `face` / `back`) measured as in 3.2, the wall rules of 3.2 (centred group for `back` without `wall_mm`), warnings; `RoomSpacing` / settings / profile field and parsing. UnitCoreTests. | `UnitAssemblyCore.cs`, `UnitPlacementCore.cs`, `tests/UnitCoreTests` |
| F2 | Review window and dialog: draft tag index 15 (checklist of section 4), op `set_facing`, palette column, `HVACPLACEUNITS` dialog field, bridge echo. LoadCoreTests, BridgeCoreTests. | `LoadUnitsCore.cs`, `LoadUnitsReview.cs`, `ReviewPalette.cs`, the placement form, `BridgeHandlers.cs` |
| F3 | AI host (section 7). `tests.test_bridge`, `tests.test_ai_hosts`. | `aitools/`, `mcp_server.py`, `hosts/` |
| F4 | Scripted scenarios `units_ducted_rows_face`, `units_ducted_rows_back`, `units_cassette_rows_back`, `loadunits_set_facing` (written, run on machine Admin with P5 / S9); docs: this plan's progress, `docs/COMMANDS.md`, `CLAUDE.md` line, `docs/MANUAL_TESTS.md` T102-T104 (cassette placement and route ports with the new blocks among them). | `tests/Scripted`, docs |

## 9. Tests

During F1-F3 only the C# core tests (Unit, Load, Bridge) and the Python tests run; no AutoCAD / ZWCAD run (usage rule of 04/12). The C#
of F0-F2 goes to an Opus agent with the checklist of section 4; every agent diff is reviewed in the main thread.

## 10. Progress

- 06/12: plan written, user answers recorded; revised the same day (no `gap_rear_mm`; cassette tail = pipe side; F0 for the new cassette blocks).
- 06/12: F0 done: catalog FCU-CAS / IU-CAS now the new block (`UnitFamily.CentreX` = 475, `CentreY` = 0); the cassette footprint is read from
  the block definition in the drawing (`UnitPlacementWriter.DrawnFootprint`, closed polyline of largest area, core `UnitFootprint`) when placing
  (`UnitPlacementWriter.Write`) and when turning a draft's insertion back into its body (`LoadUnitsReview.CentreOf` / highlight), so old
  definitions still place right; fallback block on the new convention; route-draft default cassette ports at the insertion point leaving -X
  (`RoutePorts.DefaultRules`, bridge `ports_note`, `aitools` `PORTS_NOTE`); template change committed. Core tests Unit, Route, Load, Bridge pass;
  `tests.test_bridge`, `tests.test_ai_hosts` pass; AutoCAD build passes. Scripted expectations shifted by (-475, -475) (all rooms axis-aligned,
  rotation 0): `units`, `load_then_units`, `loadunits_drafts`. Expectations to regenerate in the Admin run: `routedraft`, `bridge_routes` (ports
  moved), and, because the template cassette blocks changed shape (extents now x -185..950), check `refrig`, `drain`, `ctrlwire`, `odu_local`.
- 06/12: F1 done: `row_facing` (`same` default / `face` / `back`) in `RoomSpacing`, the profile / `layout` key `row_facing`, `SpacingValues`,
  `UnitSettings` (`row_facing=` line, validated; project value counts only when not `same`, as a gap of 0), `UnitSpacing.Resolve`. Ducted:
  `DuctedPlacement.Place` gets the facing (`PlaceFacing`; `same` and one row run the old code); rows alternate by 180 degrees, every gap
  `gap_across_mm` (else 3000 mm, note "khe giua hang 3000 mm") at diffuser edges (`RowSides`: diffusers behind the body centre, else the nearest
  supply diffuser); each row after the first (and a turned row 0 at `wall_mm`) is re-measured on the placed assembly and moved up to three
  times (the room may shorten it); `back` without `wall_mm` centres the group on the room depth along the wall normal, without a room polygon
  (ASSUMPTION) row 0's nearest solid part is `offset_mm` from the wall. Cassettes: block X turned across the rows, alternating, 3000 mm body to
  body by default, corners with the turned extents. Wall / ceiling / floor families: note "row_facing chi ap dung ...". Room items, review
  row, dialog and bridge: F2 / F3. UnitCoreTests 3 new cases; core tests Unit, Load, Bridge pass; AutoCAD build passes.
- 06/12: F2 done: review row `RowFacing` (op `set_facing`, field `facing`: same / face / back, empty clears; the AI-facing `value` is mapped by
  `aitools` in F3), draft tag `HVACAI_LOADDRAFT` index 15 (0 / 1 / 2; builder, `WithAssembly`, `ReadRoom`, round-trip test; 15-value tags still
  read), palette drop-down column "Huong" after Rows, `review_read` rows `row_facing`; `RoomUnitPlan` / `RoomUnitOverride` carry it to
  `UnitSpacing.Resolve`; `HVACPLACEUNITS` drop-down Row facing (`row_facing=`); bridge `row_facing` in project args and `rooms[]` (validated,
  settings echo). Core tests Unit, Load, Bridge pass; AutoCAD build passes.
- 06/12: F3 done: `row_facing` in `aitools/units.py` (`facing_name`, `spacing_values`, `room_options`, profile key on the profile and the
  `layout` block), `propose_units` / `propose_load_units` project default and `rooms[]`, `set_unit_profile` / `get_unit_profiles`, `review_edit`
  op `set_facing` (value same / face / back, none or empty clears; sent as `facing`); `mcp_server.py` docstrings and the host brief line.
  `tests.test_bridge`, `tests.test_ai_hosts`, `tests.test_aitools` pass (full Python discovery passes).
- 06/12: F4 done: scenarios `units_ducted_rows_face`, `units_ducted_rows_back`, `units_cassette_rows_back`, `loadunits_set_facing` written, not run (Admin, with P5/S9; expectations hold counts and rotations, positions / gaps to be added from the first run); manual T103-T105 (T102 was taken).
