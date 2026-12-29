# Commands and modules: full reference

Moved verbatim from `CLAUDE.md` on 01/12 (the user wanted `CLAUDE.md` lean). `CLAUDE.md` keeps one sentence per command; read
this file when you work on a command, the AI tools or a back-end module. Test detail is in `docs/TESTING.md`.

## Modules in detail

### Python side: tầng 0, AI tools, normalisation, heat load

  - `tcvn3.py`, `arch_extract.py`, `arch_rooms.py`: "tầng 0" architecture reading
    (no AI; ezdxf + shapely). `tcvn3.py` decodes legacy TCVN3 Vietnamese text.
    `arch_extract.py` is the fully automatic prototype (views, titles, rooms by
    morphological closing, crossed-out sheets, X-marked shafts); it also holds the
    helpers the others import. `arch_rooms.py` is the `HVACROOMS` back end: one
    user-chosen region and user-ticked wall layers, rooms by polygonize.

  - `mcp_server.py` + `aitools/`: AI plan Phase 1, an MCP server (mcp 2.x:
    `MCPServer` from `mcp.server.mcpserver`, not v1 `FastMCP`; stdio, never print to
    stdout) with tools `list_drawings`, `convert_dwg` (accoreconsole on a copy,
    AUDIT + DXFOUT, cached in `%LOCALAPPDATA%\HvacAiCad\work`), `drawing_overview`,
    `layer_profile`, `render_region`, `find_rooms`, `cooling_load`, `mep_map`,
    `get_privacy_mode`; and (Phase 2 step 4, `aitools/cad_tools.py` over the pywin32 pipe
    client `aitools/bridge.py`, registered by `@cad_tool`) the tools on the drawing OPEN in CAD:
    `cad_sessions`, `cad_drawing_info`, `cad_selection`, `cad_tagged`, `cad_result` (read-only) and
    `propose_norm`, `propose_ductline` (phase E: `size_mode` tags / fixed / calculate), `propose_water_sizes` (phase E), `export_boq` (destructive: preview + Yes/No or the Save dialog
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
    `target` = `pick` / `shaft` / `[x, y]`, port offsets are assumptions). Phase D2 (01/12): `propose_load_units` (add-in tool on the selected `HVAC-ROOM` outlines; heat_load runs in the add-in; the loads and units review window, `review_open` at once, end by `cad_result`, `review=false` refused). 22 MCP tools in all.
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

### Add-in sources (`cad_addin/`)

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

## Commands table (full text)

Columns: command, source files, behaviour and test status.

| Command | Source | Behavior |
| --- | --- | --- |
| `HVACSTRETCH` | `cad_addin/src/HvacStretch.cs` | Mixed native/dynamic stretch from one AutoCAD object selection (crossing/window, polygon, picks, Shift-removal). Main current feature. |
| `HVACQTO` | `cad_addin/src/HvacQuantityTakeoff.cs` (command, `TakeoffReader`, `TakeoffRun`), `HvacQuantityTakeoffCore.cs`, `TakeoffSettingsForm.cs` (with `TakeoffSettingsStore`), `SizeTagCore.cs` | Exports the pickfirst set, or a new `GetSelection`, to a SpreadsheetML `.xml` workbook laid out like the VRV quotation template, with formulas and a contingency factor cell. Also counts SPLINE/ARC lengths and reads the `HVACNORM` size tags: a tagged pipe whose layer names no size becomes "`<prefix> - <description>`" in the subgroup "Ống cấp thoát nước và ống khác" (PPR PN10/PN20 for DHW, HDPE PE100 PN10, uPVC Class 2, inox SUS, steel, copper; proposed wording); a tagged single-line duct counts as a duct size. Shaft risers also offer PPR, HDPE and uPVC waste. |
| `HVACDUCTLINE` | `cad_addin/src/HvacDuctLine.cs` (command, `DuctLineOperation`), `DuctLineCore.cs`, `DuctLineWriter.cs`, `DuctLineForm.cs`, `ProposalConfirm.cs`, `TerminalReader.cs`, `DuctSizingSettingsForm.cs`, `DuctSizingUi.cs` | Draws a single-line duct network (centrelines of another office) as `REC_`/`Round D` blocks and fittings. Select the lines of one system, pick the fan / AHU end. `DuctLinePlanner`: bend arcs become corners, hop arcs (collinear legs) and splines become chords; ends within the weld tolerance (default 100 mm) join and an end on a segment splits it (tee), only within one group (tagged system, else layer); tree from the root (loops and unconnected parts reported); a run goes straight through tees, turns at single-child nodes, follows the larger side at a bullhead; a square branch starts with a tap on the incoming duct's side wall (lead-in toward the root), an angled one starts free. Each run is solved with the `HVACDUCT` `RouteSolver` (HVACDUCT fitting settings); runs too short for their fittings are previewed red and left as lines. Sizes from `HVACNORM` tags (untagged: dialog size), layer by system (SA → `EIA_1 SUPPLY AIR`, RA, OA, EA, TA, KE, SE, PA, MA; else the dialog layer, imported from the template). Size source (dialog): tags / one fixed size / **calculate from the airflow** (phase A2, 01/12; `DuctLinePlanner.BuildNetwork` + `Layout`, `DuctNetworkSizing`, `TerminalReader`, `DuctSizingSettingsForm`, `DuctSizingUi`): terminal airflow from block name / block text / attribute, then nearby TEXT/MTEXT, then typed or bulk filled (CMH; L/s x3.6), `DuctSizer` per system preset, an edit table (hand sizes, Recalculate, Settings, Apply); the result replaces `Edge.Size`; optional `HVACAI_FLOW` xdata on the straight blocks and `WxH / n CMH` labels on the layer of the ducts (16/12). Single lines erased or kept with their size tag removed (no double count in `HVACQTO`). Headless-verified: copies of M-4-12~14 (48 networks, 89/89 runs) and M-4-10~11 (258/296 runs). Dialog, pick and preview need in-AutoCAD testing. |
| `HVACWATERSIZE` | `cad_addin/src/HvacWaterSize.cs` (command, `WaterSizeOperation`), `WaterSizingUi.cs`, `WaterSizeSettingsForm.cs`, `WaterNetworkCore.cs` (AutoCAD-free), `WaterSizingCore.cs`, `TerminalReader.cs` (`ReadWater`), `PipeDrawingLibrary.cs` (`ApplyLayers`) | Phase B2 of `docs/SIZING_REVIEW_PLAN.md` (01/12): sizes a drawn single-line chilled (CHWS/CHWR), condenser (CWS/CWR) or hot (HWS/HWR) water network without moving any geometry. Select the LINEs/LWPOLYLINEs of one network (pickfirst or a new selection), pick the plant end (nearest node of the welded `PipeNetwork`); the network becomes a tree of segments (between free ends and joints of 3+ pipes, corners pass; loops and unreached parts are left alone and reported). Settings dialog (pipe type, delta T 5 K, COP 5 for condenser heat rejection kW x (1 + 1/COP), diversity 1.0, smallest size DN20, up to DN50 v <= 1.2 m/s, above DN50 400 Pa/m and 3 m/s, kW for terminals with no reading, labels), then the table: terminals T1.. (source, kW typed as `2.2`, `15 kW`, `6.3 LPM`, `1.5 m3/h`, Fill), segments S1.. (S1 next to the plant: kW, m3/h, auto size, size typed by hand with a pencil mark, v, Pa/m, note), warnings, Settings / Recalculate / Apply / Cancel; a selected row lights up in the drawing. Terminal loads (`TerminalReader.ReadWater`, leaves only): block name (`Water-FCU 2.2 KW`), text in the block definition or attributes (`15 kw`, `6.32 LPM`; air units are ignored), `HVACAI_PLACED` xdata, an `HVAC-NAME OF EQUIPMENTS` label within 1500 mm, TEXT/MTEXT within 600 mm. `WaterSizer.SizeTree` (Schedule 40, Darcy-Weisbach + Colebrook; never smaller toward the plant). Apply: layers `EIA_1 <type> DN<n>` imported from the template (CWS/CWR/HWS/HWR created as `HVACPIPESIZE` does), each curve cut once at every size change (`PipeRunFinder.PlanSplits` per size, merged by `MultiLayerSplit`) and its pieces moved by `PipeDrawingLibrary.ApplyLayers`, one undo group; Cancel writes nothing; optional labels `DN80 / 18.4 m3/h` (TEXT on `EIA_1 PIPE ANNOTATIONS`, tag `HVACAI_WATERLABEL`). Supply and return get the same sizes by running it twice. `HVACQTO` reads the new layers as steel rows unchanged. No AI bridge tool yet (phase E). Headless-verified on both CADs (`watersize`); dialogs, pick and preview need in-CAD tests (`docs/MANUAL_TESTS.md` T59-T60). |
| `HVACDUCTCHECK` | `cad_addin/src/HvacDuctCheck.cs` (command, `DuctCheckOperation`), `DuctSizingCore.cs` (`DuctChecker`, AutoCAD-free) | Phase E of `docs/SIZING_REVIEW_PLAN.md` (01/12), read-only. Select the duct blocks (`REC_WxH` / `Round D`) of one network (pickfirst or a new selection of `INSERT`s). The airflow of each duct is its `HVACAI_FLOW` xdata (CMH, written by `HVACDUCTLINE` calculate mode); ducts with no tag take one typed airflow (`3600`, `250 L/s`; Enter = unknown). The preset is the system of the ducts' layers (`EIA_1 SUPPLY AIR` -> SA ...; the last calculate-mode preset otherwise) with the remembered limits of `HVACDUCTSIZE.settings`. `DuctChecker.Check`: role from the airflow (a duct with at least half of the largest flow in the selection is main, else branch), then `DuctSizer.Evaluate` gives v and Pa/m; status Over (v over the cap of the role, or Pa/m over R when the preset uses R), Warning (v or Pa/m from 90 % of its limit, or aspect ratio over its limit), Ok, NoFlow. Prints the preset, one line per duct (`500x400  3.0 m  3600 CMH  5.0 m/s  0.61 Pa/m  ok`, at most 60) and a total, and shows transient colours (green / yellow / red / grey) until Enter (test mode does not wait). Writes nothing. Core checks: `tests/DuctCoreTests/DuctSizingTests.cs`; scenario `ductcheck`. |
| `HVACNORM` | `cad_addin/src/HvacNorm.cs` (command, `NormOperation`), `ProposalConfirm.cs`, `NormCore.cs`, `NormExchange.cs`, `NormWriter.cs`, `NormForm.cs`, `SizeTagCore.cs`; back end `mep_normalize.py` | Normalises the pipes and single-line ducts of another office's drawing. Selection → DXF snapshot (with a snapshot-handle → drawing-object map) → `mep_normalize.py` with the saved project map (`%LOCALAPPDATA%\HvacAiCad\mep_maps\`, shared with the `mep_map` MCP tool) or a proposal → dialog (system per layer, map name, lowest confidence applied, fixes) → rerun if the map changed → preview (green moved, cyan tagged, red erased, magenta override reset, grey no size, yellow circle gap) → Yes, one undo group: duplicates erased, overrides reset to ByLayer, curves cut at size changes (`GetSplitCurves`), BOQ-material pipes moved to existing EIA_1 layers (imported from the template, never invented), others tagged with xdata `HVACAI_PIPE` / `HVACAI_DUCT` (see `SizeTagCore.cs`). Single-line ducts are only tagged, never moved (`HVACDUCTLINE` draws them). Writer verified headless on 2021/2024 and on copies of tender drawings; dialog and preview need in-AutoCAD testing. |
| `HVACCOUNT` | `cad_addin/src/TQO.cs` | Totals `Line` and `Polyline` lengths on layers that start with `!` and contain `x` (case-insensitive). |
| `HVACDUCT` | `cad_addin/src/HvacDuctDraw.cs`, `DuctRouteSession.cs`, `DuctDrawForm.cs`, `DuctBlockLibrary.cs`, `DuctGeometryCore.cs` | Draws duct runs as `REC_WxH`/`Round D` dynamic blocks on a template system layer (`Next point or [Size/Undo] <length>:` loop with `PointMonitor` preview). Continues from a duct end, branches with a tap from a side wall, and generates elbows, transitions and taps as polylines tagged `HVACAI_FITTING`, shortening `Distance3` by the takeups. Missing sizes are imported or cloned from the template. Fitting formulas (SMACNA-based) are in `docs/COMMAND_SPECS.md`. Partly tested in AutoCAD. |
| `HVACDUCTALIGN` | `cad_addin/src/HvacDuctAlign.cs`, `DuctAligner.cs` | Revit-style Align: pick a reference edge (nested in a duct or a plain curve), then a parallel duct edge, which is moved to be collinear (`Multiple` keeps the reference). Coaxial facing ducts are joined without asking (merged, resized, or with an eccentric transition); an end face at right angles to a side wall gets a tap. |
| `HVACPIPESIZE` | `cad_addin/src/HvacPipeSize.cs`, `PipeDrawingLibrary.cs`, `PipeSizeForm.cs` | Pick a LINE/LWPOLYLINE; finds the pipe run (corners pass, T nodes and layer changes stop it), highlights it, and moves it to the chosen type and size layer by cutting curves with `GetSplitCurves`. Needs in-AutoCAD acceptance testing. |
| `HVACREFRIG` | `cad_addin/src/HvacRefrig.cs`, `RefrigWriter.cs`, `RefrigSettingsForm.cs`, `NetworkTopologyCore.cs`, `RefrigSizingCore.cs`, `RefrigCapacityReader.cs`, `RefrigSizeWriter.cs`, `RefrigSizingUi.cs`, `SizingForm.cs` | Cleans a rough refrigerant LINE/LWPOLYLINE network (weld, orthogonalise, collapse jogs, merge collinear nodes; pipe ends never move), previews it, and inserts `Branch Connection (1)` refnets. With "Size pipes" on (default) it then sizes the pipes by the Daikin VRV IV tables: it reads each indoor unit's capacity (xdata of an earlier run, a block name with `x kW`, or an `HVAC-NAME OF EQUIPMENTS` label), shows `SizingForm`, and on Apply puts each segment on its `EIA_1 RP` layer, stores the capacity xdata and writes `%%C<gas>/<liquid>` labels (text height is a setting, default 150 mm). Cancel in the dialog writes nothing. Outdoor units (`docs/PIPE_ODU_PLAN.md`, 29/12): a pipe end or the root on an `ODU-n HP` block (within the weld tolerance; module HP of `HVACAI_ODU`, else the name) takes its HP, editable in the dialog (HP list on that row; the root has its own row). A pipe with only outdoor units on one side is sized by the sum of their HP (`VrvTables.MainByHp`); "Auto" HP is that sum, a HP chosen in the header wins for the main pipe and the ratio of the picked network. The joints of the modules get no refnet but a kit name (`BHFQ22P1007` for 2 modules, `BHFQ22P1517` for 3, none above 3); above 42 HP a note says the size is unconfirmed. Separate lines whose ends are outdoor units plus one free end (a roof plan) are sized in the same run, each by its own HP. Indoor units on both sides of the outdoor units, or a root that is not on the outdoor unit: a warning and no automatic size (Apply waits for sizes set by hand). Local outdoor units (`OU-NIV`, `OU-HP`, `OU-n BTUH`): a warning only. No `HVACAI_UNIT` goes on a pipe of an outdoor unit. Needs in-AutoCAD acceptance testing (T163-T166). |
| `HVACDRAIN` | `cad_addin/src/HvacDrain.cs`, `DrainWriter.cs`, `DrainSizingUi.cs`, `DrainSettingsForm.cs`, `DrainSettingsCore.cs`, `DrainNetworkCore.cs`, `DrainGeometryCore.cs`, `DrainSizingCore.cs`, `DrainPlanCore.cs` | Straightens a rough condensate LINE/LWPOLYLINE network with the HVACREFRIG cleaner (no refnets), builds the tree toward the picked drain point, cuts 90 degree bends and right-angle T joints with 45 degree pieces (300 mm slant, the branch lands downstream of the T), sizes each pipe from the indoor-unit kW (Daikin Si39: D27 for one unit below 22 kW, D34 to D110 by total kW and slope, never smaller toward the drain) in the shared `SizingForm`, and writes the pipes on their `EIA_1 Pipe condensated DN<n>` layers with `D<size>-<slope>%` labels. Since 29/12 (`docs/PIPE_ODU_PLAN.md`) one indoor unit of 22 kW or more (22.4 / 28 kW) goes by the table, D34 at least (the rule is in `DrainSizing.TableSize`, so it also holds for a floor with one unit in the drain risers of `HVACMEPRISER`), and an outdoor unit `ODU-n HP` at a pipe end counts as HP x 2.64 kW (`DrainSettings.KwPerHp`: 6 L/h per HP at the default factor, an ASSUMPTION), D34 at least. Needs in-AutoCAD acceptance testing (T167). |
| `HVACPOWERWIRE` | `cad_addin/src/HvacPowerWire.cs`, `PowerWireCore.cs`, `PowerWireWriter.cs`, `PowerWireSettingsForm.cs` | Redraws a rough trunk-and-branch tree of LINEs/LWPOLYLINEs as the indoor-unit series power wire: cleans it with the HVACREFRIG cleaner (no refnets), builds the tree from the picked supply end, replaces each branch junction by a hook (drop to the unit, 45 degree slant of 300 mm, rise back to the trunk) in series order, ends the last unit with only its drop leg, keeps a plain drop (circled, warned) where a hook does not fit, and writes one polyline per wire on `EIA_5 SUPPLY WIRE` (or `EIA_5 SIGNAL WIRE`) with optional `2x1.5 MM2` cable text beside each rise leg. Needs in-AutoCAD acceptance testing. |
| `HVACCTRLWIRE` | `cad_addin/src/HvacCtrlWire.cs`, `ControlWireCore.cs`, `ControlWireWriter.cs`, `ControlWireSettingsForm.cs` | Draws control wires from a thermostat to many indoor units from one template LINE/LWPOLYLINE route: each other selected unit gets its own polyline on `EIA_5 CONTROL WIRE`, parallel to the template at k x 150 mm (the wire that leaves first is outermost, so none cross), starting at its own offset position at the thermostat end, then leaving perpendicular at the route point nearest the unit's terminal point (the template unit's terminal carried onto units of the same block, else the insertion point). Optional `2x0.75 MM2` cable text beside each exit leg. Straight segments only (arcs refused). Needs in-AutoCAD acceptance testing. |

