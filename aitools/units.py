"""Unit families and the room-type assembly profiles for the MCP tools (docs/UNIT_FAMILIES_PLAN.md, step U5).

Python side only (no CAD needed): the family names of the add-in's catalog (UnitCatalog.AllFamilies, checked against the C#
source by tests/test_aitools.py), the per-room options of propose_units / propose_load_units, and the read / edit of
unit_profiles.json (room type -> family, variant, flex_mm, offset_mm) that the add-in reads for ducted and packaged units.
The file keeps its one-line-per-profile layout when it is written back.
"""
from __future__ import annotations

import json
import re
from pathlib import Path

PROFILES_PATH = Path(__file__).resolve().parent.parent / "unit_profiles.json"

# UnitCatalog.AllFamilies of cad_addin/src/UnitPlacementCore.cs, VRV first (the cassette is the default family).
FAMILY_NAMES = ("FCU-CAS", "FCU-WALL", "FCU-DUCT", "IU-CAS", "IU-WALL", "IU-DUCT", "IU-AP-TRAN", "IU-TU-DUNG", "IDU")
MIN_FLEX_MM = 300.0
MAX_FLEX_MM = 3000.0
MAX_OFFSET_MM = 5000.0
_VARIANT = re.compile(r"^[0-9]{1,2}[a-z]?$")
_FIELDS = ("family", "variant", "flex_mm", "offset_mm")


class UnitsError(ValueError):
    """A refused value; the text says what is allowed."""


def family_name(value, what: str = "family") -> str:
    """The catalog name of a family (case-insensitive), or UnitsError listing the names."""
    text = str(value).strip() if value is not None else ""
    for name in FAMILY_NAMES:
        if name.lower() == text.lower():
            return name
    raise UnitsError(f"{what} must be one of {', '.join(FAMILY_NAMES)}.")


def _number(value, what: str, low: float, high: float) -> float:
    try:
        number = float(value)
    except (TypeError, ValueError):
        raise UnitsError(f"{what} must be a number between {low:g} and {high:g}.") from None
    if not (low <= number <= high):
        raise UnitsError(f"{what} must be between {low:g} and {high:g}.")
    return number


def variant_id(value, what: str = "variant") -> str:
    text = str(value).strip() if value is not None else ""
    if not _VARIANT.match(text):
        raise UnitsError(f"{what} must be the id of an assembly: the number of supply diffusers, with a letter for a second "
                         "sample (1, 2, 4, 1b).")
    return text


def room_options(rooms) -> list[dict] | None:
    """[{room, family?, variant?, flex_mm?}] -> the add-in's `rooms` (a family name of the catalog, flex 300-3000 mm)."""
    if rooms is None:
        return None
    if not isinstance(rooms, (list, tuple)) or len(rooms) > 500:
        raise UnitsError("rooms must be a list of {room, family, variant, flex_mm} (at most 500).")
    rows, seen = [], set()
    for i, item in enumerate(rooms):
        at = f"rooms[{i}]"
        if not isinstance(item, dict) or not str(item.get("room") or "").strip():
            raise UnitsError(f"{at} needs room: the room id.")
        room = str(item["room"]).strip()
        if room.lower() in seen:
            raise UnitsError(f"{at}: the room {room} is named twice.")
        seen.add(room.lower())
        row: dict = {"room": room}
        if item.get("family") is not None:
            row["family"] = family_name(item["family"], f"{at}.family")
        if item.get("variant") is not None:
            row["variant"] = variant_id(item["variant"], f"{at}.variant")
        if item.get("flex_mm") is not None:
            row["flex_mm"] = _number(item["flex_mm"], f"{at}.flex_mm", MIN_FLEX_MM, MAX_FLEX_MM)
        if len(row) == 1:
            raise UnitsError(f"{at} needs family, variant or flex_mm.")
        rows.append(row)
    return rows


# ---- unit_profiles.json ------------------------------------------------------------------------------------------------

def _read() -> dict:
    return json.loads(PROFILES_PATH.read_text(encoding="utf-8"))


def _dump_profile(profile: dict) -> str:
    return json.dumps(profile, ensure_ascii=False, separators=(", ", ": "))


def serialize(data: dict) -> str:
    """The file's own layout: version, note, max_flex_mm, then one line per room type (what `_write` writes back)."""
    lines = ["{"]
    for key, value in data.items():
        if key == "profiles":
            continue
        lines.append(f" {json.dumps(key)}: {json.dumps(value, ensure_ascii=False)},")
    lines.append(' "profiles": {')
    items = [f'  {json.dumps(k)}: {_dump_profile(v)}' for k, v in data["profiles"].items()]
    lines.append(",\n".join(items))
    lines.extend([" }", "}"])
    return "\n".join(lines) + "\n"


def _write(data: dict) -> None:
    PROFILES_PATH.write_text(serialize(data), encoding="utf-8", newline="\n")


def _row(key: str, profile: dict) -> dict:
    return {"room_type": key, **{k: profile.get(k) for k in ("label_vi",) + _FIELDS}}


def get_profiles() -> dict:
    data = _read()
    return {"file": PROFILES_PATH.name, "max_flex_mm": data.get("max_flex_mm", MAX_FLEX_MM),
            "families": list(FAMILY_NAMES),
            "room_types": [_row(k, v) for k, v in data["profiles"].items()]}


def set_profile(room_type: str, family=None, variant=None, flex_mm=None, offset_mm=None) -> dict:
    """Edits one room type of unit_profiles.json: the given fields only. Known room types (the file's keys), a catalog
    family, a variant id, flex_mm 300 to max_flex_mm (3000), offset_mm 0-5000. Nothing is written when a value is refused."""
    data = _read()
    key = str(room_type or "").strip().lower()
    profiles = data["profiles"]
    if key not in profiles:
        raise UnitsError(f"room_type must be one of {', '.join(profiles)}.")
    if family is None and variant is None and flex_mm is None and offset_mm is None:
        raise UnitsError("Pass at least one of family, variant, flex_mm, offset_mm.")
    new = dict(profiles[key])
    if family is not None:
        new["family"] = family_name(family)
    if variant is not None:
        new["variant"] = variant_id(variant)
    if flex_mm is not None:
        new["flex_mm"] = _number(flex_mm, "flex_mm", MIN_FLEX_MM, float(data.get("max_flex_mm", MAX_FLEX_MM)))
    if offset_mm is not None:
        new["offset_mm"] = _number(offset_mm, "offset_mm", 0, MAX_OFFSET_MM)
    for name in ("flex_mm", "offset_mm"):
        if isinstance(new.get(name), float) and new[name] == int(new[name]):
            new[name] = int(new[name])
    before = _row(key, profiles[key])
    profiles[key] = new
    _write(data)
    return {"file": PROFILES_PATH.name, "before": before, "after": _row(key, new),
            "changed": [k for k in _FIELDS if before.get(k) != new.get(k)]}
