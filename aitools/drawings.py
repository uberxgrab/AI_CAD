"""Find drawings, convert DWG copies to DXF with accoreconsole, cache the results.

Source files are never written to or modified: a DWG is copied into the work
folder first, and caches (DXF, overview JSON) live in the work folder, keyed by
path + size + mtime of the source.
"""
from __future__ import annotations

import hashlib
import json
import os
import re
import shutil
import subprocess
import time
from pathlib import Path
from typing import Callable

import arch_extract as ax

from . import config

Converter = Callable[[Path, Path], None]   # (source dwg, output dxf) -> None, raises on failure
Progress = Callable[[float, str], None]    # (fraction done 0..1, message) -> None
_DOC_CACHE: dict = {}

ACAD_ROOT = Path(r"C:\Program Files\Autodesk")   # fallback: <root>\AutoCAD <year>\accoreconsole.exe
ACAD_REG_KEY = r"SOFTWARE\Autodesk\AutoCAD"
# Release key -> year. R24.0 and R24.3 checked in the registry of this machine (2021, 2024);
# the others are Autodesk's published numbering (R25.1 = 2026 not seen on a machine yet).
# The ProductName value ("AutoCAD 2024 - English") wins when it names a year.
RELEASE_YEARS = {"R23.0": "2019", "R23.1": "2020", "R24.0": "2021", "R24.1": "2022",
                 "R24.2": "2023", "R24.3": "2024", "R25.0": "2025", "R25.1": "2026"}
ACCORE_TICK_S = 5.0   # how often a running accoreconsole reports progress


def no_progress(fraction: float, message: str) -> None:
    pass


def scaled(progress: Progress | None, lo: float, hi: float) -> Progress:
    """`progress` for one stage: the stage's 0..1 is mapped onto lo..hi of the whole."""
    if progress is None:
        return no_progress
    return lambda fraction, message: progress(lo + (hi - lo) * min(max(fraction, 0.0), 1.0), message)


def cache_key(path: Path) -> str:
    st = path.stat()
    raw = f"{path.resolve()}|{st.st_size}|{st.st_mtime_ns}"
    return hashlib.sha1(raw.encode("utf-8")).hexdigest()[:12]


def _ascii_stem(path: Path) -> str:
    return re.sub(r"[^A-Za-z0-9]+", "_", path.stem).strip("_")[:30] or "drawing"


def cache_dir(path: Path) -> Path:
    return config.work_dir() / "cache" / f"{_ascii_stem(path)}_{cache_key(path)}"


def converted_dxf_path(path: Path) -> Path:
    return cache_dir(path) / "drawing.dxf"


def dxf_is_complete(path: Path) -> bool:
    try:
        with open(path, "rb") as fh:
            fh.seek(0, 2)
            fh.seek(max(0, fh.tell() - 200))
            return fh.read().strip().endswith(b"EOF")
    except OSError:
        return False


def _drawing_files() -> list[Path]:
    seen, out = set(), []
    for folder in config.drawing_dirs():
        if not folder.is_dir():
            continue
        for p in sorted(folder.iterdir()):
            if p.is_file() and p.suffix.lower() in (".dwg", ".dxf") and p not in seen:
                seen.add(p)
                out.append(p)
    return out


def list_drawings() -> list[dict]:
    """DWG/DXF files in the configured folders (file names only, no folders)."""
    rows = []
    for p in _drawing_files():
        row = {"name": p.name, "type": p.suffix.lower().lstrip("."),
               "size_mb": round(p.stat().st_size / 1e6, 2)}
        if p.suffix.lower() == ".dwg":
            row["converted"] = dxf_is_complete(converted_dxf_path(p))
        rows.append(row)
    return rows


def find_drawing(name_or_path: str) -> Path:
    p = Path(name_or_path)
    if p.is_file():
        return p
    wanted = p.name.casefold()
    files = _drawing_files()
    for f in files:
        if f.name.casefold() == wanted:
            return f
    stems = [f for f in files if f.stem.casefold() == wanted or f.stem.casefold() == Path(wanted).stem]
    if len(stems) == 1:
        return stems[0]
    if len(stems) > 1:
        raise FileNotFoundError(f"{name_or_path!r} is ambiguous: {[f.name for f in stems]}")
    raise FileNotFoundError(f"Drawing {name_or_path!r} not found. Use list_drawings for the names.")


