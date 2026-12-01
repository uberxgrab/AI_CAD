r"""End-to-end test of the AI bridge MVP on COPIES of real drawings, driven like Copilot drives it
(tests/BridgeCoreTests/Acad/run-e2e-real.ps1; docs/PHASE2_PLAN.md step 5, docs/MANUAL_TESTS.md).

    python bridge_e2e_real.py prepare <work>
        Reads <work>/duct_copy.dxf (DXFOUT of the duct drawing copy), runs mep_normalize.py on it with the proposed map and
        chooses ONE exhaust-air network for propose_ductline: its bbox (a LISP filter in the script selects the curves of
        that layer lying inside it) and the fan end to pick (the free end of its largest piece). Writes <work>/plan.json.
    python bridge_e2e_real.py drive <run> <work>
        Starts mcp_server.py over stdio with the mcp package's client (exactly what VS Code / Copilot starts) and calls the
        MCP tools of the manual test list while accoreconsole serves the bridge inside "HVACAIBRIDGE _Serve" (one _Serve per
        selection; see the phases in run-e2e-real.ps1). Runs: norm_yes, norm_no, boq_cancel, duct. Writes
        <work>/<run>.checks.jsonl (one PASS/FAIL per line) and <work>/<run>.results.json (every tool result).
    python bridge_e2e_real.py check <work>
        The request logs of both sides, then every run's checks; prints PASS/FAIL lines and "SUMMARY passed=<n> failed=<m>".

The script phases and this driver meet through the test-mode log: each "HVACAIBRIDGE _Serve" ends once a client was
served and no connection is open, and logs "bridge serve: ..."; the driver keeps one idle pipe connection open during a
phase and closes it to end the phase. Not a unittest module (not collected by the Python suite).
"""
from __future__ import annotations

import argparse
import asyncio
import json
import math
import os
import subprocess
import sys
import tempfile
import time
from pathlib import Path

REPO = Path(__file__).resolve().parents[3]
NORM_MAP_NAME = "e2e-wastewater"
DUCT_MAP_NAME = "e2e-ventilation"
DUCT_LAYER = "M-HVAC-DUCT-EA"
WELD = 100.0
# rooms_chain (step 6) on the copy of CAD\P-KT_dieu chinh_2.11.dwg: the floor 9 furnished plan (view V39 of
# drawing_overview) and its wall layers. No HVACROOMS wall-layer choice of the user is recorded for this drawing, so these
# are this test's choice: the layers layer_profile suggests as walls (aH-Wall, Cot, VACH KINH, A-Tuong) plus the two line
# layers the walls are drawn on there (Net cat, A-Netthay; docs/SESSION_HANDOFF.md 7.2). Room finding on P-KT is known
# to be rough; the test needs rooms and a shaft, not a correct room list.
ARCH_BOX = [1422307.0, -659343.0, 1453716.0, -647358.0]
ARCH_WALLS = ["aH-Wall", "Cot", "VACH KINH", "A-Tuong", "Net cat", "A-Netthay"]


# ---- checks -------------------------------------------------------------------------------------------------------

class Checks:
    def __init__(self, path: Path) -> None:
        self.path = path
        self.rows: list[dict] = []

    def ok(self, step: str, name: str, condition: bool, detail: object = "") -> bool:
        row = {"step": step, "name": name, "pass": bool(condition)}
        if not condition:
            row["detail"] = str(detail)[:600]
        self.rows.append(row)
        print(("PASS " if condition else "FAIL ") + f"[{step}] {name}" + ("" if condition else f": {row['detail']}"), flush=True)
        return bool(condition)

    def eq(self, step: str, name: str, expected: object, actual: object) -> bool:
        return self.ok(step, name, expected == actual, f"expected {expected!r}, got {actual!r}")

    def save(self) -> None:
        with open(self.path, "w", encoding="utf-8") as out:
            for row in self.rows:
                out.write(json.dumps(row, ensure_ascii=False) + "\n")


# ---- prepare: one EA network of the duct drawing --------------------------------------------------------------------

def _seg_dist(p, a, b) -> float:
    ax, ay, bx, by, px, py = a[0], a[1], b[0], b[1], p[0], p[1]
    dx, dy = bx - ax, by - ay
    t = 0.0 if dx == 0 and dy == 0 else max(0.0, min(1.0, ((px - ax) * dx + (py - ay) * dy) / (dx * dx + dy * dy)))
    return math.hypot(px - (ax + t * dx), py - (ay + t * dy))


def _near_path(p, path, tol) -> bool:
    if len(path) == 1:
        return math.dist(p, path[0]) <= tol
    return any(_seg_dist(p, path[i], path[i + 1]) <= tol for i in range(len(path) - 1))


def _size_value(group: dict) -> float:
    size = group.get("size")
    if isinstance(size, dict):      # {"kind", "system", "size": 150.0} round, or with a width and height
        size = [v for k, v in size.items() if k in ("size", "w", "h", "width", "height", "a", "b")]
    if isinstance(size, (int, float)):
        return float(size)
    if isinstance(size, (list, tuple)):
        return max((float(v) for v in size if isinstance(v, (int, float))), default=0.0)
    return 0.0


