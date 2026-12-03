# Unit families plan (VRV wall / ducted, local split and packaged)

Written 02/12/2026; assumptions approved by the user the same day. Merges the riser step R4 (`propose_risers`, docs/MEP_RISER_PLAN.md).
Steps U1-U6; progress in section 6.

## 1. User answers (02/12)

1. VRV ducted: only `FCU-2.2 kW` … `FCU-28.0 kW`; no `FCU-Pana_*`. `FCU-23.0` … `FCU-117 kW` are chiller units (a later plan).
   Local packaged ducted `IDU-<BTUH>` is in this plan.
2. Wall units go on a wall next to a WC / bathroom / balcony, found by room names ("WC", "VS", "vệ sinh", "ban công", …);
   otherwise on an exterior wall.
3. Ducted units go inside the room; the AI host can be told to move one.
4. Boxes, diffusers, VCDs and flexible ducts come from the sample assemblies around each `FCU-<kW>` in `CAD/MEP_DWT_3.dwg`;
   flexible duct at most 3 m. The AI host can be told to customise the assembly per room type and to change the flexible duct
   lengths.
5. Local wall unit: dynamic block `HVAC-WALL MOUNTED UNIT FOR SCHEMATIC` (template insert 6CBAC near X=4185111.5, Y=132614.7):
   one base point and a visibility parameter with the states `9000/12000 btu/h` and `15000/18000/24000 btu/h`; 1050 x 230.
6. Local pairing: `IU-x kW` / `IU-CAS x kW` / `IU-Ap tran x kW` / `IU-TU DUNG x kW` / wall unit → `OU-NIV x kW-Plan view`
   (`OU-HP x kW` when the project is heat pump); `IDU-x BTUH` → `OU-x BTUH`. Outdoor units placed by single picks or along a
   picked line.
7. Unit family chosen per room in the review table, with a project default.

## 2. Template facts (probe of a DXF copy, 02/12)

- VRV: `FCU - WALL - 2.2 … 7.1 kW` (795 or 1050 x 230); `FCU-2.2 … 28.0 kW` (656-1656 x 850; 22.4/28 kW 1480 x 1260);
  `FCU-CAS-<kW>` (already used).
- Local: `IU-5.0 … 14.0 kW`, `IU-CAS 5.0 … 14.0 kW`, `IU-Ap tran 5.0 … 14.0 kW`, `IU-TU DUNG 5.0 … 14.0 KW`,
  `IDU-100000 … 200000 BTUH`; outdoor `OU-NIV 2.5 … 14 kW-Plan view`, `OU-HP 10 … 14 kW-Plan view`, `OU-100000 … 200000 BTUH`.
- Sample assemblies (all rotated 270): each `FCU-<kW>` appears in 2-3 columns: x ≈ 4217k (2 diffusers), x ≈ 4209k (4 diffusers
  with VCDs and an outside-air line), x ≈ 4197k (a 2-diffuser variant, 9 kW and up). Boxes per model, e.g. 2.2-2.8 kW
  `Sa box-400x400x300` / `Ra box 400x500x300`; 7.1-9.0 `Sa box-500x800x400` / `Ra box-500x900x400`; 11.2-14 `Sa/Ra box-500x1200x500`;
  16 `Sa box-500x1300x500` / `Ra box-500x1400x500`; 22.4-28 `Air box 500x1200x400`. Diffusers are dynamic blocks (anonymous
  `*U90`, `*U91`, `*U513`, …; true names to be read). Flexible ducts are LWPOLYLINEs on `EIA_1 SUPPLY AIR` / `EIA_1 RETURN AIR`.
  `IU-<kW>` samples have boxes only; `IDU` samples have an air box, diffusers and their `OU` beside them.

## 3. Assumptions (approved 02/12)

- A. Local wall unit capacities 2.5 / 3.5 / 5.0 / 6.0 / 7.1 kW (the `OU-NIV` sizes); visibility `9000/12000 btu/h` up to 3.5 kW,
  `15000/18000/24000 btu/h` above.
- B. Room types for the assembly profiles come from the room name: bedroom, living room, office, meeting room, corridor / lobby,
  other. Each profile stores: family, variant (2 or 4 diffusers), flexible duct length (≤ 3 m), unit offset from the wall.
- C. `IU-<kW>` local ducted units use the `FCU-<kW>` assembly of the nearest width (their bodies are the same size).

## 4. Design

