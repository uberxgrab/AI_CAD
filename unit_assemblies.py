"""Sample assemblies around the ducted units of the template (docs/UNIT_FAMILIES_PLAN.md, step U2).

CAD/MEP_DWT_3.dwg holds, beside each ducted unit insert (`FCU-<kW>`, `IU-<kW>`, `IDU-<BTUH>`), a drawn sample: supply / return
boxes, diffusers (dynamic blocks), VCDs, flexible ducts and the outside-air line. This module finds every such assembly by
connectivity (a part touching the unit, a flexible duct starting at a box or VCD, a diffuser at the end of a flexible duct) and
writes `unit_assemblies.json`: per family / model / variant the unit insert and every part with its template handle, block
name (and the true name of an anonymous dynamic block), layer, and offset / rotation / footprint in the unit's local frame
(flexible ducts as vertex lists). The add-in clones the parts from the template by handle (TemplateSource), so the dynamic
properties come along. A DWG is converted from a COPY (aitools.drawings.resolve_dxf); nothing is written to the template.

    python unit_assemblies.py --template CAD\\MEP_DWT_3.dwg --out unit_assemblies.json
"""
from __future__ import annotations

import argparse
import json
import math
import re
import sys
from pathlib import Path

from ezdxf import bbox as ezbbox

import arch_extract as ax

SCHEMA_VERSION = 1
FCU_DUCT_KW = (2.2, 2.8, 3.6, 4.5, 5.6, 7.1, 9.0, 11.2, 14.0, 16.0, 22.4, 28.0)   # VRV ducted; FCU-23.0 and 29.1 up are chiller units (plan section 1)
FLEX_END_TOL = 120.0         # mm: the first / last vertex of a flexible duct is drawn up to ~75 mm from the box / VCD / diffuser it serves
CONNECT_TOL = 10.0           # mm: bounding boxes closer than this touch
MAX_DISTANCE = 9000.0        # mm: parts farther than this from the unit box are never searched
FLEX_MIN_VERTICES = 8        # a zigzag flexible-duct symbol has dozens of vertices; fewer is a plain duct outline / transition

AIR_LAYER = re.compile(r"(SUPPLY|RETURN|OUTSIDE|EXHAUST|FRESH)\s*AIR", re.I)
UNIT_PATTERNS = (
    ("FCU-DUCT", re.compile(r"^FCU-(\d+(?:\.\d+)?)\s*kW$", re.I), "kw"),
    ("IU-DUCT", re.compile(r"^IU-(\d+(?:\.\d+)?)\s*kW$", re.I), "kw"),
    ("IDU", re.compile(r"^IDU-(\d+)\s*BTUH$", re.I), "btuh"),
)
BOX = re.compile(r"^(sa|ra|re\s*turn|air|oa|ea)\s*box", re.I)


def parse_unit(name: str) -> dict | None:
    """`FCU-2.2 kW` -> {family, model, kw[, btuh]}; None when the block is not a ducted unit of this plan."""
    for family, pattern, unit in UNIT_PATTERNS:
        m = pattern.match(name.strip())
        if not m:
            continue
        value = float(m.group(1))
        if family == "FCU-DUCT" and not any(abs(value - kw) < 1e-6 for kw in FCU_DUCT_KW):
            return None
        out = {"family": family, "model": name.strip(), "kw": value if unit == "kw" else round(value / 3412.14, 2)}
        if unit == "btuh":
            out["btuh"] = int(value)
        return out
    return None


def true_block_name(doc, name: str) -> str:
    """The name of a dynamic block's definition: an anonymous `*U..` record points to it with the xdata AcDbBlockRepBTag."""
    if not name.startswith("*"):
        return name
    record = doc.block_records.get(name)
    if record is None:
        return name
    if record.has_xdata("AcDbDynamicBlockTrueName"):
        for code, value in record.get_xdata("AcDbDynamicBlockTrueName"):
            if code == 1000:
                return str(value)
    if record.has_xdata("AcDbBlockRepBTag"):
        for code, value in record.get_xdata("AcDbBlockRepBTag"):
            if code == 1005:
                target = doc.entitydb.get(value)
                if target is not None and target.dxftype() == "BLOCK_RECORD":
                    return str(target.dxf.name)
    return name


