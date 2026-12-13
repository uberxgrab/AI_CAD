"""MCP tools on the drawing that is OPEN in AutoCAD / ZWCAD, through the add-in's AI bridge (docs/PHASE2_PLAN.md §3).

Read tools: cad_sessions, cad_drawing_info, cad_selection, cad_tagged, cad_result.
Proposals (preview + Yes/No in CAD, one undo group each): propose_norm, propose_ductline; export_boq (the CAD Save
dialog every time; the drawing is not changed). Step 6: propose_rooms (arch_rooms.py here on the snapshot, then
apply_rooms in CAD), propose_loads (heat_load.py here, then apply_loads; the W/m2 table is a PLACEHOLDER),
propose_units and propose_routes (in the add-in; the route target is picked in CAD, the nearest shaft or a point).
Phase E of docs/SIZING_REVIEW_PLAN.md: propose_ductline size_mode=calculate and propose_water_sizes open the sizing TABLE in CAD for the
user (the AI passes airflows / loads and settings, never sizes). Phase D2 of docs/SIZING_REVIEW_PLAN.md: propose_load_units (HVACLOADUNITS: loads and indoor units as drafts in ONE review window;
review_open at once, the end is read with cad_result, as for propose_rooms).

Rules (decisions of 29/11): the selection is only the one the user made in CAD before asking (pickfirst); an empty
one is refused (nothing_selected) and the AI must ask the user to select and call again. Two CAD sessions: the AI
asks which one, never picks. Settings passed here are never saved as the dialogs' defaults (only a project map that
the user agreed to save with map_name). No DWG ever leaves the machine: propose_norm runs mep_normalize.py here, on
the DXF snapshot of the selection in the local work folder. Results follow the privacy mode (a minimum): file names
only, never folders, in redact / numbers_only; texts masked as in Phase 1.
"""
from __future__ import annotations

import json
from pathlib import Path

from . import bridge, mep, privacy, units

NOTHING_SELECTED = ("Chưa có đối tượng nào được chọn trong {cad}. Hãy nhờ người dùng chọn vùng cần xử lý trong {cad} "
                    "(quét chọn: window hoặc crossing), rồi gọi lại tool. Không tự gọi lại khi người dùng chưa trả lời. "
                    "(Nothing is selected in {cad}: ask the user to select the objects first, then call again.)")
MESSAGES = {
    "busy": "CAD đang bận (một lệnh khác đang chạy hoặc đang chờ người dùng) quá thời gian chờ; yêu cầu KHÔNG được chạy. "
            "Nhờ người dùng kết thúc lệnh đang chạy trong CAD (Esc), rồi gọi lại.",
    "no_document": "Trong CAD không có bản vẽ nào đang mở. Nhờ người dùng mở bản vẽ (bản sao) rồi gọi lại.",
    "document_changed": "Bản vẽ đang mở trong CAD không phải bản vẽ mong đợi. Hỏi người dùng muốn làm việc trên bản vẽ nào.",
    "version": "Add-in trong CAD dùng phiên bản giao thức khác: khởi động lại CAD với add-in mới.",
}
ANSWERS = {
    "yes": "Người dùng đã bấm Yes trong CAD; thay đổi đã được ghi (một nhóm Undo: gõ U một lần để hoàn tác).",
    "no": "Người dùng đã bấm No trong CAD; không có gì được ghi. Đừng tự gọi lại; hỏi người dùng muốn sửa gì.",
    "esc": "Người dùng đã bấm Esc trong CAD; không có gì được ghi. Đừng tự gọi lại.",
    "nothing_to_do": "Không có gì để thay đổi / xuất với vùng chọn này.",
    "saved": "Đã ghi file BOQ vào chỗ người dùng chọn trong hộp Save của CAD.",
    "cancelled": "Người dùng đã bấm Cancel (hộp Save hoặc bảng cỡ trong CAD); không có file / thay đổi nào được ghi. Đừng tự gọi lại.",
    "applied": "Người dùng đã kiểm tra bảng tải / cỡ ống trong CAD và bấm Apply: ống đã chuyển sang layer theo cỡ (một nhóm Undo: gõ U "
               "một lần để hoàn tác). Các cỡ là do người dùng quyết định trong bảng, không phải do AI.",
}
# propose_rooms with review (default): the review window is open in CAD; how it ends is read with cad_result(review_id).
REVIEW_MEANINGS = {
    "review_open": "Cửa sổ duyệt phòng đang mở trong CAD: các phòng là BẢN NHÁP (layer HVAC-ROOM-DRAFT) và CHƯA được ghi thành "
                   "phòng. Người dùng đang kiểm tra (đổi tên, phòng / hộp kỹ thuật, sửa đường bao, xoá) rồi bấm Commit hoặc "
                   "Cancel trong CAD. ĐỪNG gọi bước kế (propose_loads, ...) và đừng gọi lại propose_rooms: nói với người dùng "
                   "rằng bạn chờ họ duyệt xong, hỏi khi nào xong, rồi gọi cad_result(id=review_id) để biết kết quả "
                   "(committed / cancelled / abandoned); review_open = vẫn đang duyệt. Không tự gọi cad_result liên tục. "
                   "(The room review is open in CAD: the user is checking the drafts; do not call the next step, ask them, "
                   "then read the end with cad_result.)",
    "committed": "Người dùng đã bấm Commit: các phòng đã được ghi lên HVAC-ROOM (một nhóm Undo: gõ U một lần hoàn tác phần "
                 "ghi và bản nháp hiện lại). Bây giờ mới có thể sang bước kế (người dùng chọn các phòng rồi propose_loads).",
    "cancelled": "Người dùng đã bấm Cancel: bản nháp đã bị xoá, không có phòng nào được ghi. Đừng tự gọi lại; hỏi người dùng "
                 "muốn sửa gì (layer tường, lỗ hở cửa, HVAC-ROOM-SPLIT).",
    "abandoned": "Cuộc duyệt kết thúc mà người dùng không bấm Commit hay Cancel (bản nháp bị xoá hoặc hoàn tác bằng E / U, "
                 "hoặc bản vẽ đã đóng; nếu bản nháp còn thì HVACREVIEW mở lại cửa sổ). Không có phòng nào được ghi. Hỏi người "
                 "dùng muốn làm gì; đừng tự gọi lại.",
}
# propose_load_units (phase D2): the same four review states, worded for the loads and units review.
LOAD_UNITS_MEANINGS = {
    "review_open": "Cửa sổ duyệt TẢI VÀ DÀN LẠNH đang mở trong CAD: tải (kW) và dàn lạnh là BẢN NHÁP (dàn nháp là block thật, tag "
                   "HVACAI_UNITDRAFT) và CHƯA được ghi. Người dùng đang kiểm tra (loại phòng, W/m2 - là GIÁ TRỊ TẠM -, model và số "
                   "dàn, dời dàn, bỏ qua phòng) rồi bấm Commit hoặc Cancel trong CAD. ĐỪNG gọi bước kế (propose_routes, ...) và đừng "
                   "gọi lại propose_load_units / propose_loads / propose_units: nói với người dùng rằng bạn chờ họ duyệt xong, hỏi "
                   "khi nào xong, rồi gọi cad_result(id=review_id) để biết kết quả (committed / cancelled / abandoned); review_open = "
                   "vẫn đang duyệt. Không tự gọi cad_result liên tục. (The loads and units review is open in CAD: the user is "
                   "checking the drafts; do not call the next step, ask them, then read the end with cad_result.)",
    "committed": "Người dùng đã bấm Commit: tải đã được ghi (HVACAI_LOAD, dòng kW trên nhãn phòng, file CSV) và dàn lạnh đã được đặt "
                 "(HVACAI_PLACED) - một nhóm Undo: gõ U một lần hoàn tác phần ghi và bản nháp hiện lại. Nhắc lại W/m2 là GIÁ TRỊ TẠM. "
                 "Bây giờ mới có thể sang bước kế (người dùng chọn các block dàn lạnh rồi propose_routes).",
    "cancelled": "Người dùng đã bấm Cancel: dàn nháp đã bị xoá, không có tải hay dàn nào được ghi. Đừng tự gọi lại; hỏi người dùng "
                 "muốn sửa gì (loại phòng, W/m2, model dàn).",
    "abandoned": "Cuộc duyệt kết thúc mà người dùng không bấm Commit hay Cancel (dàn nháp bị xoá hoặc hoàn tác bằng E / U, bản vẽ đã "
                 "đóng, hoặc người dùng chạy lại HVACLOADUNITS và bỏ bản nháp; nếu bản nháp còn thì HVACLOADUNITS mở lại cửa sổ). Không "
                 "có tải hay dàn nào được ghi. Hỏi người dùng muốn làm gì; đừng tự gọi lại.",
}
LOAD_UNITS_TOOL = "propose_load_units"


def _review_meanings(tool: str | None, kind: str | None) -> dict:
    return LOAD_UNITS_MEANINGS if tool == LOAD_UNITS_TOOL or kind == "load_units" else REVIEW_MEANINGS


class CadToolError(Exception):
    """A refusal that the MCP server shows to the model as it is (a ToolError message)."""


def _explain(exc: bridge.BridgeError, cad: str = "CAD") -> CadToolError:
    if exc.code == "nothing_selected":
        return CadToolError(NOTHING_SELECTED.format(cad=cad))
    hint = MESSAGES.get(exc.code)
    return CadToolError(f"{exc.code}: {exc.message}" + (f" {hint}" if hint else ""))


def _session(session: int | None) -> dict:
    try:
        return bridge.pick_session(session)
    except bridge.BridgeError as exc:
        raise CadToolError(exc.message) from None