| `HVACROOMS` | `cad_addin/src/HvacRooms.cs`, `RoomsCore.cs`, `RoomsExchange.cs`, `RoomsWriter.cs` (`WriteDrafts`, `CommitDrafts`), `RoomsSettingsForm.cs`; back end `arch_rooms.py` | Semi-automatic room finding. The user window/crossing-selects one floor plan and ticks the wall layers (walls, columns, glass, doors, facade; suggested by name, remembered). The selection is `WblockCloneObjects`-copied to a DXF snapshot in `%TEMP%\HvacAiCadAddin\rooms\<time>\` with `request.json`, and `arch_rooms.py` runs as a separate `python.exe` process (repo `venv` by default; never inside AutoCAD). Python nodes and polygonizes the wall curves after replacing door swing arcs by chords, bridging facing wall-end caps up to 1800 mm and snapping 50 mm gaps; faces narrower than 400 mm (wall cavities) or under 1 m² are dropped; small faces with an X of two diagonals, or a HKT/gen/shaft text, are shafts. Since phase C1 (30/11) the default is the review window (`HVACREVIEW`, next row): the rooms are written as drafts on `HVAC-ROOM-DRAFT` and Commit writes the same result as the old Yes (the dialog's "Quick" option, `RoomsSettings.Review`, keeps the Yes/No path: transient preview, then Yes). The result is closed LWPOLYLINEs on `HVAC-ROOM` (shafts colour 6) and MText "name / area m²" on `HVAC-ROOM-TEXT`, xdata `HVACAI_ROOM`, one undo group; a rerun erases earlier tagged rooms inside the area first. A run that finds drafts asks `[Continue review/Discard and find again]`. Lines on `HVAC-ROOM-SPLIT` always count as walls (to split open spaces). Since phase C3 (30/11) `rooms.json` also lists the closed openings (`bridges`, at most 500) and `x_mark` per room, and the drafts are written together with a review context (xrecord `HVACAI_ROOMREVIEW` in the named objects dictionary: wall layers, thresholds, bridges, each draft's handle/id/kind/name/shape key/X mark), used by the review window (next row). Pipeline verified headless in AutoCAD 2024 `accoreconsole`; dialog, preview and picking need in-AutoCAD testing. |

| `HVACLOAD` | `cad_addin/src/HvacLoad.cs`, `LoadCore.cs`, `LoadWriter.cs`, `LoadSettingsForm.cs`; back end `heat_load.py` + `heat_load_table.json` | Area-based cooling load (user decision: area × W/m² by room type × safety factor, no detailed method). Reads `HVAC-ROOM` polylines; Python classifies each room from its name (WC, storage, technical, stair, balcony, shaft are not cooled) and computes kW; a grid dialog lets the user change types and W/m² (optionally saved back to the table); Python recomputes with the overrides. Writes xdata `HVACAI_LOAD` [1000 type][1040 W/m²][1040 kW][1040 safety] on each room, adds/replaces a "x.x kW" line in the room label, and writes `<drawing>_HVACLOAD.csv`. One undo group. Not yet tested by hand (`docs/MANUAL_TESTS.md` T26). |
| `HVACPLACEUNITS` | `cad_addin/src/HvacPlaceUnits.cs`, `UnitPlacementCore.cs`, `UnitPlacementWriter.cs`, `UnitPlacementForm.cs` | Chooses Daikin VRV cassettes per room from `HVACAI_LOAD` (smallest index covering the load within a 3% tolerance; above the largest allowed, default 16 kW, splits into equal units, max 6) and places them inside the room (pole of inaccessibility for one, slabs along the long axis for several; 600 mm wall clearance, 300 mm between units; rotation = dominant wall direction). Template blocks `FCU-CAS-<kW> kW` (indices 25-140; no 2.2/8.0 kW in the template; body 950 square; since F0 (06/12, the user's new blocks) base point at the middle of the body's -X edge (the pipe connection), body x 0..950, y -475..475, centre (475,0); the footprint is read from the block definition in the drawing (closed polyline of largest area, so drawings with the old definition still place right), the catalog value only as fallback) on `EIA_1 MECHANICAL EQUIPMENT`, imported via `TemplateSource` or drawn as a fallback. Tags `HVACAI_PLACED` [1000 room id][1071 index][1040 kW][1070 n][1070 of]; a rerun replaces units of the same rooms. Writer verified headless; dialog and preview not. |
| `HVACROUTEDRAFT` | `cad_addin/src/HvacRouteDraft.cs`, `RouteDraftCore.cs`, `RouteDraftWriter.cs`, `RouteDraftForm.cs` | Draws rough orthogonal trees from selected unit blocks to a picked target or the nearest `HVAC-ROOM` shaft (`[Shaft]`), on `HVAC-DRAFT-REFRIG`/`-DRAIN`/`-POWER` with xdata `HVACAI_DRAFT`, for the user to run `HVACREFRIG`/`HVACDRAIN`/`HVACPOWERWIRE` on. Leaves end at the unit's refrigerant / drain port: insertion + R(rot)·S(scale, mirroring)·offset per block-name pattern. The `FCU-CAS`/`IU-CAS` defaults (since F0, 06/12) put the refrigerant and the drain port at the insertion point (the pipe connection in the middle of the body's -X edge), leaving -X; the power wire and unknown blocks use the insertion point. The dialog button "Pick ports from a unit..." (03/12) keeps the dialog values, closes it and runs `RouteDraftOperation.PickPorts`: select a unit block, pick the refrigerant port and a point in the direction the pipe leaves (Enter = none), the drain port (Enter = same point and direction as refrigerant) and its direction; the points become block coordinates (`RoutePorts.FromWorld`, the inverse of the transform above, direction snapped to ±X/±Y of the block) in a rule whose pattern is the exact block name (dynamic definition name), replacing a row of the same name (case-insensitive) or appended (`RoutePorts.Upsert`), so it beats a family row like `FCU-CAS`; Esc leaves the rules unchanged; the dialog then reopens (OK saves). Default mode "corridor" when rooms exist: Dijkstra on a cost grid (200 mm, coarsened to 120000 cells; corridor/shaft 1, room 5, outside 3, wall crossing 2, bend 2; corridors = `HVACAI_LOAD` type lobby or names hành lang/sảnh/corridor/lobby/hall), grown from a ≥1500 mm target stub, no 4-way joints, branch starts kept ~2 m apart for refnets. Units in one room often chain inside the room. Older modes (best of trunk-and-branches and rectilinear Prim) remain and are the fallback without rooms. Outputs pass `RefrigCleaner`/`NetworkTopologyBuilder` in tests (about 120 ms for 30 units). |
| `HVACPLACEODU` | `cad_addin/src/HvacPlaceOdu.cs`, `OduCore.cs`, `OduWriter.cs`, `OduForm.cs` | Selects the indoor units of one VRV system (capacity from `HVACAI_PLACED`, a `n kW` block name or the `HVAC-NAME OF EQUIPMENTS` attribute), sums the Daikin indices and picks the outdoor HP: an even size 6-60 HP, by default the smallest whose index (HP x 25) covers the total, ratio 50-130%; the kW sum of the indoor units and the catalogue kW (`VrvTables.OduKw`) are shown for information only. Above 60 HP (index 1500) it prints a balanced split proposal instead of splitting. Template blocks `ODU-6 HP`…`ODU-24 HP` (nearest used with a warning; base point mid top edge) on `EIA_1 MECHANICAL EQUIPMENT`; above 24 HP the system is 2-3 of them side by side, 200 mm apart (`OduCombinations`, e.g. 40 = 20+20, 50 = 20+18+12; base point mid top edge of the whole cluster), so `HVACQTO` counts the real modules. One label `ODU-40 HP (20+20)` right of the last module on `EIA_1 MECHANICAL EQUIPMENT ANNOTATIONS` (`HVACAI_ODULABEL` [1000 system id]). User picks the point (`Rotate90` turns the cluster); xdata `HVACAI_ODU` on every module [1070 system HP][1071 ODU index][1071 indoor index][1040 ratio %][1070 units][1070 module HP][1070 module number][1070 module count][1000 system id = handle of the first module]; `Replace` by any module swaps the whole system and its label. A copy made in CAD keeps the system id, so `OduReplace` takes only the parts at their expected place (within 3000 mm) that belong to the picked cluster and notes what it did not find. A kW that is not nominal is rounded up to the next index (3 % tolerance, `VrvTables.CoveringIndex`; shared with HVACREFRIG, HVACRISER and the HVACDRAIN tag); above the largest index (250) it is counted as 250 with a warning. |
| `HVACAIBRIDGE` | `cad_addin/src/HvacAiBridge.cs`, `BridgeCore.cs`, `BridgePipeServer.cs`, `BridgeHandlers.cs` | AI bridge (Phase 2 steps 3-4, `docs/PHASE2_PLAN.md`; the MCP side is `aitools/cad_tools.py`). `[Start/Stop/Status/Autostart]`: Start opens `\\.\pipe\HvacAiCad-<pid>` (current user only) and writes `%LOCALAPPDATA%\HvacAiCad\bridge\sessions\<pid>.json`; Stop closes it and removes the file (also on quit). Autostart (remembered in `%APPDATA%\HvacAiCadAddin\HVACAIBRIDGE.settings`, default off) starts it when the add-in loads (`HvacAiExtension`). Dispatcher on `Application.Idle` plus a 250 ms main-thread timer: takes a request only when CMDACTIVE is 0 and the editor is quiescent; refuses with `no_document` / `document_changed` (`expect_drawing`) / `nothing_selected` (pickfirst only: `SelectImplied`, else the copy kept from `ImpliedSelectionChanged`; never `GetSelection`). Read tools `cad_drawing_info`, `cad_selection` (`snapshot=true`: DXF + `handles.json` in `%LOCALAPPDATA%\HvacAiCad\work\bridge\<id>\`) and `cad_tagged` (rooms/loads/units/odu/risers/drafts/norm_tags) run under `LockDocument` with no undo step; `cad_result` is answered on the pipe thread. Every request is a line in `bridge\log\<date>.jsonl`. `numbers_only` drops free text (drawing, block, room/floor names); layer names stay. `HVACAI_BRIDGE_HOME` replaces `%LOCALAPPDATA%\HvacAiCad` (tests); in test mode without it the home is `<HVACAI_TEST_WORK>\bridge-home`. Command tools (step 4): `apply_norm`, `propose_ductline`, `export_boq` (see `HVACAIRUN`); `cad_selection(snapshot=true)` also writes `snapshot.json` (drawing, pid). Test mode only: hidden `_Replay <requests.jsonl> <responses.jsonl>` and `_Serve <s>` run requests inside the command, plus the tools `test_confirm` and `test_review` (ends the open room review as the user would: action commit / cancel press the window's buttons, erase erases the drafts). Phase C2: a request can leave a REVIEW open (`apply_rooms` with `review`); the hub then has `SucceedReview` (the request is done, the queue free, review state `review_open`) and `EndReview` (late end `committed` / `cancelled` / `abandoned`, first end wins, kept by `BridgeQueue.SetReview`, at most 16, written to the request log as an event `review_end` of the same id), and `cad_result` of that id answers `state` = the review state (`final` = the result it returned, `review` = the data of the end). Headless-verified in AutoCAD 2021 accoreconsole (also end to end through the stdio MCP server on copies of real drawings, `run-e2e-real.ps1`); the Idle path in a real AutoCAD needs manual testing (`docs/MANUAL_TESTS.md` part 1). User guide: `docs/AI_BRIDGE_GUIDE.md`. |
| `HVACAIRUN` | `cad_addin/src/HvacAiBridge.cs` | Hidden (`NoHistory`, `UsePickSet`): the bridge sends `_.HVACAIRUN ` with `SendStringToExecute` to run a command tool (prompts, preview, Yes/No, one undo group) in command context; it re-checks the drawing and the pickfirst set. A request whose HVACAIRUN does not start within 5 s ends with `failed`. Typed by hand it does nothing. It runs the proposals of `BridgeHandlers.cs` (step 4): `apply_norm` (the MCP tool `propose_norm` sends it after running `mep_normalize.py` on a `cad_selection` snapshot; refuses a snapshot of another drawing or CAD session via `snapshot.json`), `propose_ductline` (asks "Pick the start of the network (the fan / AHU end)", then preview + Yes/No) and `export_boq` (aggregates first, then the CAD Save dialog every time; Cancel = answer `cancelled`). Phase E (01/12): `propose_ductline` takes `size_mode` (`tags` default = unchanged, `fixed`, `calculate`), and with `calculate` also `preset`, `fill_cmh`, `terminals` [{point, cmh}]: after the pick the A2 airflow and size table opens in CAD for the user (stage `waiting_user_table`; the settings dialog is skipped, the table's Settings button still opens it), who edits and Applies or Cancels (`cancelled`), then the preview + Yes/No; the AI terminals replace the readings of the terminals within 500 mm (`TerminalMatch`), the rest are listed as `unmatched_terminals`; the reply adds `sizing` (preset, terminals, the sizes applied). `propose_water_sizes` (new tool, args `pipe_type`, `plant_end` pick / point + `plant_point`, `terminals` [{point, kw}], `fill_kw`, `delta_t`, `cop`, `diversity`, `min_dn`): `WaterSizeOperation.ReadSources` / `BuildNetwork` on the pickfirst lines, the B2 table opens for the user, Apply writes the DN layers (`WaterSizeOperation.Write`), answer `applied` / `cancelled` / `esc` with the size summary. Step 6 (30/11): `apply_rooms` (after `propose_rooms` ran `arch_rooms.py` in the MCP server on a snapshot: preview + Yes/No, `RoomsWriter`, earlier rooms inside the snapshot's bbox replaced), `apply_loads` (after `propose_loads` ran heat_load: rooms by drawing handle, table on the command line + Yes/No, `LoadWriter` + CSV as HVACLOAD), `propose_units` (selected room outlines with a load; the dialog's default choice) and `propose_routes` (selected unit blocks; target `pick` asks `Pick the riser or outdoor-unit connection point or [Shaft]`, `shaft` = the nearest shaft, or a point; 03/12 `pick_ports` = `none` default | `missing` | `all`, port mode only (with `insertion` ignored, `pick_ports_note`): before the target, per selected model in block-name order (missing = no `RoutePorts.Find` rule) one unit is highlighted (the other units unhighlighted), "Ports of <name>:" and `RouteDraftOperation.PickPorts` with that block preset; a picked rule is upserted into the STORED settings and saved at once (kept after No), and into this run's settings; Esc skips the model; the reply adds `ports` [{block, source picked / rule (+ `pattern`) / insertion, refrig / drain [x, y, dir] block coordinates or null}], also on `esc` / `nothing_to_do`). Settings = the command's remembered values (test mode: defaults) with the AI's fields over them, never saved; no dialog is shown. One undo group each. Phase C2 (30/11): `apply_rooms` with `review: true` (the Python tool `propose_rooms` sends it by default; absent or false = the Yes/No above) does not ask Yes/No: it refuses when drafts of an earlier review are still on `HVAC-ROOM-DRAFT` (`failed`, "A room review is still open ... Commit or Cancel"), writes the drafts (`RoomsOperation.WriteDrafts`, this command's undo group), opens the review window (`OpenReviewWindow`; a window that cannot open is reported as `window_error`, the drafts stay for `HVACREVIEW`), registers `ReviewApp.Watch` for the request id and answers AT ONCE `answer: review_open` with `review_id` (= the request id), `drafts`, `flagged_rows`, `window` (palette / form / none), the room rows and a message; the queue is free while the user reviews. The end is recorded when it happens: Commit that wrote rooms = `committed` {written {rooms, replaced_earlier, layer, label_layer}, left_as_drafts, undo}; Cancel = `cancelled` {drafts_erased}; the drafts gone (`E` / `U` / every row deleted, seen by the window's timer or by the dispatcher's `PollReview`), the drawing closed, or `HVACROOMS` Discard = `abandoned` {reason}. Closing the window with [x] is not an end. Test mode: `HVACAI_TEST_ANSWER=yes/no/esc` (the review driver then commits / cancels right after the request answered), and `cancel` for the Save dialog; `test_confirm`, `test_review`. Phase D2 (01/12, `docs/SIZING_REVIEW_PLAN.md` section 10): `propose_load_units` (args `safety_factor` 0.5-3, `max_kw`, `max_units`, `clearance`, `tolerance_pct`, all optional, never saved) works like `apply_rooms` with `review`: refuses with `failed` ("A loads and units review is still open ...") while rooms carry `HVACAI_LOADDRAFT`, reads the pickfirst room outlines (`nothing_to_do` when none), runs `LoadUnitsOperation.Begin` + `OpenWindow`, registers `LoadUnitsApp.Watch` and answers AT ONCE `review_open` (`review_id`, `kind: load_units`, `rooms`, `cooled`, `drafts`, `total_kw`, `safety_factor`, `flagged_rows`, `table_is_placeholder`, `window`, `items`); the end is `committed` {written {rooms, units, replaced_earlier, total_kw, skipped_rooms, unit_layer, csv_file}, undo} / `cancelled` {drafts_erased} / `abandoned` {reason} (also `HVACLOADUNITS` Discard, drafts gone, drawing closed); the dispatcher polls both review apps; `test_review` takes `kind: load_units`. |
| `HVACRISER` | `cad_addin/src/HvacRiser.cs`, `RiserCore.cs`, `RiserWriter.cs` | Multi-floor refrigerant riser: per floor (farthest from the ODU first) the user selects that floor's units, picks its riser point (or `[Shaft]`) and names it; then picks the ODU or types its HP. Cumulative index per riser segment, sizes from `VrvTables.BetweenRefnets` capped by the main pipe (`MainByHp`, up-size asked when the estimated 90 m equivalent length is reached; floor height 3600 mm assumed, settable), refnets `FirstKit`/`LaterKit`. Writes circle + MText markers on `HVAC-RISER` at each floor and a schedule Table, xdata `HVACAI_RISER`; rerun with the same riser name replaces. Each floor's horizontal network is then run through HVACREFRIG with its root at that floor's riser point. |
| `HVACREVIEW` | `cad_addin/src/HvacReview.cs` (commands, `ReviewApp` window controller, `ReviewTestDriver`), `RoomsReview.cs` (`RoomsReviewSession`), `ReviewCore.cs`, `ReviewHost.cs`, `ReviewPalette.cs`, `RoomsWriter.cs`, `ReviewRuntimeTest.cs` | Room review window, phase C1 of `docs/SIZING_REVIEW_PLAN.md` (30/11). `HVACROOMS` writes its rooms as DRAFTS: closed LWPOLYLINEs on `HVAC-ROOM-DRAFT` (colour 3, not plotted; shafts colour 6) tagged `HVACAI_ROOMDRAFT` [id][kind][name][source auto/user][label x, y][DT label m2][text height][region]. The drawing is the state; a palette (PaletteSet docked right, or the modeless form with `HVACAI_REVIEW_HOST=form`) is only a view: rows `#`, name, type, m2, warnings (`ReviewThresholds`: name missing, area differs from the `DT.` label by more than 15 %, over 150 m2, under 2 m2, shaft over 6 m2, outline crossing itself, outline without area), a filter, a summary line. Pointing at or selecting a row lights the outline up (thick yellow transient + faint hatch, `ClearHighlight`), a selected row is also the pickfirst set (grips), a double-click zooms (`SetCurrentView`), transient labels "name  m2" show on the drafts. Buttons Rename (or F2), Room / shaft, Delete, Refresh, Commit, Cancel; each write is queued and run as the hidden command `HVACREVIEWDO` (`SendStringToExecute("_.HVACREVIEWDO ")` only when `CMDACTIVE` is 0, so one undo group; the write buttons are grey while a command runs). Outlines are edited with the CAD's own tools; a closed polyline drawn on the draft layer is a new row `U<n>`. Database events only mark the session dirty; a 250 ms timer reloads it when the CAD is idle (so `E`, `U` and grips are followed); the window follows `DocumentActivated`, hides on [x] (drafts stay) and when the last draft is gone. Commit (`CommitDrafts`, one transaction): drafts become rooms in place (layer `HVAC-ROOM`, colour ByLayer or 6, `HVACAI_ROOM` tag, area recomputed from the outline with arcs, rounded 0.01), labels added, earlier rooms inside the searched area erased as before; invalid outlines stay drafts. Cancel erases the drafts. `HVACREVIEW` reopens the window for the active drawing. Reopen of committed rooms (`docs/REVIEW_REOPEN_PLAN.md`, 05-06/12): with a pickfirst set, or with no drafts and nothing selected after the prompt "Select committed rooms to reopen", `HVACREVIEW` moves the closed `HVAC-ROOM` polylines with `HVACAI_ROOM` IN PLACE to the draft layer (same handle, `HVACAI_ROOM` / `HVACAI_LOAD` kept, a snapshot in the review context, `RoomsWriter.ReopenRooms`); they join any drafts already there. Commit writes them back in place (old label replaced; when the outline changed the kW is recomputed with the kept W/m2 and safety factor and the message only warns "check its indoor units"; a reopened room left as a draft keeps its old label, `RoomsWriter.ReopenedLabels`); Cancel restores layer, vertices and bulges from the snapshot (also after the outline was erased or its vertex count changed) and erases only new drafts. "Recompute from walls" is unavailable for a reopen-only review (no wall layers). The bridge `propose_rooms(reopen=true)` (`apply_rooms` `reopen`) does the same on the pickfirst set and answers `review_open`; it is refused when nothing committed is selected or a room review is open. Scenarios `review_reopen`, `review_reopen_cancel`, `bridge_rooms_reopen`, `bridge_rooms_reopen_cancel`, `bridge_rooms_reopen_refused` (written 06/12, not run); manual T99-T101. Phase C3 (30/11): the openings Python closed are drawn as red dashes (transient LINEs, box "Show closed openings"); a shaft whose X mark is known to be absent is flagged "shaft without an X mark: check it"; "Recompute from walls" copies the objects of the searched area again (the draft tag's region, minus off/frozen layers and the command's own layers; `HVAC-ROOM-SPLIT` lines included) and reruns `arch_rooms.py` with the context's wall layers, keeping the rows the user added or changed (outline or kind; `ReviewMerge`) and replacing the others, except found rooms that lie on a kept row; a row only RENAMED (decision 30/11, plan Q18) takes the single found room that holds its inner point (`LabelPointOf`, at least 100 mm from every found outline) with its id and name, else it is kept and flagged "name not carried ..." (kept in the context); a found room that partly overlaps a kept row is added, and any two rows sharing more than 0.5 m2 and 2 % of the smaller are both flagged "overlaps room <id>" (`ReviewModel.FlagsOf`, Q19; scenario `rooms_review_carry`); "Add room..." asks `Pick a point inside the room to add or [Polyline] <done>`: a point runs the CAD's `-BOUNDARY` through `Editor.Command` (what it makes is erased, the outline holding the point becomes a user draft), `Polyline` copies a closed LWPOLYLINE of another layer. Commit of every draft and Cancel remove the context. accoreconsole has NO BOUNDARY command (`-BOUNDARY` ends at once), so the traced room is only checked in a real CAD (ZWCAD palette suite, not yet run; `docs/MANUAL_TESTS.md` T48, T51). Test ops `add_boundary`, `add_from_polyline`, `draw_split`, `recompute`. Verified on AutoCAD 2021 (machine PC): `ReviewC3Tests` 133 checks x 3 locales, scenario `rooms_review_walls` 20 checks, `HVACREVIEWTEST` 51 checks; ZWCAD not yet. The bridge `apply_rooms` with `review: true` (C2) writes the same drafts and opens this window (see `HVACAIRUN`); without it the Yes/No path is unchanged. `ReviewApp` has a one-shot `Watch` that is told how the review ends (`ReviewEnd`: Commit that wrote rooms, Cancel, the drafts gone, the drawing closed, `HVACROOMS` Discard). Test mode: `HVACAI_TEST_ANSWER` yes = commit at once, no/esc = cancel; `HVACAI_TEST_REVIEW` = a JSON file of operations (`rename`, `shaft`, `set_type`, `delete`, `add_polyline`, `move_vertex`, then `commit`/`cancel`) run inside `HVACROOMS`, through the real palette controls where the host has a window; `HVACAI_ROOMS_REVIEW=quick` selects the Yes/No path; `HVACREVIEWTEST` (test mode only) runs the runtime checks R1-R8 and the queued Commit / Cancel / U paths. Verified: `ReviewCore` 137 checks x 3 locales, scripted scenarios on both CADs (28 scenarios after C1; 192 checks on AutoCAD 2023, 184 on ZWCAD; dumps identical; 31 scenarios after C2: 429 checks on AutoCAD 2023 with the ZWCAD compare, 200 on ZWCAD), the runtime checks on ZWCAD (palette and form) and headless on AutoCAD 2023; the real mouse (hover, R2), grips, typing after a click (R9), PEDIT and a palette in a real AutoCAD window need manual testing (`docs/MANUAL_TESTS.md` T41-T44). |
| `HVACLOADUNITS` | `cad_addin/src/HvacLoadUnits.cs` (command), `LoadUnitsCore.cs` (AutoCAD-free: rows, edits, actions, warnings, tags, test script), `LoadUnitsReview.cs` (`LoadUnitsEnvironment`, `LoadUnitsSession`, `LoadUnitsOperation`, `LoadUnitsApp`, `LoadUnitsTestDriver`), `ReviewPalette.cs` (`LoadUnitsPalette`), `ReviewHost.cs`, `UnitPlacementWriter.cs`, `LoadCore.cs` (`Classify`, `RoomLoad`), `heat_load.py` (`w_per_m2_override`) | Loads and indoor units in one review window, phase D1 of `docs/SIZING_REVIEW_PLAN.md` (01/12; `HVACLOAD` and `HVACPLACEUNITS` are unchanged). Select `HVAC-ROOM` outlines (pickfirst, or `All` at the prompt); `heat_load.py` runs as in `HVACLOAD` (types by name, the PLACEHOLDER W/m2, safety factor of the remembered `HVACLOAD` settings); `UnitSelector.Choose` (what `HVACPLACEUNITS`'s dialog chooses as it opens) picks the model and `UnitPlacer` places the units as DRAFTS in one undo group: real `FCU-CAS-n kW` blocks on the unit layer tagged `HVACAI_UNITDRAFT` ([room id][index][kW][n][of][x][y][rotation when placed][room outline handle]); each room outline gets `HVACAI_LOADDRAFT` ([type][W/m2 override or -1][safety][flags 1 type set by the user, 2 skipped][pinned index][pinned number]). The drawing is the state; the palette ("HVAC: review loads and units", its own palette id, so it can be open beside the room review) has one row per room: `Room`, `Type` (list of the table's types and `auto`), `m2`, `W/m2` (bold = typed by the user; `-` when the type is not cooled), `kW`, `Model` (list, `Auto` = the program's), `n`, `Units` ("2 x 16.0 kW"), `Warnings` (Vietnamese: units smaller than the load, units differ from the choice, skipped, cooled but no unit); the PLACEHOLDER note and the summary on top ("4 rooms, 39.4 kW, 3 units"), `Safety factor` + `Set`, buttons `Zoom`, `Auto model`, `Skip / include room`, `Reset units`, `Refresh`, `Commit`, `Cancel`. Pointing at or selecting a row lights the room outline AND the bodies of its units (transients), a selected row is also the pickfirst set (room + units), a double click zooms. An edit (cell, button) is planned by `LoadUnitsModel.Plan`, recomputed in C# (`LoadCore.RoomLoad` = the formula of `heat_load.calculate`; `LoadCore.Classify` = `heat_load.classify`, tested against `tests/LoadCoreTests/classify_vectors.json` and Python) and run as the hidden command `HVACREVIEWDO` (one undo group): the tag, then what the units need (`UnitAction`: `Swap` = same number, another model, each block swapped where it stands; `Replace` = placed again; `Erase`; `Keep`). A unit the user MOVED or rotated (compared with the position stored in its draft tag) is never replaced without the user's say-so: the row keeps it, warns, and `Reset units` places the room's units again. A pinned model without a pinned number gets as many units as it needs (at most the settings' most units per room). Commit (hidden command, one undo group): `heat_load.py` once more with each row's type and `w_per_m2_override` and the safety factor, `LoadWriter` (`HVACAI_LOAD`, the kW line on the label, `<drawing>_HVACLOAD.csv`) as `HVACLOAD` writes them, earlier `HVACAI_PLACED` units of those rooms erased, the draft units retagged `HVACAI_PLACED` where they stand, the draft tags removed; rooms that were skipped get nothing; a Python failure writes nothing and leaves the review open. Cancel erases the draft units and tags. Drafts left in the drawing are found by the next `HVACLOADUNITS` (`[Continue review/Discard and select again]`). Test mode: `HVACAI_TEST_ANSWER` yes / no, or `HVACAI_TEST_REVIEW` = a JSON of ops (`set_type`, `set_wm2`, `set_safety`, `set_model`, `auto_model`, `skip`, `reset_units`, `move_unit`, then `commit` / `cancel`) driven through the window's own controls where the host has a window. Verified headless on AutoCAD 2023 (core 359 checks x 3 locales, 6 scenarios, `HVACREVIEWTEST` D1 steps); a Commit with no edit dumps byte-identical to `HVACLOAD` + `HVACPLACEUNITS` (`load_then_units`). The real mouse, grips and the palette in a real AutoCAD window need manual testing (`docs/MANUAL_TESTS.md` T52-T54). |

