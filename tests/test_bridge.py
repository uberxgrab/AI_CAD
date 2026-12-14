"""Tests of the Python side of the AI bridge (aitools/bridge.py, aitools/cad_tools.py; docs/PHASE2_PLAN.md step 4).

A fake CAD (a pywin32 named-pipe server in a thread, speaking protocol v1) stands in for the add-in: session choice
(0 / 1 / 2 sessions, dead pid), nothing_selected as a ToolError that asks the user to select, export_boq cancelled,
pending then cad_result while the "Save dialog" is still open, privacy filtering, the propose_norm flow (snapshot ->
mep_normalize here -> needs_map or apply_norm) and the MCP tools in process. When tests/BridgeCoreTests has been built
(run-core-tests.ps1 does it), the real C# hub (--fake-server) is used too: protocol round trip, pending, busy.

Everything stays in .tmp_test_runs: HVACAI_BRIDGE_HOME and AITOOLS_CONFIG point there.
"""
from __future__ import annotations

import asyncio
import json
import os
import re
import subprocess
import sys
import tempfile
import threading
import time
import unittest
import uuid
from pathlib import Path

REPO = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(REPO))

from aitools import bridge, cad_tools  # noqa: E402

_BUILT = [p for p in (Path(tempfile.gettempdir()) / "BridgeCoreTests" / "bin" / sub / "BridgeCoreTests.exe"
                      for sub in (Path("Debug") / "net48", Path("x64") / "Debug" / "net48")) if p.is_file()]
FAKE_EXE = max(_BUILT, key=lambda p: p.stat().st_mtime) if _BUILT else Path("BridgeCoreTests.exe-not-built")


class FakeCad:
    """A CAD add-in stand-in on its own pipe. handlers: tool -> fn(args) returning (stages, final) where final is
    {"data": {...}} or {"error": (code, message)}; delay: tool -> seconds before the final reply."""

    def __init__(self, cad="FakeCAD", drawing="fake.dwg", protocols=(1,)):
        self.pipe = r"\\.\pipe\HvacAiTest-" + uuid.uuid4().hex[:12]
        self.cad = cad
        self.drawing = drawing
        self.protocols = list(protocols)
        self.handlers = {}
        self.delay = {}
        self.requests = []
        self.finals = {}
        self.running = set()
        self.reviews = {}            # request id -> (state, data): a review that a request left open (phase C2)
        self._stop = False
        self._thread = None

    # ---- server
    def start(self):
        self._thread = threading.Thread(target=self._accept, daemon=True)
        self._thread.start()
        deadline = time.time() + 5
        while time.time() < deadline:      # wait until the pipe exists
            try:
                import win32pipe
                win32pipe.WaitNamedPipe(self.pipe, 100)
                return self
            except Exception:  # noqa: BLE001
                time.sleep(0.02)
        return self

    def stop(self):
        self._stop = True
        try:                                # unblock ConnectNamedPipe
            import win32file
            h = win32file.CreateFile(self.pipe, win32file.GENERIC_READ | win32file.GENERIC_WRITE, 0, None,
                                     win32file.OPEN_EXISTING, 0, None)
            h.Close()
        except Exception:  # noqa: BLE001
            pass
        if self._thread:
            self._thread.join(5)

    def _accept(self):
        import pywintypes
        import win32pipe
        while not self._stop:
            h = win32pipe.CreateNamedPipe(self.pipe, win32pipe.PIPE_ACCESS_DUPLEX,
                                          win32pipe.PIPE_TYPE_BYTE | win32pipe.PIPE_READMODE_BYTE | win32pipe.PIPE_WAIT,
                                          win32pipe.PIPE_UNLIMITED_INSTANCES, 65536, 65536, 0, None)
            try:
                win32pipe.ConnectNamedPipe(h, None)
            except pywintypes.error as exc:
                if exc.winerror != 535:      # ERROR_PIPE_CONNECTED
                    h.Close()
                    continue
            if self._stop:
                h.Close()
                break
            threading.Thread(target=self._serve, args=(h,), daemon=True).start()

    def _serve(self, h):
        import pywintypes
        import win32file
        import win32pipe
        buf = b""
        try:
            while True:
                try:
                    _, data = win32file.ReadFile(h, 65536)
                except pywintypes.error:
                    break
                buf += data
                while b"\n" in buf:
                    line, buf = buf.split(b"\n", 1)
                    if line.strip():
                        self._handle(h, json.loads(line.decode("utf-8")))
        finally:
            try:
                win32pipe.DisconnectNamedPipe(h)
            except pywintypes.error:
                pass
            h.Close()

    def _send(self, h, obj):
        import pywintypes
        import win32file
        try:
            win32file.WriteFile(h, (json.dumps(obj, ensure_ascii=False) + "\n").encode("utf-8"))
        except pywintypes.error:
            pass                              # the client went away (pending)

    def _handle(self, h, msg):
        if msg.get("type") == "hello":
            self._send(h, {"v": 1, "type": "hello", "cad": self.cad, "cad_version": "0.0", "pid": os.getpid(),
                           "addin_version": "test", "protocols": self.protocols, "tools": sorted(self.handlers),
                           "drawing": self.drawing})
            return
        rid, tool, args = msg["id"], msg["tool"], msg.get("args")
        self.requests.append((tool, args, msg))
        if tool == "cad_result":
            other = (args or {}).get("id")
            self._send(h, {"v": 1, "type": "ack", "id": rid, "position": 0})
            if other in self.reviews:
                state, review = self.reviews[other]
                data = {"id": other, "state": state, "final": self.finals[other], "review": review}
            elif other in self.finals:
                data = {"id": other, "state": "done", "final": self.finals[other]}
            elif other in self.running:
                data = {"id": other, "state": "running", "tool": "?"}
            else:
                data = {"id": other, "state": "unknown"}
            self._send(h, {"v": 1, "type": "result", "id": rid, "ok": True, "data": data})
            return
        handler = self.handlers.get(tool)
        if handler is None:
            self._send(h, {"v": 1, "type": "error", "id": rid, "code": "unknown_tool", "message": "Unknown tool " + tool})
            return
        self._send(h, {"v": 1, "type": "ack", "id": rid, "position": 1})
        self.running.add(rid)
        stages, final = handler(args or {})
        for stage in stages:
            self._send(h, {"v": 1, "type": "progress", "id": rid, "stage": stage})
        time.sleep(self.delay.get(tool, 0))
        if "error" in final:
            code, message = final["error"]
            line = {"v": 1, "type": "error", "id": rid, "code": code, "message": message}
        else:
            line = {"v": 1, "type": "result", "id": rid, "ok": True, "data": final["data"]}
        self.finals[rid] = line
        self.running.discard(rid)
        if final.get("review_open"):
            self.reviews[rid] = ("review_open", {})
        self._send(h, line)

    def end_review(self, rid, state, data=None):
        """The user pressed Commit / Cancel in CAD (or the drafts vanished): cad_result now says so."""
        self.reviews[rid] = (state, data or {})

    def session_file(self, folder: Path, pid: int | None = None):
        folder.mkdir(parents=True, exist_ok=True)
        pid = pid or os.getpid()
        (folder / f"{pid}.json").write_text(json.dumps({"cad": self.cad, "version": "0.0", "pid": pid, "pipe": self.pipe,
                                                        "started": "2026-11-29T00:00:00Z"}), encoding="utf-8")
        return pid


class Base(unittest.TestCase):
    def setUp(self):
        root = REPO / ".tmp_test_runs"
        root.mkdir(exist_ok=True)
        self.tmp = root / f"bridge_{uuid.uuid4().hex}"
        self.tmp.mkdir()
        self.home = self.tmp / "home"
        cfg = self.tmp / "cfg.json"
        cfg.write_text(json.dumps({"work_dir": str(self.tmp / "work"), "drawing_dirs": [str(self.tmp)],
                                   "bridge_user_timeout_s": 5, "bridge_queue_timeout_s": 5}), encoding="utf-8")
        self._env = {k: os.environ.get(k) for k in ("AITOOLS_CONFIG", "HVACAI_BRIDGE_HOME")}
        os.environ["AITOOLS_CONFIG"] = str(cfg)
        os.environ["HVACAI_BRIDGE_HOME"] = str(self.home)
        self.addCleanup(self._restore)
        self.fakes = []

    def _restore(self):
        for fake in self.fakes:
            fake.stop()
        for key, value in self._env.items():
            if value is None:
                os.environ.pop(key, None)
            else:
                os.environ[key] = value

    @property
    def sessions(self) -> Path:
        return self.home / "bridge" / "sessions"

    def fake(self, pid=None, **kw) -> FakeCad:
        fake = FakeCad(**kw).start()
        self.fakes.append(fake)
        fake.session_file(self.sessions, pid)
        return fake

    def other_pid(self) -> int:
        """The pid of a live helper process (a second session needs a second live pid)."""
        proc = subprocess.Popen([sys.executable, "-c", "import time; time.sleep(60)"])
        self.addCleanup(proc.wait, 10)
        self.addCleanup(proc.kill)
        return proc.pid


def selection(count=3):
    return lambda args: ([], {"data": {"count": count, "source": "pickfirst", "by_type": {"LINE": count},
                                       "by_layer": {"M-P-WS": count}, "bbox": {"min": [0, 0], "max": [1, 1]}}})


def nothing_selected(args):
    return [], {"error": ("nothing_selected", "Nothing is selected in FakeCAD. Ask the user to select ...")}


class SessionTests(Base):
    def test_no_session_asks_to_start_the_bridge(self):
        with self.assertRaises(cad_tools.CadToolError) as cm:
            cad_tools.cad_drawing_info()
        self.assertIn("HVACAIBRIDGE", str(cm.exception))
        self.assertEqual(cad_tools.cad_sessions()["count"], 0)

    def test_dead_pid_and_broken_files_are_ignored(self):
        self.sessions.mkdir(parents=True)
        proc = subprocess.Popen([sys.executable, "-c", "pass"])
        proc.wait()
        (self.sessions / f"{proc.pid}.json").write_text(json.dumps({"pid": proc.pid, "pipe": r"\\.\pipe\nobody"}),
                                                        encoding="utf-8")
        (self.sessions / "999.json").write_text("{broken", encoding="utf-8")
        self.assertEqual(bridge.read_session_files(), [])
        fake = self.fake()
        fake.handlers["cad_drawing_info"] = lambda a: ([], {"data": {"drawing": "fake.dwg"}})
        out = cad_tools.cad_drawing_info()
        self.assertEqual(out["session"], os.getpid())
        self.assertEqual(out["drawing"], "fake.dwg")
        self.assertEqual(out["status"], "done")

    def test_two_sessions_ask_the_user_never_pick(self):
        a = self.fake(cad="AutoCAD", drawing="A.dwg")
        b = self.fake(pid=self.other_pid(), cad="ZWCAD", drawing="B.dwg")
        for f in (a, b):
            f.handlers["cad_drawing_info"] = lambda args, f=f: ([], {"data": {"drawing": f.drawing}})
        listed = cad_tools.cad_sessions()
        self.assertEqual(listed["count"], 2)
        self.assertEqual(sorted(s["drawing"] for s in listed["sessions"]), ["A.dwg", "B.dwg"])
        with self.assertRaises(cad_tools.CadToolError) as cm:
            cad_tools.cad_drawing_info()
        text = str(cm.exception)
        self.assertIn("HỎI người dùng", text)
        self.assertIn("A.dwg", text)
        self.assertIn("B.dwg", text)
        self.assertEqual(a.requests + b.requests, [])                  # nothing was sent anywhere
        zw = [s for s in listed["sessions"] if s["cad"] == "ZWCAD"][0]["session"]
        self.assertEqual(cad_tools.cad_drawing_info(session=zw)["drawing"], "B.dwg")
        with self.assertRaises(cad_tools.CadToolError):
            cad_tools.cad_drawing_info(session=1)

    def test_other_protocol_version_says_restart_cad(self):
        fake = self.fake(protocols=(2,))
        fake.handlers["cad_drawing_info"] = lambda a: ([], {"data": {}})
        listed = cad_tools.cad_sessions()
        self.assertEqual(listed["count"], 1)
        with self.assertRaises(cad_tools.CadToolError) as cm:
            cad_tools.cad_drawing_info()
        self.assertIn("khởi động lại CAD", str(cm.exception))


