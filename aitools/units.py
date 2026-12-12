"""Unit families and the room-type assembly profiles for the MCP tools (docs/UNIT_FAMILIES_PLAN.md, step U5).

Python side only (no CAD needed): the family names of the add-in's catalog (UnitCatalog.AllFamilies, checked against the C#
source by tests/test_aitools.py), the per-room options of propose_units / propose_load_units, and the read / edit of
unit_profiles.json (room type -> family, variant, flex_mm, offset_mm, reach_mm) that the add-in reads for ducted and packaged units.
The file keeps its one-line-per-profile layout when it is written back.
"""
from __future__ import annotations

import json
import re
from pathlib import Path

PROFILES_PATH = Path(__file__).resolve().parent.parent / "unit_profiles.json"

# UnitCatalog.AllFamilies of cad_addin/src/UnitPlacementCore.cs, VRV first (the cassette is the default family).
FAMILY_NAMES = ("FCU-CAS", "FCU-WALL", "FCU-DUCT", "FCU-CES", "IU-CAS", "IU-WALL", "IU-DUCT", "IU-AP-TRAN", "IU-TU-DUNG", "IDU")
MIN_FLEX_MM = 300.0
MAX_FLEX_MM = 3000.0
MAX_OFFSET_MM = 5000.0
MIN_REACH_MM = 300.0     # plan P3: unit to the supply diffusers (AssemblyLibrary.MinReachMm / MaxReachMm); 0 in a profile: the sample's
MAX_REACH_MM = 30000.0
MAX_MODEL_KW = 100.0
MAX_UNITS = 50
MAX_W_PER_M2 = 2000.0
_VARIANT = re.compile(r"^[0-9]{1,2}[a-z]?$")
SPACING_FIELDS = ("wall_mm", "gap_along_mm", "gap_across_mm", "rows", "gap_back_mm")   # plan S6 (docs/UNIT_SPACING_PLAN.md section 3)
MAX_WALL_MM = 5000.0
MIN_GAP_MM = 300.0
MAX_GAP_MM = 10000.0
MAX_ROWS = 10
ROW_FACINGS = ("same", "face", "back")   # plan F3 (docs/UNIT_FACING_PLAN.md): ducted units and cassettes; face / back default gap 3000 mm
LAYOUT_FIELDS = SPACING_FIELDS + ("row_facing",)
_FIELDS = ("family", "variant", "flex_mm", "offset_mm", "reach_mm") + LAYOUT_FIELDS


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


def facing_name(value, what: str = "row_facing") -> str:
    """same / face / back (any case), or UnitsError listing them."""
    text = value.strip().lower() if isinstance(value, str) else ""
    if text not in ROW_FACINGS:
        raise UnitsError(f"{what} must be one of {', '.join(ROW_FACINGS)}.")
    return text


def spacing_values(source: dict, at: str = "") -> dict:
    """The spacing settings found in `source` (wall_mm 0-5000, gap_along_mm / gap_across_mm / gap_back_mm (plan B4, back-to-back rows) 0 = auto or 300-10000, rows 0 = auto
    to 10) and row_facing (same / face / back, plan F3), validated; the keys that are None or absent are left out. The bridge refuses a gap in (0, 300) for a room item, so it is
    refused here with the same rule."""
    prefix = f"{at}." if at else ""
    out: dict = {}
    if source.get("wall_mm") is not None:
        out["wall_mm"] = _number(source["wall_mm"], f"{prefix}wall_mm", 0, MAX_WALL_MM)
    for name in ("gap_along_mm", "gap_across_mm", "gap_back_mm"):
        if source.get(name) is not None:
            gap = _number(source[name], f"{prefix}{name}", 0, MAX_GAP_MM)
            if 0 < gap < MIN_GAP_MM:
                raise UnitsError(f"{prefix}{name} must be 0 (automatic) or between {MIN_GAP_MM:g} and {MAX_GAP_MM:g} mm.")
            out[name] = gap
    if source.get("rows") is not None:
        count = _number(source["rows"], f"{prefix}rows", 0, MAX_ROWS)
        if count != int(count):
            raise UnitsError(f"{prefix}rows must be a whole number from 0 (automatic) to {MAX_ROWS}.")
        out["rows"] = int(count)
    if source.get("row_facing") is not None:
        out["row_facing"] = facing_name(source["row_facing"], f"{prefix}row_facing")
    return out


