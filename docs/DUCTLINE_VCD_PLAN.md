# Flat flexible duct ends and branch dampers (`HVACFLEXDUCT`, `HVACDUCTLINE`)

User request and approval 11/12.

## 1. Request

1. `HVACFLEXDUCT`: an option to draw the far end flat, like the start (it was always round).
2. `HVACDUCTLINE`: a checkbox that puts a volume damper (VCD) at the branches of the network.
3. `HVACDUCTLINE`: a checkbox for the flat far end of its flexible ducts.

## 2. What was built

- **F1 Flat end.** `FlexEnds.FlatEnd`: the end is the cap of the start, one pitch past the last rung: A(n), A(n) + p t, B(n) + p t, B(n), A(n), all straight,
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