def _call(sess: dict, tool: str, args: dict | None, mode: str, progress=None, **kw) -> dict:
    try:
        return bridge.request(sess, tool, args, mode, progress=_stages(progress), **kw)
    except bridge.BridgeError as exc:
        raise _explain(exc, sess.get("cad") or "CAD") from None


STAGE_TEXT = {
    "waiting_cad_idle": "waiting for CAD to be idle",
    "waiting_user_pick": "waiting for the user to pick in CAD (fan / AHU end, the route target, riser floors / shaft / schedule, a unit's new position)",
    "waiting_yes_no": "preview shown in CAD: waiting for the user's Yes / No",
    "waiting_save_dialog": "waiting for the user in the CAD Save dialog",
    "waiting_user_table": "sizing table open in CAD: waiting for the user to check the airflows / loads and sizes and press Apply",
    "running_python": "running Python",
}


def _stages(progress):
    """Bridge ack / progress lines -> the MCP progress callback (fraction, message), increasing."""
    if progress is None:
        return None
    step = [0.1]

    def on(kind: str, reply: dict) -> None:
        step[0] = min(step[0] + 0.1, 0.9)
        if kind == "ack":
            progress(step[0], f"queued in CAD (position {reply.get('position')})")
        else:
            progress(step[0], STAGE_TEXT.get(reply.get("stage"), reply.get("stage") or "working"))
    return on


def _head(sess: dict, mode: str, reply: dict) -> dict:
    out = {"session": sess["pid"], "cad": sess.get("cad"), "status": reply["status"], "id": reply["id"], "privacy": mode}
    if reply["status"] == "pending":
        out["message"] = ("Người dùng chưa trả lời trong CAD (preview / Yes-No / hộp Save vẫn đang mở). Yêu cầu vẫn chạy "
                          f"trong CAD; gọi cad_result(id=\"{reply['id']}\", session={sess['pid']}) sau khi người dùng trả lời.")
    return out


# ---- privacy filters --------------------------------------------------------------------------------------------

def _mask(text, mode: str):
    return privacy.mask_text(text, mode) if isinstance(text, str) else text


def _name_only(path, mode: str):
    if not isinstance(path, str) or mode == "normal":
        return path
    return Path(path).name


def _filter_selection(data: dict, mode: str) -> dict:
    snap = data.get("snapshot")
    if isinstance(snap, dict):
        snap = dict(snap)
        snap["id"] = Path(snap.get("folder") or "").name
        for key in ("folder", "dxf", "handles"):
            snap[key] = _name_only(snap.get(key), mode)
        data = {**data, "snapshot": snap}
    return data


def _filter_tagged(data: dict, mode: str) -> dict:
    if mode == "normal":
        return data
    items = []
    for item in data.get("items") or []:
        item = dict(item)
        if "block" in item:
            item["block"] = _mask(item["block"], mode)
        for app, keys in (("room", ("name",)), ("riser", ("name", "floor"))):
            if isinstance(item.get(app), dict):
                item[app] = {k: (_mask(v, mode) if k in keys else v) for k, v in item[app].items()}
        if isinstance(item.get("xdata"), dict):
            item["xdata"] = {app: [_mask(v, mode) for v in values] for app, values in item["xdata"].items()}
        items.append(item)
    return {**data, "items": items}


def _filter_boq(data: dict, mode: str) -> dict:
    if mode != "normal":
        data = {k: v for k, v in data.items() if k != "path"}
    return data


def _filter_items(data: dict, mode: str) -> dict:
    """Step 6 replies: room names in "items" masked as in Phase 1; the CSV only by its file name outside normal."""
    if mode == "normal":
        return data
    data = dict(data)
    for key in ("items", "rows"):
        if isinstance(data.get(key), list):
            items = []
            for item in data[key]:
                item = dict(item)
                if "name" in item:
                    name = _mask(item.pop("name"), mode)
                    if name is not None:
                        item["name"] = name
                items.append(item)
            data[key] = items
    data.pop("csv_path", None)
    return data


def _filter_by_tool(tool: str | None, data: dict, mode: str) -> dict:
    if tool == "cad_selection":
        return _filter_selection(data, mode)
    if tool == "cad_tagged":
        return _filter_tagged(data, mode)
    if tool == "export_boq":
        return _filter_boq(data, mode)
    if tool in ("apply_rooms", "apply_loads", "propose_units", "propose_routes", LOAD_UNITS_TOOL, "review_read", "review_edit"):
        return _filter_items(data, mode)
    if isinstance(data, dict) and "path" in data:
        return _filter_boq(data, mode)
    return data


def _done(sess: dict, mode: str, reply: dict, tool: str) -> dict:
    out = _head(sess, mode, reply)
    if reply["status"] == "done":
        data = _filter_by_tool(tool, reply.get("data") or {}, mode)
        out.update(data)
        if data.get("answer") in ANSWERS:
            out["answer_meaning"] = ANSWERS[data["answer"]]
    return out


# ---- read tools -------------------------------------------------------------------------------------------------

def cad_sessions(mode: str | None = None) -> dict:
    mode = privacy.effective_mode(mode)
    sessions = []
    for s in bridge.list_sessions():
        row = {"session": s["pid"], "cad": s.get("cad"), "cad_version": s.get("cad_version"),
               "addin_version": s.get("addin_version"), "started": s.get("started"), "tools": s.get("tools")}
        if mode != "numbers_only":
            row["drawing"] = s.get("drawing")
        sessions.append(row)
    note = ("Không có phiên nào: nhờ người dùng gõ HVACAIBRIDGE, Start trong CAD đã nạp add-in." if not sessions else
            "Có nhiều phiên: hỏi người dùng dùng phiên nào rồi truyền session=<pid>." if len(sessions) > 1 else
            "Một phiên: các tool cad_* / propose_* / export_boq dùng phiên này.")
    return {"count": len(sessions), "sessions": sessions, "note": note, "privacy": mode}


def cad_drawing_info(session: int | None = None, mode: str | None = None, progress=None) -> dict:
    mode = privacy.effective_mode(mode)
    sess = _session(session)
    return _done(sess, mode, _call(sess, "cad_drawing_info", None, mode, progress), "cad_drawing_info")


def cad_selection(snapshot: bool = False, session: int | None = None, mode: str | None = None, progress=None) -> dict:
    mode = privacy.effective_mode(mode)
    sess = _session(session)
    reply = _call(sess, "cad_selection", {"snapshot": bool(snapshot)}, mode, progress)
    return _done(sess, mode, reply, "cad_selection")


def cad_tagged(kind: str, region: list[float] | None = None, limit: int | None = None, session: int | None = None,
               mode: str | None = None, progress=None) -> dict:
    mode = privacy.effective_mode(mode)
    sess = _session(session)
    args: dict = {"kind": kind}
    if region is not None:
        args["region"] = [float(v) for v in region]
    if limit is not None:
        args["limit"] = int(limit)
    return _done(sess, mode, _call(sess, "cad_tagged", args, mode, progress), "cad_tagged")


def cad_result(request_id: str, session: int | None = None, mode: str | None = None) -> dict:
    mode = privacy.effective_mode(mode)
    known = bridge.sent_tool(request_id)
    sess = _session(session if session is not None else (known[0] if known else None))
    try:
        state = bridge.result(sess, request_id, mode)
    except bridge.BridgeError as exc:
        raise _explain(exc, sess.get("cad") or "CAD") from None
    out = {"session": sess["pid"], "cad": sess.get("cad"), "id": request_id, "state": state.get("state"), "privacy": mode}
    if state.get("state") in REVIEW_MEANINGS:
        # A request that opened a review window (propose_rooms, propose_load_units): done, but the review is what the user is
        # still doing. The review's tool (or the kind the add-in reported) says which wording the model gets.
        review_state = state["state"]
        final = state.get("final") or {}
        meanings = _review_meanings(known[1] if known else None,
                                    (state.get("review") or {}).get("kind") or (final.get("data") or {}).get("kind"))
        out["status"] = review_state
        out["answer"] = review_state
        out["answer_meaning"] = meanings[review_state]
        out["review_id"] = request_id
        if review_state == "review_open":
            out.update(_filter_items(final.get("data") or {}, mode))
            out["status"] = "review_open"
            out["answer"] = "review_open"
            out["answer_meaning"] = meanings["review_open"]
        else:
            out.update(state.get("review") or {})
        return out
    if state.get("state") == "done":
        final = state.get("final") or {}
        if final.get("type") == "error":
            raise _explain(bridge.BridgeError(final.get("code") or "failed", final.get("message") or ""), sess.get("cad") or "CAD")
        data = _filter_by_tool(known[1] if known else None, final.get("data") or {}, mode)
        out["status"] = "done"
        out.update(data)
        if data.get("answer") in ANSWERS:
            out["answer_meaning"] = ANSWERS[data["answer"]]
    elif state.get("state") in ("queued", "running"):
        out["status"] = "pending"
        out["message"] = "Yêu cầu vẫn đang chờ trong CAD; gọi lại cad_result sau khi người dùng trả lời trong CAD."
        for key in ("position", "tool"):
            if key in state:
                out[key] = state[key]
    else:
        out["status"] = "unknown"
        out["message"] = "CAD không biết yêu cầu này (CAD đã khởi động lại, hoặc kết quả quá cũ)."
    return out


# ---- proposals --------------------------------------------------------------------------------------------------

