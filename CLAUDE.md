# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

Detail lives in `docs/COMMANDS.md` (every command's full behaviour, module notes, `HVACSTRETCH` decisions) and
`docs/TESTING.md` (test projects, scripted-test rules, ZWCAD facts and results, template API facts, full pitfalls); keep this file
lean. `docs/COMMAND_SPECS.md` is the old long `AGENTS.md` (detailed specs written as the commands were built, to 01/12): where it
differs, trust this file and verify against the source. `AGENTS.md` is now a short pointer here for Codex.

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
  only at the milestones a plan names (user decision 02/12: no AutoCAD-vs-ZWCAD `-ZwDump` compare any more). Rerun only the failing suite after a fix.
- Each phase updates docs in two places only: the progress section of its plan (for example `docs/MEP_RISER_PLAN.md` section 5,
  `docs/UNIT_FAMILIES_PLAN.md` section 6) and one line in this file (plus `docs/MANUAL_TESTS.md` when there are new manual checks). Detail goes to
  `docs/COMMANDS.md` / `docs/TESTING.md`, not here.

## Repository layout

Python pipeline (repo root): `main.py` (CLI), `parser.py`, `geometry.py`, `rules.py`, `models.py`, `reporting.py`, `config.json`.
Tầng 0 (no AI; ezdxf + shapely): `tcvn3.py`, `arch_extract.py`, `unit_profiles.json` (room-type defaults of the unit assemblies; the sample assemblies themselves are read from the template at run time by `UnitAssemblyCore.cs` / `UnitSampleReader`), `arch_rooms.py` (`HVACROOMS` back end). `heat_load.py` +
`heat_load_table.json` (`HVACLOAD` back end; W/m² values are PLACEHOLDERS). `mep_normalize.py` (back end of `mep_map` and `HVACNORM`).
`mcp_server.py` + `aitools/` (MCP server, mcp 2.x `MCPServer`, stdio, never print to stdout; 29 tools: Phase 1 DXF tools,
`cad_*` / `propose_*` / `move_unit` / `export_boq` / `review_read` / `review_edit` (AI edits an open review window, plan P1 04/12) over the named-pipe bridge (17 add-in tools), Python-only `get_unit_profiles` / `set_unit_profile`; privacy modes in `aitools_config.json`; failures raised as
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
- `cad_config/`: copies of the user's command aliases (`acad.pgp` for AutoCAD 2023 with a header listing the changed aliases,
  `ZWCAD.pgp` merged for ZWCAD 2026); not used by the code.
- `hosts/`: `setup-ai-hosts.ps1 [-Target] [-Claude] [-Codex] [-WriteCodexConfig]` builds the AI host folder (default `C:\Users\Admin\HVAC_AI_HOST`, outside the repo: Vietnamese brief generated from `mcp_server.py`, read-only permissions, `/hvac`) for Claude Code and OpenAI Codex; plan `docs/AI_HOSTS_PLAN.md`; test `tests/test_ai_hosts.py`.
- `docs/`: `SESSION_HANDOFF.md` (past sessions, user decisions, setup on a new machine; read when resuming), `AI_MCP_PLAN.md`
  (4-phase AI plan), `PHASE2_PLAN.md` (named-pipe bridge; steps 1-7 done), `SIZING_REVIEW_PLAN.md` (duct/pipe sizing and the
  review windows, complete), `MEP_RISER_PLAN.md` (`HVACMEPRISER`, complete), `UNIT_FAMILIES_PLAN.md` (10 indoor-unit families and
  their assemblies, complete; open options in section 6), `AI_HOSTS_PLAN.md` (`hosts/`), `AI_BRIDGE_GUIDE.md` (Vietnamese user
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

- **Segments are mutated by `build_graph`.** `Segment.start`/`end` are rewritten to
  the snapped cluster centres, while `original_start`/`original_end` keep the
  pre-snap rounded values. Rules run after that, so they see snapped coordinates, and
  `detect_near_miss_connections` compares against the originals.
- **Rules:** a new rule is a `detect_*` function returning `ValidationError`s plus one
  `errors.extend(...)` line in `run_all_rules` (`rules.py`). `error_id` is `<TYPE>:<suffix>`.
- Input scope, snapping, config and report details: `docs/COMMANDS.md` ("Python pipeline details").

## AutoCAD commands

One sentence each; full behaviour, files, test status and manual tests per command: `docs/COMMANDS.md` (its table and
"Additions not yet folded into the table above"; read when working on X).
The add-in registers these commands in `cad_addin/src/`:

| Command | What it does |
| --- | --- |
| `HVACSTRETCH` | Mixed native/dynamic stretch from one selection; the main current feature (decisions below). |
| `HVACQTO` | Selection to a SpreadsheetML quotation workbook with formulas and a contingency factor, including risers and unit-family parts. |
| `HVACDUCTLINE` | Draws another office's single-line duct network as `REC_`/`Round D` blocks and fittings, sized from tags, one size or airflow. |
| `HVACWATERSIZE` | Sizes a drawn single-line chilled / condenser / hot water network and moves the pipes onto `EIA_1 <type> DN<n>` layers. |
| `HVACDUCTCHECK` | Read-only check of drawn duct blocks (airflow, velocity, Pa/m, limit warnings); writes nothing. |
| `HVACMEPRISER` | Duct / water / drain risers through a shaft as `REC-UP` / `c-sec` blocks per floor with xdata `HVACAI_MEPRISER` (`docs/MEP_RISER_PLAN.md`). |
| `HVACNORM` | Normalises pipes and single-line ducts of another office's drawing (layers, size tags). |
| `HVACCOUNT` | Totals `Line`/`Polyline` lengths on layers starting with `!` and containing `x`. |
| `HVACSUMTEXT` | Adds up the numbers of the selected TEXT / MTEXT per unit (also inside duct labels), lists the skipped ones and writes the total at a picked point in the look of the first text (manual T151-T152). |
| `HVACSHEETRENAME` | Batch rename of the sheet titles, numbers or layout names of a sheet set open in the Sheet Set Manager (pattern with `{n}` or find / replace; `.dst` backed up; AutoCAD only, ZWCAD 2026 says not supported; `docs/SHEET_RENAME_PLAN.md`, manual T153-T155). |
| `HVACCOPYTOLAYOUTS` | Copies the paper space objects of one layout to other layouts of the drawing after erasing everything but the viewports there (dialog with counts and confirmation, pickfirst-only option, one U; nothing is erased when there is nothing to copy), then moves the kept viewports so that the sheets coincide (frame block or plot window) and copies the page setup (`docs/COPY_LAYOUTS_PLAN.md`, manual T156-T162). |
| `HVACDUCT` | Draws duct runs as dynamic blocks with generated elbows/transitions/taps (polylines tagged `HVACAI_FITTING`). |
| `HVACDUCTALIGN` | Revit-style Align of duct edges; joins coaxial ducts, taps at right-angle faces. |
| `HVACPIPESIZE` | Finds a pipe run from a picked line and moves it to a type/size layer by cutting curves. |
| `HVACREFRIG` | Cleans a rough refrigerant network, inserts refnets, sizes pipes by the Daikin VRV IV tables. |
| `HVACDRAIN` | Straightens a condensate network toward a drain point, 45 degree joints, sizes by indoor-unit kW. |
| `HVACPOWERWIRE` | Redraws a rough tree as the indoor-unit series power wire with hooks. |
| `HVACCTRLWIRE` | Control wires from a thermostat to many units, parallel offsets from one template route. |
| `HVACROOMS` | Rooms from a selected floor plan and ticked wall layers (separate python.exe); default is the review window. |
| `HVACLOAD` | Area x W/m² x safety factor per room (PLACEHOLDER table); writes `HVACAI_LOAD` xdata and a CSV. |
| `HVACPLACEUNITS` | Chooses indoor units of 10 families per room from the load and places them (ducted units with template assemblies, `HVACAI_UNITPART`). |
| `HVACFLEXDUCT` | Flexible ducts as the template's zigzag (`FlexDuctCore`): start + many bend points with a live preview, or `[Line]` follows a drawn line and erases it; `HVACQTO` counts the centre line (scenarios pass on both CADs 10/12; manual T82, T125). |
| `HVACROUTEDRAFT` | Rough orthogonal trees from units to a target or shaft (unit port offsets are ASSUMPTIONS unless picked); every mode leaves a port straight along its direction for 500 mm (dialog) and goes round the unit (10/12; manual T126); mode "line" joins the units to a trunk the user picks (erased on Yes) or draws (10/12; manual T127). |
| `HVACPLACEODU` | Places the VRV outdoor unit for selected indoor units (6-60 HP, above 24 HP as the template's 2-3 module blocks with one label), or one plan-view outdoor unit per local indoor unit. |
| `HVACRISER` | Multi-floor refrigerant riser: cumulative index, sizes, refnets, markers and schedule. |
| `HVACREVIEW` | Room review window (drafts on `HVAC-ROOM-DRAFT`, palette is only a view; Commit/Cancel). |
| `HVACLOADUNITS` | Loads and indoor units in one review window (drafts `HVACAI_LOADDRAFT` / `HVACAI_UNITDRAFT`; Commit equals `HVACLOAD` + `HVACPLACEUNITS`). |
| `HVACAIBRIDGE` | `[Start/Stop/Status/Autostart]` the named-pipe AI bridge `\\.\pipe\HvacAiCad-<pid>` (current user only). |
| `HVACAIRUN` | Hidden: runs a bridge command tool in command context, one undo group; does nothing when typed. |

Phase C2 rule worth knowing: `apply_rooms` with `review: true` answers `review_open` at once, the queue is free, and the end
(`committed` / `cancelled` / `abandoned`) is read with `cad_result(review_id)`.

## Status

Stretch and the duct/pipe/wire/room commands are implemented; most need in-CAD acceptance testing (nothing is hand-tested since
`HVACPIPESIZE` except `HVACSTRETCH` on ZWCAD; `docs/MANUAL_TESTS.md`). Heat load is area-based with a PLACEHOLDER table; no envelope
model; no common MEP quantity schema yet; AI error detection is rule-based only. Rooms (tầng 0) are geometry only (open-plan spaces merge:
use `HVAC-ROOM-SPLIT`; openings over 1800 mm and single-line walls leak). Automated tests (Python, C# cores, headless suites on
both CADs) all passed at the last milestone; jigs, real-mouse previews, osnap and dialogs have no automated tests: test them
manually. Counts and history: `docs/TESTING.md` ("Latest counts").

## Next steps

1. `HVACSTRETCH`: harden only from reported findings (typed second point, property limits, parameters not along local X/Y).
2. Manual tests (`docs/MANUAL_TESTS.md`): the user runs them later in one batch; do not ask for a manual test after each step.
3. Done plans (history in each plan's progress section and `docs/SESSION_HANDOFF.md`); standing rules: the sizing tables open in CAD and the user,
   never the AI, decides sizes; the user's steel pipe wall table DN15-DN600 is in `WaterPipeTable`.
   - `docs/PHASE2_PLAN.md` (AI bridge): steps 1-7 done.
   - `docs/SIZING_REVIEW_PLAN.md` (sizing and review windows): complete.
   - `docs/MEP_RISER_PLAN.md` (`HVACMEPRISER`): R1-R4 done.
   - `docs/AI_EDIT_FLEX_PLAN.md` (AI edits, flex ducts): P1-P4 done (old P4 dropped by the user); left: P5 = the one full two-CAD run on machine Admin; scenarios `loadunits_reach`, `loadunits_keep_diffusers`, `bridge_review_hand_*` not run; manual T84-T89.
   - `docs/UNIT_FAMILIES_PLAN.md` (unit families): U1-U6 done, milestone run passed; 12/12 a 10th family `FCU-CES` (VRV ceiling-suspended, scenario `units_ceiling_vrv` passes on both CADs); left: manual T68-T73, T81, T140.
   - `docs/UNIT_SPACING_PLAN.md` (unit spacing): S0-S7 done; left: S8 scenarios + S9 two-CAD run on machine Admin; manual T92-T98.
   - `docs/REVIEW_REOPEN_PLAN.md` (`HVACREVIEW` reopen): V1-V5 done; left: scenarios `review_reopen`, `review_reopen_cancel`, `bridge_rooms_reopen`, `bridge_rooms_reopen_cancel`, `bridge_rooms_reopen_refused` not run; manual T99-T101.
   - `docs/ROOM_ORDER_PLAN.md` (room order, floor ids): O0-O5 done; left: regenerate scripted expectations with `R<n>` / `U<n>` ids on machine Admin; manual T107-T112.
   - `docs/UNIT_FACING_PLAN.md` (unit row facing): F0-F4 done; left: run scenarios `units_ducted_rows_face`, `units_ducted_rows_back`, `units_cassette_rows_back`, `loadunits_set_facing` on machine Admin (`routedraft` / `bridge_routes` expectations regenerated 10/12); manual T103-T105.
   - `docs/DUCTLINE_FIX_PLAN.md` (`HVACDUCTLINE` inline diffusers, reducer clear of the tap, optional flex at every diffuser end): L1-L8 done 07/12, its scenarios pass on both CADs 10/12; left: manual T115-T117.
   - `docs/DUCTLINE_OFFSET_PLAN.md` (`HVACDUCTLINE` offset opposite branches, size-only labels, continuing an existing duct on its centre line): N1-N4 done 10/12, scenarios pass on both CADs; left: manual T128-T130.
   - `docs/DUCTLINE_SHOE_PLAN.md` (round branches on shoe taps, duct sides in 100 mm steps, slightly offset lines on one centre line): S1-S3 done 11/12, scenarios pass on both CADs; left: manual T132-T134.
   - `docs/DUCTLINE_VCD_PLAN.md` (VCD at every branch of `HVACDUCTLINE`, flat far end of flexible ducts there and in `HVACFLEXDUCT`): F1-F3 done 11/12, scenarios pass on both CADs; 16/12 both edges of a flat flexible duct stand exactly on the ends of its line (scenarios pass on both CADs); left: manual T135-T137, T150.
   - `docs/DUCTLINE_ROUND_PLAN.md` (`HVACDUCTLINE` round last duct before flexible ducts, one block per straight of one size): done 14/12 (the round last duct is sized like the flexible duct, End role), scenarios pass on both CADs (new `ductline_round_last`); 16/12 the WHOLE branch after it leaves the main is round (bends included) and the labels are on the layer of the ducts (new `ductline_round_branch`, passes on both CADs); left: manual T142-T143, T148-T149.
   - `docs/SIZING_TABLE_EDIT_PLAN.md` (round ducts on one 100-1250 mm series in 50 mm steps; Shift / Ctrl multi-row edit in the `HVACDUCTLINE`, `HVACWATERSIZE` and `HVACMEPRISER` tables): done 14/12, core tests and scenarios pass on both CADs (`ductline_round_last` now D300); left: manual T144-T147.
   - `docs/DUCTLINE_PERF_PLAN.md` (`HVACDUCTLINE` very slow when the selection holds flexible ducts already drawn: skip them, grid lookup in `BuildNetwork`): measured and prototyped 15/12, NOT started, the user wants it later; do not fix without a go-ahead.
   - `docs/ZW_COMMIT_AUDIT_PLAN.md` (transactions left without `Commit`: on ZWCAD a later dialog undoes the command's result; `HVACROUTEDRAFT` trunk pick fixed 12/12): audit recorded 12/12, NOT started, the user wants it later.
   - `docs/TEST_REPAIR_PLAN.md` (Norm in-CAD test projects do not build since 07/12; `loadunits_reconnect` about 5 mm off; 14/12 `mepriser_drain` D90 instead of D48): recorded 11/12 and 14/12, NOT started, the user wants it later; do not fix without a go-ahead.
   - `docs/UNIT_BACKGAP_PLAN.md` (back-to-back row gap `gap_back_mm`, hideable HVACLOADUNITS columns, total unit kW): B1-B5 done; left: run scenarios `units_ducted_rows_back_gap`, `units_ducted_rows_face_gap`, `units_cassette_rows_back_gap`, `loadunits_set_gap_back` on machine Admin (host brief regenerated 10/12); manual T118-T124.
   - `docs/POWER_CROSS_PLAN.md` (power wire: T end of two facing units, facing units up to `cross_tolerance_mm` 300 apart meet at one cross in every draft mode): W1-W3 done 14/12; merged with Admin's 13/12 work on 14/12 (FCU-CES manual test renumbered T140); left: scenarios + regenerate `routedraft` / `bridge_routes` expectations (Corridor power trees changed) and ZWCAD build on machine Admin; manual T138-T139.
   - `docs/POWER_BENT_PLAN.md` (power wire hook along a bent branch, `BentHookPoints`): B1-B3 done 14/12 (B4 dropped; scenarios `powerwire`, `powerwire_bent` pass on both CADs); left: manual T141.
   - `docs/SHEET_RENAME_PLAN.md` (`HVACSHEETRENAME`, batch rename of sheet set sheets): S0-S2 done 25/12 on AutoCAD (COM server declared by hand in `SheetSetCom.cs`, works in accoreconsole; ZWCAD 2026 has no usable sheet set server, the command says so); core and headless tests pass; left: manual T153-T155 (SSM palette refresh not checked automatically).
   - `docs/COPY_LAYOUTS_PLAN.md` (`HVACCOPYTOLAYOUTS`): done 25/12; 26/12 the user's report "erases but does not copy" = the farther layouts have their sheet at other coordinates: kept viewports are now aligned by frame block / plot window and the page setup is copied (section 6); 21 `copylayouts*` scenarios (four with the title block as an xref) pass on both CADs (ZWCAD: 6 KNOWN; its U does not restore the plot transparency option); left: manual T156-T162.
   - `docs/PIPE_ODU_PLAN.md` (`HVACREFRIG` / `HVACDRAIN` size the pipes of outdoor units; one 22.4 / 28 kW indoor unit drains by D34): P1-P3 done 29/12, scenarios `refrig_odu_*`, `drain_odu` pass on AutoCAD, the ZWCAD build compiles; left: the ZWCAD scenario run, pipe tables of local outdoor units from the user, manual T163-T167.
4. Define a common MEP object/quantity schema before expanding takeoff. Replace the placeholder W/m² values when the user sends
   their table. Establish labelled drawing-error examples before adding AI prediction.

## `HVACSTRETCH` design decisions

Read "`HVACSTRETCH` design decisions" in `docs/COMMANDS.md` before touching `HvacStretch.cs`, and do not reverse any of them
without discussing it with the user (native `STRETCH` for ordinary entities, one `GetSelection` replayed into it,
`SendStringToExecute` stopping after the base point, `PointMonitor` preview, axis and bounds from the visible block entities, never
`GeometricExtents`).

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
powershell -ExecutionPolicy Bypass -Command "& .\tests\run-core-tests.ps1 -Only Duct,Norm"   # -Only keys: Pipe Duct Qto Rooms Load Unit Route OduRiser Norm Bridge (Qto, not HvacQto)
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

Read "AutoCAD API facts verified on the template" in `docs/TESTING.md` before writing code that inserts or clones template blocks,
sets dynamic properties, writes to side databases or cuts curves. The traps: set a dynamic property only after `AppendEntity` +
`AddNewlyCreatedDBObject`; `SetDatabaseDefaults(db)` before setting properties for a side database; sort `GetSplitCurves`
parameters and append the pieces yourself; never use `IntersectWith` for connectivity (use endpoint distances with a tolerance).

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
- **"The AI does not see the drawing / the rooms"**: after a CAD crash or restart the bridge is off unless `HVACAIBRIDGE`
  Autostart is set; files of dead sessions stay in `%LOCALAPPDATA%\HvacAiCad\bridge\sessions` (`cad_sessions` lists only live
  ones). The AI tools need a pickfirst selection made before asking (the typed commands prompt for one). Check
  `bridge\log\<date>.jsonl` first: no line means the request never reached CAD.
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
- Run the suites related to the change; full runs only at the milestones a plan names (see Usage and test policy).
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
