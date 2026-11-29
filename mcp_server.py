"""MCP server "hvac-cad": read-only tools over DXF drawings (Phase 1, docs/AI_MCP_PLAN.md).

Runs over stdio (never print to stdout here). Geometry stays local; the model only
sees compact summaries and, unless privacy forbids it, PNG renders. AutoCAD is only
used headless (accoreconsole) to convert a copy of a DWG to DXF.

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

from aitools import config, drawings, load, overview, privacy, profile, render, rooms  # noqa: E402
from aitools.schemas import (  # noqa: E402,F401  (names used by the return annotations)
    ConvertResult, DrawingRow, LoadResult, MepMapResult, OverviewResult, PrivacyResult, ProfileResult,
    RoomsResult)

log = logging.getLogger("hvac-cad")
_LOOP: contextvars.ContextVar = contextvars.ContextVar("hvac_cad_loop", default=None)


def _setup_logging() -> None:
    handler = logging.FileHandler(config.work_dir() / "mcp_server.log", encoding="utf-8")
    handler.setFormatter(logging.Formatter("%(asctime)s %(levelname)s %(message)s"))
    root = logging.getLogger()
    root.setLevel(logging.INFO)
    root.handlers[:] = [handler]


INSTRUCTIONS = """\
Read-only tools for HVAC-oriented reading of architectural / MEP drawings. All coordinates
and sizes are in the drawing units, assumed millimetres. Typical flow: list_drawings ->
drawing_overview (which plan views exist) -> layer_profile on one plan region (which layers
are walls) -> render_region to look at it -> find_rooms with the exact wall layer names ->
cooling_load. For MEP drawings from other offices: mep_map (propose which layers are which
pipe/duct system, confirm with the user, save the map, read the BOQ preview and issues).
Drawings are DXF; a DWG name is converted from a copy automatically (can take
minutes for big files). Nothing is ever written to the drawing. The cooling-load table holds
placeholder W/m2 values. get_privacy_mode tells which text/image limits apply. The prompt
hvac_assistant gives the same flow step by step (in Vietnamese)."""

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


HVAC_ASSISTANT = """\
Bạn là trợ lý HVAC đọc bản vẽ kiến trúc / MEP qua các tool của server hvac-cad. Tọa độ và kích
thước tính bằng đơn vị bản vẽ (mặc định mm).

Quy tắc bắt buộc:
- Không có gì được ghi vào bản vẽ: các tool chỉ đọc; bản DWG chỉ được chuyển đổi từ một BẢN SAO.
  Muốn đưa kết quả vào bản vẽ thì người dùng tự chạy lệnh trong AutoCAD (HVACROOMS, HVACLOAD,
  HVACNORM ...), có xem trước và hỏi Có/Không.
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

Trả lời người dùng bằng tiếng Việt, ngắn gọn, nêu số liệu kèm đơn vị."""


@server.prompt(name="hvac_assistant", title="Trợ lý HVAC (đọc bản vẽ, tải lạnh, map MEP)",
               description="Hướng dẫn từng bước dùng các tool hvac-cad: tìm mặt bằng, layer tường, phòng, "
                           "tải lạnh theo diện tích; và map layer ống / ống gió của bản vẽ MEP văn phòng khác.")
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
