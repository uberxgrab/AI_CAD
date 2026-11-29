r"""Client of the AI bridge in the CAD add-in (docs/PHASE2_PLAN.md sections 2.1 to 2.4).

The add-in (HVACAIBRIDGE Start) listens on \\.\pipe\HvacAiCad-<pid> and writes a session file
%LOCALAPPDATA%\HvacAiCad\bridge\sessions\<pid>.json; the environment variable HVACAI_BRIDGE_HOME replaces
%LOCALAPPDATA%\HvacAiCad, as in the add-in (tests use it). Protocol v1: one UTF-8 JSON object per line; hello, then
request -> ack, progress..., exactly one result or error. Every call opens its own connection (pywin32, with
timeouts), so nothing is shared between threads. When the user takes longer than `user_timeout_s` (Yes/No, the
Save dialog), the call returns {"status": "pending", "id"} and cad_result(id) reads the final reply later.

Never prints to stdout (the MCP server speaks stdio). Each request is logged in <work>\bridge.jsonl.
"""
from __future__ import annotations

import json
import os
import threading
import time
import uuid
from pathlib import Path
from typing import Callable

from . import config

PROTOCOL = 1
HELLO_TIMEOUT_S = 5.0
POLL_S = 0.02
MAX_LINE_BYTES = 4 * 1024 * 1024
DEFAULT_QUEUE_TIMEOUT_S = 120.0
DEFAULT_USER_TIMEOUT_S = 240.0
REPLY_MARGIN_S = 2.0

# Request id -> (session pid, tool) of the requests this server sent, so cad_result can filter a final reply by tool.
SENT: dict[str, tuple[int, str]] = {}
_SENT_LOCK = threading.Lock()

Progress = Callable[[str, dict], None]


class BridgeError(Exception):
    """A refusal of the bridge (protocol error code) or of this client (no_session, choose_session, ...)."""

    def __init__(self, code: str, message: str, data: dict | None = None):
        super().__init__(message)
        self.code = code
        self.message = message
        self.data = data or {}

    def __str__(self) -> str:
        return f"{self.code}: {self.message}"


# ---- paths and sessions ---------------------------------------------------------------------------------------

def home() -> Path:
    """%LOCALAPPDATA%\\HvacAiCad, or HVACAI_BRIDGE_HOME (same rule as BridgePaths.Home in the add-in)."""
    over = (os.environ.get("HVACAI_BRIDGE_HOME") or "").strip()
    if over:
        return Path(over).resolve()
    base = os.environ.get("LOCALAPPDATA") or str(Path.home())
    return Path(base) / "HvacAiCad"


def sessions_dir() -> Path:
    return home() / "bridge" / "sessions"


def pid_alive(pid: int) -> bool:
    if not isinstance(pid, int) or pid <= 0:
        return False
    import pywintypes
    import win32api
    import win32con
    import win32process
    try:
        handle = win32api.OpenProcess(win32con.PROCESS_QUERY_LIMITED_INFORMATION, False, pid)
    except pywintypes.error:
        return False
    try:
        return win32process.GetExitCodeProcess(handle) == 259   # STILL_ACTIVE
    finally:
        win32api.CloseHandle(handle)


def read_session_files() -> list[dict]:
    """The session files whose process is alive (unreadable files and dead pids are skipped)."""
    folder = sessions_dir()
    out = []
    if not folder.is_dir():
        return out
    for path in sorted(folder.glob("*.json")):
        try:
            info = json.loads(path.read_text(encoding="utf-8-sig"))
        except (OSError, ValueError):
            continue
        if not isinstance(info, dict) or not pid_alive(info.get("pid")) or not str(info.get("pipe") or "").startswith("\\\\.\\pipe\\"):
            continue
        out.append(info)
    return out


def list_sessions() -> list[dict]:
    """Running CAD sessions that answer hello: {pid, cad, cad_version, drawing, addin_version, protocols, tools, pipe, started}."""
    found = []
    for info in read_session_files():
        incompatible = None
        try:
            with Connection(info["pipe"], HELLO_TIMEOUT_S) as conn:
                hello = conn.hello(HELLO_TIMEOUT_S)
        except BridgeError as exc:
            if exc.code != "version":
                continue
            hello, incompatible = exc.data.get("hello") or {}, exc.message
        except OSError:
            continue
        row = {"pid": info.get("pid"), "cad": hello.get("cad") or info.get("cad"),
               "cad_version": hello.get("cad_version") or info.get("version"),
               "drawing": hello.get("drawing") or "", "addin_version": hello.get("addin_version"),
               "protocols": hello.get("protocols") or [], "tools": hello.get("tools") or [],
               "pipe": info["pipe"], "started": info.get("started")}
        if incompatible:
            row["incompatible"] = incompatible
        found.append(row)
    return found


