# Test repairs: Norm in-CAD projects, `loadunits_reconnect`, `mepriser_drain`

Recorded on 11/12 at the user's request ("write it into the plan, do not fix it yet"). NOT approved for work: no code is changed until the user says so.
Implementation language: C# 7.3, same sources for AutoCAD 2023 and ZWCAD 2026.

## 1. T1: the two Norm test projects do not build

- Seen: `tests/NormCoreTests/Acad/NormAcadTests.csproj` and `tests/Zw/ZwNormTests` have not built since 07/12, so the in-CAD part of `HVACNORM` has no
  automated test. The AutoCAD-free `NormCoreTests` is not affected, nor is the command itself.
- Cause: both link `DuctLineWriter.cs`, which calls `HvacFlexDuctCommand.FlexPartIds` / `AppendFlex` (`HvacFlexDuct.cs`: command, jig and editor code the
  test projects do not link).
- Fix: move these two methods, with the helpers they need, unchanged into a writer class without command code (a new `.cs` file, for example
  `FlexDuctWriter.cs`), called by `HVACFLEXDUCT`, `HVACDUCTLINE` and the other present callers; link it, and whatever else the build then asks for
  (`FlexDuctCore.cs`, the source of `Units.UnitSettings`), in both test projects. No change of behaviour.
- Check: both projects build; their suites pass (`tests\NormCoreTests\Acad\run-tests.ps1`, and `norm` inside ZWCAD); scenarios `flexduct*`, `ductline_flex`,
  `ductline_vcd` unchanged on both CADs. Tests that did not run since 07/12 may show other failures: report them before changing expectations.

## 2. T2: `loadunits_reconnect` is about 5 mm off

- Seen on AutoCAD 2023, 11/12: 2 checks fail. The unit is 5.1 mm from the expected 3988.05, 5372.99, and the supply flexible duct is 1905.99 instead of
  1902.16 from end to end (it follows from the unit). The same on commit `cafc8ad`, so the damper / flat end work did not cause it. Not run on ZWCAD.
- Cause: not known. The expectation dates from 04/12 (`f19738e`) and was never regenerated; the unit placement and the assembly samples changed after it.
  First suspects, not checked: `4fe34e0` and `049a530` (05/12, diffusers of an assembly in one row, moved along the flow axis only), the spacing
  steps S1-S3b (05/12), or a newer `CAD/MEP_DWT_3.dwg`.
- Same expected unit position in `loadunits_reach`; `loadunits_keep_diffusers` and `bridge_units_offset` use positions derived from it. They may fail the same way.
- Work: run these four scenarios, find the commit or template change that moved the unit, then decide. An intended change: regenerate the
  expectations, reviewed by hand. An unintended one: report it to the user and fix the placement.
- Check: the four scenarios pass on AutoCAD 2023 and ZWCAD 2026; `UnitCoreTests` when the placement changes.

## 3. T3: `mepriser_drain` fails 4 checks

- Seen on AutoCAD 2023, 14/12: floor 3 gets D90 instead of the expected D48, and positions are about 21 mm off (4 checks). The same on `2af67dc`, the
  commit before the round-series / multi-edit change `74e54f5`, so that change did not cause it. Not run on ZWCAD.
- Cause: not known. Likely a stale expectation written before later changes to the condensate sizing factors or the riser gaps; not checked.
- Work: find the commit that changed the result, then decide. An intended change: regenerate the expectation, reviewed by hand. An unintended one:
  report it to the user and fix `HVACMEPRISER` drain sizing / placement.
- Check: `mepriser_drain` (and the other `mepriser_*` / `bridge_risers*` scenarios) pass on AutoCAD 2023 and ZWCAD 2026; `OduRiserCoreTests` when the core changes.

## 4. AutoCAD, ZWCAD, AI host

Both CADs as above; ZWCAD must be closed by the user for its runs. No AI tool, setting or host brief changes.

## 5. Progress

- T1, T2: recorded 11/12, not started, waiting for the user.
- T3: recorded 14/12, not started, waiting for the user.