class ToolTests(Base):
    def test_nothing_selected_becomes_an_instruction(self):
        fake = self.fake(cad="AutoCAD")
        for tool in ("cad_selection", "propose_ductline", "export_boq"):
            fake.handlers[tool] = nothing_selected
        for call in (lambda: cad_tools.cad_selection(), lambda: cad_tools.propose_ductline(),
                     lambda: cad_tools.export_boq(), lambda: cad_tools.propose_norm(map_name="x")):
            with self.assertRaises(cad_tools.CadToolError) as cm:
                call()
            self.assertIn("Chưa có đối tượng nào được chọn trong AutoCAD", str(cm.exception))
            self.assertIn("gọi lại tool", str(cm.exception))
        self.assertNotIn("apply_norm", [t for t, _, _ in fake.requests])

    def test_export_boq_saved_and_cancelled_and_privacy_of_the_path(self):
        fake = self.fake()
        answers = iter(["saved", "saved", "cancelled"])

        def boq(args):
            answer = next(answers)
            data = {"answer": answer}
            if answer == "saved":
                data.update({"path": r"C:\Clients\Secret\BOQ.xml", "file": "BOQ.xml",
                             "rows_by_group": {"equipment": 2, "steel": 1}})
            return ["waiting_save_dialog"], {"data": data}
        fake.handlers["export_boq"] = boq
        normal = cad_tools.export_boq(contingency_factor=1.05, file_name=r"D:\x\BOQ tầng 3")
        self.assertEqual(normal["answer"], "saved")
        self.assertEqual(normal["path"], r"C:\Clients\Secret\BOQ.xml")
        _, args, msg = fake.requests[-1]
        self.assertEqual(args, {"contingency_factor": 1.05, "file_name": "BOQ tầng 3"})   # a name, never a folder
        self.assertEqual(msg["privacy"], "normal")
        red = cad_tools.export_boq(mode="redact")
        self.assertNotIn("path", red)
        self.assertEqual(red["file"], "BOQ.xml")
        self.assertEqual(fake.requests[-1][2]["privacy"], "redact")
        cancelled = cad_tools.export_boq()
        self.assertEqual(cancelled["answer"], "cancelled")
        self.assertIn("Cancel", cancelled["answer_meaning"])
        self.assertEqual(cancelled["status"], "done")

    def test_pending_while_the_save_dialog_is_open_then_cad_result(self):
        fake = self.fake()
        fake.handlers["export_boq"] = lambda a: (["waiting_save_dialog"],
                                                 {"data": {"answer": "saved", "path": r"C:\a\b.xml", "file": "b.xml"}})
        fake.delay["export_boq"] = 4.0
        seen = []
        started = time.monotonic()
        out = bridge.request(bridge.pick_session(), "export_boq", {}, "redact", queue_timeout_s=0.2, user_timeout_s=0.3,
                             progress=lambda kind, reply: seen.append(kind))
        self.assertLess(time.monotonic() - started, 3.5)
        self.assertEqual(out["status"], "pending")
        self.assertEqual(seen[:2], ["ack", "progress"])
        rid = out["id"]
        still = cad_tools.cad_result(rid)
        self.assertEqual((still["state"], still["status"]), ("running", "pending"))
        time.sleep(4.5 - (time.monotonic() - started))
        done = cad_tools.cad_result(rid, mode="redact")
        self.assertEqual((done["state"], done["status"], done["answer"]), ("done", "done", "saved"))
        self.assertNotIn("path", done)                    # filtered as export_boq (the tool is remembered by id)
        self.assertEqual(cad_tools.cad_result("never-sent")["status"], "unknown")

    def test_a_tool_call_returns_pending_with_the_id_to_ask_later(self):
        fake = self.fake()
        fake.handlers["propose_ductline"] = lambda a: (["waiting_user_pick", "waiting_yes_no"], {"data": {"answer": "yes"}})
        fake.delay["propose_ductline"] = 4.0           # more than queue + user timeouts + the 2 s reply margin
        cfg = json.loads(Path(os.environ["AITOOLS_CONFIG"]).read_text(encoding="utf-8"))
        cfg.update({"bridge_queue_timeout_s": 0.5, "bridge_user_timeout_s": 0.5})
        Path(os.environ["AITOOLS_CONFIG"]).write_text(json.dumps(cfg), encoding="utf-8")
        out = cad_tools.propose_ductline(default_size="400x300")
        self.assertEqual(out["status"], "pending")
        self.assertIn("cad_result", out["message"])

    def test_tagged_privacy(self):
        fake = self.fake()
        item = {"handle": "2A", "type": "LWPOLYLINE", "layer": "HVAC-ROOM", "block": "CONG TY ACME BLOCK",
                "room": {"id": "R1", "kind": "room", "name": "CÔNG TY ACME VIỆT NAM", "area_m2": 20},
                "riser": {"name": "TRỤC KHÁCH HÀNG BÍ MẬT", "floor": "T3", "order": 1},
                "xdata": {"HVACAI_PIPE": ["WS", "CLIENT SECRET PROJECT NAME", 50.0]}}
        fake.handlers["cad_tagged"] = lambda a: ([], {"data": {"kind": a["kind"], "count": 1, "total": 1, "items": [item]}})
        normal = cad_tools.cad_tagged("rooms")["items"][0]
        self.assertEqual(normal["room"]["name"], "CÔNG TY ACME VIỆT NAM")
        red = cad_tools.cad_tagged("rooms", region=[0, 0, 10, 10], limit=5, mode="redact")["items"][0]
        self.assertEqual(fake.requests[-1][1], {"kind": "rooms", "region": [0.0, 0.0, 10.0, 10.0], "limit": 5})
        self.assertEqual(red["room"]["name"], "[text]")
        self.assertEqual(red["room"]["id"], "R1")
        self.assertEqual(red["riser"]["name"], "[text]")
        self.assertEqual(red["riser"]["floor"], "T3")
        self.assertEqual(red["block"], "[text]")
        self.assertEqual(red["xdata"]["HVACAI_PIPE"], ["WS", "[text]", 50.0])
        self.assertNotIn("ACME", json.dumps(red, ensure_ascii=False))

    def test_selection_snapshot_paths_are_names_outside_normal(self):
        fake = self.fake()
        folder = str(self.home / "work" / "bridge" / "abc")
        fake.handlers["cad_selection"] = lambda a: ([], {"data": {"count": 2, "snapshot": {
            "folder": folder, "dxf": folder + r"\selection.dxf", "handles": folder + r"\handles.json", "objects": 2}}})
        normal = cad_tools.cad_selection(snapshot=True)
        self.assertEqual(normal["snapshot"]["dxf"], folder + r"\selection.dxf")
        self.assertEqual(fake.requests[-1][1], {"snapshot": True})
        num = cad_tools.cad_selection(snapshot=True, mode="numbers_only")
        self.assertEqual(num["snapshot"]["dxf"], "selection.dxf")
        self.assertEqual(num["snapshot"]["id"], "abc")
        self.assertNotIn(str(self.home), json.dumps(num))

    def test_requests_are_logged_in_the_work_folder(self):
        fake = self.fake()
        fake.handlers["cad_drawing_info"] = lambda a: ([], {"data": {}})
        cad_tools.cad_drawing_info()
        lines = (self.tmp / "work" / "bridge.jsonl").read_text(encoding="utf-8").splitlines()
        entry = json.loads(lines[-1])
        self.assertEqual((entry["tool"], entry["status"], entry["session"]), ("cad_drawing_info", "ok", os.getpid()))


class NormTests(Base):
    """propose_norm: snapshot from CAD, mep_normalize here, then needs_map or apply_norm in CAD."""

    def setUp(self):
        super().setUp()
        from tests.test_mep_normalize import build_mep
        self.snap = self.home / "work" / "bridge" / "snap1"
        self.snap.mkdir(parents=True)
        build_mep(self.snap / "selection.dxf")
        self.cad = self.fake(cad="AutoCAD", drawing="M-1-07.dwg")
        self.cad.handlers["cad_selection"] = lambda a: ([], {"data": {
            "count": 12, "by_type": {"LINE": 8}, "by_layer": {"M-P-WS": 4}, "bbox": None,
            "snapshot": {"folder": str(self.snap), "dxf": str(self.snap / "selection.dxf"),
                         "handles": str(self.snap / "handles.json"), "objects": 12}}})

        def apply(args):
            self.assertTrue((self.snap / args["result"]).is_file())        # Python ran before CAD was asked
            return ["waiting_yes_no"], {"data": {"answer": "yes", "planned": {"moved": 1, "tagged": 5},
                                                 "written": {"moved": 1, "tagged": 5, "missing": 0}, "undo": "U once"}}
        self.cad.handlers["apply_norm"] = apply

    def tools(self):
        return [t for t, _, _ in self.cad.requests]

    def test_without_a_map_it_needs_one_and_writes_nothing(self):
        out = cad_tools.propose_norm()
        self.assertEqual(out["status"], "needs_map")
        self.assertTrue(out["proposal"])
        self.assertIn("WS", out["system_codes"])
        self.assertIn("XÁC NHẬN", out["message"])
        self.assertEqual(self.tools(), ["cad_selection"])
        self.assertEqual(self.cad.requests[0][1], {"snapshot": True})
        self.assertTrue((self.snap / "norm.json").is_file())
        unknown = cad_tools.propose_norm(map_name="never-saved")
        self.assertEqual(unknown["status"], "needs_map")
        self.assertIn("never-saved", unknown["message"])
        self.assertNotIn("apply_norm", self.tools())

    def test_with_a_layer_map_it_saves_the_map_and_applies_in_cad(self):
        layer_map = {"M-P-WS": "WS", "M-HVAC-DUCT-SA": "SA", "EIA_1 CHWS DN50": "CHWS"}
        out = cad_tools.propose_norm(map_name="M1-thoat-nuoc", layer_map=layer_map, min_confidence="medium",
                                     fix_overrides=False, mode="redact")
        self.assertEqual(out["status"], "done")
        self.assertEqual(out["answer"], "yes")
        self.assertIn("U một lần", out["answer_meaning"])
        self.assertEqual(out["map_saved"], "M1-thoat-nuoc.json")
        saved = self.tmp / "mep_maps" / "M1-thoat-nuoc.json"          # beside the test work folder, not the user's
        self.assertTrue(saved.is_file())
        tool, args, msg = self.cad.requests[-1]
        self.assertEqual(tool, "apply_norm")
        self.assertEqual(args, {"snapshot": "snap1", "result": "norm.json", "map_name": "M1-thoat-nuoc",
                                "min_confidence": "medium", "fix_overrides": False})
        self.assertEqual(msg["expect_drawing"], "M-1-07.dwg")
        self.assertEqual(msg["privacy"], "redact")
        self.assertEqual(out["map"]["M-P-WS"], "WS")
        self.assertGreater(out["stats"]["length_m"], 0)
        request = json.loads((self.snap / "request.json").read_text(encoding="utf-8"))
        self.assertEqual(request["dxf"], "selection.dxf")
        self.assertEqual(request["map"]["layers"]["M-P-WS"], "WS")

        again = cad_tools.propose_norm(map_name="M1-thoat-nuoc")        # the saved map alone
        self.assertEqual(again["answer"], "yes")
        self.assertEqual(json.loads((self.snap / "request.json").read_text(encoding="utf-8"))["map"]["name"], "M1-thoat-nuoc")
        self.cad.requests.clear()
        dry = cad_tools.propose_norm(map_name="M1-thoat-nuoc", dry_run=True)
        self.assertEqual(dry["status"], "dry_run")
        self.assertEqual(self.tools(), ["cad_selection"])

    def test_bad_confidence_is_refused_before_cad(self):
        with self.assertRaises(cad_tools.CadToolError):
            cad_tools.propose_norm(map_name="x", min_confidence="LOW")
        self.assertEqual(self.cad.requests, [])


