r"""Checks of the headless AI-bridge test in accoreconsole (tests/BridgeCoreTests/Acad/run-replay.ps1).

    python bridge_acad_check.py client <work> [--timeout 120] [--home <folder>] [--tools]
        A real pipe client (standard library only): waits for the session file that HVACAIBRIDGE writes in
        <home>/bridge/sessions (default <work>/home), connects to its pipe, sends hello and a few requests while
        accoreconsole serves them inside "HVACAIBRIDGE _Serve", prints every reply and writes them to
        <work>/pipe_replies.jsonl. For a manual check against a real AutoCAD after "HVACAIBRIDGE Start", pass
        --home %LOCALAPPDATA%\HvacAiCad (test_confirm then answers unknown_tool: it exists in test mode only).
        --tools: then, with that connection still open (so _Serve does not end while Python works), the real MCP
        tool functions of aitools/cad_tools.py (HVACAI_BRIDGE_HOME and AITOOLS_CONFIG from the environment):
        cad_sessions, propose_norm without a map (needs_map) and with one (apply_norm in CAD), cad_tagged,
        cad_drawing_info, export_boq; their results go to <work>/tools_results.json.
        --review (run 5, HVACAI_TEST_ANSWER and HVACAI_TEST_REVIEW unset): instead of the protocol requests, the room REVIEW
        through the real tool functions (phase C2 of docs/SIZING_REVIEW_PLAN.md): propose_rooms answers review_open and the
        queue is free while the review is open, cad_result(review_id) says review_open, a second review is refused, then the
        test tool test_review ends reviews as the user would (erase = E / U -> abandoned, commit, cancel); results go to
        <work>/review_results.json.
    python bridge_acad_check.py client <work> --loadunits   (run 6, phase D2: the loads and units review of propose_load_units
        through the tool functions; test_review kind load_units ends it; results go to <work>/loadunits_results.json)
    python bridge_acad_check.py check <work> [--no-pipe] [--review] [--loadunits]
        Checks the replay responses, the snapshot files, the request log and (unless --no-pipe) the pipe replies; with
        --review also the review run.
        Prints PASS/FAIL lines and "SUMMARY passed=<n> failed=<m>"; exit code 0 when nothing failed.

Not a unittest module (its name does not start with "test"), so the Python suite does not collect it.
"""
from __future__ import annotations

import argparse
import json
import os
import sys
import time
from pathlib import Path

DRAWING = "bridge_work.dwg"
CAD = "AutoCAD"          # "ZWCAD" with --cad ZWCAD (run-zw-tests.ps1 -Suite bridge)
TOOLS = ["cad_drawing_info", "cad_selection", "cad_tagged", "cad_result", "apply_norm", "propose_ductline", "export_boq",
         "apply_rooms", "apply_loads", "propose_units", "propose_routes", "propose_load_units", "propose_water_sizes",
         "move_unit", "propose_risers", "review_read", "review_edit", "test_review", "test_confirm"]
REPO = Path(__file__).resolve().parents[3]
NORM_MAP = {"M-P-WS": "WS", "M-HVAC-CHWS": "CHWS"}


class Checker:
    def __init__(self) -> None:
        self.passed = 0
        self.failed = 0

    def ok(self, name: str, condition: bool, detail: object = "") -> bool:
        if condition:
            self.passed += 1
            print(f"PASS {name}")
        else:
            self.failed += 1
            print(f"FAIL {name}: {detail}")
        return bool(condition)

    def eq(self, name: str, expected: object, actual: object) -> bool:
        return self.ok(name, expected == actual, f"expected {expected!r}, got {actual!r}")


def read_jsonl(path: Path) -> list[dict]:
    if not path.exists():
        return []
    return [json.loads(line) for line in path.read_text(encoding="utf-8").splitlines() if line.strip()]


def by_id(replies: list[dict]) -> dict[str, list[dict]]:
    groups: dict[str, list[dict]] = {}
    for reply in replies:
        groups.setdefault(reply.get("id") or "", []).append(reply)
    return groups


def final(replies: list[dict]) -> dict:
    ends = [r for r in replies if r.get("type") in ("result", "error")]
    return ends[-1] if ends else {}


def data(replies: list[dict]) -> dict:
    end = final(replies)
    return end.get("data") or {} if end.get("type") == "result" else {}


def check_hello(c: Checker, label: str, hello: dict, pid: int | None = None) -> None:
    c.eq(f"{label} hello type", "hello", hello.get("type"))
    c.eq(f"{label} hello cad", CAD, hello.get("cad"))
    version = hello.get("cad_version") or ""
    if CAD == "AutoCAD":
        c.ok(f"{label} hello cad_version names accoreconsole", "(accoreconsole)" in version, version)
    else:
        c.ok(f"{label} hello cad_version is the ZWCAD version", version[:1].isdigit() and "accoreconsole" not in version, version)
    c.eq(f"{label} hello drawing", DRAWING, hello.get("drawing"))
    c.eq(f"{label} hello protocols", [1], hello.get("protocols"))
    c.eq(f"{label} hello tools (test mode)", TOOLS, hello.get("tools"))
    c.ok(f"{label} hello addin_version", (hello.get("addin_version") or "").startswith("build "), hello.get("addin_version"))
    if pid is not None:
        c.eq(f"{label} hello pid is the session pid", pid, hello.get("pid"))
    else:
        c.ok(f"{label} hello pid", isinstance(hello.get("pid"), int) and hello["pid"] > 0, hello.get("pid"))


def check_replay_empty(c: Checker, work: Path) -> int | None:
    replies = read_jsonl(work / "responses_empty.jsonl")
    if not c.ok("empty: responses written", len(replies) > 0, work / "responses_empty.jsonl"):
        return None
    groups = by_id(replies)
    hello = replies[0]
    check_hello(c, "empty:", hello)

    for rid in ["e-info", "e-info-num", "e-info-case", "e-changed", "e-sel", "e-confirm", "e-rooms",
                "e-loads-out", "e-loads-in", "e-units", "e-result", "e-result-unknown"]:
        c.eq(f"empty: {rid} acked first", "ack", (groups.get(rid) or [{}])[0].get("type"))
        c.eq(f"empty: {rid} has exactly one final reply", 1,
             len([r for r in groups.get(rid, []) if r.get("type") in ("result", "error")]))

    info = data(groups.get("e-info", []))
    c.eq("e-info drawing", DRAWING, info.get("drawing"))
    c.ok("e-info insunits", isinstance(info.get("insunits"), int), info.get("insunits"))
    layers = info.get("layers") or []
    c.ok("e-info has layers", len(layers) > 1, len(layers))
    c.eq("e-info layers_total", len(layers), info.get("layers_total"))
    test_layer = [l for l in layers if l.get("name") == "BRIDGE-TEST"]
    c.ok("e-info BRIDGE-TEST layer with 2 objects", len(test_layer) == 1 and test_layer[0].get("objects") == 2, test_layer)
    c.ok("e-info model space objects", (info.get("model_space_objects") or 0) >= 2, info.get("model_space_objects"))
    c.eq("e-info HVACAI counts", {"HVACAI_LOAD": 1, "HVACAI_ROOM": 1}, info.get("hvacai"))
    c.ok("e-info extents", info.get("extents") is None or set(info["extents"]) == {"min", "max"}, info.get("extents"))
    c.ok("e-info current layer", isinstance(info.get("current_layer"), str) and info["current_layer"] != "", info.get("current_layer"))

    num = data(groups.get("e-info-num", []))
    c.ok("e-info-num drops the drawing name", "drawing" not in num and "layers" in num, sorted(num))
    c.eq("e-info-case (expect_drawing in another case and folder) runs", "result", final(groups.get("e-info-case", [])).get("type"))

    changed = final(groups.get("e-changed", []))
    c.eq("e-changed is document_changed", "document_changed", changed.get("code"))
    c.ok("e-changed names the active drawing", DRAWING in (changed.get("message") or ""), changed.get("message"))

    sel = final(groups.get("e-sel", []))
    c.eq("e-sel empty pickfirst: nothing_selected", "nothing_selected", sel.get("code"))
    c.ok("e-sel message asks to select", "Ask the user to select" in (sel.get("message") or ""), sel.get("message"))
    confirm = groups.get("e-confirm", [])
    c.eq("e-confirm (command tool) refused: nothing_selected", "nothing_selected", final(confirm).get("code"))
    c.ok("e-confirm never reached a prompt (no progress)", not any(r.get("type") == "progress" for r in confirm), confirm)

    rooms = data(groups.get("e-rooms", []))
    c.eq("e-rooms count", 1, rooms.get("count"))
    item = (rooms.get("items") or [{}])[0]
    c.eq("e-rooms item type", "LWPOLYLINE", item.get("type"))
    c.eq("e-rooms item layer", "BRIDGE-TEST", item.get("layer"))
    c.eq("e-rooms room", {"id": "R1", "kind": "room", "name": "Office A", "area_m2": 20}, item.get("room"))
    c.eq("e-rooms load on the same object", {"room_type": "office", "w_per_m2": 150, "kw": 3, "safety": 1}, item.get("load"))
    c.eq("e-rooms centre", [2500, 2000], item.get("center"))
    c.ok("e-rooms handle", isinstance(item.get("handle"), str) and item["handle"] != "", item.get("handle"))
    c.eq("e-loads-out (region elsewhere) count", 0, data(groups.get("e-loads-out", [])).get("count"))
    loads_in = data(groups.get("e-loads-in", []))
    c.eq("e-loads-in (reversed region corners) count", 1, loads_in.get("count"))
    room_num = ((loads_in.get("items") or [{}])[0]).get("room") or {}
    c.ok("e-loads-in numbers_only drops the room name", "name" not in room_num and room_num.get("id") == "R1", room_num)
    c.eq("e-units count", 0, data(groups.get("e-units", [])).get("count"))

    bad = groups.get("e-badkind", [])
    c.eq("e-badkind is bad_args without ack", ["error"], [r.get("type") for r in bad])
    c.eq("e-badkind code", "bad_args", final(bad).get("code"))

    result = groups.get("e-result", [])
    c.eq("e-result ack position 0", 0, (result or [{}])[0].get("position"))
    rd = data(result)
    c.eq("e-result state done", "done", rd.get("state"))
    c.eq("e-result final is the e-info result", ("result", "e-info", True),
         ((rd.get("final") or {}).get("type"), (rd.get("final") or {}).get("id"), (rd.get("final") or {}).get("ok")))
    c.eq("e-result-unknown state", "unknown", data(groups.get("e-result-unknown", [])).get("state"))
    c.eq("e-unknown tool (no arbitrary command or LISP)", "unknown_tool", final(groups.get("e-unknown", [])).get("code"))

    for rid in ("e-duct", "e-boq"):
        refused = groups.get(rid, [])
        c.eq(f"{rid} (proposal, empty pickfirst): nothing_selected", "nothing_selected", final(refused).get("code"))
        c.ok(f"{rid} never reached a prompt", not any(r.get("type") == "progress" for r in refused), refused)
    for rid, words in (("e-boq-badargs", "contingency_factor"), ("e-duct-badsize", "600x300")):
        bad = groups.get(rid, [])
        c.eq(f"{rid} refused before it is queued", ["error"], [r.get("type") for r in bad])
        c.eq(f"{rid} code", "bad_args", final(bad).get("code"))
        c.ok(f"{rid} message", words in (final(bad).get("message") or ""), final(bad).get("message"))
    nosnap = final(groups.get("e-norm-nosnap", []))
    c.eq("e-norm-nosnap: apply_norm of a missing snapshot is bad_args", "bad_args", nosnap.get("code"))
    c.ok("e-norm-nosnap says to call propose_norm again", "propose_norm" in (nosnap.get("message") or ""), nosnap.get("message"))
    # step 6
    for rid in ("e-punits", "e-proutes", "e-pluunits"):
        refused = groups.get(rid, [])
        c.eq(f"{rid} (step 6, empty pickfirst): nothing_selected", "nothing_selected", final(refused).get("code"))
        c.ok(f"{rid} never reached a prompt", not any(r.get("type") == "progress" for r in refused), refused)
    for rid, words in (("e-units-badkw", "2.8"), ("e-routes-badtarget", "pick, shaft or point"),
                       ("e-pluunits-badsafety", "safety_factor")):
        bad = groups.get(rid, [])
        c.eq(f"{rid} refused before it is queued", ["error"], [r.get("type") for r in bad])
        c.eq(f"{rid} code", "bad_args", final(bad).get("code"))
        c.ok(f"{rid} message", words in (final(bad).get("message") or ""), final(bad).get("message"))
    for rid, tool in (("e-rooms-nosnap", "propose_rooms"), ("e-loads-nosnap", "propose_loads")):
        nosnap = final(groups.get(rid, []))
        c.eq(f"{rid}: a missing snapshot is bad_args", "bad_args", nosnap.get("code"))
        c.ok(f"{rid} says to call {tool} again", tool in (nosnap.get("message") or ""), nosnap.get("message"))
    return hello.get("pid")


