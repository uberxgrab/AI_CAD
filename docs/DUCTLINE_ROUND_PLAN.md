# Round branch before flexible ducts, one block per straight (`HVACDUCTLINE`)

User request and approval 14/12; corrected on the user's request 16/12 (section 5: the whole branch is round, labels on the layer of the ducts).

## 1. Request

1. Calculate mode with flexible ducts: an option to make the last duct before each flexible duct round, sized from the sizing table.
2. A straight main of one size is one duct block, not one block per piece between taps, as `HVACDUCTALIGN` joins coaxial ducts.

## 2. What was built

- **R1 Round last duct** (as built 14/12; since 16/12 the whole end branch, section 5). Dialog checkbox "Round duct for the last segment before the flexible duct (calculate mode; size from the sizing
  table)", enabled only with "Flexible duct to diffusers" and size mode Calculate (`HvacDuctLine.Settings` forces it off otherwise);
  `DuctLineOptions.RoundLast` / `DuctLineSettings.RoundLast`, settings key `round_last`, off by default. `DuctNetworkSizing.Compute(...,
  roundLast: true)` sizes the segment that ends at each leaf terminal round (`DuctSizer.SizeRound` with the End role like the flexible duct,
  user decision 14/12: the row's role is End, a size typed on it is checked with End; e.g. 600 CMH supply -> D315, the Flex D Auto; D300 since the 50 mm round series of `docs/SIZING_TABLE_EDIT_PLAN.md`) and keeps the rectangular size as `Fallback`. The sizing table shows the D size (the user can type another;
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
- User decision 14/12 (the first run found the round duct D250, Main at 3.40 m/s, smaller than its flexible duct D315, End): the round
  last duct is sized like the flexible duct, End role (3 m/s supply), the same diameter as the Flex D Auto; a typed size on that row is
  checked with End. Core: Duct 6 576 checks, 0 failed (RoundLast also checks the End role, the 600 CMH flow and leaf size = Flex D Auto).
  AutoCAD 2023 scripted `ductline_round_last`, `ductline_sized`, `bridge_ductline_sized`, `ductcheck`, `ductline_vcd`: 66 checks, 0 failed;
  only `ductline_round_last` changed (D315 round ducts at 2.14 m/s, 0.19 Pa/m; 300x200>D315 transition 157.5 long; D315 shoe tap 157.5
  deep, so the 300x300 main is 3207.5 and the 300x200 2417.5; `HVACQTO` Ø315 2 x 3.311 m). ZWCAD 2026 scripted, the 14 scenarios plus
  `mepriser_water`, `bridge_risers_water`: 157 checks, 0 failed; `bin\Zw` built and the autoload key registered again.
- Left: manual T142-T143 (T142 reworded 16/12).

## 5. Corrections of 16/12 (user requests)

1. **The whole branch is round.** "Last duct" was read as the last drawn line, so a branch with a bend was round only after its last bend. Now an *end
   branch* is round from where it leaves the main: from each leaf (not an inline diffuser) upstream, past bends and joints, up to the node where
   the duct leaves another one (two or more ducts go on) or an inline diffuser (`DuctLineNetwork.EndBranch`). The straight tail of the main after its last
   tee is an end branch too. A network that is one line from the fan, with no branch and no inline diffuser, keeps the old scope (its last line only).
   - Every segment of it is sized with the End role and has its own rectangular `Fallback`; the table shows D on each row, and a size typed on one
     row is for that row. Round elbows R = 1.5 D, VCD `D<n>` and the shoe tap follow from the size. All-flexible and angled flexible branches as before.
   - Does not fit (`DuctLinePlanner.FitRun`): whole branch, then round from its second piece on, ... from its last piece on (what 14/12 drew), then
     rectangular; the pieces before in their own rectangular size, else in the size of the duct before the branch. Reports "The branch to the flexible duct
     at (x, y) does not fit with D... from its start: it is WxH up to (x, y) and round from there." / "... is too short for D...: it stays WxH."; a
     branch of one piece keeps the 14/12 sentence.
   - A branch with bends must also leave 300 mm for its flexible duct: the solver may tighten the round elbows to R = D / 2 for it (reported by the
     solver as before).
   - `HVACQTO` counts the round ducts and dampers; elbows are not counted, like every generated fitting (older decision, unchanged).
   - Dialog text "Round ducts for the whole branch before the flexible duct (calculate mode; size from the sizing table)"; the key stays `round_last`.
2. **Labels on the layer of the ducts.** Every size / airflow label of `HVACDUCTLINE` (calculate, tags, fixed, AI bridge) is on the layer of its run, colour
   ByLayer, instead of `EIA_1 Airflow+velocity`, which the command no longer makes. `HVACMEPRISER` keeps that layer. Checked readers: `TerminalReader`
   (any layer), `HVACQTO` (no texts in its selection), `HVACDUCTCHECK` / `HVACDUCTALIGN` (blocks and curves), `mep_normalize.py` (any layer): no change.

Checks: core Duct 7 035, 0 failed (`DuctLineFlexTests`: RoundBranch, RoundBranchScope, RoundBranchTyped, RoundBranchFallback, RoundBranchShortEnd).
AutoCAD 2023 scripted: new scenario `ductline_round_branch` (a branch with two bends, dampers, flat flexible ends, labels, `HVACQTO`); `ductline_round_last`
changed (its main turns after the last tee, so both its legs are D300 now: 300x300>D300 at 3200, Round D300 2200 + 2050, round elbow R 450; `HVACQTO` Ø300
3 x 5.45 m); the label layer in `ductline_sized`, `ductline_offset`, `ductline_continue`, `bridge_ductline_labels`.
ZWCAD 2026 (16/12, machine Admin, user's ZWCAD closed): the 19 scenarios `ductline*`, `bridge_ductline*`, `flexduct*`, `ductcheck`, `mepriser_duct` pass, 178 checks,
0 failed; `bin\Zw` rebuilt. Left: manual T148-T149.
