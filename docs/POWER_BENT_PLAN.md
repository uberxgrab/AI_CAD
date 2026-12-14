# Power wire: the hook on a bent branch

Draft 14/12/2026, questions answered by the user 14/12 (section 3), approved 14/12 (B1-B3). Progress in section 7.

## 1. Problem

- `HVACPOWERWIRE` on an L-shaped draft warns "U1: its branch has a bend; its branch is kept as a plain drop." `HookProblem`
  (`cad_addin/src/PowerWireCore.cs` around 904) refuses every branch with more than two points, and `AddReversedHook` (around 851)
  does the same for the unit reached first at a facing-unit cross / T end. The user wants the hook on a bent branch too: the wire
  goes down the branch as drawn, slants at the unit and rises back PARALLEL to the bent path to the trunk.
- Real case (ZWCAD, `TMB_DHTG.dwg`, layer `HVAC-DRAFT-POWER`, one LWPOLYLINE): A (5097871.6, -4544607.2) -> C (5101278.6,
  -4544607.2) -> E (5101278.6, -4542322.5): a horizontal leg of 3407 mm, a 90 degree bend, a vertical leg of 2284.7 mm. ASSUMPTION:
  this polyline is U1's branch and a separate trunk passes through A or E; which end is not known, so section 2 works all four
  cases (trunk at E or at A, each with both trunk directions).
- Already done: the LAST unit of a wire follows a bent branch (`Evaluate`, `k == lastVertex`; test "a last unit with a bent branch
  keeps the bend", `tests/PipeCoreTests/PowerWireTests.cs` 665). `HVACROUTEDRAFT` power drafts are often bent: Corridor leads
  units out through room doors and corridor cells, and only facing pairs (W2 of `docs/POWER_CROSS_PLAN.md`) are straightened.

## 2. Design (B1)

Notation: s = `HookSize` (300), m = `HookMargin` (50), a = `Station.Along` (unit vector, the trunk direction past the junction T),
branch B0 = T, B1, ..., Bn = P (unit terminal), after `Simplify` drops collinear points; leg i from B(i-1) to Bi has direction di
and length Li; left(d) = (-d.y, d.x).

- Side: the rise lies on the trunk-forward side of the first leg, as today: sigma = sign(left(d1) . a), offset normal
  ni = sigma * left(di) (so n1 = a). The offset keeps that side of the path along every leg (a true parallel offset).
- Corners: bend i (between legs i and i+1) is INNER when d(i+1) . ni > 0 (the branch turns toward the rise side), else OUTER.
  Offset vertex Oi = Bi + s * (ni + n(i+1)) / (1 + ni . n(i+1)) (the miter point; Bi + s*ni + s*n(i+1) for an exact right angle).
- Unit end: the 45 degree slant uses the last leg: Q = P + s*nn - s*dn. Trunk end: R = T + s*a (= T + s*n1).
- Wire: ... T, B1, ..., B(n-1), P, Q, O(n-1), ..., O1, R, then on along the trunk. With n = 1 this is exactly `HookPoints`
  (T, P, P + s*a - s*d, T + s*a), which stays as is; a straight branch keeps today's code path and messages.
- Rise leg lengths: li = Li + e(i-1) + ei, where e0 = 0 (at T), ei = -s at an inner bend and +s at an outer bend, en = -s (the
  slant). An inner corner's rise legs are s shorter at that corner, an outer corner's s longer.
- Reuse: `HookPoints` (n = 1), `Simplify` (collinear points of the branch), `PlaceText`, `DropText` (spur text), the spur run and
  warning code of `Evaluate`, `HookProblem`'s right-angle and next-junction rules, `RefrigCleaner.SegmentDistance`
  (`RefrigCleanerCore.cs` 141, internal, same assembly) for the clearance rule. New: one public static
  `PowerWirePlanner.BentHookPoints(IList<Vec2> branch, Vec2 along, double size)` (returns T ... P, Q, O(n-1) ... O1, R) and the bent
  rules inside `HookProblem`. `PowerWireWriter.cs` / `HvacPowerWire.cs` write `Runs` as they are: no change.

Worked example, the user's L (s = 300). Trunk at E, branch E -> C -> A (d1 = -y, L1 = 2284.7; d2 = -x, L2 = 3407):

| Trunk direction a | Bend at C | O1 | Q | R | Rise legs Q-O1, O1-R |
| --- | --- | --- | --- | --- | --- |
| +x | outer | (5101578.6, -4544907.2) | (5098171.6, -4544907.2) | (5101578.6, -4542322.5) | 3407, 2584.7 |
| -x | inner | (5100978.6, -4544307.2) | (5098171.6, -4544307.2) | (5100978.6, -4542322.5) | 2807, 1984.7 |

Trunk at A, branch A -> C -> E (d1 = +x, L1 = 3407; d2 = +y, L2 = 2284.7):

| Trunk direction a | Bend at C | O1 | Q | R | Rise legs Q-O1, O1-R |
| --- | --- | --- | --- | --- | --- |
| +y | inner | (5100978.6, -4544307.2) | (5100978.6, -4542622.5) | (5097871.6, -4544307.2) | 1684.7, 3107 |
| -y | outer | (5101578.6, -4544907.2) | (5101578.6, -4542622.5) | (5097871.6, -4544907.2) | 2284.7, 3707 |

Wire for the first row: ..., E, C, A, Q, O1, R, ... All four fit (every rise leg far above m).

Z example (test): a = +x, branch (0,0) -> (0,-1000) -> (2000,-1000) -> (2000,-3000) (inner then outer): wire 0,0 / 0,-1000 /
2000,-1000 / 2000,-3000 / 2300,-2700 / 2300,-700 / 300,-700 / 300,0 / trunk on; rise legs 2000, 2000, 700.

Refusals (the unit keeps a plain drop, spur, circled; the existing suffix "; its branch is kept as a plain drop." follows):

1. First leg not within the angle limit of perpendicular to the trunk: unchanged, "its branch does not leave the trunk at a right
   angle".
2. A bend not within `AngleToleranceDegrees` (default 10) of 90 degrees (a U-turn included): "its branch bends by N degrees at
   (x, y); a hook needs right-angle bends".
3. A rise leg shorter than m: "leg k of its branch is N mm, too short for the hook beside it (M mm)", M = m + s*(inner ends of the
   leg, the slant counted) - s*(outer ends); for n = 1 the old text "its branch is N mm, shorter than the hook needs (350 mm)" stays.
4. Next trunk bend or junction closer than s + m: unchanged rule and text.
5. Clearance (bent branches only): a rise segment closer than m to the trunk (the last rise leg tested short of R), to its own drop,
   to any other path of the tree (`DrainTree.Segments`) or to the wire already built (earlier hooks): "the hook beside its bent
   branch would cross or touch another wire at (x, y)". Catches U shapes, branches that run near the trunk and a neighbour's
   short branch inside an inner corner.
6. Arcs: never reach the planner (`RefrigCleaner` refuses polylines with arcs, `RefrigCleanerCore.cs` 437); no new rule.

Cable text (user decision 14/12): on a bent branch, beside the rise leg that meets the trunk (O1 -> R), outside the hook:
`PlaceText(O1, -d1, n1)`. A straight branch keeps today's `PlaceText(hook[2], -toUnit, st.Along)` (its one rise leg is the one
that meets the trunk).