def _norm_summary(result: dict, mode: str, max_issues: int = 30, max_rows: int = 40) -> dict:
    issues = []
    for issue in (result.get("issues") or [])[:max_issues]:
        row = {k: v for k, v in issue.items() if k not in ("text", "label")}
        if "text" in issue:
            t = mep._text(issue["text"], mode)
            if t is not None:
                row["text"] = t
        issues.append(row)
    return {"stats": result.get("stats"), "warnings": result.get("warnings") or [],
            "issue_counts": result.get("issue_counts") or {}, "issues": issues,
            "boq_preview": (result.get("boq_preview") or [])[:max_rows],
            "boq_rows_total": len(result.get("boq_preview") or []),
            "map": {layer: (entry or {}).get("system") for layer, entry in (result.get("map") or {}).items()}}


def propose_norm(map_name: str | None = None, layer_map: dict | None = None, min_confidence: str | None = None,
                 fix_overrides: bool | None = None, erase_duplicates: bool | None = None,
                 move_to_standard: bool | None = None, dry_run: bool = False, session: int | None = None,
                 mode: str | None = None, progress=None) -> dict:
    import mep_normalize as mn
    mode = privacy.effective_mode(mode)
    report = progress or (lambda f, m: None)
    sess = _session(session)
    if min_confidence is not None and min_confidence not in ("high", "medium", "low"):
        raise CadToolError("min_confidence must be high, medium or low.")

    # 1. The selection as a DXF snapshot in the local work folder (nothing selected -> refused, nothing asked).
    report(0.05, "snapshot of the CAD selection")
    snap_reply = _call(sess, "cad_selection", {"snapshot": True}, mode)
    selection = snap_reply.get("data") or {}
    snapshot = selection.get("snapshot") or {}
    folder = Path(snapshot.get("folder") or "")
    if not snapshot or not folder.is_dir():
        raise CadToolError("The CAD add-in wrote no snapshot of the selection.")
    drawing = _drawing_of(sess)

    # 2. The map: given now (saved under map_name when given), a saved one, or none (Python proposes; needs_map).
    note = None
    mapping = None
    saved_path = None
    if layer_map:
        mapping = {"name": map_name or "", "layers": dict(layer_map)}
        if map_name:
            saved_path = mep.save_map(map_name, layer_map)
    elif map_name:
        if map_name in mep.list_maps():
            mapping = mep.load_map(map_name)
        else:
            note = f"Chưa có map đã lưu tên {map_name!r}. Các map đã lưu: {mep.list_maps()}."

    # 3. mep_normalize.py on the snapshot, in the MCP server (CAD is not blocked meanwhile).
    report(0.2, "mep_normalize.py on the snapshot")
    request = {"version": 1, "dxf": Path(snapshot.get("dxf") or "selection.dxf").name, "out": "norm.json"}
    if mapping is not None:
        request["map"] = mapping
    (folder / "request.json").write_text(json.dumps(request, ensure_ascii=False), encoding="utf-8")
    result = mn.run_request(folder / "request.json")
    if result.get("status") != "ok":
        raise CadToolError("mep_normalize.py failed on the snapshot: " + str(result.get("message")))

    out = {"session": sess["pid"], "cad": sess.get("cad"), "privacy": mode, "map_name": map_name,
           "map_saved": _name_only(str(saved_path), mode) if saved_path else None,
           "selection": {"count": selection.get("count"), "by_type": selection.get("by_type"),
                         "by_layer": selection.get("by_layer"), "bbox": selection.get("bbox")},
           "snapshot_id": folder.name, **_norm_summary(result, mode)}
    if mapping is None:
        rows = []
        for r in (result.get("proposal") or [])[:60]:
            r = dict(r)
            r["sample_labels"] = [t for t in (mep._text(s, mode) for s in r.get("sample_labels") or []) if t]
            rows.append(r)
        out.update({"status": "needs_map", "proposal": rows,
                    "system_codes": {code: f"{info['kind']}: {info['name']}" for code, info in mn.SYSTEMS.items()},
                    "saved_maps": mep.list_maps(),
                    "message": (note + " " if note else "") +
                    "Chưa có map: trình bày bảng proposal (layer -> hệ thống) cho người dùng, XÁC NHẬN với họ, rồi gọi lại "
                    "propose_norm với layer_map = {tên layer: mã hệ thống} và map_name (tên dự án) để lưu. "
                    "Không có gì được ghi vào bản vẽ."})
        return out
    if dry_run:
        out.update({"status": "dry_run", "message": "dry_run: chỉ phân tích, không gửi sang CAD, không ghi gì."})
        return out

    # 4. Plan, colour preview, Yes/No and the writer in CAD (one undo group).
    report(0.5, "preview in CAD")
    args = {"snapshot": folder.name, "result": "norm.json"}
    if map_name:
        args["map_name"] = map_name
    for key, value in (("min_confidence", min_confidence), ("fix_overrides", fix_overrides),
                       ("erase_duplicates", erase_duplicates), ("move_to_standard", move_to_standard)):
        if value is not None:
            args[key] = value
    reply = _call(sess, "apply_norm", args, mode, progress, expect_drawing=drawing)
    applied = _done(sess, mode, reply, "apply_norm")
    out.update({k: v for k, v in applied.items() if k not in ("session", "cad", "privacy")})
    return out


def _drawing_of(sess: dict) -> str | None:
    name = sess.get("drawing") or ""
    return name or None


DUCT_SIZE_MODES = ("tags", "fixed", "calculate")
DUCT_LABELS = ("none", "size", "size_flow")
DUCT_PRESETS = ("supply", "return", "emergency", "process")
WATER_PIPE_TYPES = ("CHWS", "CHWR", "CWS", "CWR", "HWS", "HWR")
SIZING_NOTE = ("Cỡ ống do NGƯỜI DÙNG quyết định trong bảng ở CAD (xem lưu lượng / tải, sửa, bấm Apply); AI chỉ chuyển số liệu "
               "và cài đặt. (The user decides the sizes in the CAD table; the AI passes numbers and settings only.)")


def _terminals(terminals, value: str, high: float) -> list[dict] | None:
    """[{"point": [x, y], "cmh" | "kw": number}] -> the add-in's terminals (positions in mm; the nearest terminal within 500 mm)."""
    if terminals is None:
        return None
    if not isinstance(terminals, (list, tuple)) or len(terminals) > 500:
        raise CadToolError(f"terminals must be a list of {{point: [x, y], {value}: number}} (at most 500).")
    rows = []
    for i, item in enumerate(terminals):
        try:
            x, y = (float(v) for v in item["point"])
            number = float(item[value])
        except (TypeError, ValueError, KeyError):
            raise CadToolError(f"terminals[{i}] must be {{point: [x, y], {value}: number}}.") from None
        if not (0 <= number <= high):
            raise CadToolError(f"terminals[{i}]: {value} must be between 0 and {high:g}.")
        rows.append({"point": [x, y], value: number})
    return rows


def propose_ductline(default_size: str | None = None, default_layer: str | None = None,
                     weld_tolerance: float | None = None, erase_lines: bool | None = None, session: int | None = None,
                     mode: str | None = None, progress=None, size_mode: str | None = None, preset: str | None = None,
                     fill_cmh: float | None = None, terminals: list[dict] | None = None,
                     flex_to_terminals: bool | None = None, flex_mm: float | None = None,
                     flex_diameter: float | None = None, labels: str | None = None,
                     continue_existing: bool | None = None) -> dict:
    """HVACDUCTLINE on the selected single-line ducts. size_mode: tags (default: the HVACNORM tags, default_size for the
    rest), fixed (default_size everywhere) or calculate (phase E: the CAD sizing table opens for the USER, who checks the
    airflows and the sizes and presses Apply; preset supply | return | emergency | process, fill_cmh for terminals with no
    reading and terminals = [{point: [x, y], cmh}] are only inputs to that table). flex_to_terminals: a straight
    flexible duct of flex_mm (300-3000, default 1500) at every diffuser end; flex_diameter (50-1250, default 250). labels: none, size
    or size_flow (calculate only). continue_existing (default true): align to an existing duct that ends at the start."""
    mode = privacy.effective_mode(mode)
    sess = _session(session)
    args = {}
    for key, value in (("default_size", default_size), ("default_layer", default_layer),
                       ("weld_tolerance", weld_tolerance), ("erase_lines", erase_lines)):
        if value is not None:
            args[key] = value
    if size_mode is not None:
        size_mode = str(size_mode).strip().lower()
        if size_mode not in DUCT_SIZE_MODES:
            raise CadToolError("size_mode must be tags, fixed or calculate.")
        args["size_mode"] = size_mode
    if (preset is not None or fill_cmh is not None or terminals is not None) and size_mode != "calculate":
        raise CadToolError("preset, fill_cmh and terminals are only for size_mode = calculate.")
    if preset is not None:
        preset = str(preset).strip().lower()
        if preset not in DUCT_PRESETS:
            raise CadToolError("preset must be supply, return, emergency or process.")
        args["preset"] = preset
    fill_cmh = _range("fill_cmh", fill_cmh, 0, 1e7)
    if fill_cmh is not None:
        args["fill_cmh"] = fill_cmh
    rows = _terminals(terminals, "cmh", 1e7)
    if rows is not None:
        args["terminals"] = rows
    if flex_to_terminals is not None:
        if not isinstance(flex_to_terminals, bool):
            raise CadToolError("flex_to_terminals must be true or false.")
        args["flex_to_terminals"] = flex_to_terminals
    for key, value, low, high in (("flex_mm", flex_mm, 300, 3000), ("flex_diameter", flex_diameter, 50, 1250)):
        value = _range(key, value, low, high)
        if value is not None:
            args[key] = value
    if labels is not None:
        labels = str(labels).strip().lower()
        if labels not in DUCT_LABELS:
            raise CadToolError("labels must be none, size or size_flow.")
        if labels == "size_flow" and size_mode != "calculate":
            raise CadToolError("labels = size_flow is only for size_mode = calculate (the other modes have no airflow).")
        args["labels"] = labels
    if continue_existing is not None:
        if not isinstance(continue_existing, bool):
            raise CadToolError("continue_existing must be true or false.")
        args["continue_existing"] = continue_existing
    out = _done(sess, mode, _call(sess, "propose_ductline", args, mode, progress), "propose_ductline")
    if size_mode == "calculate" and out.get("status") == "done":
        out["sizing_note"] = SIZING_NOTE
    return out