def describe(session: dict) -> str:
    drawing = session.get("drawing") or "(no drawing)"
    return f"session={session['pid']}: {session.get('cad')} {session.get('cad_version')}, drawing {drawing}"


def pick_session(session: int | None = None, sessions: list[dict] | None = None) -> dict:
    """The session to use: the only one, or the one whose pid is `session`. Never the newest of several."""
    sessions = list_sessions() if sessions is None else sessions
    chosen = _choose(session, sessions)
    if chosen.get("incompatible"):
        raise BridgeError("version", chosen["incompatible"])
    return chosen


def _choose(session: int | None, sessions: list[dict]) -> dict:
    if session is not None:
        for s in sessions:
            if s["pid"] == session:
                return s
        raise BridgeError("no_session", f"Không có phiên CAD nào với session={session} đang bật cầu nối AI. Các phiên đang chạy: "
                          + ("; ".join(describe(s) for s in sessions) if sessions else "không có") + ".")
    if not sessions:
        raise BridgeError("no_session", "Không tìm thấy CAD nào đang bật cầu nối AI. Hãy nhờ người dùng mở bản vẽ trong AutoCAD "
                          "hoặc ZWCAD đã nạp add-in, gõ lệnh HVACAIBRIDGE rồi chọn Start, sau đó gọi lại tool. "
                          "(No CAD session with the AI bridge: ask the user to run HVACAIBRIDGE, Start.)")
    if len(sessions) > 1:
        raise BridgeError("choose_session", f"Có {len(sessions)} phiên CAD đang bật cầu nối AI: "
                          + "; ".join(describe(s) for s in sessions)
                          + ". Hãy HỎI người dùng muốn làm việc trên phiên nào, rồi gọi lại tool với session=<pid>. "
                            "Không tự chọn phiên.", {"sessions": sessions})
    return sessions[0]


# ---- one pipe connection ----------------------------------------------------------------------------------------

class Connection:
    """One connection to a bridge pipe: newline-framed JSON with read timeouts (PeekNamedPipe polling)."""

    def __init__(self, pipe: str, connect_timeout_s: float = HELLO_TIMEOUT_S):
        import pywintypes
        import win32file
        import win32pipe
        self._win32file = win32file
        self._win32pipe = win32pipe
        self._error = pywintypes.error
        self.pipe = pipe
        self._buffer = b""
        deadline = time.monotonic() + connect_timeout_s
        while True:
            try:
                self.handle = win32file.CreateFile(pipe, win32file.GENERIC_READ | win32file.GENERIC_WRITE, 0, None,
                                                   win32file.OPEN_EXISTING, 0, None)
                return
            except pywintypes.error as exc:
                if exc.winerror == 231 and time.monotonic() < deadline:      # ERROR_PIPE_BUSY: both instances taken
                    try:
                        win32pipe.WaitNamedPipe(pipe, 500)
                    except pywintypes.error:
                        time.sleep(0.1)
                    continue
                if exc.winerror == 2:                                        # ERROR_FILE_NOT_FOUND
                    raise BridgeError("no_session", f"The CAD bridge pipe {pipe} is not open (HVACAIBRIDGE stopped?).") from None
                raise BridgeError("failed", f"Cannot connect to {pipe}: {exc.strerror}") from None

    def __enter__(self):
        return self

    def __exit__(self, *exc):
        self.close()
        return False

    def close(self) -> None:
        handle, self.handle = getattr(self, "handle", None), None
        if handle is not None:
            try:
                handle.Close()
            except Exception:  # noqa: BLE001
                pass

    def send(self, message: dict) -> None:
        data = (json.dumps(message, ensure_ascii=False, separators=(",", ":")) + "\n").encode("utf-8")
        if len(data) > MAX_LINE_BYTES:
            raise BridgeError("bad_request", "The request is larger than the 4 MB protocol limit.")
        try:
            self._win32file.WriteFile(self.handle, data)
        except self._error as exc:
            raise BridgeError("failed", f"The CAD bridge closed the connection ({exc.strerror}).") from None

    def read(self, timeout_s: float) -> dict | None:
        """The next reply, or None when nothing arrived within the time. EOF raises BridgeError failed."""
        deadline = time.monotonic() + max(timeout_s, 0.0)
        while True:
            line = self._take_line()
            if line is not None:
                return line
            try:
                _, available, _ = self._win32pipe.PeekNamedPipe(self.handle, 0)
            except self._error as exc:
                raise BridgeError("failed", f"The CAD bridge closed the connection ({exc.strerror}).") from None
            if available:
                _, chunk = self._win32file.ReadFile(self.handle, min(available, 1 << 20))
                self._buffer += chunk
                continue
            if time.monotonic() >= deadline:
                return None
            time.sleep(POLL_S)

    def _take_line(self) -> dict | None:
        while b"\n" in self._buffer:
            raw, self._buffer = self._buffer.split(b"\n", 1)
            text = raw.decode("utf-8", errors="replace").strip().lstrip("\ufeff")
            if text:
                return json.loads(text)
        return None

    def hello(self, timeout_s: float = HELLO_TIMEOUT_S) -> dict:
        self.send({"v": PROTOCOL, "type": "hello"})
        deadline = time.monotonic() + timeout_s
        while True:
            reply = self.read(max(deadline - time.monotonic(), 0.0))
            if reply is None:
                raise BridgeError("failed", "The CAD bridge did not answer hello.")
            if reply.get("type") == "hello":
                if PROTOCOL not in (reply.get("protocols") or []):
                    raise BridgeError("version", "The CAD add-in speaks protocol " + str(reply.get("protocols"))
                                      + ", this server speaks 1: khởi động lại CAD với add-in mới (restart CAD with the "
                                        "new add-in).", {"hello": reply})
                return reply
            if reply.get("type") == "error":
                raise BridgeError(reply.get("code") or "failed", reply.get("message") or "hello failed")