class SizingTests(Base):
    """Phase E (docs/SIZING_REVIEW_PLAN.md): propose_ductline size_mode and propose_water_sizes pass inputs only, never a size."""

    def setUp(self):
        super().setUp()
        self.cad = self.fake(cad="AutoCAD", drawing="M-4-12.dwg")
        self.cad.handlers["propose_ductline"] = lambda a: (["waiting_user_pick", "waiting_user_table", "waiting_yes_no"], {"data": {
            "answer": "yes", "sizing": {"preset": "supply", "terminals": 3}, "written": {"runs": 2, "ducts": 4}, "undo": "U once"}})
        self.cad.handlers["propose_water_sizes"] = lambda a: (["waiting_user_pick", "waiting_user_table"], {"data": {
            "answer": "applied", "sizing": {"by_dn": [{"dn": 50, "segments": 2}]}, "undo": "U once"}})

    def test_ductline_without_size_mode_is_unchanged(self):
        cad_tools.propose_ductline(default_size="400x300")
        self.assertEqual(self.cad.requests[-1][1], {"default_size": "400x300"})

    def test_ductline_calculate_passes_inputs_and_never_sizes(self):
        out = cad_tools.propose_ductline(size_mode="calculate", preset="Return", fill_cmh=800,
                                         terminals=[{"point": [3000, -3000], "cmh": 1800}])
        self.assertEqual(self.cad.requests[-1][1], {"size_mode": "calculate", "preset": "return", "fill_cmh": 800.0,
                                                    "terminals": [{"point": [3000.0, -3000.0], "cmh": 1800.0}]})
        self.assertEqual(out["answer"], "yes")
        self.assertIn("NGƯỜI DÙNG", out["sizing_note"])

    def test_ductline_flex_args_reach_the_bridge(self):
        cad_tools.propose_ductline(flex_to_terminals=True, flex_mm=1200, flex_diameter=200)
        self.assertEqual(self.cad.requests[-1][1], {"flex_to_terminals": True, "flex_mm": 1200.0, "flex_diameter": 200.0})
        cad_tools.propose_ductline(default_size="400x300")
        self.assertNotIn("flex_to_terminals", self.cad.requests[-1][1])
        for kwargs in ({"flex_mm": 299}, {"flex_mm": 3001}, {"flex_diameter": 49}, {"flex_diameter": 1251},
                       {"flex_to_terminals": "yes"}):
            with self.assertRaises(cad_tools.CadToolError, msg=str(kwargs)):
                cad_tools.propose_ductline(**kwargs)

    def test_ductline_labels_and_continue_reach_the_bridge(self):
        cad_tools.propose_ductline(labels="Size", continue_existing=False)
        self.assertEqual(self.cad.requests[-1][1], {"labels": "size", "continue_existing": False})
        cad_tools.propose_ductline(size_mode="calculate", labels="size_flow")
        self.assertEqual(self.cad.requests[-1][1], {"size_mode": "calculate", "labels": "size_flow"})
        for kwargs in ({"labels": "flow"}, {"labels": "size_flow"}, {"continue_existing": "no"}):
            with self.assertRaises(cad_tools.CadToolError, msg=str(kwargs)):
                cad_tools.propose_ductline(**kwargs)

    def test_ductline_refusals(self):
        for kwargs in ({"size_mode": "auto"}, {"preset": "supply"}, {"fill_cmh": 500}, {"terminals": []},
                       {"size_mode": "calculate", "preset": "gas"}, {"size_mode": "calculate", "fill_cmh": -1},
                       {"size_mode": "calculate", "terminals": [{"point": [1], "cmh": 5}]},
                       {"size_mode": "calculate", "terminals": [{"point": [1, 2]}]},
                       {"size_mode": "calculate", "terminals": [{"point": [1, 2], "cmh": -5}]}):
            with self.assertRaises(cad_tools.CadToolError, msg=str(kwargs)):
                cad_tools.propose_ductline(**kwargs)
        self.assertEqual(self.cad.requests, [])

    def test_water_sizes_pick_and_point(self):
        out = cad_tools.propose_water_sizes(pipe_type="chws")
        self.assertEqual(self.cad.requests[-1][1], {"pipe_type": "CHWS", "plant_end": "pick"})
        self.assertEqual(out["answer"], "applied")
        self.assertIn("applied", cad_tools.ANSWERS)
        cad_tools.propose_water_sizes(pipe_type="Cwr", plant_end=[100, 250.5], fill_kw=12, delta_t=6, cop=4.5, diversity=0.8,
                                      min_dn=25, terminals=[{"point": [4000, -4000], "kw": 2.2}])
        self.assertEqual(self.cad.requests[-1][1], {
            "pipe_type": "CWR", "plant_end": "point", "plant_point": [100.0, 250.5],
            "terminals": [{"point": [4000.0, -4000.0], "kw": 2.2}], "fill_kw": 12.0, "delta_t": 6.0, "cop": 4.5,
            "diversity": 0.8, "min_dn": 25})

    def test_water_sizes_refusals(self):
        for kwargs in ({"pipe_type": "steam"}, {"plant_end": "shaft"}, {"plant_end": [1]}, {"delta_t": 0.5}, {"cop": 20},
                       {"diversity": 0}, {"diversity": 1.5}, {"fill_kw": -1}, {"min_dn": "big"},
                       {"terminals": [{"point": [1, 2], "cmh": 5}]}):
            with self.assertRaises(cad_tools.CadToolError, msg=str(kwargs)):
                cad_tools.propose_water_sizes(**kwargs)
        self.assertEqual(self.cad.requests, [])

    def test_waiting_for_the_table_is_a_known_stage(self):
        self.assertIn("waiting_user_table", cad_tools.STAGE_TEXT)
        seen = []
        cad_tools.propose_water_sizes(progress=lambda fraction, message: seen.append(message))
        self.assertTrue(any("sizing table open in CAD" in (m or "") for m in seen), seen)


class McpTests(Base):
    def test_cad_tools_in_process(self):
        import mcp_server
        from mcp import Client
        fake = self.fake(cad="AutoCAD")
        fake.handlers["cad_selection"] = nothing_selected
        fake.handlers["export_boq"] = lambda a: (["waiting_save_dialog"], {"data": {"answer": "cancelled", "message": "x"}})
        fake.handlers["propose_ductline"] = lambda a: (["waiting_user_pick", "waiting_yes_no"], {"data": {
            "answer": "yes", "planned": {"runs": 2}, "written": {"runs": 2, "ducts": 4}, "undo": "U once"}})
        fake.handlers["cad_tagged"] = lambda a: ([], {"data": {"kind": "norm_tags", "count": 0, "total": 0, "items": []}})
        seen = []

        async def on_progress(progress, total, message):
            seen.append((progress, message))

        async def go():
            async with Client(mcp_server.server) as client:
                sessions = await client.call_tool("cad_sessions", {})
                sel = await client.call_tool("cad_selection", {})
                boq = await client.call_tool("export_boq", {"contingency_factor": 1.05})
                duct = await client.call_tool("propose_ductline", {"default_size": "400x300"}, progress_callback=on_progress)
                tagged = await client.call_tool("cad_tagged", {"kind": "norm_tags"})
                return sessions, sel, boq, duct, tagged

        sessions, sel, boq, duct, tagged = asyncio.run(go())
        self.assertEqual(sessions.structured_content["count"], 1)
        self.assertTrue(sel.is_error)
        self.assertIn("Chưa có đối tượng nào được chọn trong AutoCAD", sel.content[0].text)
        for result in (boq, duct, tagged, sessions):
            self.assertFalse(result.is_error, result.content)
            self.assertEqual(result.structured_content, json.loads(result.content[0].text))
        self.assertEqual(boq.structured_content["answer"], "cancelled")
        self.assertEqual(duct.structured_content["written"]["ducts"], 4)
        self.assertTrue(any("Yes / No" in (m or "") for _, m in seen), seen)
        self.assertTrue(any("fan / AHU" in (m or "") for _, m in seen), seen)


def build_plan(path: Path) -> None:
    """The rooms plan of tests/Scripted (scenario "rooms"): 10 x 6 m on A-WALL, an inner wall, a shaft corner, names."""
    import ezdxf
    doc = ezdxf.new()
    msp = doc.modelspace()
    walls = {"layer": "A-WALL"}
    msp.add_lwpolyline([(0, 0), (10000, 0), (10000, 6000), (0, 6000), (0, 0)], dxfattribs=walls)
    msp.add_line((6000, 0), (6000, 6000), dxfattribs=walls)
    msp.add_line((6000, 4600), (7400, 4600), dxfattribs=walls)
    msp.add_line((7400, 4600), (7400, 6000), dxfattribs=walls)
    for text, x, y in (("PHONG NGU", 2500, 3000), ("VAN PHONG ACME", 7800, 2000), ("HKT", 6500, 5200)):
        msp.add_text(text, dxfattribs={"layer": "A-TEXT", "height": 250, "insert": (x, y)})
    doc.saveas(path)


def build_tagged_rooms(path: Path) -> dict:
    """Three HVACROOMS outlines (HVACAI_ROOM) and a stray line; returns handles.json (snapshot -> drawing handle)."""
    import ezdxf
    doc = ezdxf.new()
    doc.appids.new("HVACAI_ROOM")
    msp = doc.modelspace()
    handles = {}
    for i, (rid, kind, name, area) in enumerate((("R1", "shaft", "HKT", 1.96), ("R2", "room", "PHONG NGU", 36.0),
                                                 ("R3", "room", "VAN PHONG", 22.04))):
        e = msp.add_lwpolyline([(0, 0), (1000, 0), (1000, 1000)], close=True, dxfattribs={"layer": "HVAC-ROOM"})
        e.set_xdata("HVACAI_ROOM", [(1000, rid), (1000, kind), (1000, name), (1040, area)])
        handles[e.dxf.handle] = f"D{i + 1}"
    other = msp.add_line((0, 0), (1, 1), dxfattribs={"layer": "A-WALL"})
    handles[other.dxf.handle] = "D9"
    doc.saveas(path)
    return handles


