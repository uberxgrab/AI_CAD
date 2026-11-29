import json
import os
import shutil
import subprocess
import sys
import unittest
import uuid
from pathlib import Path

from cad_addin.python_bridge import ADDIN_DLL, cad_addin_status


class PythonBridgeTests(unittest.TestCase):
    def setUp(self) -> None:
        self.root = Path.cwd() / ".tmp_test_runs" / f"bridge_{uuid.uuid4().hex}"
        self.root.mkdir(parents=True)
        self.addCleanup(shutil.rmtree, self.root, ignore_errors=True)

    def _make_dll(self, *parts: str, mtime: float) -> Path:
        folder = self.root.joinpath("cad_addin", *parts)
        folder.mkdir(parents=True)
        dll = folder / ADDIN_DLL
        dll.write_bytes(b"MZ")
        os.utime(dll, (mtime, mtime))
        return dll

    def test_status_without_builds_reports_none(self) -> None:
        status = cad_addin_status(self.root)
        self.assertIsNone(status["built_addin"])
        self.assertIsNone(status["built_addin_zwcad"])
        self.assertEqual(len(status["addin_builds"]), 3)
        self.assertTrue(all(not b["exists"] and b["modified"] is None for b in status["addin_builds"]))
        self.assertNotIn("objectarx_sdk", status)

    def test_status_picks_newest_autocad_build_and_zwcad_build(self) -> None:
        older = self._make_dll("bin", "Debug", "net48", mtime=1_700_000_000)
        newer = self._make_dll("bin", "x64", "Debug", "net48", mtime=1_800_000_000)
        zw = self._make_dll("bin", "Zw", "Debug", "net48", mtime=1_750_000_000)
        status = cad_addin_status(self.root)
        self.assertEqual(status["built_addin"], str(newer))
        self.assertEqual(status["built_addin_zwcad"], str(zw))
        by_path = {b["path"]: b for b in status["addin_builds"]}
        self.assertTrue(by_path[str(older)]["exists"])
        self.assertIsNotNone(by_path[str(older)]["modified"])

    def test_cli_cad_status_prints_json(self) -> None:
        result = subprocess.run(
            [sys.executable, "main.py", "--cad-status"],
            capture_output=True,
            text=True,
            check=True,
        )
        status = json.loads(result.stdout)
        self.assertIn("addin_builds", status)
        self.assertIn("built_addin", status)


if __name__ == "__main__":
    unittest.main()
