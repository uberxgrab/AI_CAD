# HVACDUCTLINE: inline diffusers, reducers clear of taps, flexible ducts to the diffusers

Draft 07/12/2026, approved by the user the same day (decisions in section 3). Steps L1-L4, then L5-L8 (flexible ducts at the leaf
ends, approved 07/12); progress in section 7.

## 1. Problem

- (a) A diffuser under a straight duct run (the single line passes it without ending or branching) is not a network node: only leaf
  ends are terminals (`DuctLineNetwork` constructor, `cad_addin/src/DuctLineCore.cs` around line 172; `TerminalReader.BlockRadius` 400).
  Its airflow is ignored and the duct does not reduce after it. (HVACDUCTCHECK reads the HVACAI_FLOW xdata of drawn ducts and builds
  no network, so it only inherits the flows HVACDUCTLINE writes.)
- (b) At a square tap where the main reduces, the reducer starts at the tee node (RouteSolver: transition at the vertex after the elbow
  takeup, `DuctGeometryCore.cs` around 1060 / 1199), while the tap is anchored on the incoming (larger) wall (`DuctLineCore.cs` around
  549) and spans the branch width / 2 downstream: the tap overlaps the reducer. `DuctFittings.TapFits` (`DuctGeometryCore.cs` around
  467, used by HVACDUCT) is never called by HVACDUCTLINE.

## 2. Design

