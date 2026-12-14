# Round last duct before flexible ducts, one block per straight (`HVACDUCTLINE`)

User request and approval 14/12.

## 1. Request

1. Calculate mode with flexible ducts: an option to make the last duct before each flexible duct round, sized from the sizing table.
2. A straight main of one size is one duct block, not one block per piece between taps, as `HVACDUCTALIGN` joins coaxial ducts.

## 2. What was built

- **R1 Round last duct.** Dialog checkbox "Round duct for the last segment before the flexible duct (calculate mode; size from the sizing
  table)", enabled only with "Flexible duct to diffusers" and size mode Calculate (`HvacDuctLine.Settings` forces it off otherwise);
  `DuctLineOptions.RoundLast` / `DuctLineSettings.RoundLast`, settings key `round_last`, off by default. `DuctNetworkSizing.Compute(...,
  roundLast: true)` sizes the segment that ends at each leaf terminal round (`DuctSizer.SizeRound` with the segment's own role, e.g. 600 CMH
  supply -> D250 when it is Main) and keeps the rectangular size as `Fallback`. The sizing table shows the D size (the user can type another;
  a bare number on such a row is a diameter). Layout: a rectangular duct before it gets the existing rect-to-round transition; a branch
  starts on the 45 degree shoe tap of the rectangular main. A run that does not solve with the round size (`RoundLastFallback`) takes the
  rectangular size, else the size of the duct before it, and reports "The last duct before the flexible duct at (x, y) is too short for
  the transition to D...: it stays ...". Not in `propose_ductline` (always off there).
- **Item 2 Joined straights.** `DuctLinePlanner.JoinStraights(RouteResult)`, after `AddFlex` for every run that solved: consecutive straight
  pieces of the same size on one centre line with no fitting between them (at a tap, an inline diffuser, a joint of two drawn lines) become
  one duct block. The block keeps the first (upstream) piece's start, rotation and segment, so its `HVACAI_FLOW` tag (and what `HVACDUCTCHECK`
  reads) is the upstream flow. Pieces of no length are dropped. A size change still splits (reducer). Every mode, the AI bridge too.

## 3. AutoCAD, ZWCAD, AI host

Same sources, no `#if ZWCAD`. `propose_ductline` has no `round_last` (always off); its reply counts duct blocks, so "ducts" is smaller
where pieces were joined. The host brief needs no change.

## 4. Progress

- R1 and item 2 done 14/12. Core: Duct 6 555 checks, 0 failed (`DuctLineFlexTests`: JoinedStraights, RoundLast, RoundLastTooShort).
- AutoCAD 2023 scripted, 14 scenarios, 141 checks, 0 failed: new scenario `ductline_round_last` (the `ductline` drawing, 600 CMH per end:
  rectangular main, 300x200>D250 transition after the elbow, D250 shoe tap for the branch, two Round D250, `HVACQTO` rows); expectations of
  `ductline`, `ductline_sized`, `ductline_flex`, `ductline_offset`, `ductline_continue`, `ductline_shoe`, `ductline_vcd`, `bridge_ductline`,
  `bridge_ductline_labels`, `bridge_ductline_sized`, `ductcheck` reviewed against the 11/12 dumps: only joins, each joined block starts where
  the first piece did with the sum of the lengths (fewer blocks and entities, bridge "ducts" 4 -> 3 and 8 -> 6); `mepriser_duct`,
  `bridge_risers` unchanged.
- Found, not changed: in `ductline_round_last` the two ends carry half the flow each, so their rigid segments are Main (cap 7 m/s, D250 at
  3.40 m/s) while the Flex D column always uses the End cap (3 m/s, D315): the flexible duct is larger than the round duct it joins.
- Left: ZWCAD 2026 run of the 14 scenarios plus `mepriser_water`, `bridge_risers_water` and the `bin\Zw` build (not run 14/12: the user's
  ZWCAD was open); manual T142-T143.
