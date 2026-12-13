# Power wire: facing units at a cross and at a T end

Draft 13/12/2026; W1 approved by the user the same day (decisions in section 3). W2 is under review with the user. Progress in
section 7.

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
- W2: to be decided (cross in Corridor mode and near-symmetric pairs in `HVACROUTEDRAFT`).

## 3. User decisions 13/12

1. At a T end, the unit on the right of the arrival direction is connected by the REVERSED hook (06/12 convention), then the wire
   runs straight on across the joint to the left unit as a plain drop that ends the run.
2. No room for the hook: the right unit is a spur with the existing warning; both units are still wired.
3. W2 is under review: not started.

## 4. Steps

- W1: `PowerWireCore.cs` T end and the lost-unit fix (Opus).
- W2: to be decided.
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
- W2: to be decided.
- W3 (W1 part) done 13/12: 46 checks in 9 `PipeCoreTests` cases (`PowerWireTests.TEndFacingUnits`), all pass under en-US / vi-VN /
  tr-TR (8133 each, was 8087); `COMMANDS.md` bullet; manual T138. W2 part (`RouteCoreTests`): not started.