def propose_water_sizes(pipe_type: str | None = None, plant_end="pick", terminals: list[dict] | None = None,
                        fill_kw: float | None = None, delta_t: float | None = None, cop: float | None = None,
                        diversity: float | None = None, min_dn: int | None = None, session: int | None = None,
                        mode: str | None = None, progress=None) -> dict:
    """HVACWATERSIZE on the network lines the user selected (phase E): the plant end is "pick" (the user picks it in CAD) or
    [x, y]; the CAD table opens for the USER with the loads (terminals = [{point: [x, y], kw}] only fill it in), who edits the
    loads and sizes and presses Apply, which moves the pipes onto the EIA_1 <type> DN<n> layers (one undo group). Answer applied /
    cancelled / esc with the size summary."""
    mode = privacy.effective_mode(mode)
    sess = _session(session)
    args: dict = {}
    if pipe_type is not None:
        text = str(pipe_type).strip().upper()
        if text not in WATER_PIPE_TYPES:
            raise CadToolError("pipe_type must be one of " + ", ".join(WATER_PIPE_TYPES) + ".")
        args["pipe_type"] = text
    if plant_end is not None:
        if isinstance(plant_end, str):
            if plant_end.strip().lower() != "pick":
                raise CadToolError('plant_end must be "pick" or [x, y] in mm.')
            args["plant_end"] = "pick"
        else:
            try:
                x, y = (float(v) for v in plant_end)
            except (TypeError, ValueError):
                raise CadToolError('plant_end must be "pick" or [x, y] in mm.') from None
            args["plant_end"] = "point"
            args["plant_point"] = [x, y]
    rows = _terminals(terminals, "kw", 1e6)
    if rows is not None:
        args["terminals"] = rows
    for key, value, low, high in (("fill_kw", fill_kw, 0, 1e6), ("delta_t", delta_t, 1, 20), ("cop", cop, 1, 15),
                                  ("diversity", diversity, 1e-9, 1)):
        number = _range(key, value, low, high)
        if number is not None:
            args[key] = number
    if min_dn is not None:
        try:
            args["min_dn"] = int(min_dn)
        except (TypeError, ValueError):
            raise CadToolError("min_dn must be a pipe size such as 20.") from None
    out = _done(sess, mode, _call(sess, "propose_water_sizes", args, mode, progress), "propose_water_sizes")
    if out.get("status") == "done":
        out["sizing_note"] = SIZING_NOTE
    return out


def export_boq(contingency_factor: float | None = None, gauge_bands: list[dict] | None = None,
               shaft_pipes: list[dict] | None = None, file_name: str | None = None, session: int | None = None,
               mode: str | None = None, progress=None) -> dict:
    mode = privacy.effective_mode(mode)
    sess = _session(session)
    args: dict = {}
    if contingency_factor is not None:
        args["contingency_factor"] = float(contingency_factor)
    if gauge_bands is not None:
        args["gauge_bands"] = gauge_bands
    if shaft_pipes is not None:
        args["shaft_pipes"] = shaft_pipes
    if file_name is not None:
        args["file_name"] = Path(str(file_name)).name    # a suggested name only, never a folder
    return _done(sess, mode, _call(sess, "export_boq", args, mode, progress), "export_boq")


# ---- step 6: rooms -> loads -> units -> routes (docs/PHASE2_PLAN.md §3) -----------------------------------------

PLACEHOLDER_NOTE = ("Các giá trị W/m2 trong heat_load_table.json là GIÁ TRỊ TẠM (placeholder) cho đến khi người dùng gửi bảng "
                    "của họ: kết quả kW chỉ để tham khảo. (W/m2 values are PLACEHOLDERS.)")
PORTS_NOTE = ("Cổng ống của các model CHƯA có quy tắc do người dùng bấm là GIẢ ĐỊNH: quy tắc mặc định của cassette (FCU-CAS / "
              "IU-CAS: gas và nước ngưng cùng ở điểm chèn, giữa cạnh -X của thân, ống đi theo -X) hoặc điểm chèn block. "
              "Danh sách `ports` cho biết từng model: picked (vừa bấm), rule (quy tắc có sẵn, xem pattern), insertion "
              "(điểm chèn). Nhắc người dùng kiểm tra; pick_ports=\"missing\" cho họ bấm cổng trong CAD. (Port offsets of "
              "models without a picked rule are ASSUMPTIONS.)")
PICK_PORTS = ("none", "missing", "all")
ROOM_LAYER = "HVAC-ROOM"
ROOM_APP = "HVACAI_ROOM"


def _range(name: str, value, low: float, high: float):
    if value is None:
        return None
    try:
        number = float(value)
    except (TypeError, ValueError):
        raise CadToolError(f"{name} must be a number.") from None
    if not (low <= number <= high):
        raise CadToolError(f"{name} must be between {low:g} and {high:g}.")
    return number


def _snapshot(sess: dict, mode: str, report) -> tuple[dict, Path, dict]:
    """cad_selection(snapshot=true): the selection summary, the snapshot folder and its defaults.json (the dialogs'
    remembered values and the selection's layers; a local file). Nothing selected -> refused, nothing asked."""
    report(0.05, "snapshot of the CAD selection")
    reply = _call(sess, "cad_selection", {"snapshot": True}, mode)
    selection = reply.get("data") or {}
    snapshot = selection.get("snapshot") or {}
    folder = Path(snapshot.get("folder") or "")
    if not snapshot or not folder.is_dir():
        raise CadToolError("The CAD add-in wrote no snapshot of the selection.")
    defaults_path = folder / "defaults.json"
    defaults = json.loads(defaults_path.read_text(encoding="utf-8-sig")) if defaults_path.is_file() else {}
    return selection, folder, defaults


def _selection_summary(selection: dict) -> dict:
    return {"count": selection.get("count"), "by_type": selection.get("by_type"), "by_layer": selection.get("by_layer"),
            "bbox": selection.get("bbox")}


def _apply(sess: dict, mode: str, tool: str, args: dict, progress, out: dict) -> dict:
    reply = _call(sess, tool, args, mode, progress, expect_drawing=_drawing_of(sess))
    applied = _done(sess, mode, reply, tool)
    mine = out.get("settings")
    out.update({k: v for k, v in applied.items() if k not in ("session", "cad", "privacy")})
    if applied.get("answer") == "review_open":
        # The request is finished, the review is not: the status says so and the meaning tells the model to wait.
        out["status"] = "review_open"
        out["review_id"] = out.get("review_id") or out["id"]
        out["answer_meaning"] = REVIEW_MEANINGS["review_open"]
    if isinstance(mine, dict) and isinstance(applied.get("settings"), dict):
        out["settings"] = {**mine, **applied["settings"]}      # the Python step's and the add-in's settings together
    return out


