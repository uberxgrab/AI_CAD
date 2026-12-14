"""MCP server "hvac-cad": read-only tools over DXF drawings (Phase 1, docs/AI_MCP_PLAN.md) and tools on the
drawing open in AutoCAD / ZWCAD through the add-in's AI bridge (Phase 2, docs/PHASE2_PLAN.md, aitools/cad_tools.py).

Runs over stdio (never print to stdout here). Geometry stays local; the model only
sees compact summaries and, unless privacy forbids it, PNG renders. AutoCAD is only
used headless (accoreconsole) to convert a copy of a DWG to DXF; the open drawing is only
changed by the add-in, after a preview and the user's Yes in CAD.

    venv\\Scripts\\python.exe mcp_server.py
"""
from __future__ import annotations

import asyncio
import contextvars
import functools
import logging
import sys
import time
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))

from mcp.server.mcpserver import Context, Image, MCPServer  # noqa: E402
from mcp.server.mcpserver.exceptions import ToolError  # noqa: E402
from mcp_types import ToolAnnotations  # noqa: E402

from aitools import cad_tools, config, drawings, load, overview, privacy, profile, render, rooms  # noqa: E402
from aitools.schemas import (  # noqa: E402,F401  (names used by the return annotations)
    CadResultResult, CadSessionsResult, CadToolResult, ConvertResult, DrawingRow, LoadResult, MepMapResult,
    NormProposalResult, OverviewResult, PrivacyResult, ProfileResult, RoomsResult, UnitProfileEditResult, UnitProfilesResult)

log = logging.getLogger("hvac-cad")
_LOOP: contextvars.ContextVar = contextvars.ContextVar("hvac_cad_loop", default=None)


def _setup_logging() -> None:
    handler = logging.FileHandler(config.work_dir() / "mcp_server.log", encoding="utf-8")
    handler.setFormatter(logging.Formatter("%(asctime)s %(levelname)s %(message)s"))
    root = logging.getLogger()
    root.setLevel(logging.INFO)
    root.handlers[:] = [handler]


INSTRUCTIONS = """\
Tools for HVAC-oriented reading of architectural / MEP drawings. All coordinates and sizes
are in the drawing units, assumed millimetres.

DXF files (read-only, Phase 1): list_drawings -> drawing_overview (which plan views exist) ->
layer_profile on one plan region (which layers are walls) -> render_region to look at it ->
find_rooms with the exact wall layer names -> cooling_load. For MEP drawings from other offices:
mep_map (propose which layers are which pipe/duct system, confirm with the user, save the map).
A DWG name is converted from a copy automatically (can take minutes). These tools never write
to a drawing. The cooling-load table holds placeholder W/m2 values.

The drawing OPEN in AutoCAD / ZWCAD (cad_* tools, propose_norm, propose_ductline, export_boq,
propose_rooms, propose_loads, propose_units, propose_load_units, propose_routes, propose_water_sizes,
move_unit, propose_risers): they need the add-in loaded and the bridge started by the user (command HVACAIBRIDGE, Start).
cad_sessions lists the CAD sessions; with two or more, ASK the user which one and pass
session=<pid> (never pick one yourself). The tools work on the objects the user selected in CAD
BEFORE asking; when nothing is selected the tool is refused: ask the user to select (window or
crossing) in CAD and call again, never on your own. Every change is previewed in CAD and the
user answers Yes/No there (one undo group: U once undoes it); answer no/esc/cancelled is the
user's choice, not an error: do not call again by yourself. propose_rooms is different: by default
(review=true) it opens a REVIEW window in CAD with the rooms as drafts and returns status
review_open at once; the user edits and presses Commit / Cancel in CAD, which can take a long
time: do not call the next step, ask the user, then read the end with cad_result(review_id)
(review_open = still reviewing, committed, cancelled, abandoned). review=false keeps the Yes/No. propose_load_units works the same
way for loads and indoor units (one review window; no Yes/No path). propose_units / propose_load_units also take
family (the project default unit family) and rooms = [{room, family, model, units, variant, flex_mm, offset_mm, reach_mm}]
(per room; model = unit kW; reach_mm = unit to supply diffusers, the rigid duct is lengthened first, then the flexible
ducts; propose_load_units also type, w_per_m2); review_read / review_edit(review_id) read and edit an OPEN
review window (Commit / Cancel stay the user's; a window the user opened by hand with HVACROOMS / HVACREVIEW / HVACLOADUNITS:
review_id omitted + kind rooms | load_units, cad_drawing_info lists review_windows); get_unit_profiles / set_unit_profile read and edit
the room-type assembly profiles (unit_profiles.json; no CAD needed, the file is in the repository: say so); move_unit
moves the ONE selected unit with its assembly (target pick / [x, y] / a wall side with offset_mm; keep_diffusers=true
leaves the supply diffusers and lengthens / cuts the rigid duct between; Yes/No in CAD);
propose_risers (HVACMEPRISER: duct / water / drain risers) needs no selection: the AI passes kind, pair, settings and
the floors' names / heights / demands, the USER picks the floors and the shaft in CAD and edits / Applies the riser
table there, the AI never decides a size. propose_ductline asks the user to
pick the fan / AHU end in CAD; with size_mode=calculate (and propose_water_sizes) the SIZING TABLE opens in CAD for
the user, who edits airflows / loads and sizes and presses Apply: the AI never decides a size, it only passes
airflows / loads and settings. export_boq opens the CAD Save dialog every time (the user picks
folder and name). propose_norm needs a saved project map (map_name) or returns status
needs_map with a proposal to confirm with the user. Rooms -> loads -> units -> routes on a selected
plan: propose_rooms (needs wall_layers; without them status needs_wall_layers lists the layers to
confirm with the user) -> propose_loads (W/m2 values are PLACEHOLDERS: say so) -> propose_units ->
propose_routes (target "pick" asks the user to pick in CAD; "shaft" or [x, y]; port offsets of models
without a picked rule are assumptions; pick_ports="missing" / "all" lets the USER pick them in CAD). Each step needs its own selection in CAD (the rooms for loads / units,
the unit blocks for routes). If a call returns status pending, the user
has not answered yet: call cad_result(id) later (also for a review: state review_open /
committed / cancelled / abandoned). get_privacy_mode tells which text/image limits
apply. The prompt hvac_assistant gives the flows step by step (in Vietnamese)."""

server = MCPServer("hvac-cad", instructions=INSTRUCTIONS)


def _annotations(idempotent: bool) -> ToolAnnotations:
    """Every tool only reads drawings (outputs go to the work folder, never next to a drawing)
    and reaches nothing outside this machine. Not idempotent = each call writes a new output
    file (render PNG, rooms.json, mep result) with a new path."""
    return ToolAnnotations(read_only_hint=True, destructive_hint=False, idempotent_hint=idempotent,
                           open_world_hint=False)


def _progress(ctx: Context | None) -> drawings.Progress | None:
    """A thread-side progress callback that sends MCP progress notifications (0-100) through
    the request context on the server's event loop. The SDK makes it a no-op when the client
    sent no progress token. Values only ever increase, as the protocol requires."""
    loop = _LOOP.get()
    if ctx is None or loop is None:
        return None
    last = [-1.0]

    def report(fraction: float, message: str) -> None:
        value = round(100.0 * min(max(fraction, 0.0), 1.0), 2)
        if value <= last[0]:
            value = round(last[0] + 0.01, 2)
            if value > 100.0:
                return
        last[0] = value
        log.info("progress %.2f %s", value, message)
        try:
            asyncio.run_coroutine_threadsafe(ctx.report_progress(value, 100.0, message), loop).result(timeout=10)
        except Exception as exc:  # noqa: BLE001  (progress must never fail the tool)
            log.warning("progress not sent: %s: %s", type(exc).__name__, exc)

    return report


def tool(idempotent: bool = True):
    """Register a read-only tool. It runs in a worker thread, logs the call and turns
    exceptions into readable tool errors. A `ctx: Context | None = None` parameter gets the
    request context; pass it to `_progress` inside the tool for progress notifications."""
    def register(fn):
        @functools.wraps(fn)
        async def wrapper(*args, **kwargs):
            _LOOP.set(asyncio.get_running_loop())   # asyncio.to_thread copies it into the thread
            t0 = time.perf_counter()
            try:
                result = await asyncio.to_thread(fn, *args, **kwargs)
                log.info("%s ok %.1fs", fn.__name__, time.perf_counter() - t0)
                return result
            except Exception as exc:  # noqa: BLE001
                log.exception("%s failed", fn.__name__)
                raise ToolError(f"{fn.__name__} failed: {type(exc).__name__}: {exc}") from None
        return server.tool(annotations=_annotations(idempotent))(wrapper)
    return register