# ---------------------------------------------------------------- conversion


def _release_year(release: str, product_name: str | None) -> str | None:
    found = re.search(r"\b(20\d\d)\b", product_name or "")
    return found.group(1) if found else RELEASE_YEARS.get(release.upper())


def registry_installs() -> list[tuple[str, Path]]:
    """(year, install folder) of every AutoCAD product under HKLM\\SOFTWARE\\Autodesk\\AutoCAD
    \\R<ver>\\ACAD-<id>:<lang> (value AcadLocation), read-only. HKCR AutoCAD.Application.* is
    not used: it keeps stale entries of uninstalled versions."""
    try:
        import winreg
    except ImportError:   # not Windows
        return []

    def subkeys(key) -> list[str]:
        names, i = [], 0
        while True:
            try:
                names.append(winreg.EnumKey(key, i))
            except OSError:
                return names
            i += 1

    def value(key, name: str):
        try:
            return winreg.QueryValueEx(key, name)[0]
        except OSError:
            return None

    access = winreg.KEY_READ | getattr(winreg, "KEY_WOW64_64KEY", 0)
    out = []
    try:
        root = winreg.OpenKey(winreg.HKEY_LOCAL_MACHINE, ACAD_REG_KEY, 0, access)
    except OSError:
        return []
    with root:
        for release in subkeys(root):
            try:
                rel_key = winreg.OpenKey(root, release, 0, access)
            except OSError:
                continue
            with rel_key:
                for product in subkeys(rel_key):
                    if not product.upper().startswith("ACAD-"):
                        continue
                    try:
                        with winreg.OpenKey(rel_key, product, 0, access) as key:
                            location, name = value(key, "AcadLocation"), value(key, "ProductName")
                    except OSError:
                        continue
                    year = _release_year(release, name if isinstance(name, str) else None)
                    if isinstance(location, str) and location.strip() and year:
                        out.append((year, Path(location.strip())))
    return out


def find_accoreconsole() -> list[Path]:
    """accoreconsole.exe of each installed AutoCAD: the years of `acad_order` first in that
    order, then any other installed version, newest first. Installs come from the registry,
    with <ACAD_ROOT>\\AutoCAD <year> as the fallback for the acad_order years."""
    order = [str(y) for y in config.get_config()["acad_order"]]
    found: dict[str, list[Path]] = {}
    for year, folder in registry_installs():
        found.setdefault(year, []).append(folder / "accoreconsole.exe")
    for year in order:
        found.setdefault(year, []).append(ACAD_ROOT / f"AutoCAD {year}" / "accoreconsole.exe")
    out, seen = [], set()
    for year in order + sorted((y for y in found if y not in order), reverse=True):
        for exe in found.get(year, []):
            key = os.path.normcase(os.path.normpath(str(exe)))
            if key not in seen and exe.is_file():
                seen.add(key)
                out.append(exe)
    return out