class Step6Tests(Base):
    """propose_rooms / propose_loads (snapshot -> arch_rooms / heat_load here -> apply_* in CAD), propose_units and
    propose_routes (args straight to the add-in), docs/PHASE2_PLAN.md step 6."""

    def setUp(self):
        super().setUp()
        self.snap = self.home / "work" / "bridge" / "snap6"
        self.snap.mkdir(parents=True)
        self.cad = self.fake(cad="AutoCAD", drawing="plan.dwg")
        self.cad.handlers["cad_selection"] = lambda a: ([], {"data": {
            "count": 9, "by_type": {"LINE": 3}, "by_layer": {"A-WALL": 4}, "bbox": [0, 0, 10000, 6000],
            "snapshot": {"folder": str(self.snap), "dxf": str(self.snap / "selection.dxf"),
                         "handles": str(self.snap / "handles.json"), "objects": 9}}})

    def defaults(self, safety=1.2, max_opening=1500):
        (self.snap / "defaults.json").write_text(json.dumps({
            "version": 1, "rooms": {"remembered_walls": [], "suggested_walls": ["A-WALL"], "suggested_from": "layer_names",
                                    "max_opening": max_opening, "min_room_area_m2": 1, "min_room_width": 400,
                                    "text_height": 250},
            "layers": {"A-WALL": 4, "A-TEXT": 3}, "load": {"safety_factor": safety}}), encoding="utf-8")

    def tools(self):
        return [t for t, _, _ in self.cad.requests]

    def test_nothing_selected_for_the_four_tools(self):
        for tool in ("cad_selection", "propose_units", "propose_routes"):
            self.cad.handlers[tool] = nothing_selected
        for call in (lambda: cad_tools.propose_rooms(wall_layers=["A-WALL"]), lambda: cad_tools.propose_loads(),
                     lambda: cad_tools.propose_units(), lambda: cad_tools.propose_routes(target="shaft")):
            with self.assertRaises(cad_tools.CadToolError) as cm:
                call()
            self.assertIn("Chưa có đối tượng nào được chọn trong AutoCAD", str(cm.exception))
        self.assertFalse({"apply_rooms", "apply_loads"} & set(self.tools()))

    def test_rooms_need_wall_layers_then_apply_in_cad(self):
        build_plan(self.snap / "selection.dxf")
        self.defaults(max_opening=1500)
        first = cad_tools.propose_rooms()
        self.assertEqual(first["status"], "needs_wall_layers")
        self.assertEqual(first["suggested_walls"], ["A-WALL"])
        self.assertEqual([r["layer"] for r in first["layers"]], ["A-WALL", "A-TEXT"])
        self.assertIn("XÁC NHẬN", first["message"])
        self.assertEqual(self.tools(), ["cad_selection"])
        with self.assertRaises(cad_tools.CadToolError) as cm:
            cad_tools.propose_rooms(wall_layers=["A-WALL", "NO-SUCH"])
        self.assertIn("NO-SUCH", str(cm.exception))
        self.assertNotIn("apply_rooms", self.tools())

        def apply(args):
            self.assertTrue((self.snap / args["result"]).is_file())        # Python ran before CAD was asked
            return ["waiting_yes_no"], {"data": {"answer": "yes", "rooms": 2, "shafts": 1, "items": [
                {"id": "R3", "kind": "room", "area_m2": 22.04, "name": "VAN PHONG ACME"}],
                "written": {"rooms": 3, "replaced_earlier": 0}, "undo": "U once"}}
        self.cad.handlers["apply_rooms"] = apply
        out = cad_tools.propose_rooms(wall_layers=["a-wall"], text_height=300, mode="redact", review=False)
        self.assertEqual((out["status"], out["answer"]), ("done", "yes"))
        self.assertEqual(out["wall_layers"], ["A-WALL"])                      # the exact name
        self.assertEqual((out["found"]["rooms"], out["found"]["shafts"]), (2, 1))
        self.assertAlmostEqual(out["found"]["total_area_m2"], 60.0)
        request = json.loads((self.snap / "request_rooms.json").read_text(encoding="utf-8"))
        self.assertEqual(request["max_opening"], 1500)                         # the dialog's remembered value
        self.assertIsNone(request["region"])
        tool, args, msg = self.cad.requests[-1]
        # review=False sends exactly the request of before the review window (no "review" member).
        self.assertEqual((tool, args), ("apply_rooms", {"snapshot": "snap6", "result": "rooms.json", "text_height": 300.0}))
        self.assertEqual((msg["expect_drawing"], msg["privacy"]), ("plan.dwg", "redact"))
        self.assertNotIn("ACME", json.dumps(out, ensure_ascii=False))          # names masked in found and items
        self.assertEqual(out["items"][0]["name"], "[text]")
        self.cad.requests.clear()
        dry = cad_tools.propose_rooms(wall_layers=["A-WALL"], dry_run=True, max_opening=900)
        self.assertEqual(dry["status"], "dry_run")
        self.assertEqual(dry["settings"]["max_opening"], 900)
        self.assertEqual(self.tools(), ["cad_selection"])
        with self.assertRaises(cad_tools.CadToolError):
            cad_tools.propose_rooms(wall_layers=["A-WALL"], max_opening=50)

    def review_handler(self, seen=None):
        def apply(args):
            if seen is not None:
                seen.append(args)
            self.assertTrue((self.snap / args["result"]).is_file())
            return [], {"review_open": True, "data": {
                "answer": "review_open", "drafts": 3, "flagged_rows": 1,
                "layer": "HVAC-ROOM-DRAFT", "window": "palette", "rooms": 2, "shafts": 1, "total_area_m2": 60.0,
                "message": "The room review is open in CAD.",
                "items": [{"id": "R3", "kind": "room", "area_m2": 22.04, "name": "VAN PHONG ACME"}]}}
        return apply

    def test_rooms_review_is_the_default_and_returns_at_once(self):
        build_plan(self.snap / "selection.dxf")
        self.defaults()
        seen = []
        self.cad.handlers["apply_rooms"] = self.review_handler(seen)
        out = cad_tools.propose_rooms(wall_layers=["A-WALL"], mode="redact")
        self.assertEqual(seen, [{"snapshot": "snap6", "result": "rooms.json", "review": True}])
        self.assertEqual((out["status"], out["answer"]), ("review_open", "review_open"))
        self.assertEqual(out["review_id"], out["id"])                    # the id to give cad_result
        self.assertEqual((out["drafts"], out["flagged_rows"]), (3, 1))
        # What Copilot is told: wait, do not go on, read the end with cad_result.
        meaning = out["answer_meaning"]
        self.assertIn("cad_result", meaning)
        self.assertIn("ĐỪNG gọi bước kế", meaning)
        self.assertIn("HVAC-ROOM-DRAFT", meaning)
        self.assertNotIn("written", out)
        self.assertEqual(out["items"][0]["name"], "[text]")               # redact: the names are masked as in the Yes/No path
        self.assertNotIn("ACME", json.dumps(out, ensure_ascii=False))
        self.assertEqual(self.tools(), ["cad_selection", "apply_rooms"])

    def test_rooms_reopen_sends_no_snapshot_and_returns_review_open(self):
        seen = []

        def reopen(args):
            seen.append(args)
            return [], {"review_open": True, "data": {
                "answer": "review_open", "drafts": 2, "reopened": 2, "layer": "HVAC-ROOM-DRAFT", "window": "palette",
                "message": "The committed rooms are reopened."}}
        self.cad.handlers["apply_rooms"] = reopen
        out = cad_tools.propose_rooms(reopen=True)
        self.assertEqual(seen, [{"reopen": True, "review": True}])
        self.assertEqual((out["status"], out["answer"], out["review_id"]), ("review_open", "review_open", out["id"]))
        self.assertEqual(out["drafts"], 2)
        self.assertEqual(self.tools(), ["apply_rooms"])               # no snapshot, no cad_selection
        with self.assertRaises(cad_tools.CadToolError):
            cad_tools.propose_rooms(reopen=True, review=False)
        with self.assertRaises(cad_tools.CadToolError):
            cad_tools.propose_rooms(reopen="yes")
        self.assertEqual(self.tools(), ["apply_rooms"])

    def test_rooms_floor_gap_is_sent_checked_and_found_rows_carry_no_python_ids(self):
        build_plan(self.snap / "selection.dxf")
        self.defaults()
        seen = []
        self.cad.handlers["apply_rooms"] = self.review_handler(seen)
        out = cad_tools.propose_rooms(wall_layers=["A-WALL"], floor_gap_mm=2500)
        self.assertEqual(seen, [{"snapshot": "snap6", "result": "rooms.json", "floor_gap_mm": 2500.0, "review": True}])
        self.assertTrue(out["found"]["rows"])
        self.assertTrue(all("id" not in row for row in out["found"]["rows"]))       # CAD gives the floor ids (items)
        self.assertIn("floor ids", out["found"]["ids"])
        self.assertEqual(out["items"][0]["id"], "R3")                               # whatever CAD answers is passed on
        # left out: not sent; out of range or not a number: refused before anything is sent
        seen.clear()
        cad_tools.propose_rooms(wall_layers=["A-WALL"])
        self.assertNotIn("floor_gap_mm", seen[0])
        for bad in (99, 100001, "far"):
            with self.assertRaises(cad_tools.CadToolError):
                cad_tools.propose_rooms(wall_layers=["A-WALL"], floor_gap_mm=bad)
        seen.clear()

        def reopen(args):
            seen.append(args)
            return [], {"review_open": True, "data": {"answer": "review_open", "drafts": 1, "reopened": 1}}
        self.cad.handlers["apply_rooms"] = reopen
        cad_tools.propose_rooms(reopen=True, floor_gap_mm=3000)
        self.assertEqual(seen, [{"reopen": True, "review": True, "floor_gap_mm": 3000.0}])
        with self.assertRaises(cad_tools.CadToolError):
            cad_tools.propose_rooms(reopen=True, floor_gap_mm=5)

    def test_rooms_review_flag_is_checked_and_false_sends_the_old_request(self):
        build_plan(self.snap / "selection.dxf")
        self.defaults()
        with self.assertRaises(cad_tools.CadToolError):
            cad_tools.propose_rooms(wall_layers=["A-WALL"], review="yes")
        self.assertEqual(self.tools(), [])
        seen = []

        def yes(args):
            seen.append(args)
            return ["waiting_yes_no"], {"data": {"answer": "yes", "written": {"rooms": 3}}}
        self.cad.handlers["apply_rooms"] = yes
        out = cad_tools.propose_rooms(wall_layers=["A-WALL"], review=False)
        self.assertEqual((out["status"], out["answer"]), ("done", "yes"))
        self.assertEqual(seen, [{"snapshot": "snap6", "result": "rooms.json"}])
        self.assertNotIn("review", seen[0])

    def test_rooms_review_dry_run_and_needs_wall_layers_send_nothing(self):
        build_plan(self.snap / "selection.dxf")
        self.defaults()
        self.assertEqual(cad_tools.propose_rooms()["status"], "needs_wall_layers")
        self.assertEqual(cad_tools.propose_rooms(wall_layers=["A-WALL"], dry_run=True)["status"], "dry_run")
        self.assertNotIn("apply_rooms", self.tools())

    def test_rooms_review_refused_while_another_is_open(self):
        build_plan(self.snap / "selection.dxf")
        self.defaults()
        self.cad.handlers["apply_rooms"] = lambda a: ([], {"error": (
            "failed", "A room review is still open in this drawing (3 drafts on HVAC-ROOM-DRAFT). Nothing was written.")})
        with self.assertRaises(cad_tools.CadToolError) as cm:
            cad_tools.propose_rooms(wall_layers=["A-WALL"])
        self.assertIn("still open", str(cm.exception))
        self.assertIn("HVAC-ROOM-DRAFT", str(cm.exception))

    # ---- phase D2: propose_load_units (the loads and units review through the bridge)

    def load_units_handler(self, seen=None):
        def run(args):
            if seen is not None:
                seen.append(args)
            return [], {"review_open": True, "data": {
                "answer": "review_open", "kind": "load_units", "rooms": 2, "cooled": 2, "drafts": 3, "total_kw": 10.304,
                "safety_factor": 1.1, "flagged_rows": 0, "table_is_placeholder": True, "layer": "EIA_1 MECHANICAL EQUIPMENT",
                "window": "palette", "message": "The loads and units review is open in CAD.",
                "items": [{"id": "R2", "type": "bedroom", "cooled": True, "area_m2": 36.0, "w_per_m2": 150.0, "load_kw": 5.94,
                           "units": 1, "model": "FCU-CAS-7.1 kW", "name": "PHONG NGU ACME"}]}}
        return run

    def test_load_units_review_is_returned_at_once(self):
        seen = []
        self.cad.handlers["propose_load_units"] = self.load_units_handler(seen)
        out = cad_tools.propose_load_units(safety_factor=1.2, max_kw=14, max_units=4, clearance=500, tolerance_pct=5, mode="redact")
        self.assertEqual(seen, [{"safety_factor": 1.2, "max_kw": 14.0, "clearance": 500.0, "tolerance_pct": 5.0, "max_units": 4}])
        self.assertEqual((out["status"], out["answer"]), ("review_open", "review_open"))
        self.assertEqual(out["review_id"], out["id"])
        self.assertEqual((out["drafts"], out["rooms"], out["total_kw"]), (3, 2, 10.304))
        meaning = out["answer_meaning"]
        self.assertIn("ĐỪNG gọi bước kế", meaning)
        self.assertIn("propose_routes", meaning)
        self.assertIn("GIÁ TRỊ TẠM", meaning)                                  # the W/m2 table is a placeholder: said again
        self.assertIn("cad_result", meaning)
        self.assertIn("placeholder", out["table_note"].lower())
        self.assertEqual(out["items"][0]["name"], "[text]")                       # redact: names masked as in propose_units
        self.assertNotIn("ACME", json.dumps(out, ensure_ascii=False))
        self.assertEqual(self.tools(), ["propose_load_units"])                    # no snapshot, no Python step here: the add-in runs heat_load

    def test_load_units_sends_only_what_was_passed_and_checks_the_ranges(self):
        seen = []
        self.cad.handlers["propose_load_units"] = self.load_units_handler(seen)
        cad_tools.propose_load_units()
        self.assertEqual(seen, [{}])                                              # every setting is the dialogs' remembered one
        for bad in ({"safety_factor": 0.4}, {"safety_factor": 3.5}, {"safety_factor": "x"}, {"review": "yes"}):
            with self.assertRaises(cad_tools.CadToolError, msg=str(bad)):
                cad_tools.propose_load_units(**bad)
        self.assertEqual(len(seen), 1)                                            # none of them reached CAD

    def test_load_units_review_false_is_refused_and_points_to_the_yes_no_flow(self):
        self.cad.handlers["propose_load_units"] = self.load_units_handler()
        with self.assertRaises(cad_tools.CadToolError) as cm:
            cad_tools.propose_load_units(review=False)
        self.assertIn("propose_loads", str(cm.exception))
        self.assertIn("propose_units", str(cm.exception))
        self.assertEqual(self.tools(), [])

    def test_load_units_refused_while_another_review_is_open_or_nothing_selected(self):
        self.cad.handlers["propose_load_units"] = lambda a: ([], {"error": (
            "failed", "A loads and units review is still open in this drawing (2 rooms with 3 draft units). Nothing was written.")})
        with self.assertRaises(cad_tools.CadToolError) as cm:
            cad_tools.propose_load_units()
        self.assertIn("still open", str(cm.exception))
        self.cad.handlers["propose_load_units"] = lambda a: ([], {"error": ("nothing_selected", "Nothing is selected.")})
        with self.assertRaises(cad_tools.CadToolError) as cm:
            cad_tools.propose_load_units()
        self.assertIn("Chưa có đối tượng nào được chọn", str(cm.exception))

    def test_cad_result_follows_the_load_units_review_to_its_end(self):
        self.cad.handlers["propose_load_units"] = self.load_units_handler()
        rid = cad_tools.propose_load_units()["id"]
        still = cad_tools.cad_result(rid)
        self.assertEqual((still["state"], still["status"], still["answer"]), ("review_open", "review_open", "review_open"))
        self.assertIn("TẢI VÀ DÀN LẠNH", still["answer_meaning"])                 # the loads and units wording, not the rooms one
        self.assertEqual(still["items"][0]["name"], "PHONG NGU ACME")
        self.assertIsNone(cad_tools.cad_result(rid, mode="numbers_only")["items"][0].get("name"))
        written = {"rooms": 2, "units": 3, "replaced_earlier": 0, "total_kw": 10.304, "skipped_rooms": 0, "csv_file": "a_HVACLOAD.csv"}
        self.cad.end_review(rid, "committed", {"kind": "load_units", "written": written, "undo": "U once"})
        done = cad_tools.cad_result(rid)
        self.assertEqual((done["state"], done["status"], done["answer"]), ("committed", "committed", "committed"))
        self.assertEqual(done["written"], written)
        self.assertIn("HVACAI_PLACED", done["answer_meaning"])
        self.assertIn("propose_routes", done["answer_meaning"])
        self.assertNotIn("items", done)
        for state, data, needle in (("cancelled", {"kind": "load_units", "drafts_erased": 3}, "dàn nháp đã bị xoá"),
                                    ("abandoned", {"kind": "load_units", "reason": "the drawing was closed"}, "HVACLOADUNITS")):
            self.cad.handlers["propose_load_units"] = self.load_units_handler()
            other = cad_tools.propose_load_units()["id"]
            self.cad.end_review(other, state, data)
            out = cad_tools.cad_result(other)
            self.assertEqual((out["state"], out["status"], out["answer"]), (state, state, state))
            self.assertIn(needle, out["answer_meaning"])
            for key, value in data.items():
                self.assertEqual(out[key], value)

    def test_cad_result_follows_the_review_to_its_end(self):
        build_plan(self.snap / "selection.dxf")
        self.defaults()
        self.cad.handlers["apply_rooms"] = self.review_handler()
        opened = cad_tools.propose_rooms(wall_layers=["A-WALL"])
        rid = opened["id"]
        still = cad_tools.cad_result(rid)
        self.assertEqual((still["state"], still["status"], still["answer"]), ("review_open", "review_open", "review_open"))
        self.assertEqual(still["review_id"], rid)
        self.assertIn("cad_result", still["answer_meaning"])
        self.assertEqual(still["items"][0]["name"], "VAN PHONG ACME")      # normal mode keeps names
        self.assertEqual(cad_tools.cad_result(rid, mode="numbers_only")["items"][0].get("name"), None)

        # Commit: the rooms are written; what was written is in the reply.
        self.cad.end_review(rid, "committed", {"written": {"rooms": 3, "replaced_earlier": 2, "layer": "HVAC-ROOM"},
                                              "left_as_drafts": 0, "undo": "U once"})
        done = cad_tools.cad_result(rid)
        self.assertEqual((done["state"], done["status"], done["answer"]), ("committed", "committed", "committed"))
        self.assertEqual(done["written"]["rooms"], 3)
        self.assertEqual(done["undo"], "U once")
        self.assertIn("U", done["answer_meaning"])
        self.assertNotIn("items", done)

        # Cancel and abandoned (each on a review of its own).
        for state, data, needle in (("cancelled", {"drafts_erased": 3}, "Cancel"),
                                    ("abandoned", {"reason": "the drawing was closed"}, "Commit hay Cancel")):
            self.cad.handlers["apply_rooms"] = self.review_handler()
            other = cad_tools.propose_rooms(wall_layers=["A-WALL"])["id"]
            self.cad.end_review(other, state, data)
            out = cad_tools.cad_result(other)
            self.assertEqual((out["state"], out["status"], out["answer"]), (state, state, state))
            self.assertIn(needle, out["answer_meaning"])
            for key, value in data.items():
                self.assertEqual(out[key], value)

    def test_rooms_found_none_sends_nothing(self):
        build_plan(self.snap / "selection.dxf")
        self.defaults()
        out = cad_tools.propose_rooms(wall_layers=["A-TEXT"])
        self.assertEqual((out["status"], out["answer"]), ("nothing_to_do", "nothing_to_do"))
        self.assertEqual(self.tools(), ["cad_selection"])

    def test_loads_here_then_apply_in_cad(self):
        handles = build_tagged_rooms(self.snap / "selection.dxf")
        (self.snap / "handles.json").write_text(json.dumps(handles), encoding="utf-8")
        self.defaults(safety=1.2)
        table_file = REPO / "heat_load_table.json"
        before = table_file.read_bytes()

        def apply(args):
            loads = json.loads((self.snap / args["result"]).read_text(encoding="utf-8"))
            self.assertEqual(loads["handles"], ["D1", "D2", "D3"])            # one per room, in order; the line left out
            return ["waiting_yes_no"], {"data": {"answer": "yes", "rooms": 3, "total_kw": loads["total_kw"],
                                                 "csv_path": r"C:\Clients\plan_HVACLOAD.csv", "csv_file": "plan_HVACLOAD.csv",
                                                 "items": [{"id": "R2", "name": "PHONG NGU"}], "undo": "U once"}}
        self.cad.handlers["apply_loads"] = apply
        out = cad_tools.propose_loads(mode="numbers_only")
        self.assertEqual((out["status"], out["answer"]), ("done", "yes"))
        self.assertTrue(out["table_is_placeholder"])
        self.assertIn("PLACEHOLDER", out["table_note"])
        rows = {r["id"]: r for r in out["found"]["rows"]}
        self.assertEqual((rows["R2"]["type"], rows["R2"]["w_per_m2"]), ("bedroom", 150))
        self.assertAlmostEqual(rows["R2"]["load_kw"], 36 * 150 * 1.2 / 1000)  # the remembered safety factor
        self.assertEqual((rows["R3"]["type"], rows["R1"]["cooled"]), ("office", False))
        self.assertNotIn("name", rows["R2"])                                   # numbers_only: no names
        self.assertNotIn("csv_path", out)
        self.assertNotIn("name", out["items"][0])
        self.assertEqual(self.cad.requests[-1][1], {"snapshot": "snap6", "result": "loads.json"})

        out = cad_tools.propose_loads(type_overrides={"R3": "meeting"}, w_per_m2={"bedroom": 100}, safety_factor=1.0,
                                      dry_run=True)
        rows = {r["id"]: r for r in out["found"]["rows"]}
        self.assertEqual(out["status"], "dry_run")
        self.assertAlmostEqual(rows["R2"]["load_kw"], 3.6)
        self.assertEqual(rows["R3"]["type"], "meeting")
        self.assertEqual(table_file.read_bytes(), before)                     # the table file is never changed
        self.cad.requests.clear()
        for bad in ({"w_per_m2": {"spaceship": 1}}, {"type_overrides": {"R2": "spaceship"}}, {"safety_factor": 9}):
            with self.assertRaises(cad_tools.CadToolError):
                cad_tools.propose_loads(**bad)
        self.assertEqual(self.cad.requests, [])                               # refused before CAD was asked
        with self.assertRaises(cad_tools.CadToolError):
            cad_tools.propose_loads(type_overrides={"R7": "office"})

    def test_loads_without_rooms_sends_nothing(self):
        build_plan(self.snap / "selection.dxf")
        (self.snap / "handles.json").write_text("{}", encoding="utf-8")
        self.defaults()
        out = cad_tools.propose_loads()
        self.assertEqual(out["status"], "nothing_to_do")
        self.assertEqual(self.tools(), ["cad_selection"])

    def test_units_spacing_args_s6(self):
        self.cad.handlers["propose_units"] = lambda a: (["waiting_yes_no"], {"data": {"answer": "no", "rooms": 1, "units": 1}})
        cad_tools.propose_units(wall_mm=800, gap_along_mm=0, gap_across_mm=1200, rows=2,
                                rooms=[{"room": "R2", "wall_mm": 0, "gap_along_mm": 600, "rows": 0}], mode="redact")
        self.assertEqual(self.cad.requests[-1][1], {"wall_mm": 800.0, "gap_along_mm": 0.0, "gap_across_mm": 1200.0, "rows": 2,
                                                    "rooms": [{"room": "R2", "wall_mm": 0.0, "gap_along_mm": 600.0, "rows": 0}]})
        cad_tools.propose_units(clearance=500, wall_mm=500, mode="redact")             # same value: fine, wall_mm is sent
        self.assertEqual(self.cad.requests[-1][1], {"wall_mm": 500.0})
        count = len(self.cad.requests)
        for bad in ({"clearance": 500, "wall_mm": 600}, {"gap_along_mm": 100}, {"gap_across_mm": 10001}, {"wall_mm": 5001},
                    {"rows": 11}, {"rows": 1.5}, {"rooms": [{"room": "R2", "gap_across_mm": 299}]},
                    {"rooms": [{"room": "R2", "rows": -1}]}):
            with self.subTest(bad=bad):
                with self.assertRaises(cad_tools.CadToolError):
                    cad_tools.propose_units(mode="redact", **bad)
        self.assertEqual(len(self.cad.requests), count)

    def test_load_units_spacing_args_s6(self):
        seen = []
        self.cad.handlers["propose_load_units"] = self.load_units_handler(seen)
        cad_tools.propose_load_units(wall_mm=1000, gap_along_mm=500, gap_across_mm=0, rows=3, mode="redact")
        self.assertEqual(seen, [{"wall_mm": 1000.0, "gap_along_mm": 500.0, "gap_across_mm": 0.0, "rows": 3}])
        with self.assertRaises(cad_tools.CadToolError):
            cad_tools.propose_load_units(clearance=400, wall_mm=500, mode="redact")
        with self.assertRaises(cad_tools.CadToolError):
            cad_tools.propose_load_units(gap_along_mm=250, mode="redact")

    def test_units_row_facing_args_f3(self):
        self.cad.handlers["propose_units"] = lambda a: (["waiting_yes_no"], {"data": {"answer": "no", "rooms": 1, "units": 1}})
        cad_tools.propose_units(row_facing="Face", rooms=[{"room": "R2", "row_facing": "back"}], mode="redact")
        self.assertEqual(self.cad.requests[-1][1], {"row_facing": "face", "rooms": [{"room": "R2", "row_facing": "back"}]})
        seen = []
        self.cad.handlers["propose_load_units"] = self.load_units_handler(seen)
        cad_tools.propose_load_units(row_facing="same", rooms=[{"room": "R3", "row_facing": "face"}], mode="redact")
        self.assertEqual(seen, [{"row_facing": "same", "rooms": [{"room": "R3", "row_facing": "face"}]}])
        count = len(self.cad.requests)
        for bad in ({"row_facing": "sideways"}, {"row_facing": 1}, {"row_facing": ""}, {"rooms": [{"room": "R2", "row_facing": "up"}]}):
            for call in (cad_tools.propose_units, cad_tools.propose_load_units):
                with self.subTest(bad=bad, tool=call.__name__):
                    with self.assertRaisesRegex(cad_tools.CadToolError, "same, face, back"):
                        call(mode="redact", **bad)
        self.assertEqual(len(self.cad.requests), count)

    def test_review_edit_set_facing_f3(self):
        seen = []
        self.cad.handlers["propose_load_units"] = self.load_units_handler()
        review_id = cad_tools.propose_load_units()["review_id"]
        self.cad.handlers["review_edit"] = lambda a: (seen.append(a) or [], {"data": {
            "answer": "edited", "applied": 1, "refused": 0, "results": [], "review_id": a["review_id"], "kind": "load_units",
            "rows": [{"id": "R2", "row_facing": "face"}], "undo": "U once"}})
        out = cad_tools.review_edit(review_id, [{"op": "set_facing", "id": "R2", "value": " Face "},
                                                {"op": "set_facing", "id": "R3", "value": None},
                                                {"op": "set_facing", "id": "R4", "facing": "back"},
                                                {"op": "set_facing", "id": "R5", "value": ""}])
        self.assertEqual(seen[-1]["ops"], [{"op": "set_facing", "id": "R2", "facing": "face"}, {"op": "set_facing", "id": "R3"},
                                           {"op": "set_facing", "id": "R4", "facing": "back"}, {"op": "set_facing", "id": "R5"}])
        self.assertEqual(out["rows"][0]["row_facing"], "face")
        sent = len(seen)
        for value in ("sideways", 2, True):
            with self.subTest(value=value):
                with self.assertRaisesRegex(cad_tools.CadToolError, "same, face, back"):
                    cad_tools.review_edit(review_id, [{"op": "set_facing", "id": "R2", "value": value}])
        self.assertEqual(len(seen), sent)

    def test_units_gap_back_args_b4(self):
        self.cad.handlers["propose_units"] = lambda a: (["waiting_yes_no"], {"data": {"answer": "no", "rooms": 1, "units": 1}})
        cad_tools.propose_units(gap_back_mm=1200, rooms=[{"room": "R2", "gap_back_mm": 600}], mode="redact")
        self.assertEqual(self.cad.requests[-1][1], {"gap_back_mm": 1200.0, "rooms": [{"room": "R2", "gap_back_mm": 600.0}]})
        seen = []
        self.cad.handlers["propose_load_units"] = self.load_units_handler(seen)
        cad_tools.propose_load_units(gap_back_mm=0, rooms=[{"room": "R3", "gap_back_mm": 900}], mode="redact")
        self.assertEqual(seen, [{"gap_back_mm": 0.0, "rooms": [{"room": "R3", "gap_back_mm": 900.0}]}])
        count = len(self.cad.requests)
        for bad in ({"gap_back_mm": 299}, {"gap_back_mm": 10001}, {"rooms": [{"room": "R2", "gap_back_mm": 100}]}):
            for call in (cad_tools.propose_units, cad_tools.propose_load_units):
                with self.subTest(bad=bad, tool=call.__name__):
                    with self.assertRaises(cad_tools.CadToolError):
                        call(mode="redact", **bad)
        self.assertEqual(len(self.cad.requests), count)

    def test_review_edit_set_gap_back_b4(self):
        seen = []
        self.cad.handlers["propose_load_units"] = self.load_units_handler()
        review_id = cad_tools.propose_load_units()["review_id"]
        self.cad.handlers["review_edit"] = lambda a: (seen.append(a) or [], {"data": {
            "answer": "edited", "applied": 1, "refused": 0, "results": [], "review_id": a["review_id"], "kind": "load_units",
            "rows": [{"id": "R2", "gap_back_mm": 1500, "unit_kw_total": 14.2}], "undo": "U once"}})
        out = cad_tools.review_edit(review_id, [{"op": "set_gap_back", "id": "R2", "value": 1500}])
        self.assertEqual(seen[-1]["ops"][0]["op"], "set_gap_back")
        self.assertEqual(seen[-1]["ops"][0]["id"], "R2")
        self.assertEqual(out["rows"][0]["gap_back_mm"], 1500)
        self.assertEqual(out["rows"][0]["unit_kw_total"], 14.2)
    def test_units_and_routes_args(self):
        self.cad.handlers["propose_units"] = lambda a: (["waiting_yes_no"], {"data": {
            "answer": "no", "rooms": 2, "units": 3, "items": [{"room": "R2", "name": "CÔNG TY ACME"}]}})
        out = cad_tools.propose_units(max_kw=14, max_units=4, clearance=500, tolerance_pct=5, mode="redact")
        self.assertEqual(self.cad.requests[-1][1], {"max_kw": 14.0, "clearance": 500.0, "tolerance_pct": 5.0, "max_units": 4})
        self.assertEqual(out["answer"], "no")
        self.assertNotIn("ACME", json.dumps(out, ensure_ascii=False))
        self.cad.handlers["propose_routes"] = lambda a: (["waiting_user_pick", "waiting_yes_no"], {"data": {
            "answer": "yes", "settings": {"kinds": ["refrig"], "mode": "corridor", "port_mode": "port"}, "undo": "U once"}})
        routed = cad_tools.propose_routes(kinds=["Refrig"], target=[1000, -20.5], route_mode="trunk", drain_target="shaft")
        self.assertEqual(self.cad.requests[-1][1], {"kinds": ["refrig"], "target": "point", "point": [1000.0, -20.5],
                                                    "drain_target": "shaft", "mode": "trunk"})
        self.assertIn("GIẢ ĐỊNH", routed["ports_assumption"])
        cad_tools.propose_routes()
        self.assertEqual(self.cad.requests[-1][1], {"target": "pick"})
        self.assertNotIn("cross_tolerance_mm", self.cad.requests[-1][1])
        cad_tools.propose_routes(kinds=["power"], cross_tolerance_mm=450)
        self.assertEqual(self.cad.requests[-1][1], {"kinds": ["power"], "target": "pick", "cross_tolerance_mm": 450.0})
        cad_tools.propose_routes(cross_tolerance_mm=0)
        self.assertEqual(self.cad.requests[-1][1], {"target": "pick", "cross_tolerance_mm": 0.0})
        cad_tools.propose_routes(route_mode="line", drain_target="pick")
        self.assertEqual(self.cad.requests[-1][1], {"target": "pick", "drain_target": "pick", "mode": "line"})
        sent = len(self.cad.requests)
        with self.assertRaises(cad_tools.CadToolError):
            cad_tools.propose_routes(target="roof")
        with self.assertRaises(cad_tools.CadToolError):
            cad_tools.propose_routes(power_target=[1, 2, 3])
        for bad in (-1, 1001, "abc"):
            with self.assertRaises(cad_tools.CadToolError):
                cad_tools.propose_routes(cross_tolerance_mm=bad)
        self.assertEqual(len(self.cad.requests), sent)

    def test_routes_pick_ports(self):
        ports = [{"block": "FCU-CAS-2.8 kW", "source": "rule", "pattern": "FCU-CAS", "refrig": [475, -300, "+X"],
                  "drain": [475, -650, "+X"]},
                 {"block": "VRV-X", "source": "picked", "refrig": [10, -20, None], "drain": [10, -20, None]},
                 {"block": "VRV-Y", "source": "insertion", "refrig": None, "drain": None}]
        self.cad.handlers["propose_routes"] = lambda a: (["waiting_user_pick", "waiting_yes_no"], {"data": {
            "answer": "no", "settings": {"kinds": ["refrig"], "mode": "corridor", "port_mode": "port"}, "ports": ports}})
        out = cad_tools.propose_routes(target="shaft", pick_ports=" Missing ")
        self.assertEqual(self.cad.requests[-1][1], {"target": "shaft", "pick_ports": "missing"})
        self.assertEqual(out["ports"], ports)
        self.assertIn("ports", out["ports_assumption"])
        cad_tools.propose_routes(target="shaft", pick_ports="all")
        self.assertEqual(self.cad.requests[-1][1], {"target": "shaft", "pick_ports": "all"})
        cad_tools.propose_routes(target="shaft", pick_ports="none")
        self.assertEqual(self.cad.requests[-1][1], {"target": "shaft"})
        sent = len(self.cad.requests)
        for bad in ("some", "", "yes"):
            with self.assertRaises(cad_tools.CadToolError):
                cad_tools.propose_routes(target="shaft", pick_ports=bad)
        self.assertEqual(len(self.cad.requests), sent)

    def test_move_unit_args_u5(self):
        self.cad.handlers["move_unit"] = lambda a: (["waiting_user_pick", "waiting_yes_no"], {"data": {
            "answer": "yes", "unit": {"room": "R1", "number": 1, "block": "FCU-7.1 kW", "draft": False, "parts": 6},
            "from": [100, 200], "to": [300, 200], "new_warnings": [], "undo": "U once"}})
        out = cad_tools.move_unit()
        self.assertEqual(self.cad.requests[-1][1], {"target": "pick"})
        self.assertEqual(out["answer"], "yes")
        cad_tools.move_unit(room="R1", unit=2, target=[1000, -20.5], rotation=90)
        self.assertEqual(self.cad.requests[-1][1], {"room": "R1", "unit": 2, "target": "point", "point": [1000.0, -20.5],
                                                    "rotation": 90.0})
        cad_tools.move_unit(target="North", offset_mm=400)
        self.assertEqual(self.cad.requests[-1][1], {"target": "wall", "wall": "north", "offset_mm": 400.0})
        sent = len(self.cad.requests)
        for bad in ({"target": "roof"}, {"target": [1, 2, 3]}, {"offset_mm": 100}, {"target": [1, 2], "offset_mm": 5},
                    {"target": "east", "offset_mm": -1}, {"rotation": 500}, {"unit": "x"}, {"room": " "},
                    {"keep_diffusers": "yes"}, {"keep_diffusers": True, "rotation": 90}):
            with self.subTest(bad=bad):
                with self.assertRaises(cad_tools.CadToolError):
                    cad_tools.move_unit(**bad)
        self.assertEqual(len(self.cad.requests), sent)
        # plan P3: keep_diffusers is sent only when true (the default moves the whole group as before)
        cad_tools.move_unit(target=[500, 0], keep_diffusers=True)
        self.assertEqual(self.cad.requests[-1][1], {"target": "point", "point": [500.0, 0.0], "keep_diffusers": True})
        cad_tools.move_unit(target=[500, 0], keep_diffusers=False)
        self.assertEqual(self.cad.requests[-1][1], {"target": "point", "point": [500.0, 0.0]})
        self.assertEqual(cad_tools._review_ops([{"op": "move_unit", "id": "R1", "index": 1, "x": 1, "y": 2, "keep_diffusers": "true"}],
                                               "propose_load_units")[0]["keep_diffusers"], True)
        with self.assertRaises(cad_tools.CadToolError):
            cad_tools._review_ops([{"op": "move_unit", "id": "R1", "keep_diffusers": "maybe"}], "propose_load_units")

    def test_propose_risers_passes_inputs_only_r4(self):
        self.cad.handlers["propose_risers"] = lambda a: (["waiting_user_pick", "waiting_user_table", "waiting_yes_no"], {"data": {
            "answer": "applied", "kind": "duct", "pair": True, "risers": [{"id": "SA-1", "code": "SA"}, {"id": "RA-1", "code": "RA"}],
            "floors": [{"name": "T1", "height_mm": 3600, "demand": "1200", "source": "typed (AI)"}],
            "blocks": [{"id": "SA-1", "floor": "T1", "size": "500x300", "length_mm": 3600}],
            "written": {"blocks": 2}, "undo": "U once"}})
        out = cad_tools.propose_risers("Duct")
        self.assertEqual(self.cad.requests[-1][1], {"kind": "duct"})
        self.assertEqual(out["answer"], "applied")
        self.assertIn("không phải do AI", out["answer_meaning"])
        seen = []
        cad_tools.propose_risers("water", pair=False, pipe_type="chwr", delta_t=6, cop=4.5, diversity=0.8, min_dn=25,
                                 floors=[{"name": "T3", "height_mm": 4000, "demand": 120, "demand_unit": "KW"}, {"demand": 300, "demand_unit": "lpm"}, {}],
                                 schedule_point=[100, 200.5], progress=lambda f, m: seen.append(m))
        self.assertEqual(self.cad.requests[-1][1], {
            "kind": "water", "pair": False, "pipe_type": "CHWR", "delta_t": 6.0, "cop": 4.5, "diversity": 0.8, "min_dn": 25,
            "floors": [{"name": "T3", "height_mm": 4000.0, "demand": 120.0, "demand_unit": "kw"},
                       {"demand": 300.0, "demand_unit": "lpm"}, {}], "schedule_point": [100.0, 200.5]})
        self.assertTrue(any("riser floors" in m for m in seen))
        cad_tools.propose_risers("duct", pair=False, preset="Return")
        self.assertEqual(self.cad.requests[-1][1], {"kind": "duct", "pair": False, "preset": "return"})
        cad_tools.propose_risers("drain", floors=[{"demand": 5}])
        self.assertEqual(self.cad.requests[-1][1], {"kind": "drain", "floors": [{"demand": 5.0}]})
        sent = len(self.cad.requests)
        for bad in ({"kind": "gas"}, {"kind": "drain", "pair": True}, {"kind": "duct", "pair": "yes"},
                    {"kind": "duct", "preset": "return"}, {"kind": "water", "preset": "supply", "pair": False},
                    {"kind": "duct", "pipe_type": "CHWS"}, {"kind": "water", "pipe_type": "steam"}, {"kind": "water", "delta_t": 40},
                    {"kind": "duct", "floors": []}, {"kind": "duct", "floors": [{"height_mm": 500}]},
                    {"kind": "duct", "floors": [{"demand": -1}]}, {"kind": "duct", "floors": [{"demand": 5, "demand_unit": "kw"}]},
                    {"kind": "water", "floors": [{"demand_unit": "kw"}]}, {"kind": "water", "floors": [{"demand": 5, "demand_unit": "btu"}]},
                    {"kind": "duct", "floors": [{"name": " "}]}, {"kind": "duct", "schedule_point": [1]}):
            with self.subTest(bad=bad):
                with self.assertRaises(cad_tools.CadToolError):
                    cad_tools.propose_risers(**bad)
        self.assertEqual(len(self.cad.requests), sent)

    def test_units_family_options_u5(self):
        """U5: the project default family and the per-room family / variant / flex_mm go to the add-in as they are, validated here."""
        self.cad.handlers["propose_units"] = lambda a: (["waiting_yes_no"], {"data": {"answer": "no", "rooms": 1, "units": 1}})
        rooms = [{"room": "R1", "family": "fcu-duct", "variant": "2", "flex_mm": 1800}, {"room": "R2", "flex_mm": 3000}]
        cad_tools.propose_units(family="IU-WALL", rooms=rooms)
        self.assertEqual(self.cad.requests[-1][1], {"family": "IU-WALL", "rooms": [
            {"room": "R1", "family": "FCU-DUCT", "variant": "2", "flex_mm": 1800.0}, {"room": "R2", "flex_mm": 3000.0}]})
        self.cad.handlers["propose_load_units"] = self.load_units_handler()
        cad_tools.propose_load_units(family="FCU-DUCT", rooms=[{"room": "R3", "variant": "1b"}])
        self.assertEqual(self.cad.requests[-1][1], {"family": "FCU-DUCT", "rooms": [{"room": "R3", "variant": "1b"}]})
        sent = len(self.cad.requests)
        for bad in ({"family": "FCU-ROUND"}, {"rooms": [{"room": "R1"}]}, {"rooms": [{"family": "IDU"}]},
                    {"rooms": [{"room": "R1", "flex_mm": 3500}]}, {"rooms": [{"room": "R1", "flex_mm": 200}]},
                    {"rooms": [{"room": "R1", "variant": "abc"}]},
                    {"rooms": [{"room": "R1", "flex_mm": 900}, {"room": "r1", "flex_mm": 900}]}, {"rooms": "R1"}):
            for call in (cad_tools.propose_units, cad_tools.propose_load_units):
                with self.subTest(bad=bad, tool=call.__name__):
                    with self.assertRaises(cad_tools.CadToolError):
                        call(**bad)
        self.assertEqual(len(self.cad.requests), sent)

    # ---- plan P1 of docs/AI_EDIT_FLEX_PLAN.md: per-room loads and units, the AI in the review windows

    def test_loads_per_room_w_per_m2_p1(self):
        handles = build_tagged_rooms(self.snap / "selection.dxf")
        (self.snap / "handles.json").write_text(json.dumps(handles), encoding="utf-8")
        self.defaults(safety=1.0)
        table_file = REPO / "heat_load_table.json"
        before = table_file.read_bytes()
        out = cad_tools.propose_loads(rooms=[{"room": "R2", "w_per_m2": 180}, {"room": "D3", "type": "meeting", "w_per_m2": 200}],
                                      dry_run=True)
        rows = {r["id"]: r for r in out["found"]["rows"]}
        self.assertEqual((rows["R2"]["type"], rows["R2"]["w_per_m2"]), ("bedroom", 180))   # the room's own W/m2, its type kept
        self.assertAlmostEqual(rows["R2"]["load_kw"], 36 * 180 / 1000)
        self.assertEqual((rows["R3"]["type"], rows["R3"]["w_per_m2"]), ("meeting", 200))   # by handle, type and W/m2
        self.assertEqual(table_file.read_bytes(), before)                                 # this call only
        self.cad.requests.clear()
        for bad in ({"rooms": [{"room": "R2"}]}, {"rooms": [{"room": "R2", "type": "spaceship"}]},
                    {"rooms": [{"room": "R2", "w_per_m2": 2500}]}, {"rooms": [{"room": "R2", "model": 7.1}]},
                    {"rooms": [{"room": "R2", "w_per_m2": 1}, {"room": "R2", "w_per_m2": 2}]}, {"rooms": "R2"},
                    {"rooms": [{"room": "R2", "type": "office"}], "type_overrides": {"R2": "meeting"}}):
            with self.subTest(bad=bad):
                with self.assertRaises(cad_tools.CadToolError):
                    cad_tools.propose_loads(**bad)
        self.assertEqual(self.cad.requests, [])
        with self.assertRaises(cad_tools.CadToolError) as cm:
            cad_tools.propose_loads(rooms=[{"room": "R7", "w_per_m2": 100}], dry_run=True)
        self.assertIn("R7", str(cm.exception))

    def test_units_per_room_model_units_offset_p1(self):
        self.cad.handlers["propose_units"] = lambda a: (["waiting_yes_no"], {"data": {"answer": "yes", "rooms": 1, "units": 1, "items": [
            {"room": "R2", "load_kw": 11.88, "units": 1, "unit_kw": 5.6, "undersized": True, "model": "FCU-CAS-5.6 kW"}]}})
        out = cad_tools.propose_units(rooms=[{"room": "R2", "model": 5.6, "units": 1}, {"room": "R1", "family": "FCU-DUCT", "offset_mm": 600}])
        self.assertEqual(self.cad.requests[-1][1], {"rooms": [{"room": "R2", "model": 5.6, "units": 1},
                                                               {"room": "R1", "family": "FCU-DUCT", "offset_mm": 600.0}]})
        self.assertEqual(len(out["warnings"]), 1)
        self.assertIn("nhỏ hơn tải", out["warnings"][0])                                  # placed anyway, said in Vietnamese
        self.cad.handlers["propose_load_units"] = self.load_units_handler()
        cad_tools.propose_load_units(rooms=[{"room": "R3", "type": "Meeting", "w_per_m2": 250, "model": 7.1, "units": 2}])
        self.assertEqual(self.cad.requests[-1][1], {"rooms": [{"room": "R3", "model": 7.1, "units": 2, "type": "meeting",
                                                                "w_per_m2": 250.0}]})
        sent = len(self.cad.requests)
        with self.assertRaises(cad_tools.CadToolError) as cm:
            cad_tools.propose_units(rooms=[{"room": "R2", "w_per_m2": 200}])
        self.assertIn("propose_loads", str(cm.exception))                                  # the rooms already carry their load
        for bad in ({"rooms": [{"room": "R1", "model": 0}]}, {"rooms": [{"room": "R1", "units": 0}]},
                    {"rooms": [{"room": "R1", "units": 2.5}]}, {"rooms": [{"room": "R1", "offset_mm": 6000}]},
                    {"rooms": [{"room": "R1", "modell": 7.1}]}):
            for call in (cad_tools.propose_units, cad_tools.propose_load_units):
                with self.subTest(bad=bad, tool=call.__name__):
                    with self.assertRaises(cad_tools.CadToolError):
                        call(**bad)
        with self.assertRaises(cad_tools.CadToolError):
            cad_tools.propose_load_units(rooms=[{"room": "R1", "type": "spaceship"}])
        self.assertEqual(len(self.cad.requests), sent)

    def test_units_per_room_reach_p3(self):
        # plan P3 of docs/AI_EDIT_FLEX_PLAN.md: reach_mm per room (unit to supply diffusers, 300-30000 mm), sent as a number
        self.cad.handlers["propose_units"] = lambda a: (["waiting_yes_no"], {"data": {"answer": "yes", "rooms": 1, "units": 1, "items": [
            {"room": "R1", "load_kw": 6.0, "units": 1, "unit_kw": 7.1, "model": "FCU-7.1 kW", "variant": "1", "flex_mm": 1500, "reach_mm": 4500}]}})
        out = cad_tools.propose_units(rooms=[{"room": "R1", "family": "FCU-DUCT", "reach_mm": 4500}])
        self.assertEqual(self.cad.requests[-1][1], {"rooms": [{"room": "R1", "family": "FCU-DUCT", "reach_mm": 4500.0}]})
        self.assertEqual(out["items"][0]["reach_mm"], 4500)
        self.cad.handlers["propose_load_units"] = self.load_units_handler()
        cad_tools.propose_load_units(rooms=[{"room": "R3", "reach_mm": "3200"}])
        self.assertEqual(self.cad.requests[-1][1], {"rooms": [{"room": "R3", "reach_mm": 3200.0}]})
        sent = len(self.cad.requests)
        for bad in ({"rooms": [{"room": "R1", "reach_mm": 299}]}, {"rooms": [{"room": "R1", "reach_mm": 30001}]},
                    {"rooms": [{"room": "R1", "reach_mm": "far"}]}, {"rooms": [{"room": "R1", "reach": 3000}]}):
            for call in (cad_tools.propose_units, cad_tools.propose_load_units):
                with self.subTest(bad=bad, tool=call.__name__):
                    with self.assertRaises(cad_tools.CadToolError):
                        call(**bad)
        self.assertEqual(len(self.cad.requests), sent)
        self.assertIn("set_reach", cad_tools.LOAD_UNITS_REVIEW_OPS)
        source = (Path(__file__).resolve().parent.parent / "cad_addin" / "src" / "BridgeCore.cs").read_text(encoding="utf-8")
        start = source.index("LoadUnitsOps =")
        listed = re.findall(r'"([a-z0-9_]+)"', source[start:source.index("};", start)])
        self.assertEqual(set(listed), set(cad_tools.LOAD_UNITS_REVIEW_OPS))                # the two op lists agree

    def test_review_read_and_edit_p1(self):
        seen = []
        self.cad.handlers["propose_load_units"] = self.load_units_handler()
        review_id = cad_tools.propose_load_units()["review_id"]
        rows = [{"id": "R2", "type": "bedroom", "load_kw": 11.88, "units": 1, "unit_kw": 5.6, "flags": "dàn nhỏ hơn tải",
                 "name": "PHONG NGU ACME"}]
        self.cad.handlers["review_read"] = lambda a: (seen.append(("read", a)) or [], {"data": {
            "review_id": a["review_id"], "kind": "load_units", "state": "review_open", "summary": "3 rooms", "rows": rows}})
        self.cad.handlers["review_edit"] = lambda a: (seen.append(("edit", a)) or [], {"data": {
            "answer": "edited", "applied": 2, "refused": 0, "results": [], "review_id": a["review_id"], "kind": "load_units",
            "rows": rows, "undo": "U once"}})
        out = cad_tools.review_read(review_id, mode="redact")
        self.assertEqual((out["kind"], out["state"]), ("load_units", "review_open"))
        self.assertEqual(out["rows"][0]["name"], "[text]")                                  # names masked as in the other replies
        self.assertIn("nhỏ hơn tải", out["warnings"][0])
        out = cad_tools.review_edit(review_id, [{"op": "set_wm2", "id": "R2", "value": "300"},
                                                {"op": "Set_Model", "id": "R3", "model": 7.1, "count": 2}])
        self.assertEqual(seen[-1], ("edit", {"review_id": review_id, "ops": [
            {"op": "set_wm2", "id": "R2", "value": 300.0}, {"op": "set_model", "id": "R3", "model": 7.1, "count": 2}]}))
        self.assertEqual(out["answer"], "edited")
        self.assertIn("NGƯỜI DÙNG", out["answer_meaning"])                                  # Commit / Cancel stay the user's
        sent = len(seen)
        for ops in ([{"op": "commit"}], [{"op": "cancel"}], [], [{"op": "rename", "id": "R1", "name": "x"}],   # rename: a rooms op
                    [{"op": "skip"}], [{"op": "skip", "id": "R1", "colour": 3}], [{"op": "set_wm2", "id": "R1", "value": "abc"}],
                    [{"op": "skip", "id": "R1"}] * 51, "skip"):
            with self.subTest(ops=ops):
                with self.assertRaises(cad_tools.CadToolError):
                    cad_tools.review_edit(review_id, ops)
        with self.assertRaises(cad_tools.CadToolError) as cm:
            cad_tools.review_edit(review_id, [{"op": "commit"}])
        self.assertIn("NGƯỜI DÙNG", str(cm.exception))
        with self.assertRaises(cad_tools.CadToolError):
            cad_tools.review_read(review_id, kind="floor")
        self.assertEqual(len(seen), sent)                                                  # refused here, before CAD
        self.cad.handlers["review_edit"] = lambda a: ([], {"error": ("failed", "The review r1 has ended: committed (as cad_result says).")})
        with self.assertRaises(cad_tools.CadToolError) as cm:
            cad_tools.review_edit(review_id, [{"op": "skip", "id": "R1"}])
        self.assertIn("committed", str(cm.exception))

    def test_review_on_hand_opened_window_p4(self):
        """A window the user opened by hand: review_id omitted (or "open") + kind; the add-in answers with the id it registered. [pending: not run]"""
        seen = []
        rows = [{"id": "R1", "kind": "room", "area_m2": 12.0, "name": "PHONG HOP"}]
        self.cad.handlers["review_read"] = lambda a: (seen.append(("read", a)) or [], {"data": {
            "review_id": "review-1a2b3c4d", "kind": "rooms", "state": "review_open", "rows": rows}})
        self.cad.handlers["review_edit"] = lambda a: (seen.append(("edit", a)) or [], {"data": {
            "answer": "edited", "applied": 1, "refused": 0, "results": [], "review_id": "review-1a2b3c4d", "kind": "rooms",
            "rows": rows, "undo": "U once"}})
        out = cad_tools.review_read(None, kind="rooms")
        self.assertEqual(seen[-1], ("read", {"kind": "rooms"}))                             # no review_id sent
        self.assertEqual(out["review_id"], "review-1a2b3c4d")
        out = cad_tools.review_edit("open", [{"op": "rename", "id": "R1", "name": "Phong hop"}], kind="rooms")
        self.assertEqual(seen[-1], ("edit", {"kind": "rooms", "ops": [{"op": "rename", "id": "R1", "name": "Phong hop"}]}))
        self.assertEqual(out["answer"], "edited")
        with self.assertRaises(cad_tools.CadToolError):                                     # rooms window: no load_units op
            cad_tools.review_edit(None, [{"op": "skip", "id": "R1"}], kind="rooms")
        with self.assertRaises(cad_tools.CadToolError):
            cad_tools.review_edit(None, [{"op": "commit"}], kind="rooms")
        out = cad_tools.review_edit(None, [{"op": "skip", "id": "R1"}], kind="load_units")  # the other kind: its own ops
        self.assertEqual(seen[-1][1]["kind"], "load_units")