def cad_tool(read_only: bool, idempotent: bool = False):
    """Register a tool that works on the drawing open in CAD through the add-in's AI bridge. Read tools only read;
    the proposals change the drawing (or write the BOQ file) after a preview and the user's Yes / Save in CAD, so they
    are marked destructive. Refusals (nothing selected, no session, two sessions, busy ...) reach the model as their
    own message, which says what to ask the user."""
    def register(fn):
        @functools.wraps(fn)
        async def wrapper(*args, **kwargs):
            _LOOP.set(asyncio.get_running_loop())
            t0 = time.perf_counter()
            try:
                result = await asyncio.to_thread(fn, *args, **kwargs)
                log.info("%s ok %.1fs", fn.__name__, time.perf_counter() - t0)
                return result
            except cad_tools.CadToolError as exc:
                log.info("%s refused: %s", fn.__name__, exc)
                raise ToolError(str(exc)) from None
            except Exception as exc:  # noqa: BLE001
                log.exception("%s failed", fn.__name__)
                raise ToolError(f"{fn.__name__} failed: {type(exc).__name__}: {exc}") from None
        annotations = ToolAnnotations(read_only_hint=read_only, destructive_hint=not read_only,
                                      idempotent_hint=idempotent, open_world_hint=False)
        return server.tool(annotations=annotations)(wrapper)
    return register


@tool()
def list_drawings() -> list[DrawingRow]:
    """List the DWG/DXF drawings in the configured drawing folders (file names, size in MB,
    and for DWG whether a converted DXF is already cached)."""
    return drawings.list_drawings()


@tool()
def convert_dwg(drawing: str, ctx: Context | None = None) -> ConvertResult:
    """Convert a COPY of a DWG to DXF with AutoCAD's accoreconsole (headless, the source is
    never touched) and cache it by path+size+date. `drawing` is a file name from
    list_drawings or a full path. Can take minutes for large drawings (progress is reported).
    Returns the DXF path in the work folder; other tools also accept the drawing name directly."""
    return drawings.convert_dwg(drawing, progress=_progress(ctx))


@tool()
def drawing_overview(drawing: str, max_views: int = 40, privacy_mode: str | None = None,
                     ctx: Context | None = None) -> OverviewResult:
    """Plan views found automatically in model space (nested/xref blocks included): kind
    (plan, other, untitled, crossed_out), title, floor, bbox in mm [minx, miny, maxx, maxy],
    size in metres, number of rooms and shafts the automatic prototype found (a rough
    count). Sorted plans first, then larger first; at most `max_views` are listed
    (views_total says how many exist: big drawings have hundreds of small fragments).
    `drawing` is a DXF path or a drawing name. Cached; reports elapsed seconds and progress."""
    progress = _progress(ctx)
    dxf = drawings.resolve_dxf(drawing, progress=drawings.scaled(progress, 0.0, 0.5))
    return overview.drawing_overview(dxf, privacy_mode, max_views, progress=drawings.scaled(progress, 0.5, 1.0))


@tool()
def layer_profile(drawing: str, region: list[float] | None = None, max_layers: int = 60,
                  privacy_mode: str | None = None, ctx: Context | None = None) -> ProfileResult:
    """Per-layer statistics, longest first, to decide which layers are walls, columns, glass,
    doors. Per layer: cleaned name (and full xref names), entity counts by type, total curve
    length in m, share of continuous linetype, closed polylines, door-like arcs (radius
    500-2000 mm, ~90 deg), the commonest gaps between parallel lines in mm (double-line
    walls give 100-300), bbox in mm, sample texts, and the rule-based role guess
    (wall/opening/excluded/null). `region` = [minx, miny, maxx, maxy] in mm limits the scan
    (use a plan bbox from drawing_overview); omit for the whole drawing."""
    dxf = drawings.resolve_dxf(drawing, progress=_progress(ctx))
    return profile.layer_profile(dxf, region, max_layers, privacy_mode)


@tool(idempotent=False)
def render_region(drawing: str, region: list[float], wall_layers: list[str] | None = None,
                  rooms_json: str | None = None, max_px: int = 1600,
                  privacy_mode: str | None = None, ctx: Context | None = None) -> list:
    """PNG of one region (mm: [minx, miny, maxx, maxy]): all linework thin grey, `wall_layers`
    (exact layer names as in layer_profile) dark, rooms from a find_rooms `rooms_json` filled
    and labelled with id and area, texts only if privacy allows, and a scale bar. Refused in
    privacy mode numbers_only. Returns the image and its saved path."""
    dxf = drawings.resolve_dxf(drawing, progress=_progress(ctx))
    info = render.render_region(dxf, region, wall_layers, rooms_json, max_px, privacy_mode)
    return [Image(path=info["path"]), str({k: v for k, v in info.items()})]


@tool(idempotent=False)
def find_rooms(drawing: str, region: list[float], wall_layers: list[str], max_opening: float = 1800.0,
               include_polygons: bool = False, privacy_mode: str | None = None,
               ctx: Context | None = None) -> RoomsResult:
    """Find rooms and shafts in one plan region with the HVACROOMS geometry (nodes and
    polygonizes the wall curves, bridges door openings up to max_opening mm, drops faces
    under 1 m2 or narrower than 400 mm). `wall_layers` are EXACT layer names (walls, columns,
    glass, doors; lines on HVAC-ROOM-SPLIT always count). Returns stats, a compact room list
    (id, kind room|shaft, area m2, label point, name, area label if any) and the rooms_json
    path for render_region / cooling_load. Polygons only with include_polygons."""
    dxf = drawings.resolve_dxf(drawing, progress=_progress(ctx))
    return rooms.find_rooms(dxf, region, wall_layers, max_opening, include_polygons, privacy_mode)


@tool()
def cooling_load(rooms_json: str, type_overrides: dict[str, str] | None = None,
                 safety_factor: float | None = None, privacy_mode: str | None = None) -> LoadResult:
    """Area-based cooling load of the rooms in a find_rooms `rooms_json`: area x W/m2 of the
    room type x safety factor, in kW. The type comes from the room name; `type_overrides`
    maps room id to a type key (e.g. {"R3": "office"}). The W/m2 table is a PLACEHOLDER until
    the user supplies theirs. Returns per-room type and kW, the total and the valid types."""
    return load.cooling_load(rooms_json, type_overrides, safety_factor, privacy_mode)


@tool(idempotent=False)
def mep_map(drawing: str, layer_map: dict[str, str | dict] | None = None, map_name: str | None = None,
            region: list[float] | None = None, privacy_mode: str | None = None,
            ctx: Context | None = None) -> MepMapResult:
    """Recognise the pipe and single-line duct layers of a drawing from another office and
    normalise them to the template standard (EIA_1 ...), guessing missing sizes from the text
    near each pipe. Nothing is written to the drawing (the HVACNORM command in AutoCAD applies
    the saved result with preview + Yes/No).

    Call it first with only `drawing`: you get `proposal` (per layer: proposed system code,
    how many size labels point at it and which systems they name, a layer-name guess, length,
    sample labels), `system_codes` (valid codes: CHWS CHWR CWS CWR HWS HWR COND RP for HVAC
    pipes with template layers; WS DHW WW SW RW VP PW FP SP CA N2 AR GAS for other pipes; SA RA
    OA EA TA KE SE PA MA for ducts) and a preview computed with that proposal. Check it with the
    user, then call again with `layer_map` = {exact layer name: system code} (or {layer:
    {"system", "material", "prefix"}}) and a `map_name` (the project) to save it; later calls
    may pass just `map_name`. Do not map layers that hold schematic diagrams or legends.

    Returns `stats` (length in m and the share sized by confidence: layer = the layer name
    says it, high = a label points at it, medium = carried along a straight run, low = carried
    across branches, none), `boq_preview` (length per BOQ line: a template layer when the
    system and material match the BOQ, otherwise prefix + material + size; duct area m2;
    grille counts from labels like 105x(SAG-600x600)), `issue_counts` and the first `issues`
    (override = colour/linetype/lineweight not ByLayer, overlap/duplicate, gap, curve_type =
    SPLINE/ARC, unsized, label_unused, label_conflict, system_mismatch = label names another
    system than the layer, in_block), `warnings` (e.g. a schematic sheet) and `result_json`,
    the full per-curve result for HVACNORM. `region` = [minx, miny, maxx, maxy] in mm."""
    from aitools import mep
    progress = _progress(ctx)
    dxf = drawings.resolve_dxf(drawing, progress=drawings.scaled(progress, 0.0, 0.5))
    return mep.mep_map(dxf, layer_map, map_name, region, privacy_mode,
                       progress=drawings.scaled(progress, 0.5, 1.0))


