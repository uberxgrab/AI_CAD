"""Read-only discovery utilities for exposing CAD add-in state in HVAC AI.

Nothing here loads, launches or registers anything: it only looks at files.
"""

from __future__ import annotations

import os
from datetime import datetime
from pathlib import Path

ADDIN_DLL = "HvacAiCadAddin.dll"

# Output folders of the managed add-in builds, relative to cad_addin/.
# The x64 build (-p:Platform=x64) and the build without a platform write to different
# folders; start.scr NETLOADs bin\x64\Debug\net48 (since 2026-11-30), but an old build
# without a platform may still sit in bin\Debug\net48, so both are reported.
BUILD_OUTPUTS: tuple[tuple[str, str, Path], ...] = (
    ("autocad", "Debug x64", Path("bin") / "x64" / "Debug" / "net48"),
    ("autocad", "Debug (no platform)", Path("bin") / "Debug" / "net48"),
    ("zwcad", "Debug ZWCAD 2026", Path("bin") / "Zw" / "Debug" / "net48"),
)


def _build_info(addin_dir: Path, cad: str, label: str, folder: Path) -> dict[str, object]:
    path = addin_dir / folder / ADDIN_DLL
    exists = path.is_file()
    modified = None
    if exists:
        modified = datetime.fromtimestamp(path.stat().st_mtime).isoformat(timespec="seconds")
    return {"cad": cad, "build": label, "path": str(path), "exists": exists, "modified": modified}


def _newest(builds: list[dict[str, object]], cad: str) -> str | None:
    found = [b for b in builds if b["cad"] == cad and b["exists"]]
    if not found:
        return None
    return str(max(found, key=lambda b: str(b["modified"]))["path"])


def cad_addin_status(project_root: Path | None = None) -> dict[str, object]:
    """Return add-in build and CAD installation information without touching any CAD."""
    root = project_root or Path(__file__).resolve().parent.parent
    addin_dir = root / "cad_addin"
    builds = [_build_info(addin_dir, cad, label, folder) for cad, label, folder in BUILD_OUTPUTS]
    program_files = Path(os.environ.get("ProgramFiles", r"C:\Program Files"))
    autocad_roots = sorted(program_files.glob("Autodesk/AutoCAD*"))
    return {
        "addin_source": str(addin_dir),
        "built_addin": _newest(builds, "autocad"),
        "built_addin_zwcad": _newest(builds, "zwcad"),
        "addin_builds": builds,
        # Only folders with acad.exe (skips e.g. "AutoCAD Activity Insights").
        "autocad_installations": [str(path) for path in autocad_roots if (path / "acad.exe").is_file()],
    }
