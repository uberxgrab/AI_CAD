# Testing: projects, suites, run history, ZWCAD facts, pitfalls

Moved verbatim from `CLAUDE.md` on 01/12 (the user wanted `CLAUDE.md` lean). `CLAUDE.md` has the commands and the usage and test
policy; read this file when you work on tests, on ZWCAD, or when a suite result needs interpreting.

## Test projects in detail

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
  - `tests/SheetRenameAcad/` (25/12, `docs/SHEET_RENAME_PLAN.md`): headless `accoreconsole` tests of `HVACSHEETRENAME`.
    `run-tests.ps1 [-Scenario a,b] [-AcadDir ...]`: per scenario one process builds a sample sheet set (3 DWGs + `Set.dst`,
    made through the Sheet Set Manager COM server, `SRTESTBUILD`), one runs the production add-in in test mode
    (`HVACAI_TEST_SETTINGS\HVACSHEETRENAME.settings`, `HVACAI_TEST_SHEETS`) and checks what it sees (`SRTESTAFTER`: sets open,
    layouts of the open drawing, also after `_.UNDO 2`), one reopens it all from disk (`SRTESTCHECK`: values, order, DWG layouts,
    link of each layout reference to the layout at its handle, backups). 7 scenarios, 62 checks (25/12, AutoCAD 2023). `Spike.cs`
    holds the S0 spike commands. `tests/Zw/ZwSheetRenameTests` builds the same files for ZWCAD (spike only: ZWCAD 2026 has no
    usable sheet set server). Core checks: `tests/DuctCoreTests/SheetRenameTests.cs`.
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
    Phase B2 (01/12): `watersize` (`HVACWATERSIZE` on a rough CHWS network, then `HVACQTO` on everything; `watersize.env` + `watersize.settings\HVACWATERSIZE.settings` with `labels=1`, `fill=30`; expectations worked out by hand from the plan's table of largest flows; text label positions are not asserted). Its AutoCAD-free parts are `tests/PipeCoreTests/WaterNetworkTests.cs` (text parsing, tree of segments, sizes, cuts per layer, options).
    Phase E (01/12): `bridge_ductline_sized` and `bridge_watersize` (`propose_ductline size_mode=calculate` and `propose_water_sizes` through `_Replay`; the AI passes the numbers the drawings already hold, dumps `same_as` `ductline_sized` / `watersize`, the water one with the workbook; replies checked: stages `waiting_user_table`, sizes, unmatched terminals) and `ductcheck` (`HVACDUCTCHECK` after `HVACDUCTLINE`, read-only; the numbers are checked in `DuctSizingTests` `dc check evaluation`). The replay run `sized` (`BridgeScripts.ps1`, `run-replay.ps1`, the ZWCAD `bridge` suite, `bridge_acad_check.py check_sized`) runs the same two tools on its own drawing objects. Steel pipe table (01/12): `WaterSizingTests` / `WaterNetworkTests` recomputed on the user's OD and wall thickness (DN15-DN600); `watersize` uses an 80 kW text so that the trunk still changes size at x = 12000.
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

## Latest counts

Milestone run 03/12 after U6 (moved from `CLAUDE.md` "Status", 04/12): 138 Python tests (144 on 04/12 after the hosts work),
104,586 C# core checks, headless writer / bridge / scripted suites on AutoCAD 2023 (scripted 529 checks, replay 354, duct 516) and
ZWCAD 2026 (`-Suite all` 1,874 checks), all pass. Jigs, real-mouse previews, osnap and dialogs have no automated tests.

## AutoCAD API facts verified on the template

Moved from `CLAUDE.md` (04/12). Each of these was checked in `accoreconsole` on a copy of `CAD/MEP_DWT_3.dwg`.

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

## Automated tests row of the status table (counts as of 01/12 after D1)

| Automated tests | Python, C# cores, headless writers | 120 Python tests (`discover -s tests`, incl. the MCP stdio round trips); 94,797 C# core checks (`run-core-tests.ps1`, 01/12 after D1); C# cores in `tests/HvacQtoCoreTests/`, `PipeCoreTests/`, `DuctCoreTests/`, `RoomsCoreTests/`, `LoadCoreTests/`, `UnitCoreTests/`, `RouteCoreTests/`, `OduRiserCoreTests/`, `NormCoreTests/`, `BridgeCoreTests/` (AI bridge, incl. real pipe round trips). `tests/BridgeCoreTests/Acad/` runs `HVACAIBRIDGE _Replay` / `_Serve` (the proposals too, and the real MCP tool functions as the pipe client) in accoreconsole; `run-e2e-real.ps1` drives the MVP through the real stdio MCP server on copies of two tender drawings (103 checks, 29/11), and since 30/11 also the step 6 chain on a copy of `CAD\P-KT_dieu chinh_2.11.dwg` (141 checks). `tests/DuctAcadTests/`, `tests/UnitCoreTests/Acad/`, `tests/OduRiserCoreTests/Acad/` and `tests/NormCoreTests/Acad/` run non-interactive writer code in `accoreconsole`. `tests/Scripted/` drives 18 commands and 6 AI-bridge tools (31 scenarios, 429 checks with the ZWCAD compare on AutoCAD 2023 and 200 on ZWCAD on 30/11; phase C2 added `bridge_rooms_review`, `_cancel`, `_edits`; phase C3 added `rooms_review_walls` and `rooms_review_carry`; phase D1 (01/12) added `load_then_units` and the five `loadunits*` scenarios: 39 scenarios, 286 checks on AutoCAD 2023 and 278 + 8 KNOWN on ZWCAD, 587 with the cross-CAD compare) from `.scr` scripts in accoreconsole and in ZWCAD (see "Scripted end-to-end tests"). Jigs, previews with a real mouse, osnap and dialogs as a user sees them have no automated tests, so commands must still be tested manually in AutoCAD. |

## ZWCAD 2026: verified facts, results history, suites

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

- **A read transaction left without `Commit` (10/12, `flexduct_line`).** `HvacFlexDuct.CurveAt` returned from inside its
  `StartOpenCloseTransaction` without `Commit`; the next transaction of the command drew the duct, erased the line and committed, yet on ZWCAD
  the drawing was back as before when the command ended (AutoCAD kept the result). `Commit` before the return fixed it. 12/12, the same cause one command later: `HvacRouteDraft.LineVertices`
  (the picked trunk) never committed; `routedraft_line` still passed (its dump comes right after the command, and a plain command such as
  `-LAYER` keeps the drafts), but on ZWCAD the next dialog that opened (the settings of `HVACREFRIG`) undid the whole `HVACROUTEDRAFT` result:
  drafts gone, the picked trunk back, and `HVACREFRIG` stopped on the pipes it had selected (`eWasErased`; the user saw "Object reference not
  set"). `Commit` fixed it. Rule: commit every transaction before leaving it, read-only ones too. Audit: `docs/ZW_COMMIT_AUDIT_PLAN.md`.
- **Viewports on locked layers (26/12).** Opening a `Viewport` or its clip boundary on a locked layer for writing answers `eOnLockedLayer` even with
  `forceOpenOnLockedLayer` (plain objects do open): unlock the layer in a nested transaction. U does not restore `PlotTransparency` after `Layout.CopyFrom`.
- **Layouts and fields (26/12, `HVACCOPYTOLAYOUTS`, probes in own instances).** `Layout.Initialize` answers "Unsupported method!" in a side
  database AND in the document's; ZWCAD adds the layout's own paper space viewport when the first viewport is appended to a layout (a viewport
  appended and erased leaves just that one: `LayoutScenarios` uses it). A layout gets a default viewport (8.4 x 6.4 at 5.25,4, layer 0) when it is
  first made current with no viewport but its own, and the layout from which the session FIRST returns to Model gets one too, whatever it holds
  (`copylayouts*` scripts: prelude). There is no `LAYOUTCREATEVIEWPORT`. Several `Layout` plot properties throw "not implemented". A `Field` set
  with `MText.SetField` evaluates to "####" (`OtherError`, also `\AcVar Filename` / `Date`, in the document too, `UPDATEFIELD` does not help), but
  MTEXT contents holding a field code (`%<\AcVar ctab>%`) become a working field (AutoCAD keeps such contents as text). The CTAB field is live:
  `MText.Text` reads the layout current at the time of reading (AutoCAD: the value cached at the last evaluation). Commands: `DeepCloneObjects`
  into a non-current or the current layout of the open document, `SetRelativeDrawOrder`, erasing with `forceOpenOnLockedLayer` work as on
  AutoCAD; an aborted transaction (exception before `Commit`) is rolled back at once, and a message box after the command undoes nothing.
  Harness for the real dialog path (no test mode, UI Automation clicks OK / Yes, `PrintWindow` screenshot): see `docs/COPY_LAYOUTS_PLAN.md` 26/12.
- **Layouts, viewports and page setups on AutoCAD 2023 (26/12, probes; ZWCAD not checked).** `PlotWindowArea` of a layout is in paper space
  coordinates. A viewport clipped by a boundary takes its place from the boundary when the transaction ends (`TransformBy` on it does nothing,
  setting `CenterPoint` works at once). `Viewport.Number` is -1 and `On` False in a layout that was never activated. `Layout.CopyFrom` does not
  touch name, tab or record; `PlotTransparency` survives an aborted transaction. A layout built in a side database and never activated gets a page
  setup of its own (Extents, scaled to fit) at its first activation, the first tab already when the drawing opens: `HVACTESTPAGESETUP` sets it again.

- **Xrefs (26/12, `copylayouts_xref*`, the same on AutoCAD 2023 and ZWCAD 2026).** `Database.AttachXref` / `OverlayXref` / `UnloadXrefs` work in a side
  database (the same file may be attached under two names), and the drawing opens with a missing xref file without a dialog in both runners. `GeometricExtents`
  of a reference to an UNLOADED xref throws `eNullExtents`; a reference whose file is NOT FOUND has extents: its definition then holds one TEXT, height 0.2,
  "Xref <path>" (about 19 x 0.27 at the insertion point). `DeepCloneObjects` within the drawing copies xref references to the same definition (no bind, no
  duplicate, load status unchanged). The scenario attaches with absolute paths in `<work>\drawings\xref`.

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
  inside xdata become `<handle>`; a `HVACQTO` workbook is copied beside it; with `HVACTEST_DUMP_LAYOUTS=1` in the scenario's `.env`, also every paper
  space entity with `layout` and `order` (draw order, 0 = bottom), viewports with centre / size / clip, `groups` / `fields`, and the drawing's groups with the
  layouts of their members: the `copylayouts*` scenarios, 25/12; an INSERT of an xref has `xref` = attachment / overlay, every xref definition is an `XREF`
  record with file name and load status), `HVACTESTREPORT` (the last `HVACCOPYTOLAYOUTS` report as TEXTs in model space), `HVACTESTTRACE` (command,
  prompt and unknown-command transcript into the log: ZWCAD has no console), `HVACTESTINFO`, `HVACTESTSAFE`
  / `HVACTESTRESTORE`, `HVACTESTDEFER`.
- **Script rules** (all verified): blank lines are Enter and `;` lines are comments. A LISP line after a command is an undo step of its own on ZWCAD
  (not on AutoCAD): put `_.U` right after the command it must undo (16/12, `sumtext_none`). `_.ZOOM _E` first, or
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
  and `xml_checks` (rows of the HVACQTO workbook). They are written from the specs (the old AGENTS.md, now `docs/COMMAND_SPECS.md`; CLAUDE.md,
  the Daikin tables); checks marked `[run-derived]` could only be taken from a run (then reviewed
  against the tables); checks marked `[core-derived]` (04/12, `loadunits_reach` of plan P3, written while CAD runs were paused) were
  computed with the AutoCAD-free core on `tests/UnitCoreTests/template_entities.json` and are confirmed or corrected at the next run. `compare.py` also compares the two CADs' dumps entity by entity (0.01 mm) when both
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

## Known pitfalls (full text)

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

## Phase D2 additions (01/12, `propose_load_units`)

- `tests/BridgeCoreTests`: `Step6ArgsTests.cs` (`LoadUnitsArgs`, the table of 12 / 14 tools, `test_review` kind) and `ReadToolTests.cs` (tool list): 798 checks x 3 locales.
- `tests/test_bridge.py`, `tests/test_aitools.py`: fake CAD answers `review_open` for `propose_load_units`; `cad_result` follows the four states with the loads and units wording; 22 tools.
- `tests/BridgeCoreTests/Acad`: run 6 `serveloadunits` (`BridgeScripts.ps1` `serveloadunits`, `bridge_acad_check.py client --loadunits` / `check --loadunits`) and two lines of `requests_empty.jsonl` (`e-pluunits`, `e-pluunits-badsafety`); `New-BridgeSettings` (HVACLOAD.settings through `HVACAI_TEST_SETTINGS`) is shared by `run-replay.ps1` and the ZWCAD `bridge` suite. Its own outline `R9` is on `HVAC-ROOM` because `R1` of the setup is on `BRIDGE-TEST`.
- `tests/Scripted`: `bridge_loadunits` (`same_as load_then_units`), `bridge_loadunits_cancel`, `bridge_loadunits_edits` (`same_as loadunits_edits`), driven by `bridge_client.py` (tool `propose_load_units` allowed) against `HVACAIBRIDGE _Serve`; 42 scenarios.
- D2 milestone (01/12): core 94,860 checks; Python 125; AutoCAD 2023 replay 324, spike 72; ZWCAD `-Suite all` 1543 (scripted 297 + 8 KNOWN, bridge 398, palette 109 + 109).
