# HVACDUCTLINE: offset opposite branches, size-only labels, continuing an existing duct

Approved by the user 10/12/2026. Steps N1-N4; progress in section 5.

## 1. Problem (reproduced 10/12 in the core: main 650, two opposite branches, the main reducing)

| Offset of the branches | Before |
| --- | --- |
| 60 mm (inside the weld tolerance) | one branch welded to the other's node and drawn tilted |
| 102, 200 mm | "Segment n is too short for the fittings at its ends: 102 mm between points, 325 mm needed": the whole main is lost |
| 400, 600 mm | drawn, the reducer overlaps a tap |

Also: labels always carry the airflow ("500x400 / 3600 CMH", calculate mode only), and a network drawn after another one
ignores the ducts that are already there (it starts where its line starts, with no reducer).

## 2. Design

- N1 (`DuctLineCore.cs`): `CarrySizes` before `ApplyShifts`: a piece between two nodes of a straight run that cannot hold clear + reducer +
  the next tap's upstream need keeps the larger incoming size; the reducer goes after the last node of the chain, the taps move to
  the wall of the larger duct, a report names the piece. Branch ends on a main that runs on past them keep their own line (`endNode`,
  `ThroughMain`): the node moves along the main, or the end gets its own node. The "could not be drawn" report names the segment's points.
- N2: label content size | size and airflow (calculate mode, default as before) and a size label option for the tags / fixed modes
  (off by default). `HVACAI_FLOW` is unchanged.
- N3: the first run continues an existing duct whose open end is near its start: parallel (0.5 degrees; up to 10 degrees it is only reported), same elevation, gap along
  the duct <= 500 mm, offset <= half the old duct's width. The straight line from the start moves onto the old duct's CENTRE line and
  starts at its face; branches keep their direction; another size gets a concentric reducer. The old duct is not changed. Option on by default.
- N4: `propose_ductline` arguments for both; scenarios; docs.

## 3. User decisions 10/12

1. Align by the centre line (not by an edge).
2. "Continue" means running HVACDUCTLINE again from a duct that is already drawn. HVACDUCT is unchanged. A network that starts on the side
   wall of an existing duct is out of scope.

## 4. AutoCAD, ZWCAD, AI host

Same sources, no `#if ZWCAD`. Core tests per step; the `ductline*` scenarios on both CADs at the end (with the ones owed by
`docs/DUCTLINE_FIX_PLAN.md`). The AI never decides a size.

## 5. Progress

- N1 done 10/12 (Duct core 5 826 checks).
- N2 done 10/12 (5 853). The size-only label is written once per straight stretch of one size (`DuctLinePlanner.Labels`), not per segment.
- N3 done 10/12 (5 931): `DuctBlockLibrary.ReadOpenEnds` -> `DuctLinePlanner.OpenEnds` -> `BuildNetwork(..., openEnds)`. When the first duct is too short
  for the reducer, the old size goes on past the first branch (N1), else the run is drawn without a reducer and reported.
- N4 done 10/12: `propose_ductline` `labels` (none / size / size_flow) and `continue_existing`; Bridge 3 114, Python `test_bridge` + `test_ai_hosts` 64.
  New scenarios `ductline_offset`, `ductline_continue`, `bridge_ductline_labels` and the owed `ductline_flex`; `ductline_sized`,
  `bridge_ductline_sized`, `ductcheck` expectations brought up to the 07/12 reducer shift (two more duct pieces). AutoCAD 2023: the ten duct
  scenarios 86 checks, 0 failed. ZWCAD: builds without errors; `bin\Zw` not rebuilt and the scenarios not run (the user's ZWCAD was open).
- ZWCAD 2026 run 10/12: `bin\Zw` rebuilt, the ten duct scenarios, four `flexduct*` and `qto_units_ducted`: 109 checks, 0 failed.
- Host brief regenerated 10/12 (it does not name `labels` / `continue_existing`: the host reads them from the tool description).
- Left: manual T128-T130.