def prepare(work: Path, arch_only: bool = False) -> int:
    """arch_only (run-e2e-real.ps1 passes it when only rooms_chain runs): just the architecture plan, no wastewater or
    ventilation drawing is analysed (those runs need the tender drawings; rooms_chain needs only the architecture copy)."""
    sys.path.insert(0, str(REPO))
    if arch_only:
        return prepare_arch(work)
    import ezdxf
    import mep_normalize as mn
    counts = {"norm_model_space": len(ezdxf.readfile(work / "norm_copy.dxf").modelspace())}
    (work / "counts.json").write_text(json.dumps(counts), encoding="utf-8")
    folder = work / "prep"
    folder.mkdir(parents=True, exist_ok=True)
    request = {"version": 1, "dxf": str(work / "duct_copy.dxf"), "out": "norm.json",
               "map": {"name": DUCT_MAP_NAME, "layers": {DUCT_LAYER: "EA", "M-HVAC-DUCT-SA": "SA"}}}
    (folder / "request.json").write_text(json.dumps(request), encoding="utf-8")
    result = mn.run_request(folder / "request.json")
    if result.get("status") != "ok":
        print("prepare: mep_normalize failed: " + str(result.get("message")), file=sys.stderr)
        return 2
    pieces = []
    for ent in result.get("entities") or []:
        if ent.get("layer") != DUCT_LAYER or ent.get("in_block"):
            continue
        for g in ent.get("groups") or []:
            path = [tuple(p) for p in g.get("path") or []]
            if len(path) >= 2:
                pieces.append({"path": path, "size": _size_value(g), "handle": ent.get("handle")})
    n = len(pieces)
    parent = list(range(n))

    def find(i):
        while parent[i] != i:
            parent[i] = parent[parent[i]]
            i = parent[i]
        return i

    for i in range(n):
        for end in (pieces[i]["path"][0], pieces[i]["path"][-1]):
            for j in range(n):
                if i != j and _near_path(end, pieces[j]["path"], WELD):
                    parent[find(i)] = find(j)
    comps: dict[int, list[int]] = {}
    for i in range(n):
        comps.setdefault(find(i), []).append(i)

    def bbox(idx):
        xs = [p[0] for i in idx for p in pieces[i]["path"]]
        ys = [p[1] for i in idx for p in pieces[i]["path"]]
        return [min(xs) - 200, min(ys) - 200, max(xs) + 200, max(ys) + 200]

    candidates = []
    for root, idx in comps.items():
        if not 4 <= len(idx) <= 40:
            continue
        box = bbox(idx)
        others = [i for i in range(n) if find(i) != root]
        if any(all(box[0] <= p[0] <= box[2] and box[1] <= p[1] <= box[3] for p in pieces[i]["path"]) for i in others):
            continue      # the bbox filter would also select a curve of another network
        sized = sum(1 for i in idx if pieces[i]["size"] > 0)
        candidates.append((sized, len(idx), root, idx, box))
    if not candidates:
        print("prepare: no separate EA network of 4-40 pieces found", file=sys.stderr)
        return 2
    candidates.sort(key=lambda c: (-c[0], -c[1]))
    _, count, _, idx, box = candidates[0]
    # The fan end: a free end (no other piece of the network within the weld tolerance) of its largest piece.
    free = []
    for i in idx:
        for end in (pieces[i]["path"][0], pieces[i]["path"][-1]):
            if not any(j != i and _near_path(end, pieces[j]["path"], WELD) for j in idx):
                free.append((pieces[i]["size"], end))
    free.sort(key=lambda f: -f[0])
    plan = {"layer": DUCT_LAYER, "bbox": [round(v, 1) for v in box], "pieces": count,
            "curves": len({pieces[i]["handle"] for i in idx}), "root": [round(free[0][1][0], 2), round(free[0][1][1], 2)],
            "root_size": free[0][0], "networks": len(comps), "candidates": len(candidates)}
    (work / "plan.json").write_text(json.dumps(plan, indent=1), encoding="utf-8")
    print("prepare: " + json.dumps(plan))
    return prepare_arch(work)


def prepare_arch(work: Path) -> int:
    """arch_plan.json: the floor 9 plan of the architecture copy (bbox for the crossing in CAD, the wall layers), with
    what arch_rooms finds there on the DXF copy (for the log only: the bridge works on its own snapshot)."""
    import arch_rooms
    import arch_extract as ax
    dxf = work / "arch_copy.dxf"
    if not dxf.is_file():
        print("prepare: no arch_copy.dxf", file=sys.stderr)
        return 2
    x1, y1, x2, y2 = ARCH_BOX
    req = dict(arch_rooms.REQUEST_DEFAULTS)
    req.update({"wall_layers": ARCH_WALLS, "region": [[x1, y1], [x2, y1], [x2, y2], [x1, y2]]})
    result = arch_rooms.extract(ax.load_drawing(dxf), req)
    stats = result.get("stats") or {}
    plan = {"bbox": ARCH_BOX, "walls": ARCH_WALLS, "dxf_rooms": stats.get("rooms"), "dxf_shafts": stats.get("shafts")}
    (work / "arch_plan.json").write_text(json.dumps(plan, indent=1), encoding="utf-8")
    print("prepare: " + json.dumps(plan))
    if not stats.get("rooms") or not stats.get("shafts"):
        print("prepare: the architecture plan gives no rooms or no shaft", file=sys.stderr)
        return 2
    return 0


# ---- drive -----------------------------------------------------------------------------------------------------------