@tool()
def get_privacy_mode() -> PrivacyResult:
    """The privacy mode in force (the configured minimum) and what it means. Every tool
    accepts privacy_mode to ask for a stricter mode, never a looser one."""
    mode = privacy.effective_mode()
    return {"mode": mode, "modes": {
        "normal": "texts, names and images are returned",
        "redact": "texts kept only if area labels, room-type words or short codes; others become [text]",
        "numbers_only": "no texts and no images"}, "drawing_folders_reported": "file names only"}


@cad_tool(read_only=True)
def cad_sessions(privacy_mode: str | None = None) -> CadSessionsResult:
    """The running AutoCAD / ZWCAD sessions whose AI bridge is on (the user typed HVACAIBRIDGE, Start): session
    (pid), CAD, version, open drawing name. None: ask the user to start the bridge. Two or more: ASK the user which
    one and pass session=<pid> to the other cad tools; never choose yourself."""
    return cad_tools.cad_sessions(privacy_mode)


@cad_tool(read_only=True, idempotent=True)
def cad_drawing_info(session: int | None = None, privacy_mode: str | None = None,
                     ctx: Context | None = None) -> CadToolResult:
    """The drawing open in CAD: CAD and version, drawing name, INSUNITS, extents, every layer (objects in model
    space, locked / off / frozen), current layer, and how many objects carry each HVACAI_* tag. No selection needed."""
    return cad_tools.cad_drawing_info(session, privacy_mode, _progress(ctx))


@cad_tool(read_only=True)
def cad_selection(snapshot: bool = False, session: int | None = None, privacy_mode: str | None = None,
                  ctx: Context | None = None) -> CadToolResult:
    """What the user has selected in CAD (pickfirst): count, objects per DXF type and per layer, bbox in mm. With
    snapshot=true also a DXF copy of the selection in the local work folder (for layer_profile / render_region /
    mep_map; the full path only in privacy mode normal). Nothing selected: refused; ask the user to select first."""
    return cad_tools.cad_selection(snapshot, session, privacy_mode, _progress(ctx))


@cad_tool(read_only=True, idempotent=True)
def cad_tagged(kind: str, region: list[float] | None = None, limit: int | None = None, session: int | None = None,
               privacy_mode: str | None = None, ctx: Context | None = None) -> CadToolResult:
    """Objects the HVAC commands tagged in the open drawing: kind = rooms | loads | units | odu | risers | drafts |
    norm_tags (HVACAI_PIPE / HVACAI_DUCT size tags of HVACNORM). Per object: handle, type, layer, block, centre and
    the tag values (room id / name / area m2, load type / W/m2 / kW, unit index / kW, ...). One outdoor system can be
    several module blocks (odu.module of odu.modules): count systems by odu.system, not blocks (a copy made in CAD
    keeps the same id). region = [x1, y1, x2, y2]
    in mm keeps only objects centred inside; limit (default 2000) caps the list (total says how many matched)."""
    return cad_tools.cad_tagged(kind, region, limit, session, privacy_mode, _progress(ctx))


@cad_tool(read_only=True)
def cad_result(id: str, session: int | None = None, privacy_mode: str | None = None) -> CadResultResult:
    """The final result of an earlier cad tool call that returned status pending (the user had not answered the
    Yes/No question or the Save dialog in CAD yet): state queued | running (still waiting) | done (with the result)
    | unknown. For a propose_rooms or propose_load_units review (status review_open, id = its review_id) the state is
    review_open (the user is still checking the drafts in CAD: ask them, do not poll) | committed (rooms, or loads
    and units, written; counts in `written`) | cancelled (drafts erased) | abandoned (the drafts were erased / undone
    or the drawing was closed without Commit or Cancel; `reason`)."""
    return cad_tools.cad_result(id, session, privacy_mode)


@cad_tool(read_only=False)
def propose_norm(map_name: str | None = None, layer_map: dict[str, str | dict] | None = None,
                 min_confidence: str | None = None, fix_overrides: bool | None = None,
                 erase_duplicates: bool | None = None, move_to_standard: bool | None = None, dry_run: bool = False,
                 session: int | None = None, privacy_mode: str | None = None,
                 ctx: Context | None = None) -> NormProposalResult:
    """HVACNORM on the pipes / single-line ducts (and their size labels) the user selected in CAD: a DXF snapshot of
    the selection is normalised here with mep_normalize (sizes from the layer or the nearest label, cuts at size
    changes, BOQ-material pipes to their existing EIA_1 layer, others size-tagged, overrides reset, duplicates
    erased), then CAD shows the colour preview and the user answers Yes/No there (one undo group).

    Pass map_name = a saved project map. Without a saved map the result is status needs_map with `proposal` (layer
    -> proposed system code) and `system_codes`: confirm the table with the user, then call again with layer_map =
    {exact layer name: system code} and map_name to save it. Not passed settings keep the HVACNORM dialog's
    remembered values (min_confidence high|medium|low, fix_overrides, erase_duplicates, move_to_standard); nothing
    is saved as the dialog default. dry_run = analyse only, nothing sent to CAD. Returns stats, issues, the planned
    and written counts and `answer` (yes / no / esc / nothing_to_do)."""
    return cad_tools.propose_norm(map_name, layer_map, min_confidence, fix_overrides, erase_duplicates,
                                  move_to_standard, dry_run, session, privacy_mode, _progress(ctx))


@cad_tool(read_only=False)
def propose_ductline(default_size: str | None = None, default_layer: str | None = None,
                     weld_tolerance: float | None = None, erase_lines: bool | None = None,
                     size_mode: str | None = None, preset: str | None = None, fill_cmh: float | None = None,
                     terminals: list[dict] | None = None, flex_to_terminals: bool | None = None,
                     flex_mm: float | None = None, flex_diameter: float | None = None,
                     session: int | None = None, privacy_mode: str | None = None,
                     ctx: Context | None = None, labels: str | None = None,
                     continue_existing: bool | None = None) -> CadToolResult:
    """HVACDUCTLINE on the single-line ducts of ONE system the user selected in CAD: CAD asks the user to PICK THE
    FAN / AHU END of the network, then previews the duct blocks and fittings and asks Yes/No (one undo group).
    Sizes come from HVACNORM tags; untagged lines get default_size (e.g. 300x300, D250); runs of unknown system go
    on default_layer (a duct layer of the drawing or template). weld_tolerance in mm (1-1000), erase_lines = erase
    the single lines (otherwise kept without their size tag). Not passed values keep the dialog's remembered ones.
    size_mode = tags (default, as above) | fixed (default_size for every line) | calculate: after the pick, the
    airflow and duct SIZE TABLE opens in CAD for the USER (terminals with their airflow, segments with sizes,
    warnings); the user edits airflows and sizes and presses Apply or Cancel, then sees the preview and answers
    Yes/No. The AI never decides a size: it can only pass preset (supply | return | emergency | process; default the
    preset of the lines' HVACNORM system), fill_cmh (CMH for terminals with no reading) and terminals =
    [{point: [x, y], cmh}] (airflow per terminal, the terminal nearest the point within 500 mm; unmatched ones are
    listed). Calculated ducts carry HVACAI_FLOW (check them later with the user's HVACDUCTCHECK).
    flex_to_terminals: a straight flexible duct of flex_mm (300-3000, default 1500) at every diffuser end; diameter
    from the sizing table in calculate mode, else flex_diameter (default 250).
    labels = none | size ("500x400") | size_flow ("500x400 / 3600 CMH", calculate only); default none, in calculate the
    user's last choice. continue_existing (default true): when an existing duct ends at the start of the lines, the new
    ducts are moved onto its centre line and joined to it, with a reducer to another size (named in `reports`).
    Returns runs drawn / failed with reasons and `answer` (yes / no / esc / cancelled = the user closed the table;
    with calculate also `sizing`: preset, terminals read, the sizes the user applied).
    Long waits for the table are normal: if the call returns status pending, ask the user, then cad_result(id)."""
    return cad_tools.propose_ductline(default_size, default_layer, weld_tolerance, erase_lines, session,
                                      privacy_mode, _progress(ctx), size_mode, preset, fill_cmh, terminals,
                                      flex_to_terminals, flex_mm, flex_diameter, labels, continue_existing)


