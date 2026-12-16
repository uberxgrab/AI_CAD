# Flat flexible duct ends and branch dampers (`HVACFLEXDUCT`, `HVACDUCTLINE`)

User request and approval 11/12.

## 1. Request

1. `HVACFLEXDUCT`: an option to draw the far end flat, like the start (it was always round).
2. `HVACDUCTLINE`: a checkbox that puts a volume damper (VCD) at the branches of the network.
3. `HVACDUCTLINE`: a checkbox for the flat far end of its flexible ducts.

## 2. What was built

- **F1 Flat end** (geometry of 11/12, replaced 16/12, section 5). `FlexEnds.FlatEnd`: the end is the cap of the start, one pitch past the last rung: A(n), A(n) + p t, B(n) + p t, B(n), A(n), all straight,
  5 n + 9 vertices instead of 5 n + 7. `FlexDuctCore.EndsOf` reads both, so `HVACQTO` (centre length, without the cap) and every redraw (`Reconnect`,
  moved units) keep the shape. `HVACFLEXDUCT` has the keyword `[Flat]` / `[Round]` at all its prompts, remembered in the session, first round. The plan
  said `End`; that word typed at a point prompt is the endpoint osnap. Test key `end_shape=flat`.
- **F2 Dampers.** `DuctLineSettings.BranchDampers` (file key `branch_dampers`, off): every run that starts with a tap gets `DuctLineRun.Damper` between the tap's
  mouth and the duct (`DamperMm` is added to the start lead of the route), as the user draws it in `CAD/MEP_DWT_3.dwg`. Block `VCD D<n>` (n mm long, the duct
  along its +X) or `VCD <W>x<H>` (150 mm long, the duct along its -Y): of the drawing, else of the template, else made with the template's geometry
  (`DuctDamperWriter`). Placed by the centre of the block's closed outline (the base point of `VCD D450` is 25 mm off the others). Tag
  `HVACAI_UNITPART` [""][0][vcd][v<n>], so `HVACQTO` counts it by size.
  No damper, with a report, when the run would not solve with it, when a tap or inline diffuser of the branch stands less than its lead after it, or when a
  flexible duct would be left with less than 300 mm. Branches without a tap (rigid ones at an angle, bullheads) and inline diffusers have none.
- **F3 Flat end in `HVACDUCTLINE`.** `FlexFlatEnd` (file key `flex_flat_end`, off), for every flexible duct of the run; independent of `HVACFLEXDUCT`.

## 3. AutoCAD, ZWCAD, AI host

Same sources, no `#if ZWCAD`. `propose_ductline` has neither option (always off there). The pressure loss of the dampers is not in the sizing table.

## 4. Progress

- F1-F3 done 11/12. Cores: Duct 6 456, Unit 36 213, Qto 19 539 checks, 0 failed. AutoCAD 2023: new scenarios `ductline_vcd`, `flexduct_flat_end` and the
  `ductline*`, `flexduct*`, `bridge_ductline` ones pass.
- Found, not changed: `loadunits_reconnect` fails two checks on AutoCAD (unit 5.1 mm from the expected place, and the flexible duct that follows from it);
  the same on commit `cafc8ad`, so the expectation is older than the template or the unit samples.
- ZWCAD 2026 (11/12, later the same day): `bin\Zw` rebuilt and registered; the 21 duct, flexible duct and riser scenarios pass,
  `ductline_vcd` and `flexduct_flat_end` included (run together with those of `docs/DUCTLINE_SHOE_PLAN.md`).
- Left: manual T135-T137.

## 5. Flat edges on the ends of the line (16/12, user request)

Of a flexible duct with flat ends both caps stuck out one pitch past its line. Now its two straight edges stand exactly on the two ends of the line, square to
it and centred, in `HVACFLEXDUCT` (points and `[Line]`) and `HVACDUCTLINE`, preview and drawing.

- `FlexDuctCore.Symbol`, flat: n = max(1, floor(L / (D / 4)) - 2) cells, pitch p = L / (n + 2), rungs at p ... (n + 1) p, edges at 0 and L; still 5 n + 9
  vertices. A round-ended symbol (5 n + 7, the template's) is unchanged, its cap behind the start included.
- `EndsOf` gives the middles and directions of the two edges; `CentreLength` (`HVACQTO`), `ChordMm` and the 300 / 3000 mm limits go edge to edge;
  `FlexDuctCore.EndPoints` replaces "first and last vertex" in `UnitAssemblyCore.cs` (same points for a round symbol).
- Flat flexible ducts drawn 11/12-15/12 are still recognised and keep their edges where they were drawn when they are redrawn; `HVACQTO` now counts them edge to
  edge too, so two pitches (about D / 2) more than before.
- In `HVACDUCTLINE` the start edge is on the end of the rigid duct (or the mouth of the tap / damper) and the end edge on the end of the drawn line, also
  when the duct moved onto the centre line of the part before it.

Checks: core Unit 37 065, Duct 7 035, Qto 19 575, 0 failed. AutoCAD 2023 scripted: `flexduct_flat_end` (300 mm of D250: n 2, p 75, edges at x 0 and 300) and
`ductline_vcd` (325 mm: n 3, p 65, edges at y -275 and -600) changed, the round ones did not. The 23 unit / `HVACQTO` scenarios with ducted units draw exactly what commit `d0a4a9d` draws (dumps identical);
14 of them fail their older expectations on that commit too (the unit 5.1 mm off and what follows, see `docs/TEST_REPAIR_PLAN.md`), not touched.
ZWCAD 2026 (16/12, machine Admin): `flexduct*` (5) and `ductline_vcd` pass with the other duct scenarios (19 scenarios, 178 checks, 0 failed; `docs/DUCTLINE_ROUND_PLAN.md`
section 5); `bin\Zw` rebuilt. Left: manual T150.
