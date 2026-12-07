# HVACDUCTLINE: inline diffusers and reducers clear of taps

Draft 07/12/2026, approved by the user the same day (decisions in section 3). Steps L1-L4; progress in section 7.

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

## 3. User decisions 07/12

1. Inline diffusers are recognised like the unit placement does: `IsDiffuserName` (`UnitAssemblyCore.cs` around 2188: the true name
   contains "diffuser", "linear" or "grill", case-insensitive).
2. No air-layer requirement (other offices' layers differ).
3. A diffuser within 400 mm of a segment's interior splits it.
4. Airflow read by the existing `TerminalReader`; none found = an empty terminal row in the sizing table, like a leaf.
5. Clearance between the tap / diffuser and the reducer start = 50 mm.
6. No filter by system: a return / exhaust grille under a supply run also becomes an inline terminal (risk accepted 07/12; the
   user clears or edits its row in the sizing table). Do not add a layer / name filter without asking.

## 4. Steps

- L1 inline diffusers (Opus).
- L2 reducer clear of the tap / diffuser + `TapFits` upstream warning (Opus).
- L3 core tests in `tests/DuctCoreTests` (Sonnet).
- L4 docs (`docs/COMMANDS.md`, this plan's progress); manual tests T115-T116; scripted expectations `ductline` / `ductline_sized`
  regenerated and run on machine Admin in the two-CAD run.

## 5. AutoCAD and ZWCAD

Same sources (no `#if ZWCAD`). AutoCAD build here; ZWCAD build and suites on machine Admin.

## 6. AI host

`propose_ductline` gets the behaviour with no new argument; inline diffusers appear as rows of the sizing table the user edits in CAD;
the AI never decides sizes. Out of scope: HVACWATERSIZE.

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
