# Room order and floor ids in the review windows (plan, approved 06/12)

## 1. Problem

The room review list (HVACREVIEW, HVACROOMS review) keeps the drawing read order (`ReviewModel.Sync`); a draft the user draws
is a new object, so it lands at the end as `U1`, `U2`. The first ids `R1`... come from `arch_rooms.py` (sorted by -y, x over the
whole drawing), so floors laid side by side along X interleave. The HVACLOADUNITS list sorts by id text.

## 2. Behaviour (user decisions 06/12)

1. Floors.
   - Optional floor frames: closed polylines on layer `HVAC-FLOOR`, drawn by the user. A room whose interior point (label point,
     else an interior point) lies in a frame belongs to that floor (smallest frame wins). A text / mtext on `HVAC-FLOOR` inside a
     frame names the floor; the floor number is the first integer in the text ("T3", "TẦNG 3", "3F" gives 3; 1 to 999).
   - Rooms in no frame (or no frames): clustered by distance. Two rooms are on one floor when their bounding boxes are less than
     `floor_gap_mm` apart (default 4000 mm), chained (union-find).
   - Floor order: left to right, then top to bottom. Floors whose X ranges overlap by more than half of the narrower one are one
     column (stacked along Y: top first); columns go left to right. Inside a floor: rows top to bottom (row tolerance half the
     median room height), left to right inside a row.
   - Floor numbers: the frame's number when its text gives one; the other floors get 1, 2, ... in floor order, skipping numbers
     framed floors use. A duplicate frame number: warning, the later floor takes an order number.
2. Room ids by floor: `<floor><2-digit seq>` (101, 102, ... 201); a floor with more than 99 rooms uses 3 digits (1001...).
   Shafts are rows too and count in the sequence.
   - Assigned when the review (or the quick Yes/No write) is created, in ONE C# place (`RoomOrder`, ReviewCore.cs; called from
     `RoomsOperation.UsableRooms`, so the python result, the bridge `apply_rooms` and "Recompute from walls" share it).
     `arch_rooms.py` keeps emitting `R<n>`; the C# side remaps.
   - While a review is open an id once given is stable. A newly drawn draft gets the next free number of the floor that holds it
     (replaces `U<n>`). The LIST is always sorted by the order above, so the new draft sits among its neighbours.
   - At Commit the review's rooms are renumbered per floor in list order, skipping ids that committed rooms outside this review
     keep (and ids of drafts left unwritten). Reopened rooms are renumbered too. Every stored reference to an old id is updated in
     the same transaction (section 4).
3. Both lists (HVACREVIEW, HVACLOADUNITS) are sorted by the order above at every refresh; the selected row stays selected by its
   key / id (the palettes already restore the selection after `SetRows`).
4. Setting `floor_gap_mm` (default 4000, 100 to 100000) in `RoomsSettings` (HVACROOMS.settings, `floorgap`), one row
   "Floors are apart (mm)" in the existing HVACROOMS dialog; a review created with another value (AI) keeps it in the review
   context. No new form.
5. AI host: `review_read` rows in the new order with a `floor` number per row; `propose_rooms` takes `floor_gap_mm`; the existing
   `review_edit` ops use the new ids. No new MCP tool. Floor frames are drawn by the user, never by the AI.

## 3. Files

| Step | Content | Files |
| --- | --- | --- |
| O0 | this plan | `docs/ROOM_ORDER_PLAN.md` |
| O1 | core: `FloorFrame`, `FloorLayout`, `RoomOrder` (layout, ids, next free id, renumber), model sorting / ids / floor, commit id map; tests | `ReviewCore.cs`, `RoomsCore.cs`, `tests/RoomsCoreTests` |
| O2 | CAD wiring: frames read from `HVAC-FLOOR`, ids at creation (`UsableRooms`), sorted lists in both windows (`LoadUnitsModel.Sync`), Commit renumbering with reference updates, dialog row | `RoomsWriter.cs`, `RoomsReview.cs`, `HvacRooms.cs`, `HvacReview.cs`, `LoadUnitsCore.cs`, `LoadUnitsReview.cs`, `RoomsSettingsForm.cs`, `tests/LoadCoreTests` |
| O3 | AI host: bridge args / handlers, Python tools, tests | `BridgeCore.cs`, `BridgeHandlers.cs`, `aitools/cad_tools.py`, `mcp_server.py`, `tests/BridgeCoreTests`, `tests/test_bridge.py` |
| O4 | docs, manual tests | `docs/COMMANDS.md`, `CLAUDE.md`, `docs/MANUAL_TESTS.md`, this plan |

## 4. Room-id references (what Commit updates)

The room id string is stored in: the `HVACAI_ROOM` xdata of the polyline and of its label (and the label text when the room has no
name); the `HVACAI_ROOMDRAFT` tag; the review context originals (dropped at Commit); `HVACAI_PLACED`, `HVACAI_UNITPART`
(rigid / flexible ducts, boxes, diffusers; also `HVACFLEXDUCT` ducts), `HVACAI_UNITDRAFT` and `HVACAI_UNITPARTDRAFT` (all of them
`[app][room id]...`). `HVACAI_LOAD`, `HVACAI_LOADDRAFT`, `HVACAI_DRAFT` (routes) and `HVACAI_ODU` do not hold a room id (the
polyline or a unit handle is the key). Commit writes the new id into polyline and label, and rewrites the unit tags of the
reopened rooms (old id to new id, all rooms in one pass, so swapped ids are safe). Reopen finds the old label by the old id in
`HVACAI_ROOM` before it is overwritten.

## 5. AutoCAD and ZWCAD