## `HVACQTO` classification

- Dynamic blocks with a positive `Distance3` and a size in the block name
  (`600x300`, `D250`, `Ø250`, `DN250`) are ducts. Three-dimension names and bare
  numbers are not sizes. Duct area is totalled per sheet thickness, using bands
  set in a dialog on each run. The largest side or the diameter picks the band.
- Other blocks are equipment. `ODU-n HP`, `FCU-CAS-n kW`, `Water Cooled Chiller -
  n RT`, and `HVAC-NAME OF EQUIPMENTS` labels titled `CHWP` or `CWP` get template
  wording. Everything else keeps its block name and CAD parameters.
- Unit-families output (U6, 03/12), read in `TakeoffReader` (`HvacQuantityTakeoff.cs`), worded in `TakeoffClassifier.DescribeEquipment`
  (`HvacQuantityTakeoffCore.cs`): indoor units of the nine `UnitCatalog.AllFamilies` (`TakeoffUnitInput`: family and kW from the
  block name, the shared local wall block `HVAC-WALL MOUNTED UNIT FOR SCHEMATIC` by the kW of its `HVACAI_PLACED` tag, else by its visibility
  state) as "Dàn lạnh VRV ... Inverter n kW" / "Dàn lạnh cục bộ ... n kW"; local outdoor plan views `OU-NIV` / `OU-HP` / `OU-<BTUH> BTUH`
  as "Dàn nóng ..." (rank before the indoor units); parts tagged `HVACAI_UNITPART` (`TakeoffUnitPartInput`: kind from the xdata, role from
  the layer): "Hộp gió cấp|hồi W x L x H mm", "Van điều chỉnh lưu lượng gió (VCD) [size]", "Miệng gió cấp|hồi <true name> [size from the
  `Visibility1` state, 600x600]". A `REC_` part is a duct by `Distance3` like any REC_ block (it is read before the equipment rules, so it is
  never an equipment row too). A flexible duct part (polyline) counts by its centre line, read from the rungs of the zigzag symbol (10/12, `FlexDuctCore.CentreLength`; before: the
  distance between the first and last vertex, which missed the bends;
  Distance3 / the single-line curve length of the other ducts are straight runs), one "Ống gió mềm cấp|hồi" row in metres in the
  other-pipes group (no size is known). Duct transition outlines (kind `duct`) are fittings, skipped like `HVACAI_FITTING` and counted
  with them. Review drafts (`HVACAI_UNITDRAFT`, `HVACAI_UNITPARTDRAFT`) are not counted and are reported ("Review drafts skipped";
  `skipped_drafts` in the `export_boq` answer). Checks: `HvacQtoCoreTests` (`EquipmentTests.UnitFamilies`), scenarios
  `qto_units_ducted`, `qto_units_wall`, `qto_units_local` (both CADs).