def propose_rooms(wall_layers: list[str] | None = None, max_opening: float | None = None,
                  min_room_area_m2: float | None = None, min_room_width: float | None = None,
                  text_height: float | None = None, dry_run: bool = False, session: int | None = None,
                  mode: str | None = None, progress=None, review: bool = True, reopen: bool = False,
                  floor_gap_mm: float | None = None) -> dict:
    """HVACROOMS on the plan the user selected: snapshot -> arch_rooms.py HERE (CAD is not blocked) -> apply_rooms in
    CAD. review=True (default): the rooms are written as drafts, the review window opens in CAD and the call returns
    status review_open AT ONCE (the user checks, edits and presses Commit / Cancel in CAD; read the end with
    cad_result(review_id)). review=False: the preview with Yes/No as before (one undo group). Without wall_layers:
    status needs_wall_layers with the selection's layers and the suggested ticks (the HVACROOMS dialog's rule), to
    confirm with the user first. reopen=true: reopen the committed rooms the user selected (HVAC-ROOM) in the review
    window; no wall_layers needed. floor_gap_mm (100 to 100000): rooms whose boxes are closer are on one floor when no
    HVAC-FLOOR frame says otherwise; the room ids are floor ids ("101"), given in CAD."""
    if not isinstance(review, bool):
        raise CadToolError("review must be true or false.")
    if not isinstance(reopen, bool):
        raise CadToolError("reopen must be true or false.")
    floor_gap_mm = _range("floor_gap_mm", floor_gap_mm, 100, 100000)
    mode = privacy.effective_mode(mode)
    report = progress or (lambda f, m: None)
    sess = _session(session)
    if reopen:
        if not review:
            raise CadToolError("reopen always opens the review window: it cannot be combined with review=false.")
        text_height = _range("text_height", text_height, 1, 100000)
        if dry_run:
            return {"session": sess["pid"], "cad": sess.get("cad"), "privacy": mode, "status": "dry_run",
                    "message": "dry_run: nothing is sent to CAD, nothing is reopened."}
        report(0.5, "reopening the committed rooms in the review window")
        args = {"reopen": True, "review": True}
        if text_height is not None:
            args["text_height"] = text_height
        if floor_gap_mm is not None:
            args["floor_gap_mm"] = floor_gap_mm
        return _apply(sess, mode, "apply_rooms", args, progress,
                      {"session": sess["pid"], "cad": sess.get("cad"), "privacy": mode})
    import arch_rooms
    max_opening = _range("max_opening", max_opening, 100, 10000)
    min_room_area_m2 = _range("min_room_area_m2", min_room_area_m2, 0.1, 1000)
    min_room_width = _range("min_room_width", min_room_width, 50, 5000)
    text_height = _range("text_height", text_height, 1, 100000)

    selection, folder, defaults = _snapshot(sess, mode, report)
    layers: dict = defaults.get("layers") or {}
    room_defaults: dict = defaults.get("rooms") or {}
    out = {"session": sess["pid"], "cad": sess.get("cad"), "privacy": mode, "snapshot_id": folder.name,
           "selection": _selection_summary(selection)}
    if not wall_layers:
        ranked = sorted(layers.items(), key=lambda kv: (-kv[1], kv[0]))
        out.update({"status": "needs_wall_layers",
                    "layers": [{"layer": name, "objects": count} for name, count in ranked[:80]],
                    "layers_total": len(layers),
                    "suggested_walls": room_defaults.get("suggested_walls") or [],
                    "suggested_from": room_defaults.get("suggested_from"),
                    "message": "Chưa có wall_layers: trình bày các layer của vùng chọn và các layer gợi ý (suggested_walls: "
                               "tường, cột, kính, cửa, mặt dựng) cho người dùng, XÁC NHẬN với họ, rồi gọi lại propose_rooms với "
                               "wall_layers = [tên layer chính xác]. Không có gì được ghi vào bản vẽ."})
        return out
    by_key = {name.casefold(): name for name in layers}
    chosen, unknown = [], []
    for layer in wall_layers:
        exact = by_key.get(str(layer).strip().casefold())
        if exact is None:
            unknown.append(layer)
        elif exact not in chosen:
            chosen.append(exact)
    if unknown:
        raise CadToolError(f"Các layer không có trong vùng chọn: {unknown}. Dùng đúng tên layer trong danh sách "
                           f"(gọi propose_rooms không có wall_layers để xem). Layers in the selection: "
                           f"{sorted(layers)[:60]}")

    # arch_rooms.py on the snapshot, in the MCP server, with the HVACROOMS dialog's values for what is not passed.
    report(0.2, "arch_rooms.py on the snapshot")
    request = {"version": 1, "dxf": "selection.dxf", "out": "rooms.json", "wall_layers": chosen, "region": None,
               "max_opening": max_opening if max_opening is not None else float(room_defaults.get("max_opening", 1800)),
               "min_room_area_m2": (min_room_area_m2 if min_room_area_m2 is not None
                                    else float(room_defaults.get("min_room_area_m2", 1.0))),
               "min_room_width": (min_room_width if min_room_width is not None
                                  else float(room_defaults.get("min_room_width", 400)))}
    (folder / "request_rooms.json").write_text(json.dumps(request, ensure_ascii=False), encoding="utf-8")
    result = arch_rooms.run_request(folder / "request_rooms.json")
    if result.get("status") != "ok":
        raise CadToolError("arch_rooms.py failed on the snapshot: " + str(result.get("message")))
    rows = []
    for r in result.get("rooms") or []:
        # arch_rooms' own ids (R1...) are not the ids of the review: CAD gives the floor ids (101...), listed in `items`.
        row = {"kind": r.get("kind"), "area_m2": r.get("area_m2")}
        name = _mask(r.get("name"), mode) if r.get("name") else None
        if name is not None:
            row["name"] = name
        rows.append(row)
    usable = [r for r in result.get("rooms") or [] if len(r.get("polygon") or []) >= 3]
    out.update({"wall_layers": chosen,
                "settings": {k: request[k] for k in ("max_opening", "min_room_area_m2", "min_room_width")},
                "found": {"rooms": sum(1 for r in usable if r.get("kind") != "shaft"),
                          "shafts": sum(1 for r in usable if r.get("kind") == "shaft"),
                          "total_area_m2": round(sum(float(r.get("area_m2") or 0) for r in usable), 2),
                          "stats": result.get("stats"), "warnings": result.get("warnings") or [], "rows": rows[:200],
                          "ids": "arch_rooms ids are not kept: CAD gives floor ids (101, 102, ... 201), see items / review_read"}})
    if not usable:
        out.update({"status": "nothing_to_do", "answer": "nothing_to_do",
                    "message": "arch_rooms.py không tìm được phòng nào: có thể thiếu layer tường (mặt dựng, kính, cửa), hoặc "
                               "người dùng vẽ thêm tường trên layer HVAC-ROOM-SPLIT. Không gửi sang CAD, không ghi gì."})
        return out
    if dry_run:
        out.update({"status": "dry_run", "message": "dry_run: chỉ tìm phòng, không gửi sang CAD, không ghi gì."})
        return out

    report(0.5, "review window in CAD" if review else "preview in CAD")
    args = {"snapshot": folder.name, "result": "rooms.json"}
    if text_height is not None:
        args["text_height"] = text_height
    if floor_gap_mm is not None:
        args["floor_gap_mm"] = floor_gap_mm
    if review:
        args["review"] = True      # review=False sends exactly the request of before (the add-in's Yes/No path)
    return _apply(sess, mode, "apply_rooms", args, progress, out)


def _snapshot_rooms(folder: Path) -> list[dict]:
    """The HVACROOMS outlines of a cad_selection snapshot (LWPOLYLINE on HVAC-ROOM with HVACAI_ROOM xdata), as HVACLOAD
    reads them, with the drawing handle from handles.json. Room names stay local (heat_load classifies by them)."""
    import ezdxf
    handles = json.loads((folder / "handles.json").read_text(encoding="utf-8-sig"))
    doc = ezdxf.readfile(str(folder / "selection.dxf"))
    rooms = []
    for e in doc.modelspace():
        if e.dxftype() != "LWPOLYLINE" or e.dxf.layer.casefold() != ROOM_LAYER.casefold() or not e.has_xdata(ROOM_APP):
            continue
        values = [tag.value for tag in e.get_xdata(ROOM_APP)]
        drawing_handle = handles.get(e.dxf.handle) or handles.get(e.dxf.handle.upper())
        if len(values) < 2 or not drawing_handle:
            continue
        area = values[3] if len(values) > 3 and isinstance(values[3], (int, float)) else 0.0
        rooms.append({"id": str(values[0] or ""), "kind": str(values[1] or "room"),
                      "name": str(values[2] or "") if len(values) > 2 else "", "area_m2": float(area),
                      "handle": drawing_handle})
    return rooms


def _room_loads(rooms, types: dict) -> dict:
    """propose_loads rooms = [{room, type?, w_per_m2?}] (plan P1) -> {room id or handle: {type?, w_per_m2?}}."""
    if rooms is None:
        return {}
    if not isinstance(rooms, (list, tuple)) or len(rooms) > 500:
        raise CadToolError("rooms must be a list of {room, type, w_per_m2} (at most 500).")
    out: dict = {}
    for i, item in enumerate(rooms):
        at = f"rooms[{i}]"
        if not isinstance(item, dict) or not str(item.get("room") or "").strip():
            raise CadToolError(f"{at} needs room: the room id or handle.")
        unknown = sorted(set(item) - {"room", "type", "w_per_m2"})
        if unknown:
            raise CadToolError(f"{at}: unknown field(s) {unknown}; propose_loads takes room, type and w_per_m2 (units: propose_units).")
        room = str(item["room"]).strip()
        if room in out:
            raise CadToolError(f"{at}: the room {room} is named twice.")
        entry: dict = {}
        if item.get("type") is not None:
            key = str(item["type"]).strip().lower()
            if key not in types:
                raise CadToolError(f"{at}.type: unknown room type {item['type']!r}. Types: {sorted(types)}.")
            entry["type"] = key
        if item.get("w_per_m2") is not None:
            entry["w_per_m2"] = _range(f"{at}.w_per_m2", item["w_per_m2"], 0, 2000)
        if not entry:
            raise CadToolError(f"{at} needs type or w_per_m2.")
        out[room] = entry
    return out


