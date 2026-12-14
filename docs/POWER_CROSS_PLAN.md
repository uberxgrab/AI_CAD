# Power wire: facing units at a cross and at a T end

Draft 13/12/2026; W1 approved by the user the same day, W2 on 14/12 (decisions in section 3). Progress in section 7.

## 1. Problem

- (A) `HVACROUTEDRAFT`, power: facing units do not get the 06/12 cross (`docs/COMMANDS.md` "Power wire through two facing units")
  in Corridor mode, the default and the only candidate when `HVAC-ROOM` polygons exist (`cad_addin/src/RouteDraftCore.cs` around
  677-681). The grid router never starts a branch at a cell that is already a T (`_deg[cell] > 2`, around 2707) and penalises
  branches within `JunctionSpacing` 2000 mm of a T (around 2404-2407, 2500-2520); Best may pick the MST. Trunk / Line need exactly
  the same along-trunk coordinate (Line: a pair offset 0 < d < `LeadClearance` 300 gives an L on one side). The user's real units
  are offset slightly along the trunk (hand drawn).
- (B) `HVACPOWERWIRE`: a degree-3 T at the trunk end with two opposite unit branches goes through `SplitJunction` count == 2
  (`cad_addin/src/PowerWireCore.cs` around 615-639). "Through" is arbitrary; when that branch is shorter than
  max(`EndUnitTail` 1000, hook + margin) it is trimmed as an overshoot (around 683-689) and that UNIT GETS NO WIRE (only a note);
  the other fails `HookProblem` ("does not leave the trunk at a right angle", around 848) and becomes a spur.

## 2. Design

- W1 (`PowerWireCore.cs`): a T end is a joint of three where both outgoing wires end at a unit, leave in opposite directions and
  each is within the angle limit of perpendicular to the arrival. `SplitJunction` gives no through wire there: the unit on the
  right of the arrival is reached first by the reversed hook of 06/12 (leaves the trunk one hook size s before the joint X, runs
  parallel to the branch, slants 45 degrees into the unit), then the wire runs straight back across X to the left unit as a plain
  drop that ends the run. The chain ends at X (no trunk end unit, no overshoot note). Room rules are those of the reversed hook:
  right branch >= s + 50 with no bend; trunk before X >= s + 50 (+ s after an earlier hooked junction); otherwise the right unit
  is a spur (existing warning) and the wire still ends with the drop to the left unit. Trunk along +x, X = (L, 0), units
  (L, -a) and (L, +a): 0,0 -> L - s,0 -> L - s,-a + s -> L,-a -> L,+a.
- W1, lost units: the trunk end past the last junction is an overshoot (trimmed, note) only when it leaves the joint straight on
  (within the angle limit of the arrival). A short end that turns there ends at a unit: it is kept as a spur (warning) instead.