def project_spacing(wall_mm=None, gap_along_mm=None, gap_across_mm=None, rows=None, clearance=None, row_facing=None, gap_back_mm=None) -> dict:
    """The project defaults of propose_units / propose_load_units. clearance is the old name of wall_mm: both given and different
    is an error; a lone clearance is forwarded as clearance."""
    if clearance is not None and wall_mm is not None:
        try:
            same = float(clearance) == float(wall_mm)
        except (TypeError, ValueError):
            same = False
        if not same:
            raise UnitsError("clearance is the old name of wall_mm: give one of them, or the same value.")
    out = spacing_values({"wall_mm": wall_mm, "gap_along_mm": gap_along_mm, "gap_across_mm": gap_across_mm, "rows": rows,
                          "row_facing": row_facing, "gap_back_mm": gap_back_mm})
    if clearance is not None and "wall_mm" not in out:
        out["clearance"] = _number(clearance, "clearance", 0, MAX_WALL_MM)   # unchanged for the bridge: it is wall_mm's alias
    return out


def room_options(rooms, loads: bool = False, room_types=None) -> list[dict] | None:
    """[{room, family?, variant?, flex_mm?, model?, units?, offset_mm?, reach_mm?}] -> the add-in's `rooms` (a family name of the
    catalog, flex 300-3000 mm, model = unit kW of the room's family, units 1-50, offset_mm 0-5000, reach_mm 300-30000 = unit to the
    supply diffusers, plan P3: rigid duct first, then the flexible ducts). loads=True (propose_load_units) also
    takes wall_mm / gap_along_mm / gap_across_mm / rows (plan S6) and row_facing (plan F3; see spacing_values), type (a key of `room_types`, the W/m2 table) and w_per_m2 (0-2000); propose_units refuses them (its rooms carry a load).
    The add-in checks that the model belongs to the room's family (plan P1 of docs/AI_EDIT_FLEX_PLAN.md)."""
    if rooms is None:
        return None
    if not isinstance(rooms, (list, tuple)) or len(rooms) > 500:
        raise UnitsError("rooms must be a list of {room, family, model, units, variant, flex_mm, offset_mm, reach_mm, wall_mm, gap_along_mm, gap_across_mm, rows, row_facing, gap_back_mm} (at most 500).")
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
        if item.get("model") is not None:
            row["model"] = _number(item["model"], f"{at}.model (unit kW)", 0.1, MAX_MODEL_KW)
        if item.get("units") is not None:
            count = _number(item["units"], f"{at}.units", 1, MAX_UNITS)
            if count != int(count):
                raise UnitsError(f"{at}.units must be a whole number from 1 to {MAX_UNITS}.")
            row["units"] = int(count)
        if item.get("offset_mm") is not None:
            row["offset_mm"] = _number(item["offset_mm"], f"{at}.offset_mm", 0, MAX_OFFSET_MM)
        if item.get("reach_mm") is not None:
            row["reach_mm"] = _number(item["reach_mm"], f"{at}.reach_mm", MIN_REACH_MM, MAX_REACH_MM)
        row.update(spacing_values(item, at))
        if not loads and (item.get("type") is not None or item.get("w_per_m2") is not None):
            raise UnitsError(f"{at}: type and w_per_m2 are not taken by propose_units (the rooms already carry their load). Set "
                             "them with propose_loads(rooms=[{room, type, w_per_m2}]) first, or use propose_load_units.")
        if item.get("type") is not None:
            key = str(item["type"]).strip().lower()
            if room_types is not None and key not in room_types:
                raise UnitsError(f"{at}.type must be one of {', '.join(sorted(room_types))}.")
            row["type"] = key
        if item.get("w_per_m2") is not None:
            row["w_per_m2"] = _number(item["w_per_m2"], f"{at}.w_per_m2", 0, MAX_W_PER_M2)
        unknown = sorted(set(item) - {"room", "family", "variant", "flex_mm", "model", "units", "offset_mm", "reach_mm", "type", "w_per_m2",
                                      *LAYOUT_FIELDS})
        if unknown:
            raise UnitsError(f"{at}: unknown field(s) {unknown}.")
        if len(row) == 1:
            raise UnitsError(f"{at} needs " + ("type, w_per_m2, " if loads else "") + "family, model, units, variant, flex_mm, offset_mm, "
                             "reach_mm, wall_mm, gap_along_mm, gap_across_mm, gap_back_mm, rows or row_facing.")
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


