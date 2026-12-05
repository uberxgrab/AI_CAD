# Plan: AI edits in the add-in tables, per-room loads and units, flexible ducts, rigid duct extension

Draft 04/12/2026. Answers of the user 04/12 in section 1; open questions in section 5. Steps P1-P5 (P4 of the first draft, the modal tables, was dropped); progress in section 6.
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
8. (Q1) The AI must control the distances: unit to wall (`offset_mm`, exists) and unit to supply diffusers (new `reach_mm`), per
   room type (`set_unit_profile`, saved in `unit_profiles.json`) and per room (`rooms` entries, review ops, `move_unit`).
9. (Q2) Extension order: rigid duct first, flexible duct after.
10. (Q3) Model per room = unit kW of the family; a model smaller than the room load is placed with a warning.
11. (04/12) The old P4 (AI in the modal sizing tables) is DROPPED: the user does not need it. Nothing of it was implemented.
12. (04/12) The tests stay in the plan as their own last step (P5): the single full two-CAD run, later, on machine Admin (AutoCAD 2023 + ZWCAD 2026),
    when the user allows.
13. (04/12) New small step, approved (new P4): the AI can read and edit a review window the USER opened by hand (typed `HVACROOMS` / `HVACREVIEW` /
    `HVACLOADUNITS`), e.g. "translate the Chinese room names to Vietnamese", "rooms under 15 m2 no unit, office 250 W/m2, meeting 200 W/m2".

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
| P1 | **Per-room loads and units + AI in the review windows.** (a) `rooms` entries of `propose_units` / `propose_load_units` gain `type`, `w_per_m2`, `model` (unit kW of the family, e.g. 7.1; smaller than the load = placed with a warning), `units` (count) and
`offset_mm` (unit to wall), next to `family` / `variant` / `flex_mm`; `propose_loads` gains `rooms = [{room, type, w_per_m2}]` (per-room W/m2 = the `w_per_m2_override` `heat_load.py` already has); values are for that call only, the table file is not changed. (b) New tools `review_read(review_id)` (rows, flags, summary) and `review_edit(review_id, ops)` for both review windows, running the existing op scripts through `HVACREVIEWDO`; the window shows each change; Commit / Cancel remain the user's. | `aitools/cad_tools.py`, `mcp_server.py`, `BridgeHandlers.cs`, `LoadUnitsCore.cs`, `LoadUnitsReview.cs`, `RoomsReview.cs`, `HvacReview.cs`, `UnitPlacementCore.cs` | core tests, Python tests, bridge suites and scripted scenarios on both CADs |
| P2 | **Flexible ducts.** AutoCAD-free `FlexDuctCore` (zigzag like the template sample between two points with an optional bend point, diameter from the diffuser neck or typed, 300-3000 mm, chord length); command `HVACFLEXDUCT` (pick start: box outlet / duct end, end: diffuser; layer by supply / return; tag `HVACAI_UNITPART` kind flex so `HVACQTO` counts it as now); `AssemblyPlacer` draws its flexible ducts with the core instead of stretching the sample; `HVACLOADUNITS` op `reconnect_flex` (button + `review_edit`) after a unit or diffuser moved. | new `FlexDuctCore.cs`, new `HvacFlexDuct.cs`, `UnitAssemblyCore.cs`, `UnitPlacementWriter.cs`, `LoadUnitsReview.cs` | core tests, scenarios `flexduct`, `units_ducted`, `loadunits_ducted`; **full run on both CADs (milestone)** |
| P3 | **Rigid duct extension.** `AssemblyFit` lengthens the rigid `REC_` duct of a side (`Distance3`, as `HVACDUCT` sets it) (a) when the room is deeper than the sample, up to `reach_mm` (new profile field: distance from the unit to the supply diffusers;
default = the sample's, so nothing changes until it is set) and (b) when a unit / diffuser is moved further (`move_unit`,
`move_unit` op, `HVACFLEXDUCT` reconnect); rigid duct first, then the flexible duct (answer 9). The AI sets `reach_mm` per room
type (`set_unit_profile`), per room (`rooms` entries) and in the review (op `set_reach`, column in `HVACLOADUNITS`). | `UnitAssemblyCore.cs`, `UnitPlacementWriter.cs` | core tests, scenarios |
| P4 | **AI on a review window the user opened by hand** (replaces the dropped "AI in the modal sizing tables", user 04/12). `review_read` / `review_edit` accept `review_id` omitted (or `"open"`) + optional `kind` (`rooms` | `load_units`): the add-in resolves the open review window of that kind in the active drawing, registers it on the hub under a new id (`review-xxxxxxxx`, returned as `review_id`), watches its end (`cad_result`: committed / cancelled / abandoned). Both kinds open and no `kind`: refused, asks for `kind`; none open: refused with a message. `cad_drawing_info` lists `review_windows`. | `BridgeCore.cs`, `BridgeHandlers.cs`, `HvacAiBridge.cs`, `aitools/cad_tools.py`, `mcp_server.py` | compile only; core / Python / scenario coverage written, NOT run (user rule 04/12) |
| P5 | **Full test run on both CADs (machine Admin, when the user allows).** `tests\Zw\run-zw-tests.ps1 -Suite all` (ZWCAD 2026), on AutoCAD 2023 `tests\Scripted\run-acad-scripted.ps1`, `tests\BridgeCoreTests\Acad\run-replay.ps1`, `tests\run-core-tests.ps1`, `tests\DuctAcadTests\run-tests.ps1`, `tests\ReviewSpike\run-acad-spike.ps1`, Python `unittest discover`. Pending scenarios (written, never run): `loadunits_reach`, `loadunits_keep_diffusers` (expectations partly `[core-derived]`), `bridge_review_hand_rooms`, `bridge_review_hand_loadunits` (expectations all pending). Manual tests owed: T78-T89. | none (tests only; fix what fails) | the milestone run |