def _run_accore(args: list[str], timeout: float, progress: Progress) -> None:
    """Run accoreconsole, reporting every ACCORE_TICK_S; kill it after `timeout` seconds."""
    proc = subprocess.Popen(args, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    t0 = time.monotonic()
    while True:
        try:
            proc.wait(timeout=ACCORE_TICK_S)
            return
        except subprocess.TimeoutExpired:
            elapsed = time.monotonic() - t0
            if elapsed >= timeout:
                proc.kill()
                proc.wait()
                raise
            # creeps toward 1 and always increases, as MCP progress must
            progress(elapsed / (elapsed + 120.0), f"accoreconsole running ({elapsed:.0f} s)")


def accore_converter(timeout: float | None = None, progress: Progress | None = None) -> Converter:
    """Converter using accoreconsole (/isolate keeps the user's registry untouched)."""
    timeout = timeout or config.get_config()["convert_timeout_s"]
    progress = progress or no_progress

    def convert(src: Path, out: Path) -> None:
        exes = find_accoreconsole()
        if not exes:
            raise RuntimeError("No accoreconsole.exe found (registry HKLM\\" + ACAD_REG_KEY
                               + " or AutoCAD folders of acad_order).")
        errors = []
        for exe in exes:
            work = out.parent / "acad"
            if work.exists():
                shutil.rmtree(work, ignore_errors=True)
            (work / "iso").mkdir(parents=True)
            copy = work / "src.dwg"
            progress(0.0, f"copying the DWG for {exe.parent.name}")
            shutil.copyfile(src, copy)
            script = work / "run.scr"
            script.write_text("\n".join(["_.AUDIT", "_Y", "_.DXFOUT", f'"{out}"', "_V", "2013", "16",
                                         "_.QUIT", "_Y", ""]), encoding="ascii")
            if out.exists():
                out.unlink()
            progress(0.05, f"accoreconsole {exe.parent.name} started (AUDIT + DXFOUT)")
            try:
                _run_accore([str(exe), "/isolate", "hvacai", str(work / "iso"), "/i", str(copy),
                             "/s", str(script), "/l", "en-US"], timeout, scaled(progress, 0.05, 0.95))
            except subprocess.TimeoutExpired:
                errors.append(f"{exe.parent.name}: timed out after {timeout:.0f} s")
                continue
            finally:
                shutil.rmtree(work, ignore_errors=True)
            if out.is_file() and dxf_is_complete(out):
                progress(1.0, f"DXF written by {exe.parent.name}")
                return
            errors.append(f"{exe.parent.name}: no complete DXF produced")
        raise RuntimeError("DWG to DXF conversion failed (" + "; ".join(errors) + ")")

    return convert


def convert_dwg(name_or_path: str, converter: Converter | None = None,
                progress: Progress | None = None) -> dict:
    """Copy a DWG, convert it to DXF (cached by path+size+mtime), return the DXF path.
    `progress` gets the conversion stages (a custom `converter` reports nothing itself)."""
    progress = progress or no_progress
    src = find_drawing(name_or_path)
    if src.suffix.lower() == ".dxf":
        progress(1.0, "already a DXF")
        return {"name": src.name, "dxf": str(src), "cached": True, "elapsed_s": 0.0,
                "size_mb": round(src.stat().st_size / 1e6, 2), "note": "already a DXF"}
    target = converted_dxf_path(src)
    if dxf_is_complete(target):
        progress(1.0, "converted DXF found in the cache")
        return {"name": src.name, "dxf": str(target), "cached": True, "elapsed_s": 0.0,
                "size_mb": round(target.stat().st_size / 1e6, 2)}
    target.parent.mkdir(parents=True, exist_ok=True)
    tmp = target.parent / "converting.dxf"
    t0 = time.perf_counter()
    progress(0.0, f"converting a copy of {src.name} ({src.stat().st_size / 1e6:.1f} MB)")
    (converter or accore_converter(progress=scaled(progress, 0.0, 0.98)))(src, tmp)
    if not dxf_is_complete(tmp):
        raise RuntimeError("Converter did not produce a complete DXF.")
    tmp.replace(target)
    (target.parent / "meta.json").write_text(
        json.dumps({"source_name": src.name, "source_size": src.stat().st_size}), encoding="utf-8")
    progress(1.0, "DXF cached")
    return {"name": src.name, "dxf": str(target), "cached": False,
            "elapsed_s": round(time.perf_counter() - t0, 1),
            "size_mb": round(target.stat().st_size / 1e6, 2)}


def resolve_dxf(drawing: str, converter: Converter | None = None,
                progress: Progress | None = None) -> Path:
    """A DXF path or a drawing name (DWG converted on demand) -> DXF file path."""
    p = Path(drawing)
    if p.is_file() and p.suffix.lower() == ".dxf":
        return p
    return Path(convert_dwg(drawing, converter, progress)["dxf"])


def load_doc(dxf: Path):
    """Parsed ezdxf document, one-slot cache (big drawings take a minute to parse)."""
    key = (str(dxf.resolve()), dxf.stat().st_size, dxf.stat().st_mtime_ns)
    if _DOC_CACHE.get("key") != key:
        _DOC_CACHE.clear()
        _DOC_CACHE["doc"] = ax.load_drawing(dxf)
        _DOC_CACHE["key"] = key
    return _DOC_CACHE["doc"]