class Part:
    """One drawn entity of an assembly: a candidate until the search from a unit claims it."""

    def __init__(self, entity, box, kind: str):
        self.entity = entity
        self.box = box              # (minx, miny, maxx, maxy) in world coordinates
        self.kind = kind            # box | vcd | diffuser | flex | duct
        self.points: list = []      # polylines: [(x, y, bulge)]
        self.links: set = set()     # handles of the parts it touched in the search


def _near(a, b, tol: float) -> bool:
    return a[0] - tol <= b[2] and b[0] - tol <= a[2] and a[1] - tol <= b[3] and b[1] - tol <= a[3]


def _inside(point, box, tol: float) -> bool:
    return box[0] - tol <= point[0] <= box[2] + tol and box[1] - tol <= point[1] <= box[3] + tol


def _distance(point, box) -> float:
    return math.hypot(max(box[0] - point[0], 0.0, point[0] - box[2]), max(box[1] - point[1], 0.0, point[1] - box[3]))


def _extents(entities, cache) -> tuple | None:
    box = ezbbox.extents(entities, cache=cache)
    if not box.has_data:
        return None
    return (box.extmin.x, box.extmin.y, box.extmax.x, box.extmax.y)


def collect_parts(msp, cache) -> tuple[list, list]:
    """(units, parts): the ducted unit inserts and every candidate part on the air layers of the model space."""
    units: list = []
    parts: list[Part] = []
    for entity in msp:
        kind = entity.dxftype()
        if kind == "INSERT":
            info = parse_unit(entity.dxf.name)
            if info:
                units.append((entity, info))
                continue
            if not AIR_LAYER.search(entity.dxf.layer):
                continue
            name = entity.dxf.name
            part_kind = "box" if BOX.match(name) else "vcd" if name.upper().startswith("VCD") else "diffuser"
        elif kind == "LWPOLYLINE" and AIR_LAYER.search(entity.dxf.layer):
            part_kind = "flex"
        else:
            continue
        box = _extents([entity], cache)
        if box is None:
            continue
        part = Part(entity, box, part_kind)
        if kind == "LWPOLYLINE":
            part.points = [(p[0], p[1], p[2]) for p in entity.get_points("xyb")]
            if len(part.points) < FLEX_MIN_VERTICES:
                part.kind = "duct"
        parts.append(part)
    return units, parts


def _endpoint_hits(part: Part, other: Part, tol: float) -> bool:
    return bool(part.points) and (_inside(part.points[0][:2], other.box, tol) or _inside(part.points[-1][:2], other.box, tol))


def find_assembly(unit_box, parts: list, tol: float = CONNECT_TOL) -> list:
    """Parts connected to the unit: breadth-first over touching bounding boxes. A diffuser is a leaf (it is claimed by a flexible
    duct whose end lies in it, or by a box / VCD / duct outline touching it, and never searches further, because its long
    bounding box would reach the next assembly)."""
    near = [p for p in parts if _near(p.box, unit_box, MAX_DISTANCE)]
    found: list[Part] = []
    queue: list = [(unit_box, None)]
    seen: set = set()
    while queue:
        box, source = queue.pop(0)
        for part in near:
            handle = part.entity.dxf.handle
            if source is not None and handle == source.entity.dxf.handle:
                continue
            if not _near(box, part.box, tol):
                continue
            if part.kind == "diffuser":
                # from a flexible duct only when its end lies in the diffuser; from the unit never
                if source is None or (source.kind == "flex" and not _endpoint_hits(source, part, tol)):
                    continue
            if source is not None:
                part.links.add(source.entity.dxf.handle)
                source.links.add(handle)
            if handle in seen:
                continue
            seen.add(handle)
            found.append(part)
            if part.kind != "diffuser":
                queue.append((part.box, part))
    return found