@unittest.skipUnless(FAKE_EXE.is_file(), "tests/BridgeCoreTests not built (run tests\\run-core-tests.ps1)")
class CSharpFakeServerTests(Base):
    """The real C# hub and pipe server (BridgeCoreTests --fake-server) against this client."""

    def start_server(self, *extra):
        log_dir = self.tmp / "cs-log"
        proc = subprocess.Popen([str(FAKE_EXE), "--fake-server", "--session-dir", str(self.sessions), "--log-dir",
                                 str(log_dir), "--seconds", "60", *extra],
                                stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL, text=True)
        self.addCleanup(self._stop, proc)
        line = proc.stdout.readline()
        self.assertTrue(line.startswith("READY"), line)
        return proc

    @staticmethod
    def _stop(proc):
        try:
            proc.stdin.write("quit\n")
            proc.stdin.flush()
            proc.wait(10)
        except Exception:  # noqa: BLE001
            proc.kill()
            proc.wait(10)
        for stream in (proc.stdin, proc.stdout):
            try:
                stream.close()
            except OSError:
                pass

    def test_round_trip_pending_and_errors(self):
        self.start_server()
        sess = bridge.pick_session()
        self.assertEqual(sess["cad"], "FakeCAD")
        self.assertIn("cad_result", sess["tools"])
        echo = bridge.request(sess, "echo", {"text": "Phòng họp", "n": 2}, "normal")
        self.assertEqual(echo["data"]["args"], {"text": "Phòng họp", "n": 2})
        stages = []
        slow = bridge.request(sess, "slow", {"ms": 50, "answer": "no"}, "redact", progress=lambda k, r: stages.append(k))
        self.assertEqual((slow["status"], slow["data"]["answer"]), ("done", "no"))
        self.assertEqual(stages, ["ack", "progress"])
        with self.assertRaises(bridge.BridgeError) as cm:
            bridge.request(sess, "needs_selection", None, "normal")
        self.assertEqual(cm.exception.code, "nothing_selected")
        with self.assertRaises(bridge.BridgeError) as cm:
            bridge.request(sess, "slow", {"ms": -1}, "normal")
        self.assertEqual(cm.exception.code, "bad_args")
        started = time.monotonic()
        pending = bridge.request(sess, "slow", {"ms": 4000, "answer": "yes"}, "normal", queue_timeout_s=0.1, user_timeout_s=0.2)
        self.assertEqual(pending["status"], "pending")
        self.assertEqual(bridge.result(sess, pending["id"], "normal")["state"], "running")
        time.sleep(max(0.0, 4.5 - (time.monotonic() - started)))
        final = bridge.result(sess, pending["id"], "normal")
        self.assertEqual((final["state"], final["final"]["data"]["answer"]), ("done", "yes"))
        done = cad_tools.cad_result(pending["id"])
        self.assertEqual((done["status"], done["answer"]), ("done", "yes"))

    def test_review_open_frees_the_queue_and_ends_late(self):
        """The real C# hub: a request that leaves a review open answers at once, the next request runs while the review
        is open, and cad_result follows review_open -> committed (the first end wins)."""
        self.start_server()
        sess = bridge.pick_session()
        opened = bridge.request(sess, "review", None, "normal")
        self.assertEqual((opened["status"], opened["data"]["answer"]), ("done", "review_open"))
        rid = opened["id"]
        self.assertEqual(bridge.result(sess, rid, "normal")["state"], "review_open")
        # The queue is free while the user reviews.
        echo = bridge.request(sess, "echo", {"text": "while reviewing"}, "normal")
        self.assertEqual(echo["data"]["args"], {"text": "while reviewing"})
        still = cad_tools.cad_result(rid)
        self.assertEqual((still["state"], still["status"], still["answer"]), ("review_open", "review_open", "review_open"))
        self.assertEqual(still["items"][0]["name"], "VAN PHONG ACME")
        self.assertEqual(cad_tools.cad_result(rid, mode="redact")["items"][0]["name"], "[text]")
        # Commit.
        end = bridge.request(sess, "end_review", {"id": rid, "state": "committed",
                                                  "data": '{"written":{"rooms":3,"layer":"HVAC-ROOM"},"left_as_drafts":0}'}, "normal")
        self.assertTrue(end["data"]["recorded"])
        done = cad_tools.cad_result(rid)
        self.assertEqual((done["state"], done["status"], done["answer"]), ("committed", "committed", "committed"))
        self.assertEqual(done["written"], {"rooms": 3, "layer": "HVAC-ROOM"})
        # The first end wins.
        again = bridge.request(sess, "end_review", {"id": rid, "state": "abandoned", "data": '{"reason":"late"}'}, "normal")
        self.assertFalse(again["data"]["recorded"])
        self.assertEqual(cad_tools.cad_result(rid)["state"], "committed")
        # Cancel and abandoned on reviews of their own.
        for state, data in (("cancelled", '{"drafts_erased":3}'), ("abandoned", '{"reason":"the drawing was closed"}')):
            other = bridge.request(sess, "review", None, "normal")["id"]
            bridge.request(sess, "end_review", {"id": other, "state": state, "data": data}, "normal")
            out = cad_tools.cad_result(other)
            self.assertEqual((out["state"], out["status"]), (state, state))
        # The request log: the request, then the late end as an event of the same id.
        lines = [json.loads(line) for path in (self.tmp / "cs-log").glob("*.jsonl")
                 for line in path.read_text(encoding="utf-8").splitlines() if line.strip()]
        events = [e for e in lines if e.get("id") == rid and e.get("event") == "review_end"]
        self.assertEqual([e["answer"] for e in events], ["committed"])
        self.assertTrue(any(e.get("id") == rid and e.get("tool") == "review" and e.get("answer") == "review_open"
                            and "event" not in e for e in lines))

    def test_busy_when_cad_never_gets_idle(self):
        self.start_server("--paused")
        with self.assertRaises(cad_tools.CadToolError) as cm:
            cad_tools._call(bridge.pick_session(), "slow", {"ms": 0}, "normal", queue_timeout_s=1, user_timeout_s=5)
        self.assertTrue(str(cm.exception).startswith("busy:"), str(cm.exception))
        self.assertIn("Esc", str(cm.exception))


if __name__ == "__main__":
    unittest.main()