class Run:
    """The bridge side of one accoreconsole run: its session, the phase keep-alive connection, the config file."""

    def __init__(self, work: Path) -> None:
        self.work = work
        self.home = work / "home"
        self.log = work / "testmode.log"
        self.config = work / "aitools_config.json"
        self.base_config = json.loads(self.config.read_text(encoding="utf-8-sig"))
        self.keep = None
        self.phase = 0
        self.serves_at_start = self.serves()
        self.session: dict = {}

    def serves(self) -> int:
        try:
            return self.log.read_text(encoding="utf-8", errors="replace").count("bridge serve:")
        except OSError:
            return 0

    async def wait_session(self, timeout: float = 240) -> dict:
        folder = self.home / "bridge" / "sessions"
        deadline = time.time() + timeout
        while time.time() < deadline:
            for f in sorted(folder.glob("*.json")) if folder.exists() else []:
                try:
                    data = json.loads(f.read_text(encoding="utf-8"))
                except (OSError, ValueError):
                    continue
                if data.get("cad") == "AutoCAD":
                    self.session = data
                    return data
            await asyncio.sleep(0.3)
        raise RuntimeError("no AutoCAD session file appeared in " + str(folder))

    async def open_phase(self) -> None:
        """Hold one idle connection so "_Serve" keeps serving between the MCP server's own (one per call) connections."""
        deadline = time.time() + 60
        while time.time() < deadline:
            try:
                self.keep = open(self.session["pipe"], "r+b", buffering=0)
                return
            except OSError:
                await asyncio.sleep(0.2)
        raise RuntimeError("could not open " + self.session["pipe"])

    async def end_phase(self, timeout: float = 120) -> None:
        if self.keep is not None:
            self.keep.close()
            self.keep = None
        self.phase += 1
        deadline = time.time() + timeout
        while self.serves() - self.serves_at_start < self.phase:
            if time.time() > deadline:
                raise RuntimeError(f"_Serve phase {self.phase} did not end")
            await asyncio.sleep(0.2)

    def set_timeouts(self, queue: float | None = None, user: float | None = None) -> None:
        cfg = dict(self.base_config)
        if queue is not None:
            cfg["bridge_queue_timeout_s"] = queue
        if user is not None:
            cfg["bridge_user_timeout_s"] = user
        self.config.write_text(json.dumps(cfg), encoding="utf-8")


def _server_params(work: Path):
    from mcp.client.stdio import StdioServerParameters, get_default_environment
    env = get_default_environment()
    env.update({"AITOOLS_CONFIG": str(work / "aitools_config.json"), "HVACAI_BRIDGE_HOME": str(work / "home"),
                "TEMP": os.environ.get("TEMP", tempfile.gettempdir()), "TMP": os.environ.get("TMP", tempfile.gettempdir())})
    return StdioServerParameters(command=sys.executable, args=[str(REPO / "mcp_server.py")], cwd=str(REPO), env=env)


class Tools:
    """MCP tool calls; every result is kept for <run>.results.json."""

    def __init__(self, client, results: dict) -> None:
        self.client = client
        self.results = results
        self.progress: dict[str, list] = {}

    async def __call__(self, label: str, tool: str, args: dict | None = None) -> tuple[bool, dict, str]:
        seen: list = []

        async def on_progress(progress, total, message):
            seen.append(message)

        t0 = time.monotonic()
        r = await self.client.call_tool(tool, args or {}, progress_callback=on_progress)
        text = r.content[0].text if r.content and getattr(r.content[0], "text", None) is not None else ""
        data = r.structured_content if isinstance(r.structured_content, dict) else {}
        self.results[label] = {"tool": tool, "args": args, "is_error": bool(r.is_error), "data": data,
                               "text": text if r.is_error else None, "progress": seen,
                               "seconds": round(time.monotonic() - t0, 1)}
        self.progress[label] = seen
        print(f"[{label}] {tool} -> {'ERROR ' + text[:200] if r.is_error else json.dumps(data, ensure_ascii=False)[:300]}",
              flush=True)
        return bool(r.is_error), data, text


def _layer_counts(info: dict) -> dict:
    return {l.get("name"): l.get("objects") for l in info.get("layers") or []}


def _fake_exe() -> Path | None:
    built = [p for p in (Path(tempfile.gettempdir()) / "BridgeCoreTests" / "bin").rglob("BridgeCoreTests.exe")]
    return max(built, key=lambda p: p.stat().st_mtime) if built else None


NOTHING = "Chưa có đối tượng nào được chọn"


