# HVACREVIEW: reopen committed rooms (plan, approved 05/12)

## 1. Goal

`HVACREVIEW` (and the AI) can reopen rooms that the room review already committed (polylines on `HVAC-ROOM` with
`HVACAI_ROOM` xdata, labels on `HVAC-ROOM-TEXT`, maybe `HVACAI_LOAD` from `HVACLOAD`) as drafts in the room review window.
Today `HVACREVIEW` ignores the selection and reads only closed polylines on `HVAC-ROOM-DRAFT` (`RoomsReview.Reload`).

## 2. User decisions (05/12)

- Keep the two layers (`HVAC-ROOM` final, `HVAC-ROOM-DRAFT` in review). A single layer was discussed and rejected: it saves
  nothing on the hard part (Cancel / Commit of reopened rooms) and would rework every layer-based draft path and test.
- Reopen IN PLACE: the same polyline (same handle, its `HVACAI_ROOM` and `HVACAI_LOAD` kept) moves to `HVAC-ROOM-DRAFT`;
  no copy, no original left underneath.
- `HVACAI_LOAD` is kept. When the outline changed (`ReviewGeometry.ShapeKey` differs), Commit recomputes the kW from the new
  area with the kept W/m², cooled flag and safety factor (`LoadCore.Compute`) and updates the label; unchanged shape keeps it.
- Indoor units are not moved or re-sized: Commit only warns "room X load changed, check its indoor units".
- The AI host part (V4) is in scope.

## 3. Behaviour

1. `HVACREVIEW` with a pickfirst selection, or (no drafts and nothing selected) a prompt "Select committed rooms to reopen",
   takes the `HVAC-ROOM` polylines with `HVACAI_ROOM` data. Drafts already in the drawing stay; reopened rooms join them.
2. Reopen, one undo group: each polyline moves to `HVAC-ROOM-DRAFT` and gets the draft tag (name / kind / id from
   `HVACAI_ROOM`) plus a "reopened" mark; a snapshot (handle, layer, vertices, bulges, shape key) goes into the review context
   xrecord (`ReviewContext`, created if absent, with no wall layers).
3. Cancel: reopened polylines get their snapshot back (layer, vertices, bulges) and lose the draft tag; other drafts are erased
   as today.
4. Commit: reopened polylines go back to `HVAC-ROOM`, their `HVACAI_ROOM` is updated in place, the load is recomputed when the
   shape changed, their label is updated; the replace box must NOT erase reopened rooms or their labels (it erases every
   `HVACAI_ROOM` entity inside it today). Other drafts commit as today.
5. "Recompute from walls" is unavailable when the context has no wall layers (reopen only); the window says so.

## 4. Steps

| Step | Content | Files |
| --- | --- | --- |
| V1 | CAD-free core: `ReviewContext` snapshots (encode / decode, version 2, still reads version 1); mapping from `HVACAI_ROOM` values to draft fields; load recompute helper (shape key compare + `LoadCore.Compute`); core tests | `ReviewCore.cs`, `LoadCore.cs` (if needed), `tests/RoomsCoreTests` |
| V2 | `HVACREVIEW`: selection / prompt, reopen in place, snapshot into the context | `HvacReview.cs`, `RoomsReview.cs`, `RoomsWriter.cs` |
| V3 | Commit and Cancel for reopened rooms (in-place update, load recompute + label, warning, replace box skips them); check whether units reference room handles (`UnitPlacementCore.cs`) | `RoomsReview.cs`, `RoomsWriter.cs`, `LoadWriter.cs` |
| V4 | AI host: `propose_rooms(reopen=true)` on the pickfirst selection opens the review window with the reopened rooms; `review_read` / `review_edit` work as today | `BridgeHandlers.cs`, `aitools/`, `mcp_server.py`, `tests/test_bridge.py` |
| V5 | `ReviewRuntimeTest` checks and scripted scenario `review_reopen` (both CADs), docs, manual T99-T101. Also: fix the V3 gap (a reopened room with an invalid outline stays a draft at Commit, but its old label can be erased by the replace box: keep labels of reopened rooms that were not written); test the unerase path of Cancel, a changed vertex count, `propose_rooms(reopen=true)` end to end with Commit / Cancel read by `cad_result`, and the refusal with nothing selected | tests, `docs/COMMANDS.md`, `CLAUDE.md`, `docs/MANUAL_TESTS.md` |

## 5. Two CADs

Same sources for AutoCAD 2023 and ZWCAD 2026 (`ZwMap.targets`); no `#if ZWCAD` expected. Xdata only after `AppendEntity`
(no new entity here: reopen and commit edit existing polylines). Both add-in builds after each C# step.

## 6. Tests

V1-V4: build both add-ins, run only the related core suites (`RoomsCoreTests`, `LoadCoreTests` if touched,
`tests.test_bridge` for V4). CAD scenarios only in V5, in the one full two-CAD run on machine Admin. Manual checks (picking,
window look) go to `docs/MANUAL_TESTS.md` T99-T101 for the user's batch.