def propose_loads(type_overrides: dict | None = None, w_per_m2: dict | None = None, safety_factor: float | None = None,
                  dry_run: bool = False, session: int | None = None, mode: str | None = None, progress=None,
                  rooms: list[dict] | None = None) -> dict:
    """HVACLOAD on the room outlines the user selected: snapshot -> heat_load.py HERE (type from the room name, area x
    W/m2 x safety factor) -> apply_loads in CAD (table on the command line, Yes/No, one undo group, CSV as HVACLOAD).
    type_overrides = {room id or handle: type}; w_per_m2 = {type: W/m2} for this call only (the table file is never
    changed); rooms = [{room, type, w_per_m2}] per room (plan P1: the W/m2 of ONE room, heat_load's w_per_m2_override; this
    call only); safety_factor defaults to the HVACLOAD dialog's remembered value. The W/m2 table is a PLACEHOLDER."""
    import copy

    import heat_load
    from . import load as load_tool
    mode = privacy.effective_mode(mode)
    report = progress or (lambda f, m: None)
    sess = _session(session)
    safety_factor = _range("safety_factor", safety_factor, 0.5, 3)
    table = copy.deepcopy(heat_load.load_table(load_tool.TABLE))
    types = table["types"]
    for key, value in (w_per_m2 or {}).items():
        if key not in types:
            raise CadToolError(f"w_per_m2: unknown room type {key!r}. Types: {sorted(types)}.")
        types[key]["w_per_m2"] = _range(f"w_per_m2[{key}]", value, 0, 2000)
    for key, value in (type_overrides or {}).items():
        if value not in types:
            raise CadToolError(f"type_overrides[{key!r}]: unknown room type {value!r}. Types: {sorted(types)}.")
    per_room = _room_loads(rooms, types)
    for key, entry in per_room.items():
        if "type" in entry and (type_overrides or {}).get(key) not in (None, entry["type"]):
            raise CadToolError(f"rooms: the room {key} has another type in type_overrides; give it once.")

    selection, folder, defaults = _snapshot(sess, mode, report)
    out = {"session": sess["pid"], "cad": sess.get("cad"), "privacy": mode, "snapshot_id": folder.name,
           "selection": _selection_summary(selection), "table_is_placeholder": True, "table_note": PLACEHOLDER_NOTE,
           "room_types": {k: {"w_per_m2": v.get("w_per_m2"), "cooled": v.get("cooled", True)} for k, v in types.items()}}
    rooms = _snapshot_rooms(folder)
    if not rooms:
        out.update({"status": "nothing_to_do", "answer": "nothing_to_do",
                    "message": "Vùng chọn không có đường bao phòng HVAC-ROOM (HVACAI_ROOM): chạy propose_rooms trước, hoặc nhờ "
                               "người dùng chọn các phòng. Không gửi sang CAD, không ghi gì."})
        return out
    known = {r["id"] for r in rooms} | {r["handle"] for r in rooms}
    missing = [k for k in (type_overrides or {}) if k not in known]
    if missing:
        raise CadToolError(f"type_overrides: no selected room has the id or handle {missing}.")
    missing = [k for k in per_room if k not in known]
    if missing:
        raise CadToolError(f"rooms: no selected room has the id or handle {missing}.")
    safety = safety_factor if safety_factor is not None else float((defaults.get("load") or {}).get("safety_factor", 1.1))

    report(0.3, "heat_load.py on the selected rooms")
    request = {"version": 1, "safety_factor": safety, "rooms": []}
    for r in rooms:
        item = {"id": r["id"], "name": r["name"], "kind": r["kind"], "area_m2": r["area_m2"]}
        own = per_room.get(r["handle"]) or per_room.get(r["id"]) or {}
        override = own.get("type") or (type_overrides or {}).get(r["handle"]) or (type_overrides or {}).get(r["id"])
        if override:
            item["room_type_override"] = override
        if "w_per_m2" in own:
            item["w_per_m2_override"] = own["w_per_m2"]
        request["rooms"].append(item)
    result = heat_load.calculate(request, table)
    (folder / "table_final.json").write_text(json.dumps(table, ensure_ascii=False, indent=1), encoding="utf-8")
    (folder / "loads.json").write_text(json.dumps({**result, "handles": [r["handle"] for r in rooms]},
                                                  ensure_ascii=False, indent=1), encoding="utf-8")
    rows = []
    for r, room in zip(result["rooms"], rooms):
        row = {"id": r["id"], "handle": room["handle"], "type": r["room_type"], "cooled": r["cooled"],
               "area_m2": r["area_m2"], "w_per_m2": r["w_per_m2"], "load_kw": r["load_kw"]}
        name = _mask(room["name"], mode) if room["name"] else None
        if name is not None:
            row["name"] = name
        rows.append(row)
    out["found"] = {"rooms": len(rows), "total_kw": result["total_kw"], "safety_factor": result["safety_factor"],
                    "rows": rows[:200], "warnings": result["warnings"]}
    if dry_run:
        out.update({"status": "dry_run", "message": "dry_run: chỉ tính tải, không gửi sang CAD, không ghi gì. " + PLACEHOLDER_NOTE})
        return out

    report(0.5, "table and Yes/No in CAD")
    return _apply(sess, mode, "apply_loads", {"snapshot": folder.name, "result": "loads.json"}, progress, out)


def _family_args(args: dict, family, rooms, loads: bool = False) -> None:
    """U5: the project default family and the per-room family / variant / flex_mm, validated against the catalog names;
    plan P1: model (unit kW), units, offset_mm, and for propose_load_units type (W/m2 table key) and w_per_m2; plan P3: reach_mm."""
    room_types = None
    if loads and rooms is not None:
        import heat_load
        from . import load as load_tool
        room_types = heat_load.load_table(load_tool.TABLE)["types"]
    try:
        if family is not None:
            args["family"] = units.family_name(family)
        rows = units.room_options(rooms, loads, room_types)
    except units.UnitsError as exc:
        raise CadToolError(str(exc)) from None
    if rows is not None:
        args["rooms"] = rows


UNDERSIZED_FLAG = "dàn nhỏ hơn tải"


def _unit_warnings(out: dict) -> dict:
    """Plan P1: a model smaller than the room load is still placed; the model is told so in Vietnamese (`warnings`)."""
    warnings = []
    for row in (out.get("items") or []) + (out.get("rows") or []):
        if row.get("undersized") or UNDERSIZED_FLAG in str(row.get("flags") or ""):
            count = row.get("units") or 1
            warnings.append(f"Phòng {row.get('room') or row.get('id')}: dàn đã chọn ({count} x {row.get('unit_kw')} kW) nhỏ hơn tải "
                            f"{row.get('load_kw')} kW; vẫn đặt theo yêu cầu. Nhắc người dùng kiểm tra.")
    if warnings:
        out["warnings"] = warnings
    return out


def _spacing_args(args: dict, wall_mm, gap_along_mm, gap_across_mm, rows, clearance, row_facing=None, gap_back_mm=None) -> None:
    """Plan S6: the project defaults wall_mm (clearance = its old name), gap_along_mm, gap_across_mm, rows, validated; plan F3: row_facing."""
    try:
        args.update(units.project_spacing(wall_mm, gap_along_mm, gap_across_mm, rows, clearance, row_facing, gap_back_mm))
    except units.UnitsError as exc:
        raise CadToolError(str(exc)) from None


def propose_units(max_kw: float | None = None, max_units: int | None = None, clearance: float | None = None,
                  tolerance_pct: float | None = None, session: int | None = None, mode: str | None = None,
                  progress=None, family: str | None = None, rooms: list[dict] | None = None,
                  wall_mm: float | None = None, gap_along_mm: float | None = None, gap_across_mm: float | None = None,
                  rows: int | None = None, row_facing: str | None = None, gap_back_mm: float | None = None) -> dict:
    """HVACPLACEUNITS on the room outlines the user selected (rooms with an HVACAI_LOAD load): units chosen and
    placed in the add-in (family = the project default, rooms = [{room, family, model, units, variant, flex_mm, offset_mm, reach_mm, wall_mm, gap_along_mm,
    gap_across_mm, gap_back_mm, rows, row_facing}] per room; project defaults wall_mm (clearance = old name), gap_along_mm, gap_across_mm, gap_back_mm, rows, row_facing; type / w_per_m2 are refused: the rooms already carry their load), preview + Yes/No in CAD (one undo group)."""
    mode = privacy.effective_mode(mode)
    sess = _session(session)
    args: dict = {}
    for key, value in (("max_kw", max_kw), ("tolerance_pct", tolerance_pct)):
        if value is not None:
            args[key] = float(value)
    _spacing_args(args, wall_mm, gap_along_mm, gap_across_mm, rows, clearance, row_facing, gap_back_mm)
    if max_units is not None:
        args["max_units"] = int(max_units)
    _family_args(args, family, rooms)
    return _unit_warnings(_done(sess, mode, _call(sess, "propose_units", args, mode, progress), "propose_units"))


def propose_load_units(safety_factor: float | None = None, max_kw: float | None = None, max_units: int | None = None,
                       clearance: float | None = None, tolerance_pct: float | None = None, review: bool = True,
                       session: int | None = None, mode: str | None = None, progress=None,
                       family: str | None = None, rooms: list[dict] | None = None,
                       wall_mm: float | None = None, gap_along_mm: float | None = None, gap_across_mm: float | None = None,
                       rows: int | None = None, row_facing: str | None = None, gap_back_mm: float | None = None) -> dict:
    """HVACLOADUNITS on the room outlines the user selected (HVAC-ROOM from propose_rooms / HVACROOMS): heat_load runs in the
    add-in (room type from the name, area x W/m2 x safety factor; the W/m2 table is a PLACEHOLDER), the cassettes are chosen
    and placed as DRAFTS, ONE review window opens in CAD (type, W/m2, kW, model, units per room; the user edits, moves units,
    skips rooms) and this call returns status review_open AT ONCE with review_id and the rows. The user ends it with Commit
    (loads + units written as HVACLOAD + HVACPLACEUNITS write them, one undo group) or Cancel (drafts erased) in CAD: read
    the end with cad_result(review_id) (review_open | committed | cancelled | abandoned). review=false is not offered (no
    Yes/No path for this tool): propose_loads then propose_units are the Yes/No flow and stay unchanged."""
    if not isinstance(review, bool):
        raise CadToolError("review must be true or false.")
    if not review:
        raise CadToolError("propose_load_units always opens the review window (there is no Yes/No path for it). For the Yes/No "
                           "flow call propose_loads and then propose_units, which are unchanged.")
    mode = privacy.effective_mode(mode)
    sess = _session(session)
    safety_factor = _range("safety_factor", safety_factor, 0.5, 3)
    args: dict = {}
    if safety_factor is not None:
        args["safety_factor"] = safety_factor
    for key, value in (("max_kw", max_kw), ("tolerance_pct", tolerance_pct)):
        if value is not None:
            args[key] = float(value)
    _spacing_args(args, wall_mm, gap_along_mm, gap_across_mm, rows, clearance, row_facing, gap_back_mm)
    if max_units is not None:
        args["max_units"] = int(max_units)
    _family_args(args, family, rooms, loads=True)
    out = _unit_warnings(_done(sess, mode, _call(sess, LOAD_UNITS_TOOL, args, mode, progress), LOAD_UNITS_TOOL))
    if out.get("answer") == "review_open":
        # The request is finished, the review is not: the status says so and the meaning tells the model to wait.
        out["status"] = "review_open"
        out["review_id"] = out.get("review_id") or out["id"]
        out["answer_meaning"] = LOAD_UNITS_MEANINGS["review_open"]
        out["table_note"] = PLACEHOLDER_NOTE
    return out