- **Assembly table.** Read at run time (U4a, no extractor, no JSON): `UnitSampleReader` fills a light entity model (unit inserts, boxes,
  diffusers / VCDs with true names, polylines with vertices / bulges, layers, extents) from the template side `Database` that
  `TemplateSource` opens, and the AutoCAD-free `AssemblyExtractor` finds per model and variant each box / diffuser / VCD as block name +
  offset + rotation relative to the unit insert, each flexible duct as its vertices. Cached per template path + file write time, so
  saving the template is picked up by the next command.
- **Profiles.** `unit_profiles.json` (room type → family, variant, flex length, offset). The add-in reads it; MCP tools read and
  write it, so the user can tell the AI "phòng ngủ dùng cụm 2 cửa gió, ống mềm 1,5 m".
- **Placement (AutoCAD-free core).** Cassette as now; wall units on the best wall (WC / balcony neighbour, else exterior, else the
  longest wall), back to the wall, centred on the free length; ducted units inside the room at the profile offset, assembly rotated
  with the unit, flexible ducts stretched or shortened to the profile length (diffusers move along the duct), checks: flex ≤ 3 m,
  diffusers inside the room, no overlap → warnings in the review table.
- **Review.** `HVACLOADUNITS` / `HVACPLACEUNITS` table gets columns family / variant / flex length; drafts as today; Commit writes
  the unit plus its assembly in one undo group, with xdata so HVACQTO counts units, boxes, diffusers and flex length.
- **Local outdoor units.** `HVACPLACEODU` gets a local mode: one OU per local indoor unit, by single picks or spaced along a picked
  line.
- **AI host.** `propose_units` gains family / variant / profile / flex length and a "move unit" action; new tools to read and edit
  profiles; `propose_risers` (riser R4).

## 5. Steps

