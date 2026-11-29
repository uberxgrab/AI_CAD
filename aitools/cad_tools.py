"""MCP tools on the drawing that is OPEN in AutoCAD / ZWCAD, through the add-in's AI bridge (docs/PHASE2_PLAN.md §3).

Read tools: cad_sessions, cad_drawing_info, cad_selection, cad_tagged, cad_result.
Proposals (preview + Yes/No in CAD, one undo group each): propose_norm, propose_ductline; export_boq (the CAD Save
dialog every time; the drawing is not changed).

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

from . import bridge, mep, privacy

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
    "cancelled": "Người dùng đã bấm Cancel ở hộp Save; không có file nào được ghi. Đừng tự gọi lại.",
}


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
    "waiting_user_pick": "waiting for the user to pick the fan / AHU end in CAD",
    "waiting_yes_no": "preview shown in CAD: waiting for the user's Yes / No",
    "waiting_save_dialog": "waiting for the user in the CAD Save dialog",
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


def _filter_by_tool(tool: str | None, data: dict, mode: str) -> dict:
    if tool == "cad_selection":
        return _filter_selection(data, mode)
    if tool == "cad_tagged":
        return _filter_tagged(data, mode)
    if tool == "export_boq":
        return _filter_boq(data, mode)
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


def propose_ductline(default_size: str | None = None, default_layer: str | None = None,
                     weld_tolerance: float | None = None, erase_lines: bool | None = None, session: int | None = None,
                     mode: str | None = None, progress=None) -> dict:
    mode = privacy.effective_mode(mode)
    sess = _session(session)
    args = {}
    for key, value in (("default_size", default_size), ("default_layer", default_layer),
                       ("weld_tolerance", weld_tolerance), ("erase_lines", erase_lines)):
        if value is not None:
            args[key] = value
    return _done(sess, mode, _call(sess, "propose_ductline", args, mode, progress), "propose_ductline")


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