async def run_norm_yes(run: Run, call: Tools, c: Checks) -> None:
    s = "1 sessions"
    sess = await run.wait_session()
    await run.open_phase()
    err, d, t = await call("sessions", "cad_sessions")
    c.ok(s, "cad_sessions returns", not err, t)
    c.eq(s, "cad_sessions count", 1, d.get("count"))
    c.eq(s, "session drawing", "norm_work.dwg", ((d.get("sessions") or [{}])[0]).get("drawing"))
    c.eq(s, "session pid", sess.get("pid"), ((d.get("sessions") or [{}])[0]).get("session"))

    s = "2 two sessions"
    exe = _fake_exe()
    if c.ok(s, "BridgeCoreTests.exe built (run tests\\run-core-tests.ps1)", exe is not None, "not found"):
        fake = subprocess.Popen([str(exe), "--fake-server", "--session-dir", str(run.home / "bridge" / "sessions"),
                                 "--seconds", "120"], stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                                stderr=subprocess.DEVNULL, text=True)
        try:
            ready = fake.stdout.readline()
            c.ok(s, "second (fake) CAD bridge listening", ready.startswith("READY"), ready)
            err, d, t = await call("sessions_two", "cad_sessions")
            c.eq(s, "cad_sessions count with two CADs", 2, d.get("count"))
            c.ok(s, "note asks which session", "hỏi người dùng" in (d.get("note") or ""), d.get("note"))
            err, d, t = await call("info_no_session", "cad_drawing_info")
            c.ok(s, "a tool without session is refused", err, d)
            c.ok(s, "the refusal lists both sessions", str(sess.get("pid")) in t and str(fake.pid) in t, t)
            err, d, t = await call("info_session", "cad_drawing_info", {"session": sess.get("pid")})
            c.ok(s, "with session=<pid> it runs", not err and d.get("drawing") == "norm_work.dwg", t or d.get("drawing"))
        finally:
            try:
                fake.stdin.write("quit\n")
                fake.stdin.flush()
                fake.wait(15)
            except (OSError, subprocess.TimeoutExpired):
                fake.kill()          # only the fake server this driver started

    s = "3 nothing selected"
    err, d, t = await call("boq_empty", "export_boq", {"contingency_factor": 1.05})
    c.ok(s, "export_boq with an empty selection is refused", err, d)
    c.ok(s, "the refusal is the Vietnamese instruction to select first", NOTHING in t and "AutoCAD" in t, t)
    err, d, t = await call("sel_empty", "cad_selection")
    c.ok(s, "cad_selection with an empty selection is refused", err and NOTHING in t, t)
    await run.end_phase()

    s = "4 selection"
    await run.open_phase()
    prep = json.loads((run.work / "counts.json").read_text(encoding="utf-8"))
    err, d, t = await call("selection", "cad_selection")
    c.ok(s, "cad_selection returns", not err, t)
    c.eq(s, "selection count = model space objects of the drawing", prep["norm_model_space"], d.get("count"))
    c.ok(s, "selection lists the pipe layer 0-M-WD-DARK", "0-M-WD-DARK" in (d.get("by_layer") or {}), sorted(d.get("by_layer") or {}))
    c.ok(s, "selection bbox", isinstance(d.get("bbox"), dict), d.get("bbox"))
    err, before, t = await call("info_before", "cad_drawing_info")

    s = "5 propose_norm without a map"
    err, d, t = await call("needs_map", "propose_norm")
    c.ok(s, "propose_norm returns", not err, t)
    c.eq(s, "status needs_map", "needs_map", d.get("status"))
    layers = {r.get("layer"): r.get("proposed_system") for r in d.get("proposal") or []}
    c.eq(s, "proposal: the three wastewater layers -> WW", {"0-M-WD-DARK": "WW", "0-M-WD-BLACK": "WW", "0-M-WW-BLACK": "WW"},
         {k: v for k, v in layers.items() if k in ("0-M-WD-DARK", "0-M-WD-BLACK", "0-M-WW-BLACK")})
    c.ok(s, "stats and boq_preview present", (d.get("stats") or {}).get("curves", 0) > 0 and d.get("boq_rows_total", 0) > 0, d.get("stats"))
    c.ok(s, "nothing was sent to CAD for writing (no answer)", "answer" not in d, d.get("answer"))
    err, info_mid, t = await call("info_after_needs_map", "cad_drawing_info")
    c.eq(s, "drawing unchanged by needs_map", _layer_counts(before), _layer_counts(info_mid))

    s = "6 save the map (mep_map)"
    err, d, t = await call("mep_map_proposal", "mep_map", {"drawing": "norm_copy.dxf"})
    c.ok(s, "mep_map on the DXF copy returns a proposal", not err and bool(d.get("proposal")), t)
    layer_map = {r["layer"]: r["proposed_system"] for r in d.get("proposal") or [] if r.get("proposed_system")}
    err, d, t = await call("mep_map_save", "mep_map", {"drawing": "norm_copy.dxf", "layer_map": layer_map,
                                                      "map_name": NORM_MAP_NAME})
    c.ok(s, "mep_map with layer_map + map_name saves the map", not err and d.get("map_name") == NORM_MAP_NAME, t or d.get("map_name"))
    c.ok(s, "map file in the test maps folder", (run.work / "mep_maps" / f"{NORM_MAP_NAME}.json").is_file(), run.work / "mep_maps")

    s = "7 propose_norm, answer yes"
    err, d, t = await call("norm_yes", "propose_norm", {"map_name": NORM_MAP_NAME})
    c.ok(s, "propose_norm returns", not err, t)
    c.eq(s, "status done, answer yes", ("done", "yes"), (d.get("status"), d.get("answer")))
    w = d.get("written") or {}
    c.ok(s, "pipes written (tagged / moved / split)", (w.get("tagged") or 0) + (w.get("moved") or 0) > 0, w)
    c.eq(s, "no missing handles", 0, w.get("missing"))
    c.eq(s, "no failed splits", 0, w.get("split_failed"))
    c.eq(s, "undo hint", "U once", d.get("undo"))
    c.ok(s, "progress reached the Yes/No stage", any("Yes / No" in (m or "") for m in call.progress.get("norm_yes", [])),
         call.progress.get("norm_yes"))
    err, tags, t = await call("tags_after_yes", "cad_tagged", {"kind": "norm_tags"})
    c.ok(s, "size tags now in the drawing", (tags.get("total") or tags.get("count") or 0) > 0, tags.get("count"))
    err, after, t = await call("info_after_yes", "cad_drawing_info")
    c.ok(s, "drawing changed", _layer_counts(before) != _layer_counts(after) or
         (after.get("hvacai") or {}).get("HVACAI_PIPE", 0) > 0, after.get("hvacai"))

    s = "8 export_boq saved"
    err, d, t = await call("boq_saved", "export_boq", {"contingency_factor": 1.05, "file_name": "e2e_norm_boq"})
    c.ok(s, "export_boq returns", not err, t)
    c.eq(s, "answer saved", "saved", d.get("answer"))
    c.eq(s, "contingency factor", 1.05, d.get("contingency_factor"))
    rows = d.get("rows_by_group") or {}
    c.ok(s, "pipe rows (uPVC / other pipes) after norm", (rows.get("other_pipes") or 0) + (rows.get("upvc") or 0) > 0, rows)
    c.ok(s, "tagged curves counted", (d.get("tagged_curves") or 0) > 0, d.get("tagged_curves"))
    c.ok(s, "progress reached the Save dialog stage", any("Save dialog" in (m or "") for m in call.progress.get("boq_saved", [])),
         call.progress.get("boq_saved"))
    path = Path(d.get("path") or "")
    c.ok(s, "privacy normal: full path given, file exists", path.is_file(), path)
    text = path.read_text(encoding="utf-8") if path.is_file() else ""
    c.ok(s, "workbook is SpreadsheetML with the 1.05 factor", "urn:schemas-microsoft-com:office:spreadsheet" in text and "1.05" in text,
         len(text))
    c.ok(s, "workbook has the 'WW - ' prefixed pipe rows", "WW - " in text, "no 'WW - ' row")
    c.ok(s, "workbook has the 'Ống cấp thoát nước và ống khác' group", "Ống cấp thoát nước và ống khác" in text, "group missing")
    run.results_extra["boq_rows"] = rows
    await run.end_phase()

    s = "9 busy"
    # The script now runs U, then a 12 s LISP loop (CAD busy with something else, no _Serve): a request waits in the
    # queue, CAD's hub refuses it after queue_timeout_s.
    run.set_timeouts(queue=3)
    err, d, t = await call("busy", "cad_drawing_info")
    run.set_timeouts()
    c.ok(s, "cad_drawing_info while CAD is busy is refused", err, d)
    c.ok(s, "refusal says busy with the Vietnamese hint", "busy:" in t and "CAD đang bận" in t, t)
    c.ok(s, "refused after about queue_timeout_s", call.results["busy"]["seconds"] < 10, call.results["busy"]["seconds"])

    s = "10 undo"
    await run.open_phase()
    err, tags, t = await call("tags_after_undo", "cad_tagged", {"kind": "norm_tags"})
    c.eq(s, "U once: no size tag left", 0, tags.get("total", tags.get("count")))
    err, undone, t = await call("info_after_undo", "cad_drawing_info")
    c.eq(s, "U once: every layer count back to before", _layer_counts(before), _layer_counts(undone))
    await run.end_phase()