@cad_tool(read_only=False)
def propose_water_sizes(pipe_type: str | None = None, plant_end: str | list[float] = "pick",
                        terminals: list[dict] | None = None, fill_kw: float | None = None,
                        delta_t: float | None = None, cop: float | None = None, diversity: float | None = None,
                        min_dn: int | None = None, session: int | None = None, privacy_mode: str | None = None,
                        ctx: Context | None = None) -> CadToolResult:
    """HVACWATERSIZE on the single-line chilled / condenser / hot water pipes of ONE network (supply or return) that
    the user selected in CAD. plant_end = "pick" (default: the USER PICKS the plant end, the chiller / pump / riser, in
    CAD) or [x, y] in mm. The load and pipe SIZE TABLE then opens in CAD for the USER (terminals with kW read from
    the drawing, segments with DN sizes, velocity, Pa/m, warnings); the user edits loads and sizes and presses Apply,
    which moves the pipes onto the template layers EIA_1 <type> DN<n> (cutting only where the size changes; one undo
    group: U once), or Cancel. The AI never decides a size: it only passes pipe_type (CHWS | CHWR | CWS | CWR | HWS |
    HWR; default the dialog's remembered one), terminals = [{point: [x, y], kw}] (the load of a terminal, the terminal
    nearest the point within 500 mm; unmatched ones are listed), fill_kw (kW for terminals with no reading), delta_t
    (K, 1-20, default 5), cop (condenser water, 1-15), diversity (0-1) and min_dn (smallest DN, default 20); values not
    passed keep the dialog's remembered ones and nothing is saved. Sizes follow the ASHRAE limits (up to DN50 1.2 m/s;
    above 400 Pa/m and 3 m/s) on the user's steel pipe table DN15-DN600. Returns `answer` applied | cancelled | esc,
    the root, the settings, the loads and sizes per segment (kW, m3/h, DN, m/s, Pa/m) and the count of segments per
    DN. Long waits for the table are normal: if the call returns status pending, ask the user, then cad_result(id)."""
    return cad_tools.propose_water_sizes(pipe_type, plant_end, terminals, fill_kw, delta_t, cop, diversity, min_dn,
                                         session, privacy_mode, _progress(ctx))


@cad_tool(read_only=False)
def export_boq(contingency_factor: float | None = None, gauge_bands: list[dict] | None = None,
               shaft_pipes: list[dict] | None = None, file_name: str | None = None, session: int | None = None,
               privacy_mode: str | None = None, ctx: Context | None = None) -> CadToolResult:
    """HVACQTO on the objects the user selected in CAD: the BOQ workbook (SpreadsheetML .xml, the VRV quotation
    layout). CAD shows its Save dialog EVERY time and the user chooses folder and name; file_name is only the
    suggested name. Cancel gives answer cancelled (no file). contingency_factor (e.g. 1.05), gauge_bands =
    [{from, to, thickness}] mm (last band without to), shaft_pipes = [{kind: duct|steel|condensate|ppr|hdpe|
    upvc_waste, size, height_m, count}]; not passed values keep the HVACQTO dialog's remembered ones. The drawing
    is not changed. Returns answer saved / cancelled / nothing_to_do, the file name and the row counts per group."""
    return cad_tools.export_boq(contingency_factor, gauge_bands, shaft_pipes, file_name, session, privacy_mode,
                                _progress(ctx))


@cad_tool(read_only=False)
def propose_rooms(wall_layers: list[str] | None = None, max_opening: float | None = None,
                  min_room_area_m2: float | None = None, min_room_width: float | None = None,
                  text_height: float | None = None, dry_run: bool = False, review: bool = True,
                  session: int | None = None, privacy_mode: str | None = None,
                  ctx: Context | None = None, reopen: bool = False, floor_gap_mm: float | None = None) -> CadToolResult:
    """HVACROOMS on the floor plan the user selected in CAD: a DXF snapshot of the selection is searched here with
    arch_rooms (walls noded and polygonized, door openings up to max_opening mm bridged, faces under min_room_area_m2
    or narrower than min_room_width mm dropped, HKT / X-marked faces are shafts).

    review=true (default): the rooms are written in CAD as DRAFTS (layer HVAC-ROOM-DRAFT, one undo group) and the
    REVIEW WINDOW opens there; this call returns status review_open AT ONCE with review_id, the counts and the rows.
    The user then checks the rooms in CAD (rename, room / shaft, delete, edit outlines with grips) and presses Commit
    (closed outlines on HVAC-ROOM with HVACAI_ROOM data and name / area labels, replacing earlier rooms in the
    selected area) or Cancel (drafts erased). That can take minutes or hours: do NOT call propose_loads or any next
    step, tell the user you wait for their review, ask when they are done, then call cad_result(id=review_id): state
    review_open (still reviewing) | committed (written counts) | cancelled | abandoned (drafts erased / undone or the
    drawing closed). A second review is refused while one is open in the drawing. review=false: CAD previews the rooms
    and the user answers Yes/No there (one undo group, answer yes / no / esc), as before.

    Without wall_layers the result is status needs_wall_layers with the selection's layers (objects inside blocks
    counted) and suggested_walls: confirm the wall, column, glass, door and facade layers with the user, then call
    again with wall_layers = [exact layer names]. Values not passed keep the HVACROOMS dialog's remembered ones; nothing
    is saved as the dialog default. dry_run = find only, nothing sent to CAD. Returns found (rooms, shafts, area, rows)
    and `answer` (review_open | yes / no / esc / nothing_to_do; with yes also the written count).

    reopen=true: reopen the committed rooms the user selected (HVAC-ROOM) in the review window; no wall_layers needed.

    Room ids are floor ids: "<floor><2-digit number>" (101, 102, ... 201; 3 digits on a floor of more than 99 rooms),
    given by CAD, NOT arch_rooms' R1...; the review list is sorted by floor (left to right, then top to bottom), then rows.
    Floors = closed polylines the USER drew on layer HVAC-FLOOR (a text inside names the floor, "T3" = 3; you never draw
    them); rooms outside any frame are grouped when their boxes are closer than floor_gap_mm (100 to 100000, default
    4000 or the dialog's value). Ids of a review stay while it is open; Commit renumbers per floor in list order."""
    return cad_tools.propose_rooms(wall_layers, max_opening, min_room_area_m2, min_room_width, text_height, dry_run,
                                   session, privacy_mode, _progress(ctx), review, reopen, floor_gap_mm)


@cad_tool(read_only=False)
def propose_loads(type_overrides: dict[str, str] | None = None, w_per_m2: dict[str, float] | None = None,
                  safety_factor: float | None = None, dry_run: bool = False, session: int | None = None,
                  privacy_mode: str | None = None, ctx: Context | None = None,
                  rooms: list[dict] | None = None) -> CadToolResult:
    """HVACLOAD on the room outlines (HVAC-ROOM, made by propose_rooms / HVACROOMS) the user selected in CAD: the room
    type comes from the room name, load = area x W/m2 of the type x safety factor, computed here with heat_load; CAD
    prints the table and the user answers Yes/No there (one undo group): HVACAI_LOAD data on each room, a kW line on
    its label and the CSV summary next to the drawing, as HVACLOAD. The W/m2 table holds PLACEHOLDER values until the
    user sends theirs: always say so. type_overrides = {room id or handle: type key}, w_per_m2 = {type key: W/m2} for
    this call only (the table file is never changed), safety_factor 0.5-3 (default: the HVACLOAD dialog's remembered
    value). rooms = [{room: id or handle, type, w_per_m2}] per room (this call only). dry_run = compute only, nothing sent
    to CAD. Returns found (rows, total kW), room_types and `answer`."""
    return cad_tools.propose_loads(type_overrides, w_per_m2, safety_factor, dry_run, session, privacy_mode,
                                   _progress(ctx), rooms)


