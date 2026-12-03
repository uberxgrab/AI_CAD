"""Writes the host folder for Claude Code and OpenAI Codex (docs/AI_HOSTS_PLAN.md). Called by setup-ai-hosts.ps1.

The brief (CLAUDE.md / AGENTS.md) is generated from mcp_server.py (hvac_assistant prompt + server instructions);
the server entry comes from the repo's .mcp.json. Idempotent: a file is rewritten only when its content changes.
"""
from __future__ import annotations

import argparse
import json
import sys
import time
import tomllib
from pathlib import Path

HERE = Path(__file__).resolve().parent
REPO = HERE.parent
sys.path.insert(0, str(REPO))

SERVER = "hvac-cad"
TOOL_TIMEOUT_SEC = 600  # CAD tools that wait for the user (review window, Save dialog, picks)


def server_entry() -> dict:
    """The repo's own .mcp.json entry (the reference); its paths must exist."""
    entry = json.loads((REPO / ".mcp.json").read_text(encoding="utf-8"))["mcpServers"][SERVER]
    for p in [entry["command"], *entry["args"]]:
        if not Path(p).exists():
            raise FileNotFoundError(f".mcp.json points to a missing path: {p} (repo moved? edit .mcp.json)")
    return entry


def brief() -> str:
    """Vietnamese host brief: header + the server prompt (hvac_assistant); the server instructions reach the host through MCP itself."""
    import mcp_server
    header = (HERE / "brief_header.md").read_text(encoding="utf-8").format(
        repo=REPO, guide=REPO / "docs" / "AI_BRIDGE_GUIDE.md")
    return (header + "## Hướng dẫn từng bước (prompt hvac_assistant của server)\n\n" + mcp_server.hvac_assistant()
            + "\n")


def write_if_changed(path: Path, text: str) -> bool:
    if path.exists() and path.read_text(encoding="utf-8") == text:
        return False
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(text, encoding="utf-8", newline="\n")
    return True


def toml_block(entry: dict) -> str:
    q = lambda s: "'" + s + "'"  # literal strings: no escaping of backslashes
    return (f"[mcp_servers.{SERVER}]\n"
            f"command = {q(entry['command'])}\n"
            f"args = [{', '.join(q(a) for a in entry['args'])}]\n"
            f"startup_timeout_sec = 60\n"
            f"tool_timeout_sec = {TOOL_TIMEOUT_SEC}\n")


def merge_toml(old: str, block: str) -> str:
    """Replace the [mcp_servers.hvac-cad] table (and its sub-tables) in `old`, or append it; nothing else changes."""
    head, sub = f"[mcp_servers.{SERVER}]", f"[mcp_servers.{SERVER}."
    out, skipping, replaced = [], False, False
    for line in old.splitlines(keepends=True):
        s = line.strip()
        if s.startswith("["):
            skipping = s == head or s.startswith(sub)
            if s == head and not replaced:
                out.append(block + "\n")
                replaced = True
        if not skipping:
            out.append(line)
    text = "".join(out)
    if not replaced:
        text = text + ("" if not text or text.endswith("\n\n") else "\n" if text.endswith("\n") else "\n\n") + block
    return text.rstrip("\n") + "\n"


def write_codex_config(path: Path, entry: dict) -> str:
    """Merge the block into config.toml; backup first, only when something changes. Returns a status line."""
    old = path.read_text(encoding="utf-8") if path.exists() else ""
    new = merge_toml(old, toml_block(entry))
    tomllib.loads(new)  # never write a file that does not parse
    if new == old:
        return f"codex config unchanged: {path}"
    backup = ""
    if path.exists():
        bak = path.with_name(f"{path.name}.bak-{time.strftime('%Y%m%d-%H%M%S')}")
        bak.write_text(old, encoding="utf-8", newline="\n")
        backup = f" (backup {bak.name})"
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(new, encoding="utf-8", newline="\n")
    return f"codex config written: {path}{backup}"


def setup_claude(target: Path, entry: dict, text: str) -> list[str]:
    mcp = {"mcpServers": {SERVER: entry}}
    files = {
        "CLAUDE.md": text,
        ".mcp.json": json.dumps(mcp, indent=2, ensure_ascii=False) + "\n",
        ".claude/settings.json": (HERE / "claude_settings.json").read_text(encoding="utf-8"),
        ".claude/commands/hvac.md": (HERE / "hvac_command.md").read_text(encoding="utf-8"),
    }
    return [f"{'wrote' if write_if_changed(target / n, t) else 'unchanged'} {target / n}" for n, t in files.items()]


def setup_codex(target: Path, entry: dict, text: str, codex_config: Path | None) -> list[str]:
    files = {"AGENTS.md": text, ".codex/config.toml": (HERE / "codex_project.toml").read_text(encoding="utf-8")}
    msgs = [f"{'wrote' if write_if_changed(target / n, t) else 'unchanged'} {target / n}" for n, t in files.items()]
    block = toml_block(entry)
    if codex_config is None:
        msgs.append(f"codex config NOT written (pass -WriteCodexConfig). Block for {Path.home() / '.codex' / 'config.toml'}:\n{block}")
    else:
        msgs.append(write_codex_config(codex_config, entry))
    return msgs


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--target", required=True, type=Path)
    ap.add_argument("--claude", action="store_true")
    ap.add_argument("--codex", action="store_true")
    ap.add_argument("--write-codex-config", action="store_true")
    ap.add_argument("--codex-config", type=Path, default=None, help="default: ~/.codex/config.toml")
    a = ap.parse_args()
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(encoding="utf-8")
    entry, text = server_entry(), brief()
    a.target.mkdir(parents=True, exist_ok=True)
    msgs: list[str] = []
    if a.claude:
        msgs += setup_claude(a.target, entry, text)
    if a.codex:
        cfg = (a.codex_config or Path.home() / ".codex" / "config.toml") if a.write_codex_config else None
        msgs += setup_codex(a.target, entry, text, cfg)
    print("\n".join(msgs))
    return 0


if __name__ == "__main__":
    sys.exit(main())
