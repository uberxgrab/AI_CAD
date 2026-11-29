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
            if other in self.finals:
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
        self._send(h, line)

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

    def test_busy_when_cad_never_gets_idle(self):
        self.start_server("--paused")
        with self.assertRaises(cad_tools.CadToolError) as cm:
            cad_tools._call(bridge.pick_session(), "slow", {"ms": 0}, "normal", queue_timeout_s=1, user_timeout_s=5)
        self.assertTrue(str(cm.exception).startswith("busy:"), str(cm.exception))
        self.assertIn("Esc", str(cm.exception))


if __name__ == "__main__":
    unittest.main()
