# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

It is based on `AGENTS.md`, with details corrected against the code. Where the two differ, trust this file and
verify against the source.

## Product

Foundation for an MEP design-assistance toolkit, focused first on HVAC:

- AutoCAD drafting-assistance commands for MEP/HVAC layouts.
- Quantity takeoff from CAD drawings.
- Area-based HVAC heat-load calculation.
- Drawing validation and AI-assisted detection of likely design/drafting
  mistakes.

## Repository layout

- Repository root: Python DXF-validation pipeline.
  - `main.py`: CLI entry point.
  - `parser.py`, `geometry.py`, `rules.py`, `models.py`, `reporting.py`:
    loading, analysis, rule checks, data models, and exports.
  - `config.json`: default thresholds.
  - `tcvn3.py`, `arch_extract.py`, `arch_rooms.py`: "tầng 0" architecture reading
    (no AI; ezdxf + shapely). `tcvn3.py` decodes legacy TCVN3 Vietnamese text.
    `arch_extract.py` is the fully automatic prototype (views, titles, rooms by
    morphological closing, crossed-out sheets, X-marked shafts); it also holds the
    helpers the others import. `arch_rooms.py` is the `HVACROOMS` back end: one
    user-chosen region and user-ticked wall layers, rooms by polygonize.
  - `tests/test_pipeline.py`, `tests/test_arch_extract.py`, `tests/test_arch_rooms.py`:
    `unittest` suites.
  - `tests/HvacQtoCoreTests/`: C# console tests for `HVACQTO` core logic. Keep this
    outside `cad_addin/`, whose SDK glob would compile it into the add-in.
  - `tests/PipeCoreTests/`: C# console tests for the AutoCAD-free pipe core
    (`HVACPIPESIZE` run finding, `HVACREFRIG` cleaning, pipe tree and sizing, and `HVACDRAIN` tree, joints and sizing). Same rule: outside `cad_addin/`.
  - `tests/DuctCoreTests/`: C# console tests for `DuctGeometryCore.cs` (fitting
    rules, routing, hit tests, align, sizes, settings). Same rule.
  - `tests/DuctAcadTests/`: headless `accoreconsole` tests for `HVACDUCT` and
    `HVACDUCTALIGN` on copies of the template, run by `run-tests.ps1`. It links the
    duct sources from `cad_addin/src/` and references only `acdbmgd`/`accoremgd`.
    `tests/PipeAcadTests` is planned but not written.
  - `tests/NormCoreTests/`: C# console tests for the `HVACNORM` core (`norm_fixture.json`
    is a real `mep_normalize.py` result of the Python test fixture; regenerate it when the
    contract changes). `tests/NormCoreTests/Acad/run-tests.ps1` runs the whole pipeline
    headless (blank drawing, snapshot, Python, planner, template layer import, writer,
    takeoff) and `HVACDUCTLINE` on a blank drawing; `-RealDwg <dwg>` runs `HVACNORM` on a
    copy of a real drawing, `-RealDwg <dwg> -Duct` then also draws every duct network.
    `HVACDUCTLINE` core tests are in `tests/DuctCoreTests/DuctLineTests.cs`. Same rule:
    outside `cad_addin/`.
  - `tests/RoomsCoreTests/`, `tests/LoadCoreTests/`, `tests/UnitCoreTests/`,
    `tests/RouteCoreTests/`, `tests/OduRiserCoreTests/`: C# console tests for the
    AutoCAD-free cores of `HVACROOMS` (and, in the same project, `ReviewCore.cs` of the review window: `ReviewTests.cs`, and its phase C3
    parts: `ReviewC3Tests.cs`), `HVACLOAD` (and, in `LoadCoreTests`, `LoadCore.Classify` against `classify_vectors.json` and the model of `HVACLOADUNITS`:
    `LoadUnitsTests.cs`, linking `LoadUnitsCore.cs` and `UnitPlacementCore.cs`), `HVACPLACEUNITS`,
    `HVACROUTEDRAFT`, `HVACPLACEODU` and `HVACRISER`. They link
    `tests/PipeCoreTests/Check.cs`. Same rule. `tests/UnitCoreTests/Acad/` (no run
    script yet) and `tests/OduRiserCoreTests/Acad/run-tests.ps1 -WorkDwg <copy>` are
    headless accoreconsole tests of the writers.
  - `tests/BridgeCoreTests/`: C# console tests for the AutoCAD-free AI bridge core of Phase 2
    step 2 (`docs/PHASE2_PLAN.md`): `cad_addin/src/BridgeCore.cs` (NDJSON protocol v1, messages,
    framing, `BridgeQueue`, `BridgeHub`, request log, session file) and `cad_addin/src/BridgePipeServer.cs`
    (named pipe `\\.\pipe\HvacAiCad-<pid>`, current-user ACL, two connections). Includes ACL checks
    and real pipe round trips inside the process. `--fake-server` runs a bridge with fake tools
    (`echo`, `slow`, `fail`, `needs_selection`) for contract tests of the Python client. Also covers
    the AutoCAD-free parts of step 3 (`ReadToolTests.cs`: result JSON writer, read-tool table and
    args, `cad_result`, checks before a request runs, replay loop, privacy of the read results). Links
    `tests/PipeCoreTests/Check.cs`. Same rule: outside `cad_addin/`. Step 4 (`ProposalArgsTests.cs`): the args
    of `apply_norm` / `propose_ductline` / `export_boq` (refused with `bad_args` before they are queued), the
    suggested workbook name, snapshot folder ids, `snapshot.json`, the test-mode bridge home; `--fake-server`
    also serves the real `cad_result`. `tests/BridgeCoreTests/Acad/run-replay.ps1` runs four accoreconsole
    sessions on a copy of the template: `HVACAIBRIDGE _Replay` with `requests_empty/selected.jsonl` (answer no),
    `requests_duct/boq.jsonl` (answer yes; the pick is the next script line), `requests_cancel.jsonl`
    (`HVACAI_TEST_ANSWER=cancel`), then `_Serve` with a real pipe client (`bridge_acad_check.py client --tools`:
    standard library, then the real `aitools/cad_tools.py` functions, `propose_norm` included).
    `tests/BridgeCoreTests/Acad/run-e2e-real.ps1 -Drawings <folder>` (+ `bridge_e2e_real.py`) is the end-to-end stand-in
    for the manual MVP test: `mcp_server.py` over stdio with the `mcp` client calls the real MCP tools while accoreconsole
    serves the bridge (`_Serve`, one per selection) on COPIES of the tender drawings M-1-07~10 and M-4-12~14 (never in
    the repo): sessions (1 and 2), `nothing_selected`, `needs_map`, `mep_map` save, `propose_norm` yes/no, U once, `busy`,
    `export_boq` saved/cancelled, `propose_ductline` with a slow (LISP-delayed) pick -> `pending` -> `cad_result`, logs.
    Step 6 (30/11): `Step6ArgsTests.cs` (args of `apply_rooms` / `apply_loads` / `propose_units` / `propose_routes`,
    the table, the snapshot box); `run-replay.ps1` adds `requests_units/routes.jsonl` and, through the pipe, `propose_rooms`
    / `propose_loads` / `propose_units`; `run-e2e-real.ps1` adds the run `rooms_chain` on a copy of
    `CAD\P-KT_dieu chinh_2.11.dwg` (floor 9; rooms -> loads -> units -> routes -> U).
    Phase C2 (30/11, `docs/SIZING_REVIEW_PLAN.md`): `Step6ArgsTests.cs` (`review` of `apply_rooms`, `test_review`) and
    `ReadToolTests.cs` (`review_open` / `committed` / `cancelled` / `abandoned` in `cad_result`, the queue freed while a review is
    open, the first end wins, the request log event `review_end`, eviction); `--fake-server` has the fake tools `review` (answers
    `review_open` through `SucceedReview`) and `end_review`; `run-replay.ps1` has a 5th run (`servereview`, no test answer,
    `bridge_acad_check.py client --review`: the review through the real tool functions, `test_review` = the user's Commit /
    Cancel / E) and the shared `BridgeScripts.ps1` gives the ZWCAD `bridge` suite the same run; `run-e2e-real.ps1 -Run rooms_chain`
    now runs the review (`prepare --arch-only` when only that run is asked, so it needs no tender drawing).
  - `tests/Zw/`: tests that run inside ZWCAD 2026 (no headless ZWCAD exists, so a separate
    `ZWCAD.exe` instance per suite). `run-zw-tests.ps1` builds and runs them. `ZwSmokeTests`
    is native ZWCAD code (load check, `HVACZWSMOKE`, the drawing providers and
    `HVACZWFINISH`); `ZwDuctTests`, `ZwUnitTests`, `ZwOduRiserTests` and `ZwNormTests` link the
    SAME test files and `cad_addin\src` files as the accoreconsole projects above (same item
    lists; keep them in step) through the namespace mapping, so no test code is forked.
    Phase 2 step 7 (30/11): the `bridge` suite of `run-zw-tests.ps1` is the ZWCAD twin of
    `tests/BridgeCoreTests/Acad/run-replay.ps1` (see "ZWCAD 2026"); both runners take their objects,
    selections and run bodies from `tests/BridgeCoreTests/Acad/BridgeScripts.ps1` and judge with the same
    `bridge_acad_check.py` (`--cad ZWCAD`, live clients `live --variant units|boq|review`). `ZwSmokeTests` also has
    `HVACZWMAKEBLANK` (the blank bridge drawing) and `HVACZWQUITWHEN` (quits an idle instance).
    `tests/run-core-tests.ps1` runs every AutoCAD-free C# core test project and summarises.
  - `tests/Scripted/`: scripted end-to-end tests of the interactive COMMANDS (see "Scripted
    end-to-end tests"). `ScriptedTests/` is the test DLL (scenario builder, JSON dump, test
    commands; its ZWCAD twin is `tests/Zw/ZwScriptedTests/`, same file list), `scenarios/<name>.scr`
    the prompt input of each scenario, `expected/<name>.json` the reviewed assertions,
    `compare.py` the comparer, `known-failures.json` the failures that are understood,
    `run-acad-scripted.ps1` the AutoCAD runner (accoreconsole); the ZWCAD runner is
    `tests/Zw/run-zw-tests.ps1 -Suite scripted`. `bridge_ductline` / `bridge_qto` run the AI-bridge tools
    through `HVACAIBRIDGE _Replay` (`scenarios/<name>.requests.jsonl`) on the drawings of `ductline` / `qto`,
    and must dump identically (`"same_as"` in the expectations; `"reply_checks"` check the replies). Step 6:
    `rooms`, `load`, `units`, `routedraft` (the commands; HVACROOMS/HVACLOAD find python.exe and their script through
    `HVACAI_TEST_SETTINGS`, written by `New-ScenarioSettings` in `ScriptedCommon.ps1`) and `bridge_rooms`, `bridge_loads`
    (`HVACAIBRIDGE _Serve` while `bridge_client.py`, started by `Start-ScenarioClient` from `scenarios/<name>.calls.json`,
    calls the real MCP tool functions), `bridge_units`, `bridge_routes` (`_Replay`), each `same_as` its command.
    Phase C1 (30/11): `rooms_review` (the review window, answered yes, `same_as rooms`), `rooms_review_edits` (the operations of
    `scenarios/rooms_review_edits.review.json`, then commit), `rooms_review_cancel`, `rooms_review_drafts` (Discard / Continue
    of drafts left in the drawing). Phase C3 (30/11): `rooms_review_walls` (a door between two rooms, a shaft named HKT without an
    X and one with an X: rename, `draw_split`, Recompute from walls, a room from a closed polyline, commit; no `add_boundary`, because
    accoreconsole has no BOUNDARY command). A scenario's own environment variables are in `scenarios/<name>.env` (KEY=VALUE, `%SCENARIOS%`
    = the scenarios folder; set by both runners for that instance only): `rooms.env` has `HVACAI_ROOMS_REVIEW=quick` (the quick Yes/No
    path), the review scenarios `HVACAI_TEST_ANSWER` or `HVACAI_TEST_REVIEW`.
    Phase D1 (01/12): `load_then_units` (`HVACLOAD` + `HVACPLACEUNITS` with their defaults, the baseline), `loadunits` (`HVACLOADUNITS`, answered yes, `same_as
    load_then_units`), `loadunits_edits` (`loadunits_edits.review.json`: safety factor, type, W/m2, a moved unit, pinned model and number, skip, commit), `loadunits_keep`
    (a moved unit stays when the number of units changes), `loadunits_cancel`, `loadunits_drafts` (Discard / Continue). `compare.py` `where` also takes `"xdata_without": [apps]`.
  - `tests/ReviewSpike/`: `run-acad-spike.ps1`, the accoreconsole half of the runtime checks of the room review window (phase P0 spike,
    carried over to the real session in phase C1 of `docs/SIZING_REVIEW_PLAN.md`): `HVACREVIEWTEST` with `HVACAI_REVIEW_HOST=none`
    (no window; the script runs the hidden `HVACREVIEWDO` and `U` between the calls: switch room/shaft, delete, rename, Commit, Cancel,
    U after each, `HVACREVIEW` reopening; phase C3: the review context, the shaft-without-X flag, the closed openings shown and hidden,
    a room from a polyline, `-BOUNDARY` refused headless (no BOUNDARY command in accoreconsole), Commit/U of the context; 51 checks on
    AutoCAD 2021 with `-Acc`). Its ZWCAD half is the `palette` suite of `tests/Zw/run-zw-tests.ps1`
    (real PaletteSet, then the modeless form fallback; 62/62 each before C3, 109/109 each on 01/12 with the C3 checks, a real `-BOUNDARY`
    included, and the D1 checks of the `HVACLOADUNITS` window). Phase D1 (01/12): `HVACREVIEWTEST` also builds two rooms and their draft units, opens the
    loads-and-units window and checks rows, summary, the light-up of a room AND its unit, pickfirst, zoom, a W/m2 edit run by the hidden command, `U` and Cancel
    (72 checks on AutoCAD 2023). No project of its own: it runs the production add-in.
  - `mcp_server.py` + `aitools/`: AI plan Phase 1, an MCP server (mcp 2.x:
    `MCPServer` from `mcp.server.mcpserver`, not v1 `FastMCP`; stdio, never print to
    stdout) with tools `list_drawings`, `convert_dwg` (accoreconsole on a copy,
    AUDIT + DXFOUT, cached in `%LOCALAPPDATA%\HvacAiCad\work`), `drawing_overview`,
    `layer_profile`, `render_region`, `find_rooms`, `cooling_load`, `mep_map`,
    `get_privacy_mode`; and (Phase 2 step 4, `aitools/cad_tools.py` over the pywin32 pipe
    client `aitools/bridge.py`, registered by `@cad_tool`) the tools on the drawing OPEN in CAD:
    `cad_sessions`, `cad_drawing_info`, `cad_selection`, `cad_tagged`, `cad_result` (read-only) and
    `propose_norm`, `propose_ductline`, `export_boq` (destructive: preview + Yes/No or the Save dialog
    in CAD). They need `HVACAIBRIDGE Start` in CAD; the client reads the session files in
    `%LOCALAPPDATA%\HvacAiCad\bridge\sessions` (or `HVACAI_BRIDGE_HOME`), skips dead pids, and with two
    sessions refuses until the AI passes `session` (never picks one). Refusals (`nothing_selected`,
    no session, busy, ...) are `CadToolError` -> `ToolError` with what to ask the user. A user who
    takes longer than `bridge_user_timeout_s` (config, default 240) gives `status: pending`;
    `cad_result(id)` reads the end (and, for a `propose_rooms` review, the states `review_open` / `committed` / `cancelled` /
    `abandoned`, see `HVACAIRUN`). `propose_norm` = `cad_selection(snapshot=true)`, then
    `mep_normalize.run_request` here on the snapshot folder (saved map `map_name`, or `layer_map` saved
    under `map_name`, or `status: needs_map` with the proposal), then the add-in tool `apply_norm`.
    Step 6 (30/11): `propose_rooms` (`review` true by default since C2: the add-in writes drafts, opens the review window and the
    call returns `status: review_open` + `review_id` at once, with `answer_meaning` telling the model to wait, not to call the
    next step and to read the end with `cad_result(review_id)`; `review: false` sends the old request and keeps Yes/No;
    snapshot -> `arch_rooms.run_request` here -> `apply_rooms`; without
    `wall_layers` it returns `status: needs_wall_layers` with the selection's layers and the dialog's suggestions,
    read from the snapshot's local `defaults.json`), `propose_loads` (the HVAC-ROOM outlines of the snapshot DXF ->
    `heat_load.calculate` here, `w_per_m2` / `type_overrides` for that call only -> `loads.json` with the drawing
    handles -> `apply_loads`; PLACEHOLDER table note), `propose_units` and `propose_routes` (add-in tools; route
    `target` = `pick` / `shaft` / `[x, y]`, port offsets are assumptions). 21 MCP tools in all.
    Each request is logged in `<work>\bridge.jsonl`. Privacy modes `normal` / `redact` / `numbers_only`; the
    mode in `aitools_config.json` (git-ignored; see `aitools_config.example.json`)
    is a minimum that a call may only tighten. Failures must be raised as
    `ToolError` or the model only sees a generic error. Every tool is registered by
    `@tool()` with `ToolAnnotations` read-only / not destructive / closed world
    (`idempotent=False` for `render_region`, `find_rooms`, `mep_map`: each call writes a
    new output file). Tools that take a drawing accept `ctx: Context | None = None`
    (hidden from the schema) and report progress 0-100 through `_progress(ctx)`
    (conversion stages and accoreconsole ticks every 5 s, DXF load, analysis; a no-op
    without a progress token). Return types are TypedDicts in `aitools/schemas.py`
    (extra keys allowed) that become the outputSchema; the JSON text content is
    unchanged, `render_region` (image) stays unstructured. Prompt `hvac_assistant`
    (Vietnamese, optional `drawing`) walks through the flow and the rules.
    `find_accoreconsole()` reads `HKLM\SOFTWARE\Autodesk\AutoCAD\R<ver>\ACAD-*\AcadLocation`
    (read-only; year from `ProductName`, else `RELEASE_YEARS`), `acad_order` years first,
    then other installs newest first, `C:\Program Files\Autodesk\AutoCAD <year>` as the
    fallback; never HKCR `AutoCAD.Application.*` (stale). Host: VS Code + GitHub
    Copilot agent mode via `.vscode/mcp.json` (the user removed its `hvac-cad` entry on 30/11 on purpose, commit `97a8807`:
    the Claude Code server comes from `.mcp.json`; do not restore it or suggest restoring it). Tests: `tests/test_aitools.py`
    (includes real stdio client round trips, mocked `winreg`) and `tests/test_bridge.py` (a pywin32
    fake CAD in a thread, and the C# `--fake-server` when `BridgeCoreTests` is built).
  - `mep_normalize.py`: pipe and single-line duct normalisation for drawings from other
    offices (back end of the `mep_map` MCP tool, and of the planned `HVACNORM` command via
    `--request`). A map (layer -> system code: CHWS, COND, RP, WS, WW, SA, ...) says which
    layers are which system; sizes come from the layer name, or from the size labels
    (TEXT/MTEXT/MULTILEADER/LEADER, hand-drawn leader lines on note layers) assigned to the
    nearest piece and carried along runs (confidence layer/high/medium/low/none). Pieces are
    cut at tees and halfway between two different labels on one piece. User decisions of
    2026-11-23: no new layers; a system whose material is the BOQ material goes to its
    existing EIA_1 layer, any other material keeps its layer and gets a BOQ prefix (the
    label's system code, e.g. `WS`); colour/linetype/lineweight overrides are errors. Maps
    are saved in `%LOCALAPPDATA%\HvacAiCad\mep_maps\`, results in the work folder `mep\`.
  - `heat_load.py` + `heat_load_table.json`: the `HVACLOAD` back end. The W/m² values
    in the table are PLACEHOLDERS until the user sends their own table; all values,
    keywords and labels are read from the file.
- `CAD/`: representative CAD inputs. Explicitly named root fixtures such as
  `test.dxf` are also allowed.
  - `CAD/MEP_DWT_3.dwg`: the user's template drawing. It holds their duct blocks,
    refnet (branch joint) blocks, and pipe-size layers such as `EIA_1 CHWS DN40`,
    `EIA_1 Pipe condensated DN21`, and `EIA_1 RP 28.6-12.7 (33.6-44.8)`; the
    bracket appears to be a capacity range. Treat it as read-only, and convert a
    copy to DXF to inspect it (see Commands).
- `out/`: generated reports and annotated drawings.
- `cad_addin/`: managed C# AutoCAD add-in (AutoCAD 2023, .NET Framework 4.8,
  x64, C# 7.3). It is not an ObjectARX/C++ project.
  - `src/`: all AutoCAD API calls and CAD UI.
    - Phase 2 step 1 (29/11): the steps of `HVACNORM`, `HVACDUCTLINE` and `HVACQTO` that need no dialog or
      selection prompt are `internal static` classes beside each command (`NormOperation` in `HvacNorm.cs`,
      `DuctLineOperation` in `HvacDuctLine.cs`, `TakeoffReader`/`TakeoffRun` in `HvacQuantityTakeoff.cs`,
      `TakeoffSettingsStore` in `TakeoffSettingsForm.cs`); messages go through an `Action<string>` log. The
      commands call them unchanged in behaviour; the AI bridge (`BridgeHandlers.cs`) calls them too.
      `ProposalConfirm.cs` is the shared transient preview + `[Yes/No] <Yes>` question (`ConfirmAnswer`
      Yes/No/Esc).
    - Phase 2 step 6 (30/11): the same for `HVACROOMS` (`RoomsOperation` in `HvacRooms.cs`), `HVACLOAD`
      (`LoadOperation`), `HVACPLACEUNITS` (`UnitOperation`, with `DefaultPlans` = what the dialog accepts as it opens)
      and `HVACROUTEDRAFT` (`RouteDraftOperation`, with `PickTarget` / `NearestShaft`); their Yes/No now goes through
      `ProposalConfirm` (same prompt). Scripted dumps of the four commands were byte-identical before and after.
  - `python_bridge.py`: read-only add-in and AutoCAD discovery helper.
  - `start.scr`: `NETLOAD` script used when debugging.
  - `HvacAiCadAddin.Zw.csproj`, `ZwDir.props`, `ZwMap.targets`, `start_zw.scr`,
    `register-zwcad.ps1`: the same add-in built for ZWCAD 2026 (see the "ZWCAD" section).
    `src/` stays AutoCAD-first; the Zw project compiles namespace-swapped copies of it from
    `obj\Zw\gen\` into `bin\Zw\Debug\net48\`. The AutoCAD csproj excludes `obj\Zw` and `bin\Zw`.
- `docs/SESSION_HANDOFF.md`: summary of past Claude sessions, user decisions, work
  in progress, and setup on a new machine. Read it when resuming work.
- `docs/AI_MCP_PLAN.md`: the 4-phase plan for AI on top of the commands (MCP
  server, add-in bridge, AI-assisted recognition with a data flywheel, ducts and
  route ranking). Phase 1 is done (`mcp_server.py` + `aitools/`); its "Trạng thái"
  section lists the decisions made and those still open.
- `docs/PHASE2_PLAN.md`: the Phase 2 plan (named-pipe bridge to the open drawing;
  `HVACNORM`, `HVACDUCTLINE`, `HVACQTO` and the room chain as host tools). Approved 29/11 with
  the answers in its section 8; steps 1-5 (the MVP) and step 6 (rooms -> loads -> units -> routes, 30/11, before
  the user's MVP test, at the user's request) are done on machine PC (see "Tiến độ" in its section 7); step 7 (the
  ZWCAD build and `bridge` suite) is done (30/11, machine Admin). Only the user's manual tests remain.
- `docs/SIZING_REVIEW_PLAN.md`: approved 30/11 (phases P0, the palette spike, C1, the room review window, C2, the review through the AI bridge, and C3, closed openings /
  shaft-without-X flag / Recompute from walls / Add room, done 30/11, and D1, the `HVACLOADUNITS` window, 01/12; D2 next): duct and chilled-water pipe sizing (`HVACDUCTLINE` calculate mode, new `HVACWATERSIZE`) and the palette review of rooms (`HVACREVIEW`, since C1 the default of `HVACROOMS`), loads and units (`HVACLOADUNITS`); phases P0, C1-C3, D1-D2, A1-A2, B1-B2, E; progress in its section 10.
- `docs/AI_BRIDGE_GUIDE.md`: user guide (Vietnamese) for the Phase 2 MVP through Copilot: setup, flows with
  example prompts, logs, troubleshooting.
- `docs/MANUAL_TESTS.md`: the consolidated checklist (Vietnamese, T1-T51; T35-T39 the step 6 bridge tools, T40 step 6
  on ZWCAD, T41-T44 the room review window, T45-T47 the review through the bridge, T48 phase C3 on ZWCAD, T49-T51 phase C3) of every manual test still owed, from
  `HVACPIPESIZE` on, by priority (bridge MVP via Copilot, then `HVACNORM`/`HVACDUCTLINE`/`HVACQTO`, then the older
  commands, then ZWCAD on machine Admin), each with what is already automated.
- `.claude/agents/research.md`: read-only `research` subagent for AutoCAD .NET API,
  HVAC reference, and ezdxf questions. It treats this file as authoritative.

Reusable HVAC analysis belongs in the Python modules. The planned integration is
a JSON/file or local-HTTP contract, so do not embed Python or AI dependencies in
the AutoCAD process.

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

| Command | Source | Behavior |
| --- | --- | --- |
| `HVACSTRETCH` | `cad_addin/src/HvacStretch.cs` | Mixed native/dynamic stretch from one AutoCAD object selection (crossing/window, polygon, picks, Shift-removal). Main current feature. |
| `HVACQTO` | `cad_addin/src/HvacQuantityTakeoff.cs` (command, `TakeoffReader`, `TakeoffRun`), `HvacQuantityTakeoffCore.cs`, `TakeoffSettingsForm.cs` (with `TakeoffSettingsStore`), `SizeTagCore.cs` | Exports the pickfirst set, or a new `GetSelection`, to a SpreadsheetML `.xml` workbook laid out like the VRV quotation template, with formulas and a contingency factor cell. Also counts SPLINE/ARC lengths and reads the `HVACNORM` size tags: a tagged pipe whose layer names no size becomes "`<prefix> - <description>`" in the subgroup "Ống cấp thoát nước và ống khác" (PPR PN10/PN20 for DHW, HDPE PE100 PN10, uPVC Class 2, inox SUS, steel, copper; proposed wording); a tagged single-line duct counts as a duct size. Shaft risers also offer PPR, HDPE and uPVC waste. |
| `HVACDUCTLINE` | `cad_addin/src/HvacDuctLine.cs` (command, `DuctLineOperation`), `DuctLineCore.cs`, `DuctLineWriter.cs`, `DuctLineForm.cs`, `ProposalConfirm.cs` | Draws a single-line duct network (centrelines of another office) as `REC_`/`Round D` blocks and fittings. Select the lines of one system, pick the fan / AHU end. `DuctLinePlanner`: bend arcs become corners, hop arcs (collinear legs) and splines become chords; ends within the weld tolerance (default 100 mm) join and an end on a segment splits it (tee), only within one group (tagged system, else layer); tree from the root (loops and unconnected parts reported); a run goes straight through tees, turns at single-child nodes, follows the larger side at a bullhead; a square branch starts with a tap on the incoming duct's side wall (lead-in toward the root), an angled one starts free. Each run is solved with the `HVACDUCT` `RouteSolver` (HVACDUCT fitting settings); runs too short for their fittings are previewed red and left as lines. Sizes from `HVACNORM` tags (untagged: dialog size), layer by system (SA → `EIA_1 SUPPLY AIR`, RA, OA, EA, TA, KE, SE, PA, MA; else the dialog layer, imported from the template). Single lines erased or kept with their size tag removed (no double count in `HVACQTO`). Headless-verified: copies of M-4-12~14 (48 networks, 89/89 runs) and M-4-10~11 (258/296 runs). Dialog, pick and preview need in-AutoCAD testing. |
| `HVACNORM` | `cad_addin/src/HvacNorm.cs` (command, `NormOperation`), `ProposalConfirm.cs`, `NormCore.cs`, `NormExchange.cs`, `NormWriter.cs`, `NormForm.cs`, `SizeTagCore.cs`; back end `mep_normalize.py` | Normalises the pipes and single-line ducts of another office's drawing. Selection → DXF snapshot (with a snapshot-handle → drawing-object map) → `mep_normalize.py` with the saved project map (`%LOCALAPPDATA%\HvacAiCad\mep_maps\`, shared with the `mep_map` MCP tool) or a proposal → dialog (system per layer, map name, lowest confidence applied, fixes) → rerun if the map changed → preview (green moved, cyan tagged, red erased, magenta override reset, grey no size, yellow circle gap) → Yes, one undo group: duplicates erased, overrides reset to ByLayer, curves cut at size changes (`GetSplitCurves`), BOQ-material pipes moved to existing EIA_1 layers (imported from the template, never invented), others tagged with xdata `HVACAI_PIPE` / `HVACAI_DUCT` (see `SizeTagCore.cs`). Single-line ducts are only tagged, never moved (`HVACDUCTLINE` draws them). Writer verified headless on 2021/2024 and on copies of tender drawings; dialog and preview need in-AutoCAD testing. |
| `HVACCOUNT` | `cad_addin/src/TQO.cs` | Totals `Line` and `Polyline` lengths on layers that start with `!` and contain `x` (case-insensitive). |
| `HVACDUCT` | `cad_addin/src/HvacDuctDraw.cs`, `DuctRouteSession.cs`, `DuctDrawForm.cs`, `DuctBlockLibrary.cs`, `DuctGeometryCore.cs` | Draws duct runs as `REC_WxH`/`Round D` dynamic blocks on a template system layer (`Next point or [Size/Undo] <length>:` loop with `PointMonitor` preview). Continues from a duct end, branches with a tap from a side wall, and generates elbows, transitions and taps as polylines tagged `HVACAI_FITTING`, shortening `Distance3` by the takeups. Missing sizes are imported or cloned from the template. Fitting formulas (SMACNA-based) are in `AGENTS.md`. Partly tested in AutoCAD. |
| `HVACDUCTALIGN` | `cad_addin/src/HvacDuctAlign.cs`, `DuctAligner.cs` | Revit-style Align: pick a reference edge (nested in a duct or a plain curve), then a parallel duct edge, which is moved to be collinear (`Multiple` keeps the reference). Coaxial facing ducts are joined without asking (merged, resized, or with an eccentric transition); an end face at right angles to a side wall gets a tap. |
| `HVACPIPESIZE` | `cad_addin/src/HvacPipeSize.cs`, `PipeDrawingLibrary.cs`, `PipeSizeForm.cs` | Pick a LINE/LWPOLYLINE; finds the pipe run (corners pass, T nodes and layer changes stop it), highlights it, and moves it to the chosen type and size layer by cutting curves with `GetSplitCurves`. Needs in-AutoCAD acceptance testing. |
| `HVACREFRIG` | `cad_addin/src/HvacRefrig.cs`, `RefrigWriter.cs`, `RefrigSettingsForm.cs`, `NetworkTopologyCore.cs`, `RefrigSizingCore.cs`, `RefrigCapacityReader.cs`, `RefrigSizeWriter.cs`, `RefrigSizingUi.cs`, `SizingForm.cs` | Cleans a rough refrigerant LINE/LWPOLYLINE network (weld, orthogonalise, collapse jogs, merge collinear nodes; pipe ends never move), previews it, and inserts `Branch Connection (1)` refnets. With "Size pipes" on (default) it then sizes the pipes by the Daikin VRV IV tables: it reads each indoor unit's capacity (xdata of an earlier run, a block name with `x kW`, or an `HVAC-NAME OF EQUIPMENTS` label), shows `SizingForm`, and on Apply puts each segment on its `EIA_1 RP` layer, stores the capacity xdata and writes `%%C<gas>/<liquid>` labels (text height is a setting, default 150 mm). Cancel in the dialog writes nothing. Needs in-AutoCAD acceptance testing. |
| `HVACDRAIN` | `cad_addin/src/HvacDrain.cs`, `DrainWriter.cs`, `DrainSizingUi.cs`, `DrainSettingsForm.cs`, `DrainSettingsCore.cs`, `DrainNetworkCore.cs`, `DrainGeometryCore.cs`, `DrainSizingCore.cs`, `DrainPlanCore.cs` | Straightens a rough condensate LINE/LWPOLYLINE network with the HVACREFRIG cleaner (no refnets), builds the tree toward the picked drain point, cuts 90 degree bends and right-angle T joints with 45 degree pieces (300 mm slant, the branch lands downstream of the T), sizes each pipe from the indoor-unit kW (Daikin Si39: D27 for one unit, D34 to D110 by total kW and slope, never smaller toward the drain) in the shared `SizingForm`, and writes the pipes on their `EIA_1 Pipe condensated DN<n>` layers with `D<size>-<slope>%` labels. Needs in-AutoCAD acceptance testing. |
| `HVACPOWERWIRE` | `cad_addin/src/HvacPowerWire.cs`, `PowerWireCore.cs`, `PowerWireWriter.cs`, `PowerWireSettingsForm.cs` | Redraws a rough trunk-and-branch tree of LINEs/LWPOLYLINEs as the indoor-unit series power wire: cleans it with the HVACREFRIG cleaner (no refnets), builds the tree from the picked supply end, replaces each branch junction by a hook (drop to the unit, 45 degree slant of 300 mm, rise back to the trunk) in series order, ends the last unit with only its drop leg, keeps a plain drop (circled, warned) where a hook does not fit, and writes one polyline per wire on `EIA_5 SUPPLY WIRE` (or `EIA_5 SIGNAL WIRE`) with optional `2x1.5 MM2` cable text beside each rise leg. Needs in-AutoCAD acceptance testing. |
| `HVACCTRLWIRE` | `cad_addin/src/HvacCtrlWire.cs`, `ControlWireCore.cs`, `ControlWireWriter.cs`, `ControlWireSettingsForm.cs` | Draws control wires from a thermostat to many indoor units from one template LINE/LWPOLYLINE route: each other selected unit gets its own polyline on `EIA_5 CONTROL WIRE`, parallel to the template at k x 150 mm (the wire that leaves first is outermost, so none cross), starting at its own offset position at the thermostat end, then leaving perpendicular at the route point nearest the unit's terminal point (the template unit's terminal carried onto units of the same block, else the insertion point). Optional `2x0.75 MM2` cable text beside each exit leg. Straight segments only (arcs refused). Needs in-AutoCAD acceptance testing. |

| `HVACROOMS` | `cad_addin/src/HvacRooms.cs`, `RoomsCore.cs`, `RoomsExchange.cs`, `RoomsWriter.cs` (`WriteDrafts`, `CommitDrafts`), `RoomsSettingsForm.cs`; back end `arch_rooms.py` | Semi-automatic room finding. The user window/crossing-selects one floor plan and ticks the wall layers (walls, columns, glass, doors, facade; suggested by name, remembered). The selection is `WblockCloneObjects`-copied to a DXF snapshot in `%TEMP%\HvacAiCadAddin\rooms\<time>\` with `request.json`, and `arch_rooms.py` runs as a separate `python.exe` process (repo `venv` by default; never inside AutoCAD). Python nodes and polygonizes the wall curves after replacing door swing arcs by chords, bridging facing wall-end caps up to 1800 mm and snapping 50 mm gaps; faces narrower than 400 mm (wall cavities) or under 1 m² are dropped; small faces with an X of two diagonals, or a HKT/gen/shaft text, are shafts. Since phase C1 (30/11) the default is the review window (`HVACREVIEW`, next row): the rooms are written as drafts on `HVAC-ROOM-DRAFT` and Commit writes the same result as the old Yes (the dialog's "Quick" option, `RoomsSettings.Review`, keeps the Yes/No path: transient preview, then Yes). The result is closed LWPOLYLINEs on `HVAC-ROOM` (shafts colour 6) and MText "name / area m²" on `HVAC-ROOM-TEXT`, xdata `HVACAI_ROOM`, one undo group; a rerun erases earlier tagged rooms inside the area first. A run that finds drafts asks `[Continue review/Discard and find again]`. Lines on `HVAC-ROOM-SPLIT` always count as walls (to split open spaces). Since phase C3 (30/11) `rooms.json` also lists the closed openings (`bridges`, at most 500) and `x_mark` per room, and the drafts are written together with a review context (xrecord `HVACAI_ROOMREVIEW` in the named objects dictionary: wall layers, thresholds, bridges, each draft's handle/id/kind/name/shape key/X mark), used by the review window (next row). Pipeline verified headless in AutoCAD 2024 `accoreconsole`; dialog, preview and picking need in-AutoCAD testing. |

| `HVACLOAD` | `cad_addin/src/HvacLoad.cs`, `LoadCore.cs`, `LoadWriter.cs`, `LoadSettingsForm.cs`; back end `heat_load.py` + `heat_load_table.json` | Area-based cooling load (user decision: area × W/m² by room type × safety factor, no detailed method). Reads `HVAC-ROOM` polylines; Python classifies each room from its name (WC, storage, technical, stair, balcony, shaft are not cooled) and computes kW; a grid dialog lets the user change types and W/m² (optionally saved back to the table); Python recomputes with the overrides. Writes xdata `HVACAI_LOAD` [1000 type][1040 W/m²][1040 kW][1040 safety] on each room, adds/replaces a "x.x kW" line in the room label, and writes `<drawing>_HVACLOAD.csv`. One undo group. Not yet tested by hand (`docs/MANUAL_TESTS.md` T26). |
| `HVACPLACEUNITS` | `cad_addin/src/HvacPlaceUnits.cs`, `UnitPlacementCore.cs`, `UnitPlacementWriter.cs`, `UnitPlacementForm.cs` | Chooses Daikin VRV cassettes per room from `HVACAI_LOAD` (smallest index covering the load within a 3% tolerance; above the largest allowed, default 16 kW, splits into equal units, max 6) and places them inside the room (pole of inaccessibility for one, slabs along the long axis for several; 600 mm wall clearance, 300 mm between units; rotation = dominant wall direction). Template blocks `FCU-CAS-<kW> kW` (indices 25-140; no 2.2/8.0 kW in the template; body 950 square, base point mid top edge, body centre at (0,-475)) on `EIA_1 MECHANICAL EQUIPMENT`, imported via `TemplateSource` or drawn as a fallback. Tags `HVACAI_PLACED` [1000 room id][1071 index][1040 kW][1070 n][1070 of]; a rerun replaces units of the same rooms. Writer verified headless; dialog and preview not. |
| `HVACROUTEDRAFT` | `cad_addin/src/HvacRouteDraft.cs`, `RouteDraftCore.cs`, `RouteDraftWriter.cs`, `RouteDraftForm.cs` | Draws rough orthogonal trees from selected unit blocks to a picked target or the nearest `HVAC-ROOM` shaft (`[Shaft]`), on `HVAC-DRAFT-REFRIG`/`-DRAIN`/`-POWER` with xdata `HVACAI_DRAFT`, for the user to run `HVACREFRIG`/`HVACDRAIN`/`HVACPOWERWIRE` on. Leaves end at the unit's refrigerant / drain port: insertion + R(rot)·S(scale, mirroring)·offset per block-name pattern. The template cassettes show no ports, so the `FCU-CAS`/`IU-CAS` defaults (refrigerant (475,-300), drain (475,-650), leaving +X) are ASSUMPTIONS to check; the power wire and unknown blocks use the insertion point. Default mode "corridor" when rooms exist: Dijkstra on a cost grid (200 mm, coarsened to 120000 cells; corridor/shaft 1, room 5, outside 3, wall crossing 2, bend 2; corridors = `HVACAI_LOAD` type lobby or names hành lang/sảnh/corridor/lobby/hall), grown from a ≥1500 mm target stub, no 4-way joints, branch starts kept ~2 m apart for refnets. Units in one room often chain inside the room. Older modes (best of trunk-and-branches and rectilinear Prim) remain and are the fallback without rooms. Outputs pass `RefrigCleaner`/`NetworkTopologyBuilder` in tests (about 120 ms for 30 units). |
| `HVACPLACEODU` | `cad_addin/src/HvacPlaceOdu.cs`, `OduCore.cs`, `OduWriter.cs`, `OduForm.cs` | Selects the indoor units of one VRV system (capacity from `HVACAI_PLACED`, a `n kW` block name or the `HVAC-NAME OF EQUIPMENTS` attribute), sums the Daikin indices and picks the outdoor HP with the existing `VrvTables` rules (smallest HP covering the total, ratio 50-130%). Above 54 HP (index 1350) it prints a balanced split proposal instead of splitting. Template blocks `ODU-6 HP`…`ODU-24 HP` (even HP only; nearest used with a warning; base point mid top edge) on `EIA_1 MECHANICAL EQUIPMENT`, with a label on `EIA_1 MECHANICAL EQUIPMENT ANNOTATIONS`. User picks the point (`Rotate90`); xdata `HVACAI_ODU` [1070 HP][1071 ODU index][1071 indoor index][1040 ratio %][1070 units]; `Replace` swaps an existing ODU. |
| `HVACAIBRIDGE` | `cad_addin/src/HvacAiBridge.cs`, `BridgeCore.cs`, `BridgePipeServer.cs`, `BridgeHandlers.cs` | AI bridge (Phase 2 steps 3-4, `docs/PHASE2_PLAN.md`; the MCP side is `aitools/cad_tools.py`). `[Start/Stop/Status/Autostart]`: Start opens `\\.\pipe\HvacAiCad-<pid>` (current user only) and writes `%LOCALAPPDATA%\HvacAiCad\bridge\sessions\<pid>.json`; Stop closes it and removes the file (also on quit). Autostart (remembered in `%APPDATA%\HvacAiCadAddin\HVACAIBRIDGE.settings`, default off) starts it when the add-in loads (`HvacAiExtension`). Dispatcher on `Application.Idle` plus a 250 ms main-thread timer: takes a request only when CMDACTIVE is 0 and the editor is quiescent; refuses with `no_document` / `document_changed` (`expect_drawing`) / `nothing_selected` (pickfirst only: `SelectImplied`, else the copy kept from `ImpliedSelectionChanged`; never `GetSelection`). Read tools `cad_drawing_info`, `cad_selection` (`snapshot=true`: DXF + `handles.json` in `%LOCALAPPDATA%\HvacAiCad\work\bridge\<id>\`) and `cad_tagged` (rooms/loads/units/odu/risers/drafts/norm_tags) run under `LockDocument` with no undo step; `cad_result` is answered on the pipe thread. Every request is a line in `bridge\log\<date>.jsonl`. `numbers_only` drops free text (drawing, block, room/floor names); layer names stay. `HVACAI_BRIDGE_HOME` replaces `%LOCALAPPDATA%\HvacAiCad` (tests); in test mode without it the home is `<HVACAI_TEST_WORK>\bridge-home`. Command tools (step 4): `apply_norm`, `propose_ductline`, `export_boq` (see `HVACAIRUN`); `cad_selection(snapshot=true)` also writes `snapshot.json` (drawing, pid). Test mode only: hidden `_Replay <requests.jsonl> <responses.jsonl>` and `_Serve <s>` run requests inside the command, plus the tools `test_confirm` and `test_review` (ends the open room review as the user would: action commit / cancel press the window's buttons, erase erases the drafts). Phase C2: a request can leave a REVIEW open (`apply_rooms` with `review`); the hub then has `SucceedReview` (the request is done, the queue free, review state `review_open`) and `EndReview` (late end `committed` / `cancelled` / `abandoned`, first end wins, kept by `BridgeQueue.SetReview`, at most 16, written to the request log as an event `review_end` of the same id), and `cad_result` of that id answers `state` = the review state (`final` = the result it returned, `review` = the data of the end). Headless-verified in AutoCAD 2021 accoreconsole (also end to end through the stdio MCP server on copies of real drawings, `run-e2e-real.ps1`); the Idle path in a real AutoCAD needs manual testing (`docs/MANUAL_TESTS.md` part 1). User guide: `docs/AI_BRIDGE_GUIDE.md`. |
| `HVACAIRUN` | `cad_addin/src/HvacAiBridge.cs` | Hidden (`NoHistory`, `UsePickSet`): the bridge sends `_.HVACAIRUN ` with `SendStringToExecute` to run a command tool (prompts, preview, Yes/No, one undo group) in command context; it re-checks the drawing and the pickfirst set. A request whose HVACAIRUN does not start within 5 s ends with `failed`. Typed by hand it does nothing. It runs the proposals of `BridgeHandlers.cs` (step 4): `apply_norm` (the MCP tool `propose_norm` sends it after running `mep_normalize.py` on a `cad_selection` snapshot; refuses a snapshot of another drawing or CAD session via `snapshot.json`), `propose_ductline` (asks "Pick the start of the network (the fan / AHU end)", then preview + Yes/No) and `export_boq` (aggregates first, then the CAD Save dialog every time; Cancel = answer `cancelled`). Step 6 (30/11): `apply_rooms` (after `propose_rooms` ran `arch_rooms.py` in the MCP server on a snapshot: preview + Yes/No, `RoomsWriter`, earlier rooms inside the snapshot's bbox replaced), `apply_loads` (after `propose_loads` ran heat_load: rooms by drawing handle, table on the command line + Yes/No, `LoadWriter` + CSV as HVACLOAD), `propose_units` (selected room outlines with a load; the dialog's default choice) and `propose_routes` (selected unit blocks; target `pick` asks `Pick the riser or outdoor-unit connection point or [Shaft]`, `shaft` = the nearest shaft, or a point). Settings = the command's remembered values (test mode: defaults) with the AI's fields over them, never saved; no dialog is shown. One undo group each. Phase C2 (30/11): `apply_rooms` with `review: true` (the Python tool `propose_rooms` sends it by default; absent or false = the Yes/No above) does not ask Yes/No: it refuses when drafts of an earlier review are still on `HVAC-ROOM-DRAFT` (`failed`, "A room review is still open ... Commit or Cancel"), writes the drafts (`RoomsOperation.WriteDrafts`, this command's undo group), opens the review window (`OpenReviewWindow`; a window that cannot open is reported as `window_error`, the drafts stay for `HVACREVIEW`), registers `ReviewApp.Watch` for the request id and answers AT ONCE `answer: review_open` with `review_id` (= the request id), `drafts`, `flagged_rows`, `window` (palette / form / none), the room rows and a message; the queue is free while the user reviews. The end is recorded when it happens: Commit that wrote rooms = `committed` {written {rooms, replaced_earlier, layer, label_layer}, left_as_drafts, undo}; Cancel = `cancelled` {drafts_erased}; the drafts gone (`E` / `U` / every row deleted, seen by the window's timer or by the dispatcher's `PollReview`), the drawing closed, or `HVACROOMS` Discard = `abandoned` {reason}. Closing the window with [x] is not an end. Test mode: `HVACAI_TEST_ANSWER=yes/no/esc` (the review driver then commits / cancels right after the request answered), and `cancel` for the Save dialog; `test_confirm`, `test_review`. |
| `HVACRISER` | `cad_addin/src/HvacRiser.cs`, `RiserCore.cs`, `RiserWriter.cs` | Multi-floor refrigerant riser: per floor (farthest from the ODU first) the user selects that floor's units, picks its riser point (or `[Shaft]`) and names it; then picks the ODU or types its HP. Cumulative index per riser segment, sizes from `VrvTables.BetweenRefnets` capped by the main pipe (`MainByHp`, up-size asked when the estimated 90 m equivalent length is reached; floor height 3600 mm assumed, settable), refnets `FirstKit`/`LaterKit`. Writes circle + MText markers on `HVAC-RISER` at each floor and a schedule Table, xdata `HVACAI_RISER`; rerun with the same riser name replaces. Each floor's horizontal network is then run through HVACREFRIG with its root at that floor's riser point. |
| `HVACREVIEW` | `cad_addin/src/HvacReview.cs` (commands, `ReviewApp` window controller, `ReviewTestDriver`), `RoomsReview.cs` (`RoomsReviewSession`), `ReviewCore.cs`, `ReviewHost.cs`, `ReviewPalette.cs`, `RoomsWriter.cs`, `ReviewRuntimeTest.cs` | Room review window, phase C1 of `docs/SIZING_REVIEW_PLAN.md` (30/11). `HVACROOMS` writes its rooms as DRAFTS: closed LWPOLYLINEs on `HVAC-ROOM-DRAFT` (colour 3, not plotted; shafts colour 6) tagged `HVACAI_ROOMDRAFT` [id][kind][name][source auto/user][label x, y][DT label m2][text height][region]. The drawing is the state; a palette (PaletteSet docked right, or the modeless form with `HVACAI_REVIEW_HOST=form`) is only a view: rows `#`, name, type, m2, warnings (`ReviewThresholds`: name missing, area differs from the `DT.` label by more than 15 %, over 150 m2, under 2 m2, shaft over 6 m2, outline crossing itself, outline without area), a filter, a summary line. Pointing at or selecting a row lights the outline up (thick yellow transient + faint hatch, `ClearHighlight`), a selected row is also the pickfirst set (grips), a double-click zooms (`SetCurrentView`), transient labels "name  m2" show on the drafts. Buttons Rename (or F2), Room / shaft, Delete, Refresh, Commit, Cancel; each write is queued and run as the hidden command `HVACREVIEWDO` (`SendStringToExecute("_.HVACREVIEWDO ")` only when `CMDACTIVE` is 0, so one undo group; the write buttons are grey while a command runs). Outlines are edited with the CAD's own tools; a closed polyline drawn on the draft layer is a new row `U<n>`. Database events only mark the session dirty; a 250 ms timer reloads it when the CAD is idle (so `E`, `U` and grips are followed); the window follows `DocumentActivated`, hides on [x] (drafts stay) and when the last draft is gone. Commit (`CommitDrafts`, one transaction): drafts become rooms in place (layer `HVAC-ROOM`, colour ByLayer or 6, `HVACAI_ROOM` tag, area recomputed from the outline with arcs, rounded 0.01), labels added, earlier rooms inside the searched area erased as before; invalid outlines stay drafts. Cancel erases the drafts. `HVACREVIEW` reopens the window for the active drawing. Phase C3 (30/11): the openings Python closed are drawn as red dashes (transient LINEs, box "Show closed openings"); a shaft whose X mark is known to be absent is flagged "shaft without an X mark: check it"; "Recompute from walls" copies the objects of the searched area again (the draft tag's region, minus off/frozen layers and the command's own layers; `HVAC-ROOM-SPLIT` lines included) and reruns `arch_rooms.py` with the context's wall layers, keeping the rows the user added or changed (outline or kind; `ReviewMerge`) and replacing the others, except found rooms that lie on a kept row; a row only RENAMED (decision 30/11, plan Q18) takes the single found room that holds its inner point (`LabelPointOf`, at least 100 mm from every found outline) with its id and name, else it is kept and flagged "name not carried ..." (kept in the context); a found room that partly overlaps a kept row is added, and any two rows sharing more than 0.5 m2 and 2 % of the smaller are both flagged "overlaps room <id>" (`ReviewModel.FlagsOf`, Q19; scenario `rooms_review_carry`); "Add room..." asks `Pick a point inside the room to add or [Polyline] <done>`: a point runs the CAD's `-BOUNDARY` through `Editor.Command` (what it makes is erased, the outline holding the point becomes a user draft), `Polyline` copies a closed LWPOLYLINE of another layer. Commit of every draft and Cancel remove the context. accoreconsole has NO BOUNDARY command (`-BOUNDARY` ends at once), so the traced room is only checked in a real CAD (ZWCAD palette suite, not yet run; `docs/MANUAL_TESTS.md` T48, T51). Test ops `add_boundary`, `add_from_polyline`, `draw_split`, `recompute`. Verified on AutoCAD 2021 (machine PC): `ReviewC3Tests` 133 checks x 3 locales, scenario `rooms_review_walls` 20 checks, `HVACREVIEWTEST` 51 checks; ZWCAD not yet. The bridge `apply_rooms` with `review: true` (C2) writes the same drafts and opens this window (see `HVACAIRUN`); without it the Yes/No path is unchanged. `ReviewApp` has a one-shot `Watch` that is told how the review ends (`ReviewEnd`: Commit that wrote rooms, Cancel, the drafts gone, the drawing closed, `HVACROOMS` Discard). Test mode: `HVACAI_TEST_ANSWER` yes = commit at once, no/esc = cancel; `HVACAI_TEST_REVIEW` = a JSON file of operations (`rename`, `shaft`, `set_type`, `delete`, `add_polyline`, `move_vertex`, then `commit`/`cancel`) run inside `HVACROOMS`, through the real palette controls where the host has a window; `HVACAI_ROOMS_REVIEW=quick` selects the Yes/No path; `HVACREVIEWTEST` (test mode only) runs the runtime checks R1-R8 and the queued Commit / Cancel / U paths. Verified: `ReviewCore` 137 checks x 3 locales, scripted scenarios on both CADs (28 scenarios after C1; 192 checks on AutoCAD 2023, 184 on ZWCAD; dumps identical; 31 scenarios after C2: 429 checks on AutoCAD 2023 with the ZWCAD compare, 200 on ZWCAD), the runtime checks on ZWCAD (palette and form) and headless on AutoCAD 2023; the real mouse (hover, R2), grips, typing after a click (R9), PEDIT and a palette in a real AutoCAD window need manual testing (`docs/MANUAL_TESTS.md` T41-T44). |
| `HVACLOADUNITS` | `cad_addin/src/HvacLoadUnits.cs` (command), `LoadUnitsCore.cs` (AutoCAD-free: rows, edits, actions, warnings, tags, test script), `LoadUnitsReview.cs` (`LoadUnitsEnvironment`, `LoadUnitsSession`, `LoadUnitsOperation`, `LoadUnitsApp`, `LoadUnitsTestDriver`), `ReviewPalette.cs` (`LoadUnitsPalette`), `ReviewHost.cs`, `UnitPlacementWriter.cs`, `LoadCore.cs` (`Classify`, `RoomLoad`), `heat_load.py` (`w_per_m2_override`) | Loads and indoor units in one review window, phase D1 of `docs/SIZING_REVIEW_PLAN.md` (01/12; `HVACLOAD` and `HVACPLACEUNITS` are unchanged). Select `HVAC-ROOM` outlines (pickfirst, or `All` at the prompt); `heat_load.py` runs as in `HVACLOAD` (types by name, the PLACEHOLDER W/m2, safety factor of the remembered `HVACLOAD` settings); `UnitSelector.Choose` (what `HVACPLACEUNITS`'s dialog chooses as it opens) picks the model and `UnitPlacer` places the units as DRAFTS in one undo group: real `FCU-CAS-n kW` blocks on the unit layer tagged `HVACAI_UNITDRAFT` ([room id][index][kW][n][of][x][y][rotation when placed][room outline handle]); each room outline gets `HVACAI_LOADDRAFT` ([type][W/m2 override or -1][safety][flags 1 type set by the user, 2 skipped][pinned index][pinned number]). The drawing is the state; the palette ("HVAC: review loads and units", its own palette id, so it can be open beside the room review) has one row per room: `Room`, `Type` (list of the table's types and `auto`), `m2`, `W/m2` (bold = typed by the user; `-` when the type is not cooled), `kW`, `Model` (list, `Auto` = the program's), `n`, `Units` ("2 x 16.0 kW"), `Warnings` (Vietnamese: units smaller than the load, units differ from the choice, skipped, cooled but no unit); the PLACEHOLDER note and the summary on top ("4 rooms, 39.4 kW, 3 units"), `Safety factor` + `Set`, buttons `Zoom`, `Auto model`, `Skip / include room`, `Reset units`, `Refresh`, `Commit`, `Cancel`. Pointing at or selecting a row lights the room outline AND the bodies of its units (transients), a selected row is also the pickfirst set (room + units), a double click zooms. An edit (cell, button) is planned by `LoadUnitsModel.Plan`, recomputed in C# (`LoadCore.RoomLoad` = the formula of `heat_load.calculate`; `LoadCore.Classify` = `heat_load.classify`, tested against `tests/LoadCoreTests/classify_vectors.json` and Python) and run as the hidden command `HVACREVIEWDO` (one undo group): the tag, then what the units need (`UnitAction`: `Swap` = same number, another model, each block swapped where it stands; `Replace` = placed again; `Erase`; `Keep`). A unit the user MOVED or rotated (compared with the position stored in its draft tag) is never replaced without the user's say-so: the row keeps it, warns, and `Reset units` places the room's units again. A pinned model without a pinned number gets as many units as it needs (at most the settings' most units per room). Commit (hidden command, one undo group): `heat_load.py` once more with each row's type and `w_per_m2_override` and the safety factor, `LoadWriter` (`HVACAI_LOAD`, the kW line on the label, `<drawing>_HVACLOAD.csv`) as `HVACLOAD` writes them, earlier `HVACAI_PLACED` units of those rooms erased, the draft units retagged `HVACAI_PLACED` where they stand, the draft tags removed; rooms that were skipped get nothing; a Python failure writes nothing and leaves the review open. Cancel erases the draft units and tags. Drafts left in the drawing are found by the next `HVACLOADUNITS` (`[Continue review/Discard and select again]`). Test mode: `HVACAI_TEST_ANSWER` yes / no, or `HVACAI_TEST_REVIEW` = a JSON of ops (`set_type`, `set_wm2`, `set_safety`, `set_model`, `auto_model`, `skip`, `reset_units`, `move_unit`, then `commit` / `cancel`) driven through the window's own controls where the host has a window. Verified headless on AutoCAD 2023 (core 359 checks x 3 locales, 6 scenarios, `HVACREVIEWTEST` D1 steps); a Commit with no edit dumps byte-identical to `HVACLOAD` + `HVACPLACEUNITS` (`load_then_units`). The real mouse, grips and the palette in a real AutoCAD window need manual testing (`docs/MANUAL_TESTS.md` T52-T54). |

`HVACQTO` classification:

- Dynamic blocks with a positive `Distance3` and a size in the block name
  (`600x300`, `D250`, `Ø250`, `DN250`) are ducts. Three-dimension names and bare
  numbers are not sizes. Duct area is totalled per sheet thickness, using bands
  set in a dialog on each run. The largest side or the diameter picks the band.
- Other blocks are equipment. `ODU-n HP`, `FCU-CAS-n kW`, `Water Cooled Chiller -
  n RT`, and `HVAC-NAME OF EQUIPMENTS` labels titled `CHWP` or `CWP` get template
  wording. Everything else keeps its block name and CAD parameters.
- If the selection has a pump label, `HVAC_PUMP` symbols are excluded so pumps are
  not counted twice.
- Curves are classified by layer, first match wins: `CHWS`/`CHWR`/`HWS`/`HWR`/
  `CWS`/`CWR` is steel, an `a/b` or `RP a-b` pair is copper, and `CONDENSATED` or a
  `D34`/`DN50` symbol is uPVC. Other layers are not exported and are reported on
  the command line. Curves tagged with the `HVACAI_FITTING` xdata app (fittings drawn
  by the duct commands) are skipped and only counted.
- A settings dialog before the takeoff asks for the contingency factor (default
  1.0), the thickness bands, and shaft risers (duct, steel, or condensate pipe,
  with size, height, and runs). It remembers the last values.
- Quantities are Excel formulas (`l1+l2+...`, `2*(W+H)*L`) multiplied by the
  factor cell `F6` on `DIEU HOA THONG GIO`. See `AGENTS.md` for details.
- Drawing units are assumed to be millimetres. Output is in metres and square
  metres.

## Status

| Workstream | Status | Current capability / limitation |
| --- | --- | --- |
| Dynamic block stretching | Implemented; needs in-AutoCAD acceptance testing | Supported properties are `Distance3`, `Distance`, `Length`, and `Width`. The property must be numeric, writable, and backed by a Dynamic Block Stretch Action. |
| Native STRETCH preview | Implemented; needs in-AutoCAD acceptance testing | AutoCAD owns the second-point prompt and its preview. `PointMonitor` previews eligible dynamic blocks at the same time. |
| Quantity takeoff | Initial implementation | `HVACQTO` and `HVACCOUNT` exist. There is no common MEP object/quantity schema yet. |
| Heat-load calculation | Area-based (`HVACLOAD`) | Area × W/m² × safety factor per room type; W/m² table is a placeholder pending the user's values. No envelope, orientation or design-condition model. |
| Rooms → units → rough routes | `HVACROOMS` → `HVACLOAD` → `HVACPLACEUNITS` → `HVACPLACEODU` → `HVACROUTEDRAFT` → `HVACRISER` → existing `HVACREFRIG`/`HVACDRAIN`/`HVACPOWERWIRE` → `HVACQTO` | Each step is a separate command with preview and one undo group. None of them has been tested by hand yet (an earlier note of a 2026-11-22 user test was wrong; corrected 2026-11-29); see `docs/MANUAL_TESTS.md` T25-T30. |
| DXF validation / AI error detection | Rule-based foundation | Deterministic checks only. AI inference, labelled data, and CAD-facing review workflows are planned. |
| Room extraction (tầng 0) | Prototype + `HVACROOMS` | Geometry only. Real-drawing limits: open-plan spaces merge (use `HVAC-ROOM-SPLIT`), openings wider than 1800 mm or single-line walls leak, the room name is the longest text inside. `DT. x M2` labels in the sample drawing are whole-unit areas, so they only roughly score rooms. |
| Automated tests | Python, C# cores, headless writers | 120 Python tests (`discover -s tests`, incl. the MCP stdio round trips); 94,797 C# core checks (`run-core-tests.ps1`, 01/12 after D1); C# cores in `tests/HvacQtoCoreTests/`, `PipeCoreTests/`, `DuctCoreTests/`, `RoomsCoreTests/`, `LoadCoreTests/`, `UnitCoreTests/`, `RouteCoreTests/`, `OduRiserCoreTests/`, `NormCoreTests/`, `BridgeCoreTests/` (AI bridge, incl. real pipe round trips). `tests/BridgeCoreTests/Acad/` runs `HVACAIBRIDGE _Replay` / `_Serve` (the proposals too, and the real MCP tool functions as the pipe client) in accoreconsole; `run-e2e-real.ps1` drives the MVP through the real stdio MCP server on copies of two tender drawings (103 checks, 29/11), and since 30/11 also the step 6 chain on a copy of `CAD\P-KT_dieu chinh_2.11.dwg` (141 checks). `tests/DuctAcadTests/`, `tests/UnitCoreTests/Acad/`, `tests/OduRiserCoreTests/Acad/` and `tests/NormCoreTests/Acad/` run non-interactive writer code in `accoreconsole`. `tests/Scripted/` drives 18 commands and 6 AI-bridge tools (31 scenarios, 429 checks with the ZWCAD compare on AutoCAD 2023 and 200 on ZWCAD on 30/11; phase C2 added `bridge_rooms_review`, `_cancel`, `_edits`; phase C3 added `rooms_review_walls` and `rooms_review_carry`; phase D1 (01/12) added `load_then_units` and the five `loadunits*` scenarios: 39 scenarios, 286 checks on AutoCAD 2023 and 278 + 8 KNOWN on ZWCAD, 587 with the cross-CAD compare) from `.scr` scripts in accoreconsole and in ZWCAD (see "Scripted end-to-end tests"). Jigs, previews with a real mouse, osnap and dialogs as a user sees them have no automated tests, so commands must still be tested manually in AutoCAD. |

## Next steps

1. `HVACSTRETCH`: dragging works in AutoCAD, and the user tested it by hand on ZWCAD
   on 2026-11-28 without problems (`docs/SESSION_HANDOFF.md` §2). Not yet recorded:
   the full acceptance list (rotated and mirrored blocks, each end independently,
   mixed ordinary/dynamic selections, Esc, typed versus clicked second points). Harden
   only from reported findings (typed second point when `PointMonitor` gives no final
   cursor point, property limits/lookup tables, parameters not along local X/Y). If a
   block does not respond, check in Block Editor that its property has a Linear
   parameter with a Stretch Action.
2. Manual tests: the user has tested nothing by hand since `HVACPIPESIZE`. Every owed test
   is in `docs/MANUAL_TESTS.md` (T1-T51, by priority), with what is already automated. The user
   will run them later in one batch; do not ask for a manual test after each step.
3. AI Phase 2 (`docs/PHASE2_PLAN.md`, approved 29/11): steps 1-6 done on machine PC (29-30/11: bridge,
   read tools, `propose_norm`, `propose_ductline`, `export_boq`, then `propose_rooms`, `propose_loads`,
   `propose_units`, `propose_routes`; 21 MCP tools; `run-e2e-real.ps1`, guide); step 7 done on machine
   Admin (30/11: both builds, the ZWCAD `bridge` suite). Only the user's manual tests remain (T1-T10,
   T31-T32, T35-T40). Sizing and review plan (`docs/SIZING_REVIEW_PLAN.md`, approved 30/11): P0, C1-C3
   done 30/11, D1 01/12 (machine Admin; C3 on ZWCAD too); next D2, then A1-A2, B1-B2 (E later), one phase at a time.
4. Define a common MEP object/quantity schema before expanding takeoff to pipes,
   fittings, insulation, and further report exports.
5. Heat load: `HVACLOAD` is area-based by user decision. Replace the placeholder
   W/m² values in `heat_load_table.json` when the user sends their table. A detailed
   model (envelope, orientation, occupancy, ventilation, design conditions) is
   optional and only on request; specify its inputs and calculation tests first.
6. Establish labelled drawing-error examples and evaluation criteria before
   adding AI prediction on top of the rule engine.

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

Run from the repository root in PowerShell:

```powershell
# Run the Python tests
venv\Scripts\python.exe -m unittest discover -s tests -v

# Run one Python test
venv\Scripts\python.exe -m unittest tests.test_pipeline.PipelineTests.test_cli_generates_outputs -v

# The Python side of the AI bridge (fake CAD on a pipe; also the C# --fake-server once BridgeCoreTests is built)
venv\Scripts\python.exe -m unittest tests.test_bridge -v

# Validate a drawing (--input, --report, and --overlay are required)
venv\Scripts\python.exe main.py --input test.dxf --report out/report.json --overlay out/annotated.dxf --config config.json

# Report add-in and AutoCAD discovery status
venv\Scripts\python.exe main.py --cad-status

# Build the add-in (first installed of AutoCAD 2023, 2021, 2024, see cad_addin\AcadDir.props;
# AcadDir picks another install)
dotnet build cad_addin\HvacAiCadAddin.csproj --no-restore -p:Configuration=Debug -p:Platform=x64
dotnet build cad_addin\HvacAiCadAddin.csproj -p:Configuration=Debug -p:Platform=x64 "-p:AcadDir=C:\Program Files\Autodesk\AutoCAD 2024"

# Run the HVACROOMS / HVACLOAD / HVACPLACEUNITS / HVACROUTEDRAFT core tests (output in %TEMP%)
dotnet run --project tests\RoomsCoreTests\RoomsCoreTests.csproj -c Debug
dotnet run --project tests\LoadCoreTests\LoadCoreTests.csproj -c Debug
dotnet run --project tests\UnitCoreTests\UnitCoreTests.csproj -c Debug
dotnet run --project tests\RouteCoreTests\RouteCoreTests.csproj -c Debug
dotnet run --project tests\OduRiserCoreTests\OduRiserCoreTests.csproj -c Debug
dotnet run --project tests\NormCoreTests\NormCoreTests.csproj -c Debug

# AI bridge core (Phase 2): protocol, queue, log, session file, pipe ACL and loopback (no CAD needed)
dotnet run --project tests\BridgeCoreTests\BridgeCoreTests.csproj -c Debug
# ... or a fake bridge for Python contract tests (prints "READY <pipe path>"; stops after N s, on stdin EOF or "quit")
dotnet run --project tests\BridgeCoreTests\BridgeCoreTests.csproj -c Debug -- --fake-server [--pipe NAME] [--session-dir DIR] [--log-dir DIR] [--seconds N] [--paused]

# AI bridge headless on a copy of the template: HVACAIBRIDGE _Replay (read tools, proposals, cancel), then _Serve with a
# real pipe client (standard library, then the MCP tool functions of aitools/cad_tools.py, propose_norm included)
powershell -File tests\BridgeCoreTests\Acad\run-replay.ps1 [-AcadDir "C:\Program Files\Autodesk\AutoCAD 2021"] [-NoBuild] [-NoPipe]

# AI bridge MVP end to end like Copilot (MCP stdio client -> mcp_server.py -> bridge in accoreconsole) on COPIES of the
# tender drawings (the folder is a parameter; nothing is written into it or into the repo); exit 0 = all passed
powershell -File tests\BridgeCoreTests\Acad\run-e2e-real.ps1 -Drawings <tender drawing folder> [-NormDrawing 'M-1-07*'] [-DuctDrawing 'M-4-12*'] [-NoBuild] [-Run norm_yes,norm_no,boq_cancel,duct]

# HVACNORM end to end in accoreconsole (blank drawing), or on a copy of a real drawing
powershell -File tests\NormCoreTests\Acad\run-tests.ps1 [-AcadDir "C:\Program Files\Autodesk\AutoCAD 2021"] [-RealDwg <dwg>]

# Tầng 0: automatic prototype on a whole DXF, or the HVACROOMS back end on a request
venv\Scripts\python.exe arch_extract.py --input plan.dxf --out-dir out\arch [--config c.json]
venv\Scripts\python.exe arch_rooms.py --request C:\tmp\rooms\request.json

# Run the HVACQTO core tests (build output goes to %TEMP%\HvacQtoCoreTests)
dotnet run --project tests\HvacQtoCoreTests\HvacQtoCoreTests.csproj -c Debug

# Run the pipe core tests (HVACPIPESIZE / HVACREFRIG; build output goes to %TEMP%\PipeCoreTests)
dotnet run --project tests\PipeCoreTests\PipeCoreTests.csproj -c Debug

# Run the duct core tests (HVACDUCT / HVACDUCTALIGN geometry; build output goes to %TEMP%)
dotnet run --project tests\DuctCoreTests\DuctCoreTests.csproj -c Debug

# Run the headless duct tests in accoreconsole on template copies (exit 0 = all pass)
powershell -File tests\DuctAcadTests\run-tests.ps1 [-TimeoutSec 600] [-NoBuild]

# Every AutoCAD-free C# core test project, with a summary table (exit 0 = all pass)
powershell -File tests\run-core-tests.ps1 [-Only Duct,Norm]

# ZWCAD 2026: build the add-in (D:\ZWCAD by default; -p:ZwDir=... picks another install)
dotnet build cad_addin\HvacAiCadAddin.Zw.csproj -p:Configuration=Debug -p:Platform=x64

# ZWCAD 2026: smoke test and the writer suites, each in its own ZWCAD.exe instance (exit 0 = all pass)
powershell -File tests\Zw\run-zw-tests.ps1 [-Suite smoke|writers|scripted|bridge|palette|all] [-ZwDir D:\ZWCAD] [-TimeoutSec 300] [-NoBuild] [-AddinDll <built add-in dll>]
# (the runner builds the add-in into %TEMP%\HvacAiZwTests\build\addin, never into cad_addin\bin\Zw, so a ZWCAD that holds that file locked does not stop it)

# AI bridge on ZWCAD 2026 (the ZWCAD twin of run-replay.ps1) and on AutoCAD 2023 (baseline: same requests, same checker)
powershell -File tests\Zw\run-zw-tests.ps1 -Suite bridge [-NoBuild]
powershell -File tests\BridgeCoreTests\Acad\run-replay.ps1 -AcadDir "C:\Program Files\Autodesk\AutoCAD 2023" [-NoBuild] [-NoPipe]

# Room review window runtime checks (phases P0 and C1): ZWCAD, real PaletteSet and then the modeless form (two own instances), and AutoCAD 2023 headless (no window)
powershell -File tests\Zw\run-zw-tests.ps1 -Suite palette [-NoBuild]
powershell -File tests\ReviewSpike\run-acad-spike.ps1 [-NoBuild]

# Scripted end-to-end tests of the commands and AI-bridge tools (32 scenarios), on ZWCAD 2026 and on AutoCAD 2023 (accoreconsole; on machine PC pass -Acc with the 2021 accoreconsole)
powershell -File tests\Zw\run-zw-tests.ps1 -Suite scripted [-Scenario name,name] [-TimeoutSec 60] [-StrictKnown]
powershell -File tests\Scripted\run-acad-scripted.ps1 [-Scenario name,name] [-TimeoutSec 60] [-ZwDump <zw dump folder>] [-StrictKnown]

# ZWCAD 2026: autoload the add-in for the current user (HKCU only), or remove that again
powershell -File cad_addin\register-zwcad.ps1 [-Dll <path>] [-Unregister]
```

`main.py` also accepts `--features` and `--feedback-template` for JSONL exports.

The `HVACQTO` core test runner has no per-test filter. It runs every check under
en-US, vi-VN, and tr-TR, and exits non-zero on any failure. Its other modes:

```powershell
# Write sample workbooks for template and Excel checks
dotnet run --project tests\HvacQtoCoreTests\HvacQtoCoreTests.csproj -c Debug -- --emit <dir>

# Print results for inputs the spec leaves open (counts nothing)
dotnet run --project tests\HvacQtoCoreTests\HvacQtoCoreTests.csproj -c Debug -- --probe
```

To inspect a DWG, convert a copy in a scratch folder to DXF with AutoCAD's core
console. It runs as a separate headless process and never touches a running
`acad.exe`; the 26 MB template converts in a few seconds. Run it from PowerShell,
because Git Bash may rewrite arguments that start with `/`.

```powershell
& "C:\Program Files\Autodesk\AutoCAD 2023\accoreconsole.exe" /i C:\scratch\in.dwg /s C:\scratch\dxfout.scr
```

`dxfout.scr` gives one response per line:

```
_.DXFOUT
"C:\scratch\in.dxf"
16
_.QUIT
_Y
```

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

## ZWCAD 2026

The add-in also builds and runs on ZWCAD 2026 Professional (`D:\ZWCAD`, `ZWCAD.exe` 26.31). Facts
below were checked on 2026-11-28 by `tests\Zw\run-zw-tests.ps1`; "unverified" is marked.

- **Same sources, other namespaces.** ZWCAD's .NET API mirrors AutoCAD 2024's under
  `ZwSoft.ZwCAD.*` (`ZwManaged.dll`, `ZwDatabaseMgd.dll`; `ZwSoft.Windows` for the ribbon). All of
  `cad_addin\src` compiles against it with only that textual swap (0 errors, 0 warnings, no
  renames). `ZwMap.targets` (inline MSBuild task) writes the swapped copies, each starting with a
  `#line` directive so errors and stack traces name the ORIGINAL file and line, to `obj\Zw\gen\`.
  `DefineConstants` gets `ZWCAD`, but no source needs a `#if ZWCAD` yet. `ZwManaged.dll` is
  mixed-mode, so it loads only inside ZWCAD (reflection-only tools work outside).
- **Runtime.** ZWCAD loads the net48 add-in: CLR 4.0.30319 / .NET Framework 4.8, 64-bit. `Application.Version`
  26.0.26.0, `VERNUM` 26.31, `ACADVER` reports 20.0 (do not branch on `ACADVER`). A scripted
  `NETLOAD` from `ZWCAD.exe /b run.scr` raised no security or trust prompt with the user's profile.
  All 18 `[CommandMethod]` names load; `HVACCOUNT` runs through `Editor.Command`. The other commands
  are only checked by reflection (they ask for input); their jigs, previews, dialogs and picking are
  UNVERIFIED on ZWCAD, as on AutoCAD.
- **Verified equal to AutoCAD:** `Table` DXF name is `ACAD_TABLE` (so `RiserWriter` needs no shim);
  `TransientManager.CurrentTransientManager` exists; `Document.SendStringToExecute` exists; a side
  `Database` reads a copy of `MEP_DWT_3.dwg` (1012 blocks) and `REC_600x300` is a dynamic block.
- **Differences found.** `Utils.IsCommandDefined`, `IsCommandNameInUse` and `IsCoreCommand` answer
  False even for `LINE`, so they cannot prove a command is registered. A drawing with missing SHX
  fonts opens with a modal "Missing SHX Files" dialog (see Known pitfalls). `ZWCAD.exe` exits with
  code 1 after `Application.Quit()`, and after `NORMTEST` ZWCAD does not leave by itself: the process
  stays alive with no window and no child process (not caused by `WblockCloneObjects` + `DxfOut` or by
  starting `python.exe`, both tried alone; cause unknown), so the runner stops its own pid 25 s after the
  suite finished. The suite results are already in the log by then.
- **Test method.** One `ZWCAD.exe /b run.scr` instance per suite. `ZwSmokeTests.dll` (native ZWCAD code)
  is loaded first: `HVACZWUSEWORKDWG` (side database from the template copy, made the working
  database), `HVACZWMAKEROOMS` (a synthetic `HVACROOMS` result: 5 rooms and a shaft on `HVAC-ROOM`
  with `HVACAI_ROOM` xdata, since `UnitAcadTests` needs one), `HVACZWFINISH` (done marker,
  `CloseAndDiscard`, `Application.Quit()`). Because suites run on side databases, ZWCAD document
  behaviour (Undo across commands, `LockDocument`, `MdiActiveDocument.Editor`) is not exercised.
- **Results** (ZWCAD 2026, `run-zw-tests.ps1 -Suite all`, 2026-11-30): smoke 16/16, duct 516/516, unit 28/28, oduriser 33/33,
  norm 37/37 (`NORMTEST` 22 and `DUCTLINETEST` 15), scripted 146 pass + 9 KNOWN, bridge 301/301: 1077 checks pass, 0 fail. No
  assertion was weakened or skipped. After phase C1 (room review window, same day): smoke 16, duct 516, unit 28, oduriser 33, norm 37, scripted 184
  (28 scenarios, the old KNOWN of `stretch_*` unchanged), bridge 301, palette 62 and palette-form 62: 1239 checks pass, 0 fail.
  Newest, after phase C2 (2026-11-30, machine Admin): smoke 16, duct 516, unit 28, oduriser 33, norm 37, scripted 200
  (31 scenarios), bridge 359, palette 62 and palette-form 62: 1313 checks pass, 0 fail.
  Newest, after phase C3 and D1 (2026-12-01, machine Admin, `-Suite all`): smoke 16, duct 516, unit 28, oduriser 33, norm 37, scripted 278 + 8 KNOWN (the four `stretch_*`;
  39 scenarios), bridge 359, palette 109 and palette-form 109: 1485 checks pass, 0 fail. This is also the first ZWCAD run of C3 (`docs/MANUAL_TESTS.md` T48): the real
  `-BOUNDARY`, `rooms_review_walls` and `rooms_review_carry` pass; the cross-CAD compare with AutoCAD 2023 (`-ZwDump`) gives 587 pass, 0 fail, 24 KNOWN (the four `stretch_*` and
  the empty `ACAD` xdata of the room label MTEXT, now also in the six `loadunits*` / `load_then_units` entries of `known-failures.json`).
- **Scripted suite** (`run-zw-tests.ps1 -Suite scripted`, see "Scripted end-to-end tests"), 2026-11-30: all 24 scenarios run;
  146 checks pass and 9 are KNOWN (the four `stretch_*`, see "ZWCAD difference found"). The 16 scenarios that had not run on ZWCAD
  (`ductline`, `bridge_ductline`, `bridge_qto`, `rooms`, `load`, `units`, `routedraft`, `bridge_rooms`, `bridge_loads`,
  `bridge_units`, `bridge_routes`, ...) pass, `HVACROOMS` / `HVACLOAD` through `python.exe` and the two `bridge_client.py` scenarios
  (real pipe inside ZWCAD) included. Against AutoCAD 2023 (`run-acad-scripted.ps1 -ZwDump <folder>`, same day): AutoCAD 155
  checks pass; the two dumps are identical within 0.01 mm for 14 scenarios; 4 `stretch_*` differ (KNOWN, as before) and 6
  (`load`, `units`, `routedraft`, `bridge_loads`, `bridge_units`, `bridge_routes`) differ only in an extra empty xdata
  application `ACAD` on the three room-label MTEXTs that the scenario builder makes (KNOWN, `known-failures.json`: ZWCAD
  seems to add it in its DWG round trip of MTEXT; the add-in reads only `HVACAI_*`). Each scenario instance takes about 10 s;
  the suite about 6 minutes. Phase C1 added `rooms_review`, `rooms_review_edits`, `rooms_review_cancel`, `rooms_review_drafts` (28 scenarios, 184 checks pass): `HVACROOMS` through the review window, the real palette controls driven by the test mode inside the command; the dumps are identical to AutoCAD's within 0.01 mm and `rooms_review` is identical to `rooms`. Phase C2 added `bridge_rooms_review`, `bridge_rooms_review_cancel`, `bridge_rooms_review_edits` (31 scenarios, 200 checks pass).
- **Palette suite** (`run-zw-tests.ps1 -Suite palette`, phases P0 and C1 of `docs/SIZING_REVIEW_PLAN.md`, 2026-11-30; in C1 `HVACREVIEWTEST` runs the same checks on the real review session plus the queued Commit / Cancel / `U` / `HVACREVIEW` paths): 62/62 with the real `PaletteSet` and 62/62 with the modeless form (44/44 each in P0) (`HVACAI_REVIEW_HOST=form`), one own ZWCAD instance each. No `#if ZWCAD` was needed: `PaletteSet` (docks right, 300 x 827), `ShowModelessDialog`, `SetCurrentView` from a timer outside a command, transients (seen on screen with `PrintWindow`, still there after regen and after zooming away and back), the hidden command through `SendStringToExecute` when idle, database events on write / erase / `U`, `SetImpliedSelection`, `DocumentActivated` and `Open` / `CloseAndDiscard` of a second drawing all behave as in the plan. Not covered: the real mouse over the palette (R2), grips, typing right after a click (R9), see `docs/MANUAL_TESTS.md` T42.
- **Bridge suite** (`run-zw-tests.ps1 -Suite bridge`, Phase 2 step 7, 2026-11-30): 301/301 (359/359 after phase C2: the run `servereview` and the live run `live-review`, where `propose_rooms` opens the REAL PaletteSet through the Idle dispatcher and `HVACAIRUN`). The ZWCAD twin of
  `tests/BridgeCoreTests/Acad/run-replay.ps1` (which gives 254/254 on AutoCAD 2023 with the same checker and requests; 285/285 after phase C2): one ZWCAD
  instance per run on a copy of a BLANK drawing named `bridge_work.dwg` (`HVACZWMAKEBLANK`; the template is not opened because
  of "Missing SHX Files", its blocks and layers come in through `HVACAI_TEST_TEMPLATE`), the objects made by LISP `entmakex` /
  `sssetfirst` in the script (they work in ZWCAD scripts), OSMODE through `HVACTESTSAFE` / `HVACTESTRESTORE`, the bridge home /
  Python work folder / project maps in the work folder (the session of a bridge the user started is never read). Runs: `replay`
  (answer no), `proposals` (yes), `cancel` (the export_boq Save dialog cancelled), `serve` (`HVACAIBRIDGE _Serve` with the pipe
  client: standard library, then the real `aitools/cad_tools.py` functions incl. `propose_norm`, `propose_rooms`, `propose_loads`,
  `propose_units`) and two LIVE runs (`live-units`, `live-boq`): the script starts the bridge (`HVACAIBRIDGE Start`), selects the
  objects LAST and ENDS, so ZWCAD sits idle with `CMDACTIVE` 0 (`HVACZWQUITWHEN` quits it when the client has ended), and a pipe
  client (`bridge_acad_check.py live`) calls the tools: the Idle / 250 ms timer dispatcher, `SelectImplied` outside a command,
  `LockDocument` and the queued `SendStringToExecute("_.HVACAIRUN ")` run as for a user. Confirmed on ZWCAD: the pipe with its
  current-user ACL and the session file (`cad` = ZWCAD, removed on Stop); reads answered in 0.1-0.2 s; `HVACAIRUN` starts in
  about 0.02 s (the 5 s limit is never near) and the Yes/No (`HVACAI_TEST_ANSWER`) and the test-mode Save dialog (`saved` and
  `cancelled`) work; the pickfirst set survives a command tool; `propose_units` places its cassette; `export_boq` writes its
  workbook. The ZWCAD "drops the first line break of `SendStringToExecute`" difference does NOT hit the bridge: it sends when
  CMDACTIVE is 0 and the string has no line break. Not covered (needs the user): the real Save dialog, the preview, a pick by
  mouse (`propose_ductline` needs one, so it is only in `_Replay`), a command typed between request and `HVACAIRUN`, autostart,
  and Copilot itself.
- **Differences found 30/11.** (1) Xdata set on an entity BEFORE `AppendEntity` in a side database fails with `eRegappIdNotFound`
  (ZWCAD resolves the application name against the entity's own database); the scenario builder now sets it after the append
  (the production writers already did). (2) The empty `ACAD` xdata record above. (3) The "Crashed in your last running" box
  (Known pitfalls). (4) The add-in is built for the runner into its own folder (`-p:OutDir=`).
- **Autoload.** `cad_addin\register-zwcad.ps1` writes `HKCU\Software\ZWSOFT\ZWCAD\2026\en-US\Applications\HvacAiCadAddin`
  (`LOADER`, `LOADCTRLS` 2, `MANAGED` 1). On machine `Admin` it is registered (since 2026-11-28; repointed to
  `C:\Users\Admin\AI_CAD\cad_addin\bin\Zw\Debug\net48\` on 2026-11-30), so unregister it before running
  `tests\Zw\run-zw-tests.ps1` and register it again afterwards.
  `start_zw.scr` NETLOADs `bin\Zw\Debug\net48\HvacAiCadAddin.dll` for the Visual Studio start action.

## Scripted end-to-end tests

`tests/Scripted` runs the commands themselves (not only their writers) from `.scr` scripts that feed the
prompts, on a scenario drawing, and compares the resulting model space with reviewed expectations.

- **Test mode (add-in).** With the environment variable `HVACAI_TEST=1` in the CAD process
  (`cad_addin/src/TestMode.cs`, `DialogHost.cs`): every modal dialog of the commands (all former
  `Application.ShowModalDialog(form)` call sites now call `DialogHost.ShowModal(form)`) is built as usual and
  its accept button (`AcceptButton`, or `Apply`/`OK`) is clicked as soon as it is shown, so the settings come
  from the dialog's own OK handler with the dialog's DEFAULT values; a dialog whose button stays disabled
  (`SizingForm` with a missing capacity) or does not close within 6 s is cancelled and logged. In test mode
  the dialog uses plain WinForms `ShowDialog` (no AcMgd type, so it also works in accoreconsole). Every
  `*SettingsStore.Load()` returns the defaults (or the file of that name in the folder
  `HVACAI_TEST_SETTINGS`, e.g. `HVACREFRIG.settings`, to override fields), every `Save()` does nothing, so
  `%APPDATA%\HvacAiCadAddin` is never touched. `HVACAI_TEST_TEMPLATE` is the template copy
  (`TemplateLocator`, nothing remembered), `HVACAI_TEST_WORK` the folder where `HVACQTO` writes
  `HVAC_Quantity_Takeoff.xml` instead of asking for a file name, `HVACAI_TEST_LOG` a log of what test mode
  did. `HVACAI_TEST_ANSWER` (`yes`/`no`/`esc`, optional) answers the Yes/No question of `ProposalConfirm`
  (`HVACNORM`, `HVACDUCTLINE`) without a prompt, and (phase C1) the review window of `HVACROOMS` (yes = Commit, no/esc = Cancel; with it unset, `HVACAI_TEST_REVIEW`, a JSON file of review operations, drives the review; `HVACAI_ROOMS_REVIEW=quick` makes `HVACROOMS` use its Yes/No path); unset, the question is asked as usual. With `HVACAI_TEST`
  unset nothing changes.
- **Scenarios.** `ScriptedTests/Scenarios.cs` builds each drawing from a blank `Database` (rough networks as
  LINE/LWPOLYLINE, blocks and layers imported from a COPY of the template with `TemplateSource`) and saves
  it as a DWG in the run's work folder (nothing binary is committed). Commands: `HVACTESTBUILD` (all
  scenarios), `HVACTESTDUMP` (UTF-8 JSON of model space: type, layer, colour/linetype if not ByLayer, effective
  block name, position, rotation, scale, dynamic properties, attributes, vertices/bulges, line ends, text and
  height, xdata app names and the values of `HVACAI_*` apps, rounded to 0.01 mm, sorted, no handles; handles
  inside xdata become `<handle>`; a `HVACQTO` workbook is copied beside it), `HVACTESTTRACE` (command,
  prompt and unknown-command transcript into the log: ZWCAD has no console), `HVACTESTINFO`, `HVACTESTSAFE`
  / `HVACTESTRESTORE`, `HVACTESTDEFER`.
- **Script rules** (all verified): blank lines are Enter and `;` lines are comments. `_.ZOOM _E` first, or
  coordinate picks use a pick box sized by the old view. A script's typed coordinates are snapped by the
  RUNNING object snaps (`OSNAPCOORD` 2 = keyboard wins except in scripts), and `OSMODE` lives in the
  user's ZWCAD profile: `HVACTESTSAFE` sets it to 0 and `HVACTESTRESTORE` (last command of every script)
  puts it back; a killed instance leaves `<work>\osmode.orig`, and the ZWCAD runner then starts one more
  instance to restore it. `(command)` as a script line cancels the running command (Esc inside a script
  aborts the script itself); this ends `HVACDUCT`'s point loop, but ZWCAD then ends the script too, so that
  scenario defers its dump and quit with `;;DEFER` (the handler also fires when the command is cancelled). `SendStringToExecute` (used by
  `HVACSTRETCH` to start native STRETCH) is only processed AFTER the script has ended, so a scenario
  puts `;;DEFER` after the line that ends the command and writes the rest (the second point) below it:
  the runner moves those lines, the dump and the quit into a tail file that `HVACTESTDEFER` queues
  behind the command's own string.
- **Expectations** (`expected/<name>.json`): `where` is a partial match on a dumped entity (numbers within
  0.01, lists element by element, `re:` regular expressions) with `count`/`min`/`max`; also `orthogonal`
  and `xml_checks` (rows of the HVACQTO workbook). They are written from the specs (AGENTS.md, CLAUDE.md,
  the Daikin tables); checks marked `[run-derived]` could only be taken from a run (then reviewed
  against the tables). `compare.py` also compares the two CADs' dumps entity by entity (0.01 mm) when both
  dumps exist (`run-acad-scripted.ps1 -ZwDump <folder>`). `known-failures.json` lists understood failures
  per scenario and CAD (`match` is a regular expression over the check name); a failing check they cover
  prints as `KNOWN` with the reason and does not fail the run unless `-StrictKnown`. Nothing is skipped.
- **AutoCAD runner.** The production add-in DLL runs unchanged in `accoreconsole` (with `/isolate`,
  `SECURELOAD` 0 around `NETLOAD`) in test mode, all 13 scenarios included (HVACSTRETCH too, through
  `;;DEFER`: accoreconsole processes the queued string when the script has ended). It does not use the
  user's `acad.exe`: that starts the user's profile, whose third-party plug-in (Hi-Design) opens a modal
  registration dialog, and `acad.exe` loads the stale add-in from the `HKCU ... Applications\HvacAiCadAddin`
  key (a locked, older DLL). Result (2026-11-28): all 13 scenarios pass their expectations in accoreconsole
  (85 checks); 2026-11-29 with AutoCAD 2021's accoreconsole (`-Acc`): 16 scenarios, 106 checks (`ductline`,
  `bridge_ductline`, `bridge_qto` added; the bridge dumps and workbook equal the commands'); 2026-11-30: 24 scenarios,
  155 checks (the eight step 6 scenarios added; the 16 older dumps byte-identical to before the step 6 split); phase C1 (30/11): 28 scenarios, 192 checks (the four `rooms_review*` scenarios added; `rooms` now runs the quick Yes/No path through `rooms.env`, its dump unchanged); phase C2 (30/11): 31 scenarios, 429 checks with the ZWCAD compare (the three `bridge_rooms_review*` scenarios added); phase C3 (30/11, machine PC, AutoCAD 2021): 32 scenarios, 228 checks without the ZWCAD compare (`rooms_review_walls` added; the 36 older dumps byte-identical to before C3). With `-ZwDump <ZWCAD dump folder>` the dumps of the two CADs are identical within 0.01 mm
  for the 9 non-stretch scenarios (including the `HVACQTO` workbook checks); the four `stretch_*` dumps differ
  (known, see below). Jigs, `PointMonitor` with a real mouse, and dialogs as a user sees them are still
  not covered: accoreconsole has no screen, and `HVACSTRETCH`'s dynamic-block part is therefore exercised with
  a typed second point only.
- **ZWCAD runner.** One `ZWCAD.exe` builds the scenario drawings, then one instance per scenario opens its
  DWG (`ZWCAD.exe <dwg> /b run.scr`; no "Missing SHX" dialog for these drawings), with `HVACAI_TEST=1` in its
  environment.
- **ZWCAD difference found.** Run from a script, ZWCAD drops the FIRST line break of a string given to
  `SendStringToExecute` while a command is running (two queued lines arrive glued: the command is
  `_.STRETCH_C`, an unknown command). So `HVACSTRETCH` never starts native STRETCH under ZWCAD scripts.
  Confirmed by prefixing a line break in a throw-away edit (STRETCH then started and stretched the line).
  Whether the same happens interactively is UNVERIFIED, so no shim was added. Even with that, the dynamic
  block ends up with a wrong `Distance3` (19.23 instead of 4000): `PointMonitor` in the ZWCAD window reports
  the real mouse position, not the typed second point. The four `stretch_*` scenarios are listed in
  `known-failures.json` for ZWCAD.

## Known pitfalls

- **DWG input is rejected.** `parser.load_dxf` raises on `.dwg`, and ezdxf cannot
  read DWG either. Convert a copy to DXF first (see Commands).
- **`requirements.txt` is UTF-16 LE with a BOM.** Plain text tools and some editors
  show it garbled or with null bytes. Keep the encoding when editing it, or
  re-save it as UTF-8 deliberately.
- **Two Debug output folders.** The build above (`-p:Platform=x64`) writes to
  `cad_addin\bin\x64\Debug\net48\`, which `start.scr` and (on machine `Admin`) the AutoCAD
  autoload key load since 2026-11-30; a build without `-p:Platform` goes to
  `cad_addin\bin\Debug\net48\` (the stale copy there was deleted on `Admin`). Always build with
  `-p:Platform=x64`, and confirm which DLL AutoCAD loads, or a test can silently run an older build. `main.py --cad-status` lists both folders and the ZWCAD
  build (`bin\Zw\Debug\net48\`) with each DLL's modified time; `built_addin` is the
  newest AutoCAD build, `built_addin_zwcad` the ZWCAD one.
- **AutoCAD layer names cannot contain `/`.** Real copper layers look like
  `EIA_1 RP 15.9-9.5 (14)`, so `HVACQTO` also accepts `RP a-b`. Hyphen pairs without
  `RP` are not copper, and text in parentheses is ignored.
- **A loaded add-in cannot be replaced.** AutoCAD keeps a `NETLOAD`ed assembly until
  it exits. Restart AutoCAD before loading a rebuilt DLL.
- **There is no headless ZWCAD.** `tests\Zw\run-zw-tests.ps1` starts a separate `ZWCAD.exe`
  (own process id, never the user's instance) with the USER'S ZWCAD profile and settings, so
  it shows a window for the length of each suite and depends on that profile. It NETLOADs DLL
  copies from `%TEMP%\HvacAiZwTests\<timestamp>\`.
- **ZWCAD locks the add-in DLL.** With the `register-zwcad.ps1` autoload key set, a running
  ZWCAD holds `bin\Zw\...\HvacAiCadAddin.dll`, so a rebuild into that folder fails until ZWCAD
  exits (register a copy with `-Dll` instead). `run-zw-tests.ps1` therefore builds the add-in into
  `%TEMP%\HvacAiZwTests\build\addin\` (`-p:OutDir=`), which is never locked; `-AddinDll <path>` runs
  another built DLL. A test instance would also load the add-in a second time from the autoload
  key; the runner warns, and the smoke check "loaded exactly once" fails.
- **ZWCAD "Crashed in your last running" box.** After a ZWCAD instance was stopped with Stop-Process
  (the `norm` suite never leaves by itself; a timeout), the NEXT ZWCAD start shows a modal "ZWCAD
  Crashed in your last running, do you want to send diagnostic information back to ZWSOFT?" box
  that stops the script (found 30/11: instances after a stopped one stalled until the timeout, which
  looked like random hangs). The runner's poll loop answers "No" to it in the instance it started
  (BM_CLICK; nothing is sent, "Remember my choice" is not ticked) and logs a note. The user's own
  ZWCAD may show the same box at its next start; the autoload key is unaffected. `-Suite all` runs
  `norm` last for this reason.
- **ZWCAD blocks on "Missing SHX Files".** Opening the template (or any drawing with missing
  fonts) as a document shows a modal dialog that stops a script. Tests read such drawings into
  a side `Database` and set `HostApplicationServices.WorkingDatabase` instead (the
  `HVACZWUSEWORKDWG` helper). No dialog or system variable was changed to avoid it.
- **`out/` is tracked.** `.gitignore` excludes `cad_addin/bin/`, `cad_addin/obj/`,
  `.tmp_test_runs/`, `__pycache__/`, and `venv/`, but the four sample reports in
  `out/` are still in git. Running the CLI overwrites them, so check `git status`
  and do not stage them by accident.
- **The repo lives at `C:\Users\Admin\AI_CAD`** (user decision, 2026-11-29; it
  reverses the 2026-11-28 decision to rename it to `hvac_ai`). Only three files
  still hold that absolute path; a clone in another folder must edit them:
  - `.mcp.json`: the `hvac-cad` server's `command` and `args` (Claude Code expands
    `${VAR}` / `${VAR:-default}` there, but `CLAUDE_PROJECT_DIR` is only set in the
    server's own environment, so it cannot name the repo; until edited, `hvac-cad`
    fails with `CONNECTION_CLOSED`);
  - `cad_addin\start.scr` and `cad_addin\start_zw.scr`: the `NETLOAD` path (a script
    needs an absolute path).

  Everything else is relative: both `.csproj` files pass
  `$(MSBuildThisFileDirectory)start*.scr`, `.vscode/mcp.json` and
  `.vscode/settings.json` use `${workspaceFolder}`, the PowerShell scripts use
  `$PSScriptRoot`, and Python uses `Path(__file__)`. The `.csproj` takes the AutoCAD
  folder from `AcadDir` (first installed of 2023, 2021, 2024; see
  `cad_addin\AcadDir.props`). If a clone is moved or renamed, close VS Code, AutoCAD
  and Claude Code first, then recreate `venv`, because a venv breaks when its folder
  moves. Outside the repo, also repoint the autoload keys (AutoCAD
  `HKCU\...\Applications\HvacAiCadAddin` `LOADER`; ZWCAD via `register-zwcad.ps1`),
  `%APPDATA%\HvacAiCadAddin\template.settings`, and run `git worktree repair`.
  Machine `Admin` was renamed back from `hvac_ai` to `AI_CAD` on 2026-11-30 (see
  `docs/SESSION_HANDOFF.md` §1); its AutoCAD key now loads `bin\x64\Debug\net48\`.
- **Windows consoles are cp1252.** Python that prints Vietnamese must call
  `sys.stdout.reconfigure(encoding="utf-8")` (the CLIs do), and `python -I` ignores
  `PYTHONIOENCODING`.
- **TCVN3 versus Unicode.** Unicode capitals such as `Ò`, `Á` sit in Latin-1, so a
  string is decoded as TCVN3 only when it also holds a code outside that set (or its
  font is `.Vn*`); see `tcvn3.looks_tcvn3`.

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
