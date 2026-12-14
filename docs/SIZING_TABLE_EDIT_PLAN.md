# Round ducts on a 50 mm series, many rows edited at once in the sizing tables

User request and approval 14/12.

## 1. Request and decisions (14/12)

1. Round ducts in 50 mm steps whatever the main duct option: the EN 1506 series of `DuctSizer.RoundSeries` (63, 80, ..., 315, ..., 1250) is
   replaced everywhere by one series 100, 150, 200, ..., 1250 (smallest 100, largest 1250). It applies to the "Round ducts" option of the duct
   sizing, the round last duct before a flexible duct (End role) and the Flex D Auto. A diameter typed by hand stays free (D315 is accepted, no
   warning). Missing `Round D<n>` / `VCD D<n>` blocks are already made by `DuctBlockLibrary.EnsureBlock` / `DuctDamperWriter` (checked, unchanged).
2. Multi-row edit in the sizing tables, like `HVACLOADUNITS` (T114), without changing `HVACLOADUNITS` / `HVACREVIEW`:
   - a. `HVACDUCTLINE` table (`DuctSizingForm`): Shift / Ctrl select rows; a plain click on an editable cell of a selected row keeps the
     selection and edits; Enter puts the text in the same column of every selected row in ONE Recalculate. Flow: the same CMH / L/s on every
     selected terminal (source "typed"), empty clears them. Flex D: the same diameter 50-1250 on every selected leaf, inline rows skipped,
     empty = Auto. Size: "500x300" / "D300" to every selected row; a bare number is read with each row's own shape (a diameter on round rows,
     skipped on rectangular ones unless the whole network is round); empty = Auto. Invalid text changes nothing; Esc cancels; "Edited N rows,
     skipped M" is shown.
   - b. `HVACWATERSIZE` table: the same for the Load kW and Size columns.
   - c. `HVACMEPRISER` riser table (cell selection): cells of ONE editable column on several floors (Shift / Ctrl, also across rows) set by one
     typed text, same rules; the Apply flow is unchanged.
   - The parse-and-apply decisions are AutoCAD-free statics with core tests. No new `.cs` file.

## 2. What was built

- **Series.** `DuctSizer.RoundSeries` = 100 ... 1250 in 50 mm steps (`DuctSizingCore.cs`); `SizeRound` picks from it, so the Round option, the
  round last duct, the Flex D Auto and round duct risers of `HVACMEPRISER` follow. Settings dialog texts: "Round ducts (50 mm steps: 100, 150,
  200 ...) instead of rectangular" and "Duct size step (rectangular; round ducts always 50 mm)". Example: 600 CMH supply, End role (3 m/s) was
  D315 and is now D300 (2.36 m/s, 0.25 Pa/m).
- **Shared result.** `TableEditResult` (`FlowTreeCore.cs`): `Valid`, `Edited`, `Skipped`, `Status()` = "Edited N rows, skipped M." or "Not a
  valid value for this column: nothing changed.".
- **Duct table.** `DuctTableEdit.ApplyFlow` / `ApplyFlexDiameter` / `ApplySize` (`DuctSizingCore.cs`). `DuctSizingForm` grids are
  `MultiEditGrid`s with the new opt-in members (`ReviewPalette.cs`): `KeepSelectionClick` (as `BeforeMouseDown`), `KeepSelectionOnEnter` (Enter
  ends the edit of a multi-row selection without moving down, so the selection stays), `Reselecting` (the preview is not redrawn while the
  selection is set again). `HVACLOADUNITS` sets none of them and keeps its own click. One-row edits go through the same statics.
- **Water table.** `WaterTableEdit.ApplyLoad` / `ApplySize` and `WaterNetworkSizing.ParseLoad` (`WaterNetworkCore.cs`); `WaterSizingForm` as the
  duct table.
- **Riser table.** `MepRiserTableEdit` (`MepRiserCore.cs`): `OverrideKey`, `TryParseDemand` (moved from `MepRiserOperation`, which now calls it),
  `IsSize` (the checks of the size overrides), `Apply(kind, column, text, floors, rows, owner, overrides)`; `MepRiserKind` moved to
  `MepRiserCore.cs` (public); new `MepRiserColumn`. `MepRiserForm`: the grid is a `MultiEditGrid` (cell selection); with two or more cells
  selected the text goes to the selected cells of the edited column (cells of other columns are counted as skipped). A one-cell edit keeps the
  old code (an unreadable size is still stored and warned about).
- **Esc / unchanged cell.** All three tables now apply an edit only when the text was committed (`CellValueChanged`): Esc, or Enter on an
  unchanged cell, changes nothing. Before, it re-applied the cell (a shown size became a hand size, a demand became "typed").

## 3. AutoCAD, ZWCAD, AI host

Same sources, no `#if ZWCAD`; WinForms only. The AI tools are unchanged (`propose_ductline`, `propose_water_sizes`, `propose_risers` pass
airflows / loads / settings; the user edits the tables and applies; the AI never decides a size). The host brief needs no change. The tables
are accepted with their defaults in test mode, so the multi-row edit itself is a manual test (T144-T146); the series is covered by the core
tests and scenario `ductline_round_last`.

## 4. Progress

- 14/12: items 1 and 2a-2c done. Core: Duct 6 831, Pipe 24 786, OduRiser 1 806 checks, 0 failed (`DuctSizingTests` series check,
  `DuctNetworkSizingTests.TableEdit` with mixed round / rectangular rows, inline rows, empty and invalid text, `WaterNetworkTests` table edit,
  `MepRiserTests.TableEdit`; `DuctLineFlexTests` D315 -> D300).
- AutoCAD 2023 scripted, 12 scenarios, 145 checks, 0 failed: `ductline_round_last`, `ductline_sized`, `bridge_ductline_sized`, `ductcheck`,
  `ductline_vcd`, `ductline_offset`, `mepriser_duct`, `bridge_risers`, `mepriser_water`, `bridge_risers_water`, `watersize`,
  `bridge_watersize`. Only `ductline_round_last` changed, reviewed against the dump: Round D315 -> D300 (v 2.14 -> 2.36 m/s, 0.19 -> 0.25
  Pa/m); the shoe tap and the 300x200>D300 transition are 150 deep instead of 157.5 (the transition now has straight sides), so the 300x300
  main is 3200 (was 3207.5), the 300x200 starts at 3350 and is 2425 long, the round ducts start 7.5 mm earlier and are 1200 / 2125 long;
  labels "D300 / 600 CMH"; `HVACQTO` round 300 mm row 2 x 3.325 m, pi x 0.3 x 3.325 = 3.13374 m2, 0.58 mm sheet 9.39874 m2. `mepriser_drain` fails 4
  checks the same way at the commit before this work (its expectation predates the 06/12 condensate factor and the gap changes): not caused
  here, not fixed.
- ZWCAD 2026: not run (the user's ZWCAD was open); `HvacAiCadAddin.Zw.csproj` builds into a scratch folder. Left: ZWCAD scripted run of the
  scenarios above and `bin\Zw` build on machine Admin; manual T144-T147.