# ---- requests ---------------------------------------------------------------------------------------------------

def _log(entry: dict) -> None:
    try:
        path = config.work_dir() / "bridge.jsonl"
        with open(path, "a", encoding="utf-8") as out:
            out.write(json.dumps(entry, ensure_ascii=False) + "\n")
    except OSError:
        pass


def timeouts() -> tuple[float, float]:
    cfg = config.get_config()
    return (float(cfg.get("bridge_queue_timeout_s") or DEFAULT_QUEUE_TIMEOUT_S),
            float(cfg.get("bridge_user_timeout_s") or DEFAULT_USER_TIMEOUT_S))


def request(session: dict, tool: str, args: dict | None, privacy: str, *, expect_drawing: str | None = None,
            queue_timeout_s: float | None = None, user_timeout_s: float | None = None,
            progress: Progress | None = None, request_id: str | None = None) -> dict:
    """Sends one request and waits for its final reply.

    Returns {"status": "done", "id", "data"} for a result, {"status": "pending", "id"} when the user has not answered
    within user_timeout_s (the request keeps running in CAD; cad_result reads it later). An error reply raises
    BridgeError with its code. `progress(kind, reply)` gets every ack and progress line."""
    q_default, u_default = timeouts()
    queue_timeout_s = q_default if queue_timeout_s is None else queue_timeout_s
    user_timeout_s = u_default if user_timeout_s is None else user_timeout_s
    rid = request_id or uuid.uuid4().hex
    message = {"v": PROTOCOL, "type": "request", "id": rid, "tool": tool, "privacy": privacy,
               "queue_timeout_s": queue_timeout_s, "user_timeout_s": user_timeout_s}
    if args is not None:
        message["args"] = args
    if expect_drawing:
        message["expect_drawing"] = expect_drawing
    with _SENT_LOCK:
        SENT[rid] = (session["pid"], tool)
    t0 = time.monotonic()
    status, answer, stages = "?", None, []
    try:
        with Connection(session["pipe"]) as conn:
            conn.hello()
            conn.send(message)
            # The queue timeout is enforced by CAD (error busy); the user's time starts when the request runs, which
            # this client cannot see, so it waits for both.
            deadline = time.monotonic() + queue_timeout_s + user_timeout_s + REPLY_MARGIN_S
            while True:
                reply = conn.read(max(deadline - time.monotonic(), 0.0))
                if reply is None:
                    status = "pending"
                    return {"status": "pending", "id": rid, "stages": stages}
                if reply.get("id") not in (rid, None):
                    continue
                kind = reply.get("type")
                if kind in ("ack", "progress"):
                    if kind == "progress":
                        stages.append(reply.get("stage"))
                    if progress is not None:
                        progress(kind, reply)
                    continue
                if kind == "result":
                    data = reply.get("data") or {}
                    status, answer = "ok", data.get("answer") if isinstance(data, dict) else None
                    return {"status": "done", "id": rid, "data": data, "stages": stages}
                if kind == "error":
                    status = reply.get("code") or "failed"
                    raise BridgeError(status, reply.get("message") or "", {"id": rid})
    except BridgeError as exc:
        if status == "?":
            status = exc.code
        raise
    finally:
        _log({"time": time.strftime("%Y-%m-%dT%H:%M:%S"), "session": session.get("pid"), "id": rid, "tool": tool,
              "args": args, "privacy": privacy, "status": status, "answer": answer, "stages": stages,
              "duration_s": round(time.monotonic() - t0, 2)})


def result(session: dict, request_id: str, privacy: str) -> dict:
    """cad_result: {"id", "state": queued|running|done|unknown, ...}; for done also "final" (the result or error line)."""
    reply = request(session, "cad_result", {"id": request_id}, privacy, user_timeout_s=10.0, queue_timeout_s=10.0)
    return reply.get("data") or {}


def sent_tool(request_id: str) -> tuple[int, str] | None:
    with _SENT_LOCK:
        return SENT.get(request_id)