def move_unit(room: str | None = None, unit: int | None = None, target="pick", offset_mm: float | None = None,
              rotation: float | None = None, session: int | None = None, mode: str | None = None, progress=None,
              keep_diffusers: bool = False) -> dict:
    """move_unit (unit-families plan U5): the unit block the user selected in CAD (placed, or a draft of an open loads and
    units review) moves with the parts of its assembly as one rigid group. target = "pick" (the USER picks the new
    insertion point in CAD), [x, y] in mm (the insertion point goes there) or a wall side of its room, north | south |
    east | west, with offset_mm (default 0: the distance from that side of the room's bounding box to the nearest edge of
    the unit with its parts); rotation = the block rotation in degrees the unit ends with (default: it keeps its own).
    room / unit name the unit when the selection holds several. keep_diffusers=True (plan P3, ducted / packaged units): the
    supply diffusers and the parts past the straight rigid duct stay where they are, that duct is lengthened or cut (200 mm
    at least) by the move along it, then the flexible ducts are drawn again and take the rest; no rotation with it.
    Preview + Yes/No in CAD, one undo group."""
    mode = privacy.effective_mode(mode)
    sess = _session(session)
    args: dict = {}
    if room is not None:
        if not str(room).strip():
            raise CadToolError("room must be the room id.")
        args["room"] = str(room).strip()
    if unit is not None:
        try:
            args["unit"] = int(unit)
        except (TypeError, ValueError):
            raise CadToolError("unit must be the unit number in its room (1, 2, ...).") from None
    problem = 'target must be "pick", [x, y] in mm or a wall side: north, south, east or west.'
    if isinstance(target, str):
        text = target.strip().lower()
        if text == "pick":
            args["target"] = "pick"
        elif text in ("north", "south", "east", "west"):
            args["target"] = "wall"
            args["wall"] = text
        else:
            raise CadToolError(problem)
    elif target is not None:
        try:
            x, y = (float(v) for v in target)
        except (TypeError, ValueError):
            raise CadToolError(problem) from None
        args["target"] = "point"
        args["point"] = [x, y]
    if offset_mm is not None:
        if args.get("target") != "wall":
            raise CadToolError("offset_mm is only for a wall side target.")
        args["offset_mm"] = _range("offset_mm", offset_mm, 0, 20000)
    if rotation is not None:
        args["rotation"] = _range("rotation", rotation, -360, 360)
    if not isinstance(keep_diffusers, bool):
        raise CadToolError("keep_diffusers must be true or false.")
    if keep_diffusers:
        if rotation is not None:
            raise CadToolError("keep_diffusers moves the unit without turning it: leave rotation out.")
        args["keep_diffusers"] = True
    return _done(sess, mode, _call(sess, "move_unit", args, mode, progress), "move_unit")


# ---- plan P1 of docs/AI_EDIT_FLEX_PLAN.md: the AI inside the two review windows -----------------------------------

ROOM_REVIEW_OPS = ("rename", "shaft", "set_type", "delete", "move_vertex")
LOAD_UNITS_REVIEW_OPS = ("set_type", "set_wm2", "set_safety", "set_model", "auto_model", "skip", "reset_units", "move_unit",
                         "set_family", "set_variant", "set_flex", "set_offset", "move_part", "reconnect_flex", "set_reach",
                         "set_wall", "set_gap_along", "set_gap_across", "set_rows", "set_facing", "set_gap_back")
def boolean(value) -> bool:
    """A review op flag (keep_diffusers): true / false, also as text; anything else is refused."""
    if isinstance(value, bool):
        return value
    if isinstance(value, str) and value.strip().lower() in ("true", "false"):
        return value.strip().lower() == "true"
    raise ValueError(value)


_OP_FIELDS = {"op": str, "id": str, "name": str, "kind": str, "type": str, "family": str, "variant": str, "part": str,
              "value": float, "model": float, "x": float, "y": float, "index": int, "count": int, "keep_diffusers": boolean}
REVIEW_EDITED = ("Đã sửa trong cửa sổ duyệt (một nhóm Undo cho lần gọi này); cửa sổ trong CAD hiện thay đổi. Commit / Cancel vẫn là "
                 "nút của NGƯỜI DÙNG: nói với họ kiểm tra rồi bấm, sau đó đọc kết quả bằng cad_result(review_id).")


def _review_session(review_id, session: int | None, kind: str | None = None) -> tuple[str | None, dict, str | None]:
    """The review of review_read / review_edit. review_id omitted (or "open") = the window the USER opened by hand in the active
    drawing (kind rooms | load_units picks one when both are open); the add-in registers it and returns its review_id."""
    if kind is not None and (not isinstance(kind, str) or kind.strip().lower() not in ("rooms", "load_units")):
        raise CadToolError("kind must be rooms or load_units.")
    kind = kind.strip().lower() if kind else None
    if review_id is not None and not isinstance(review_id, str):
        raise CadToolError("review_id must be the review_id that propose_rooms / propose_load_units returned.")
    review_id = (review_id or "").strip()
    if not review_id or review_id.lower() == "open":
        return None, _session(session), "propose_rooms" if kind == "rooms" else LOAD_UNITS_TOOL if kind == "load_units" else None
    known = bridge.sent_tool(review_id)
    sess = _session(session if session is not None else (known[0] if known else None))
    return review_id, sess, known[1] if known else None


def _review_ops(ops, tool: str | None) -> list[dict]:
    """The ops of review_edit, checked here (names, fields, numbers); the add-in checks them against the open review."""
    if not isinstance(ops, (list, tuple)) or not ops or len(ops) > 50:
        raise CadToolError("ops must be a list of 1 to 50 operations such as {op: \"set_wm2\", id: \"102\", value: 200}.")
    allowed = ROOM_REVIEW_OPS if tool == "propose_rooms" or tool == "apply_rooms" else         LOAD_UNITS_REVIEW_OPS if tool == LOAD_UNITS_TOOL else ROOM_REVIEW_OPS + LOAD_UNITS_REVIEW_OPS
    out = []
    for i, item in enumerate(ops):
        at = f"ops[{i}]"
        if not isinstance(item, dict):
            raise CadToolError(f"{at} must be an object {{op, id, ...}}.")
        name = str(item.get("op") or "").strip().lower()
        if name in ("commit", "cancel"):
            raise CadToolError(f"{at}: commit / cancel là nút của NGƯỜI DÙNG trong cửa sổ duyệt; AI chỉ sửa. (Commit and cancel are "
                               "the user's buttons.)")
        if name not in allowed:
            raise CadToolError(f"{at}: op must be one of {', '.join(dict.fromkeys(allowed))}.")
        op: dict = {"op": name}
        if name == "set_facing":
            # plan F3: value same | face | back (also as "facing"); none or empty clears. The add-in reads the text from "facing".
            facing = item.get("value", item.get("facing"))
            if facing is not None and not (isinstance(facing, str) and not facing.strip()):
                try:
                    op["facing"] = units.facing_name(facing, f"{at}.value")
                except units.UnitsError as exc:
                    raise CadToolError(str(exc) + " (none or empty: the project's / the room type's)") from None
            item = {k: v for k, v in item.items() if k not in ("value", "facing")}
        for key, value in item.items():
            if key == "op" or value is None:
                continue
            kind = _OP_FIELDS.get(key)
            if kind is None:
                raise CadToolError(f"{at}: unknown field {key!r} (fields: {', '.join(k for k in _OP_FIELDS if k != 'op')}).")
            try:
                op[key] = str(value).strip() if kind is str else kind(value)
            except (TypeError, ValueError):
                raise CadToolError(f"{at}.{key} must be a {kind.__name__}.") from None
            if kind is float and op[key] != op[key]:
                raise CadToolError(f"{at}.{key} must be a finite number.")
        if name != "set_safety" and not op.get("id"):
            raise CadToolError(f"{at}: {name} needs id: the room id of the row.")
        out.append(op)
    return out


def _review_args(review_id: str | None, kind: str | None) -> dict:
    args: dict = {}
    if review_id:
        args["review_id"] = review_id
    if kind:
        args["kind"] = kind.strip().lower()
    return args


def review_read(review_id: str | None = None, session: int | None = None, mode: str | None = None, progress=None,
                kind: str | None = None) -> dict:
    """The rows, flags and summary of an open review window (opened by the AI or by the user by hand): read only."""
    mode = privacy.effective_mode(mode)
    review_id, sess, _ = _review_session(review_id, session, kind)
    return _unit_warnings(_done(sess, mode, _call(sess, "review_read", _review_args(review_id, kind), mode, progress), "review_read"))


