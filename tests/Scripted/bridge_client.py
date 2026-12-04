"""Client of the scripted AI-bridge scenarios whose tool has a Python step in the MCP server (bridge_rooms: arch_rooms,
bridge_loads: heat_load; docs/PHASE2_PLAN.md step 6) or whose request ends late (the review scenarios: bridge_rooms_review*,
bridge_loadunits*, whose review_open is followed by cad_result).

    venv\\Scripts\\python.exe -I tests\\Scripted\\bridge_client.py <name>.calls.json <responses.jsonl> <timeout s>

The scenario script selects the objects (pickfirst) and runs "HVACAIBRIDGE _Serve"; the runner starts this client
beside the CAD run. It waits for the bridge session (HVACAI_BRIDGE_HOME, set by the runner, as for the add-in), holds
one idle pipe connection so _Serve keeps serving while Python works between the tool's own connections, and calls the
REAL MCP tool functions of aitools/cad_tools.py listed in the calls file ([{"id", "tool", "args"}]; only the tools in
TOOLS). A string argument "@<id>.<key>" is the value of that key in the data returned by the call with that id (the review
id of an earlier propose_rooms, for cad_result); "until": [states] repeats the call every 0.3 s until its "state" is one of
them (the end of a review that the add-in's test answer commits or cancels a moment after the request answered review_open). The
tool "test_review" is the add-in's test tool sent as it is (bridge.request: Commit / Cancel pressed as the user would, plan P1's
bridge_review_edit / bridge_rooms_review_ai, whose review stays open for review_read / review_edit first). Each result is written as a protocol-like result line {"type": "result", "id", "ok": true, "data"} (an error as
{"type": "error", "id", "code", "message"}) to the responses file, which HVACTESTDUMP copies next to the dump for the
reply_checks of compare.py. The file is written BEFORE the idle connection is closed, so it exists when _Serve ends.
AITOOLS_CONFIG (set by the runner) keeps the Python work folder in the run's work folder.
"""
from __future__ import annotations

import json
import sys
import time
import traceback
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(REPO))

TOOLS = {"propose_rooms", "propose_loads", "propose_units", "propose_routes", "propose_load_units", "cad_selection",
         "cad_tagged", "cad_drawing_info", "cad_result", "review_read", "review_edit", "test_review"}


def resolve(value, data_by_id: dict):
    """"@id.key" -> data_by_id[id][key]; anything else is returned as it is."""
    if isinstance(value, str) and value.startswith("@") and "." in value:
        call_id, key = value[1:].split(".", 1)
        return (data_by_id.get(call_id) or {}).get(key)
    if isinstance(value, dict):
        return {k: resolve(v, data_by_id) for k, v in value.items()}
    if isinstance(value, list):
        return [resolve(v, data_by_id) for v in value]
    return value


def main(argv: list[str]) -> int:
    calls_path, out_path, timeout = Path(argv[0]), Path(argv[1]), float(argv[2])
    from aitools import bridge, cad_tools
    calls = json.loads(calls_path.read_text(encoding="utf-8"))
    deadline = time.monotonic() + timeout
    sessions: list = []
    while time.monotonic() < deadline and not sessions:
        try:
            sessions = bridge.list_sessions()
        except Exception:   # noqa: BLE001  (a session file being written)
            sessions = []
        if not sessions:
            time.sleep(0.3)
    lines = []
    data_by_id: dict = {}
    keep = None
    try:
        if not sessions:
            lines.append({"v": 1, "type": "error", "id": "session", "code": "no_session",
                          "message": f"no bridge session within {timeout:.0f} s"})
            return 1
        while keep is None and time.monotonic() < deadline:
            try:
                keep = open(sessions[0]["pipe"], "r+b", buffering=0)
            except OSError:
                time.sleep(0.2)
        for call in calls:
            tool = call["tool"]
            if tool not in TOOLS:
                lines.append({"v": 1, "type": "error", "id": call["id"], "code": "bad_tool", "message": tool})
                continue
            try:
                args = resolve(call.get("args") or {}, data_by_id)
                if tool == "test_review":
                    data = bridge.request(bridge.pick_session(), tool, args, "normal")["data"]
                else:
                    data = getattr(cad_tools, tool)(**args)
                until = call.get("until")
                while until and data.get("state") not in until and time.monotonic() < deadline:
                    time.sleep(0.3)
                    data = getattr(cad_tools, tool)(**args)
                data_by_id[call["id"]] = data
                lines.append({"v": 1, "type": "result", "id": call["id"], "ok": True, "data": data})
            except Exception as exc:   # noqa: BLE001  (reported as a reply; compare.py fails on it)
                lines.append({"v": 1, "type": "error", "id": call["id"], "code": type(exc).__name__,
                              "message": str(exc), "trace": traceback.format_exc(limit=4)})
        return 0
    finally:
        out_path.write_text("".join(json.dumps(line, ensure_ascii=False) + "\n" for line in lines), encoding="utf-8")
        if keep is not None:
            keep.close()


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