class Frame:
    """The local frame of a unit insert: origin at the insert point, X along the rotation, scale (mirror) divided out."""

    def __init__(self, insert):
        self.origin = (insert.dxf.insert.x, insert.dxf.insert.y)
        self.rotation = float(insert.dxf.rotation or 0.0)
        self.scale = (float(insert.dxf.get("xscale", 1.0)) or 1.0, float(insert.dxf.get("yscale", 1.0)) or 1.0)
        self._cos = math.cos(math.radians(self.rotation))
        self._sin = math.sin(math.radians(self.rotation))

    def to_local(self, x: float, y: float) -> list:
        dx, dy = x - self.origin[0], y - self.origin[1]
        return [round((dx * self._cos + dy * self._sin) / self.scale[0], 1),
                round((-dx * self._sin + dy * self._cos) / self.scale[1], 1)]

    def footprint(self, box) -> list:
        corners = [self.to_local(x, y) for x in (box[0], box[2]) for y in (box[1], box[3])]
        xs = [c[0] for c in corners]
        ys = [c[1] for c in corners]
        return [min(xs), min(ys), max(xs), max(ys)]


def _role(layer: str) -> str:
    upper = layer.upper()
    for word in ("SUPPLY", "RETURN", "OUTSIDE", "EXHAUST", "FRESH"):
        if word in upper:
            return word.lower()
    return "other"


def _part_json(doc, part: Part, frame: Frame, pid: str) -> dict:
    entity = part.entity
    out = {"id": pid, "handle": entity.dxf.handle, "kind": part.kind, "role": _role(entity.dxf.layer),
           "layer": entity.dxf.layer, "footprint": frame.footprint(part.box)}
    if entity.dxftype() == "INSERT":
        name = entity.dxf.name
        out["block"] = name
        out["true_name"] = true_block_name(doc, name)
        out["offset"] = frame.to_local(entity.dxf.insert.x, entity.dxf.insert.y)
        out["rotation"] = round((float(entity.dxf.rotation or 0.0) - frame.rotation) % 360.0, 3)
        out["scale"] = [round(float(entity.dxf.get("xscale", 1.0)) / frame.scale[0], 4),
                        round(float(entity.dxf.get("yscale", 1.0)) / frame.scale[1], 4)]
    else:
        out["vertices"] = [frame.to_local(x, y) for x, y, _b in part.points]
        out["closed"] = bool(entity.closed)
        if any(abs(b) > 1e-9 for _x, _y, b in part.points):
            out["bulges"] = [round(b, 6) for _x, _y, b in part.points]
        out["chord_mm"] = round(math.dist(part.points[0][:2], part.points[-1][:2]), 1)
    return out


def _link_flex_ends(parts_json: list, found: list) -> None:
    """Fills `start` / `end` of each flexible duct: the id of the part around its first / last vertex (a diffuser at the end away from the box / VCD)."""
    by_handle = {p["handle"]: p for p in parts_json}
    boxes = {p.entity.dxf.handle: p.box for p in found}
    order = {"diffuser": 0, "vcd": 1, "box": 2, "flex": 3, "duct": 4}
    kinds = {p.entity.dxf.handle: p.kind for p in found}
    for part in found:
        if part.kind != "flex":
            continue
        record = by_handle[part.entity.dxf.handle]
        ends = (("start", part.points[0][:2]), ("end", part.points[-1][:2]))
        others = [h for h in part.links if h in boxes and kinds[h] != "flex"]
        plain = {k: sorted((_distance(pt, boxes[h]), order[kinds[h]], h) for h in others if kinds[h] != "diffuser"
                           and _distance(pt, boxes[h]) <= FLEX_END_TOL) for k, pt in ends}
        diffs = {k: sorted((_distance(pt, boxes[h]), h) for h in others if kinds[h] == "diffuser"
                           and _inside(pt, boxes[h], CONNECT_TOL)) for k, pt in ends}
        # the end nearer to a box / VCD is the source side; a diffuser belongs to the other end (its bounding box is large and
        # may also cover the source end)
        source = min(("start", "end"), key=lambda k: plain[k][0][0] if plain[k] else 1e9)
        for key, _pt in ends:
            if key != source and diffs[key]:
                record[key] = by_handle[diffs[key][0][1]]["id"]
            elif plain[key]:
                record[key] = by_handle[plain[key][0][2]]["id"]
            elif diffs[key]:
                record[key] = by_handle[diffs[key][0][1]]["id"]