def check_replay_selected(c: Checker, work: Path) -> None:
    replies = read_jsonl(work / "responses_selected.jsonl")
    if not c.ok("selected: responses written", len(replies) > 0, work / "responses_selected.jsonl"):
        return
    groups = by_id(replies)
    check_hello(c, "selected:", replies[0])

    sel = data(groups.get("s-sel", []))
    c.eq("s-sel count", 2, sel.get("count"))
    c.eq("s-sel source", "pickfirst", sel.get("source"))
    c.eq("s-sel by type", {"LINE": 1, "LWPOLYLINE": 1}, sel.get("by_type"))
    c.eq("s-sel by layer", {"BRIDGE-TEST": 2}, sel.get("by_layer"))
    c.eq("s-sel bbox", {"min": [0, 0], "max": [5000, 4000]}, sel.get("bbox"))
    c.ok("s-sel has no snapshot", "snapshot" not in sel, sorted(sel))
    c.eq("s-sel-again: pickfirst still there", 2, data(groups.get("s-sel-again", [])).get("count"))

    snap = data(groups.get("s-snap", [])).get("snapshot") or {}
    folder = work / "home" / "work" / "bridge" / "s-snap"
    c.eq("s-snap folder", str(folder), snap.get("folder"))
    dxf = Path(snap.get("dxf") or "")
    c.ok("s-snap DXF written", dxf.is_file() and dxf.stat().st_size > 0, dxf)
    if dxf.is_file():
        head = dxf.read_text(encoding="utf-8", errors="replace")[:200]
        c.ok("s-snap DXF starts with a SECTION", "SECTION" in head, head[:40])
    handles_path = Path(snap.get("handles") or "")
    handles = json.loads(handles_path.read_text(encoding="utf-8")) if handles_path.is_file() else {}
    c.eq("s-snap handles.json maps both objects", 2, len(handles))
    c.eq("s-snap objects", 2, snap.get("objects"))
    meta_path = Path(snap.get("folder") or "") / "snapshot.json"
    meta = json.loads(meta_path.read_text(encoding="utf-8")) if meta_path.is_file() else {}
    c.eq("s-snap snapshot.json drawing", DRAWING, meta.get("drawing"))
    c.ok("s-snap snapshot.json pid", isinstance(meta.get("pid"), int) and meta["pid"] > 0, meta)
    c.eq("s-snap snapshot.json objects", 2, meta.get("objects"))

    confirm = groups.get("s-confirm", [])
    c.eq("s-confirm replies", ["ack", "progress", "result"], [r.get("type") for r in confirm])
    c.eq("s-confirm progress stage", "waiting_yes_no", (confirm[1] if len(confirm) > 1 else {}).get("stage"))
    c.eq("s-confirm answer (HVACAI_TEST_ANSWER=no)", {"answer": "no", "selected": 2}, data(confirm))
    c.eq("s-info runs", "result", final(groups.get("s-info", [])).get("type"))
    boq = groups.get("s-boq", [])
    c.eq("s-boq: nothing on takeoff layers -> nothing_to_do", "nothing_to_do", data(boq).get("answer"))
    c.ok("s-boq never opened the Save dialog", not any(r.get("stage") == "waiting_save_dialog" for r in boq), boq)
    c.eq("s-boq not exported curves (the room polyline and the line)", 2, data(boq).get("not_exported_curves"))


