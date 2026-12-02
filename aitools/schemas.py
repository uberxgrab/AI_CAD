"""Return types of the MCP tools, published as their outputSchema (structured output).

TypedDicts, not models: the tools keep returning the plain dicts they always did, and the
text content the server sends is still the JSON of that dict. Every type allows extra keys,
so a field added later reaches structuredContent too, and the types stay lenient (Any where
the shape comes from another module) so a valid result never fails output validation.
"""
from __future__ import annotations

from typing import Any, NotRequired, TypedDict

from pydantic import ConfigDict, with_config

_OPEN = ConfigDict(extra="allow")


@with_config(_OPEN)
class DrawingRow(TypedDict):
    name: str
    type: str
    size_mb: float
    converted: NotRequired[bool]


@with_config(_OPEN)
class ConvertResult(TypedDict):
    name: str
    dxf: str
    cached: bool
    elapsed_s: float
    size_mb: float
    note: NotRequired[str]


@with_config(_OPEN)
class ViewRow(TypedDict):
    id: str
    kind: str
    title: str | None
    floor: str | None
    bbox_mm: list[float]
    size_m: list[float]
    crossed_out: bool
    rooms: int
    shafts: int


@with_config(_OPEN)
class OverviewResult(TypedDict):
    drawing: str
    units: str
    privacy: str
    cached: bool
    elapsed_s: float
    barrier_curves: int
    views_total: int
    views_shown: int
    views: list[ViewRow]
    summary: dict[str, Any]


@with_config(_OPEN)
class LayerRow(TypedDict):
    layer: str
    full_names: NotRequired[list[str]]
    n: dict[str, int]
    len_m: float
    continuous: float | None
    closed_polylines: NotRequired[int]
    door_arcs: NotRequired[int]
    parallel_mm: NotRequired[list[dict[str, Any]]]
    bbox_mm: list[float]
    suggested: str | None
    text_count: NotRequired[int]
    sample_texts: NotRequired[list[str]]


@with_config(_OPEN)
class ProfileResult(TypedDict):
    drawing: str
    units: str
    insunits: Any
    region_mm: list[float] | None
    privacy: str
    load_s: float
    elapsed_s: float
    entities_scanned: int
    truncated: bool
    layers_total: int
    layers_shown: int
    layers: list[LayerRow]


@with_config(_OPEN)
class RoomRow(TypedDict):
    id: str
    kind: str
    area_m2: float
    label_point: list[float]
    name: NotRequired[str]
    label_area_m2: NotRequired[float | None]
    label_error_pct: NotRequired[float | None]
    polygon: NotRequired[list[Any]]


@with_config(_OPEN)
class RoomsResult(TypedDict):
    status: str
    elapsed_s: float
    privacy: str
    stats: dict[str, Any]
    warnings: list[Any]
    rooms: list[RoomRow]
    rooms_json: str


@with_config(_OPEN)
class LoadRoomRow(TypedDict):
    id: str
    type: str | None
    cooled: bool
    area_m2: float
    w_per_m2: float | None
    load_kw: float


@with_config(_OPEN)
class LoadResult(TypedDict):
    privacy: str
    safety_factor: float
    total_kw: float
    cooled_area_m2: float
    rooms: list[LoadRoomRow]
    warnings: list[Any]
    room_types: list[str]
    table_is_placeholder: bool
    table_note: str


@with_config(_OPEN)
class MepMapResult(TypedDict):
    map_confirmed: bool
    map_name: str | None
    map_path: str | None
    map: dict[str, str]
    stats: dict[str, Any]
    warnings: list[Any]
    boq_preview: list[dict[str, Any]]
    boq_rows_total: int
    issue_counts: dict[str, Any]
    issues: list[dict[str, Any]]
    result_json: str
    elapsed_s: float
    privacy: str
    proposal: NotRequired[list[dict[str, Any]]]
    system_codes: NotRequired[dict[str, str]]
    saved_maps: NotRequired[list[str]]


@with_config(_OPEN)
class PrivacyResult(TypedDict):
    mode: str
    modes: dict[str, str]
    drawing_folders_reported: str


# ---- CAD bridge tools (Phase 2, aitools/cad_tools.py) -------------------------------------------------------------
# The data of the add-in's reply is merged into these objects, so they only pin the common keys.

@with_config(_OPEN)
class CadSessionsResult(TypedDict):
    count: int
    sessions: list[dict[str, Any]]
    note: str
    privacy: str


@with_config(_OPEN)
class UnitProfilesResult(TypedDict):
    file: str
    max_flex_mm: float
    families: list[str]
    room_types: list[dict[str, Any]]


@with_config(_OPEN)
class UnitProfileEditResult(TypedDict):
    file: str
    before: dict[str, Any]
    after: dict[str, Any]
    changed: list[str]


@with_config(_OPEN)
class CadToolResult(TypedDict):
    session: int
    cad: str | None
    status: str
    privacy: str
    id: NotRequired[str]
    answer: NotRequired[str]
    answer_meaning: NotRequired[str]
    message: NotRequired[str]
    # phase E (propose_ductline size_mode=calculate, propose_water_sizes): the user decided the sizes in the CAD table
    sizing_note: NotRequired[str]


@with_config(_OPEN)
class CadResultResult(TypedDict):
    session: int
    cad: str | None
    id: str
    state: str | None
    status: str
    privacy: str
    answer: NotRequired[str]
    answer_meaning: NotRequired[str]
    review_id: NotRequired[str]


@with_config(_OPEN)
class NormProposalResult(TypedDict):
    session: int
    cad: str | None
    status: str
    privacy: str
    map_name: str | None
    snapshot_id: str
    stats: Any
    issue_counts: dict[str, Any]
    answer: NotRequired[str]
    proposal: NotRequired[list[dict[str, Any]]]
