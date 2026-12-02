# HVACMEPRISER plan (duct and water risers)

Approved by the user 02/12/2026, with the answers below. Steps R1-R4; progress in section 5.

## 1. User answers

1. Template blocks are in `CAD/MEP_DWT_3.dwg` near X=4220615.2233, Y=82148.8712.
2. Typical floor height 3600 mm, editable per floor.
3. Each floor's demand comes from the drawn network (`HVACAI_FLOW` for ducts, kW / LPM for water); typed when absent.
4. Supply + return are drawn as a pair when they fit in the shaft; the user may choose the position. Clear gap (edge to edge):
   duct 50 mm, condensate 50 mm (between adjacent drain risers; drain is a single pipe), refrigerant 0 mm, chilled water 100 mm;
   condenser and hot water also 100 mm.
5. `REC-UP` direction = a direction the user picks.
6. `c-sec` = the true outside diameter.
7. Size labels on each floor plan and a schedule.
8. No up/down symbols; the quantity takeoff must be right. One shaft can hold several risers.
9. No fixed duct edge when the shaft is big enough; a small shaft limits the duct sides (like the A2 max height).
10. (accepted proposals) Refrigerant: `HVACRISER` gets an option to draw gas + liquid as touching `c-sec` pairs (step R3).
    `REC-UP` is placed by picking the shaft's inner corner: the duct then stands 100 mm from both walls (the block's own offset).
    Drain risers are sized by indoor-unit kW like `HVACDRAIN`.

## 2. Template blocks (headless probe on a copy, 02/12)

- `REC-UP` (dynamic, true name with a hyphen; DXF shows `*U1010`): a 200 x 200 square with a cross at x -300..-100,
  y -100..100 around the base point (0,0); fixed corner (-100,100). `Distance1` = side along local Y (end moves -Y),
  `Distance2` = side along local X (end moves -X). The template insert uses X scale -1.25 and rotation 270; the command inserts at
  scale 1 and sets the two distances.
- `c-sec`: circle of diameter 1 + cross + two arcs + a nested insert, on layer `DH-ong gas`; uniform scale = outside diameter.

## 3. Behaviour

`HVACMEPRISER [Duct/Water/Drain]`: pick a point per floor (as `HVACRISER`), floor heights (3600 default, editable), demand per floor
from the drawn network or typed, cumulative demand from the farthest floor to the source, sizes by the existing duct / water
sizing cores, optional shaft outline + position + direction with pair layout and fit check (warn and pick a second position when
it does not fit; a small shaft caps the duct sides), editable preview table, Apply writes one block per riser per floor on the
system layer, a label per floor, a schedule, and xdata `HVACAI_MEPRISER` (system, size, segment length, floor) that `HVACQTO`
reads into its shaft rows. Overlap with existing risers in the shaft gives a warning.

## 4. Steps

| Step | Content | Checks |
| --- | --- | --- |
| R1 | AutoCAD-free `MepRiserCore.cs`: floors, cumulative demand, sizing via the duct / water cores with a shaft cap, pair layout, fit and overlap check | C# core tests |
| R2 | `HvacMepRiser.cs`, `MepRiserWriter.cs`: command, table, writer | headless writer + scripted scenario, AutoCAD and ZWCAD |
| R3 | `HVACQTO` reads riser xdata; `HVACRISER` c-sec pair option | QTO core + scenario; milestone full run on both CADs |
| R4 (later) | bridge tool `propose_risers` | bridge suites |

Manual tests T65-T67 (dialog, picks, shaft fit) after R2/R3.

## 5. Progress