def extract(doc) -> dict:
    """Every sample assembly of an ezdxf document, as the JSON structure."""
    cache = ezbbox.Cache()
    units, parts = collect_parts(doc.modelspace(), cache)
    warnings: list[str] = []
    assemblies: list[dict] = []
    claimed: dict = {}
    for entity, info in units:
        unit_box = _extents([entity], cache)
        if unit_box is None:
            continue
        for part in parts:
            part.links = set()
        found = find_assembly(unit_box, parts)
        frame = Frame(entity)
        ordered = sorted(found, key=lambda p: (p.kind, frame.to_local(p.box[0], p.box[1])))
        parts_json = [_part_json(doc, p, frame, "p%d" % (i + 1)) for i, p in enumerate(ordered)]
        _link_flex_ends(parts_json, ordered)
        for p in ordered:
            claimed.setdefault(p.entity.dxf.handle, []).append(entity.dxf.handle)
        assemblies.append({
            **info,
            "unit": {"handle": entity.dxf.handle, "block": entity.dxf.name, "layer": entity.dxf.layer,
                     "world": [round(frame.origin[0], 1), round(frame.origin[1], 1)], "rotation": frame.rotation,
                     "scale": list(frame.scale), "footprint": frame.footprint(unit_box)},
            "n_supply": sum(1 for p in parts_json if p["kind"] == "diffuser" and p["role"] == "supply"),
            "n_return": sum(1 for p in parts_json if p["kind"] == "diffuser" and p["role"] == "return"),
            "has_vcd": any(p["kind"] == "vcd" for p in parts_json),
            "has_outside_air": any(p["role"] == "outside" for p in parts_json),
            "parts": parts_json,
        })
    for handle, owners in claimed.items():
        if len(owners) > 1:
            warnings.append("part %s is reached from several units (%s): check the template" % (handle, ", ".join(owners)))
    assign_variants(assemblies)
    return {"version": SCHEMA_VERSION, "assemblies": assemblies, "warnings": warnings}


def assign_variants(assemblies: list) -> None:
    """Variant id = the number of supply diffusers; the second and later sample of one model with the same number get a letter
    (`2`, `2b`, `2c`), the sample drawn farthest to the right (largest world X) first."""
    groups: dict = {}
    for item in assemblies:
        groups.setdefault((item["family"], item["model"], item["n_supply"]), []).append(item)
    for (_family, _model, count), items in groups.items():
        items.sort(key=lambda a: -a["unit"]["world"][0])
        for index, item in enumerate(items):
            item["variant"] = str(count) + ("" if index == 0 else chr(ord("a") + index))
    assemblies.sort(key=lambda a: (a["family"], a["kw"], a["variant"]))


def write_json(data: dict, out: Path, source: str) -> None:
    data = {"version": data["version"], "source": source,
            "note": "Written by unit_assemblies.py from the template; offsets and footprints in mm in the unit's local frame.",
            "assemblies": data["assemblies"], "warnings": data["warnings"]}
    out.write_text(json.dumps(data, indent=1, ensure_ascii=False) + "\n", encoding="utf-8")


def main(argv: list | None = None) -> int:
    parser = argparse.ArgumentParser(description="Extract the sample unit assemblies of the template into unit_assemblies.json")
    parser.add_argument("--template", required=True, help="the template DWG (converted from a copy) or its DXF")
    parser.add_argument("--out", default="unit_assemblies.json")
    args = parser.parse_args(argv)
    from aitools import drawings   # the DWG -> DXF conversion of the MCP server (cached copy)
    dxf = drawings.resolve_dxf(args.template)
    doc = ax.load_drawing(dxf)
    data = extract(doc)
    write_json(data, Path(args.out), Path(args.template).name)
    for w in data["warnings"]:
        print("warning: " + w, file=sys.stderr)
    print("%d assemblies -> %s" % (len(data["assemblies"]), args.out))
    return 0


if __name__ == "__main__":
    sys.exit(main())
