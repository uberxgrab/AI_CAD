# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

It is based on `AGENTS.md`, with details corrected against the code. Where the two differ, trust this file and
verify against the source. Detail lives in `docs/COMMANDS.md` (every command's full behaviour, module notes) and
`docs/TESTING.md` (test projects, scripted-test rules, ZWCAD facts and results, full pitfalls); keep this file lean.

## Product

Foundation for an MEP design-assistance toolkit, focused first on HVAC:

- AutoCAD drafting-assistance commands for MEP/HVAC layouts.
- Quantity takeoff from CAD drawings.
- Area-based HVAC heat-load calculation.
- Drawing validation and AI-assisted detection of likely design/drafting
  mistakes.

## Usage and test policy

User decision 01/12, to cut usage:

- Each phase runs only the test suites related to what it changed. Full runs (`run-zw-tests.ps1 -Suite all`, both CADs)
  only at milestones: end of D2, end of A, end of B (user decision 02/12: no AutoCAD-vs-ZWCAD `-ZwDump` compare any more). Rerun only the failing suite after a fix.
- Each phase updates docs in two places only: the progress section of its plan (`docs/SIZING_REVIEW_PLAN.md` section 10)
  and one line in this file (plus `docs/MANUAL_TESTS.md` when there are new manual checks). Detail goes to
  `docs/COMMANDS.md` / `docs/TESTING.md`, not here.

## Repository layout

Python pipeline (repo root): `main.py` (CLI), `parser.py`, `geometry.py`, `rules.py`, `models.py`, `reporting.py`, `config.json`.
Tầng 0 (no AI; ezdxf + shapely): `tcvn3.py`, `arch_extract.py`, `unit_profiles.json` (room-type defaults of the unit assemblies; the sample assemblies themselves are read from the template at run time by `UnitAssemblyCore.cs` / `UnitSampleReader`), `arch_rooms.py` (`HVACROOMS` back end). `heat_load.py` +
`heat_load_table.json` (`HVACLOAD` back end; W/m² values are PLACEHOLDERS). `mep_normalize.py` (back end of `mep_map` and `HVACNORM`).
`mcp_server.py` + `aitools/` (MCP server, mcp 2.x `MCPServer`, stdio, never print to stdout; 27 tools: Phase 1 DXF tools,
`cad_*` / `propose_*` / `move_unit` / `export_boq` over the named-pipe bridge (15 add-in tools), Python-only `get_unit_profiles` / `set_unit_profile`; privacy modes in `aitools_config.json`; failures raised as
`ToolError`). Host: VS Code + Copilot via `.vscode/mcp.json` (the user removed its `hvac-cad` entry on 30/11 on purpose, commit
`97a8807`: the Claude Code server comes from `.mcp.json`; do not restore it or suggest restoring it). Details: `docs/COMMANDS.md`.

- `cad_addin/`: managed C# AutoCAD add-in (AutoCAD 2023, .NET Framework 4.8, x64, C# 7.3; not ObjectARX/C++). `src/` holds all
  AutoCAD API calls and CAD UI (the testable steps of each command are `internal static` classes beside it, called by the
  command and by the AI bridge `BridgeHandlers.cs`; `ProposalConfirm.cs` is the shared preview + Yes/No). `HvacAiCadAddin.Zw.csproj`,
  `ZwMap.targets`, `register-zwcad.ps1`, `start*.scr` build/load the same sources for ZWCAD 2026 (namespace-swapped copies in
  `obj\Zw\gen\`). `python_bridge.py`: read-only discovery helper.
- `tests/`: Python `unittest`; C# console cores outside `cad_addin/` (its SDK glob would compile them into the add-in); headless
  accoreconsole suites (`DuctAcadTests`, `*/Acad`, `ReviewSpike`; shared `BridgeScripts.ps1`); `tests/Zw/` (suites inside ZWCAD, same
  test files linked); `tests/Scripted/` (end-to-end command tests, both CADs); `tests/run-core-tests.ps1`. Detail: `docs/TESTING.md`.
- `CAD/`: representative CAD inputs (read-only); `CAD/MEP_DWT_3.dwg` is the user's template (duct blocks, refnet blocks, pipe-size
  layers such as `EIA_1 CHWS DN40`, `EIA_1 RP 28.6-12.7 (33.6-44.8)`); convert a copy to DXF to inspect it. `out/`: generated reports.
- `docs/`: `SESSION_HANDOFF.md` (past sessions, user decisions, setup on a new machine; read when resuming), `AI_MCP_PLAN.md`
  (4-phase AI plan), `PHASE2_PLAN.md` (named-pipe bridge; steps 1-7 done), `SIZING_REVIEW_PLAN.md` (duct/pipe sizing and the
  review windows: phases P0, C1-C3, D1, D2 done, then A, B, E; progress in its section 10), `AI_BRIDGE_GUIDE.md` (Vietnamese user
  guide), `MANUAL_TESTS.md` (Vietnamese checklist of every manual test owed, by priority), `COMMANDS.md`, `TESTING.md`.
  `.claude/agents/research.md`: read-only `research` subagent (treats this file as authoritative).

Reusable HVAC analysis belongs in the Python modules. The planned integration is a JSON/file or local-HTTP contract, so do not
embed Python or AI dependencies in the AutoCAD process.

## Python pipeline architecture

`main.py` runs one linear pipeline. Each stage hands plain dataclasses from
`models.py` to the next:

```
parser.load_dxf -> extract_entities      RawEntity
  -> geometry.extract_ducts              DuctPrimitive
  -> build_all_segments                  Segment
  -> build_graph                         networkx.Graph of snapped endpoints
  -> rules.run_all_rules                 ValidationError
  -> reporting.export_*                  report, overlay DXF, features, feedback template
```

- **Input scope:** only `LINE`, `LWPOLYLINE`, and `POLYLINE` count, plus `INSERT`s
  flattened through `virtual_entities()`. A flattened entity on layer `0` takes the
  insert's layer. An `INSERT` that raises is skipped silently. `extract_ducts` is a
  pass-through, so every curve is treated as a duct; there is no HVAC classification
  in Python yet.
- **Segments are mutated by `build_graph`.** `Segment.start`/`end` are rewritten to
  the snapped cluster centres, while `original_start`/`original_end` keep the
  pre-snap rounded values. Rules run after that, so they see snapped coordinates, and
  `detect_near_miss_connections` compares against the originals.
- **Snapping** is union-find over endpoints within `snap_tolerance`, bucketed on a
  grid. Node ids are `N:<x>:<y>` from the rounded snapped point, and edges carry
  `segment_id`, `handle`, `layer`, and `length`.
- **Rules** are the six `detect_*` functions listed in `run_all_rules`
  (`rules.py`). A new rule is a function returning `ValidationError`s plus
  one `errors.extend(...)` line there. `error_id` is `<TYPE>:<suffix>`, and the
  overlay label uses the suffix.
- **Config:** `DEFAULT_CONFIG` in `main.py` and `config.json` hold the same keys;
  `--config` overrides by `dict.update`. Units are drawing units (mm for these
  drawings).
- `--report` writes CSV when the path ends in `.csv`, otherwise JSON. `--features`
  and `--feedback-template` default to `features.jsonl` and
  `feedback_template.jsonl` beside the report.

## AutoCAD commands

One sentence each; full behaviour, files and test status per command: `docs/COMMANDS.md` ("read when working on X").
The add-in registers these commands in `cad_addin/src/`:

| Command | What it does / test status |
| --- | --- |
| `HVACSTRETCH` | Mixed native/dynamic stretch from one selection; the main current feature (design decisions below). Works in AutoCAD and (by hand) ZWCAD. |
| `HVACQTO` | Selection to a SpreadsheetML quotation workbook with formulas and a contingency factor; also counts `HVACAI_MEPRISER` riser blocks (R3) and, since U6 (02/12), indoor units of all 9 families, local outdoor units, committed `HVACAI_UNITPART` boxes / grilles / VCDs and the flexible duct length (review drafts excluded); classification rules in `docs/COMMANDS.md`. |
| `HVACDUCTLINE` | Draws a single-line duct network of another office as `REC_`/`Round D` blocks and fittings. Sizes from `HVACNORM` tags, one fixed size, or (phase A2, 01/12) calculated from the airflow of the terminals with a settings dialog and an edit table (detail in `docs/COMMANDS.md`). Headless-verified on both CADs; dialogs/pick need in-CAD tests (T57-T58). |
| `HVACWATERSIZE` | (phase B2, 01/12) Sizes a drawn single-line chilled / condenser / hot water network: select its lines, pick the plant end, settings dialog, edit table of terminal loads (kW, LPM) and segment sizes, Apply moves the pipes onto `EIA_1 <type> DN<n>` layers cutting only where the size changes (detail in `docs/COMMANDS.md`). Headless-verified on both CADs (`watersize`); dialogs/pick need in-CAD tests (T59-T60). |
| `HVACDUCTCHECK` | (phase E, 01/12) Read-only check of drawn duct blocks: size, airflow (`HVACAI_FLOW` or typed), v, Pa/m and limit warnings of the system preset, listed on the command line and coloured green / yellow / red; writes nothing (detail in `docs/COMMANDS.md`). Core and scenario `ductcheck` verified on AutoCAD; colours and the Enter wait need in-CAD tests (T63). |
| `HVACMEPRISER` | (R2, 02/12; plan `docs/MEP_RISER_PLAN.md`) Duct / water / drain risers through a shaft: reference point per floor, demand from the drawn network or typed, shaft corner + direction (optional outline), sizes by `MepRiserCore`, editable table, then one `REC-UP` (duct) or `c-sec` (pipe, scaled to the outside diameter) per riser per floor with xdata `HVACAI_MEPRISER`, labels and a schedule (detail in `docs/COMMANDS.md`). Scenarios `mepriser_duct`, `mepriser_water`, `mepriser_drain` (writer level; picks replaced by a settings file) pass on AutoCAD and ZWCAD; dialogs, picks, shaft fit and grips need in-CAD tests (T65-T66). |
| `HVACNORM` | Normalises pipes and single-line ducts of another office's drawing (layers, size tags). Writer verified headless; dialog needs in-CAD tests. |
| `HVACCOUNT` | Totals `Line`/`Polyline` lengths on layers starting with `!` and containing `x`. |
| `HVACDUCT` | Draws duct runs as dynamic blocks with generated elbows/transitions/taps (polylines tagged `HVACAI_FITTING`). Partly tested in AutoCAD. |
| `HVACDUCTALIGN` | Revit-style Align of duct edges; joins coaxial ducts, taps at right-angle faces. |
| `HVACPIPESIZE` | Finds a pipe run from a picked line and moves it to a type/size layer by cutting curves. Needs in-CAD acceptance tests. |
| `HVACREFRIG` | Cleans a rough refrigerant network, inserts refnets, sizes pipes by the Daikin VRV IV tables. Needs in-CAD tests. |
| `HVACDRAIN` | Straightens a condensate network toward a drain point, 45 degree joints, sizes by indoor-unit kW. Needs in-CAD tests. |
| `HVACPOWERWIRE` | Redraws a rough tree as the indoor-unit series power wire with hooks. Needs in-CAD tests. |
| `HVACCTRLWIRE` | Control wires from a thermostat to many units, parallel offsets from one template route. Needs in-CAD tests. |
| `HVACROOMS` | Rooms from a selected floor plan and ticked wall layers (separate python.exe); default is the review window. Pipeline verified headless. |
| `HVACLOAD` | Area x W/m² x safety factor per room (user decision, PLACEHOLDER table); writes `HVACAI_LOAD` xdata and a CSV. Not yet hand-tested. |
| `HVACPLACEUNITS` | Chooses indoor units per room from the load and places them: cassettes as before, since U3a (02/12) any of 9 families per room (wall units on the WC / exterior wall, ducted units with the assembly cloned from the template, `HVACAI_UNITPART`). Verified headless on both CADs (`units`, `units_wall`, `units_ducted`); T68-T69. |
| `HVACROUTEDRAFT` | Rough orthogonal trees from units to a target or shaft (unit port offsets are ASSUMPTIONS). |
| `HVACPLACEODU` | Picks and places the outdoor unit for selected indoor units (`VrvTables`); local indoor units (U4c) get one `OU-NIV` / `OU-HP` plan view each, by picks or spaced along a picked line (clearance setting, 300 mm). |
| `HVACRISER` | Multi-floor refrigerant riser: cumulative index, sizes, refnets, markers and schedule; option (R3, default off) draws gas + liquid as touching `c-sec` pairs that `HVACQTO` counts. |
| `HVACREVIEW` | Room review window (drafts on `HVAC-ROOM-DRAFT`, palette is only a view; Commit/Cancel; phase C1-C3). Headless + ZWCAD verified; real mouse/grips need manual tests (T41-T44). |
| `HVACLOADUNITS` | Loads and indoor units in one review window (phase D1; drafts `HVACAI_LOADDRAFT` / `HVACAI_UNITDRAFT`; Commit equals `HVACLOAD` + `HVACPLACEUNITS`). Verified headless on both CADs; manual tests T52-T54. Since U3b (02/12): Family / Var. / Flex mm columns, ducted drafts with `HVACAI_UNITPARTDRAFT` parts (`loadunits_ducted`; T70). |
| `HVACAIBRIDGE` | `[Start/Stop/Status/Autostart]` the named-pipe AI bridge `\\.\pipe\HvacAiCad-<pid>` (current user only); dispatcher on Idle + 250 ms timer; read tools and command tools (U5 02/12: `move_unit`, `propose_risers`, per-room family options, unit profile tools). Headless on both CADs; Idle path needs manual tests. |
| `HVACAIRUN` | Hidden: runs a bridge command tool (`apply_norm`, `propose_ductline`, `propose_water_sizes`, `export_boq`, `apply_rooms`, `apply_loads`, `propose_units`, `propose_routes`, `move_unit`, `propose_risers`) in command context, one undo group. Does nothing when typed. |

Phase C2 rule worth knowing: `apply_rooms` with `review: true` answers `review_open` at once, the queue is free, and the end
(`committed` / `cancelled` / `abandoned`) is read with `cad_result(review_id)`.

## Status

Stretch and the duct/pipe/wire/room commands are implemented; most need in-CAD acceptance testing (nothing is hand-tested since
`HVACPIPESIZE` except `HVACSTRETCH` on ZWCAD; `docs/MANUAL_TESTS.md`). Heat load is area-based with a PLACEHOLDER table; no envelope
model; no common MEP quantity schema yet; AI error detection is rule-based only. Rooms (tầng 0) are geometry only (open-plan spaces merge:
use `HVAC-ROOM-SPLIT`; openings over 1800 mm and single-line walls leak). Automated tests (02/12 after R3): 131 Python tests, 100,665 C# core
checks, headless writer/bridge/scripted suites on AutoCAD 2023 and ZWCAD 2026 (51 AutoCAD scripted scenarios, 420 checks; about 1,170 ZWCAD checks, bridge_watersize and the duct suite on the modified template fail there, not caused by R3); jigs, real-mouse previews,
osnap and dialogs have no automated tests: test them manually. Counts and history: `docs/TESTING.md`.

## Next steps

1. `HVACSTRETCH`: harden only from reported findings (typed second point, property limits, parameters not along local X/Y).
2. Manual tests (`docs/MANUAL_TESTS.md`): the user runs them later in one batch; do not ask for a manual test after each step.
3. AI Phase 2 steps 1-7 are done. Sizing and review plan (`docs/SIZING_REVIEW_PLAN.md`): P0, C1-C3, D1, D2 done (D2 01/12: `propose_load_units`, the loads and units review through the bridge, `review_open` /
   `cad_result` as `propose_rooms`; see its section 10); A1 done 01/12 (AutoCAD-free cores `FluidMathCore.cs`, `FlowTreeCore.cs`, `DuctSizingCore.cs`, checked in
   `tests/DuctCoreTests/DuctSizingTests.cs`; no command change); A2 done 01/12 (`HVACDUCTLINE` calculate-from-airflow mode, scenario `ductline_sized`, T57-T58); B1 done 01/12 (AutoCAD-free `WaterSizingCore.cs`, checked in `tests/PipeCoreTests/WaterSizingTests.cs`); B2 done 01/12 (`HVACWATERSIZE`, scenario `watersize`, T59-T60), the milestone full run passed: phases A-D are all done; E done 01/12 (the sizing tables through the bridge: `propose_ductline size_mode=calculate` and `propose_water_sizes` open the A2 / B2 table in CAD for the user, who decides the sizes; read-only `HVACDUCTCHECK`; scenarios `bridge_ductline_sized`, `bridge_watersize`, `ductcheck`, replay run `sized`; T61-T63): the sizing and review plan is complete. The user's steel pipe wall table (DN15-DN600) replaced Schedule 40 in `WaterPipeTable` (01/12).
   `HVACMEPRISER` (duct / water / drain risers, `docs/MEP_RISER_PLAN.md`): R1 done 02/12 (AutoCAD-free `MepRiserCore.cs`, checked in `tests/PipeCoreTests/MepRiserTests.cs`; no command yet); R2-R4 next.
   Unit families plan (`docs/UNIT_FAMILIES_PLAN.md`): U1 done 02/12 (core only: `UnitCatalog.AllFamilies`, `LocalOutdoor.Pair`, `RoomProfiles`, per-room `LoadUnitsRow.Family`; dialogs still offer the cassette); U2 done 02/12 (38 sample assemblies, `unit_profiles.json`; AutoCAD-free `UnitAssemblyCore.cs`: pick, transform, flex length, checks); U4a done 02/12 (the samples are read from the template at run time, cached by path + write time, no extractor / JSON; golden table + entity fixture in `tests/UnitCoreTests`); U3-U5 done 02/12 (plan section 6); U6 done 02/12 (`HVACQTO` / `export_boq` count the families, outdoor units, assembly parts and flexible ducts; scenarios `qto_units`, `bridge_qto_drafts`; T73-T74; open options in the plan; the ZWCAD half of the milestone run waits for machine `Admin`): the unit families plan is complete.
4. Define a common MEP object/quantity schema before expanding takeoff. Replace the placeholder W/m² values when the user sends
   their table. Establish labelled drawing-error examples before adding AI prediction.

## `HVACSTRETCH` design decisions

Do not reverse these without discussing it with the user. The two restore tags named
below (`hvacstretch-before-selection`, `hvacstretch-before-s1`) were made on machine
`Admin` and are neither in this clone nor on `origin` as of 2026-11-29.

- Use native AutoCAD `STRETCH` for ordinary entities instead of reimplementing
  grip behavior. This preserves AutoCAD's Crossing selection and entity-specific
  stretch semantics.
- Select objects once with `Editor.GetSelection`, so crossing/window by dragging,
  polygons, repeated selections, single picks and Shift-removal behave as in native
  STRETCH. Read back each object's selection area (crossing/window rectangle or
  polygon, from `CrossingOrWindowSelectedObject.GetPickPoints`) and replay the
  user's selection into native STRETCH: each area (`_C`, `_W`, `_CP`, `_WP`), then
  `_R` with `(handent ...)` for objects the areas would select but the user
  removed, then picked objects as `(handent ...)`. Users do not select ordinary
  entities twice. The previous single-Crossing-rectangle behaviour is tagged
  `hvacstretch-before-selection`.
- Do not use `Editor.Command` with a pre-supplied second point when preview is
  required. It completes STRETCH synchronously, leaving no rubber-band phase.
  `SendStringToExecute` stops after the base point so STRETCH owns the
  second-point prompt.
- Use `Editor.PointMonitor` for temporary dynamic-block preview. Save original
  property values and insertion points, restore them when STRETCH ends or
  cancels, then commit the final property change after a successful STRETCH.
- Choose the dynamic stretch axis by projecting the drag vector onto the block's
  local X and Y axes. Take bounds from the visible entities of the reference's
  current block record (its anonymous representation), measured in block
  coordinates and projected through `BlockTransform`
  (`DynamicBlockHelpers.TryGetDisplayedProjectionRange`). Do not use
  `BlockReference.GeometricExtents`: it includes the 41 invisible fixed 3000-long
  polylines in the `REC_`/`Round D` duct blocks, and is a world-aligned box that is
  too wide for rotated references. It is only the fallback when nothing visible can
  be measured. The previous behaviour is tagged `hvacstretch-before-s1`.
- Detect which end is crossed by projecting the rectangle of the area that selected
  the block (a polygon's bounding rectangle) and block extents onto the chosen axis.
  A block selected by a pick counts as fully crossed and is moved whole. After
  changing the distance property, align the unselected end back to its original
  projection to keep it fixed.
- Scope is limited to X/Y-aligned linear parameters.
  `DynamicBlockReferenceProperty` does not expose parameter direction, so
  arbitrary directions need per-block mapping or a more capable API strategy.

## Plan before major changes

Before a major change, present a concise plan and wait for the user's approval.
Do not edit files for that change until it is approved. Major changes include:

- Adding a feature or command.
- Adding a C# (`.cs`) source file.
- Changing the execution order or control flow of commands in a C# source file.
- A broad change affecting multiple modules or established workflows.

The plan should cover intended behavior, files or components likely to change,
and how the result will be checked. If the scope changes materially, present a
revised plan and get approval again. Small fixes and documentation-only edits do
not need approval unless they are part of a major change.

## Commands

Run from the repository root in PowerShell (`main.py` also accepts `--features` and `--feedback-template` for JSONL exports):

```powershell
# Python tests: all, one, the AI bridge side (fake CAD on a pipe; also the C# --fake-server once BridgeCoreTests is built)
venv\Scripts\python.exe -m unittest discover -s tests -v
venv\Scripts\python.exe -m unittest tests.test_pipeline.PipelineTests.test_cli_generates_outputs -v
venv\Scripts\python.exe -m unittest tests.test_bridge -v

# CLI: validate a drawing (--input, --report, --overlay required); add-in and AutoCAD discovery; tầng 0
venv\Scripts\python.exe main.py --input test.dxf --report out/report.json --overlay out/annotated.dxf --config config.json
venv\Scripts\python.exe main.py --cad-status
venv\Scripts\python.exe arch_extract.py --input plan.dxf --out-dir out\arch [--config c.json]
venv\Scripts\python.exe arch_rooms.py --request C:\tmp\rooms\request.json

# Build the add-in (first installed of AutoCAD 2023, 2021, 2024, see cad_addin\AcadDir.props; AcadDir picks another install)
dotnet build cad_addin\HvacAiCadAddin.csproj --no-restore -p:Configuration=Debug -p:Platform=x64
dotnet build cad_addin\HvacAiCadAddin.csproj -p:Configuration=Debug -p:Platform=x64 "-p:AcadDir=C:\Program Files\Autodesk\AutoCAD 2024"

# AutoCAD-free C# core tests (build output in %TEMP%): one project each, or all with a summary table (exit 0 = all pass)
dotnet run --project tests\<Name>\<Name>.csproj -c Debug   # RoomsCoreTests LoadCoreTests UnitCoreTests RouteCoreTests OduRiserCoreTests NormCoreTests HvacQtoCoreTests PipeCoreTests DuctCoreTests BridgeCoreTests
powershell -File tests\run-core-tests.ps1 [-Only Duct,Norm]
# HVACQTO core test modes (the runner has no per-test filter; every check runs under en-US, vi-VN, tr-TR)
dotnet run --project tests\HvacQtoCoreTests\HvacQtoCoreTests.csproj -c Debug -- --emit <dir>    # sample workbooks
dotnet run --project tests\HvacQtoCoreTests\HvacQtoCoreTests.csproj -c Debug -- --probe         # inputs the spec leaves open
# Fake bridge for Python contract tests (prints "READY <pipe path>"; stops after N s, on stdin EOF or "quit")
dotnet run --project tests\BridgeCoreTests\BridgeCoreTests.csproj -c Debug -- --fake-server [--pipe NAME] [--session-dir DIR] [--log-dir DIR] [--seconds N] [--paused]

# Headless accoreconsole suites on copies (exit 0 = all pass)
powershell -File tests\DuctAcadTests\run-tests.ps1 [-TimeoutSec 600] [-NoBuild]
powershell -File tests\NormCoreTests\Acad\run-tests.ps1 [-AcadDir "C:\Program Files\Autodesk\AutoCAD 2021"] [-RealDwg <dwg>]
# AI bridge: HVACAIBRIDGE _Replay then _Serve with a real pipe client (the baseline of the ZWCAD bridge suite)
powershell -File tests\BridgeCoreTests\Acad\run-replay.ps1 -AcadDir "C:\Program Files\Autodesk\AutoCAD 2023" [-NoBuild] [-NoPipe]
# AI bridge MVP end to end like Copilot (MCP stdio client -> mcp_server.py -> bridge) on COPIES of the tender drawings (nothing is written into the folder or the repo)
powershell -File tests\BridgeCoreTests\Acad\run-e2e-real.ps1 -Drawings <tender drawing folder> [-NormDrawing 'M-1-07*'] [-DuctDrawing 'M-4-12*'] [-NoBuild] [-Run norm_yes,norm_no,boq_cancel,duct]
# Room review window runtime checks on AutoCAD (headless, no window) and scripted end-to-end tests (32+ scenarios; on machine PC pass -Acc with the 2021 accoreconsole)
powershell -File tests\ReviewSpike\run-acad-spike.ps1 [-NoBuild]
powershell -File tests\Scripted\run-acad-scripted.ps1 [-Scenario name,name] [-TimeoutSec 60] [-ZwDump <zw dump folder>] [-StrictKnown]

# ZWCAD 2026: build (D:\ZWCAD default; -p:ZwDir=... picks another), suites (each in its own ZWCAD.exe; the runner builds the add-in into %TEMP%\HvacAiZwTests\build\addin), autoload key
dotnet build cad_addin\HvacAiCadAddin.Zw.csproj -p:Configuration=Debug -p:Platform=x64
powershell -File tests\Zw\run-zw-tests.ps1 [-Suite smoke|writers|scripted|bridge|palette|all] [-Scenario name,name] [-ZwDir D:\ZWCAD] [-TimeoutSec 300] [-NoBuild] [-AddinDll <built add-in dll>] [-StrictKnown]
powershell -File cad_addin\register-zwcad.ps1 [-Dll <path>] [-Unregister]
```

To inspect a DWG, convert a copy in a scratch folder to DXF with AutoCAD's core console (a separate headless process; it never
touches a running `acad.exe`). Run it from PowerShell, because Git Bash may rewrite arguments that start with `/`:

```powershell
& "C:\Program Files\Autodesk\AutoCAD 2023\accoreconsole.exe" /i C:\scratch\in.dwg /s C:\scratch\dxfout.scr
```

`dxfout.scr`, one response per line: `_.DXFOUT`, `"C:\scratch\in.dxf"`, `16`, `_.QUIT`, `_Y`.

### Running add-in code headless

Non-interactive add-in code (block import, `Distance3`, curve splitting, layer
import) can be tested in `accoreconsole` on a copy of a drawing. Jigs,
`PointMonitor`, transient graphics, osnap and typed input cannot; test those by
hand in AutoCAD.

- The test DLL may reference only `acdbmgd.dll` and `accoremgd.dll`, never
  `acmgd.dll`.
- Always pass `/isolate <userid> <folder>`. SECURELOAD and TRUSTEDPATHS are stored
  in the registry and shared with the user's AutoCAD, and `/isolate` redirects
  those writes. Even then, set `SECURELOAD 0` before `NETLOAD` and `SECURELOAD 1`
  before `_.QUIT`; otherwise the 0 persists in the isolated profile and the user's
  startup LISP loads.
- Wrap every `[CommandMethod]` body in try/catch. An unhandled exception kills
  `accoreconsole` and truncates the log.
- Stdout is UTF-16, so write results to your own log file.

```powershell
& "C:\Program Files\Autodesk\AutoCAD 2023\accoreconsole.exe" /isolate hvactest "C:\scratch\iso" /i C:\scratch\copy.dwg /s C:\scratch\run.scr /l en-US
```

## AutoCAD API facts verified on the template

Each of these was checked in `accoreconsole` on a copy of `CAD/MEP_DWT_3.dwg`.

- **Block names.** In a live database, the template's dynamic definitions have
  their real names, so `bt["REC_600x300"]` works and `DynamicBlockTableRecord.Name`
  is `REC_600x300`. Only DXF readers see `*U544`; they need the
  `AcDbDynamicBlockTrueName` xdata.
- **Duct blocks.** Every `REC_*`/`Round D*` block has one parameter, `Distance3`,
  along local +X from the base point (the duct start on the centreline).
  - The visible outline is one closed LWPOLYLINE, W wide (±W/2), where W is the
    first number in the name.
  - The block also holds 41 invisible polylines fixed at 3000 long, so do not use
    `GeometricExtents`.
  - 61 template inserts are mirrored (X scale -1).
- **Setting dynamic properties.** Call `AppendEntity`, then
  `AddNewlyCreatedDBObject`, then set the dynamic property. A property set
  before `AppendEntity` is silently ignored.
- **New duct sizes.**
  - Clone the master into a `new Database(true, true)` with `WblockCloneObjects`.
  - Rename it there; AutoCAD rewrites the TrueName xdata itself.
  - Move the visible outline's vertices with `SetPointAt`, keeping the vertex
    count and order.
  - Clone it back with `DuplicateRecordCloning.Ignore`.

  The copy stays dynamic and independent after save and reopen. Use
  `TemplateSource` (`cad_addin/src/TemplateImport.cs`) to import blocks and layers.
  Imported layers bring their custom linetypes and text styles with them.
- **Side databases.** Call `entity.SetDatabaseDefaults(db)` before setting
  properties on an entity meant for a side database. Setting `Layer` by name
  resolves against the working database and later fails with `eWrongDatabase`.
- **`GetSplitCurves`.**
  - The pieces keep layer, colour, linetype, xdata, elevation, widths and bulges.
  - The pieces are not in the database; append them yourself.
  - Sort the parameters first, or the pieces overlap.
  - `GetParameterAtPoint` throws unless the point is within about 1e-10 of the
    curve, so call `GetClosestPointTo` first.
- **`IntersectWith` is not usable for connectivity.**
  - Its gap tolerance grows with coordinate size: 1e-4 at the origin, 0.03 at the
    template's 4e6.
  - It returns no point for collinear touching or overlapping segments.
  - The point it returns lies on only one of the two curves.

  Use endpoint-distance checks with an explicit tolerance instead.
- **Undo.** One command is one undo group, however many transactions it commits.

## ZWCAD 2026 (rules an agent must obey; facts and results: `docs/TESTING.md`)

The same add-in builds and runs on ZWCAD 2026 (`D:\ZWCAD`). There is no headless ZWCAD. Tests: `docs/TESTING.md` also has the scripted-test
rules (`HVACAI_TEST=1` test mode, `.scr` script rules, expectations, `known-failures.json`).

- **Same sources, other namespaces.** `ZwMap.targets` swaps `Autodesk.AutoCAD.*` for `ZwSoft.ZwCAD.*` into `obj\Zw\gen\`. Keep `src/`
  AutoCAD-first; `#if ZWCAD` only for a proven difference. Do not branch on `ACADVER`.
- **Test method.** `tests\Zw\run-zw-tests.ps1` starts its own `ZWCAD.exe` per suite (never the user's), builds the add-in into a temp
  OutDir (a running ZWCAD locks `bin\Zw`), and NETLOADs copies. Stop only your own pids.
- **Autoload key.** `register-zwcad.ps1` writes the HKCU key; on machine `Admin` LOADER must be
  `C:\Users\Admin\AI_CAD\cad_addin\bin\Zw\Debug\net48\HvacAiCadAddin.dll`. Unregister it before `run-zw-tests.ps1` (else the add-in loads
  twice and the smoke check fails) and always register it again afterwards.
- **Crashed box.** After a Stop-Process the next ZWCAD start shows "ZWCAD Crashed in your last running" and stalls a script; the runner
  answers "No" in its own instance. `-Suite all` runs `norm` last for this reason.
- **Missing SHX Files.** Opening the template as a document shows a modal dialog; read such drawings into a side `Database`.
- **Xdata after AppendEntity** in a side database (else `eRegappIdNotFound`).
- **`SendStringToExecute` line break.** In a script ZWCAD drops the first line break of a string sent while a command runs; the four
  `stretch_*` scenarios are KNOWN failures on ZWCAD. The bridge is not affected (it sends when `CMDACTIVE` is 0). ZWCAD also adds an empty
  `ACAD` xdata record to MTEXT (KNOWN), and `Utils.IsCommandDefined` answers False even for `LINE`.

## Known pitfalls (short; full text in `docs/TESTING.md`)

- **DWG input is rejected** by `parser.load_dxf` and ezdxf: convert a copy to DXF first (see Commands).
- **`requirements.txt` is UTF-16 LE with a BOM**: keep the encoding when editing it.
- **Two Debug output folders.** Build with `-p:Platform=x64` (output `cad_addin\bin\x64\Debug\net48\`, which `start.scr` and the
  AutoCAD autoload key load); a build without it goes to `bin\Debug\net48\`. `main.py --cad-status` lists the builds.
- **AutoCAD layer names cannot contain `/`**: copper layers look like `EIA_1 RP 15.9-9.5 (14)`; `HVACQTO` accepts `RP a-b`.
- **A loaded add-in cannot be replaced**: restart AutoCAD before loading a rebuilt DLL.
- **`out/` is tracked**: running the CLI overwrites its sample reports, so check `git status` and do not stage them by accident.
- **The repo lives at `C:\Users\Admin\AI_CAD`** (user decision 29/11). Three files hold that absolute path: `.mcp.json` (the
  `hvac-cad` server), `cad_addin\start.scr` and `cad_addin\start_zw.scr`; a clone elsewhere must edit them and recreate `venv`.
- **Windows consoles are cp1252**: Python that prints Vietnamese must call `sys.stdout.reconfigure(encoding="utf-8")`; `python -I`
  ignores `PYTHONIOENCODING`.
- **TCVN3 versus Unicode**: a string is decoded as TCVN3 only when it holds a code outside Latin-1 (or its font is `.Vn*`); see `tcvn3.looks_tcvn3`.

## Coding style

- Python: 4-space indentation, `snake_case` functions and variables, `PascalCase`
  classes, type annotations where practical, small modules, and `pathlib.Path`
  for file paths. No formatter or linter is configured.
- C#: stay within C# 7.3 and .NET Framework 4.8. Keep AutoCAD API calls in
  `cad_addin/src/`, and keep Autodesk references at `Private=False` so their DLLs
  are not copied to the output.

## Testing

- Add focused `unittest` methods named `test_<behavior>` under `tests/`.
- Cover both rule behavior and end-to-end CLI output when changing pipeline logic.
- Tests create temporary data in `.tmp_test_runs/`. Do not commit it.
- Run the full discovery command before submitting changes.
- C# changes: build the add-in, then give the user manual AutoCAD test steps.
  A successful build does not prove a command works.

## Commits and pull requests

- Use concise, imperative subjects such as `Add elbow overlap rule`, and keep
  commits scoped.
- PRs should explain the validation behavior changed, list test commands run,
  link the relevant issue when applicable, and include before/after report or
  overlay samples for CAD-analysis changes.
- Do not commit local CAD installs, `venv/`, or generated `out/` files unless
  intentionally updating a fixture.