def check_proposals(c: Checker, work: Path) -> None:
    replies = read_jsonl(work / "responses_duct.jsonl")
    if not c.ok("duct: responses written", len(replies) > 0, work / "responses_duct.jsonl"):
        return
    groups = by_id(replies)
    layer = groups.get("x-duct-layer", [])
    c.eq("x-duct-layer: unknown default_layer is bad_args", "bad_args", final(layer).get("code"))
    c.ok("x-duct-layer: refused before the pick (no progress)", not any(r.get("type") == "progress" for r in layer), layer)
    c.ok("x-duct-layer lists the duct layers", "EIA_1 SUPPLY AIR" in (final(layer).get("message") or ""), final(layer).get("message"))
    duct = groups.get("x-duct", [])
    c.eq("x-duct replies", ["ack", "progress", "progress", "result"], [r.get("type") for r in duct])
    c.eq("x-duct stages", ["waiting_user_pick", "waiting_yes_no"], [r.get("stage") for r in duct if r.get("type") == "progress"])
    d = data(duct)
    c.eq("x-duct answer (HVACAI_TEST_ANSWER=yes)", "yes", d.get("answer"))
    c.eq("x-duct root is the typed pick", [-500000, -500000], d.get("root"))
    c.eq("x-duct lines", 3, d.get("lines"))
    c.eq("x-duct settings from the args and the dialog defaults",
         {"default_size": "400x300", "default_layer": "EIA_1 SUPPLY AIR", "weld_tolerance": 100, "erase_lines": False},
         d.get("settings"))
    planned, written = d.get("planned") or {}, d.get("written") or {}
    c.eq("x-duct no failed runs", 0, planned.get("runs_failed"))
    c.ok("x-duct runs drawn", (written.get("runs") or 0) >= 2 and written.get("runs") == planned.get("runs"), (planned, written))
    c.ok("x-duct ducts and a tap drawn", (written.get("ducts") or 0) >= 3 and (written.get("taps") or 0) >= 1, written)
    c.eq("x-duct single lines kept", 0, written.get("lines_erased"))
    c.eq("x-duct undo", "U once", d.get("undo"))
    info = data(groups.get("x-duct-info", []))
    c.ok("x-duct-info: fittings tagged HVACAI_FITTING now in the drawing", (info.get("hvacai") or {}).get("HVACAI_FITTING", 0) >= 1,
         info.get("hvacai"))
    supply = [l for l in info.get("layers") or [] if l.get("name") == "EIA_1 SUPPLY AIR"]
    c.ok("x-duct-info: objects on EIA_1 SUPPLY AIR", bool(supply) and supply[0].get("objects", 0) >= written.get("ducts", 1), supply)
    other = final(groups.get("x-norm-other", []))
    c.eq("x-norm-other: snapshot of another CAD session -> document_changed", "document_changed", other.get("code"))
    c.ok("x-norm-other message", "another CAD session" in (other.get("message") or ""), other.get("message"))

    boq = read_jsonl(work / "responses_boq.jsonl")
    g = by_id(boq)
    x = g.get("x-boq", [])
    c.eq("x-boq replies", ["ack", "progress", "result"], [r.get("type") for r in x])
    c.eq("x-boq stage", "waiting_save_dialog", (x[1] if len(x) > 1 else {}).get("stage"))
    xd = data(x)
    c.eq("x-boq answer", "saved", xd.get("answer"))
    c.ok("x-boq numbers_only: no folder path", "path" not in xd, sorted(xd))
    c.eq("x-boq file (test mode: HVACQTO's file name in the test folder)", "HVAC_Quantity_Takeoff.xml", xd.get("file"))
    c.eq("x-boq one steel row", 1, (xd.get("rows_by_group") or {}).get("steel"))
    c.eq("x-boq contingency factor", 1.05, xd.get("contingency_factor"))
    book = work / "boq_replay.xml"
    text = book.read_text(encoding="utf-8") if book.is_file() else ""
    c.ok("x-boq workbook written", "Workbook" in text, book)
    c.ok("x-boq workbook has the 1.05 factor and the DN100 steel row", "1.05" in text and "DN100" in text, book)

    cancel = read_jsonl(work / "responses_cancel.jsonl")
    cg = by_id(cancel).get("c-boq", [])
    c.eq("c-boq replies", ["ack", "progress", "result"], [r.get("type") for r in cg])
    c.eq("c-boq: Save dialog cancelled is a result, not an error", "cancelled", data(cg).get("answer"))
    c.ok("c-boq wrote no file", not (work / "boq_after_cancel.xml").exists(), work / "boq_after_cancel.xml")

    # step 6: propose_units on the BRIDGE-TEST room (HVACAI_LOAD 3 kW), then propose_routes on the placed cassette
    units = by_id(read_jsonl(work / "responses_units.jsonl")).get("x-units", [])
    c.eq("x-units replies", ["ack", "progress", "result"], [r.get("type") for r in units])
    c.eq("x-units stage", "waiting_yes_no", (units[1] if len(units) > 1 else {}).get("stage"))
    ud = data(units)
    c.eq("x-units answer (HVACAI_TEST_ANSWER=yes)", "yes", ud.get("answer"))
    item = (ud.get("items") or [{}])[0]
    c.eq("x-units: 3 kW -> one 3.6 kW cassette (2.8 x 1.03 < 3)", ("R1", 1, "FCU-CAS-3.6 kW", 32),
         (item.get("room"), item.get("units"), item.get("model"), item.get("index")))
    c.eq("x-units: the room name (privacy normal)", "Office A", item.get("name"))
    c.eq("x-units: inserted from the template", 1, (ud.get("written") or {}).get("inserted"))
    c.eq("x-units undo", "U once", ud.get("undo"))
    routes = by_id(read_jsonl(work / "responses_routes.jsonl"))
    noshaft = final(routes.get("x-routes-noshaft", []))
    c.eq("x-routes-noshaft: no shaft in the drawing -> failed", "failed", noshaft.get("code"))
    c.ok("x-routes-noshaft says to run propose_rooms or pick", "propose_rooms" in (noshaft.get("message") or ""), noshaft.get("message"))
    c.ok("x-routes-noshaft never reached a prompt", not any(r.get("type") == "progress" for r in routes.get("x-routes-noshaft", [])),
         routes.get("x-routes-noshaft"))
    xr = routes.get("x-routes", [])
    c.eq("x-routes stages", ["waiting_user_pick", "waiting_yes_no"], [r.get("stage") for r in xr if r.get("type") == "progress"])
    rd = data(xr)
    c.eq("x-routes answer", "yes", rd.get("answer"))
    c.eq("x-routes target is the typed pick", ([2500, -3000], "pick"), (rd.get("target"), rd.get("target_from")))
    c.eq("x-routes only the refrigerant draft", ["refrig"], (rd.get("settings") or {}).get("kinds"))
    drafts = rd.get("drafts") or [{}]
    c.ok("x-routes refrigerant polylines on HVAC-DRAFT-REFRIG", drafts[0].get("layer") == "HVAC-DRAFT-REFRIG"
         and (drafts[0].get("polylines") or 0) >= 1, drafts)
    c.ok("x-routes written", ((rd.get("written") or {}).get("polylines") or 0) >= 1, rd.get("written"))
    c.ok("x-routes states the port assumption", "ASSUMPTIONS" in (rd.get("ports_note") or ""), rd.get("ports_note"))
    c.ok("x-routes next step names HVACREFRIG", any("HVACREFRIG" in n for n in rd.get("next_steps") or []), rd.get("next_steps"))


def check_sized(c: Checker, work: Path) -> None:
    """Phase E: propose_ductline size_mode=calculate and propose_water_sizes (run "sized"): the AI passes inputs, the user's tables decide."""
    duct = by_id(read_jsonl(work / "responses_sized_duct.jsonl"))
    if not c.ok("sized: duct responses written", len(duct) > 0, work / "responses_sized_duct.jsonl"):
        return
    bad = duct.get("z-duct-bad", [])
    c.eq("z-duct-bad: preset without calculate is bad_args", "bad_args", final(bad).get("code"))
    c.ok("z-duct-bad: refused before any prompt", not any(r.get("type") == "progress" for r in bad), bad)
    z = duct.get("z-duct", [])
    c.eq("z-duct stages: the pick, the table, the Yes/No", ["waiting_user_pick", "waiting_user_table", "waiting_yes_no"],
         [r.get("stage") for r in z if r.get("type") == "progress"])
    d = data(z)
    c.eq("z-duct answer (HVACAI_TEST_ANSWER=yes)", "yes", d.get("answer"))
    c.eq("z-duct root is the typed pick", [-500000, -500000], d.get("root"))
    c.eq("z-duct size_mode", "calculate", (d.get("settings") or {}).get("size_mode"))
    sizing = d.get("sizing") or {}
    c.eq("z-duct preset is the AI's", "return", sizing.get("preset"))
    c.eq("z-duct terminals", 2, sizing.get("terminals"))
    c.eq("z-duct both ends have an airflow", 2, sizing.get("terminals_with_airflow"))
    c.eq("z-duct the AI named three terminals", 3, sizing.get("terminals_named_by_ai"))
    c.eq("z-duct the position that matches no terminal is listed", [[-1, -1]], sizing.get("unmatched_terminals"))
    c.ok("z-duct the table's sizes are reported", len(sizing.get("sizes") or []) >= 1, sizing)
    planned, written = d.get("planned") or {}, d.get("written") or {}
    c.eq("z-duct no failed runs", 0, planned.get("runs_failed"))
    c.ok("z-duct runs and ducts drawn", (written.get("runs") or 0) >= 2 and (written.get("ducts") or 0) >= 3, written)
    c.eq("z-duct undo", "U once", d.get("undo"))

    water = by_id(read_jsonl(work / "responses_sized_water.jsonl"))
    if not c.ok("sized: water responses written", len(water) > 0, work / "responses_sized_water.jsonl"):
        return
    c.eq("z-water-bad: unknown pipe_type is bad_args", "bad_args", final(water.get("z-water-bad", [])).get("code"))
    w = water.get("z-water", [])
    c.eq("z-water replies: the table only (the plant end is given)", ["ack", "progress", "result"], [r.get("type") for r in w])
    c.eq("z-water stage", ["waiting_user_table"], [r.get("stage") for r in w if r.get("type") == "progress"])
    d = data(w)
    c.eq("z-water answer", "applied", d.get("answer"))
    c.eq("z-water root is the given point", [-520000, -540000], d.get("root"))
    c.eq("z-water plant end", "point", d.get("plant_end_from"))
    c.eq("z-water pipe type", "CHWS", d.get("pipe_type"))
    c.eq("z-water two segments (trunk to the tap, trunk beyond) and the tap line: three", 3, d.get("segments"))
    c.eq("z-water two terminals", 2, d.get("terminals"))
    c.eq("z-water the position that matches no terminal is listed", [[1, 1]], d.get("unmatched_terminals"))
    sizing = d.get("sizing") or {}
    c.eq("z-water total load", 60, sizing.get("terminal_total_kw"))
    # 40 kW = 6.87 m3/h (DN50: over DN40's 5.90, under DN50's 9.42), 20 kW = 3.44 m3/h (DN32: under 4.35), 60 kW = 10.31 m3/h (DN65: over DN50's 9.42).
    dns = {row.get("kw"): row.get("dn") for row in sizing.get("segments") or []}
    c.eq("z-water sizes of the table by load (kW -> DN)", {60: 65, 40: 50, 20: 32}, dns)
    c.eq("z-water undo", "U once", d.get("undo"))


def log_entries(home: Path) -> list[dict]:
    entries: list[dict] = []
    for path in sorted((home / "bridge" / "log").glob("*.jsonl")):
        entries += read_jsonl(path)
    return entries


def check_log(c: Checker, work: Path, pid: int | None) -> None:
    home = work / "home"
    entries = log_entries(home)
    ids = {e.get("id") for e in entries}
    expected = {"e-info", "e-info-num", "e-info-case", "e-changed", "e-sel", "e-confirm", "e-rooms", "e-loads-out",
                "e-loads-in", "e-units", "e-badkind", "e-result", "e-result-unknown", "e-unknown", "e-duct", "e-boq",
                "e-boq-badargs", "e-duct-badsize", "e-norm-nosnap", "e-pluunits", "e-pluunits-badsafety",
                "s-sel", "s-sel-again", "s-snap", "s-confirm", "s-info", "s-boq",
                "x-duct-layer", "x-duct", "x-duct-info", "x-norm-other", "x-boq", "c-boq"}
    c.ok("log has every replayed request", expected <= ids, sorted(expected - ids))
    get = {e.get("id"): e for e in entries}
    c.eq("log e-sel status", "nothing_selected", (get.get("e-sel") or {}).get("status"))
    c.eq("log e-badkind status", "bad_args", (get.get("e-badkind") or {}).get("status"))
    c.eq("log s-confirm answer", "no", (get.get("s-confirm") or {}).get("answer"))
    c.eq("log s-confirm counts", {"selected": 2}, (get.get("s-confirm") or {}).get("counts"))
    c.eq("log e-rooms args", {"kind": "rooms"}, (get.get("e-rooms") or {}).get("args"))
    c.eq("log x-duct answer", "yes", (get.get("x-duct") or {}).get("answer"))
    c.eq("log x-duct args", {"default_size": "400x300", "weld_tolerance": 100}, (get.get("x-duct") or {}).get("args"))
    c.eq("log x-boq answer", "saved", (get.get("x-boq") or {}).get("answer"))
    c.eq("log c-boq answer", "cancelled", (get.get("c-boq") or {}).get("answer"))
    if pid is not None:
        c.eq("log session is the CAD pid", pid, (get.get("e-info") or {}).get("session"))
    sessions = list((home / "bridge" / "sessions").glob("*.json")) if (home / "bridge" / "sessions").exists() else []
    c.eq("no session file is left behind", [], [s.name for s in sessions])
    real = Path(os.environ.get("LOCALAPPDATA", "")) / "HvacAiCad" / "bridge" / "log"
    leaked = [p for p in real.glob("*.jsonl") if any(e.get("id") in expected for e in read_jsonl(p))] if real.exists() else []
    c.eq("nothing written into the user's %LOCALAPPDATA% log", [], [str(p) for p in leaked])