@cad_tool(read_only=False)
def propose_units(max_kw: float | None = None, max_units: int | None = None, clearance: float | None = None,
                  tolerance_pct: float | None = None, session: int | None = None, privacy_mode: str | None = None,
                  ctx: Context | None = None, family: str | None = None,
                  rooms: list[dict] | None = None, wall_mm: float | None = None, gap_along_mm: float | None = None,
                  gap_across_mm: float | None = None, rows: int | None = None,
                  row_facing: str | None = None, gap_back_mm: float | None = None) -> CadToolResult:
    """HVACPLACEUNITS on the room outlines the user selected in CAD (rooms with a load from propose_loads; others are
    listed in rooms_without_load): per room the smallest Daikin cassette (FCU-CAS-n kW of the template) covering the
    load within tolerance_pct (default 3), split into equal units above max_kw (default 16 kW, index 140) up to
    max_units (default 6), placed wall_mm (= clearance, non-ducted) from the walls; CAD previews them and the user answers
    Yes/No there (one undo group; earlier units of the same rooms are replaced). Values not passed keep the dialog's
    remembered ones. family = the project default unit family (FCU-CAS cassette, FCU-WALL, FCU-DUCT, FCU-CES
    ceiling-suspended VRV, IU-CAS, IU-WALL, IU-DUCT, IU-AP-TRAN, IU-TU-DUNG, IDU; default the dialog's, the cassette); rooms = [{room: id, family, variant,
    flex_mm}] gives a room its own family, and for a ducted / packaged unit the assembly variant (1, 2, ...; default the
    room type's profile) and the flexible duct length (300-3000 mm); also model (unit kW of the room's family, e.g. 7.1; smaller
    than the load = placed with a warning), units (count), offset_mm (ducted unit to wall), wall_mm / gap_along_mm / gap_across_mm / gap_back_mm / rows / row_facing (this room's spacing, see below) and reach_mm (300-30000: distance
    from the unit body to its farthest supply diffuser; the straight rigid REC_ duct is lengthened first, then the flexible
    ducts, only as far as the room allows; shorter than the sample = the rigid duct is cut, never below 200 mm; default the
    profile's, else as the sample). type / w_per_m2 are refused (use propose_loads rooms). Ids not found are listed in
    rooms_not_found. The user still decides in CAD (Yes/No). Returns per room the family, model and count (ducted: variant,
    flex_mm and reach_mm = the distance as placed, so the AI can tell the sample's), and `answer`.
    Spacing (plan S6, all optional): wall_mm = minimum distance to EVERY wall (0-5000; for ducted units measured to the supply
    diffuser EDGES; default 0 for wall units, 2000 for the other non-ducted families; ducted: when wall_mm is not set at any level
    the old offset_mm is used); gap_along_mm = clear distance between neighbours in a row, gap_across_mm = between
    rows (each 0 = automatic equal spread, else 300-10000; 1-299 is refused); rows = number of rows (0 = automatic: wall /
    ceiling / floor units and ducted units use one row; 1-10). row_facing = same | face | back (ducted units and cassettes
    only; same = all rows one way; face / back = rows alternate head to head / back to back, gap_across_mm default 3000).
    gap_back_mm (0 = not set, else 300-10000) = the clear distance between two rows that stand back to back (rear to rear):
    gap_across_mm then applies to the face-to-face pairs only; measured between the nearest solid parts (unit body rear edge
    or diffuser / grille edge). Without back-to-back rows (row_facing same, one row) it has no effect (a note is returned).
    Precedence: the room's own item or
    review row > the project values of this call > the room type (get_unit_profiles) > the defaults. Gaps win over the wall
    distance, with a warning. clearance = old name of wall_mm for non-ducted units; ducted units use wall_mm only (both given and different is refused).
    An unknown variant is refused with the list of valid ones."""
    return cad_tools.propose_units(max_kw, max_units, clearance, tolerance_pct, session, privacy_mode, _progress(ctx),
                                   family, rooms, wall_mm, gap_along_mm, gap_across_mm, rows, row_facing, gap_back_mm)


@cad_tool(read_only=False)
def propose_load_units(safety_factor: float | None = None, max_kw: float | None = None, max_units: int | None = None,
                       clearance: float | None = None, tolerance_pct: float | None = None, review: bool = True,
                       session: int | None = None, privacy_mode: str | None = None,
                       ctx: Context | None = None, family: str | None = None,
                       rooms: list[dict] | None = None, wall_mm: float | None = None, gap_along_mm: float | None = None,
                       gap_across_mm: float | None = None, rows: int | None = None,
                       row_facing: str | None = None, gap_back_mm: float | None = None) -> CadToolResult:
    """HVACLOADUNITS on the room outlines (HVAC-ROOM, from propose_rooms / HVACROOMS) the user selected in CAD: ONE
    review window for the loads AND the indoor units. heat_load runs in the add-in (room type from the name, load = area
    x W/m2 x safety factor; the W/m2 table holds PLACEHOLDER values: always say so), the Daikin cassettes are chosen and
    placed as DRAFTS (real FCU-CAS-n kW blocks, tag HVACAI_UNITDRAFT) and the window opens in CAD; this call returns
    status review_open AT ONCE with review_id, totals and one row per room (type, W/m2, kW, model, units, flags).
    The user then checks and edits in CAD (room type, W/m2, model and number of units, moves units, skips rooms,
    safety factor) and presses Commit (HVACAI_LOAD data, kW lines on the labels, the CSV and HVACAI_PLACED units,
    exactly what propose_loads + propose_units write; one undo group) or Cancel (draft units erased, nothing written).
    That can take minutes or hours: do NOT call propose_routes or another step, tell the user you wait for their review,
    ask when they are done, then call cad_result(id=review_id): state review_open (still reviewing) | committed
    (written: rooms, units, total_kw, csv_file) | cancelled | abandoned (drafts erased / undone, the drawing closed).
    A second review is refused while one is open in the drawing. safety_factor 0.5-3, max_kw, max_units, clearance (= wall_mm of non-ducted units only),
    tolerance_pct as in propose_loads / propose_units (not passed = the dialogs' remembered values; nothing is saved).
    family and rooms = [{room: id, type, w_per_m2, family, model, units, variant, flex_mm, offset_mm, reach_mm, wall_mm, gap_along_mm,
    gap_across_mm, gap_back_mm, rows, row_facing}] as in propose_units
    plus the room type and W/m2 per room; they are applied as the window's own edits, the user changes them there;
    room_options_refused / rooms_not_found list what could not be applied.
    Spacing (plan S6, all optional): wall_mm = minimum distance to EVERY wall (0-5000; for ducted units measured to the supply
    diffuser EDGES; default 0 for wall units, 2000 for the other non-ducted families; ducted: when wall_mm is not set at any level
    the old offset_mm is used); gap_along_mm = clear distance between neighbours in a row, gap_across_mm = between
    rows (each 0 = automatic equal spread, else 300-10000; 1-299 is refused); rows = number of rows (0 = automatic: wall /
    ceiling / floor units and ducted units use one row; 1-10). row_facing = same | face | back and gap_back_mm (0 or 300-10000, back-to-back rows) as in propose_units.
    Precedence: the room's own item or
    review row > the project values of this call > the room type (get_unit_profiles) > the defaults. Gaps win over the wall
    distance, with a warning. clearance = old name of wall_mm for non-ducted units; ducted units use wall_mm only (both given and different is refused).
    review=false is refused: propose_loads then propose_units stay as the Yes/No flow."""
    return cad_tools.propose_load_units(safety_factor, max_kw, max_units, clearance, tolerance_pct, review, session,
                                        privacy_mode, _progress(ctx), family, rooms, wall_mm, gap_along_mm,
                                        gap_across_mm, rows, row_facing, gap_back_mm)


@cad_tool(read_only=False)
def move_unit(room: str | None = None, unit: int | None = None, target: str | list[float] = "pick",
              offset_mm: float | None = None, rotation: float | None = None, session: int | None = None,
              privacy_mode: str | None = None, ctx: Context | None = None, keep_diffusers: bool = False) -> CadToolResult:
    """Moves ONE unit block that the user selected in CAD (a placed indoor unit, HVACAI_PLACED, or a draft unit of an
    open loads and units review) together with the parts of its assembly (boxes, diffusers, VCDs, flexible ducts of a
    ducted / packaged unit) as one rigid group; the sample, the variant and the flexible duct lengths stay as they are.
    target = "pick" (default: the USER PICKS the new position of the unit's insertion point in CAD), [x, y] in mm, or a
    wall side of its room: "north" | "south" | "east" | "west" (a side of the room's bounding box; offset_mm, default 0,
    is the distance from that side to the nearest edge of the unit with its parts). rotation = the block rotation in
    degrees the unit ends with (default: it keeps its own; turned about its insertion point). room (the room id) and
    unit (the number in the room) name the unit when the selection holds several. The U4b checks run again on the
    moved parts (flexible duct over 3 m, diffuser outside the room, part crossing the wall, new overlap): the NEW
    problems come back in new_warnings. keep_diffusers=true (default false; ducted / packaged units, no rotation): the
    SUPPLY DIFFUSERS stay where they are (and the parts past the straight rigid REC_ duct: VCDs, branches), that duct is
    lengthened when the unit moves away from them or cut (200 mm at least) when it moves closer, then the flexible ducts
    are drawn again and take the rest (rigid duct first); the reply has rigid_duct (from_mm / to_mm) and flex_warnings
    (over 3000 mm). CAD previews the group and the user answers Yes/No there (one undo group: U
    once). The parts' footprints are their extents. Returns `answer`, the unit, from / to, the rotation and the warnings."""
    return cad_tools.move_unit(room, unit, target, offset_mm, rotation, session, privacy_mode, _progress(ctx), keep_diffusers)


