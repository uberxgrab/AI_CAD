# Plan: AI edits in the add-in tables, per-room loads and units, flexible ducts, rigid duct extension

Draft 04/12/2026. Answers of the user 04/12 in section 1; open questions in section 5. Steps P1-P4; progress in section 6.
Rule for every step: reuse the existing code and tools to the maximum (user decision 02/12); every step works and is tested on
AutoCAD 2023 and ZWCAD 2026.

## 1. User answers (04/12)

1. The AI only edits values in a table or review window; Commit / Apply / Cancel stay the user's buttons.
2. In the sizing tables the AI may type sizes (this lifts the 01/12 rule "the AI never decides a size" for typed values; the user
   still presses Apply).
3. Order: per-room loads and units + review windows first, then flexible ducts, then rigid duct extension, then the modal tables.
4. Flexible duct symbol = the zigzag of the template samples; diameter from the diffuser neck.
5. Rigid ducts are extended both (a) when the room is deeper than the sample assembly and (b) when the user or the AI moves a unit
   or a diffuser further away.
6. A typed command for flexible ducts is wanted (`HVACFLEXDUCT`), besides the use inside the placement commands.
7. New request: the AI must be able to set the load and the units per room (room A: 180 W/m2, model X; room B: 200 W/m2, model Y).

## 2. What exists today (checked 04/12)

- `propose_loads`: room type per room (`type_overrides`), W/m2 per room TYPE (`w_per_m2`), one safety factor; Yes/No flow.
- `propose_units` / `propose_load_units`: `family` and `rooms = [{room, family, variant, flex_mm}]`; no model or unit count per room.
- Review windows: `HVACREVIEW` (rooms) and `HVACLOADUNITS` (loads + units) are modeless; every edit runs as the hidden command
  `HVACREVIEWDO` (one undo group). Test-mode op scripts already drive them: rooms `rename`, `shaft`, `set_type`, `delete`,
  `add_polyline`, `move_vertex`; loads + units `set_type`, `set_wm2`, `set_safety`, `set_model`, `auto_model`, `skip`,
  `reset_units`, `move_unit`, `set_family`, `set_variant`, `set_flex`. The AI has no tool to read or edit an open review.
- Sizing tables (`DuctSizingUi`, `WaterSizingUi`, `HvacMepRiser`, `RefrigSizingUi`, `DrainSizingUi`) are MODAL
  (`DialogHost.ShowModal`): while one is open the bridge cannot run a command.
- Assemblies (`UnitAssemblyCore.cs`): `AssemblyFit` only SHORTENS rigid `REC_` ducts (`Distance3`, at least 200 mm) for a shallow
  room; nothing lengthens them; `HVACDUCT` code (`DuctBlockLibrary`, `RouteSolver`) is not used. Flexible ducts are the sample
  polyline stretched along its own axis (`StretchFlex`), so they cannot turn.

## 3. Steps

| Step | Content | Main files | Checks |
| --- | --- | --- | --- |
| P1 | **Per-room loads and units + AI in the review windows.** (a) `rooms` entries of `propose_units` / `propose_load_units` gain `type`, `w_per_m2`, `model` (unit kW of the family, e.g. 7.1) and `units` (count), next to `family` / `variant` / `flex_mm`; `propose_loads` gains `rooms = [{room, type, w_per_m2}]` (per-room W/m2 = the `w_per_m2_override` `heat_load.py` already has); values are for that call only, the table file is not changed. (b) New tools `review_read(review_id)` (rows, flags, summary) and `review_edit(review_id, ops)` for both review windows, running the existing op scripts through `HVACREVIEWDO`; the window shows each change; Commit / Cancel remain the user's. | `aitools/cad_tools.py`, `mcp_server.py`, `BridgeHandlers.cs`, `LoadUnitsCore.cs`, `LoadUnitsReview.cs`, `RoomsReview.cs`, `HvacReview.cs`, `UnitPlacementCore.cs` | core tests, Python tests, bridge suites and scripted scenarios on both CADs |
| P2 | **Flexible ducts.** AutoCAD-free `FlexDuctCore` (zigzag like the template sample between two points with an optional bend point, diameter from the diffuser neck or typed, 300-3000 mm, chord length); command `HVACFLEXDUCT` (pick start: box outlet / duct end, end: diffuser; layer by supply / return; tag `HVACAI_UNITPART` kind flex so `HVACQTO` counts it as now); `AssemblyPlacer` draws its flexible ducts with the core instead of stretching the sample; `HVACLOADUNITS` op `reconnect_flex` (button + `review_edit`) after a unit or diffuser moved. | new `FlexDuctCore.cs`, new `HvacFlexDuct.cs`, `UnitAssemblyCore.cs`, `UnitPlacementWriter.cs`, `LoadUnitsReview.cs` | core tests, scenarios `flexduct`, `units_ducted`, `loadunits_ducted`; **full run on both CADs (milestone)** |
| P3 | **Rigid duct extension.** `AssemblyFit` lengthens the rigid `REC_` duct of a side (`Distance3`, as `HVACDUCT` sets it) (a) when the room is deeper than the sample (target in section 5, Q1) and (b) when a unit / diffuser is moved further (`move_unit`, `move_unit` op, `HVACFLEXDUCT` reconnect); assumption: rigid first, the flexible duct keeps its profile length (Q2). | `UnitAssemblyCore.cs`, `UnitPlacementWriter.cs` | core tests, scenarios |
| P4 | **AI in the modal sizing tables.** Spike first on both CADs: can the open table's own timer take edits queued by the bridge (in memory only, nothing written until Apply)? If yes: `table_edit(request_id, ops)` for the duct A2, water B2, riser, refrigerant and drain tables (airflow / load per terminal, typed size per segment, settings, Recalculate); Apply / Cancel stay the user's. If no: report and keep the values passed before the table opens. | `DialogHost.cs`, `DuctSizingUi.cs`, `WaterSizingUi.cs`, `HvacMepRiser.cs`, `RefrigSizingUi.cs`, `DrainSizingUi.cs`, `BridgeHandlers.cs`, `aitools/cad_tools.py` | spike result, bridge suites; **full run on both CADs (milestone)** |

Manual tests numbered from T78 (palette / dialog behaviour, picks of `HVACFLEXDUCT`, a real table edited by the AI).

## 4. Not changed

The 9 unit families, the template (read-only, assemblies read at run time), `unit_profiles.json` format (except a field if Q1
needs one), `.vscode/mcp.json`.

## 5. Questions

1. (P3 a) A deep room: how far should the supply diffusers go? Proposal: a new profile field `reach_mm` per room type (distance
   from the unit to the supply diffusers; default = the sample's, so nothing changes until you set it).
2. (P3) Extension order: rigid duct first and the flexible duct stays at the profile length (proposed), or flexible duct first up
   to 3 m?
3. (P1) Model per room given as the unit kW of the family (e.g. `FCU-DUCT` 7.1), with a warning when it is smaller than the room
   load: all right?

## 6. Progress

- 04/12: draft written.