- If the selection has a pump label, `HVAC_PUMP` symbols are excluded so pumps are
  not counted twice.
- Curves are classified by layer, first match wins: `CHWS`/`CHWR`/`HWS`/`HWR`/
  `CWS`/`CWR` is steel, an `a/b` or `RP a-b` pair is copper, and `CONDENSATED` or a
  `D34`/`DN50` symbol is uPVC. Other layers are not exported and are reported on
  the command line. Curves tagged with the `HVACAI_FITTING` xdata app (fittings drawn
  by the duct commands) are skipped and only counted.
- A settings dialog before the takeoff asks for the contingency factor (default
  1.0), the thickness bands, and shaft risers (duct, steel, or condensate pipe,
  with size, height, and runs). It remembers the last values. Shaft rows are removed by
  selecting the row (click a text cell or the row header) and pressing Delete, by "Xóa dòng",
  or all at once by "Không có ống đứng"; an empty table is saved with no `shaft=` lines, so
  the next run starts empty (fix 01/12: the grid used to edit on click, so Delete never
  removed a row; manual test T64).
- Quantities are Excel formulas (`l1+l2+...`, `2*(W+H)*L`) multiplied by the
  factor cell `F6` on `DIEU HOA THONG GIO`. See `docs/COMMAND_SPECS.md` for details.
- Drawing units are assumed to be millimetres. Output is in metres and square
  metres.

## `HVACMEPRISER` (duct, water and drain risers; R2 of `docs/MEP_RISER_PLAN.md`, 02/12)