async def run_norm_no(run: Run, call: Tools, c: Checks) -> None:
    s = "11 propose_norm, answer no"
    await run.wait_session()
    await run.open_phase()
    err, before, t = await call("info_before", "cad_drawing_info")
    err, d, t = await call("norm_no", "propose_norm", {"map_name": NORM_MAP_NAME, "privacy_mode": "redact"})
    c.ok(s, "propose_norm with the saved map returns", not err, t)
    c.eq(s, "answer no", ("done", "no"), (d.get("status"), d.get("answer")))
    c.ok(s, "answer_meaning tells the AI not to call again", "Đừng tự gọi lại" in (d.get("answer_meaning") or ""), d.get("answer_meaning"))
    c.ok(s, "planned counts still reported", bool(d.get("planned")), d.get("planned"))
    c.ok(s, "nothing written", not d.get("written"), d.get("written"))
    err, after, t = await call("info_after", "cad_drawing_info")
    c.eq(s, "drawing unchanged (every layer count)", _layer_counts(before), _layer_counts(after))
    c.eq(s, "no HVACAI tags", before.get("hvacai"), after.get("hvacai"))
    err, tags, t = await call("tags", "cad_tagged", {"kind": "norm_tags"})
    c.eq(s, "no size tags", 0, tags.get("total", tags.get("count")))
    await run.end_phase()


async def run_boq_cancel(run: Run, call: Tools, c: Checks) -> None:
    s = "12 export_boq cancelled"
    await run.wait_session()
    await run.open_phase()
    before = set((run.work).glob("*.xml"))
    err, d, t = await call("boq_cancel", "export_boq", {"contingency_factor": 1.05, "privacy_mode": "redact"})
    c.ok(s, "export_boq returns", not err, t)
    c.eq(s, "answer cancelled (a result, not an error)", "cancelled", d.get("answer"))
    c.ok(s, "answer_meaning tells the AI not to call again", "Đừng tự gọi lại" in (d.get("answer_meaning") or ""), d.get("answer_meaning"))
    c.eq(s, "no file written", before, set((run.work).glob("*.xml")))
    await run.end_phase()


