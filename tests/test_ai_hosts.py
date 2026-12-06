"""Tests of the AI host folder generator (hosts/setup_hosts.py, hosts/setup-ai-hosts.ps1; docs/AI_HOSTS_PLAN.md).

The script runs for real into a folder under .tmp_test_runs with USERPROFILE pointing there too, so the user's
~/.codex/config.toml is never touched.
"""
from __future__ import annotations

import json
import os
import shutil
import subprocess
import sys
import tomllib
import unittest
from pathlib import Path

REPO = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(REPO))
sys.path.insert(0, str(REPO / "hosts"))

import mcp_server  # noqa: E402
import setup_hosts  # noqa: E402

RUN = REPO / ".tmp_test_runs" / "ai_hosts"
SCRIPT = REPO / "hosts" / "setup-ai-hosts.ps1"
EXISTING_TOML = "model = 'x'\n\n[mcp_servers.other]\ncommand = 'o'\n\n[mcp_servers.hvac-cad]\ncommand = 'old'\n\n[tools]\nweb = true\n"


def _run(target: Path, home: Path, *flags: str) -> subprocess.CompletedProcess:
    env = dict(os.environ, USERPROFILE=str(home))
    return subprocess.run(["powershell", "-NoProfile", "-File", str(SCRIPT), "-Target", str(target), *flags],
                          capture_output=True, text=True, encoding="utf-8", env=env, timeout=120)


class AiHostsTests(unittest.TestCase):
    def setUp(self) -> None:
        shutil.rmtree(RUN, ignore_errors=True)
        self.target, self.home = RUN / "host", RUN / "home"
        self.home.mkdir(parents=True)

    def test_claude_part(self) -> None:
        r = _run(self.target, self.home, "-Claude")
        self.assertEqual(r.returncode, 0, r.stderr + r.stdout)
        settings = json.loads((self.target / ".claude" / "settings.json").read_text(encoding="utf-8"))
        for tool in ("Edit", "Write", "Bash", "NotebookEdit"):
            self.assertIn(tool, settings["permissions"]["deny"])
        self.assertIn("mcp__hvac-cad__cad_result", settings["permissions"]["allow"])
        self.assertIn("mcp__hvac-cad__review_read", settings["permissions"]["allow"])  # read only (plan P1)
        self.assertNotIn("mcp__hvac-cad__review_edit", settings["permissions"]["allow"])
        self.assertNotIn("mcp__hvac-cad__export_boq", settings["permissions"]["allow"])
        mcp = json.loads((self.target / ".mcp.json").read_text(encoding="utf-8"))["mcpServers"]["hvac-cad"]
        for p in [mcp["command"], *mcp["args"]]:
            self.assertTrue(Path(p).exists(), p)
        self.assertEqual(mcp, setup_hosts.server_entry())
        self.assertTrue((self.target / ".claude" / "commands" / "hvac.md").exists())
        brief = (self.target / "CLAUDE.md").read_text(encoding="utf-8")
        self.assertIn(mcp_server.hvac_assistant(), brief)
        self.assertIn("row_facing (same | face | back", brief)   # plan F3 (docs/UNIT_FACING_PLAN.md)
        self.assertLess(len(brief.encode("utf-8")), 14000)  # short host brief
        self.assertFalse((self.target / "AGENTS.md").exists())
        self.assertFalse((self.home / ".codex").exists())

    def test_rerun_changes_nothing(self) -> None:
        _run(self.target, self.home, "-Claude", "-Codex")
        before = {p: p.stat().st_mtime_ns for p in self.target.rglob("*") if p.is_file()}
        r = _run(self.target, self.home, "-Claude", "-Codex")
        self.assertEqual(r.returncode, 0, r.stderr)
        self.assertEqual(before, {p: p.stat().st_mtime_ns for p in self.target.rglob("*") if p.is_file()})
        self.assertEqual(tomllib.loads((self.target / ".codex" / "config.toml").read_text(encoding="utf-8"))["sandbox_mode"],
                         "read-only")
        self.assertEqual((self.target / "AGENTS.md").read_text(encoding="utf-8"),
                         (self.target / "CLAUDE.md").read_text(encoding="utf-8"))

    def test_codex_without_flag_does_not_write_config(self) -> None:
        r = _run(self.target, self.home, "-Codex")
        self.assertEqual(r.returncode, 0, r.stderr)
        self.assertIn("[mcp_servers.hvac-cad]", r.stdout)
        self.assertFalse((self.home / ".codex").exists())

    def test_codex_config_merge_is_idempotent_with_backup(self) -> None:
        cfg = self.home / ".codex" / "config.toml"
        cfg.parent.mkdir()
        cfg.write_text(EXISTING_TOML, encoding="utf-8")
        self.assertEqual(_run(self.target, self.home, "-Codex", "-WriteCodexConfig").returncode, 0)
        data = tomllib.loads(cfg.read_text(encoding="utf-8"))
        entry = setup_hosts.server_entry()
        srv = data["mcp_servers"]["hvac-cad"]
        self.assertEqual((srv["command"], srv["args"]), (entry["command"], entry["args"]))
        self.assertGreaterEqual(srv["tool_timeout_sec"], 600)
        self.assertEqual(data["mcp_servers"]["other"], {"command": "o"})  # the rest is kept
        self.assertEqual((data["model"], data["tools"]), ("x", {"web": True}))
        backups = list(cfg.parent.glob("config.toml.bak-*"))
        self.assertEqual(len(backups), 1)
        self.assertEqual(backups[0].read_text(encoding="utf-8"), EXISTING_TOML)
        merged = cfg.read_text(encoding="utf-8")
        self.assertEqual(_run(self.target, self.home, "-Codex", "-WriteCodexConfig").returncode, 0)
        self.assertEqual(cfg.read_text(encoding="utf-8"), merged)
        self.assertEqual(len(list(cfg.parent.glob("config.toml.bak-*"))), 1)  # unchanged: no second backup

    def test_merge_appends_when_absent_and_creates_file(self) -> None:
        block = setup_hosts.toml_block(setup_hosts.server_entry())
        appended = setup_hosts.merge_toml("model = 'x'\n", block)
        self.assertEqual(tomllib.loads(appended)["model"], "x")
        self.assertIn("hvac-cad", tomllib.loads(appended)["mcp_servers"])
        self.assertEqual(setup_hosts.merge_toml(appended, block), appended)
        cfg = self.home / "new" / "config.toml"
        setup_hosts.write_codex_config(cfg, setup_hosts.server_entry())
        self.assertIn("hvac-cad", tomllib.loads(cfg.read_text(encoding="utf-8"))["mcp_servers"])


if __name__ == "__main__":
    unittest.main()