- 02/12: plan approved; R1 started.
- 02/12: R1 done. `cad_addin/src/MepRiserCore.cs` (namespace `HvacAiCadAddin.Risers`, no CAD references): `MepRiserFloors` (floors farthest first, 3600 mm default, per-floor height), `MepRiserSizer.SizeDuct / SizeWater / SizeDrain` (chain `FlowTree`, every segment a main; `DuctSizer`, `WaterSizer`, `DrainSizing.TableSize` do the maths; water demand in kW or LPM), `MepRiserLayout.DuctCap / ApplyDuctCap` (shaft cap on the duct sides) and `Place` (pair along the width or the depth, rectangles turned either way, gaps 50 / 50 / 0 / 100 mm, 100 mm duct corner offset, fit result with a reason, largest segment via `MepRiserSizing.LargestFootprint`), `RiserOverlap.Check`. Warning texts are Vietnamese. Tests: `tests/PipeCoreTests/MepRiserTests.cs` (297 checks x 3 cultures; the project now also links `DuctLineCore.cs`, `DuctSizingCore.cs`, `MepRiserCore.cs`). Pipe 23,955 and Duct 5,100 core checks pass; the add-in builds.
- 02/12: R2 done (details in `docs/COMMANDS.md`, section `HVACMEPRISER`). Core: wall clearances 50 / 50 / 50 / 100 mm (`RiserGaps.WallOf`), REC-UP base = near corner (-100 along the width, +100 along the depth) after probing the block (the earlier (-100, -100) was wrong), and the pair cap now gives the larger / smaller room side as the sizer's width / height. New `HvacMepRiser.cs` (command, table, prompts, test input), `MepRiserWriter.cs`; scenarios `mepriser_duct`, `mepriser_water`, `mepriser_drain` on AutoCAD and ZWCAD; manual T65-T66.
- 02/12: R3 done; R1-R3 complete, R4 (bridge tool `propose_risers`) later. `HVACQTO` reads `HVACAI_MEPRISER` blocks (`TakeoffRiserInput`; CHWS/CHWR/CWS/CWR/HWS/HWR to the steel rows, DRAIN to uPVC, GAS/LIQ to copper, other codes to the duct rows; length = segment length; no equipment row). `HVACRISER` option (settings `csec`, asked in the Change-them branch, default off): gas + liquid as touching `c-sec` on the pair layer (`MepRiserLayout.RefrigPair`, centred on the riser point), carrying `HVACAI_RISER` and `HVACAI_MEPRISER` (`GAS`/`LIQ`, id `R1-GAS`). The dump no longer scrubs the `HVACAI_MEPRISER` size text (`D27` is asserted in `mepriser_drain`). Scenario `riser_csec`; manual T67. Milestone full run (no AutoCAD-vs-ZWCAD compare): core 100,665 checks in 10 projects (Qto 19,347, Pipe 24,027, OduRiser 543), Python 131 tests, AutoCAD scripted 51 scenarios / 420 checks all pass; ZWCAD all-suite: scripted 405 passed + 8 known, bridge 428, palette 109, norm 37, oduriser 33, smoke 16, unit 28 pass (smoke, duct and unit timed out in the first run while an AutoCAD run shared the machine, smoke and unit passed on the retry; bridge_loadunits_cancel timed out twice in the full run and passed on its retry). Two ZWCAD failures are not caused by R3: `bridge_watersize` (workbook without AHU-01; fails the same at commit b059c82) and the duct suite (`template duct refs unreadable = 68`, passes 516/516 at b059c82 with the committed template: the working-tree `CAD/MEP_DWT_3.dwg` is modified).
- 02/12: R4 done: bridge tool `propose_risers` (`BridgeRisersArgs`, `BridgeHandlers.ProposeRisers`, `HvacMepRiserCommand.Run(document, MepRiserAi)`): kind duct / water / drain, pair or single (duct `preset` for a single riser), water options as `propose_water_sizes`, floors `[{name, height_mm, demand, demand_unit}]` by the order the user picks them (name / height / demand skip the name prompt and the demand selection), optional `schedule_point`; no settings dialogs (remembered settings with the AI's fields over them, never saved); the user picks the floors, the shaft and the schedule point, edits and Applies the table and answers the last Yes/No (no selection needed); answer applied / cancelled / no / esc with the floors and blocks as left. The AI never decides a size. Scenarios `bridge_risers` and `bridge_risers_water` equal `mepriser_duct` and `mepriser_water`.