@cad_tool(read_only=True)
def review_read(review_id: str | None = None, kind: str | None = None, session: int | None = None,
                privacy_mode: str | None = None, ctx: Context | None = None) -> CadToolResult:
    """Rows (values, flags), summary and kind (rooms | load_units) of the OPEN review window of review_id. Refused
    when it has ended (committed / cancelled / abandoned). If the USER opened the window by hand (HVACROOMS /
    HVACREVIEW / HVACLOADUNITS) leave review_id out and pass kind (rooms | load_units; needed only when both are
    open): the reply carries the review_id to use next (and for cad_result). cad_drawing_info lists review_windows.
    Rows come in the window's order (floor left to right then top to bottom, rows top to bottom, left to right) and each
    has `floor` (the number in the id: room 203 is on floor 2); rooms may carry floor_warnings (duplicate / unreadable
    HVAC-FLOOR frame numbers). Ids are floor ids ("101"); an id given in an open review stays until Commit renumbers.
    load_units rows also carry wall_mm / gap_along_mm / gap_across_mm / gap_back_mm / rows / row_facing (the row's own values; gap_back_mm only when set), `unit_kw_total` (model kW x units of the row, null without a choice) and `variants` (the
    assembly ids valid for the row's family: set_variant and rooms[].variant refuse any other id and list the valid ones)."""
    return cad_tools.review_read(review_id, session, privacy_mode, _progress(ctx), kind)


@cad_tool(read_only=False)
def review_edit(review_id: str | None, ops: list[dict], kind: str | None = None, session: int | None = None,
                privacy_mode: str | None = None, ctx: Context | None = None) -> CadToolResult:
    """Edits the OPEN review window of review_id, the window shows it; one undo group per call. For a window the USER
    opened by hand pass review_id = null and kind (rooms | load_units). ops in order, e.g.
    {op: "set_wm2", id: "102", value: 200}. rooms: rename(name), shaft, set_type(kind room|shaft), delete,
    move_vertex(index, x, y). load_units: set_type(type), set_wm2(value), set_safety(value), set_model(model kW, count),
    auto_model, skip, reset_units, move_unit(index, x, y, keep_diffusers: true = the supply diffusers stay, the rigid duct
    between takes the move, then the flexes), set_family(family), set_variant(variant), set_flex(value mm),
    set_offset(value mm), set_wall(value mm 0-5000), set_gap_along(value mm), set_gap_across(value mm) (0 = automatic, else
    300-10000; 1-299 is accepted with a warning), set_rows(value 0-10, 0 = automatic), set_facing(value same | face | back, none = not set), set_gap_back(value mm, 0 or 300-10000, none / empty = not set: back-to-back row gap)
    (spacing of the row's units, see propose_units), set_reach(value mm 300-30000, 0 = the profile's: unit to supply diffusers, the assemblies are
    redrawn where the units stand, rigid duct first then flexible ducts, within the room), move_part(index, part e.g. "p4",
    x, y: one box / VCD / diffuser of the unit's assembly), reconnect_flex (redraw the row's flexible ducts between their
    moved end parts; when ALL diffusers after a straight rigid duct were moved further, that duct is lengthened first and the
    flexible ducts keep the rest; over 3000 mm is warned). No commit / cancel: the user presses them. Returns per-op results
    and the touched rows."""
    return cad_tools.review_edit(review_id, ops, session, privacy_mode, _progress(ctx), kind)


@cad_tool(read_only=False)
def propose_risers(kind: str, pair: bool | None = None, preset: str | None = None, pipe_type: str | None = None,
                   delta_t: float | None = None, cop: float | None = None, diversity: float | None = None,
                   min_dn: int | None = None, floors: list[dict] | None = None, schedule_point: list[float] | None = None,
                   session: int | None = None, privacy_mode: str | None = None,
                   ctx: Context | None = None) -> CadToolResult:
    """HVACMEPRISER: duct, water (chilled / condenser / hot) or drain RISERS through a shaft, one block per riser per
    floor, a size label per floor and a schedule. kind = duct | water | drain. pair (default true; not for a drain) =
    supply + return risers; with pair=false a duct needs preset = supply | return | emergency | process. Water: pipe_type
    (CHWS | CHWR | CWS | CWR | HWS | HWR), delta_t, cop, diversity, min_dn as in propose_water_sizes. floors =
    [{name, height_mm (default 3600), demand, demand_unit}] in the order the USER picks the floors in CAD, the FARTHEST
    floor from the source first (a floor's riser carries its own demand and that of every floor before it): demand = the
    floor's own airflow in CMH (duct), kW (water / drain) or LPM (water, demand_unit "lpm"); without a demand it is read
    from the drawn network of the floor or typed in the table. No selection is needed: the USER picks the reference
    point of each floor (the same feature on every floor), the shaft outline / inner corner / direction and the schedule
    point in CAD (or schedule_point = [x, y]), then the riser SIZE TABLE opens in CAD: the user edits heights, demands and
    sizes and presses Apply, and answers the last Yes/No. The AI never decides a size. Nothing is written before that
    Yes (one undo group: U once). Returns `answer` applied | cancelled | no | esc, the floors with their demands, the
    blocks with sizes and lengths (HVACQTO counts them) and warnings (shaft fit, overlap). Long waits for the user are
    normal: if the call returns status pending, ask the user, then cad_result(id)."""
    return cad_tools.propose_risers(kind, pair, preset, pipe_type, delta_t, cop, diversity, min_dn, floors, schedule_point,
                                    session, privacy_mode, _progress(ctx))


@cad_tool(read_only=True, idempotent=True)
def get_unit_profiles() -> UnitProfilesResult:
    """unit_profiles.json (no CAD needed): per room type (bedroom, living, office, meeting, corridor, other) the unit
    family, the assembly variant (id = number of supply diffusers, 1, 2, ...), the flexible duct length flex_mm
    (300-3000), the unit offset from the wall offset_mm and the unit to supply diffuser distance reach_mm (0 = as the
    sample assembly) that ducted / packaged units use when placed by propose_units / propose_load_units. Also wall_mm /
    gap_along_mm / gap_across_mm / gap_back_mm / rows / row_facing per room type when the file sets them (null = not set; see propose_units for their
    meaning). Also lists the catalog family names."""
    return cad_tools.get_unit_profiles()


@cad_tool(read_only=False, idempotent=True)
def set_unit_profile(room_type: str, family: str | None = None, variant: str | None = None,
                     flex_mm: float | None = None, offset_mm: float | None = None,
                     reach_mm: float | None = None, wall_mm: float | None = None, gap_along_mm: float | None = None,
                     gap_across_mm: float | None = None, rows: int | None = None,
                     row_facing: str | None = None, gap_back_mm: float | None = None) -> UnitProfileEditResult:
    """Edits one room type of unit_profiles.json (no CAD needed; this writes the file in the repository, say so):
    room_type bedroom | living | office | meeting | corridor | other; family a catalog name (see get_unit_profiles),
    variant the assembly id (1, 2, 4, 1b), flex_mm 300-3000, offset_mm 0-5000 (distance of the unit from the wall),
    reach_mm 300-30000 (distance from the unit to its farthest supply diffuser: the rigid duct is lengthened first, then the
    flexible ducts, within the room) or 0 (as the sample assembly).
    wall_mm 0-5000, gap_along_mm / gap_across_mm / gap_back_mm 0 or 300-10000, rows 0-10, row_facing same | face | back: the room type's
    spacing (meanings in propose_units);
    written on the profile (ducted families) and in the file's "layout" block (other families).
    Only the fields passed change; a refused value changes nothing. The new values apply to the NEXT placement (units
    already placed or drafted are not redone). Returns before / after and the changed fields."""
    return cad_tools.set_unit_profile(room_type, family, variant, flex_mm, offset_mm, reach_mm, wall_mm, gap_along_mm,
                                      gap_across_mm, rows, row_facing, gap_back_mm)