def review_edit(review_id: str | None, ops: list[dict], session: int | None = None, mode: str | None = None, progress=None,
                kind: str | None = None) -> dict:
    """Edits an open review window with its own operations (one undo group per call); commit / cancel stay the user's."""
    mode = privacy.effective_mode(mode)
    review_id, sess, tool = _review_session(review_id, session, kind)
    args = {**_review_args(review_id, kind), "ops": _review_ops(ops, tool)}
    out = _unit_warnings(_done(sess, mode, _call(sess, "review_edit", args, mode, progress), "review_edit"))
    if out.get("applied"):
        out["answer_meaning"] = REVIEW_EDITED
    return out


RISER_KINDS = ("duct", "water", "drain")
RISER_APPLIED = ("Người dùng đã chọn các tầng và hộc kỹ thuật, kiểm tra bảng cỡ ống gió / ống nước đứng trong CAD, bấm Apply và "
                 "trả lời Yes: các block ống đứng, nhãn cỡ trên từng tầng và bảng thống kê đã được vẽ (một nhóm Undo: gõ U một "
                 "lần để hoàn tác). Các cỡ là do người dùng quyết định trong bảng, không phải do AI.")


def propose_risers(kind: str, pair: bool | None = None, preset: str | None = None, pipe_type: str | None = None,
                   delta_t: float | None = None, cop: float | None = None, diversity: float | None = None,
                   min_dn: int | None = None, floors: list[dict] | None = None, schedule_point: list[float] | None = None,
                   session: int | None = None, mode: str | None = None, progress=None) -> dict:
    """HVACMEPRISER through the bridge (riser step R4): duct / water / drain risers through a shaft. The AI passes the
    kind, pair (supply + return; default true, not for a drain), the settings (preset for ONE duct riser; pipe_type,
    delta_t, cop, diversity, min_dn for water as propose_water_sizes) and floors = [{name, height_mm, demand,
    demand_unit}] in the order the USER picks them in CAD (the farthest floor from the source first): demand is the
    floor's own CMH (duct), kW (water / drain) or LPM (water, demand_unit "lpm"); a floor with no demand has it read from
    the drawing or typed in the table. The user picks the floors' reference points, the shaft and the schedule point in
    CAD, edits and Applies the riser table there and answers the last Yes/No. The AI never decides a size."""
    mode = privacy.effective_mode(mode)
    sess = _session(session)
    if not isinstance(kind, str) or kind.strip().lower() not in RISER_KINDS:
        raise CadToolError("kind must be duct, water or drain.")
    kind = kind.strip().lower()
    args: dict = {"kind": kind}
    if pair is not None:
        if not isinstance(pair, bool):
            raise CadToolError("pair must be true or false.")
        if kind == "drain" and pair:
            raise CadToolError("A drain riser is one pipe: pair does not apply.")
        args["pair"] = pair
    if preset is not None:
        text = str(preset).strip().lower()
        if kind != "duct" or text not in DUCT_PRESETS:
            raise CadToolError("preset is only for kind = duct: supply, return, emergency or process.")
        if pair is not False:
            raise CadToolError("preset is only for ONE duct riser (pair = false); a pair is supply + return.")
        args["preset"] = text
    water = {"pipe_type": pipe_type, "delta_t": delta_t, "cop": cop, "diversity": diversity, "min_dn": min_dn}
    if kind != "water" and any(v is not None for v in water.values()):
        raise CadToolError("pipe_type, delta_t, cop, diversity and min_dn are only for kind = water.")
    if pipe_type is not None:
        text = str(pipe_type).strip().upper()
        if text not in WATER_PIPE_TYPES:
            raise CadToolError("pipe_type must be one of " + ", ".join(WATER_PIPE_TYPES) + ".")
        args["pipe_type"] = text
    for key, value, low, high in (("delta_t", delta_t, 1, 20), ("cop", cop, 1, 15), ("diversity", diversity, 1e-9, 1)):
        number = _range(key, value, low, high)
        if number is not None:
            args[key] = number
    if min_dn is not None:
        try:
            args["min_dn"] = int(min_dn)
        except (TypeError, ValueError):
            raise CadToolError("min_dn must be a pipe size such as 20.") from None
    if floors is not None:
        if not isinstance(floors, (list, tuple)) or not (1 <= len(floors) <= 60):
            raise CadToolError("floors must be a list of 1 to 60 {name, height_mm, demand}.")
        rows = []
        for i, item in enumerate(floors):
            at = f"floors[{i}]"
            if not isinstance(item, dict):
                raise CadToolError(f"{at} must be {{name, height_mm, demand}}.")
            row: dict = {}
            if item.get("name") is not None:
                name = str(item["name"]).strip()
                if not name or len(name) > 60:
                    raise CadToolError(f"{at}: name must be 1 to 60 characters.")
                row["name"] = name
            height = _range(f"{at}.height_mm", item.get("height_mm"), 1000, 20000)
            if height is not None:
                row["height_mm"] = height
            demand = _range(f"{at}.demand", item.get("demand"), 0, 1e7)
            if demand is not None:
                row["demand"] = demand
            if item.get("demand_unit") is not None:
                unit = str(item["demand_unit"]).strip().lower()
                if kind != "water" or unit not in ("kw", "lpm") or demand is None:
                    raise CadToolError(f"{at}: demand_unit (kw or lpm) is only for a water riser with a demand.")
                row["demand_unit"] = unit
            rows.append(row)
        args["floors"] = rows
    if schedule_point is not None:
        try:
            x, y = (float(v) for v in schedule_point)
        except (TypeError, ValueError):
            raise CadToolError("schedule_point must be [x, y] in mm.") from None
        args["schedule_point"] = [x, y]
    out = _done(sess, mode, _call(sess, "propose_risers", args, mode, progress), "propose_risers")
    if out.get("answer") == "applied":
        out["answer_meaning"] = RISER_APPLIED
    return out


def get_unit_profiles() -> dict:
    """unit_profiles.json: per room type the family, assembly variant, flexible duct length, wall offset and unit to supply diffuser
    distance (U5, plan P3; no CAD)."""
    return units.get_profiles()


def set_unit_profile(room_type: str, family: str | None = None, variant: str | None = None, flex_mm: float | None = None,
                     offset_mm: float | None = None, reach_mm: float | None = None, wall_mm: float | None = None,
                     gap_along_mm: float | None = None, gap_across_mm: float | None = None, rows: int | None = None,
                     row_facing: str | None = None, gap_back_mm: float | None = None) -> dict:
    """Edits one room type of unit_profiles.json (the given fields only; refused values change nothing). The add-in uses
    the new values from its next placement; units already placed or drafted are not redone."""
    try:
        return units.set_profile(room_type, family, variant, flex_mm, offset_mm, reach_mm, wall_mm, gap_along_mm,
                                  gap_across_mm, rows, row_facing, gap_back_mm)
    except units.UnitsError as exc:
        raise CadToolError(str(exc)) from None


def _target_args(name: str, value, out: dict) -> None:
    """"pick" / "shaft" / [x, y] -> the add-in's {name: pick|shaft|point, <point name>: [x, y]}."""
    if value is None:
        return
    point_key = "point" if name == "target" else name.replace("_target", "_point")
    if isinstance(value, str):
        text = value.strip().lower()
        if text not in ("pick", "shaft"):
            raise CadToolError(f"{name} must be \"pick\", \"shaft\" or [x, y] in mm.")
        out[name] = text
        return
    try:
        x, y = (float(v) for v in value)
    except (TypeError, ValueError):
        raise CadToolError(f"{name} must be \"pick\", \"shaft\" or [x, y] in mm.") from None
    out[name] = "point"
    out[point_key] = [x, y]


def propose_routes(kinds: list[str] | None = None, target="pick", route_mode: str | None = None,
                   port_mode: str | None = None, min_stub: float | None = None, drain_target=None, power_target=None,
                   session: int | None = None, mode: str | None = None, progress=None, pick_ports: str | None = None,
                   cross_tolerance_mm: float | None = None) -> dict:
    """HVACROUTEDRAFT on the unit blocks the user selected: rough orthogonal trees to the target ("pick": the user picks
    it in CAD; "shaft": the nearest HVACROOMS shaft; or [x, y]; route_mode "line": the user picks or draws the trunk), preview + Yes/No in CAD (one undo group). pick_ports =
    none | missing | all: the user picks the ports of each selected model (without a rule / every model) in CAD first."""
    if pick_ports is not None:
        pick_ports = str(pick_ports).strip().lower()
        if pick_ports not in PICK_PORTS:
            raise CadToolError("pick_ports must be \"none\", \"missing\" or \"all\".")
    cross_tolerance_mm = _range("cross_tolerance_mm", cross_tolerance_mm, 0, 1000)
    mode = privacy.effective_mode(mode)
    sess = _session(session)
    args: dict = {}
    if kinds is not None:
        args["kinds"] = [str(k).strip().lower() for k in kinds]
    _target_args("target", target, args)
    _target_args("drain_target", drain_target, args)
    _target_args("power_target", power_target, args)
    if route_mode is not None:
        args["mode"] = route_mode
    if port_mode is not None:
        args["port_mode"] = port_mode
    if min_stub is not None:
        args["min_stub"] = float(min_stub)
    if cross_tolerance_mm is not None:
        args["cross_tolerance_mm"] = cross_tolerance_mm
    if pick_ports is not None and pick_ports != "none":
        args["pick_ports"] = pick_ports
    out = _done(sess, mode, _call(sess, "propose_routes", args, mode, progress), "propose_routes")
    if out.get("status") == "done" and (out.get("settings") or {}).get("port_mode") == "port":
        out["ports_assumption"] = PORTS_NOTE
    return out