async def run_duct(run: Run, call: Tools, c: Checks) -> None:
    plan = json.loads((run.work / "plan.json").read_text(encoding="utf-8"))
    s = "13 propose_norm on the duct drawing (sizes for HVACDUCTLINE)"
    await run.wait_session()
    await run.open_phase()
    err, d, t = await call("norm", "propose_norm", {"map_name": DUCT_MAP_NAME,
                                                   "layer_map": {DUCT_LAYER: "EA", "M-HVAC-DUCT-SA": "SA"}})
    c.ok(s, "propose_norm with layer_map + map_name returns", not err, t)
    c.eq(s, "answer yes", ("done", "yes"), (d.get("status"), d.get("answer")))
    c.ok(s, "map saved", (run.work / "mep_maps" / f"{DUCT_MAP_NAME}.json").is_file(), d.get("map_saved"))
    c.ok(s, "duct lines tagged", ((d.get("written") or {}).get("tagged") or 0) > 0, d.get("written"))
    await run.end_phase()

    s = "14 propose_ductline (slow pick -> pending -> cad_result)"
    await run.open_phase()
    err, sel, t = await call("selection", "cad_selection")
    c.ok(s, "one EA network selected", not err and set((sel.get("by_layer") or {})) == {DUCT_LAYER}, sel.get("by_layer"))
    c.ok(s, "selection holds at least the network's curves", (sel.get("count") or 0) >= plan["curves"], (sel.get("count"), plan))
    # The script answers "Pick the start of the network" with a LISP loop of 20 s that then returns the fan end: a user
    # who takes long to pick. With user_timeout_s 3 the tool returns pending, as it would for a slow user in Copilot.
    run.set_timeouts(queue=3, user=3)
    err, d, t = await call("ductline", "propose_ductline", {"default_size": "300x300"})
    run.set_timeouts()
    c.ok(s, "propose_ductline returns", not err, t)
    c.eq(s, "status pending while the user has not picked", "pending", d.get("status"))
    c.ok(s, "pending message names cad_result", "cad_result" in (d.get("message") or ""), d.get("message"))
    c.ok(s, "progress reached waiting for the pick", any("fan / AHU" in (m or "") for m in call.progress.get("ductline", [])),
         call.progress.get("ductline"))
    rid = d.get("id")
    err, r1, t = await call("result_running", "cad_result", {"id": rid})
    c.ok(s, "cad_result while CAD waits: still pending (state running)", not err and r1.get("status") == "pending"
         and r1.get("state") == "running", r1 or t)
    final = {}
    for i in range(60):
        await asyncio.sleep(2)
        err, final, t = await call(f"result_{i}", "cad_result", {"id": rid})
        if err or final.get("status") == "done":
            break
    c.ok(s, "cad_result returns the final result", not err and final.get("status") == "done", final or t)
    c.eq(s, "answer yes", "yes", final.get("answer"))
    c.eq(s, "root = the picked fan end", plan["root"], final.get("root"))
    planned, written = final.get("planned") or {}, final.get("written") or {}
    c.ok(s, "runs drawn", (written.get("runs") or 0) >= 1 and written.get("runs") == planned.get("runs"), (planned, written))
    c.ok(s, "duct blocks drawn", (written.get("ducts") or 0) >= 1, written)
    c.ok(s, "tagged lines used for sizes", (final.get("tagged_lines") or 0) > 0, final.get("tagged_lines"))
    c.eq(s, "single lines kept (erase_lines default off)", 0, written.get("lines_erased"))
    run.results_extra["ductline"] = {"planned": planned, "written": written, "failed_runs": final.get("failed_runs"),
                                     "lines": final.get("lines")}
    err, info, t = await call("info_after", "cad_drawing_info")
    exhaust = [(l.get("name"), l.get("objects")) for l in info.get("layers") or [] if "EXHAUST" in (l.get("name") or "").upper()]
    c.ok(s, "duct blocks on the exhaust-air layer of the template", any(n > 0 for _, n in exhaust), exhaust)
    if (written.get("fittings") or 0) + (written.get("taps") or 0) > 0:
        c.ok(s, "fittings tagged HVACAI_FITTING in the drawing", (info.get("hvacai") or {}).get("HVACAI_FITTING", 0) > 0, info.get("hvacai"))
    await run.end_phase()

    s = "15 export_boq with the drawn ducts"
    await run.open_phase()
    err, d, t = await call("boq", "export_boq", {"contingency_factor": 1.1, "privacy_mode": "redact"})
    c.ok(s, "export_boq returns", not err, t)
    c.eq(s, "answer saved", "saved", d.get("answer"))
    c.ok(s, "redact: no folder in the result", "path" not in d, sorted(d))
    rows = d.get("rows_by_group") or {}
    c.ok(s, "duct size rows from the drawn blocks", (rows.get("duct_sizes") or 0) > 0, rows)
    run.results_extra["boq_rows"] = rows
    await run.end_phase()