# ---- pipe client -------------------------------------------------------------------------------------------

def connect(work: Path, timeout: float, home: Path | None, session_name: str = "pipe_session.json"):
    """Waits for the session file of the served bridge, opens its pipe. Returns (pipe, session) or None."""
    work.mkdir(parents=True, exist_ok=True)
    sessions = (home or work / "home") / "bridge" / "sessions"
    deadline = time.time() + timeout
    session_file = None
    while time.time() < deadline and session_file is None:
        found = sorted(sessions.glob("*.json")) if sessions.exists() else []
        session_file = found[0] if found else None
        if session_file is None:
            time.sleep(0.2)
    if session_file is None:
        print("client: no session file appeared", file=sys.stderr)
        return None
    time.sleep(0.2)
    session = json.loads(session_file.read_text(encoding="utf-8"))
    (work / session_name).write_text(json.dumps(session), encoding="utf-8")

    pipe = None
    while time.time() < deadline and pipe is None:
        try:
            pipe = open(session["pipe"], "r+b", buffering=0)
        except OSError:
            time.sleep(0.2)
    if pipe is None:
        print("client: could not open " + session["pipe"], file=sys.stderr)
        return None
    return pipe, session


def run_client(work: Path, timeout: float, home: Path | None = None, tools: bool = False, review: bool = False,
               loadunits: bool = False) -> int:
    connection = connect(work, timeout, home, "loadunits_session.json" if loadunits else "review_session.json" if review else "pipe_session.json")
    if connection is None:
        return 2
    pipe, session = connection
    if loadunits:
        # Run 6: only the loads and units review, through the tool functions (the connection stays open so _Serve keeps serving).
        try:
            run_loadunits_tools(work)
        except (OSError, EOFError, ValueError) as ex:
            print(f"client: {ex}", file=sys.stderr)
        finally:
            pipe.close()
        return 0
    if review:
        # Run 5: only the room review, through the tool functions (the connection stays open so _Serve keeps serving).
        try:
            run_review_tools(work)
        except (OSError, EOFError, ValueError) as ex:
            print(f"client: {ex}", file=sys.stderr)
        finally:
            pipe.close()
        return 0

    replies: list[dict] = []

    def send(obj: dict | str) -> None:
        text = obj if isinstance(obj, str) else json.dumps(obj, ensure_ascii=False)
        pipe.write((text + "\n").encode("utf-8"))

    def read() -> dict:
        line = pipe.readline()
        if not line:
            raise EOFError("the bridge closed the pipe")
        reply = json.loads(line.decode("utf-8"))
        replies.append(reply)
        print(json.dumps(reply, ensure_ascii=False)[:400])
        return reply

    def request(rid: str, tool: str, args: dict | None = None, privacy: str = "normal", **extra) -> None:
        message = {"v": 1, "type": "request", "id": rid, "tool": tool, "privacy": privacy, **extra}
        if args is not None:
            message["args"] = args
        send(message)
        while True:
            reply = read()
            if reply.get("id") == rid and reply.get("type") in ("result", "error"):
                return
            if reply.get("type") == "error" and not reply.get("id"):
                return

    try:
        send({"v": 1, "type": "hello"})
        read()
        request("p-info", "cad_drawing_info", expect_drawing=DRAWING.upper())
        request("p-sel", "cad_selection", {})
        request("p-confirm", "test_confirm")
        request("p-tagged", "cad_tagged", {"kind": "rooms"}, privacy="numbers_only")
        request("p-result", "cad_result", {"id": "p-info"})
        send("{oops")
        read()
        if tools:
            run_tools(work)        # this connection stays open meanwhile, so _Serve keeps serving
    except (OSError, EOFError, ValueError) as ex:
        print(f"client: {ex}", file=sys.stderr)
    finally:
        pipe.close()
        with open(work / "pipe_replies.jsonl", "w", encoding="utf-8") as out:
            for reply in replies:
                out.write(json.dumps(reply, ensure_ascii=False) + "\n")
    return 0


def run_review_tools(work: Path) -> None:
    """Run 5: the room review of propose_rooms (phase C2) as Copilot would drive it, with the test tool test_review standing in
    for the user's Commit / Cancel / E in CAD. HVACAI_TEST_ANSWER and HVACAI_TEST_REVIEW are unset, so a review stays open."""
    import traceback
    sys.path.insert(0, str(REPO))
    from aitools import bridge, cad_tools
    results: dict = {}

    def step(name, call):
        try:
            results[name] = call()
        except Exception as ex:  # noqa: BLE001
            results[name] = {"error": type(ex).__name__, "message": str(ex)}
            if not isinstance(ex, (cad_tools.CadToolError, bridge.BridgeError)):
                traceback.print_exc(file=sys.stderr)

    def user(action: str):
        """What the user does in CAD (a test tool: the add-in presses the button / erases the drafts, like E or U)."""
        return lambda: bridge.request(bridge.pick_session(), "test_review", {"action": action}, "normal")["data"]

    def propose(name):
        step(name, lambda: cad_tools.propose_rooms(wall_layers=["bridge-test"]))

    def end_of(name, source):
        step(name, lambda: cad_tools.cad_result(results[source]["id"]))

    # 1. the review opens: the request is finished, the queue is free, the drawing was not changed except the drafts
    propose("open")
    end_of("still_open", "open")
    step("refused", lambda: cad_tools.propose_rooms(wall_layers=["bridge-test"]))
    step("info_while_open", lambda: cad_tools.cad_drawing_info())
    step("rooms_while_open", lambda: cad_tools.cad_tagged("rooms"))
    # 2. the user erases the drafts (E / U): abandoned
    step("erase", user("erase"))
    end_of("abandoned", "open")
    step("rooms_after_abandon", lambda: cad_tools.cad_tagged("rooms"))
    # 3. a new review, cancelled by the user: only the drafts go
    propose("open2")
    step("cancel", user("cancel"))
    end_of("cancelled", "open2")
    step("rooms_after_cancel", lambda: cad_tools.cad_tagged("rooms"))
    # 4. a new review, committed by the user (last: the written room replaces the outline the room was found from)
    propose("open3")
    step("commit", user("commit"))
    end_of("committed", "open3")
    step("rooms_after_commit", lambda: cad_tools.cad_tagged("rooms"))
    step("info_end", lambda: cad_tools.cad_drawing_info())
    (work / "review_results.json").write_text(json.dumps(results, ensure_ascii=False, indent=1), encoding="utf-8")