The ordering core has no CAD API. Reading `HVAC-FLOOR` uses `Polyline`, `DBText`, `MText` and xdata like the other room code, no
`#if ZWCAD`. Both add-in builds after each C# step; the ZWCAD build and the scripted scenarios of both CADs run on machine Admin
(ZWCAD is not installed on machine PC). MText text is stripped of format codes in the core (`RoomOrder.PlainMText`), not with a
CAD property.

## 6. AI host

`review_read` (rooms and HVACLOADUNITS kinds): rows sorted by the floor order; rooms rows carry `floor`. `propose_rooms(floor_gap_mm=)`
(100 to 100000, refused otherwise). Ids in `review_edit` ops are the new ids (101...). The brief generated by `hosts/` describes ids
only as "the id shown in the list" (checked in O3).

## 7. Tests

Core: `RoomsCoreTests` (floors side by side along X, stacked along Y, gap with and without frames, frame text numbers, duplicate
numbers, more than 99 rooms, new draft id and list place, stable ids, commit renumbering and skipped ids), `LoadCoreTests` (row
order), `BridgeCoreTests`, `tests.test_bridge`. No CAD scenario in this plan. Scripted scenarios whose expectations hold `R<n>` /
`U<n>` ids (the rooms, review, units and route scenarios) must be regenerated on machine Admin in the next full two-CAD run.

## 8. Progress

- 06/12: plan approved; O0 written.
- 06/12: O1 done (commit 99d3979): `FloorFrame`, `FloorLayout`, `RoomOrder` (`Layout`, `AssignRoomIds`, `AssignIds`, `NextFreeId`, `FirstInteger`, `PlainMText`) in `ReviewCore.cs`; `ReviewModel` sorts at every `Sync` / `Apply`, gives `DraftRoom.Floor`, new rows `NextIdFor` / `NextIdAt` (no more `U<n>`), `BuildCommit(taken)` renumbers and fills `ReviewCommit.IdMap`; `ReviewContext.FloorGapMm` (trailing optional value, version 2 kept), `ReviewMerge.Plan` takes a `freeId` callback; `RoomsSettings.FloorGapMm` / `FloorLayer`. RoomsCoreTests 1632 pass (the old tests that asserted `R<n>` / `U<n>` order and ids were rewritten for the new rule).
- 06/12: O2 done (commit 445535c): `FloorFrameReader` (RoomsWriter.cs) read in `RoomsReviewSession.Reload` and `LoadUnitsSession.Reload`; ids assigned in `RoomsOperation.UsableRooms(result, log, db, gap)` (HVACROOMS, the bridge, "Recompute from walls"); Commit renumbers with `RoomsWriter.SurvivingRoomIds`, updates reopened rooms' unit tags (`RemapUnitRoomIds`); `LoadUnitsModel.Sync` uses `RoomOrder`; dialog row; `ReviewRuntimeTest` no longer expects `U1` / `U2`. LoadCoreTests 1794 and UnitCoreTests 35760 pass (both link `RoomsCore.cs` / `ReviewCore.cs` now). Add-in builds on AutoCAD (scratch OutDir, AutoCAD was running); ZWCAD build not run (not installed on machine PC).
- 06/12: O3 done (commit f837f44): `BridgeApplyRoomsArgs.FloorGapMm` (`floor_gap_mm`, 100-100000, also `reopen`), `floor` in `review_read` rows (rooms and load_units), `floor_warnings`; Python `propose_rooms(floor_gap_mm)` (refused out of range), found.rows without arch_rooms ids; docstrings and examples use floor ids. BridgeCoreTests 3039 pass, `tests.test_bridge` 55, full Python 160 pass. The `hosts/` brief does not mention room ids (it is generated from the tool docstrings).
- 06/12: O4 done: docs (`COMMANDS.md`, `CLAUDE.md`, manual T107-T110). Scenarios to regenerate / re-check on machine Admin in the next full two-CAD run (ids `R<n>` / `U<n>` in expectations): the rooms scenarios (`rooms_*`, `review_*`, `bridge_rooms_*`, `rooms_review_*`), the load / units scenarios that read room ids (`load_then_units`, `units_*`, `loadunits_*`, `bridge_units*`, `bridge_load_units*`), `routedraft` and `bridge_routes`. Not run here (no CAD suites by policy).
- 06/12: O5 fix: (1) floors and ids see the COMMITTED rooms that stay (`CommittedRoomReader` in RoomsWriter.cs, `CommittedRoom` / `RoomOrder.Layout(..., committed, itemIds)` / `FloorFromIds` in ReviewCore.cs): a committed floor keeps the number its ids show (101... = floor 1, frames win, `R<n>` none), new floors take the next free number, and committed ids are skipped in `UsableRooms` (quick Yes/No, review drafts, `apply_rooms`), in the review (`ReviewModel.Committed`, set in `Reload`; `NextIdFor`) and at Commit (`UseCommitted`; `SurvivingRoomIds` removed). HVACROOMS floor by floor without frames now gives 101..., then 201... on both paths. `LoadUnitsModel` floors use the rows' ids. (2) `RemapUnitRoomIds` remaps an id two committed rooms share only for unit objects inside the reopened room (`ReviewReopen.UnitRoomTarget`, 5 mm). (3) HVACROOMS / HVACREVIEW and every rooms writer create `HVAC-FLOOR` (colour 30, not plotted). RoomsCoreTests 1782, LoadCoreTests 1800, UnitCoreTests 35760, BridgeCoreTests 3039 pass; AutoCAD add-in builds (scratch OutDir, AutoCAD was running); ZWCAD build not run (not installed on machine PC). Manual T111-T112.
