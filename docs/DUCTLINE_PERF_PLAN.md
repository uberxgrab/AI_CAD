# `HVACDUCTLINE` speed on large selections

Recorded 16/12. The user wants it LATER: not approved, not started; do not change code without a go-ahead.

## 1. Report

14/12, ZWCAD 2026, `TMB_DHTG.dwg`: ZWCAD stopped responding for up to about 20 minutes after the first dialog, before the sizing table.

## 2. Cause

- The command reads every LINE / LWPOLYLINE / POLYLINE / ARC / SPLINE of the selection (`DuctLineOperation.ReadCurves`), also what the
  add-in drew itself. The zigzag flexible ducts (100+ vertices each) lie on the same layer as the single lines, so each fold becomes a
  duct segment and the fold ends become false terminals. Every run adds flexible ducts, so the next one is slower.
- `DuctLinePlanner.BuildNetwork` grows at least with the square of the segments: each line end is compared with all nodes, each segment
  with all nodes (tee split), and `ThroughMain` (N1, commit 0e5a606) scans all segments for every welded end, with a nested scan.
  `DuctLineCurve.Group` also builds a new string in these inner loops.
- "Continue an existing duct at the start" is not the cause: `ReadOpenEnds` takes 0.1-0.2 s. `BuildNetwork` runs with or without it.

`BuildNetwork` on copies of the user's drawing (AutoCAD 2023 accoreconsole, Debug add-in, 15/12):

| Selection | Current code | Prototype (part 2) |
| --- | --- | --- |
| The user's 26 lines, continue option on | 0.04 s | - |
| Whole layer, autosave 14/12 17:09 (331 curves, 23 flexible ducts) | 44 s | 1.3 s |
| Whole layer, file saved 14/12 17:53 (555 curves, 157 flexible ducts) | over 8 min, stopped | 7.2 s |

Not known: what the user had selected in the slow run. Not measured: ZWCAD.

## 3. Proposal

1. **Skip the add-in's own objects** when the selection is read: polylines tagged `HVACAI_UNITPART` (flexible ducts) and `HVACAI_FITTING`.
   Report how many were left out. Changes behaviour: they are no longer taken as ducts.
2. **Grid lookup** in `BuildNetwork` (weld, tee split, `ThroughMain`) and the group computed once per segment. Candidates come in index
   order, so the result should be the same. Prototype: `docs/DUCTLINE_PERF_PROTOTYPE.patch` (against `DuctLineCore.cs` of `bd2999a`). Checked: same output
   on synthetic networks and on 29 lines + about 9 000 room outline segments; `DuctCoreTests` 6 831 checks, 0 failed.

Not proposed now: progress bar / Esc (changes the control flow; probably not needed after 1 and 2).

## 4. Before committing it

Compare the output of the old and the new core on the user's drawing (only the time was measured there); `DuctCoreTests`; the `ductline*` and
`bridge_ductline*` scenarios on both CADs; a scenario with a flexible duct in the selection.

Workaround until then: select only the single lines; "N lines selected" in the first dialog should match.