def check_loadunits(c: Checker, work: Path) -> None:
    """Phase D2 (propose_load_units): review_open at once, cad_result follows it to abandoned / cancelled / committed."""
    path = work / "loadunits_results.json"
    if not c.ok("load units: results written", path.is_file(), path):
        return
    r = json.loads(path.read_text(encoding="utf-8"))
    opened = r.get("lu_open") or {}
    c.eq("load units: propose_load_units answers review_open (status and answer)", ("review_open", "review_open"),
         (opened.get("status"), opened.get("answer")))
    c.eq("load units: review_id is the request id", opened.get("id"), opened.get("review_id"))
    meaning = opened.get("answer_meaning") or ""
    c.ok("load units: what the model is told: wait, do not go on, the loads and units wording, W/m2 is a placeholder",
         all(w in meaning for w in ("cad_result", "ĐỪNG gọi bước kế", "TẢI VÀ DÀN LẠNH", "GIÁ TRỊ TẠM")), meaning)
    c.eq("load units: one room, cooled, one draft unit, nothing flagged", (1, 1, 1, 0, True),
         (opened.get("rooms"), opened.get("cooled"), opened.get("drafts"), opened.get("flagged_rows"), opened.get("table_is_placeholder")))
    c.ok("load units: the host window kind is reported (none in accoreconsole, palette or form in ZWCAD)",
         opened.get("window") == "none" if CAD == "AutoCAD" else opened.get("window") in ("palette", "form"), opened.get("window"))
    c.ok("load units: no written count before Commit", "written" not in opened, sorted(opened))
    row = (opened.get("items") or [{}])[0]
    c.eq("load units: the row: room R9, office, 20 m2, one FCU-CAS cassette", ("R9", "office", 20.0, 1),
         (row.get("id"), row.get("type"), row.get("area_m2"), row.get("units")))
    c.ok("load units: the model chosen is a template cassette and the load follows the placeholder table",
         str(row.get("model") or "").startswith("FCU-CAS-") and abs((row.get("load_kw") or 0) - 20.0 * (row.get("w_per_m2") or 0) * 1.1 / 1000.0) < 0.01, row)
    still = r.get("lu_still") or {}
    c.eq("load units: cad_result says review_open while the user reviews", ("review_open", "review_open", "review_open"),
         (still.get("state"), still.get("status"), still.get("answer")))
    c.eq("load units: cad_result keeps the review id", opened.get("id"), still.get("review_id"))
    c.ok("load units: cad_result uses the loads and units wording", "TẢI VÀ DÀN LẠNH" in (still.get("answer_meaning") or ""), still.get("answer_meaning"))
    refused = r.get("lu_refused") or {}
    c.eq("load units: a second review is refused while one is open", "CadToolError", refused.get("error"))
    c.ok("load units: the refusal says how to go on", "still open" in (refused.get("message") or "") and "Commit or Cancel" in (refused.get("message") or ""),
         refused.get("message"))
    no_yes_no = r.get("lu_review_false") or {}
    c.eq("load units: review=false is refused before it reaches CAD", "CadToolError", no_yes_no.get("error"))
    c.ok("load units: review=false points to propose_loads + propose_units", "propose_loads" in (no_yes_no.get("message") or "")
         and "propose_units" in (no_yes_no.get("message") or ""), no_yes_no.get("message"))
    info = {l.get("name"): l.get("objects") for l in (r.get("lu_info_while_open") or {}).get("layers") or []}
    c.ok("load units: the queue is free: a read tool runs while the review is open and sees the draft unit",
         (info.get("EIA_1 MECHANICAL EQUIPMENT") or 0) >= 1, info.get("EIA_1 MECHANICAL EQUIPMENT"))
    c.eq("load units: no unit is placed (HVACAI_PLACED) before Commit", 0, len((r.get("lu_units_while_open") or {}).get("items") or []))
    # abandoned
    c.eq("load units: test erase removed the draft unit", 1, (r.get("lu_erase") or {}).get("erased"))
    gone = r.get("lu_abandoned") or {}
    c.eq("load units: erased drafts end the review as abandoned", ("abandoned", "abandoned"), (gone.get("state"), gone.get("status")))
    c.ok("load units: abandoned says why", "drafts are gone" in (gone.get("reason") or ""), gone.get("reason"))
    c.ok("load units: abandoned tells the model not to call again", "đừng tự gọi lại" in (gone.get("answer_meaning") or ""), gone.get("answer_meaning"))
    # cancelled
    cancelled = r.get("lu_cancelled") or {}
    c.eq("load units: Cancel ends the review as cancelled, one draft unit erased", ("cancelled", "cancelled", 1),
         (cancelled.get("state"), cancelled.get("status"), cancelled.get("drafts_erased")))
    c.eq("load units: Cancel wrote nothing (no unit is placed)", 0, len((r.get("lu_units_after_cancel") or {}).get("items") or []))
    # committed
    done = r.get("lu_committed") or {}
    written = done.get("written") or {}
    c.eq("load units: Commit ends the review as committed", ("committed", "committed"), (done.get("state"), done.get("status")))
    c.eq("load units: committed: one room's load and one unit written, nothing replaced or skipped, U once", (1, 1, 0, 0, "U once"),
         (written.get("rooms"), written.get("units"), written.get("replaced_earlier"), written.get("skipped_rooms"), done.get("undo")))
    c.ok("load units: committed: the CSV is named and the total is the row's load", str(written.get("csv_file") or "").endswith("_HVACLOAD.csv")
         and abs((written.get("total_kw") or 0) - (row.get("load_kw") or 0)) < 0.01, written)
    c.ok("load units: committed tells the model the next step is open", "propose_routes" in (done.get("answer_meaning") or ""), done.get("answer_meaning"))
    placed = (r.get("lu_units_after_commit") or {}).get("items") or []
    c.eq("load units: one unit placed after Commit, a template cassette", (1, True),
         (len(placed), str((placed[0] if placed else {}).get("block") or "").startswith("FCU-CAS-")))
    loads = (r.get("lu_loads_after_commit") or {}).get("items") or []
    mine = [i for i in loads if (i.get("room") or {}).get("id") == "R9"]
    c.eq("load units: the room R9 carries its load after Commit (the setup's R1 keeps the load it had)", (1, "office"),
         (len(mine), ((mine[0] if mine else {}).get("load") or {}).get("room_type")))
    # the request log
    ids = [opened.get("id"), (r.get("lu_open2") or {}).get("id"), (r.get("lu_open3") or {}).get("id")]
    c.ok("load units: the three reviews have request ids", all(ids), ids)
    entries = [e for e in log_entries(work / "home") if e.get("id") in ids]
    ends = [(e.get("id"), e.get("tool"), e.get("answer")) for e in entries if e.get("event") == "review_end"]
    c.eq("load units: the three ends are in the request log, in order", list(zip(ids, ["propose_load_units"] * 3, ["abandoned", "cancelled", "committed"])), ends)
    opens = [(e.get("id"), e.get("status"), e.get("answer")) for e in entries if not e.get("event")]
    c.eq("load units: the three requests are logged as ok / review_open", [(i, "ok", "review_open") for i in ids], opens)
    refused_log = [e for e in log_entries(work / "home") if e.get("tool") == "propose_load_units" and e.get("status") == "failed"]
    c.eq("load units: the refused request is logged as failed", 1, len(refused_log))


def run_loadunits_tools(work: Path) -> None:
    """Run 6 (phase D2): the loads and units review of propose_load_units as Copilot would drive it, with the test tool test_review
    (kind load_units) standing in for the user's Commit / Cancel / E in CAD. HVACAI_TEST_ANSWER and HVACAI_TEST_REVIEW are unset, so a
    review stays open. The room is the HVAC-ROOM polyline R9 that the run's script makes and selects."""
    import traceback
    sys.path.insert(0, str(REPO))
    from aitools import bridge, cad_tools
    results: dict = {}

    def step(name, call):
        try:
            results[name] = call()
        except Exception as ex:  # noqa: BLE001
            results[name] = {"error": type(ex).__name__, "message": str(ex)}
            if not isinstance(ex, (cad_tools.CadToolError, bridge.BridgeError)):
                traceback.print_exc(file=sys.stderr)

    def end_of(name, source):
        step(name, lambda: cad_tools.cad_result(results[source]["id"]))

    # the review opens, a second one and review=false are refused, the user erases the drafts / cancels / commits
    def user_lu(action: str):
        return lambda: bridge.request(bridge.pick_session(), "test_review", {"action": action, "kind": "load_units"}, "normal")["data"]

    def propose_lu(name):
        step(name, lambda: cad_tools.propose_load_units())

    propose_lu("lu_open")
    end_of("lu_still", "lu_open")
    step("lu_refused", lambda: cad_tools.propose_load_units())
    step("lu_review_false", lambda: cad_tools.propose_load_units(review=False))
    step("lu_info_while_open", lambda: cad_tools.cad_drawing_info())
    step("lu_loads_while_open", lambda: cad_tools.cad_tagged("loads"))
    step("lu_units_while_open", lambda: cad_tools.cad_tagged("units"))
    step("lu_erase", user_lu("erase"))
    end_of("lu_abandoned", "lu_open")
    propose_lu("lu_open2")
    step("lu_cancel", user_lu("cancel"))
    end_of("lu_cancelled", "lu_open2")
    step("lu_units_after_cancel", lambda: cad_tools.cad_tagged("units"))
    propose_lu("lu_open3")
    step("lu_commit", user_lu("commit"))
    end_of("lu_committed", "lu_open3")
    step("lu_units_after_commit", lambda: cad_tools.cad_tagged("units"))
    step("lu_loads_after_commit", lambda: cad_tools.cad_tagged("loads"))
    (work / "loadunits_results.json").write_text(json.dumps(results, ensure_ascii=False, indent=1), encoding="utf-8")