@cad_tool(read_only=False)
def propose_routes(kinds: list[str] | None = None, target: str | list[float] = "pick", mode: str | None = None,
                   port_mode: str | None = None, min_stub: float | None = None,
                   drain_target: str | list[float] | None = None, power_target: str | list[float] | None = None,
                   pick_ports: str | None = None, cross_tolerance_mm: float | None = None, session: int | None = None,
                   privacy_mode: str | None = None, ctx: Context | None = None) -> CadToolResult:
    """HVACROUTEDRAFT on the indoor-unit blocks the user selected in CAD: rough orthogonal draft trees (kinds = refrig,
    drain, power; default the dialog's remembered ticks) from each unit's port to the target, on HVAC-DRAFT-REFRIG /
    -DRAIN / -POWER, for HVACREFRIG / HVACDRAIN / HVACPOWERWIRE afterwards. target = "pick" (default: the USER PICKS
    the riser / outdoor-unit connection point in CAD, or types Shaft there), "shaft" (centre of the nearest HVACROOMS
    shaft) or [x, y] in mm; drain_target / power_target the same for those drafts (default: target). mode = corridor
    (follows corridor / lobby rooms) | best | trunk | mst | line (the USER picks a line / polyline in CAD near its riser
    end, or draws one, as the main trunk and the units join it; a picked line is ERASED on Yes; targets must be "pick", a
    drain_target / power_target "pick" asks for a trunk of its own); port_mode = port | insertion; min_stub mm;
    cross_tolerance_mm (0-1000, default 300): power wire, facing units this close along the trunk meet at one cross. In every mode a pipe
    leaves its port straight along the port's direction (settings.port_lead mm, set in the dialog, default 500) and goes
    round the unit when the target lies behind it; `warnings` tells where that was not possible.
    pick_ports = none (default) | missing | all (port_mode port only; ignored with insertion, the result says so): before
    the routes, the USER picks the ports in CAD for each selected model (missing: only the models without a port rule;
    all: every model), one unit of the model is highlighted; Esc skips a model (it keeps its rule or ends at the
    insertion point). Picked rules are saved in the HVACROUTEDRAFT settings at once, even if the routes are answered No.
    Port offsets of models WITHOUT a picked rule are ASSUMPTIONS (default rules for FCU-CAS / IU-CAS, the template blocks
    show no ports) or the insertion point: say so; the `ports` result tells which, per model {block, source = picked |
    rule (with its pattern) | insertion, refrig / drain = [x, y, dir] in block coordinates or null}. CAD previews the
    trees and the user answers Yes/No there (one undo group). Returns per draft the polylines, length, root and
    `answer`."""
    return cad_tools.propose_routes(kinds, target, mode, port_mode, min_stub, drain_target, power_target, session,
                                    privacy_mode, _progress(ctx), pick_ports, cross_tolerance_mm)