async def run_rooms_chain(run: Run, call: Tools, c: Checks) -> None:
    arch = json.loads((run.work / "arch_plan.json").read_text(encoding="utf-8"))
    s = "16 propose_rooms (crossing around the floor 9 plan)"
    await run.wait_session()
    await run.open_phase()
    err, sel, t = await call("arch_selection", "cad_selection")
    c.ok(s, "the plan is selected", not err and (sel.get("count") or 0) > 100, sel.get("count") if not err else t)
    err, need, t = await call("rooms_need", "propose_rooms")
    c.ok(s, "propose_rooms without wall_layers returns", not err, t)
    c.eq(s, "status needs_wall_layers", "needs_wall_layers", need.get("status"))
    listed = {row.get("layer") for row in need.get("layers") or []}
    c.ok(s, "the selection's layers include every chosen wall layer", set(ARCH_WALLS) <= listed, sorted(listed)[:40])
    c.ok(s, "suggested walls (the HVACROOMS dialog's rule) include A-Tuong and Cot",
         {"A-Tuong", "Cot"} <= set(need.get("suggested_walls") or []), need.get("suggested_walls"))
    c.ok(s, "nothing sent to CAD for writing", "answer" not in need, need.get("answer"))
    # Phase C2 of docs/SIZING_REVIEW_PLAN.md: propose_rooms opens the review window (the default); the test answer (yes) commits
    # the drafts with no edit a moment after the request answered review_open, and cad_result reads the end.
    err, rooms, t = await call("rooms_yes", "propose_rooms", {"wall_layers": ARCH_WALLS})
    c.ok(s, "propose_rooms with wall_layers returns", not err, t)
    c.eq(s, "status review_open, answer review_open (the request is finished, the review is not)", ("review_open", "review_open"),
         (rooms.get("status"), rooms.get("answer")))
    c.eq(s, "review_id is the request id", rooms.get("id"), rooms.get("review_id"))
    found = rooms.get("found") or {}
    c.ok(s, "rooms and a shaft found", (found.get("rooms") or 0) >= 1 and (found.get("shafts") or 0) >= 1, found.get("stats"))
    c.eq(s, "every room and shaft is a draft", (found.get("rooms") or 0) + (found.get("shafts") or 0), rooms.get("drafts"))
    c.ok(s, "nothing is written as a room before Commit", "written" not in rooms, sorted(rooms))
    c.ok(s, "progress reached the review stage", any("review window" in (m or "") for m in call.progress.get("rooms_yes", [])),
         call.progress.get("rooms_yes"))
    end = {}
    for attempt in range(60):
        err, end, t = await call("rooms_end", "cad_result", {"id": rooms.get("review_id")})
        if err or end.get("state") != "review_open":
            break
        await asyncio.sleep(0.5)
    c.ok(s, "cad_result returns", not err, t)
    c.eq(s, "the review ended as committed", ("committed", "committed"), (end.get("state"), end.get("status")))
    written = end.get("written") or {}
    c.eq(s, "every room and shaft written", (found.get("rooms") or 0) + (found.get("shafts") or 0), written.get("rooms"))
    c.eq(s, "undo hint", "U once", end.get("undo"))
    c.eq(s, "no draft left over", 0, end.get("left_as_drafts"))
    err, tagged, t = await call("rooms_tagged", "cad_tagged", {"kind": "rooms"})
    c.eq(s, "cad_tagged rooms = the written outlines", written.get("rooms"), tagged.get("total", tagged.get("count")))
    run.results_extra["rooms"] = {"found": found, "written": written}
    await run.end_phase()

    s = "17 propose_loads, propose_units (the room outlines selected)"
    await run.open_phase()
    err, loads, t = await call("loads", "propose_loads")
    c.ok(s, "propose_loads returns", not err, t)
    c.eq(s, "status done, answer yes", ("done", "yes"), (loads.get("status"), loads.get("answer")))
    c.eq(s, "every room outline tagged", written.get("rooms"), (loads.get("written") or {}).get("rooms_tagged"))
    c.ok(s, "a cooling load", (loads.get("total_kw") or 0) > 0, loads.get("total_kw"))
    c.ok(s, "the W/m2 table is called a placeholder", loads.get("table_is_placeholder") is True
         and "PLACEHOLDER" in (loads.get("table_note") or ""), loads.get("table_note"))
    csv = Path(loads.get("csv_path") or "")
    c.ok(s, "CSV next to the drawing copy, as HVACLOAD", csv.name == "arch_work_HVACLOAD.csv" and csv.is_file(), csv)
    err, units, t = await call("units", "propose_units")
    c.ok(s, "propose_units returns", not err, t)
    c.eq(s, "status done, answer yes", ("done", "yes"), (units.get("status"), units.get("answer")))
    inserted = (units.get("written") or {}).get("inserted") or 0
    c.ok(s, "cassettes inserted, one row per cooled room", inserted >= 1 and inserted == units.get("units"),
         (inserted, units.get("units"), units.get("rooms")))
    run.results_extra["loads"] = {"total_kw": loads.get("total_kw"), "rooms": loads.get("rooms")}
    run.results_extra["units"] = {"rooms": units.get("rooms"), "units": units.get("units"), "items": units.get("items")}
    await run.end_phase()

    s = "18 propose_routes (the placed units selected, target shaft)"
    await run.open_phase()
    err, routes, t = await call("routes", "propose_routes", {"target": "shaft"})
    c.ok(s, "propose_routes returns", not err, t)
    c.eq(s, "status done, answer yes", ("done", "yes"), (routes.get("status"), routes.get("answer")))
    c.eq(s, "every placed unit routed", inserted, routes.get("units"))
    c.eq(s, "target from the nearest shaft", "shaft", routes.get("target_from"))
    drafted = (routes.get("written") or {}).get("polylines") or 0
    c.ok(s, "draft polylines written", drafted >= 2, routes.get("drafts"))
    c.ok(s, "the port assumption is stated", "GIẢ ĐỊNH" in (routes.get("ports_assumption") or ""), routes.get("ports_assumption"))
    c.ok(s, "next steps name the cleaners", any("HVACREFRIG" in n for n in routes.get("next_steps") or []), routes.get("next_steps"))
    err, drafts, t = await call("drafts", "cad_tagged", {"kind": "drafts"})
    c.eq(s, "cad_tagged drafts = the written polylines", drafted, drafts.get("total", drafts.get("count")))
    run.results_extra["routes"] = {"drafts": routes.get("drafts"), "written": routes.get("written")}
    await run.end_phase()

    s = "19 U once undoes the routes only"
    await run.open_phase()
    err, drafts, t = await call("drafts_after_undo", "cad_tagged", {"kind": "drafts"})
    c.eq(s, "no draft left", 0, drafts.get("total", drafts.get("count")))
    err, placed, t = await call("units_after_undo", "cad_tagged", {"kind": "units"})
    c.eq(s, "the units of the step before are still there", inserted, placed.get("total", placed.get("count")))
    err, loaded, t = await call("loads_after_undo", "cad_tagged", {"kind": "loads"})
    c.eq(s, "the loads of the step before are still there", written.get("rooms"), loaded.get("total", loaded.get("count")))
    await run.end_phase()