def check_review(c: Checker, work: Path) -> None:
    path = work / "review_results.json"
    if not c.ok("review: results written", path.is_file(), path):
        return
    r = json.loads(path.read_text(encoding="utf-8"))
    opened = r.get("open") or {}
    c.eq("review: propose_rooms answers review_open (status and answer)", ("review_open", "review_open"),
         (opened.get("status"), opened.get("answer")))
    c.eq("review: review_id is the request id", opened.get("id"), opened.get("review_id"))
    c.ok("review: what the model is told: wait, do not go on, cad_result",
         all(w in (opened.get("answer_meaning") or "") for w in ("cad_result", "ĐỪNG gọi bước kế", "HVAC-ROOM-DRAFT")), opened.get("answer_meaning"))
    c.eq("review: one draft, one room, no shaft", (1, 1, 0, "HVAC-ROOM-DRAFT"),
         (opened.get("drafts"), opened.get("rooms"), opened.get("shafts"), opened.get("layer")))
    c.ok("review: the host window kind is reported (none in accoreconsole, palette or form in ZWCAD)",
         opened.get("window") == "none" if CAD == "AutoCAD" else opened.get("window") in ("palette", "form"), opened.get("window"))
    c.eq("review: one row is flagged (the room has no name: the test outline carries none, but the id R1)", 1, opened.get("flagged_rows"))
    c.ok("review: no written count before Commit", "written" not in opened, sorted(opened))
    c.eq("review: the 20 m2 room and the wall layer", (["BRIDGE-TEST"], 20.0),
         (opened.get("wall_layers"), (opened.get("found") or {}).get("total_area_m2")))
    still = r.get("still_open") or {}
    c.eq("review: cad_result says review_open while the user reviews", ("review_open", "review_open", "review_open"),
         (still.get("state"), still.get("status"), still.get("answer")))
    c.eq("review: cad_result keeps the review id", opened.get("id"), still.get("review_id"))
    refused = r.get("refused") or {}
    c.eq("review: a second review is refused while one is open", "CadToolError", refused.get("error"))
    c.ok("review: the refusal says how to go on", "still open" in (refused.get("message") or "") and "Commit or Cancel" in (refused.get("message") or ""),
         refused.get("message"))
    info = {l.get("name"): l.get("objects") for l in (r.get("info_while_open") or {}).get("layers") or []}
    c.eq("review: the queue is free: a read tool runs while the review is open and sees the draft", 1, info.get("HVAC-ROOM-DRAFT"))
    while_open = [i for i in (r.get("rooms_while_open") or {}).get("items") or [] if i.get("layer") == "HVAC-ROOM"]
    c.eq("review: nothing is written as a room before Commit (only the original tagged outline exists, on BRIDGE-TEST)", 0, len(while_open))
    # abandoned
    c.eq("review: test erase removed the draft", 1, (r.get("erase") or {}).get("erased"))
    gone = r.get("abandoned") or {}
    c.eq("review: erased drafts end the review as abandoned", ("abandoned", "abandoned"), (gone.get("state"), gone.get("status")))
    c.ok("review: abandoned says why", "drafts are gone" in (gone.get("reason") or ""), gone.get("reason"))
    c.ok("review: abandoned tells the model not to call again", "đừng tự gọi lại" in (gone.get("answer_meaning") or ""), gone.get("answer_meaning"))
    c.eq("review: abandoned wrote nothing", 0, len([i for i in (r.get("rooms_after_abandon") or {}).get("items") or [] if i.get("layer") == "HVAC-ROOM"]))
    # cancelled: only the drafts went, nothing was written
    cancelled = r.get("cancelled") or {}
    c.eq("review: Cancel ends the review as cancelled, one draft erased", ("cancelled", "cancelled", 1),
         (cancelled.get("state"), cancelled.get("status"), cancelled.get("drafts_erased")))
    after_cancel = [i for i in (r.get("rooms_after_cancel") or {}).get("items") or [] if i.get("layer") == "HVAC-ROOM"]
    c.eq("review: Cancel wrote nothing (no outline on HVAC-ROOM)", 0, len(after_cancel))
    # committed
    done = r.get("committed") or {}
    c.eq("review: Commit ends the review as committed", ("committed", "committed"), (done.get("state"), done.get("status")))
    c.eq("review: committed: one room written, the original tagged outline replaced", (1, 1, "HVAC-ROOM"),
         ((done.get("written") or {}).get("rooms"), (done.get("written") or {}).get("replaced_earlier"), (done.get("written") or {}).get("layer")))
    c.eq("review: committed: nothing left as a draft, U once", (0, "U once"), (done.get("left_as_drafts"), done.get("undo")))
    after_commit = [i for i in (r.get("rooms_after_commit") or {}).get("items") or [] if i.get("layer") == "HVAC-ROOM"]
    c.eq("review: one outline on HVAC-ROOM after Commit", 1, len(after_commit))
    end_layers = {l.get("name"): l.get("objects") for l in (r.get("info_end") or {}).get("layers") or []}
    c.ok("review: no draft is left at the end", not end_layers.get("HVAC-ROOM-DRAFT"), end_layers.get("HVAC-ROOM-DRAFT"))
    # the request log
    ids = [opened.get("id"), (r.get("open2") or {}).get("id"), (r.get("open3") or {}).get("id")]
    c.ok("review: the three reviews have request ids", all(ids), ids)
    entries = [e for e in log_entries(work / "home") if e.get("id") in ids]
    ends = [(e.get("id"), e.get("tool"), e.get("answer")) for e in entries if e.get("event") == "review_end"]
    c.eq("review: the three ends are in the request log, in order", list(zip(ids, ["apply_rooms"] * 3, ["abandoned", "cancelled", "committed"])), ends)
    opens = [(e.get("id"), e.get("status"), e.get("answer")) for e in entries if not e.get("event")]
    c.eq("review: the three requests are logged as ok / review_open", [(i, "ok", "review_open") for i in ids], opens)
    refused_log = [e for e in log_entries(work / "home") if e.get("tool") == "apply_rooms" and e.get("status") == "failed"]
    c.eq("review: the refused request is logged as failed", 1, len(refused_log))


def run_live(work: Path, timeout: float, home: Path | None = None, variant: str = "units") -> int:
    """A pipe client for a LIVE bridge ("HVACAIBRIDGE Start", the script has ended, the CAD sits idle): the requests are taken
    by the Idle / timer dispatcher, and a command tool by HVACAIRUN, which the bridge queued with SendStringToExecute. Records
    each request with the time it took (<work>/live_<variant>.json), so a request that never starts shows up as a failed step.
    variant "units": the BRIDGE-TEST objects are selected (reads, test_confirm, propose_units); "boq": the CHWS DN100 line
    (export_boq); "review" (phase C2): the BRIDGE-TEST objects, the real tool functions: propose_rooms opens the review
    through HVACAIRUN (the real window host), the test tool test_review cancels the first review and commits the second."""
    import threading
    connection = connect(work, timeout, home, f"live_{variant}_session.json")
    if connection is None:
        return 2
    pipe, session = connection
    replies: list[dict] = []
    steps: dict[str, dict] = {}
    state = {"deadline": time.time() + 30}

    def save() -> None:
        (work / f"live_{variant}.json").write_text(json.dumps(steps, ensure_ascii=False, indent=1), encoding="utf-8")
        with open(work / f"live_{variant}_replies.jsonl", "w", encoding="utf-8") as out:
            for reply in replies:
                out.write(json.dumps(reply, ensure_ascii=False) + "\n")

    def watchdog() -> None:
        # One synchronous handle: a read in another thread would block the writes, so the main thread reads and this thread
        # only ends the process (after saving what was seen) when a reply does not come in time.
        while True:
            time.sleep(0.5)
            if time.time() > state["deadline"]:
                steps["timeout"] = {"message": "no reply in time", "pending": [k for k, v in steps.items() if v.get("final") is None]}
                save()
                print("client: no reply in time", file=sys.stderr)
                os._exit(3)

    threading.Thread(target=watchdog, daemon=True).start()

    def read() -> dict:
        line = pipe.readline()
        if not line:
            raise EOFError("the bridge closed the pipe")
        reply = json.loads(line.decode("utf-8"))
        replies.append(reply)
        print(json.dumps(reply, ensure_ascii=False)[:400])
        return reply

    def call(rid: str, tool: str, args: dict | None = None, privacy: str = "normal", wait: float = 40, **extra) -> dict:
        message = {"v": 1, "type": "request", "id": rid, "tool": tool, "privacy": privacy, **extra}
        if args is not None:
            message["args"] = args
        started = time.time()
        state["deadline"] = started + wait
        step = {"tool": tool, "final": None, "elapsed_s": None, "types": []}
        steps[rid] = step
        pipe.write((json.dumps(message, ensure_ascii=False) + "\n").encode("utf-8"))
        while True:
            reply = read()
            if reply.get("id") == rid:
                step["types"].append(reply.get("type") + (":" + str(reply.get("stage")) if reply.get("stage") else ""))
                if reply.get("type") in ("result", "error"):
                    step["final"] = reply
                    step["elapsed_s"] = round(time.time() - started, 2)
                    return step

    try:
        state["deadline"] = time.time() + 20
        pipe.write((json.dumps({"v": 1, "type": "hello"}) + "\n").encode("utf-8"))
        hello = read()
        steps["hello"] = {"final": hello}
        call("l-info", "cad_drawing_info", expect_drawing=DRAWING.upper())
        call("l-sel", "cad_selection", {})
        if variant == "review":
            live_review(steps, state, work)
        elif variant == "boq":
            call("l-boq", "export_boq", {"contingency_factor": 1.05, "file_name": "BOQ live"}, privacy="numbers_only")
        else:
            call("l-confirm", "test_confirm")
            call("l-sel-after", "cad_selection", {})
            call("l-units", "propose_units")
            call("l-tagged", "cad_tagged", {"kind": "units"})
        call("l-info-after", "cad_drawing_info")
    except (OSError, EOFError, ValueError) as ex:
        print(f"client: {ex}", file=sys.stderr)
        steps["error"] = {"message": str(ex)}
    finally:
        state["deadline"] = time.time() + 1e9
        pipe.close()
        save()
    return 0


def live_review(steps: dict, state: dict, work: Path) -> None:
    """The live review calls: the real tool functions (they open their own pipe connections while the client's idle one stays
    open); every step is timed and recorded in <work>/live_review.json by the caller."""
    sys.path.insert(0, str(REPO))
    from aitools import bridge, cad_tools

    def step(name, fn, wait=90):
        started = time.time()
        state["deadline"] = started + wait
        record = {"final": None, "elapsed_s": None, "data": None}
        steps[name] = record
        try:
            record["data"] = fn()
        except Exception as ex:  # noqa: BLE001
            record["data"] = {"error": type(ex).__name__, "message": str(ex)}
        record["final"] = True
        record["elapsed_s"] = round(time.time() - started, 2)
        print(f"{name}: {json.dumps(record['data'], ensure_ascii=False)[:300]}")
        return record["data"] or {}

    def user(action):
        return lambda: bridge.request(bridge.pick_session(), "test_review", {"action": action}, "normal")["data"]

    first = step("r-open1", lambda: cad_tools.propose_rooms(wall_layers=["bridge-test"]))
    step("r-still1", lambda: cad_tools.cad_result(first.get("id") or "none"))
    step("r-refused", lambda: cad_tools.propose_rooms(wall_layers=["bridge-test"]))
    step("r-cancel", user("cancel"))
    step("r-cancelled", lambda: cad_tools.cad_result(first.get("id") or "none"))
    second = step("r-open2", lambda: cad_tools.propose_rooms(wall_layers=["bridge-test"]))
    step("r-commit", user("commit"))
    step("r-committed", lambda: cad_tools.cad_result(second.get("id") or "none"))
    step("r-rooms", lambda: cad_tools.cad_tagged("rooms"))