HVAC_ASSISTANT = """\
Bạn là trợ lý HVAC đọc bản vẽ kiến trúc / MEP qua các tool của server hvac-cad. Tọa độ và kích
thước tính bằng đơn vị bản vẽ (mặc định mm).

Quy tắc bắt buộc:
- Các tool đọc file DXF không ghi gì vào bản vẽ; bản DWG chỉ được chuyển đổi từ một BẢN SAO.
- Bản vẽ ĐANG MỞ trong AutoCAD / ZWCAD chỉ được sửa qua các tool propose_* (norm, ductline, rooms,
  loads, units, routes, water_sizes, move_unit, risers), và chỉ khi người dùng bấm Yes trong CAD sau khi xem preview (mỗi lần là một nhóm Undo: gõ U một lần để
  hoàn tác). export_boq không sửa bản vẽ, chỉ ghi file .xml vào chỗ người dùng chọn trong hộp Save.
- Gọi get_privacy_mode trước tiên và tuân theo chế độ đó: normal = có chữ và hình; redact = chữ
  không phải nhãn diện tích / loại phòng / mã ngắn bị thay bằng [text]; numbers_only = không chữ,
  không hình (render_region bị từ chối). Chỉ được truyền privacy_mode chặt hơn, không lỏng hơn.
- Không đoán tên layer: luôn dùng ĐÚNG tên layer mà layer_profile trả về.

Các bước cho bản vẽ kiến trúc (tính tải lạnh):
1. list_drawings: xem có bản vẽ nào{drawing_hint}. Bản DWG lớn chuyển đổi có thể mất vài phút.
2. drawing_overview: tìm các mặt bằng (kind = plan), tiêu đề, tầng và bbox_mm. Hỏi người dùng
   muốn làm mặt bằng nào nếu có nhiều.
3. layer_profile với region = bbox_mm của mặt bằng đó: chọn layer tường, cột, kính, cửa (dựa vào
   suggested, parallel_mm 100-300 mm của tường đôi, door_arcs). Nói rõ lựa chọn với người dùng.
4. render_region (nếu chế độ riêng tư cho phép) với wall_layers vừa chọn để nhìn và kiểm tra.
5. find_rooms với region và wall_layers là tên layer CHÍNH XÁC; xem số phòng, diện tích, cảnh
   báo; có thể render_region lại với rooms_json để kiểm tra phòng bị dính hoặc hở.
6. cooling_load với rooms_json: tải lạnh theo diện tích x W/m2 theo loại phòng x hệ số an toàn.
   Luôn nói rõ: các giá trị W/m2 trong bảng hiện là GIÁ TRỊ TẠM (placeholder) cho đến khi người
   dùng gửi bảng của họ, nên kết quả kW chỉ để tham khảo. Có thể sửa loại phòng bằng type_overrides.

Bản vẽ MEP của văn phòng khác (ống và ống gió nét đơn):
1. mep_map chỉ với drawing: nhận proposal (layer -> mã hệ thống) và bản xem trước BOQ.
2. Trình bày bảng layer -> hệ thống cho người dùng và XÁC NHẬN với họ; không map layer sơ đồ
   nguyên lý hoặc chú giải.
3. Gọi lại mep_map với layer_map đã xác nhận và map_name (tên dự án) để lưu map; lần sau chỉ cần
   map_name. Báo cáo stats (độ tin cậy kích thước), boq_preview, issue_counts và warnings.
   Kết quả result_json dùng cho lệnh HVACNORM trong AutoCAD.

Làm việc trên bản vẽ ĐANG MỞ trong CAD (cầu nối AI):
1. Người dùng nạp add-in, mở bản vẽ (nên là BẢN SAO bản vẽ thầu) và gõ HVACAIBRIDGE, chọn Start.
   cad_sessions: không có phiên -> nhắc người dùng làm bước này; từ 2 phiên -> HỎI người dùng dùng
   phiên nào rồi truyền session=<pid>, không tự chọn.
2. Người dùng phải CHỌN đối tượng trong CAD (quét chọn) TRƯỚC khi hỏi. Tool báo chưa chọn gì ->
   nhắc người dùng chọn rồi gọi lại; không tự gọi lại khi họ chưa trả lời. cad_selection cho biết
   số đối tượng theo layer để xác nhận vùng chọn.
3. Chuẩn hoá ống của văn phòng khác: propose_norm(map_name=...). Nếu status = needs_map: trình bày
   bảng proposal, xác nhận với người dùng, gọi lại với layer_map và map_name. CAD hiện preview màu,
   người dùng bấm Yes/No trong CAD.
4. Vẽ ống gió từ nét đơn (một hệ thống mỗi lần): propose_ductline. Báo người dùng BẤM ĐẦU QUẠT /
   AHU trong CAD, xem preview rồi bấm Yes/No. Muốn tính cỡ từ lưu lượng: size_mode="calculate" (có thể kèm
   preset, fill_cmh, terminals); BẢNG lưu lượng / cỡ mở trong CAD cho NGƯỜI DÙNG sửa rồi bấm Apply: AI không chọn
   cỡ, chỉ chuyển số liệu. answer = cancelled là người dùng đóng bảng: không tự gọi lại.
4b. Tính cỡ ống nước (CHWS/CHWR/CWS/CWR/HWS/HWR) của một mạng nét đơn: người dùng chọn các đường rồi
   propose_water_sizes(pipe_type=...). Báo người dùng BẤM ĐẦU NHÀ MÁY (plant_end="pick") hoặc cho [x, y]; bảng
   tải / cỡ ống mở trong CAD, người dùng sửa và bấm Apply (answer = applied) hoặc Cancel. Tool có thể chờ lâu:
   status pending thì hỏi người dùng rồi cad_result(id).
4c. Ống đứng (HVACMEPRISER) ống gió / nước / nước ngưng qua hộc kỹ thuật: propose_risers(kind="duct" | "water" | "drain",
   pair=true cho cặp cấp + hồi, preset khi pair=false, pipe_type / delta_t / ... cho nước, floors=[name, height_mm, demand]
   theo thứ tự người dùng bấm các tầng: tầng XA nguồn nhất trước; demand là lưu lượng CMH (gió) hoặc kW / LPM (nước) của
   riêng tầng đó). Không cần chọn trước: NGƯỜI DÙNG bấm điểm chuẩn từng tầng, hộc kỹ thuật (đường bao, góc trong, hướng) và
   điểm đặt bảng thống kê trong CAD, bảng cỡ mở trong CAD cho họ sửa rồi bấm Apply và trả lời Yes. AI không chọn cỡ.
   answer = applied / cancelled / no / esc; cancelled, no, esc là quyết định của người dùng: không tự gọi lại.
5. Xuất BOQ vùng chọn: export_boq(contingency_factor=...). CAD hiện hộp Save: người dùng chọn thư
   mục và tên file. answer = cancelled là người dùng bấm Cancel: không tự gọi lại.
6. Phòng -> tải -> dàn lạnh -> tuyến trên mặt bằng đang chọn (mỗi bước người dùng chọn lại trong CAD):
   a. Người dùng quét chọn mặt bằng. propose_rooms không có wall_layers -> status needs_wall_layers:
      trình bày layers và suggested_walls, XÁC NHẬN layer tường / cột / kính / cửa với người dùng, rồi
      gọi lại với wall_layers (tên CHÍNH XÁC). Mặc định (review=true) CAD ghi các phòng thành BẢN NHÁP
      (HVAC-ROOM-DRAFT) và mở CỬA SỔ DUYỆT; tool trả ngay status = review_open kèm review_id. Người dùng
      kiểm tra, đổi tên, đổi phòng / hộp KT, sửa đường bao rồi bấm Commit hoặc Cancel TRONG CAD (có thể
      mất nhiều phút): KHÔNG gọi propose_loads hay bước kế, nói rõ bạn chờ họ duyệt, hỏi khi nào xong rồi
      gọi cad_result(id=review_id): review_open (còn duyệt) / committed (đã ghi phòng) / cancelled (xoá
      nháp, không ghi) / abandoned (nháp bị xoá hoặc đóng bản vẽ, không ghi). Chỉ sau committed mới sang
      bước b. review=false giữ cách cũ: preview phòng và người dùng bấm Yes/No.
   b. Người dùng chọn các phòng (HVAC-ROOM). cad_tagged(kind="rooms") để xem lại nếu cần, rồi
      propose_loads (type_overrides / w_per_m2 / safety_factor nếu người dùng muốn). Luôn nói rõ W/m2 là
      GIÁ TRỊ TẠM (placeholder). CAD in bảng tải, người dùng bấm Yes/No.
   c. Vẫn chọn các phòng: propose_units (max_kw, max_units, wall_mm). CAD hiện preview dàn lạnh.
   b+c (gộp, nên dùng khi người dùng muốn xem và sửa tải cùng dàn lạnh): propose_load_units(safety_factor=...,
      max_kw=..., max_units=...). CAD ghi tải và dàn lạnh thành BẢN NHÁP và mở MỘT CỬA SỔ duyệt; tool trả ngay
      status = review_open kèm review_id và từng dòng phòng (loại, W/m2, kW, model, số dàn). Luôn nói rõ W/m2 là
      GIÁ TRỊ TẠM. Người dùng đổi loại phòng, W/m2, model, số dàn, dời dàn, bỏ qua phòng rồi bấm Commit hoặc Cancel
      TRONG CAD: KHÔNG gọi propose_routes hay bước kế, hỏi khi nào xong rồi gọi cad_result(id=review_id) như ở bước a
      (committed = đã ghi tải + dàn, mới sang bước d). Không có đường Yes/No cho tool này (review=false bị từ chối):
      muốn Yes/No thì dùng propose_loads rồi propose_units.
   c2. Họ dàn lạnh theo phòng: propose_units / propose_load_units nhận family (họ chung: FCU-CAS cassette, FCU-WALL,
      FCU-DUCT, FCU-CES, IU-CAS, IU-WALL, IU-DUCT, IU-AP-TRAN, IU-TU-DUNG, IDU) và rooms=[room, family, variant, flex_mm] cho từng
      phòng (máy giấu trần: variant = số miệng gió cấp, flex_mm = ống mềm 300-3000 mm; không nêu thì lấy hồ sơ của loại
      phòng). Người dùng vẫn quyết định trong CAD (Yes/No hoặc cửa sổ duyệt). get_unit_profiles xem hồ sơ từng loại phòng
      (bedroom, living, office, meeting, corridor, other); set_unit_profile(room_type, family, variant, flex_mm, offset_mm,
      reach_mm + bố trí) sửa file unit_profiles.json trong kho (nói rõ với người dùng; áp dụng cho lần đặt kế tiếp, không làm lại dàn đã đặt).
      Theo từng phòng (chỉ lần gọi này): propose_loads rooms=[room, type, w_per_m2]; propose_units rooms thêm model (kW của
      họ dàn), units, offset_mm, reach_mm (khoảng cách máy tới miệng gió cấp xa nhất, 300-30000 mm: kéo dài ống gió cứng
      trước, rồi ống mềm, trong giới hạn phòng; trong cửa sổ duyệt là op set_reach, cột Reach mm); propose_load_units nhận
      cả type, w_per_m2. Dàn nhỏ hơn tải vẫn đặt, có cảnh báo: nói lại.
      Bố trí: wall_mm, gap_along_mm, gap_across_mm, gap_back_mm (0 hoặc 300-10000), rows (0 = tự động), row_facing (same | face | back), xem mô tả tool; variant sai bị từ chối.
      Khi cửa sổ duyệt đang mở: review_read(review_id) đọc các dòng, review_edit(review_id, ops) sửa theo yêu cầu của người
      dùng; Commit / Cancel luôn do NGƯỜI DÙNG bấm. Nếu người dùng tự mở cửa sổ bằng lệnh gõ (HVACROOMS / HVACREVIEW /
      HVACLOADUNITS) thì gọi KHÔNG có review_id, kèm kind="rooms" | "load_units" (cad_drawing_info cho biết review_windows);
      kết quả trả review_id để dùng tiếp và đọc kết thúc bằng cad_result(review_id).
      Dời một dàn đã đặt cùng cụm hộp gió / miệng gió / ống mềm: người dùng chọn đúng block dàn đó rồi
      move_unit(target="pick" | [x, y] | "north" / "south" / "east" / "west" kèm offset_mm, rotation tùy chọn;
      keep_diffusers=true: giữ nguyên miệng gió cấp, ống gió cứng ở giữa dài ra / ngắn lại, ống mềm nhận phần còn lại; room / unit
      khi vùng chọn có nhiều dàn). CAD hiện preview, người dùng bấm Yes/No; new_warnings là các cảnh báo MỚI do việc dời.
   d. Người dùng chọn các block dàn lạnh: propose_routes(target="pick") -> báo người dùng BẤM ĐIỂM ĐÍCH
      (ống đứng / dàn nóng) trong CAD, hoặc gõ Shaft; target="shaft" dùng hộp kỹ thuật gần nhất; hoặc
      [x, y]. Cổng ống của model chưa có quy tắc bấm tay là GIẢ ĐỊNH (xem `ports`): nói rõ; pick_ports="missing"
      (hoặc "all") để người dùng tự bấm cổng từng model trong CAD (một dàn được tô sáng, Esc bỏ qua; quy tắc được lưu
      kể cả khi trả lời No). Sau đó người dùng chạy HVACREFRIG /
      HVACDRAIN / HVACPOWERWIRE trên các tuyến nháp (next_steps).
7. answer = no / esc là quyết định của người dùng: không gọi lại, hỏi họ muốn sửa gì. status =
   pending: người dùng chưa trả lời trong CAD; gọi cad_result(id) sau (cả review_id của
   propose_rooms và propose_load_units). cad_tagged đọc lại các đối
   tượng đã gắn tag (norm_tags, rooms, loads, units, drafts ...).

Trả lời người dùng bằng tiếng Việt, ngắn gọn, nêu số liệu kèm đơn vị."""


@server.prompt(name="hvac_assistant", title="Trợ lý HVAC (đọc bản vẽ, tải lạnh, map MEP, bản vẽ đang mở)",
               description="Hướng dẫn từng bước dùng các tool hvac-cad: tìm mặt bằng, layer tường, phòng, "
                           "tải lạnh theo diện tích; map layer ống / ống gió của bản vẽ MEP văn phòng khác; và "
                           "chuẩn hoá ống, vẽ ống gió nét đơn, xuất BOQ, phòng -> tải -> dàn lạnh -> tuyến nháp "
                           "trên bản vẽ đang mở qua HVACAIBRIDGE.")
def hvac_assistant(drawing: str = "") -> str:
    """Vietnamese step-by-step instructions for the hvac-cad tools. `drawing` (optional) is
    the drawing to start with."""
    hint = f" (người dùng muốn bắt đầu với bản vẽ {drawing!r})" if drawing.strip() else ""
    return HVAC_ASSISTANT.format(drawing_hint=hint)


def main() -> None:
    _setup_logging()
    log.info("hvac-cad server starting")
    server.run("stdio")


if __name__ == "__main__":
    main()