Reversed hook (user decision 14/12): stays refused ("its branch has a bend") in this plan. The facing pairs it serves come from W2,
which always draws one straight piece per unit, so a bent first branch at a cross / T end is rare; the geometry would be the same
offset on the -a side traversed backwards (cheap to add later with `BentHookPoints`), but it doubles the cases to test. Optional B4.

## 3. User decisions (14/12)

1. Geometry as in section 2: the drop runs on the draft branch, the rise runs parallel to it at s on the side the trunk goes on,
   the 45 degree slant on the last leg at the unit (for the user's L: on the horizontal leg into the unit). Confirmed on a sketch
   of the user's L (option A: drop on the draft, rise outside).
2. Cable text beside the rise leg that meets the trunk (bent branches; straight branches unchanged).
3. Bends more than 10 degrees off a right angle keep a plain drop (warned).
4. No B4: the reversed hook with a bent first branch stays a plain drop.
5. In `TMB_DHTG.dwg` the vertical leg (2285 mm) touches the trunk and the horizontal leg (3407 mm) runs into the unit.

## 4. Steps

- B1: `PowerWireCore.cs`: `BentHookPoints`, bent rules in `HookProblem`, `Evaluate` draws the bent hook and its text (Opus).
- B2: `PowerWireTests.cs`, new case group `BentBranchHooks`: the user's L in real coordinates (trunk at E and at A, both trunk
  directions = inner and outer), the Z above, an inner-corner leg too short (a = +x, (0,0) -> (0,-320) -> (2000,-320): rise leg 20,
  spur), last leg too short beside the slant, a bend of 73 degrees refused, the clearance refusal (a short neighbour branch inside an
  inner corner), a bent branch next to a straight one (both hooked, wire order), cable text position, `BentHookPoints` with n = 1
  equal to `HookPoints`. Case "a branch with a bend keeps a plain drop" (762) becomes "... is hooked along the bend"; "a last unit
  with a bent branch keeps the bend" (665) unchanged. Run `tests\run-core-tests.ps1 -Only Pipe` (en-US, vi-VN, tr-TR). Docs:
  `COMMANDS.md` bullet after the T end one (and "keeps a plain drop where a hook does not fit" in the table row stays true),
  `MANUAL_TESTS.md` T141, one `CLAUDE.md` line in Next steps, section 7 here (Sonnet).