- W2 (`RouteDraftCore.cs`, power only = `AllowUnitCross`), two parts:
  - `AlignFacingPairs`, after any mode has chosen its tree (Corridor, Best, Trunk, MST, Line) and before the result is filled:
    the straight runs of the tree (pieces on one line touching end to end) are scanned; a unit qualifies for a run when its
    own branch (`Graph.Branch`: from the unit to the first junction, so a branch shared with other units never qualifies)
    meets the tree on that run, it lies off the run, its port has no direction, and its coordinate along the run is within the
    run (or up to tolerance + corridor cell beyond an end). Two qualifying units on opposite sides with offset
    d <= `CrossToleranceMm` form a pair; greedy by smallest d (then unit order), one partner per unit. The two branches are
    removed up to their junctions, the joint J goes to the mean coordinate m on the run (the run is lengthened from its nearer
    remaining end when J lies past it: a T end, W1), and each unit gets one straight wire J -> P + (m - s) * axis (no jog; the
    wire ends inside the block, d/2 from the insertion point). Refused, with a warning naming both units, when a new wire
    would touch any other wire, run through another unit's body (when bodies are given), cross more room walls than the
    branch it replaces (Corridor with rooms), leave the root degree, a unit off a wire end or more counted crossings, or come
    closer than `LeadClearance` 300 mm to another junction (spacing and wall checks skipped when both branches already arrive
    across the run at one joint: only their jogs go). Leftover loose ends are cut, collinear degree-2 nodes vanish in
    `ToPolylines`; crossings are counted again with the moved ends, so the cross is a unit cross, never a crossing.
  - Corridor router (`FacingJoin`): `AlignFacingPairs` alone cannot help Corridor, whose tree snakes from one row of units to
    the other (a pair ends at two different runs). For power the router records each joined unit's own straight drop; a
    remaining unit facing a joined one (opposite side of its drop's joint, d <= tolerance) is joined straight to that joint
    (with the grid jog at its own end), both drops are locked against other branches, and a T of two facing drops may start
    the next branch (no spacing penalty), so the trunk runs on straight through it; the post-process then takes out the jogs.
  - Result: `RouteDraftResult.UnitEnds` (where each unit's pipe ends, input order) and `FacingCrosses`. The CAD side writes the
    `ends` xdata (`DraftReplace.EndUnits`) and the replace-earlier test against `RouteDraftSet.Ends`, so each branch still
    maps to its unit; `UnitPathLengths` are measured to the moved ends; the command line reports the pairs joined.
  - Settings: `RouteDraftSettings.CrossToleranceMm` / `RouteDraftOptions.CrossToleranceMm` (default 300, 0..1000; 0 = only
    exactly opposite units; options < 0 = off), key `cross_tolerance_mm` in the remembered and test-mode `.settings`; dialog
    row "Power: facing units cross within (mm)" under the drafts, enabled when Power is ticked. The bridge uses the remembered
    value (default 300); `propose_routes` `cross_tolerance_mm` is W3.

## 3. User decisions 13/12

1. At a T end, the unit on the right of the arrival direction is connected by the REVERSED hook (06/12 convention), then the wire
   runs straight on across the joint to the left unit as a plain drop that ends the run.
2. No room for the hook: the right unit is a spur with the existing warning; both units are still wired.
3. W2 (14/12): in every tree mode, two power units on opposite sides of one straight trunk run, at most the tolerance (default
   300 mm, dialog field, 0 = exactly aligned only) apart along it, share one cross at their mean coordinate; each wire is one
   straight piece perpendicular to the trunk ending inside the block (no jog back to the insertion point); a branch shared
   with other units is left as it is; farther pairs keep two T's; refrigerant and drain are unchanged.

## 4. Steps

- W1: `PowerWireCore.cs` T end and the lost-unit fix (Opus).
- W2: `RouteDraftCore.cs` facing pairs (post-process + corridor router), settings, dialog, CAD mapping (Opus).
- W3: core tests in `tests/PipeCoreTests` (and `RouteCoreTests` for W2), `docs/COMMANDS.md`, `docs/MANUAL_TESTS.md` (Sonnet).
- Scenario on machine Admin.

## 5. Two CADs

Pure geometry in the core (`PowerWireCore.cs`, no CAD API); the same sources build for ZWCAD 2026 through `ZwMap.targets`, no
`#if ZWCAD`. Build both add-ins; the scripted scenario runs on both CADs on machine Admin.

## 6. AI host

No new tool or argument: `propose_routes` (power) and the `HVACPOWERWIRE` path take the same arguments; only the wire they draw
at a T end changes. The user still selects the rough wire and picks the supply end in CAD, then answers Yes/No.

## 7. Progress

- W1: done 13/12. `SplitJunction` / `BuildChain` / `Evaluate` in `PowerWireCore.cs`; add-in builds; `PipeCoreTests` and
  `RouteCoreTests` pass unchanged. New tests are W3.
- W2: done 14/12. `AlignFacingPairs` / `NextFacingPair` / `CrossPair` and the router's `FacingJoin` / `RecordDrop` /
  `SettlePair` in `RouteDraftCore.cs`; `CrossToleranceMm` in settings, options, `RouteDraftForm.cs`; `UnitEnds` used by
  `RouteDraftWriter.cs` / `HvacRouteDraft.cs`. Add-in builds (0 warnings); `RouteCoreTests` (158967) and `PipeCoreTests`
  (24399) pass with no expectation changed. New tests are W3; ZWCAD build on machine Admin.
- W3 (W1 part) done 13/12: 46 checks in 9 `PipeCoreTests` cases (`PowerWireTests.TEndFacingUnits`), all pass under en-US / vi-VN /
  tr-TR (8133 each, was 8087); `COMMANDS.md` bullet; manual T138. W2 part (`RouteCoreTests`): not started.
- W3 (W2 part) done 14/12: `tests/RouteCoreTests/PowerCrossTests.cs`, 8 cases (offsets 0 / 150 / 300 / 301 in corridor, best, trunk and line; off-grid corridor and T end; tolerance 0 and off; shared branch; spacing refusal and warning; refrigerant and drain unchanged; draft to `PowerWirePlanner`; settings and `EndUnits`): `RouteCoreTests` 160872 (was 158967), `PipeCoreTests` 24399. `propose_routes` `cross_tolerance_mm` (0-1000) + `facing_crosses` per draft: `BridgeCoreTests` 3168, Python `test_aitools` / `test_bridge` / `test_ai_hosts` 104 tests OK; add-in builds, 0 warnings. Manual T139. Left: scenario on machine Admin.

## 8. Merge with machine Admin (recorded 14/12)

Machine Admin has code changes made on 13/12 that are NOT pushed. W1-W3 were made on machine PC on top of origin/main
(`efe3d42`), as commits `1616342`, `e0139d3`, `431c8fd`, `0c5e60e` (not pushed either on 14/12). Before any W step runs on Admin:

1. On Admin: commit the 13/12 work first (`git status`, then a scoped commit); do not stash or discard it.
2. Push the PC commits (the user pushes), then on Admin `git pull --no-rebase` (a merge commit, as `ef94dda` did) and resolve conflicts.
3. Files changed by W1-W3 (`git diff --stat efe3d42..0c5e60e`), where an Admin edit may conflict: `cad_addin/src/PowerWireCore.cs`,
   `RouteDraftCore.cs` (+656 lines: `AlignFacingPairs`, Corridor facing joins), `HvacRouteDraft.cs`, `RouteDraftForm.cs`,
   `RouteDraftWriter.cs`, `BridgeCore.cs`, `BridgeHandlers.cs`, `mcp_server.py`, `aitools/cad_tools.py`, `tests/PipeCoreTests/PowerWireTests.cs`,
   `tests/RouteCoreTests/PowerCrossTests.cs` + `Program.cs`, `tests/BridgeCoreTests/Step6ArgsTests.cs`, `tests/test_bridge.py`,
   `docs/COMMANDS.md`, `docs/MANUAL_TESTS.md`, `CLAUDE.md`, this plan.
4. Manual test numbers: W added T138 (T end) and T139 (near-symmetric crosses). If Admin's 13/12 work also added T138 or later,
   renumber the later ones in `docs/MANUAL_TESTS.md` and in the docs that cite them.
5. After the merge: build both add-ins; run only the related suites (Pipe, Route, Bridge core tests; `tests.test_bridge`,
   `tests.test_aitools`, `tests.test_ai_hosts`); then regenerate the `routedraft` / `bridge_routes` expectations (Corridor power
   trees changed with W2), add a power-cross scenario, run them on both CADs, and rerun `hosts\setup-ai-hosts.ps1` so the host brief
   lists `cross_tolerance_mm`.