def _row(key: str, profile: dict, layout: dict | None = None) -> dict:
    row = {"room_type": key, **{k: profile.get(k) for k in ("label_vi",) + _FIELDS}}
    for name in LAYOUT_FIELDS:
        if row.get(name) is None and layout and layout.get(name) is not None:
            row[name] = layout[name]   # non-ducted families read the "layout" block
    row["reach_mm"] = row["reach_mm"] or 0   # plan P3: absent = 0 = as the sample assembly places its supply diffusers
    return row


def get_profiles() -> dict:
    data = _read()
    return {"file": PROFILES_PATH.name, "max_flex_mm": data.get("max_flex_mm", MAX_FLEX_MM),
            "families": list(FAMILY_NAMES),
            "room_types": [_row(k, v, (data.get("layout") or {}).get(k)) for k, v in data["profiles"].items()]}


def set_profile(room_type: str, family=None, variant=None, flex_mm=None, offset_mm=None, reach_mm=None,
                wall_mm=None, gap_along_mm=None, gap_across_mm=None, rows=None, row_facing=None, gap_back_mm=None) -> dict:
    """Edits one room type of unit_profiles.json: the given fields only. Known room types (the file's keys), a catalog
    family, a variant id, flex_mm 300 to max_flex_mm (3000), offset_mm 0-5000, reach_mm 300-30000 (unit to the supply diffusers,
    plan P3) or 0 (as the sample: the key is removed). Plan S6: wall_mm / gap_along_mm / gap_across_mm / gap_back_mm / rows are written on the
    profile (read for the ducted families) AND in the top-level "layout" block of the room type (read for the other families), so the
    value holds whichever family the room gets; plan F3: row_facing (same / face / back) the same way. Nothing is written when a value
    is refused."""
    data = _read()
    key = str(room_type or "").strip().lower()
    profiles = data["profiles"]
    if key not in profiles:
        raise UnitsError(f"room_type must be one of {', '.join(profiles)}.")
    spacing = spacing_values({"wall_mm": wall_mm, "gap_along_mm": gap_along_mm, "gap_across_mm": gap_across_mm, "rows": rows,
                              "row_facing": row_facing, "gap_back_mm": gap_back_mm})
    if family is None and variant is None and flex_mm is None and offset_mm is None and reach_mm is None and not spacing:
        raise UnitsError("Pass at least one of family, variant, flex_mm, offset_mm, reach_mm, wall_mm, gap_along_mm, gap_across_mm, gap_back_mm, rows, "
                         "row_facing.")
    new = dict(profiles[key])
    if family is not None:
        new["family"] = family_name(family)
    if variant is not None:
        new["variant"] = variant_id(variant)
    if flex_mm is not None:
        new["flex_mm"] = _number(flex_mm, "flex_mm", MIN_FLEX_MM, float(data.get("max_flex_mm", MAX_FLEX_MM)))
    if offset_mm is not None:
        new["offset_mm"] = _number(offset_mm, "offset_mm", 0, MAX_OFFSET_MM)
    if reach_mm is not None:
        reach = _number(reach_mm, "reach_mm", 0, MAX_REACH_MM)
        if 0 < reach < MIN_REACH_MM:
            raise UnitsError(f"reach_mm must be 0 (as the sample assembly) or between {MIN_REACH_MM:g} and {MAX_REACH_MM:g}.")
        if reach > 0:
            new["reach_mm"] = reach
        else:
            new.pop("reach_mm", None)
    layout_before = dict((data.get("layout") or {}).get(key) or {})
    layout_new = dict(layout_before)
    for name, value in spacing.items():
        new[name] = layout_new[name] = value
    for target in (new, layout_new):
        for name in ("flex_mm", "offset_mm", "reach_mm") + SPACING_FIELDS:
            if isinstance(target.get(name), float) and target[name] == int(target[name]):
                target[name] = int(target[name])
    before, after = _row(key, profiles[key], layout_before), _row(key, new, layout_new)
    profiles[key] = new
    if spacing:
        data.setdefault("layout", {})[key] = layout_new
    _write(data)
    return {"file": PROFILES_PATH.name, "before": before, "after": after,
            "changed": [k for k in _FIELDS if before.get(k) != after.get(k)]}