## 7. Progress

- 05/12: plan approved.
- 05/12: V1 done: `ReviewSnapshot` + `ReviewContext.Snapshots` / `HasWallLayers` (xrecord version 2, version 1 still read), `DraftRoom.Reopened`, `ReviewReopen.DraftFromRoomXData` / `RecomputeLoadKw` (cooled is not stored in HVACAI_LOAD: derive it as W/m2 > 0), tests in `RoomsCoreTests` (LoadCore.cs linked). V2 must write / read `Reopened` in the draft tag (`RoomsReview.ReadTag`, `RoomsWriter.DraftTag`).
- 05/12: V2 done: `HVACREVIEW` (UsePickSet; pickfirst or, with no drafts, a SelectionFilter prompt) reopens `HVAC-ROOM` + `HVACAI_ROOM` polylines in place via `RoomsWriter.ReopenRooms` (one transaction: snapshot into `ReviewContext`, layer to draft, draft tag, HVACAI_ROOM / HVACAI_LOAD kept); `RoomsReview.Reload` sets `DraftRoom.Reopened` from the snapshot. Until V3, Cancel erases reopened rooms. ZWCAD build not run (not installed here).
- 05/12: V3 done: Commit of reopened rooms (`ReviewReopen.WithoutReopened` keeps the reopened polylines out of the replace-box erase list; `RoomsWriter.CommitDrafts` overload with snapshots erases the old label of each reopened room (nearest label of its id, inside the box or not), rewrites HVACAI_LOAD via `RecomputeLoadKw`, new label carries the load, Commit message gets "Room X: load changed a -> b kW; check its indoor units."; snapshots dropped). Cancel restores reopened rooms from the snapshots (layer, vertices, bulges, draft tag cleared, unerases an erased polyline; failures counted in the message), erases only new drafts. Core tests added; no CAD run. Units store no room handles, so none are changed.
- 05/12: V4 done: bridge tool `apply_rooms` takes `reopen` (bool; no snapshot / result needed, `reopen` with `review=false` refused): `BridgeHandlers.ApplyRoomsReopen` takes the pickfirst set, keeps committed rooms (`HvacReviewCommands.CommittedRooms`, now internal), refuses with "Select committed rooms (HVAC-ROOM) in CAD first" when none or when drafts of an open review exist, runs `RoomsWriter.ReopenRooms`, opens the window and answers `review_open` + `review_id` like `apply_rooms` review (Watch / ReviewKinds / SucceedReview). Python `propose_rooms(reopen=True)` sends `{reopen, review}` only (no wall layers, snapshot, arch_rooms); MCP tool text one sentence. Tests: Step6ArgsTests, `tests.test_bridge`. No CAD run, ZWCAD build not run.
- 06/12: review fixes of V1-V4 (main thread): `EraseEarlier` skips ids erased earlier in the transaction (the old label of a reopened room made every Commit with a replace box throw eWasErased); the old label is matched by the id in the polyline's `HVACAI_ROOM` (renamed rows) and `NearestLabelIndex` takes only labels inside the old outline's box grown by a quarter of its larger side (-1 otherwise); "Recompute from walls" carries the snapshots into the new context (Cancel erased reopened rooms after a recompute) and says so for a reopen-only review; Cancel restores each room in a nested transaction (new vertices added before the old are removed, layer last) and keeps the snapshots of rooms it could not restore. RoomsCoreTests 1425 pass.
- 06/12: V5 done: B5 fix (main thread, committed here): a reopened room that Commit leaves as a draft (invalid outline) keeps its old label (`RoomsWriter.ReopenedLabels` keeps it out of the replace-box erase list). Scripted scenarios (both CADs, rooms of "units" with loads): `review_reopen` (typed HVACREVIEW on a pickfirst set, then the bridge edits by hand-window `review_edit` and `test_review` commits: same handles checked by LISP marks, kW recomputed for the changed outline, R2 left as a draft keeps its label), `review_reopen_cancel` (outline erased by `entdel` and a seventh vertex added by `entmod`, then Cancel restores both), `bridge_rooms_reopen` (`propose_rooms(reopen=true)`, a second call refused while the review is open, edit, Commit read by `cad_result`), `bridge_rooms_reopen_cancel`, `bridge_rooms_reopen_refused` (only labels selected); ZWCAD cross entries for the builder's MTEXT labels in `known-failures.json`. NOT run: they run in the next full two-CAD run on machine Admin. `ReviewRuntimeTest` not extended (its queued Commit / Cancel / U steps are tied to the fixed HVACREVIEWDO / U sequence of `run-acad-spike.ps1`; the reopen paths are covered by the scenarios). Docs: `COMMANDS.md` (HVACREVIEW), manual T99-T101.