def run_tools(work: Path) -> None:
    """The MCP tool functions as Copilot would call them, on the served bridge (HVACAI_TEST_ANSWER=yes in CAD)."""
    import traceback
    sys.path.insert(0, str(REPO))
    from aitools import cad_tools
    results: dict = {}

    def step(name, call):
        try:
            results[name] = call()
        except Exception as ex:  # noqa: BLE001
            results[name] = {"error": type(ex).__name__, "message": str(ex)}
            if not isinstance(ex, cad_tools.CadToolError):
                traceback.print_exc(file=sys.stderr)

    step("sessions", lambda: cad_tools.cad_sessions())
    step("tagged_before", lambda: cad_tools.cad_tagged("norm_tags"))
    step("needs_map", lambda: cad_tools.propose_norm())
    step("applied", lambda: cad_tools.propose_norm(map_name="bridge-test", layer_map=NORM_MAP, mode="redact"))
    step("tagged_after", lambda: cad_tools.cad_tagged("norm_tags"))
    step("info_after", lambda: cad_tools.cad_drawing_info())
    step("boq", lambda: cad_tools.export_boq(contingency_factor=1.1, mode="redact"))
    step("unknown_session", lambda: cad_tools.cad_drawing_info(session=1))
    # step 6 on the same selection: the BRIDGE-TEST room outline is on BRIDGE-TEST, not HVAC-ROOM, so propose_loads finds no
    # room (as HVACLOAD); propose_units reads its HVACAI_ROOM + HVACAI_LOAD and places a cassette; propose_rooms without
    # wall layers lists the layers; with BRIDGE-TEST it finds the 5 x 4 m room and replaces the tagged outline.
    step("loads_none", lambda: cad_tools.propose_loads())
    step("units", lambda: cad_tools.propose_units(max_kw=3.6, mode="numbers_only"))
    step("rooms_need", lambda: cad_tools.propose_rooms())
    step("rooms", lambda: cad_tools.propose_rooms(wall_layers=["bridge-test"], review=False))
    step("rooms_tagged", lambda: cad_tools.cad_tagged("rooms"))
    # (The review path has its own run, 5: a Commit replaces the outline the room was found from, so it cannot follow here.)
    (work / "tools_results.json").write_text(json.dumps(results, ensure_ascii=False, indent=1), encoding="utf-8")


def check_tools(c: Checker, work: Path) -> None:
    path = work / "tools_results.json"
    if not c.ok("tools: results written", path.is_file(), path):
        return
    r = json.loads(path.read_text(encoding="utf-8"))
    sessions = r.get("sessions") or {}
    c.eq("tools: cad_sessions finds the served CAD", 1, sessions.get("count"))
    c.eq("tools: session drawing", DRAWING, ((sessions.get("sessions") or [{}])[0]).get("drawing"))
    c.eq("tools: no size tags before", 0, (r.get("tagged_before") or {}).get("count"))
    need = r.get("needs_map") or {}
    c.eq("tools: propose_norm without a map -> needs_map", "needs_map", need.get("status"))
    layers = {row.get("layer") for row in need.get("proposal") or []}
    c.ok("tools: the proposal lists the labelled WS layer", "M-P-WS" in layers, sorted(layers))
    c.eq("tools: the snapshot holds the 6 selected objects", 6, (need.get("selection") or {}).get("count"))
    applied = r.get("applied") or {}
    c.eq("tools: propose_norm with the map ran apply_norm", ("done", "yes"), (applied.get("status"), applied.get("answer")))
    c.eq("tools: map saved in the test folder (redact: name only)", "bridge-test.json", applied.get("map_saved"))
    c.ok("tools: map file", (work / "mep_maps" / "bridge-test.json").is_file(), work / "mep_maps")
    written = applied.get("written") or {}
    c.eq("tools: WS pipe tagged, CHWS pipe moved to its EIA_1 layer", (1, 1), (written.get("tagged"), written.get("moved")))
    c.eq("tools: nothing missing", 0, written.get("missing"))
    c.eq("tools: CHWS target layer", ["EIA_1 CHWS DN50"], (applied.get("planned") or {}).get("target_layers"))
    c.eq("tools: undo", "U once", applied.get("undo"))
    after = r.get("tagged_after") or {}
    c.eq("tools: one HVACAI_PIPE tag after", 1, after.get("count"))
    item = (after.get("items") or [{}])[0]
    c.eq("tools: the tag is on the WS pipe", "M-P-WS", item.get("layer"))
    info_layers = {l.get("name"): l.get("objects") for l in (r.get("info_after") or {}).get("layers") or []}
    c.eq("tools: the CHWS line left its layer", 0, info_layers.get("M-HVAC-CHWS"))
    c.ok("tools: EIA_1 CHWS DN50 has the moved line", (info_layers.get("EIA_1 CHWS DN50") or 0) >= 1, info_layers.get("EIA_1 CHWS DN50"))
    boq = r.get("boq") or {}
    c.eq("tools: export_boq saved", "saved", boq.get("answer"))
    c.ok("tools: export_boq redact: no folder", "path" not in boq, sorted(boq))
    rows = boq.get("rows_by_group") or {}
    c.eq("tools: BOQ steel (moved CHWS) and other pipe (tagged WS) rows", (1, 1), (rows.get("steel"), rows.get("other_pipes")))
    c.eq("tools: BOQ tagged curves", 1, boq.get("tagged_curves"))
    book = work / "boq_serve.xml"
    text = book.read_text(encoding="utf-8") if book.is_file() else ""
    c.ok("tools: workbook has the WS prefixed PPR row", "WS - " in text and "PPR" in text, book)
    unknown = r.get("unknown_session") or {}
    c.eq("tools: an unknown session is refused", "CadToolError", unknown.get("error"))
    entries = {e.get("id"): e for e in log_entries(work / "home") if e.get("tool") == "apply_norm" and e.get("answer") == "yes"}
    c.eq("tools: apply_norm logged with the Yes", 1, len(entries))
    py_log = work / "aiwork" / "bridge.jsonl"
    tools_logged = {json.loads(l).get("tool") for l in py_log.read_text(encoding="utf-8").splitlines()} if py_log.is_file() else set()
    c.ok("tools: the Python side logged its requests", {"cad_selection", "apply_norm", "export_boq"} <= tools_logged, tools_logged)
    real_maps = Path(os.environ.get("LOCALAPPDATA", "")) / "HvacAiCad" / "mep_maps" / "bridge-test.json"
    c.ok("tools: nothing saved in the user's mep_maps", not real_maps.exists(), real_maps)
    # step 6
    none = r.get("loads_none") or {}
    c.eq("tools: propose_loads without HVAC-ROOM outlines -> nothing_to_do (nothing sent)", "nothing_to_do", none.get("status"))
    c.ok("tools: propose_loads names the placeholder table", none.get("table_is_placeholder") is True, sorted(none))
    units = r.get("units") or {}
    c.eq("tools: propose_units -> yes", ("done", "yes"), (units.get("status"), units.get("answer")))
    c.eq("tools: propose_units max_kw 3.6 -> index 32", 32, (units.get("settings") or {}).get("max_index"))
    c.eq("tools: one cassette inserted", 1, (units.get("written") or {}).get("inserted"))
    c.ok("tools: numbers_only drops the room name", "name" not in ((units.get("items") or [{}])[0]), units.get("items"))
    need = r.get("rooms_need") or {}
    c.eq("tools: propose_rooms without wall layers -> needs_wall_layers", "needs_wall_layers", need.get("status"))
    listed = {row.get("layer") for row in need.get("layers") or []}
    c.ok("tools: the layers of the selection are listed", {"BRIDGE-TEST", "M-P-WS", "BRIDGE-NOTE"} <= listed, sorted(listed))
    rooms = r.get("rooms") or {}
    c.eq("tools: propose_rooms(BRIDGE-TEST) -> yes", ("done", "yes"), (rooms.get("status"), rooms.get("answer")))
    c.eq("tools: the exact layer name is used", ["BRIDGE-TEST"], rooms.get("wall_layers"))
    c.eq("tools: one 20 m2 room found", (1, 0, 20.0), ((rooms.get("found") or {}).get("rooms"), (rooms.get("found") or {}).get("shafts"),
                                                      (rooms.get("found") or {}).get("total_area_m2")))
    c.eq("tools: written, the earlier tagged outline in the area replaced", (1, 1),
         ((rooms.get("written") or {}).get("rooms"), (rooms.get("written") or {}).get("replaced_earlier")))
    tagged = r.get("rooms_tagged") or {}
    room_items = [i for i in tagged.get("items") or [] if i.get("layer") == "HVAC-ROOM"]
    c.eq("tools: the new outline is on HVAC-ROOM", 1, len(room_items))
    snap = work / "home" / "work" / "bridge" / str(rooms.get("snapshot_id") or "x")
    c.ok("tools: arch_rooms ran on the snapshot in the MCP server (rooms.json, defaults.json)",
         (snap / "rooms.json").is_file() and (snap / "defaults.json").is_file(), snap)