- L1: the add-in collects the block references of the current space (no nested / xref contents) whose true name (the dynamic block
  definition's name, not `*U`) passes `AssemblyExtractor.IsDiffuserName`, with their plan extents, and passes them to
  `DuctLinePlanner.BuildNetwork` (new optional argument; none = today's behaviour). A diffuser whose perpendicular distance to a segment
  is <= 400 mm with the projection inside the segment attaches to the nearest such segment: within the weld tolerance of an inner node
  that node becomes an inline terminal; otherwise the segment is split there (several on one segment in order). A diffuser within
  400 mm of a leaf end is left to the leaf terminal. Inline terminals are in `DuctLineNetwork.Terminals` (`Inline = true`, after the
  leaves), so the airflow reading and the sizing table include them (`FlowTree` adds a node's demand to its children's flow). The run
  goes straight through an inline node (no tap); in the tags / fixed modes two equal pieces are merged back into one duct.
- L2: in `Layout`, when a run goes straight through a node with a square tap or an inline diffuser and the outgoing size differs, a
  vertex is inserted on the outgoing piece at d from the node, the piece before it keeps the incoming size (only the run's point /
  size lists: the sizing table rows do not change). d = tap downstream half (`TapFits`: rect Wb/2, round (d + base extra)/2) + 50 mm;
  inline diffuser: half its footprint along the duct (300 mm when unknown) + 50 mm; the larger wins. When the run does not solve with
  the shift, the shift is dropped and a warning names the point. Each square tap is checked with `TapFits` against the straight duct
  upstream of it (fittings before it); a tap that does not fit gives a warning (geometry unchanged). RouteSolver and HVACDUCT unchanged.
- L5-L6 (flexible ducts, decisions 7-10): with the dialog option on, `Layout` ends every run that reaches a leaf (not the root, not an
  inline diffuser) with a straight flexible duct: after the run is solved, the last straight (after the last elbow takeup, reducer or tap
  lead) is cut L before the leaf end (or wholly replaced when it is shorter than L; kept rigid with a warning when it is under 300 mm) and
  the run gets `DuctLineFlex` (start = the rigid end's centre, end = the leaf point, diameter, terminal). The add-in draws it with
  `FlexDuctCore.Build` (the HVACFLEXDUCT zigzag) on the run's layer, tagged `HVACAI_UNITPART` [""][0][flex][x<n>] like a flexible duct
  HVACFLEXDUCT draws outside a unit, so HVACQTO counts its chord unchanged. The calculate mode sizes its diameter in a "Flex D" column.

## 3. User decisions 07/12

1. Inline diffusers are recognised like the unit placement does: `IsDiffuserName` (`UnitAssemblyCore.cs` around 2188: the true name
   contains "diffuser", "linear" or "grill", case-insensitive).
2. No air-layer requirement (other offices' layers differ).
3. A diffuser within 400 mm of a segment's interior splits it.
4. Airflow read by the existing `TerminalReader`; none found = an empty terminal row in the sizing table, like a leaf.
5. Clearance between the tap / diffuser and the reducer start = 50 mm.
6. No filter by system: a return / exhaust grille under a supply run also becomes an inline terminal (risk accepted 07/12; the
   user clears or edits its row in the sizing table). Do not add a layer / name filter without asking.
7. Option in the HVACDUCTLINE dialog "Flexible duct to diffusers" (off by default) with its length L (default 1500 mm, 300-3000). It
   applies to ALL leaf ends of the network (not to the inline diffusers of L1, not to the root).
8. The rigid duct stops L before the leaf end; a STRAIGHT flexible duct (the template zigzag of `FlexDuctCore`, as HVACFLEXDUCT) runs from
   there to the leaf point. When the straight duct after the last fitting of the run (elbow takeup, reducer, tap lead) is shorter than L,
   all of it is flexible; when that is under 300 mm (the flexible duct minimum) the duct stays rigid and a warning names the point.
9. No fitting at the joint: the flexible duct starts at the centre of the rigid duct's end, on the run's layer.
10. Diameter: in the calculate-from-airflow mode a round size from the terminal's airflow with the sizing rules of the round ducts
    (`DuctSizer.SizeRound`, role end), in a new editable column "Flex D" of the sizing table (the user decides; the AI never decides
    sizes); in the tags / fixed modes one diameter from the dialog (default 250 = `FlexDuctCore.DefaultDiameter`), also the fallback for a
    terminal without airflow. HVACQTO counts them with no change (the HVACFLEXDUCT tag).

## 4. Steps

- L1 inline diffusers (Opus).
- L2 reducer clear of the tap / diffuser + `TapFits` upstream warning (Opus).
- L3 core tests in `tests/DuctCoreTests` (Sonnet).
- L4 docs (`docs/COMMANDS.md`, this plan's progress); manual tests T115-T116; scripted expectations `ductline` / `ductline_sized`
  regenerated and run on machine Admin in the two-CAD run.
- L5 flexible ducts, core (Opus): `DuctLineSettings` `FlexToTerminals` / `FlexMm` / `FlexDiameter`; the cut in `Layout`, `DuctLineRun.Flex`;
  the diameter per terminal from `DuctNetworkSizing` (auto + hand value) or the dialog. Unchanged when the option is off.
- L6 flexible ducts, CAD side (Opus): dialog checkbox + L + diameter (remembered; test-mode keys `flex_to_terminals`, `flex_mm`,
  `flex_diameter`), the "Flex D" column of the sizing table, the writer (shared with HVACFLEXDUCT) and the preview.
- L7 AI host (Sonnet): `propose_ductline` arguments `flex_to_terminals`, `flex_mm`, `flex_diameter` (defaults off / 1500 / 250), Python tests.
- L8 (Sonnet): core tests in `tests/DuctCoreTests`, docs (`docs/COMMANDS.md`, this plan), manual test T117, scripted scenario
  `ductline_flex` written then and run on machine Admin.

## 5. AutoCAD and ZWCAD

Same sources (no `#if ZWCAD`). AutoCAD build here; ZWCAD build and suites on machine Admin.

## 6. AI host

`propose_ductline` gets the behaviour with no new argument; inline diffusers appear as rows of the sizing table the user edits in CAD;
the AI never decides sizes. Out of scope: HVACWATERSIZE. Flexible ducts (L7): `propose_ductline` gets `flex_to_terminals`, `flex_mm`,
`flex_diameter`; in the calculate mode their diameters are in the "Flex D" column the user edits in CAD.

## 7. Progress

- L1 done 07/12: `TerminalReader.ReadDiffusers` (current space, true name, extents) -> `DuctLineOperation.Plan(db, ...)` /
  `PlanCalculated` -> `BuildNetwork(..., diffusers)` (`AttachDiffusers`; command and `propose_ductline` share the path). Inline
  terminals after the leaves; sizing table source "inline diffuser" / "... (inline)"; log "n terminals (m inline diffusers)".
  HVACDUCTCHECK unchanged (it builds no network). Add-in build clean; DuctCoreTests pass.
- L2 done 07/12: `Layout` records reducer shifts (`ReducerShift`, `ApplyShifts`: trial solve, dropped with a report when the run
  no longer fits) and `CheckTaps` (`TapFits` on the straight duct upstream, report only); inserted pieces in `DuctLineRun.ExtraPieces`
  (no label in `DuctLineWriter`). Four existing DuctCoreTests checks updated to the new geometry (dl size change, a2 drawn sizes).
- L3 done 07/12: `tests/DuctCoreTests/DuctLineInlineTests.cs` (10 cases, about 80 checks; Duct suite 5271 passed, 0 failed under en-US / vi-VN / tr-TR).
- L4 done 07/12: `docs/COMMANDS.md` bullet, manual tests T115-T116. Scripted expectations `ductline` / `ductline_sized` and the two-CAD run: machine Admin.
- L5 done 07/12: `DuctLineSettings.FlexToTerminals` / `FlexMm` / `FlexDiameter` / `FlexMinMm`; `Layout` -> `AddFlex` after the run is solved
  and its taps checked (runs ending at a leaf terminal): the last straight (`RouteStraight` of the last segment, after the last fitting) is
  shortened to `max(0, length - L)` (a rest under 1 mm is dropped: all flexible), the run's last point moves to the rigid end (labels on the
  rigid duct), `DuctLineRun.Flex` = start / end / diameter / terminal; under 300 mm a report names the point and the end stays rigid.
  Diameter: `DuctNetworkSizing.Flexes` (`DuctFlexSizing`: `DuctSizer.SizeRound` of the terminal's flow, role end, + a hand value) ->
  `ApplyTo` -> `DuctLineNetwork.SetFlexDiameter`; else `FlexDiameter`. `DuctLineOptions` keys `flex_to_terminals`, `flex_mm` (300-3000),
  `flex_diameter` (50-1250). The core does not call `FlexDuctCore` (DuctCoreTests does not compile it): the add-in builds the symbol.
- L6 done 07/12: dialog checkbox + L + diameter (remembered; ignored when off); sizing table column "Flex D" (leaf rows, editable, ✎ when
  typed; shown only with the option on); `DuctLineWriter` draws `FlexDuctCore.Build` through `HvacFlexDuctCommand.AppendFlex` /
  `FlexPartIds` (extracted from HVACFLEXDUCT's writer) on the run's layer and elevation, tag `HVACAI_UNITPART` ["", 0, flex, x<n>] (ids after
  the existing room "" / unit 0 ones), same transaction; preview in magenta, counts in the Yes/No prompt and the log. `propose_ductline`
  unchanged (new options default off). Add-in build clean; DuctCoreTests 5271 / HvacQtoCoreTests 19533 pass.
- L7 done 07/12: `propose_ductline` args `flex_to_terminals` / `flex_mm` (300-3000) / `flex_diameter` (50-1250), absent = off / 1500 / 250 (dialog values not used); `bad_args` out of range; reply `settings` echo when on, `planned.flexes` / `written.flexes`; tests in `Step6ArgsTests.cs` (Bridge 3066 passed) and `test_bridge.py` (`test_ductline_flex_args_reach_the_bridge`; aitools / bridge / ai_hosts 99 OK).
- L8 done 07/12: `tests/DuctCoreTests/DuctLineFlexTests.cs` (10 cases, 113 checks per culture; Duct suite 5610 passed, 0 failed under en-US / vi-VN / tr-TR), COMMANDS.md bullet, manual test T117. Scenario `ductline_flex` and the two-CAD run: machine Admin.