RUNS = {"norm_yes": run_norm_yes, "norm_no": run_norm_no, "boq_cancel": run_boq_cancel, "duct": run_duct,
        "rooms_chain": run_rooms_chain}


async def drive_async(name: str, work: Path) -> int:
    from mcp import Client
    run = Run(work)
    run.results_extra = {}
    checks = Checks(work / f"{name}.checks.jsonl")
    results: dict = {}
    try:
        async with Client(_server_params(work)) as client:
            tools = await client.list_tools()
            names = {t.name for t in (tools.tools if hasattr(tools, "tools") else tools)}
            checks.ok("0 server", "the stdio MCP server lists the 22 tools", len(names) == 22 and "propose_norm" in names
                      and "propose_routes" in names and "propose_load_units" in names, sorted(names))
            await RUNS[name](run, Tools(client, results), checks)
    except Exception as exc:  # noqa: BLE001
        import traceback
        traceback.print_exc()
        checks.ok("driver", "the run finished without an exception", False, f"{type(exc).__name__}: {exc}")
        if run.keep is not None:
            run.keep.close()
    finally:
        run.set_timeouts()
        checks.save()
        (work / f"{name}.results.json").write_text(json.dumps({"results": results, "extra": run.results_extra},
                                                              ensure_ascii=False, indent=1), encoding="utf-8")
    return 0 if all(r["pass"] for r in checks.rows) else 1


# ---- check -----------------------------------------------------------------------------------------------------------

def check(work: Path) -> int:
    passed = failed = 0
    for name in RUNS:
        path = work / f"{name}.checks.jsonl"
        if not path.is_file():
            print(f"FAIL [{name}] no checks written (run did not start)")
            failed += 1
            continue
        for line in path.read_text(encoding="utf-8").splitlines():
            row = json.loads(line)
            ok = row["pass"]
            passed += ok
            failed += not ok
            print(("PASS " if ok else "FAIL ") + f"[{name} / {row['step']}] {row['name']}" + ("" if ok else f": {row.get('detail')}"))

    def log(name: str, ok: bool, detail: object = "") -> None:
        nonlocal passed, failed
        passed += ok
        failed += not ok
        print(("PASS " if ok else "FAIL ") + f"[log] {name}" + ("" if ok else f": {detail}"))

    entries = []
    for p in sorted((work / "home" / "bridge" / "log").glob("*.jsonl")):
        entries += [json.loads(l) for l in p.read_text(encoding="utf-8").splitlines() if l.strip()]
    seen = {(e.get("tool"), e.get("status"), e.get("answer")) for e in entries}
    for tool, status, answer in [("apply_norm", None, "yes"), ("apply_norm", None, "no"), ("propose_ductline", None, "yes"),
                                 ("export_boq", None, "saved"), ("export_boq", None, "cancelled"),
                                 ("export_boq", "nothing_selected", None), ("cad_drawing_info", "busy", None),
                                 ("apply_rooms", None, "review_open"), ("apply_rooms", None, "committed"), ("apply_loads", None, "yes"), ("propose_units", None, "yes"),
                                 ("propose_routes", None, "yes")]:
        ok = any(t == tool and (status is None or s == status) and (answer is None or a == answer) for t, s, a in seen)
        log(f"CAD log has {tool} {status or ''}{answer or ''}".replace("  ", " "), ok, sorted(map(str, seen))[:40])
    yes = [e for e in entries if e.get("tool") == "apply_norm" and e.get("answer") == "yes"]
    log("CAD log apply_norm entry has map name, counts, duration and no geometry",
        bool(yes) and (yes[0].get("args") or {}).get("map_name") == NORM_MAP_NAME and (yes[0].get("counts") or {}).get("tagged", 0) > 0
        and isinstance(yes[0].get("duration_ms"), int) and "path" not in json.dumps(yes[0].get("args")), yes[:1])
    log("CAD log entries carry the session pid", all(isinstance(e.get("session"), int) for e in entries), entries[:1])
    py = work / "aiwork" / "bridge.jsonl"
    pyrows = [json.loads(l) for l in py.read_text(encoding="utf-8").splitlines()] if py.is_file() else []
    log("Python bridge.jsonl logged the pending propose_ductline",
        any(r.get("tool") == "propose_ductline" and r.get("status") == "pending" for r in pyrows), len(pyrows))
    log("Python bridge.jsonl logged nothing_selected and busy",
        {"nothing_selected", "busy"} <= {r.get("status") for r in pyrows}, {r.get("status") for r in pyrows})
    sessions = list((work / "home" / "bridge" / "sessions").glob("*.json"))
    log("no session file left behind", not sessions, [s.name for s in sessions])
    print(f"SUMMARY passed={passed} failed={failed}")
    return 0 if failed == 0 else 1


def main() -> int:
    sys.stdout.reconfigure(encoding="utf-8")
    parser = argparse.ArgumentParser()
    parser.add_argument("mode", choices=["prepare", "drive", "check"])
    parser.add_argument("rest", nargs="+")
    parser.add_argument("--arch-only", action="store_true", help="prepare: only the architecture plan (run rooms_chain alone)")
    args = parser.parse_args()
    if args.mode == "prepare":
        return prepare(Path(args.rest[0]), args.arch_only)
    if args.mode == "drive":
        sys.path.insert(0, str(REPO))
        return asyncio.run(drive_async(args.rest[0], Path(args.rest[1])))
    return check(Path(args.rest[0]))


if __name__ == "__main__":
    sys.exit(main())