def check_pipe(c: Checker, work: Path) -> None:
    session_path = work / "pipe_session.json"
    if not c.ok("pipe: the client found the session file", session_path.exists(), session_path):
        return
    session = json.loads(session_path.read_text(encoding="utf-8"))
    pid = session.get("pid")
    c.eq("pipe: session cad", CAD, session.get("cad"))
    c.eq("pipe: session pipe name", rf"\\.\pipe\HvacAiCad-{pid}", session.get("pipe"))
    c.ok("pipe: session started", (session.get("started") or "").endswith("Z"), session.get("started"))
    replies = read_jsonl(work / "pipe_replies.jsonl")
    if not c.ok("pipe: replies received", len(replies) > 0, work / "pipe_replies.jsonl"):
        return
    check_hello(c, "pipe:", replies[0], pid)
    groups = by_id(replies)
    c.eq("pipe: p-info result", "result", final(groups.get("p-info", [])).get("type"))
    c.eq("pipe: p-info drawing", DRAWING, data(groups.get("p-info", [])).get("drawing"))
    sel = data(groups.get("p-sel", []))
    c.eq("pipe: p-sel count (pickfirst of the _Serve command)", 6, sel.get("count"))
    c.eq("pipe: p-sel source", "pickfirst", sel.get("source"))
    confirm = groups.get("p-confirm", [])
    c.eq("pipe: p-confirm replies", ["ack", "progress", "result"], [r.get("type") for r in confirm])
    c.eq("pipe: p-confirm answer (HVACAI_TEST_ANSWER=yes)", "yes", data(confirm).get("answer"))
    tagged = data(groups.get("p-tagged", []))
    c.eq("pipe: p-tagged count", 1, tagged.get("count"))
    c.ok("pipe: p-tagged numbers_only has no room name", "name" not in (((tagged.get("items") or [{}])[0]).get("room") or {}), tagged)
    rd = data(groups.get("p-result", []))
    c.eq("pipe: p-result done", ("done", "p-info"), (rd.get("state"), (rd.get("final") or {}).get("id")))
    broken = groups.get("", [])
    c.ok("pipe: broken line answered with bad_request", any(r.get("code") == "bad_request" for r in broken), broken)
    c.ok("pipe: session file removed after Stop", not (work / "home" / "bridge" / "sessions" / f"{pid}.json").exists(), pid)
    entries = {e.get("id"): e for e in log_entries(work / "home")}
    c.eq("pipe: log p-confirm answer", "yes", (entries.get("p-confirm") or {}).get("answer"))
    c.eq("pipe: log session", pid, (entries.get("p-confirm") or {}).get("session"))


def check_live(c: Checker, work: Path, variant: str) -> None:
    """The live runs (run-zw-tests.ps1 -Suite bridge): the CAD sat idle after "HVACAIBRIDGE Start", so these requests went
    through the Idle / timer dispatcher, and the command tools through the queued "_.HVACAIRUN "."""
    label = f"live-{variant}:"
    path = work / f"live_{variant}.json"
    if not c.ok(f"{label} results written", path.is_file(), path):
        return
    r = json.loads(path.read_text(encoding="utf-8"))
    c.ok(f"{label} every reply came in time", "timeout" not in r and "error" not in r, r.get("timeout") or r.get("error"))
    check_hello(c, label, (r.get("hello") or {}).get("final") or {})
    info = r.get("l-info") or {}
    c.eq(f"{label} l-info (a read tool, Idle / timer dispatcher, LockDocument) is a result", "result", (info.get("final") or {}).get("type"))
    c.eq(f"{label} l-info drawing", DRAWING, ((info.get("final") or {}).get("data") or {}).get("drawing"))
    c.ok(f"{label} l-info answered within 5 s", (info.get("elapsed_s") or 99) < 5, info.get("elapsed_s"))
    sel = ((r.get("l-sel") or {}).get("final") or {}).get("data") or {}
    c.eq(f"{label} l-sel count (pickfirst set while the CAD sat idle)", 1 if variant == "boq" else 2, sel.get("count"))
    c.ok(f"{label} l-sel source", sel.get("source") in ("pickfirst", "implied_cache"), sel.get("source"))
    after = (r.get("l-info-after") or {}).get("final") or {}
    c.eq(f"{label} the bridge still answers at the end", "result", after.get("type"))
    if variant == "review":
        check_live_review(c, label, r)
        return
    if variant == "boq":
        boq = r.get("l-boq") or {}
        c.eq(f"{label} l-boq replies (HVACAIRUN started, Save dialog of test mode)", ["ack", "progress:waiting_save_dialog", "result"], boq.get("types"))
        d = (boq.get("final") or {}).get("data") or {}
        c.eq(f"{label} l-boq answer", "saved", d.get("answer"))
        c.eq(f"{label} l-boq one steel row", 1, (d.get("rows_by_group") or {}).get("steel"))
        c.eq(f"{label} l-boq contingency factor", 1.05, d.get("contingency_factor"))
        c.ok(f"{label} l-boq started within 5 s (the HVACAIRUN limit)", (boq.get("elapsed_s") or 99) < 5, boq.get("elapsed_s"))
        book = work / f"boq_live_{variant}.xml"
        text = book.read_text(encoding="utf-8") if book.is_file() else ""
        c.ok(f"{label} l-boq workbook has the 1.05 factor and the DN100 steel row", "1.05" in text and "DN100" in text, book)
        return
    confirm = r.get("l-confirm") or {}
    c.eq(f"{label} l-confirm replies (HVACAIRUN started by SendStringToExecute)", ["ack", "progress:waiting_yes_no", "result"], confirm.get("types"))
    c.eq(f"{label} l-confirm answer (HVACAI_TEST_ANSWER=yes)", {"answer": "yes", "selected": 2}, ((confirm.get("final") or {}).get("data")))
    c.ok(f"{label} l-confirm started within 5 s (the HVACAIRUN limit)", (confirm.get("elapsed_s") or 99) < 5, confirm.get("elapsed_s"))
    c.eq(f"{label} the pickfirst set survives a command tool", 2, (((r.get("l-sel-after") or {}).get("final") or {}).get("data") or {}).get("count"))
    units = r.get("l-units") or {}
    c.eq(f"{label} l-units replies", ["ack", "progress:waiting_yes_no", "result"], units.get("types"))
    ud = (units.get("final") or {}).get("data") or {}
    c.eq(f"{label} l-units answer", "yes", ud.get("answer"))
    item = (ud.get("items") or [{}])[0]
    c.eq(f"{label} l-units: 3 kW -> one 3.6 kW cassette", ("R1", 1, "FCU-CAS-3.6 kW", 32), (item.get("room"), item.get("units"), item.get("model"), item.get("index")))
    c.eq(f"{label} l-units inserted from the template", 1, (ud.get("written") or {}).get("inserted"))
    tagged = ((r.get("l-tagged") or {}).get("final") or {}).get("data") or {}
    c.eq(f"{label} the cassette is in the drawing (HVACAI_PLACED)", 1, tagged.get("count"))


def check_live_review(c: Checker, label: str, r: dict) -> None:
    """Phase C2 on a live bridge: propose_rooms -> review_open through the Idle dispatcher and HVACAIRUN with the real window
    host, the user's Cancel / Commit through test_review (also HVACAIRUN), cad_result for each end."""
    def d(name):
        return (r.get(name) or {}).get("data") or {}
    opened = d("r-open1")
    c.eq(f"{label} propose_rooms answers review_open", ("review_open", "review_open", 1), (opened.get("status"), opened.get("answer"), opened.get("drafts")))
    c.ok(f"{label} the real window host is reported (palette or form)", opened.get("window") in ("palette", "form"), opened.get("window"))
    c.eq(f"{label} cad_result: review_open while the window is open", "review_open", d("r-still1").get("state"))
    c.eq(f"{label} a second review is refused while one is open", "CadToolError", d("r-refused").get("error"))
    c.eq(f"{label} test_review cancel ran in HVACAIRUN", "cancel", d("r-cancel").get("action"))
    c.eq(f"{label} cancelled, one draft erased", ("cancelled", 1), (d("r-cancelled").get("state"), d("r-cancelled").get("drafts_erased")))
    c.eq(f"{label} a new review opens after Cancel", "review_open", d("r-open2").get("status"))
    c.eq(f"{label} test_review commit ran in HVACAIRUN", "commit", d("r-commit").get("action"))
    done = d("r-committed")
    c.eq(f"{label} committed, one room written, the original outline replaced", ("committed", 1, 1),
         (done.get("state"), (done.get("written") or {}).get("rooms"), (done.get("written") or {}).get("replaced_earlier")))
    rooms = [i for i in d("r-rooms").get("items") or [] if i.get("layer") == "HVAC-ROOM"]
    c.eq(f"{label} one outline on HVAC-ROOM after Commit", 1, len(rooms))
    c.ok(f"{label} every step came back in time", all((r.get(k) or {}).get("final") for k in ("r-open1", "r-still1", "r-refused", "r-cancel",
         "r-cancelled", "r-open2", "r-commit", "r-committed", "r-rooms")), [k for k, v in r.items() if isinstance(v, dict) and not v.get("final")])


def main() -> int:
    sys.stdout.reconfigure(encoding="utf-8")
    parser = argparse.ArgumentParser()
    parser.add_argument("mode", choices=["client", "live", "check"])
    parser.add_argument("work", type=Path)
    parser.add_argument("--timeout", type=float, default=120)
    parser.add_argument("--no-pipe", action="store_true")
    parser.add_argument("--home", type=Path, default=None)
    parser.add_argument("--tools", action="store_true")
    parser.add_argument("--review", action="store_true", help="client: the room review run; check: also check its results")
    parser.add_argument("--loadunits", action="store_true", help="client: the loads and units review run (phase D2); check: also check its results")
    parser.add_argument("--cad", choices=["AutoCAD", "ZWCAD"], default="AutoCAD")
    parser.add_argument("--variant", choices=["units", "boq", "review"], default="units")
    parser.add_argument("--live", default="", help="check: the live runs to check, e.g. units,boq (run-zw-tests.ps1 -Suite bridge)")
    args = parser.parse_args()
    global CAD
    CAD = args.cad
    if args.mode == "client":
        return run_client(args.work, args.timeout, args.home, args.tools, args.review, args.loadunits)
    if args.mode == "live":
        return run_live(args.work, args.timeout, args.home, args.variant)
    c = Checker()
    pid = check_replay_empty(c, args.work)
    check_replay_selected(c, args.work)
    check_proposals(c, args.work)
    check_sized(c, args.work)
    check_log(c, args.work, pid)
    if not args.no_pipe:
        check_pipe(c, args.work)
        check_tools(c, args.work)
        for variant in [v for v in args.live.split(",") if v]:
            check_live(c, args.work, variant)
        if args.review:
            check_review(c, args.work)
        if args.loadunits:
            check_loadunits(c, args.work)
    print(f"SUMMARY passed={c.passed} failed={c.failed}")
    return 0 if c.failed == 0 else 1


if __name__ == "__main__":
    sys.exit(main())