- B3 (machine Admin): scripted scenario `powerwire_bent` beside `powerwire` in `tests/Scripted/ScriptedTests/Scenarios.cs` (a rough
  trunk, one L branch hooked, one straight branch, a trunk end) with `tests/Scripted/expected/powerwire_bent.json` (spec checks +
  run-derived vertices); build both add-ins; run `run-acad-scripted.ps1 -Scenario powerwire,powerwire_bent` and
  `tests\Zw\run-zw-tests.ps1 -Suite scripted -Scenario powerwire,powerwire_bent` (unregister / register the ZWCAD key around it).
  `powerwire` must pass unchanged (its branches are straight).
- B4: dropped by the user 14/12 (the bent reversed hook stays a plain drop).

Manual T141 (AutoCAD 2023 and ZWCAD 2026): `HVACPOWERWIRE` on a copy of `TMB_DHTG.dwg` (the `HVAC-DRAFT-POWER` draft): U1 gets the
hook along its L (no warning), the rise is 300 mm off the branch on the side the trunk goes on, the slant is 45 degrees at the unit,
the cable text sits beside the rise leg that meets the trunk; a branch bent at a too-short leg still gets the warning; `U` once undoes it.

## 5. Two CADs

Pure geometry in the core (`PowerWireCore.cs`, no CAD API); the same sources build for ZWCAD 2026 through `ZwMap.targets`, no
`#if ZWCAD`. Writer and command unchanged. Build both add-ins; the scripted scenario runs on both CADs on machine Admin.

## 6. AI host

No new tool or argument: `propose_routes` (power) and `HVACPOWERWIRE` take the same arguments; only the wire drawn at a bent branch
changes. No host brief regeneration.

## 7. Progress

- 14/12: plan approved by the user (B1-B3; B4 dropped).
- B1 done 14/12: `PowerWirePlanner.BentHookPoints` (public; `Simplify` moved up to `PowerWirePlanner`; corners as the
  intersection of the offset lines, the first leg offset by s * along so n = 1 is `HookPoints` exactly), `BentHookProblem`
  (rules 1-5 of section 2, `NextJunctionProblem` shared with the straight rule, clearance with `RefrigCleaner.SegmentDistance`
  against `DrainTree.Segments` and the wire built so far), `Evaluate` draws the hook and places the text with
  `PlaceText(O1, -d1, along)`. A branch with only collinear extra points is now hooked like a straight one. Straight branches and
  `AddReversedHook` unchanged.
- B2 done 14/12: `PowerWireTests.BentBranchHooks` (13 cases: the user's L in real coordinates, trunk at E +x / -x and at A +y /
  -y, cable text, the Z, `BentHookPoints` n = 1, inner leg too short, last leg too short, 73 degrees refused / 85 hooked,
  clearance, bent next to straight, reversed hook still refused); "a branch with a bend is hooked along the bend" replaces the
  plain-drop case. `run-core-tests.ps1 -Only Pipe,Route`: Pipe 24666 / 0, Route 160887 / 0. AutoCAD add-in builds. Docs:
  `COMMANDS.md` bullet, `MANUAL_TESTS.md` T141, `CLAUDE.md` line.
- B3 done 14/12 (machine Admin): scenario `powerwire_bent` in `tests/Scripted/ScriptedTests/Scenarios.cs` (rough trunk from
  (0,0) to a trunk-end unit at (10000,0); the user's L as one polyline at x=4000: vertical leg 2284.7, outer bend, horizontal
  leg 3407 into the unit; a straight branch at x=6990), `scenarios/powerwire_bent.scr`, `expected/powerwire_bent.json` (8 checks:
  one wire polyline and no spur = 0 warnings, the vertex list T, C, A, Q (893,-2584.7), O1 (4300,-2584.7), R (4300,0) as in the
  first row of section 2's table, 45 degree slants, the bent hook's text at (4850,-2515.95) beside O1 -> R, the straight hook's
  text). The predicted vertices and texts matched the first run. `run-acad-scripted.ps1 -Scenario powerwire,powerwire_bent`:
  13 / 0; `run-zw-tests.ps1 -Suite scripted -Scenario powerwire,powerwire_bent`: 13 / 0 (`powerwire` unchanged on both CADs);
  ZWCAD autoload key unregistered around the run and registered again. Left: manual T141.