Manual tests numbered from T78 (palette / dialog behaviour, picks of `HVACFLEXDUCT`, a real table edited by the AI).

## 4. Not changed

The 9 unit families, the template (read-only, assemblies read at run time), `unit_profiles.json` format (except a field if Q1
needs one), `.vscode/mcp.json`.

## 5. Questions

None open (Q1-Q3 answered 04/12, section 1 items 8-10).

## 6. Progress

- 04/12: draft written; Q1-Q3 answered.
- 04/12: P1 done. Per-room `type` / `w_per_m2` / `model` (kW) / `units` / `offset_mm` in `propose_loads` / `propose_units` /
  `propose_load_units`; new tools `review_read` / `review_edit` (29 MCP tools), new op `set_offset`, local models pinnable
  (`UnitCatalog.PinKeyOf`). Detail in `docs/COMMANDS.md`; scenarios `bridge_load_units_rooms`, `bridge_review_edit`,
  `bridge_rooms_review_ai`, `bridge_units_offset` pass on AutoCAD 2023 and ZWCAD 2026; manual T78-T80.
- 04/12: P2 done. `FlexDuctCore` (zigzag rule measured on the 144 sample flexes to diffusers: D wide, 5 n + 7 vertices, n = floor(length /
  (D / 4)); chord = length; straight / one bend / curve with end directions), command `HVACFLEXDUCT` (tag `HVACAI_UNITPART` flex, counted
  by `HVACQTO`), `AssemblyPlacer` redraws its flexes with the core (diffuser positions and lengths unchanged), `HVACLOADUNITS` ops
  `move_part` and `reconnect_flex` (button "Reconnect flex ducts", also in `review_edit`). Diameter: `VCD D<n>` name, else a picked flex,
  else typed (the template's diffusers carry no neck size). Checks: `UnitCoreTests` 7,800, `LoadCoreTests` 1,446, `HvacQtoCoreTests` 19,533,
  Python 147; new scenarios `flexduct`, `flexduct_bend`, `loadunits_reconnect` and the touched unit / review / bridge scenarios pass on
  AutoCAD 2023 (16 scenarios) and ZWCAD 2026 (116 checks). User decision 04/12: P2 is no longer a milestone; the one full two-CAD run
  moves to the end of P4. Manual T82-T83.
- 04/12: P3 done (the unit part of (b) followed on the user's answer, next entry). `reach_mm` = unit body face to the centre of the farthest supply
  diffuser, along the flow (`AssemblyFit.SupplyReach`); 0 / absent = as the sample places it (nothing changes). (a) `AssemblyFit.Place`
  (when the supply side was not shortened for a shallow room): a longer reach lengthens the farthest straight `REC_` duct of the supply
  side (`Distance3`, set by the writer after the clone like the U4b cut), everything beyond its far half moves out; what is left goes to
  the supply flexible ducts (only if their diffuser gains at least 0.5 mm per mm, at most 3000 mm); both stop at the room; a shorter reach
  cuts the rigid duct only (200 mm minimum). The U4b cut now moves the same parts (it left the diffusers beside the far end of a `REC_`
  duct behind). (b) `reconnect_flex` (`AssemblyStretch`, `UnitMover.ReconnectFlex`): when every diffuser served past a straight `REC_` duct
  was moved further along it, the duct is lengthened by the smallest gain and its far end carries the VCDs / branch outlines / ducts
  beyond; the flexes take the rest (one diffuser moved alone: flex only, as P2). Set per room type (`set_unit_profile`, file
  `unit_profiles.json`), per room (`rooms` of `propose_units` / `propose_load_units`) and in `HVACLOADUNITS` (op `set_reach`, column
  "Reach mm", `review_edit`); `propose_units` items report the reach as placed. Checks: `UnitCoreTests` 8,088, `LoadCoreTests` 1,509,
  `HvacQtoCoreTests` 19,533, `BridgeCoreTests` 2,859, Python 149, add-in build (AutoCAD 2021 here); new scenario `loadunits_reach` NOT RUN
  (two checks core-derived, to confirm in the P4 run; no AutoCAD / ZWCAD run in this step, user rule 04/12). Manual T84-T86.
  Open (user): `move_unit` and the `move_unit` op move the unit WITH all its parts, so a unit is never "further" from its diffusers;
  (b) for a moved unit needs a decision (e.g. an option that leaves the diffusers and the parts beyond the rigid duct where they are and
  lengthens the duct between).
- 04/12: P3 complete. User answers: (1) an OPTION, default unchanged; (2) `HVACFLEXDUCT` unchanged (only the flex the user picks).
  `move_unit` (bridge, Python / MCP) and the `HVACLOADUNITS` op `move_unit` (also in `review_edit`) take `keep_diffusers` (default
  false): the unit moves without turning, its supply diffusers stay, the straight supply `REC_` duct nearest the unit takes the move along
  it (longer when the unit moves away, cut to 200 mm at least when it moves closer; its far end and the parts past it follow sideways, and
  on along it when the duct stops at 200 mm), the other parts move with the unit, then the flexes are drawn again and take the rest
  (`AssemblyStretch.ForUnitMove`, `UnitMover.MoveKeepingDiffusers`; the bridge finds the sample from the drawn part ids / kinds,
  `AssemblyLibrary.SampleOfDrawn`; the Yes/No preview shows the kept diffusers). Checks: `UnitCoreTests` 8,196, `LoadCoreTests` 1,530,
  `HvacQtoCoreTests` 19,533, `BridgeCoreTests` 2,874, Python 149, add-in build; new scenario `loadunits_keep_diffusers` NOT RUN (pending
  the P4 run). Manual T87.
- 04/12: P4 dropped by the user (modal sizing tables); P4 is now "AI on a review window opened by hand" and P5 the full test run (section 3). P4 done: `review_read` / `review_edit` take
  `review_id` omitted or `"open"` plus `kind`; `BridgeHandlers.ResolveReviewId` finds the open window of the active drawing (`ReviewApp` / `LoadUnitsApp` `Session.Document`), reuses the hub id
  when the AI opened it (`ReviewKinds`), else registers a new id (`hub.Queue.SetReview`) and `Watch`es the window so Commit / Cancel / closing reach `cad_result` as for AI-opened reviews
  (no control-flow change in the windows). `cad_drawing_info` gains `review_windows`. Python / MCP signatures (kind added, `review_id` optional), server instructions, `hvac_assistant`
  text and `docs/AI_BRIDGE_GUIDE.md` updated; MCP tools still 29. Tests WRITTEN, NOT RUN (user rule 04/12): `BridgeCoreTests` (`CheckReviewTarget`, `IsOpenAlias`), `tests.test_bridge`
  (`test_review_on_hand_opened_window_p4`), scenarios `bridge_review_hand_rooms` / `bridge_review_hand_loadunits` (both CADs, expectations pending). Only compiled: add-in
  (AutoCAD 2021 refs, output to %TEMP%; `bin\x64` DLL on PC is still the P3 build), `ScriptedTests`, `BridgeCoreTests`, `py_compile`. Manual T88-T89. P5 (full run) pending.
- 05/12: fix of the report "flex ducts, supply and return grilles shifted sideways when placing ducted units": `AssemblyPlacer.StretchFlex` moved the diffuser along the sample's chord,
  and many samples (variant 2, 2b, 2c, FCU 5.6 kW and up, IDU) draw their flexes splayed up to 45 degrees, so every default `flex_mm` (1000-2000) pushed the diffusers (and the redrawn flexes) sideways. Now the diffuser
  moves along the flow axis only (the move that makes the chord the wanted length), and `AssemblyFit` shortens the flex with `ChordShortenedBy`. Not caused by P3 (reach 0 by default): same result before `b6661ad`
  on the older samples; the completed samples of `b6661ad` made it common. `UnitCoreTests` 16,632 (3 locales, new case `AssemblyFlexNoSideways`), `LoadCoreTests` 1,554, add-in build (OutDir scratch, AutoCAD locks bin). Manual T91.
- 05/12 (2): one row per role: all supply diffusers at the same distance from the unit, all return diffusers too (`AssemblyPlacer.RoleRows`, rows split at 1000 mm along the axis; min-flex push warns); `ChordShortenedBy` bisects on the row. `UnitCoreTests` 34,659 (new case `AssemblyFlexOneRow`, 1,224 rows), `LoadCoreTests` 1,554. Manual T91.