Files: `cad_addin/src/HvacMepRiser.cs` (command, `MepRiserOperation` = sizing / layout / demand reading without prompts, `MepRiserPrompts`, `MepRiserForm`, `MepRiserTestInput`), `MepRiserWriter.cs`, core `MepRiserCore.cs` (R1, AutoCAD-free). Flow: (1) `[Duct/Water/Drain]`, then `[Pair/Single]` (duct: SA + RA, each with its own A2 settings dialog; water: the supply + return of the dialog's service, the same sizes; drain: one riser, the stored `HVACDRAIN` slope and factor). (2) Per floor, farthest first: reference point (the same feature on each floor), name, optional selection for the demand: duct = the largest `HVACAI_FLOW` of the selected duct blocks, else the sum of the terminals' airflow (`TerminalReader`); water / drain = the kW or LPM of the selected units and texts (`TerminalReader.ReadWater`, `FlowText`). (3) Shaft on the first floor: optional closed outline (the corner snaps to its nearest vertex, the direction to an edge within 20 degrees, width / depth from the outline), the inner corner and a direction (`[Flip side]` without an outline). A shaft without outline has no size limit. Risers stand at the same place relative to each floor's reference point. (4) `MepRiserSizer` (every segment a main, cumulative from the farthest floor) and `MepRiserLayout.Place` (wall 50 mm, 100 mm for water; gap 50 / 100 / 50 mm duct / water / drain; a duct pair also caps the sides with `ApplyDuctCap`). A pair that does not fit gets a warning and a pick for the second riser's corner (same direction, no limit). Round ducts are not offered (REC-UP is rectangular). (5) Table (`MepRiserForm`): floors on the rows; height, demand (`15 kW`, `300 LPM`, airflow), drain units and the size per riser are editable (empty = calculated; typed sizes are marked); fit and warnings below; overlap with drawn `HVACAI_MEPRISER` blocks and between the new risers is a warning. (6) Schedule point, preview, Yes/No (`ProposalConfirm`), then one undo group.

Writer: per riser and floor one block on the system layer. Duct: `REC-UP` (dynamic; imported from the template) inserted at scale 1 (Y scale -1 when the shaft frame is mirrored) with rotation = the picked direction + 180, at the base point 100 mm diagonally off the duct's fixed corner (probed: fixed corner (-100, 100) from the base, `Distance2` grows toward local -X, `Distance1` toward local -Y, so base = near corner + (-100 along the width, +100 along the depth) and the duct stands 50 mm off both near walls); `Distance1` / `Distance2` are set after `AppendEntity`. Pipe: `c-sec` scaled uniformly to the outside diameter (`WaterPipeTable.OuterMm`, condensate OD) on `EIA_1 <type> DN<n>`. Layers: duct SA / RA / SE / EA (process) from `DuctLinePlanner.LayerForSystem`. Xdata `HVACAI_MEPRISER`: `[1000 system code][1000 size][1040 segment length mm][1070 floor index][1000 floor name][1000 riser id]` (ids `SA-1`, `CHWS-1`, `DRAIN-1`: the first number no riser of the drawing has). Labels `"<id> <size> (<cumulative>)"` per floor on `EIA_1 Airflow+velocity` / `EIA_1 PIPE ANNOTATIONS` / `EIA_1 GAS ANNOTATIONS` and a schedule (Table, else MText) on `HVAC-RISER`, both with xdata `HVACAI_MEPRISERTXT` `[id or SCHEDULE][floor]`.

Test mode (`HVACAI_TEST=1`): `HVACAI_TEST_SETTINGS\HVACMEPRISER.settings` replaces every pick (`kind=`, `pair=`, one `floor=name|refx|refy|height|demand|units|x1,y1,x2,y2` per floor, `shaft=x,y,angle,flip[,width,depth]`, `second=`, `schedule=`); the dialogs are accepted as usual. Scenarios `mepriser_duct`, `mepriser_water`, `mepriser_drain` (writer, xdata, `Distance1` / `Distance2`, `c-sec` scale, layers) on both CADs. Not covered automatically: the picks, the outline snapping, the real table, `REC-UP` grips (manual T65-T66).

## Additions not yet folded into the table above

Moved from the `CLAUDE.md` command table when it was cut to one sentence per command (04/12).

- Unit spacing (`docs/UNIT_SPACING_PLAN.md`, S1-S7, 05/12): four settings `wall_mm` (minimum distance to every wall: non-ducted body edge, ducted nearest diffuser EDGE; defaults wall units 0, other non-ducted 2000, ducted none so `offset_mm` stays; `offset_mm` is an alias; the old `clearance` is an alias for NON-ducted units only, a ducted wall distance needs an explicit `wall_mm`, fix 05/12), `gap_along_mm` / `gap_across_mm` (clear distance between unit edges, ducted diffuser edges; 0 = auto equal spread, else 300-10000, (0,300) accepted with a warning in dialog / review ops and refused in bridge room items / Python), `rows` (0-10; 0 = auto only for cassettes, one row otherwise; ducted rows face one direction). Gaps win over the wall distance with warnings; conflict order wall to 0, gap down to 300, then equal spread with `Fits=false`. Ducted: `wall_mm` derives the offset (clamped to 0 with a warning), diffusers inside one unit are spread to `gap_along_mm` (flex <= 3000, a row with a carried diffuser stays), neighbour assemblies that overlap give a warning. Precedence per room: review row > project (dialog / bridge args) > room type (`unit_profiles.json` profile keys, non-ducted: top-level `layout` block) > default. Dialog `HVACPLACEUNITS` fields Wall / Gap along / Gap across / Rows, plus drop-down Row facing (Same / Face / Back, `row_facing=` in the settings; `docs/UNIT_FACING_PLAN.md` F2); `HVACLOADUNITS` palette columns Wall / Gap L / Gap W / Rows and drop-down Huong (row facing, Same / Face / Back) (bold = the row's own value, empty clears); ops `set_wall` / `set_gap_along` / `set_gap_across` / `set_rows` / `set_facing` (field `facing`: same / face / back, empty clears; `HVACAI_LOADDRAFT` index 15 = 0 / 1 / 2); Var. column is a drop-down and `set_variant` / `propose_load_units` `rooms[].variant` refuse an unknown variant with the valid list (`propose_units` rooms[].variant keeps the nearest-variant fallback with a warning). MCP: `propose_units` / `propose_load_units` take the four and `row_facing` (same / face / back; project and per room), `set_unit_profile` / `get_unit_profiles` carry them, `review_edit` op `set_facing` takes `value` same / face / back (`aitools` sends it as `facing`).
- Back-to-back gap `gap_back_mm` (`docs/UNIT_BACKGAP_PLAN.md` B1, 07/12; core; B2 adds the dialog / palette / bridge, AI in B4): the clear distance at every rear-to-rear pair of rows of ducted units and cassettes (`back`: rows 1-2, 3-4...; `face`: rows 2-3, 4-5...), above `gap_across_mm` (else 3000); front pairs and wall distances unchanged. Ducted: measured at the nearest solid part of each row (body rear edge or rear diffuser / grille edge, whichever is nearer the other row; `DuctedPlacement.RowSides` `solidBack`); cassettes: body to body (`UnitGrid.PitchGaps`, gaps scaled together when the room is too shallow). Levels as the other keys (`RoomSpacing.GapBackMm`, profile / `layout` key `gap_back_mm`, settings line `gapback=` written only when set, `UnitSpacing.Resolve`); not set = unchanged. No rear pair (`same`, one row, `face` with two rows): note "gap_back_mm bo qua: ...". Tests: `UnitCoreTests` (gap_back_mm cases). B2: `HVACPLACEUNITS` field "Back gap mm (0 not set)" (`UnitSettings.TryApplyGapBackText`); `HVACLOADUNITS` column "Gap B" after "Gap W" (`LoadUnitsPalette.GapBackColumn` 16; Rows 17, Huong 18, Warnings 19), op `set_gap_back` (0 or 300-10000, empty clears), draft tag `HVACAI_LOADDRAFT` index 16 (17 values only when set, the facing at 15 then written, -1 = not set; older tags read and are written unchanged); `RoomUnitPlan` / `RoomUnitOverride.GapBackMm`; bridge `gap_back_mm` in the project args and `rooms[]` (0 or 300-10000), echoed in the settings and rows only when set; `review_read` rows also give `unit_kw_total` (`LoadUnitsRow.UnitKwTotal`, model kW x units). B4 (AI host): `gap_back_mm` in `aitools/units.py` (`SPACING_FIELDS`, `spacing_values`, `project_spacing`, `room_options`, `set_profile`: profile + `layout` key, 0 or 300-10000), `propose_units` / `propose_load_units` / `set_unit_profile` args, op `set_gap_back` in both op lists (`LOAD_UNITS_REVIEW_OPS`, `BridgeReviewOpArgs.LoadUnitsOps`); docstrings and the host brief (`test_ai_hosts`) updated. Tests: `LoadCoreTests`, `BridgeCoreTests`, `UnitCoreTests`.
- `HVACLOADUNITS` window, `docs/UNIT_BACKGAP_PLAN.md` B3 (07/12, pure view, no AI host change): read-only column "Tong kW" after "Units"
  (`LoadUnitsPalette.UnitKwColumn` 9 = `LoadUnitsRow.UnitKwTotal`, one decimal, empty without a choice / skipped / not cooled; Family 10 ...
  Gap B 17, Rows 18, Huong 19, Warnings 20). Right-click a column header: menu of every column but key / Room / Warnings (ticked = visible,
  stays open per tick) and "Hien tat ca"; the hidden ones are kept by column NAME in `%APPDATA%\HvacAiCadAddin\HVACLOADUNITS.settings`
  (`hidden_columns=wall,gapalong`; `LoadUnitsColumnSettings` in `ReviewPalette.cs`; unknown names ignored, unreadable file = all visible;
  test mode reads `HVACAI_TEST_SETTINGS` only and never writes). Hidden columns keep their edits (`review_edit`, Commit).
- `HVACQTO`: also counts `HVACAI_MEPRISER` riser blocks (R3) and the unit-families output (U6: units of 9 families, 10 since `FCU-CES` 12/12, local
  outdoor units, assembly boxes / grilles / VCDs, flexible duct length).
- `HVACPLACEUNITS`: since U3a (02/12) any of 9 families per room (wall units on the WC / exterior wall, ducted units with the
  assembly cloned from the template, tag `HVACAI_UNITPART`). Verified headless on both CADs (`units`, `units_wall`,
  `units_ducted`); T68-T69.
- `FCU-CES` (12/12), the 10th family: Daikin VRV ceiling-suspended `FCU-CES-3.6 / 7.1 / 11.2 / 14.1 / 15.5 kW` (FXHQ32MAVE, 63MAVE,
  100MAVE, FXHQ125AVM, 140AVM; index 32 / 63 / 100 / 125 / 140; selection by the kW of the block name, so 14.1 and 15.5, not 14 / 16).
  `UnitCatalog.VrvCeiling`: Mount CeilingSuspended, base point at the middle of the back edge, body 960-1590 x 681 (y = -681..0, front
  -Y), no assembly; placed back to the chosen wall by `UnitWalls.PlaceBacked` like `IU-AP-TRAN`, at the non-wall default of 2000 mm
  (reduced in a shallow room; `wall_mm` / the dialog's Wall mm set it). `HVACLOADUNITS` Model list = the five kW, pinned by the index.
  `HVACQTO`: "Dàn lạnh VRV áp trần Inverter n kW", bộ. `HVACROUTEDRAFT` default rule `FCU-CES`: both ports at the insertion point,
  no direction (ASSUMPTION; wall units have no rule). `HVACPLACEODU` / `HVACREFRIG` / `HVACDRAIN` read an untagged block by its name
  as before (14.1 kW rounds up to index 140); units placed by the commands carry their index in `HVACAI_PLACED`. Scenario
  `units_ceiling_vrv` (both CADs); T140.
- `HVACLOADUNITS` (05/12): the Model cell lists `auto` + the models of THAT row's family (`LoadUnitsModel.ModelChoices`, `LoadUnitsRowView.Models`, per-cell Items in `LoadUnitsPalette.Fill`), not only the project default's; a label maps to its pin key through the row's family; `set_family` already resets the pin to auto (T90).
- `HVACLOADUNITS` multi-row edit (07/12): the grid has `MultiSelect`; an edit of one cell of a selected row (F2, typing, a drop-down, or a plain click on an editable cell of a row already in a multi-row selection, `MultiEditGrid` / `KeepSelectionClick`) goes to that column of every selected row: the text is parsed once, each row gets its own op, rows with a read-only cell or without that Model / Var. entry are skipped, status "Edited X rows, skipped Y."; all ops go through `LoadUnitsApp.Batch` into ONE queued write (one `HVACREVIEWDO`, one `U`), and the next fill keeps every selected row. `review_edit` already runs inside one bridge command (one undo group) and is unchanged. ReviewSpike checks "D1 multi"; manual T114.
- `HVACLOADUNITS`: since U3b (02/12) Family / Var. / Flex mm columns, ducted drafts with `HVACAI_UNITPARTDRAFT` parts
  (`loadunits_ducted`; T70). Verified headless on both CADs; T52-T54.
- `HVACPLACEODU`: local indoor units (U4c) get one `OU-NIV` / `OU-HP` plan view each, by picks or spaced along a picked line
  (clearance setting, 300 mm).
- `HVACRISER`: option (R3, default off) draws gas + liquid as touching `c-sec` pairs that `HVACQTO` counts.
- `HVACROUTEDRAFT`: unit port offsets are ASSUMPTIONS; a dialog button picks one model's connection ports (03/12, T76); AI
  `propose_routes` `pick_ports` (T77).
- `HVACROUTEDRAFT` port directions (10/12, T126). Before, only the corridor mode used a port's direction, for a 400 mm lead, and
  its search could turn straight back through the unit; the other modes (also the fallback without rooms) ignored it. Now
  `PortScene` (`RouteDraftCore.cs`) serves every mode when some port has a direction: the pipe runs straight along it for
  `RouteDraftSettings.PortLead` (dialog "Straight pipe out of a port (mm)", default 500, 0 = ignore directions, key `portlead`),
  then on or aside, never back; a target behind the unit is reached beside the body (box of the block's visible geometry, cut off
  in front of the port; 200 mm clear, and at least 300 mm from the lead so that `HVACREFRIG` does not merge the two). Corridor
  mode: the anchor is the first cell at least the lead away (500-700 mm on a 200 mm grid), bodies and leads cost 40 more per cell,
  the search may not arrive in the port's own direction, and the kink where a lead meets the grid is taken out of the finished
  tree. Trunk / mst: units are joined one by one by the best of straight-on, left or right paths (fewest four-way joints, then
  bodies crossed, then full lead, then length). Candidates rank wrong directions first. Where another unit stands in front the
  lead is shortened (half the gap for facing units). `WrongPorts` / `ShortPorts` / `BodiesCrossed` give warnings and red preview
  circles. The power wire, ports without a direction and the insertion-point mode are unchanged. `propose_routes` reports
  `settings.port_lead` and the warnings. A forced single trunk through a dense grid of units still crosses bodies (warned).
- `HVACROUTEDRAFT` along a trunk line (10/12, T127). Tree mode "Along a trunk line I pick or draw" (`mode=line`): instead of the target
  the command asks for one LINE / open LWPOLYLINE, picked near its riser or outdoor-unit end (that end is the target), or `[Draw]`:
  point by point from that end with a preview and `[Undo]`, each point put on the horizontal or vertical through the last one. A
  separate drain / power target asks for a trunk of its own. `RouteTrunk.Prepare` makes the trunk exactly horizontal / vertical (up
  to 10 degrees off; the target end stays, the move is told); steeper segments, arcs, closed, folded or self-touching lines are
  refused and asked again. `PortScene.AlongLine` joins the units to the trunk, nearest first, at right angles: never at the target
  end, no four-way or bull-head tee, no pipe within 300 mm beside another, joints 300 mm or more apart; for refrigerant joints
  2000 mm apart and 1500 mm after a corner where that costs less than a 4 m detour (`RefnetJoints`), because `HVACREFRIG` needs 930 +
  500 mm of straight pipe per refnet (600 random drawings: a refnet at 98 % of the joints, 81 % without it). The power wire may cross the
  trunk between two facing units. The trunk is cut off after the last unit. On Yes the picked line is erased in the same undo group
  (user decision 10/12), except on a locked layer (told). `propose_routes` takes `mode = line` (targets must be `pick`; a remembered
  line mode gives way to `corridor` when the AI passes a shaft or a point). Scenario `routedraft_line` (both CADs).
- `HVACROUTEDRAFT` replacing earlier drafts (fix 06/12, T102): `HVACAI_DRAFT` is now [kind]["units"][handle of each unit of the
  run]...["ends"][handles of the units at the piece's ends] (`DraftTag`; a run over 1000 units stores no unit list). A new run
  erases an earlier piece of a written kind that touches a unit point (the old rule, still the only one for older drafts), ends at
  a selected unit (its branch to a port picked elsewhere since: before the fix it stayed, so a re-picked port looked ignored) or
  belongs to a run whose units are all selected again (its trunk pieces too: before, they were never erased and piled up);
  pieces of a run that also serves unselected units stay (`DraftReplace.ShouldErase`, `RouteCoreTests` "draft tags").
- `HVACDRAIN` / `HVACMEPRISER` drain condensate factor (user decision 06/12): default 6 L/h per HP, 1 HP = 2.64 kW =
  2.273 L/h per kW (`DrainSettings.DefaultCondensateFactor`; was Daikin Si39's 0.71). The band table stays written for 0.71
  (`DrainSizing.ReferenceFactor`) and is scaled by 0.71 / factor = 0.312: D34 up to 37 kW, D48 76, D60 145, D90 281 kW at 1/100
  (55, 108, 207, 400 kW at 1/50). A remembered factor of exactly 0.71 is read as the new default. Open item: `HVACWATERSIZE`
  condenser water multiplies a unit's LPM / m3/h reading (converted to kW) by 1 + 1/COP again; the user will have it fixed later.
- Power wire through two facing units (user decision 06/12, T106). `HVACROUTEDRAFT` power drafts set
  `RouteDraftOptions.AllowUnitCross`: a four-way joint where two opposite pipes end straight at a unit each is not counted as a
  crossing (`Graph.CountUnitCrosses`), so the trunk runs between facing units like the refrigerant and drain trunks (pipes keep
  refusing crosses). `HVACPOWERWIRE` accepts such a joint (`IsUnitCross` / `SplitJunction`): the unit on the right of the trunk
  direction comes first by a reversed hook (leaves the trunk one hook size before the joint, runs parallel to the branch, slants
  45 degrees into the unit), the wire runs straight across the joint to the other unit, whose ordinary hook (or drop, when last)
  follows. Without room before the joint (hook size + 50 mm, plus a hook size after an earlier hooked junction) the first unit
  keeps a plain drop (spur, warned). Other four-way joints are still refused. Tests: `RouteCoreTests` "power: facing units cross
  the trunk", `PipeCoreTests` "facing units ...".
- `HVACPOWERWIRE`, facing units at a T end of the trunk (user decision 13/12, `docs/POWER_CROSS_PLAN.md` W1, T138). A joint of
  three whose two outgoing wires each end at a unit, leave in opposite directions and are within the angle limit of
  perpendicular to the arrival (`IsUnitTEnd`) has no through wire: the unit on the right of the arrival gets the reversed hook,
  then the wire runs straight across the joint to the left unit (drop) and the run ends there (no trunk end unit, no overshoot
  note). No room for the hook (right branch under hook size + 50 mm, or the trunk before the joint too short): the right unit is
  a spur (warned), the left one is still wired. A short trunk end is trimmed as an overshoot only when it leaves the last
  junction straight on (`StraightOn`); one that turns there is kept as a spur with the warning "turns off the end of the trunk"
  instead of losing its unit. Tests: `PipeCoreTests` "T end: ...", "T end with longer branches ...", "T end after an ordinary
  hook", "T end without room ...", "T end with a right branch too short ...", "T end arriving along -y ...", "a short end that
  turns off the last junction is kept as a spur, not lost", "T end: branches 9 degrees off ...", "T end drawn as rough lines ...".
- `HVACPOWERWIRE`, the hook on a bent branch (user decision 14/12, `docs/POWER_BENT_PLAN.md` B1/B2, T141). A branch with bends
  (after `Simplify`) is hooked like a straight one: the drop follows the branch as drawn, the 45 degree slant is on the last leg
  at the unit (Q = P + s n - s d), the rise runs back parallel to the branch, s off it on the side the trunk goes on, with mitred
  corners, to R = T + s along (`PowerWirePlanner.BentHookPoints`; a branch without a bend gives `HookPoints`). Straight branches
  keep the old code path and texts. Refused (plain drop, warned): first leg not at a right angle (old text); a bend more than
  `AngleToleranceDegrees` off 90 degrees ("its branch bends by N degrees at (x, y); a hook needs right-angle bends"); a rise leg
  under 50 mm ("leg k of its branch is N mm, too short for the hook beside it (M mm)"); the next trunk bend / junction too close
  (old rule); a rise leg within 50 mm of any tree path or the wire built so far, the last rise leg tested short of R ("the hook
  beside its bent branch would cross or touch another wire at (x, y)"). Cable text beside the rise leg that meets the trunk
  (O1 -> R), outside the hook. The reversed hook at a cross / T end still refuses a bent branch ("its branch has a bend").
  Tests: `PipeCoreTests` "bent branch: ..." (the user's L of `TMB_DHTG.dwg` in real coordinates, four trunk cases), "a branch
  with a bend is hooked along the bend".
- `HVACROUTEDRAFT` power, facing units nearly opposite each other (user decision 14/12, `docs/POWER_CROSS_PLAN.md` W2/W3, T139). In every mode (`AlignFacingPairs` after the tree is chosen) two power units on opposite sides of one straight trunk run whose coordinates along it differ by at most the tolerance (`CrossToleranceMm`, default 300, 0..1000, 0 = only exactly opposite, options < 0 = off; remembered key `cross_tolerance_mm`; dialog row "Power: facing units cross within (mm)", enabled with Power) share one cross at the mean coordinate m: each wire is one straight piece ending at P + (m - s) * axis inside the block (no jog); a pair at the trunk end becomes a T end (W1 wires it). A branch shared with other units is left alone; a pair is refused with a warning naming both units when the cross would touch another wire, pass through another body, cross more room walls, or come closer than `LeadClearance` 300 mm to another joint. Corridor: the router joins a unit facing an already joined one straight to its joint and lets the trunk run on through the T. Result fields `UnitEnds` (where each wire ends) and `FacingCrosses` (pairs moved; an exactly opposite pair already is a cross and is not counted); the `ends` xdata (`DraftReplace.EndUnits`) uses the moved ends. Refrigerant and drain drafts are unchanged. AI host: `propose_routes` optional `cross_tolerance_mm` (0-1000, absent = the remembered value), echoed in `settings`, `facing_crosses` per draft. Tests: `RouteCoreTests` `PowerCrossTests.cs` (8 cases), `Step6ArgsTests`, `tests/test_bridge.py`.
- `HVACAIBRIDGE`: U5 (02/12) added `move_unit`, `propose_risers`, per-room family options and the unit profile tools. Headless on
  both CADs; the Idle path needs manual tests.
- `HVACAIRUN` runs these bridge command tools: `apply_norm`, `propose_ductline`, `propose_water_sizes`, `export_boq`,
  `apply_rooms`, `apply_loads`, `propose_units`, `propose_routes`, `move_unit`, `propose_risers`.
- `HVACREVIEW`: headless + ZWCAD verified; real mouse / grips need manual tests (T41-T44).
- AI edits, step P1 of `docs/AI_EDIT_FLEX_PLAN.md` (04/12; 29 MCP tools, 17 add-in tools):
  - Per room: `propose_loads(rooms=[{room: id or handle, type, w_per_m2}])` sets heat_load's `room_type_override` /
    `w_per_m2_override` for that call only. `propose_units` / `propose_load_units` `rooms` entries also take `model` (unit kW of
    the room's family; `UnitCatalog.ModelOfKw`, 0.06 kW tolerance), `units` (1-50) and `offset_mm` (0-5000, ducted / packaged
    only); `propose_load_units` also `type` and `w_per_m2` (0-2000), and `propose_units` refuses those two (its rooms carry
    `HVACAI_LOAD`). In `propose_load_units` they run as the review's own ops in the order set_type, set_wm2, set_family,
    set_model, set_variant, set_flex, set_offset (`BridgeHandlers.ApplyRoomOverrides` -> `LoadUnitsApp.Edit`); in
    `propose_units` `UnitOperation.DefaultPlans` pins them with `UnitSelector.ChoosePinned` (the pinned-model logic moved out of
    `LoadUnitsModel.ChoiceFor`, which now calls it). An unknown kW for the family is refused with the list of kW values; a model
    smaller than the load is placed (`Undersized`, flag "dàn nhỏ hơn tải"; the Python tools add Vietnamese `warnings`).
  - Model pins: `UnitCatalog.PinKeyOf` = the Daikin index, or 1000 + 10 x kW for the local families (index 0), so their models
    can be pinned too (op `set_model` and the window's Model column). Op `set_model` takes `model` (kW) besides `index`.
  - New op `set_offset` (value mm, negative = the profile's; ducted / packaged rows): `LoadUnitsRow.OffsetMm`, kept as a
    tenth `HVACAI_LOADDRAFT` value (only when set; older tags read as before), edit kind `Placement`: the row's units are placed
    again (moved ones too). `RoomUnitPlan.OffsetMm` overrides the profile's `offset_mm` in `UnitOperation.PlaceRoom`.
  - `review_read(review_id)` (bridge read tool) returns kind (`rooms` | `load_units`), summary and rows (rooms: kind, area,
    flags, up to 64 vertices; load_units: type, W/m2, kW, model, unit_kw, pinned_kw / pinned_units, family, variant, flex,
    offset, flags, skipped). `review_edit(review_id, ops)` (command tool in `HVACAIRUN`: one undo group per call) runs the ops
    in order through the window's own `Edit` (`ReviewApp.Edit` / `LoadUnitsApp.Edit`, the queue of `HVACREVIEWDO` run at once
    in the command, `ReviewActions.Inline`), so the window refreshes; a refused op is reported in `results` and the others
    run. Ops: rooms `rename`, `shaft`, `set_type` (kind), `delete`, `move_vertex`; load_units `set_type`, `set_wm2`,
    `set_safety`, `set_model`, `auto_model`, `skip`, `reset_units`, `move_unit`, `set_family`, `set_variant`, `set_flex`,
    `set_offset`. `commit` / `cancel` are refused (Python and add-in). Both tools are refused unless the hub has the id as an
    open review of this session (`BridgeHandlers.ReviewKinds`, filled by `apply_rooms` review / `propose_load_units`); an ended
    review answers its state (committed / cancelled / abandoned), as `cad_result`.
  - Hand-opened windows (plan P4, 04/12): `review_read` / `review_edit` also take `review_id` omitted or `"open"` plus `kind` (`rooms` |
    `load_units`) for a window the USER opened with `HVACROOMS` / `HVACREVIEW` / `HVACLOADUNITS`. `BridgeHandlers.ResolveReviewId`: the open
    windows of the ACTIVE drawing are those whose `ReviewApp` / `LoadUnitsApp` `Session.Document` is it (`OpenReviewWindows`); `kind` filters;
    none: refused ("khong co cua so review ... / no review window is open ..."); two and no `kind`: refused, asks for `kind`; one: the hub id
    of an AI-opened review of that kind that is still open, else a NEW id `review-xxxxxxxx` (`hub.Queue.SetReview` open, `ReviewKinds`,
    `Window.Watch(document, ...)` with `ReportReviewEnd` / `ReportLoadUnitsEnd`) which the reply returns as `review_id`, so later calls and
    `cad_result(review_id)` work as for AI-opened reviews (committed / cancelled / abandoned). `cad_drawing_info` carries `review_windows`
    (kinds with a live session). A window the user closed but whose session lives still counts (HVACREVIEW reopens it). Python: `review_read(review_id=None, ..., kind=None)`,
    `review_edit(review_id, ops, ..., kind=None)`; the MCP signatures are `review_read(review_id?, kind?, session?)`, `review_edit(review_id, ops, kind?, session?)`
    (pass null review_id); host text in `mcp_server.py` instructions and `hvac_assistant`; user guide `docs/AI_BRIDGE_GUIDE.md` 3.5. What the user does in CAD: open the window
    by hand, then ask. Scenarios `bridge_review_hand_rooms`, `bridge_review_hand_loadunits` (NOT run). Manual T88-T89.
  - Scenarios `bridge_load_units_rooms`, `bridge_review_edit` (same_as `loadunits_edits`), `bridge_rooms_review_ai`,
    `bridge_units_offset`; `tests\Scripted\bridge_client.py` sends the test tool `test_review` as it is. Manual T78-T80.
- Flexible ducts (P2 of `docs/AI_EDIT_FLEX_PLAN.md`, 04/12). `FlexDuctCore.cs` (AutoCAD-free) draws the symbol of the template samples:
  rungs D wide, a cap behind the start, per cell A(k-1) 0.5 / A(k) 0.15 / B(k) 0.5 / B(k-1) -0.15 / A(k-1) 0.5, end A(n) 1 / B(n) -0.4 / A(n) 0
  (5 n + 7 vertices, A right of the flow, mirrored = bulges negated), pitch = centre length / n with n = floor(length / (D / 4)); all 144
  sample flexes that end at a diffuser follow it (`UnitCoreTests`). Length = chord (first to last vertex), warned above 3000 / below 300.
  A straight line, one bend (arc radius D) or, with end directions, a cubic curve. `AssemblyPlacer` now redraws a stretched sample flex
  with it between the sample's first rung and its last rung moved with the diffuser (diffuser positions and chords unchanged; vertex
  count changes; `PlacedPart.Bulges`, `UnitPlacementWriter.SetVertices`). `HVACFLEXDUCT` (`HvacFlexDuct.cs`, two modes
  since 10/12): (1) start pick, then any number of points with `[Undo/Diameter]`, Enter ends at the last one, Esc draws nothing; the whole zigzag follows the
  cursor (`FlexPreview`: PointMonitor + transients, ortho by `OrthoCursor`, shared with `HVACDUCT`; only the centre line above 100 D); (2) `[Line]`: each picked
  LINE / LWPOLYLINE / ARC / SPLINE (open, model space, unlocked layer) becomes the centre line and is erased, until Enter. `FlexDuctCore.BuildAlong`: arcs of
  radius D at the corners (shared out when a leg is short), drawn arcs followed as they are; limits 300-3000 mm on the centre line, a warning below radius D / 2.
  Diameter: a `VCD D<n>` at a picked point, else a flex picked at the start, else the last value, 250 at first, or `[Diameter]` (the template's diffusers
  carry no neck size); layer from the air layer of the followed line, else of the picked object, else `[Supply/Return]`; picks in any UCS; tag
  `HVACAI_UNITPART` [room][unit][flex][x<n>] (the picked part's / unit's room and unit, else "" / 0; draft tag in an open review); test mode
  `HVACFLEXDUCT.settings` (start, bend..., end or line; diameter, role). Scenarios `flexduct_points`, `flexduct_line`; manual T82, T125.
  Far end (11/12, `docs/DUCTLINE_VCD_PLAN.md`): keyword `[Flat]` / `[Round]` at every prompt, remembered in the session, first round; flat = two straight edges
  exactly on the two ends of the line (16/12: n = max(1, floor(L / (D / 4)) - 2) cells, pitch L / (n + 2), rungs at p ... (n + 1) p, 5 n + 9 vertices;
  length and limits edge to edge), kept by every redraw. Test key `end_shape=flat`, scenario `flexduct_flat_end`, manual T135.
  The prompts keep `AppendKeywordsToMessage` at its default: set to false, AutoCAD hides the `[keywords]`; text after them is never shown (10/12).
  Flex length (05/12): each diffuser moves along the flow axis only (local +Y supply, -Y return), never sideways; all diffusers of a role stand at the same local Y (`AssemblyPlacer.RoleRows`): the candidate nearest the unit makes the most splayed flex equal the target, the others are shorter; if the shortest flex would be under 300 mm the row moves out until it is 300 (the others exceed the target, warning "cách đều máy"). Diffusers more than `RowGapMm` (1000 mm) apart along the axis form separate rows (big IDU samples spread diffusers along a long duct: one row would stretch flexes to 10+ m). A flex drawn with more sideways run than the target stays at its run. `AssemblyFit.ChordShortenedBy` bisects the target so the outermost row moves back by the excess.
  `HVACLOADUNITS`: op `move_part` {id, index, part, x, y} (a draft
  box / VCD / diffuser moved, as MOVE) and op / button `reconnect_flex` (`UnitMover.ReconnectFlex`: the sample says which parts end
  each flex and where on them, `FlexDuctCore.Reconnect` carries the ends with the drawn part poses); both also in `review_edit`.
  `HVACQTO` reads the part kind with `TakeoffClassifier.UnitPartKind`. Scenarios `flexduct`, `flexduct_bend`, `loadunits_reconnect`.
- Sample reader, diffusers by name (S0 of `docs/UNIT_SPACING_PLAN.md`, 05/12; `AssemblyExtractor` in `UnitAssemblyCore.cs`): a block on an air layer is a
  diffuser when its true name holds "diffuser", "linear" or "grill" (`IsDiffuserName`, checked after box / VCD / `REC_` / `Round D`); such a diffuser is
  claimed from ANY part already found (also the body of a flexible duct), never from the unit, and stays a leaf. Other air-layer blocks (louver, FD,
  silencer, ...) keep the old rule (from a flex only when its end lies in them). `AssemblyPart.On` (json `on`) = the rigid duct part (REC_ footprint or duct
  outline of the same side) a named diffuser touches when it is not a flex end: it is fixed to that duct's far end. `AssemblyFit.Downstream(sample, duct, part, s)`
  replaces the middle heuristic for carried parts (carrier is the duct or itself downstream), so `ExtendRigid` / `TrimRigid` / `ToReach` / `AssemblyFit` /
  `ForMovedEnds` move it with the duct end; `RigidCapacity` never cuts a duct so far that a carried diffuser leaves it; `ForUnitMove` (keep_diffusers) does not pin it:
  it keeps its place along the duct and follows the duct end sideways. `move_part` of a carried diffuser sideways is not checked yet (S3). Golden of the template
  unchanged (38 samples, no carried diffuser in them).
- Rigid duct extension (P3 of `docs/AI_EDIT_FLEX_PLAN.md`, 04/12; `UnitAssemblyCore.cs`, `UnitPlacementWriter.cs`). `reach_mm` = the
  distance along the flow from the supply face of the unit body to the centre of its farthest supply diffuser (`AssemblyFit.SupplyReach`;
  samples: about 1.8-2.2 m for the box + flex samples, 3.7-4.1 m for 2c, 7.5 m for 22.4 / 28 kW and IDU-100000, 13.3 / 18.9 m for the
  larger IDU). 0 / absent = as the sample places it with its `flex_mm`: nothing changes until it is set (no profile of the repository file
  has one). Order of the value: the room's own (`rooms` entry / op `set_reach`), else the room type's profile, else the sample.
  - Placement (`AssemblyFit.Place(..., reachMm)`, used by `DuctedPlacement.Place` for `HVACPLACEUNITS` / `propose_units` / the
    `HVACLOADUNITS` drafts and by `UnitOperation.Assemble` when the review redraws an assembly where the unit stands). Only when the supply
    side was not shortened for a shallow room (U4b first). Longer: 1) the farthest straight `REC_` duct of the supply side (block X axis
    along the flow, `Distance3` known) is lengthened (`AssemblyPart.AddedMm`; the writer sets `Distance3` on the template clone, as for
    the U4b cut, `AssemblyPart.Resized`); every supply part that starts at its far end or whose middle lies beyond the duct's middle
    (`AssemblyFit.Downstream`: branch outlines, VCDs, flexes, diffusers beside the end) moves out with it; the room stops it (up to 4
    passes on the excess); 2) the rest goes to the supply flexible ducts (bisection on their length, the diffuser no farther than the reach
    and inside the room, at most 3000 mm; skipped when the duct already met the wall or when the diffuser gains under 0.5 mm per mm of
    flex, i.e. a flex going sideways). Shorter: the rigid duct parts are cut (`TrimRigid`, 200 mm minimum); the box and the flexes are
    never touched for a reach. Notes in Vietnamese ("Khoảng cách máy tới cửa gió cấp ...": lengthened / cut / not reached) join the
    placement warnings. Samples without a `REC_` (FCU 2.2-16 kW variants 1 / 2 / 2b) only lengthen their flex; the IU-DUCT samples (boxes
    only) have no supply diffuser and ignore the reach. Two-row samples (22.4 / 28 kW, IDU) lengthen the far duct: the far row moves, the
    near row stays. The return side is never changed for a reach.
  - Shared rule, also a fix of U4b: the cut of a `REC_` duct used to move only the parts starting beyond its far end, so the diffusers
    drawn beside the end of the duct (variant 2c, 22.4 / 28 kW, IDU) stayed behind their VCDs; both cut and lengthening now move the
    `Downstream` parts.
  - `reconnect_flex` (`AssemblyStretch.ForMovedEnds`, `UnitMover.ReconnectFlex`; button "Reconnect flex ducts" and `review_edit`): for each
    straight `REC_` duct of the drawn assembly, nearest the unit first, the flexes that start past it and end at a diffuser are measured: how
    far each diffuser now stands, along the drawn duct, beyond the end of its flex as drawn. The smallest of these gains (> 5 mm) lengthens
    the duct (`Distance3` on the drawn block, `SetDuctLength`), and the parts past it (`Downstream`, not the moved diffusers) move by it;
    then the flexes are drawn again between their ends and take the rest. One diffuser of two moved: the gain is 0, the flex alone takes it
    (P2 behaviour). Moved closer: no rigid change. Return ducts drawn toward the unit (insertion at the far end, as in 22.4 kW) are left
    alone, as U4b does not cut them. The command line says "rigid duct p8 lengthened by ... mm to ... mm".
  - Tags: the room's `HVACAI_LOADDRAFT` gets the reach as an eleventh value (offset -1 when the room has none); `LoadUnitsRow.ReachMm`.
    Palette column "Reach mm" after "Flex mm" (empty = the profile's, shown when the profile has one; bold = the room's own; read-only for
    families without an assembly). Op `set_reach` {id, value} (300-30000, 0 / none = the profile's; an assembly edit: the units' assemblies
    are drawn again where they stand).
  - AI host: `set_unit_profile(room_type, reach_mm=...)` writes `unit_profiles.json` (0 removes the key; `get_unit_profiles` shows 0 =
    the sample's); `propose_units` / `propose_load_units` `rooms = [{room, reach_mm, ...}]` (300-30000; ducted / packaged families only,
    refused for the others); `review_edit` op `set_reach`; `review_read` rows carry `reach_mm` when set; `propose_units` items carry
    `reach_mm` = the distance as placed (how the AI learns the sample's). The user sees the drafts / preview in CAD, edits the Reach mm
    cell, moves diffusers with MOVE and presses Reconnect flex ducts, and still answers Yes/No or Commit / Cancel.
  - `move_unit` option `keep_diffusers` (user answer 04/12; default false = the whole group moves rigidly as before). Bridge tool
    `move_unit` (MCP `move_unit(..., keep_diffusers=True)`) and the `HVACLOADUNITS` op `move_unit` {id, index, x, y, keep_diffusers}
    (also through `review_edit`): ducted / packaged units only, no rotation with it (refused). The unit moves by d; its SUPPLY diffusers
    stay; the straight supply `REC_` duct nearest the unit (`AssemblyStretch.ForUnitMove`) changes by the part of d along it (longer when
    the unit moves away from the diffusers, shorter down to 200 mm when it moves closer); its far end and the `Downstream` parts (VCDs,
    branch outlines, ducts beyond, the far row's parts) move only sideways (plus the rest along it when the duct stops at 200 mm); every
    other part (boxes, return side, reducer) moves with the unit; each flex moves with its start part and is then drawn again between its
    ends (`UnitMover.ReconnectFlex`), so it takes the rest. Without a straight `REC_` (box + flex samples) only the flexes change. A wall
    target is computed for the whole group as before (the side behind the unit is the one that matters). The bridge finds the sample
    the unit was placed with from its drawn part ids and kinds (`AssemblyLibrary.SampleOfDrawn`, the unit's model first); the review uses
    the row's model / variant (or the profile's). Warnings of the move with per-part displacements (`UnitMoveCore.NewWarnings` overload);
    the reply adds `keep_diffusers`, `sample`, `kept` (part ids), `rigid_duct` {part, from_mm, to_mm, at_minimum}, `flex_redrawn`,
    `flex_warnings`. AI host: the AI passes `keep_diffusers=true` when the user wants the diffusers to stay (e.g. "đẩy dàn sát tường, giữ
    nguyên miệng gió"); the user sees the preview (unit moved, diffusers in place) and answers Yes/No; in the review the window refreshes
    and Commit stays the user's. `HVACFLEXDUCT` is unchanged (it draws only the flex the user picks). Scenario
    `loadunits_keep_diffusers` (not yet run); manual T87.
  - Checks: `UnitCoreTests` (reach on the synthetic sample, room limit, shorter, rotated, flex-only real sample, 2c and two-row samples with
    a `Distance3`, profile field, `AssemblyStretch` cases), `LoadCoreTests` (op, tags), `BridgeCoreTests` (args), Python (`units`,
    `test_bridge`). Scenarios `loadunits_reach`, `loadunits_keep_diffusers` (not yet run). Manual T84-T87.
- `HVACDUCTLINE`: headless-verified on both CADs; dialogs / pick need in-CAD tests (T57-T58). `HVACWATERSIZE`: T59-T60.
  `HVACDUCTCHECK`: core and scenario `ductcheck` verified on AutoCAD; colours and the Enter wait need T63.
- `HVACDUCTLINE` inline diffusers and reducer shift (L1-L4, 07/12, `docs/DUCTLINE_FIX_PLAN.md`): a diffuser block (true name passes `AssemblyExtractor.IsDiffuserName`) within 400 mm of a segment's interior becomes an inline terminal (a node of the tree, split or welded to an inner node; its airflow is read like a leaf's and appears in the sizing table as "inline diffuser"). A reducer after a square tap or inline diffuser starts d = downstream half of the tap (rect Wb/2, round (D + RoundTapBaseExtra)/2) or half the diffuser footprint along the duct (300 mm unknown), + 50 mm (`ReducerClearance`) from the node; too short = it stays at the node with a report; a tap that does not fit on the straight duct upstream (`TapFits`) gives a report. Tests `DuctLineInlineTests` (core); manual T115-T116.
- `HVACDUCTLINE` flexible duct to diffusers (L5-L8, 07/12, `docs/DUCTLINE_FIX_PLAN.md`): dialog checkbox "Flexible duct to diffusers" (off by default) with Length L (default 1500, 300-3000 mm) and Diameter (default 250, 50-1250 mm), remembered with the other options; every leaf end of the network (not the root, not an inline diffuser) gets a straight flexible duct: the last straight after the last fitting is cut L before the leaf end (all flexible when it is shorter than L, kept rigid with a report when under 300 mm), no fitting at the joint, same layer and elevation as the run, drawn with `FlexDuctCore.Build` (the HVACFLEXDUCT zigzag), tagged xdata `HVACAI_UNITPART` room "" unit 0 kind flex so `HVACQTO` counts its centre line. Tags / fixed modes use the dialog diameter; the calculate mode adds an editable "Flex D" column (leaf rows only, round size of the terminal's airflow by `DuctSizer.SizeRound` role end, typed value marked, empty airflow falls back to the dialog diameter). Preview in magenta; counts in the Yes/No prompt and the log. Settings keys `flex_to_terminals`, `flex_mm`, `flex_diameter` (out-of-range values keep the defaults). Core tests: `tests/DuctCoreTests/DuctLineFlexTests.cs`; manual T117.
- `HVACDUCTLINE` offset branches, labels, existing ducts (N1-N4, 10/12, `docs/DUCTLINE_OFFSET_PLAN.md`):
  - A piece of the main between two branches that is too short for the reducer (clear of both taps) keeps the larger incoming size; the reducer
    goes after the last branch of the group, the taps sit on the larger wall, and a report names the piece (`CarrySizes`). `HVACAI_FLOW` holds
    the velocity in the size drawn. Opposite branches closer than the weld tolerance keep their own lines (they used to be welded and tilted).
  - Labels on the layer of the ducts, ByLayer (since 16/12; `EIA_1 Airflow+velocity` before, still used by `HVACMEPRISER`): the calculate mode chooses "size and airflow" (default) or "size only"; the tags / fixed modes have a size
    label checkbox (off by default). Size-only labels are written once per straight stretch of one size.
  - "Continue an existing duct at the start" (on by default): an open duct end within 500 mm along and half its width aside of the line's start,
    parallel (0.5 degrees) and at the same elevation: the straight part moves onto its centre line and starts at its face, with a concentric
    reducer to another size; branches keep their lines. The existing duct is not changed. An angle or another elevation is reported.
  - Tests `DuctLineTests` (core), scenarios `ductline_offset`, `ductline_continue`, `ductline_flex`, `bridge_ductline_labels`; manual T128-T130.
- `HVACDUCTLINE` shoe taps, size step, one centre line (S1-S3, 11/12, `docs/DUCTLINE_SHOE_PLAN.md`; replaces the statements above that differ):
  - A round branch on a rectangular main has the 45 degree shoe tap (also `HVACDUCT`, `HVACDUCTALIGN`); the cone only on a round main. An all-flexible
    branch starts on a shoe of its own diameter; drawn at an angle, the shoe is square and the flexible duct curves. A main that ends in a square tee goes on
    half the larger branch + 100 mm past it, both branches tapped.
  - Calculated sides are multiples of 100 mm ("Duct size step" in the sizing dialog, 50 possible; also `HVACMEPRISER`).
  - Lines of one straight part up to the weld tolerance off each other go on one centre line, from the fan side (`AlignStraights`); branches keep their line.
  - Tests `DuctLineTests`, `DuctLineFlexTests`, `DuctNetworkSizingTests`, scenario `ductline_shoe`; manual T132-T134.
- `HVACDUCTLINE` dampers and flat flexible duct ends (F1-F3, 11/12, `docs/DUCTLINE_VCD_PLAN.md`), both dialog checkboxes, off at first, not in `propose_ductline`:
  - "Volume damper (VCD) at every branch": the template's `VCD D<n>` / `VCD <W>x<H>` (a missing size is made alike, `DuctDamperWriter`) right after each tap, the duct
    starts after it; tagged as a `vcd` part of no unit, so `HVACQTO` counts it. A branch too short for it is drawn without one and reported.
  - "Flat ends, exactly on the ends of the line": for every flexible duct of the run, from the rigid duct / tap / damper to the end of the drawn line (16/12). Tests `DuctLineFlexTests`, scenario `ductline_vcd`; manual T136-T137.
- `HVACDUCTLINE` round branch before flexible ducts and joined straights (14/12, 16/12, `docs/DUCTLINE_ROUND_PLAN.md`):
  - "Round ducts for the whole branch before the flexible duct" (calculate mode with flexible ducts only, key `round_last`, off, not in `propose_ductline`):
    the whole end branch, bends included, from where it leaves the main (the tail of the main after its last tee too; `EndBranch`) is sized round in the
    table (`SizeRound`, End role; a bare number typed there is a diameter), reached by the rect-to-round transition or a shoe tap, with round elbows; what does
    not fit: round from a later piece on, else the rectangular size (else the size before the branch), reported (`FitRun`).
  - Pieces of one size on one centre line with no fitting between them are one block (`JoinStraights`), tagged with the upstream piece's flow (what
    `HVACDUCTCHECK` reads). Tests `DuctLineFlexTests`, scenarios `ductline_round_last`, `ductline_round_branch`; manual T142-T143, T148-T149.
- Round series and multi-row edit of the sizing tables (14/12, `docs/SIZING_TABLE_EDIT_PLAN.md`; replaces the EN 1506 statements):
  - `DuctSizer.RoundSeries` = 100, 150, ..., 1250 mm: every calculated round size (`HVACDUCTLINE` "Round ducts" option, round last duct, Flex D Auto,
    round duct risers of `HVACMEPRISER`) whatever the rectangular "Duct size step"; a typed diameter stays free. 600 CMH supply End: D300 (was D315).
  - `HVACDUCTLINE` / `HVACWATERSIZE` tables: Shift / Ctrl select rows; a plain click on an editable cell of a selected row keeps the selection; Enter
    puts the text in that column of every selected row, one Recalculate (`DuctTableEdit`, `WaterTableEdit`; `MultiEditGrid` opt-in `KeepSelectionClick`,
    `KeepSelectionOnEnter`). Invalid text = no change; empty = Auto (Flow / Load: none); Flex D skips inline rows; a bare number goes to round rows only
    unless the network is round. Status "Edited N rows, skipped M" beside the buttons.
  - `HVACMEPRISER` table: selected cells of one column on several floors set by one text (`MepRiserTableEdit.Apply`; cells of other columns skipped);
    a one-cell edit keeps the old rules. `MepRiserKind` now lives in `MepRiserCore.cs`.
  - All three tables: Esc or an unchanged cell no longer re-applies the cell. Tests `DuctSizingTests`, `DuctNetworkSizingTests`, `WaterNetworkTests`,
    `MepRiserTests`; scenario `ductline_round_last`; manual T144-T147.
- `HVACSUMTEXT` (16/12; `HvacSumText.cs` command + `SumTextOperation`, `SumTextCore.cs` AutoCAD-free): adds up the numbers of the selected TEXT / MTEXT (pickfirst
  or prompt; other objects are ignored), prints "Total: 3600 CMH (6 texts)" with one total per unit, then "Skipped 2 text(s): ..." (ten contents at most), then asks
  for a point. Enter / Esc: nothing is written. One unit: a TEXT; several: one MTEXT (top left) with a line per unit; layer, style, height, colour, rotation and plane of the
  first summed text in selection order (with `ALL` or a window AutoCAD gives the newest object first), current space, one `U`. That text's layer locked: message, no point prompt. No settings, no test mode, no AI tool.
  - Read: a plain number; number + unit of `FlowText` (CMH, m3/h, m³/h, L/s, LPM, kW), also inside a label ("500x400 / 3600 CMH", two-line labels); number + mm, cm, m, m2, m², m3,
    m³, kg, W, HP, Pa, %, BTU/h only when that is the whole text. Summed as written per unit, no conversion; spellings of one unit are one group shown in the first spelling met.
  - Numbers as in `FlowText.TryNumber` ("1,200" = 1200, "1.200" = "1,2" decimals), except "0,125" = 0.125. A sign counts only at the very start, glued to the number
    ("Fan - 600 CMH", "FCU-01-600 CMH" = 600).
  - Skipped: no number, sizes, codes; "more than one number": two readings with a unit, "2x600 CMH", "1 200 CMH" (thousands set apart by a space).
  - MTEXT content is `MText.Text` (the plain text of the CAD: `FlowText.Clean` and `RoomOrder.PlainMText` leave the rest of `\pxqc;`, `\L`); %%u, %%o, %%c, %%d and `\U+00B3` of a TEXT are resolved in the core.
  - Output: invariant, at most 3 decimals, so the command can read its own total. `FlowReading` has `Written`, `WrittenUnit`, `Index` for it (nothing else reads them).
  - Tests `SumTextTests` (`DuctCoreTests`), scenarios `sumtext`, `sumtext_units`, `sumtext_none` (pass on both CADs 16/12); manual T151-T152.
- `HVACSHEETRENAME` (25/12, `docs/SHEET_RENAME_PLAN.md`; AutoCAD only): renames the Sheet Title, Number or Layout name of many sheets of a sheet set at once.
  Files: `HvacSheetRename.cs` (command, `SheetSetAccess` reads the set, `SheetRenameOperation` applies), `SheetRenameForm.cs` (dialog), `SheetSetCom.cs` (the Sheet
  Set Manager COM interfaces declared by hand, IUnknown only, vtable order; `SmFactory` creates them from the ProgID `AcSmComponents.AcSmSheetSetMgr.24`),
  `SheetRenameCore.cs` (AutoCAD-free: patterns, find / replace, checks, rename order, settings).
  - Sheet sets: the ones open in the manager (`GetDatabaseEnumerator`); several: a combo box; none: the command asks for a `.dst` (file dialog, command line with
    `FILEDIA` 0 or in test mode) and closes it again at the end. The SSM palette's own selection cannot be read by any API, so the dialog lists the sheets again
    (SSM order, subsets as grey rows that cannot be selected; every sheet selected at the start).
  - Dialog: field Sheet Title / Layout name / Number; "New value pattern" (literal text, `{n}` counter with Start / Step / Digits, `{n:3}` digits for that place,
    `{title}` `{number}` `{layout}` the old values, `{{` `}}` braces; the counter follows the order of the selected rows in the list) or "Find / Replace" (plain, every
    occurrence, match case on / off, ordinal). New value and Status update as the user types; red = not applied (empty, unchanged, Find not found, pattern error,
    layout name: empty, a leading or trailing space, a control character, `< > / \ " : ; ? * | , =` and backquote, over 255 characters, "Model" in any case;
    DWG missing, read-only, open in another program, not readable, the layout not in the DWG; a layout name the DWG already has or gets, case ignored, layouts not
    in the selection counted), yellow = applied with a warning (a number another sheet has: the SSM allows it). Settings remembered in
    `%APPDATA%\HvacAiCadAddin\HVACSHEETRENAME.settings`.
  - Apply: `GetLockStatus` must be UnLocked (else nothing changes, the lock owner is named), the `.dst` is copied to `<name>.dst.<yyyyMMdd-HHmmss>.bak`, then one
    `LockDb` ... `UnlockDb(commit)` around everything. Title / Number: `SetTitle` / `SetNumber` (the sheet's `GetName` follows by itself). Layout: per DWG, all
    layouts of that DWG or none; a DWG open in the CAD is renamed in its document under `LockDocument` with undo recording off (a `U` would otherwise rename it back
    in the drawing only) and NOT saved; a closed DWG is read with `OpenForReadAndWriteNoShare`, renamed through `LayoutManager` with it as the working database and
    saved with `SaveAs(path, OriginalFileVersion)`; names that swap go through temporary names; only then the layout reference gets the new name (file and
    handle stay). `UpdateInMemoryDwgHints` afterwards. Report: message box and command line ("Changed n, skipped m." with the reason of each skipped sheet,
    the backup path, the open drawings to save). Not undoable with U. DWG files are never renamed.
  - ZWCAD 2026: the command builds and says it is not supported (`ZwDST.dll` creates no Sheet Set Manager object; plan section 2).
  - Test mode: settings from `HVACAI_TEST_SETTINGS\HVACSHEETRENAME.settings`, `HVACAI_TEST_SHEETS` (comma list of sheet numbers) selects the rows, the report only
    on the command line and in `HVACAI_TEST_LOG`. No AI tool.
  - Tests `SheetRenameTests` (`DuctCoreTests`, 107 checks per culture), headless `tests\SheetRenameAcad\run-tests.ps1` (accoreconsole, 7 scenarios, 62 checks,
    25/12); manual T153-T155.
- `HVACCOPYTOLAYOUTS` (25/12, `docs/COPY_LAYOUTS_PLAN.md`): copies the paper space objects of one layout of the current drawing to other layouts.
  Files: `HvacCopyToLayouts.cs` (command, `CopyLayoutsOperation.Scan` / `Apply`), `CopyLayoutsForm.cs` (dialog), `CopyLayoutsCore.cs` (AutoCAD-free: layouts,
  defaults, what is copied / erased from `PaperItem` descriptors, test choice, confirmation, summary).
  - Dialog: paper space layouts in tab order (Model never listed); one source (default the current layout, else the first); ticked targets (default all
    others) with "Will erase" / "Will copy" / "Kept" per row; "Only the selected objects" only when the pickfirst selection lies on the source and the source
    is the current layout (ticked by default then). OK asks a Yes/No confirmation listing every target. Needs two paper space layouts.
  - Alignment and page setup (26/12, plan section 6; the cause of the user's report "it erases but does not copy": the sheets of the farther layouts
    lie at other coordinates, so the copies landed away from them). The copies stay at the source's coordinates; the floating viewports a target keeps
    and their clip boundaries move by "source mark - target mark". Mark (`CopyLayouts.Align`): the largest common block by true name, one reference in
    each layout with the same scale, rotation and normal; else the lower left corner of the plot window when both plot by Window; else none (no move).
    An xref counts as a block by its reference name (attachment or overlay; the same file under another name is another block); an UNLOADED xref is no mark
    (no extents), one whose file is not found is a mark (the CAD draws its path as a small text).
    "Align by" Auto / Frame block / Plot window / Keep; yellow without a mark or when block and window differ by more than 1 mm (a layout filled by the
    version of 25/12: choose Plot window). The model views, layer flags and the layout's own viewport stay. Then the page setup of the source is copied
    (checkbox, on by default). A move or page setup that cannot be done stops the command with nothing changed.
  - Nothing to copy (26/12; a defect found on the way, not the cause of the user's report): when the source has no objects besides its viewports
    (an empty current layout is the dialog's default source) the dialog keeps OK off and says so in red, and the command (also through
    `HVACAI_TEST_LAYOUTS`) stops with "Nothing to copy ... no layout was changed" before it erases anything.
  - Apply, one transaction (one U undoes everything; a failed copy leaves it uncommitted, nothing changes): first `DeepCloneObjects` of the source objects
    (never its viewports or clip boundaries) into every target's block table record (a target that gets fewer copies than objects throws: nothing changes,
    the message names the objects not copied), `SetRelativeDrawOrder` puts the copies in the source's draw order (source sortents table only read), above
    what the target keeps; only then, on each target, every OLD object except `Viewport` entities and the clip boundaries of clipped viewports
    (`NonRectClipEntityId`; erasing one erases its viewport) is erased, opened with `forceOpenOnLockedLayer` (locked, frozen, off layers too; layer flags
    unchanged).
    A copy of a grouped object is in no group; its stale group reactor is dropped by `Group.Append` + `Remove` (no `RemovePersistentReactor` in AutoCAD
    2023 .NET). Fields are copied as they are: a CTAB field shows the source value until the target is regenerated, then the target's.
  - Command line (and `HVACAI_TEST_LOG`): per layout "erased n, copied m", objects on locked layers, kept viewports / clip boundaries, objects that could not
    be erased, skipped source objects with the reason, then the overall "erased n, copied m" as the LAST line (26/12); the same text in a message box at the
    end (not in test mode), also for "Nothing to copy" and for a stopped command.
  - Test mode: `HVACAI_TEST_LAYOUTS` = `source=P1;targets=P2|P3;selected=no;align=window;setup=no` (each part optional) instead of the dialog; without it the dialog is accepted with
    its defaults and asks no confirmation (a dialog whose OK is off is cancelled); `HVACAI_TEST_LAYOUTS_FAIL=erase` fails the command after every
    change, before the commit; the result box is only logged. No settings remembered, no AI tool.
  - Tests `CopyLayoutsTests` (`DuctCoreTests`); scenarios `copylayouts_built`, `copylayouts`, `copylayouts_twice`, `copylayouts_undo`,
    `copylayouts_selected`, `copylayouts_env`, `copylayouts_nothing`, `copylayouts_nothing_dialog`, `copylayouts_failed` (`HVACTEST_DUMP_LAYOUTS=1`: the dump
    includes paper space; 26/12 AutoCAD 2023 172 checks pass, ZWCAD 2026 168 pass + 4 KNOWN CTAB field values, before the alignment); `copylayouts_far*`
    (eight, sheets at different places; `HVACTEST_DUMP_PAGESETUP=1` adds page setups and viewport views); `copylayouts_xref_built`,
    `copylayouts_xref`, `copylayouts_xref_twice`, `copylayouts_xref_undo` (the title block is an xref: attached, under another name, unloaded, missing, overlaid,
    on a locked layer); all 21 pass on both CADs 26/12 (counts: plan section 6); manual T156-T162.
- `HVACSTRETCH`: works in AutoCAD and (by hand) ZWCAD.

## `HVACSTRETCH` design decisions

Moved from `CLAUDE.md` (04/12). Do not reverse these without discussing it with the user. The two restore tags named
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

## Documents (full list)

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

## Status and next steps as they were before the 01/12 slimming

### Status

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

### Next steps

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
- Room order and floor ids (`docs/ROOM_ORDER_PLAN.md`, O0-O4, 06/12). Floors: closed polylines the USER draws on `HVAC-FLOOR` (`RoomsSettings.FloorLayer`, read by `FloorFrameReader`; O5: the layer is created when missing, not plotted, colour 30, by HVACROOMS and HVACREVIEW at their start and by every rooms writer, so the bridge paths too; the add-in never draws on it) with an optional text / mtext inside (first integer 1-999 = the floor number); rooms in no frame chain into floors when their bounding boxes are closer than `floor_gap_mm` (`RoomsSettings.FloorGapMm`, default 4000, key `floorgap`, HVACROOMS dialog row "Floors apart (mm)", the review context keeps the value a review was made with). `RoomOrder.Layout` (ReviewCore.cs, CAD-free): floors whose X ranges overlap by more than half form a column (top first), columns left to right; inside a floor rows (half the median box height) top to bottom, left to right; floor numbers = frame number, else 1, 2, ... skipping used ones (a duplicate frame number or a text without a number warns). Ids `<floor><2-digit seq>` (101, 102, 201; 3 digits on a floor of more than 99 rooms: 1001) are assigned in `RoomsOperation.UsableRooms` (arch_rooms.py's `R<n>` are replaced; the quick Yes/No path, the review, `apply_rooms` and "Recompute from walls" share it). In an open review `ReviewModel.Sync` / `Apply` sort the list by `RoomOrder` at every refresh (the palettes keep the selected row by id / key) and a new row (no id, drawn by hand, `add_*` ops, Add room) takes the next free number of the floor that holds it (`NextIdFor` / `NextIdAt`; replaces `U<n>`); ids given in a review stay until Commit. `HVACLOADUNITS` rows (`LoadUnitsModel.Sync`) use the same order (frames read in `LoadUnitsSession.Reload`). Commit (`ReviewModel.BuildCommit`) renumbers the written rooms per floor in list order, skipping the ids of committed rooms that stay and of drafts left unwritten; `ReviewCommit.IdMap` old to new. O5 (fix 06/12): the COMMITTED rooms of the drawing that stay (`CommittedRoomReader`, RoomsWriter.cs: every `HVACAI_ROOM` entity whose extents centre is outside the box the run / Commit replaces, minus the reopened polylines and their old labels) are context of the layout (`CommittedRoom`, `RoomOrder.Layout(..., committed, itemIds)` / `AssignRoomIds(..., committed)`): their outlines take part in the frame assignment, the gap chaining and the floor order, are not listed and get no id; a floor without a frame number keeps the number its committed ids show (`RoomOrder.FloorFromIds`: ids `<floor><2 or 3 digits>` vote, more than half must agree, a tie goes to 2 digits under 100 ids; legacy `R<n>` give none; frame numbers win; a second floor showing a taken number warns and is numbered by its place; reopened rows' own ids vote only for floors still without a number), new floors take the next free numbers in floor order, and the committed ids are skipped on EVERY path: `RoomsOperation.UsableRooms(..., region)` (quick Yes/No, review drafts, `apply_rooms`; box = `ReplaceBox(region, rooms)`), the review (`ReviewModel.Committed`, read in `RoomsReviewSession.Reload`, so the list floor and `NextIdFor` agree with Commit; "Recompute from walls" uses the same list) and Commit (`ReviewModel.UseCommitted` with the commit's replace box). So HVACROOMS run floor by floor without frames gives 101..., then 201... `HVACLOADUNITS` passes its rows' ids (`itemIds`), so a selection of floor 2 alone shows floor 2. References: polyline and label `HVACAI_ROOM` get the new id; for reopened rooms `RoomsWriter.RemapUnitRoomIds` rewrites the room id (value 1) of `HVACAI_PLACED`, `HVACAI_UNITPART`, `HVACAI_UNITDRAFT`, `HVACAI_UNITPARTDRAFT` in the same transaction (O5: `ReviewReopen.UnitRoomTarget`; an old id that two committed room outlines carry, legacy `R1` of two runs, is remapped only for objects whose point, block insertion point / curve start / text position, lies in or within 5 mm of the reopened room's old or new outline; a unique id is remapped by id alone); `HVACAI_LOAD`, `HVACAI_LOADDRAFT`, `HVACAI_DRAFT` and `HVACAI_ODU` hold no room id. Units of rooms that a re-run of HVACROOMS replaces are not remapped (they never were matched by anything but the id text). AI: `review_read` rows carry `floor` (rooms and load_units) and rooms `floor_warnings`; `propose_rooms(floor_gap_mm=100-100000)` (also with `reopen`), found.rows no longer list arch_rooms ids. Tests: `RoomsCoreTests` (floors, ids, commit), `LoadCoreTests` (`FloorOrder`), `BridgeCoreTests` (args), `tests.test_bridge`. Scripted scenarios with `R<n>` / `U<n>` ids in their expectations (rooms / review / units / routes / bridge) must be regenerated on machine Admin.

## Python pipeline details

- **Input scope:** only `LINE`, `LWPOLYLINE`, and `POLYLINE` count, plus `INSERT`s
  flattened through `virtual_entities()`. A flattened entity on layer `0` takes the
  insert's layer. An `INSERT` that raises is skipped silently. `extract_ducts` is a
  pass-through, so every curve is treated as a duct; there is no HVAC classification
  in Python yet.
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
