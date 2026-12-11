# HVACDUCTLINE: shoe taps for round branches, 100 mm duct sizes, one centre line

Asked and approved by the user on 11/12. Implementation language: C# 7.3, same sources for AutoCAD 2023 and ZWCAD 2026.

## 1. What the user reported

1. A round duct on a rectangular main must use a shoe tap.
2. Duct sides must end in two zeros: no 350, 450; such a duct takes the size of the one before it.
3. Many ducts of one size are still not in line with each other.

## 2. Design

- **S1 Shoe tap.** A round branch on a rectangular main gets the 45 degree shoe (opening D + L, L = max(0.5 D, 102 mm)) in HVACDUCTLINE, HVACDUCT
  and HVACDUCTALIGN; the conical tap stays for a round main (`DuctFittings.IsConicalTap`).
  - A branch that is all flexible duct starts on a shoe of the flexible duct's own diameter (`FlexOnlySize`).
  - A branch line at an angle that is all flexible duct (tap mouth to end at most the flexible length): a square shoe, and the duct
    curves from it to the end (`AngledFlex`). A rigid angled branch stays as before (no tap, reported).
  - A main that ends in a square tee goes on half the larger branch + 100 mm past the node, both branches are tapped. Other bullheads stay as before.
- **S2 Size step.** `DuctSizingOptions.SizeStep` (key `sizestep`, 50 or 100, default 100; also for settings files without the key): the calculated width and height are
  multiples of it, rounded up, so 350 becomes 400 like the duct before it and the reducer goes away. Combo box in the sizing dialog; `HVACMEPRISER` uses the
  same options. Sizes from tags, typed sizes, the height / width limits typed by the user and round ducts are not changed.
  The core class `DuctSizingSettings` itself defaults to 50 (the tests of the sizing method).
- **S3 One centre line.** Cause: line ends up to the weld tolerance (100 mm) apart were joined at one point, which tilted the next duct by up to about a
  degree. `DuctLinePlanner.AlignStraights` puts consecutive lines within 2 degrees (small side steps included) and at most the weld tolerance off onto one centre
  line, from the fan side, in the direction of the first line (of a later one only when it is over 3 times longer). Branches and turns keep their own
  line: the node slides along. A terminal keeps its drawn position, so a flexible duct still ends at the diffuser. Further off: as drawn, with a report.

## 3. AutoCAD, ZWCAD, AI host

Same sources, no `#if ZWCAD`. The AI tools are unchanged (the AI never decides a size; the step is a setting of the user's dialog).

## 4. Progress

- S1-S3 done 11/12. Cores: Duct 6 354, Pipe 24 261, Bridge 3 126 checks, 0 failed. New scenario `ductline_shoe`; expectations of `ductline_sized`,
  `bridge_ductline_sized`, `ductline_offset`, `ductcheck`, `mepriser_duct`, `bridge_risers` reviewed for the 100 mm step. AutoCAD 2023: the thirteen
  scenarios pass; `DuctAcadTests` 516 checks, 0 failed (it had not built since N3 of 10/12: `DuctLineCore.cs` is now linked, also in `ZwDuctTests`).
- Found, not changed: `NormAcadTests` and `ZwNormTests` have not built since the flexible ducts of 07/12 (`DuctLineWriter` calls
  `HvacFlexDuctCommand.FlexPartIds` / `AppendFlex`; these two belong in a writer class without command code).
- ZWCAD: the sources build; `bin\Zw` not rebuilt and the scenarios not run (the user's ZWCAD was open).
- Left: ZWCAD build and scenarios; manual T132-T134.