| Step | Content | Checks |
| --- | --- | --- |
| U1 | Catalog of all families + selection + pairing (core) | C# core tests |
| U2 | Extractor (Python, replaced by the C# reader in U4a); profiles file; assembly transform + checks (core) | Python + C# core tests |
| U3 | Placement rules (wall, ducted), review table columns, writer with assemblies | scripted scenarios on AutoCAD and ZWCAD |
| U4 | `HVACPLACEODU` local mode (picks, line) | scenario |
| U5 | MCP: propose_units options, profile tools, move unit, `propose_risers` | Python + bridge suites |
| U6 | HVACQTO counts the new blocks; milestone full run on both CADs (no `-ZwDump` compare) | full run |

Manual tests T68+ (review table, wall choice, assemblies, outdoor line) after U3/U4.

## 6. Progress

- 02/12: draft written; the user approved assumptions A, B and C (section 3). U1 starts when the user says so.
- 02/12: U1 done (AutoCAD-free core, no command change): `UnitCatalog.AllFamilies` (VRV wall `FCU-WALL`, VRV ducted `FCU-DUCT`, local `IU-CAS` / `IU-WALL` / `IU-DUCT` / `IU-AP-TRAN` / `IU-TU-DUNG`, packaged `IDU`, with per-model footprints, base points, kW, block names; `Families` still offers the cassette only), `UnitSelector.Choose` unchanged (MaxIndex now limits the cassette family only), `UnitCatalog.FamilyFor` and `LoadUnitsRow.Family` (per-room family, project default), `LocalOutdoor.Pair` (IU/IDU to OU), `RoomProfiles` in `LoadUnitsCore.cs` (room type and WC / balcony from the room name via `LoadCore.Classify`); checks in `UnitCoreTests` / `LoadCoreTests`.
- 02/12: U2 done (no command change): `unit_assemblies.py --template CAD\MEP_DWT_3.dwg --out unit_assemblies.json` (DWG converted from a copy by `aitools.drawings.resolve_dxf`; connectivity search from each `FCU-<kW>` 2.2-28 / `IU-<kW>` / `IDU-<BTUH>` insert; variant id = number of supply diffusers, letter for a second sample with the same number; parts keep their template handle, block and true name, layer, offset / rotation / footprint in the unit's local frame, flexible ducts as vertex lists with start / end part), 38 samples; `unit_profiles.json` (room type to family, variant, flex_mm, offset_mm; placeholder defaults); AutoCAD-free `UnitAssemblyCore.cs` (`AssemblyLibrary.Pick` with the nearest-width fallback for `IU-<kW>` = assumption C, `AssemblyPlacer.Place` with mirror and flex length clamped to 300-3000 mm, `AssemblyChecks.Run`: flex over 3 m, diffusers outside the room, parts crossing the boundary, new overlaps), `LoadCore.FindFile` / `Read` shared; checks in `tests/test_unit_assemblies.py` and `UnitCoreTests`; every outdoor block the pairing returns is a plan view.
- 02/12: U3a done (`HVACPLACEUNITS`, bridge `propose_units`): dialogs offer all 9 families (`UnitCatalog.Families` = `AllFamilies`, cassette default; per-room "Family" column, `RoomUnitPlan.Family`), `UnitWalls.Choose` (edge next to a WC / bathroom / balcony room, else the longest exterior edge, else the longest; rooms 500 mm apart count as neighbours) and `PlaceBacked` (wall / ceiling / floor units back on the wall, front into the room) in `UnitPlacementCore.cs`, `DuctedPlacement.Place` in `UnitAssemblyCore.cs` (supply side into the room; `offset_mm` = distance from the wall to the rearmost part of the assembly incl. the return grille, so nothing is behind the wall; flex from the room-type profile), `TemplateSource.CloneEntities` (template parts cloned by handle into a side `Database`, same on ZWCAD), writer: dynamic visibility of `IU-WALL`, parts moved / stretched (bulges kept) and tagged `HVACAI_UNITPART` [room][unit][kind][part id], a rerun erases them with the unit; data files found by `UnitAssets` (test mode: `HVACAI_TEST_DATA`); scenarios `units_wall`, `units_ducted` (both CADs), `compare.py` check `chord`; T68-T69. Assumptions: the sample assembly is a line (return grille, boxes, unit, supply grille ≈ 6-7 m for variant 1), so a ducted room shallower than that gets "diffuser outside the room" warnings; shafts are not neighbours; the profile family does not choose the family (the table does).
- 02/12: U3b done (`HVACLOADUNITS`): palette columns Family / Var. / Flex mm (`ReviewPalette.cs`; the variant and flex cells show the room type's profile until edited, bold when set), review ops `set_family` / `set_variant` / `set_flex` (`LoadUnitsCore.cs`, kind `Assembly`), the room draft tag appends family / variant / flex only when set (the old six values are unchanged), draft units are placed by `UnitOperation.PlaceRoom` (the same rules as HVACPLACEUNITS, neighbours = the other rows), the assembly of a ducted draft is cloned as `HVACAI_UNITPARTDRAFT` parts (room outline handle at the end), a model / variant / flex change redraws it where the unit stands (`UnitOperation.Assemble`), a family change places the units again, Commit turns draft parts into `HVACAI_UNITPART` (`CommitDrafts`), Cancel and skipped rooms erase them; scenarios `loadunits_ducted`, `loadunits_ducted_cancel` (both CADs; ZWCAD through the palette cells); T70. Limits: the Model column lists the project-default family (a pinned model is a Daikin index, so none for the local families); moving a draft unit by `MOVE` does not move its draft parts until the next edit of that row.
- 02/12: U4a done (no command change): the sample assemblies are read from the template at run time (`UnitSampleReader.Read` on the `TemplateSource` side database, `AssemblyExtractor.Extract` in `UnitAssemblyCore.cs` is the C# port of the Python rules; `AssemblyLibrary.FromEntities` / `Create`, cached in `UnitAssets.Library` per template path + write time); `unit_assemblies.py`, `unit_assemblies.json` and `tests/test_unit_assemblies.py` removed, `unit_profiles.json` stays. Checks: `tests/UnitCoreTests/template_entities.json` (the light entities of the template, 611) through the extractor against `unit_assemblies_golden.txt` (the 38 samples of the former JSON: models, variants, unit handles, part ids and handles, flexible duct ends: identical); `UnitAcadTests` / ZWCAD `-Suite unit` compare the live reader with the same golden table.
- 02/12: U4b done (`HVACPLACEUNITS`, `HVACLOADUNITS` drafts): `AssemblyFit.Place` (core, `UnitAssemblyCore.cs`; used by `DuctedPlacement.Place` with the room polygon and by `UnitOperation.Assemble`) shortens a ducted assembly that sticks out of the room along the flow axis, supply side first, then return, in the user's order: 1) rigid duct parts (REC_ duct blocks whose Distance3 the reader got from the template, straight duct outlines; each down to 200 mm; the writer sets Distance3 of a cut block), 2) when the side has a reducer (tapered "duct" outline) the box and the VCDs over it are dropped and the reducer joins the unit, 3) only last the flexible ducts of that side (300 mm minimum, never longer than the profile length, repeated up to 4 times because a flexible duct is slightly oblique); what does not fit stays as the shortest arrangement with "không vừa phòng" plus the existing outside-room warnings; the notes are warnings in the review table. The reader now takes the visible footprint of a REC_ block from Distance3 and its width (the block extents include fixed invisible helper polylines, 3600 mm long). Template finding: the reducer exists in 8 samples, variant 1 of FCU-9.0 / 11.2 / 14.0 / 16 kW and IDU-120000 / 160000 / 180000 / 200000 BTUH (supply side: Sa / Air box, then two closed 4-vertex tapered outlines on the supply layer, then a REC_ duct block); the other samples have box, flexible duct, diffuser. Checks: `UnitCoreTests` (rigid, reducer on a synthetic and a real sample, no reducer, flex last, minimum, rotated), scenario `units_ducted_shallow` (room 6100 deep: the supply flexible duct goes from 1500 to 775 mm, the diffuser stands at the south wall). Limit: the unit stays where the wall offset put it (the return side is not moved back); a REC_ block is cut only when its X axis points along the flow.
- 02/12: U4c done (`HVACPLACEODU`): when the selection holds local indoor units (`LocalOutdoorLayout.Identify`: the block of a local family, the shared wall block by the kW of its HVACAI_PLACED tag) `LocalOduRun` takes over (VRV selections keep the old flow and dialog): `[Picks/Line/HeatPump]`, one outdoor unit each by `LocalOutdoor.Pair` (plan-view blocks; `HeatPump` is a setting, `heatpump=1`), by one centre pick per unit (Rotate90) in the order of the selection, or spaced along a picked LINE / LWPOLYLINE (`LocalOutdoorLayout.AlongPath`: block bounding-box width + clearance, `clearance=300` setting, rotation along the segment, spots past the end flagged), a preview of all footprints and one Yes / No; the writer is the VRV `OduWriter` (HP 0, the indoor unit's handle as a last value of HVACAI_ODU, label MText). Checks: `UnitCoreTests` (identify, line layout), `OduRiserTests` (settings), scenario `odu_local` (picks run and line run); `riser_csec`, `units_ducted*`, `loadunits_ducted` unchanged.
- 02/12: U5 done (MCP, bridge): `propose_units` / `propose_load_units` take `family` and `rooms = [{room, family, variant, flex_mm}]` (names checked against `UnitCatalog`, flex 300-3000; the review gets them as its own `set_family` / `set_variant` / `set_flex`, `rooms_not_found` / `room_options_refused` come back; `propose_units` now passes every room as a neighbour, so the WC wall counts for wall and ducted units); new `move_unit` (one selected unit or review draft, room / unit when several; target pick / point / wall side + `offset_mm`, optional rotation; `UnitMoveCore` + `UnitMover`: unit and parts as one rigid group, the U4b checks run again on the drawn parts and the new problems come back, preview + Yes/No; the review's `move_unit` op now takes the draft parts with the unit); Python-only `get_unit_profiles` / `set_unit_profile` (`aitools/units.py`, layout of `unit_profiles.json` kept); `propose_risers` is R4 (see `docs/MEP_RISER_PLAN.md`). Checks: Python (`UnitProfileTests`, bridge tests), `UnitCoreTests` move case, `BridgeCoreTests` args, scenarios `bridge_units_family`, `bridge_loadunits_family`, `bridge_move_unit`, `bridge_move_unit_wall`, `loadunits_ducted_move`; manual T72. Limits: the move keeps the assembly rigid (variant, flex lengths and U4b shortening are not fitted again), the footprints of the parts are their extents, a wall target is a side of the room's bounding box; a draft unit moved by the user's own `MOVE` still leaves its parts behind until the next edit of the row (the review's op and `move_unit` move them).
- 03/12: U6 done, the unit families plan is complete. U6a (`HVACQTO`, `export_boq`): indoor units of the 9 families (`TakeoffUnitInput`, the wall block by the kW of its `HVACAI_PLACED` tag), local outdoor plan views, `HVACAI_UNITPART` parts (boxes with size, VCDs, diffusers / grilles with the size of their `Visibility1` state), flexible ducts in metres by the distance between their ends (like the straight Distance3 runs of the other ducts), `REC_` parts as ducts by Distance3 (no double count), transition outlines skipped like fittings, review drafts (`HVACAI_UNITDRAFT` / `HVACAI_UNITPARTDRAFT`) not counted (details in `docs/COMMANDS.md`); checks `HvacQtoCoreTests` (19,518), scenarios `qto_units_ducted`, `qto_units_wall`, `qto_units_local` (both CADs); manual T73. U6b milestone run (no `-ZwDump` compare), all green: C# cores 104,586 checks (10 projects), Python 138 tests, ZWCAD `-Suite all` 1,874 checks (smoke 16, duct 516, unit 105, oduriser 33, norm 37, scripted 521 with 8 known, bridge 428, palette 109, palette-form 109), AutoCAD scripted 529, bridge replay 354, `DuctAcadTests` 516, 0 failures.

