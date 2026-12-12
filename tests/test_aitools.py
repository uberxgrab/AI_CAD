import asyncio
import json
import os
import re
import shutil
import subprocess
import sys
import types
import unittest
import uuid
from pathlib import Path
from unittest import mock

import ezdxf

from aitools import cad_tools, config, drawings, load, overview, privacy, profile, render, rooms, units
from tests.test_arch_rooms import build_plan

REPO = Path(__file__).resolve().parents[1]
WALLS = ["A-Tuong", "cua-doors"]
REGION = [-500, -500, 10500, 6500]


class Base(unittest.TestCase):
    def setUp(self):
        root = REPO / ".tmp_test_runs"
        root.mkdir(exist_ok=True)
        self.tmp = root / f"ai_{uuid.uuid4().hex}"
        (self.tmp / "CAD").mkdir(parents=True)
        self.dxf = self.tmp / "plan.dxf"
        build_plan(self.dxf)
        self.write_config()

    def write_config(self, **extra):
        cfg = {"work_dir": str(self.tmp / "work"), "drawing_dirs": [str(self.tmp / "CAD")], **extra}
        path = self.tmp / "cfg.json"
        path.write_text(json.dumps(cfg), encoding="utf-8")
        self._old = os.environ.get("AITOOLS_CONFIG")
        os.environ["AITOOLS_CONFIG"] = str(path)
        self.addCleanup(self._restore)

    def _restore(self):
        if self._old is None:
            os.environ.pop("AITOOLS_CONFIG", None)
        else:
            os.environ["AITOOLS_CONFIG"] = self._old
        drawings._DOC_CACHE.clear()


class ProfileTests(Base):
    def test_wall_layer_has_spacing_signature_and_door_arc_counted(self):
        result = profile.layer_profile(self.dxf)
        rows = {r["layer"]: r for r in result["layers"]}
        wall = rows["A-Tuong"]
        self.assertEqual(wall["suggested"], "wall")
        self.assertIn(200, [p["mm"] for p in wall["parallel_mm"]])
        self.assertEqual(rows["cua-doors"]["door_arcs"], 1)
        self.assertEqual(rows["cua-doors"]["suggested"], "opening")
        self.assertGreater(wall["len_m"], 50)
        self.assertEqual(wall["continuous"], 1.0)
        self.assertEqual(rows["A-Text"]["text_count"], 2)
        self.assertIn("PHÒNG KHÁCH", rows["A-Text"]["sample_texts"])

    def test_region_limits_the_scan(self):
        inside = profile.layer_profile(self.dxf, [-500, -500, 10500, 6500])
        whole = profile.layer_profile(self.dxf)
        w_in = {r["layer"]: r for r in inside["layers"]}["A-Tuong"]["len_m"]
        w_all = {r["layer"]: r for r in whole["layers"]}["A-Tuong"]["len_m"]
        self.assertLess(w_in, w_all)

    def test_xref_prefix_is_cleaned_and_full_name_kept(self):
        doc = ezdxf.readfile(self.dxf)
        doc.modelspace().add_line((0, 0), (5000, 0), dxfattribs={"layer": "XR plan$0$A-Tuong"})
        doc.saveas(self.dxf)
        row = {r["layer"]: r for r in profile.layer_profile(self.dxf)["layers"]}["A-Tuong"]
        self.assertEqual(row["full_names"], ["XR plan$0$A-Tuong"])

    def test_max_layers_truncates(self):
        result = profile.layer_profile(self.dxf, max_layers=2)
        self.assertEqual(result["layers_shown"], 2)
        self.assertGreater(result["layers_total"], 2)


class UnitProfileTests(Base):
    """Step U5 (docs/UNIT_FAMILIES_PLAN.md): get_unit_profiles / set_unit_profile on a copy of unit_profiles.json."""

    def setUp(self):
        super().setUp()
        self.file = self.tmp / "unit_profiles.json"
        shutil.copyfile(REPO / "unit_profiles.json", self.file)
        patch = mock.patch.object(units, "PROFILES_PATH", self.file)
        patch.start()
        self.addCleanup(patch.stop)

    def test_family_names_match_the_add_in_catalog(self):
        source = (REPO / "cad_addin" / "src" / "UnitPlacementCore.cs").read_text(encoding="utf-8")
        start = source.index("AllFamilies =")
        listed = [n.strip() for n in source[source.index("{", start) + 1:source.index("};", start)].split(",") if n.strip()]
        names = {}
        for ident in listed:
            match = re.search(r"\b" + ident + r"\s*=\s*new UnitFamily\s*\{\s*Name = \"([^\"]+)\"", source)
            if match is None:
                match = re.search(r"\b" + ident + r"\b[^;]*?Name = \"([^\"]+)\"", source, re.S)
            names[ident] = match.group(1)
        self.assertEqual(tuple(names.values()), units.FAMILY_NAMES)
        self.assertEqual(units.family_name("fcu-ces"), "FCU-CES")  # VRV ceiling-suspended, 12/12

    def test_file_layout_is_stable_and_read(self):
        text = self.file.read_text(encoding="utf-8")
        self.assertEqual(units.serialize(json.loads(text)), text)
        out = cad_tools.get_unit_profiles()
        self.assertEqual([r["room_type"] for r in out["room_types"]],
                         ["bedroom", "living", "office", "meeting", "corridor", "other"])
        self.assertEqual(out["max_flex_mm"], 3000)
        self.assertEqual(out["room_types"][0]["flex_mm"], 1500)
        self.assertIn("IU-TU-DUNG", out["families"])

    def test_set_profile_changes_only_the_given_fields_and_the_layout(self):
        before = self.file.read_text(encoding="utf-8")
        out = cad_tools.set_unit_profile("Bedroom", variant="2", flex_mm=1200)
        self.assertEqual(out["changed"], ["variant", "flex_mm"])
        self.assertEqual((out["before"]["variant"], out["after"]["variant"], out["after"]["flex_mm"]), ("1", "2", 1200))
        after = self.file.read_text(encoding="utf-8")
        old_lines, new_lines = before.splitlines(), after.splitlines()
        self.assertEqual(len(old_lines), len(new_lines))
        self.assertEqual([i for i, (a, b) in enumerate(zip(old_lines, new_lines)) if a != b], [5])
        self.assertIn('"variant": "2", "flex_mm": 1200, "offset_mm": 400', new_lines[5])
        self.assertEqual(json.loads(after)["profiles"]["office"], json.loads(before)["profiles"]["office"])
        cad_tools.set_unit_profile("other", family="idu", offset_mm=0)
        self.assertEqual(json.loads(self.file.read_text(encoding="utf-8"))["profiles"]["other"]["family"], "IDU")

    def test_set_profile_reach_mm_p3(self):
        # plan P3 of docs/AI_EDIT_FLEX_PLAN.md: reach_mm absent = 0 = as the sample; set, it is written on the room type's line only
        self.assertEqual({r["reach_mm"] for r in cad_tools.get_unit_profiles()["room_types"]}, {0})
        before = self.file.read_text(encoding="utf-8")
        out = cad_tools.set_unit_profile("office", reach_mm=4500)
        self.assertEqual((out["changed"], out["before"]["reach_mm"], out["after"]["reach_mm"]), (["reach_mm"], 0, 4500))
        old_lines, new_lines = before.splitlines(), self.file.read_text(encoding="utf-8").splitlines()
        self.assertEqual([i for i, (a, b) in enumerate(zip(old_lines, new_lines)) if a != b], [7])
        self.assertIn('"offset_mm": 600, "reach_mm": 4500}', new_lines[7])
        self.assertEqual({r["room_type"]: r["reach_mm"] for r in cad_tools.get_unit_profiles()["room_types"]}["office"], 4500)
        out = cad_tools.set_unit_profile("office", reach_mm=0)                             # back to the sample's: the key goes
        self.assertEqual((out["changed"], out["after"]["reach_mm"]), (["reach_mm"], 0))
        self.assertEqual(self.file.read_text(encoding="utf-8"), before)
        for bad in (299, 30001, -1, "far"):
            with self.subTest(bad=bad):
                with self.assertRaises(cad_tools.CadToolError):
                    cad_tools.set_unit_profile("office", reach_mm=bad)
        self.assertEqual(self.file.read_text(encoding="utf-8"), before)

    def test_set_profile_spacing_s6(self):
        before = self.file.read_text(encoding="utf-8")
        rows = {r["room_type"]: r for r in cad_tools.get_unit_profiles()["room_types"]}
        self.assertEqual([rows["office"][k] for k in units.SPACING_FIELDS], [None] * len(units.SPACING_FIELDS))
        out = cad_tools.set_unit_profile("office", wall_mm=1000, gap_along_mm=600, gap_across_mm=0, rows=2)
        self.assertEqual(out["changed"], [k for k in units.SPACING_FIELDS if k != "gap_back_mm"])
        data = json.loads(self.file.read_text(encoding="utf-8"))
        want = {"wall_mm": 1000, "gap_along_mm": 600, "gap_across_mm": 0, "rows": 2}
        self.assertEqual({k: data["profiles"]["office"][k] for k in want}, want)   # ducted families read the profile
        self.assertEqual(data["layout"]["office"], want)                           # the other families read "layout"
        self.assertEqual(units.serialize(data), self.file.read_text(encoding="utf-8"))
        rows = {r["room_type"]: r for r in cad_tools.get_unit_profiles()["room_types"]}
        self.assertEqual({k: rows["office"][k] for k in want}, want)
        for bad in ({"wall_mm": -1}, {"wall_mm": 5001}, {"gap_along_mm": 299}, {"gap_across_mm": 10001}, {"rows": 11},
                    {"rows": 1.5}, {"rows": "many"}):
            with self.subTest(bad=bad):
                with self.assertRaises(cad_tools.CadToolError):
                    cad_tools.set_unit_profile("bedroom", **bad)
        self.assertNotIn("bedroom", json.loads(self.file.read_text(encoding="utf-8")).get("layout", {}))
        self.assertNotEqual(before, self.file.read_text(encoding="utf-8"))

    def test_set_profile_row_facing_f3(self):
        out = cad_tools.set_unit_profile("meeting", row_facing="Back")
        self.assertEqual(out["changed"], ["row_facing"])
        data = json.loads(self.file.read_text(encoding="utf-8"))
        self.assertEqual(data["profiles"]["meeting"]["row_facing"], "back")     # ducted families read the profile
        self.assertEqual(data["layout"]["meeting"]["row_facing"], "back")       # the other families read "layout"
        rows = {r["room_type"]: r for r in cad_tools.get_unit_profiles()["room_types"]}
        self.assertEqual(rows["meeting"]["row_facing"], "back")
        self.assertIsNone(rows["bedroom"]["row_facing"])
        before = self.file.read_text(encoding="utf-8")
        for bad in ("sideways", 1, ""):
            with self.subTest(bad=bad):
                with self.assertRaisesRegex(cad_tools.CadToolError, "same, face, back"):
                    cad_tools.set_unit_profile("bedroom", row_facing=bad)
        self.assertEqual(self.file.read_text(encoding="utf-8"), before)

    def test_room_options_row_facing_f3(self):
        self.assertEqual(units.room_options([{"room": "R1", "row_facing": " FACE "}]), [{"room": "R1", "row_facing": "face"}])
        with self.assertRaisesRegex(units.UnitsError, r"rooms\[0\]\.row_facing must be one of same, face, back"):
            units.room_options([{"room": "R1", "row_facing": "up"}])
        with self.assertRaisesRegex(units.UnitsError, "row_facing"):
            units.room_options([{"room": "R1"}])

    def test_set_profile_gap_back_b4(self):
        out = cad_tools.set_unit_profile("meeting", gap_back_mm=1500)
        self.assertEqual(out["changed"], ["gap_back_mm"])
        data = json.loads(self.file.read_text(encoding="utf-8"))
        self.assertEqual(data["profiles"]["meeting"]["gap_back_mm"], 1500)
        self.assertEqual(data["layout"]["meeting"]["gap_back_mm"], 1500)
        self.assertEqual(units.serialize(data), self.file.read_text(encoding="utf-8"))
        rows = {r["room_type"]: r for r in cad_tools.get_unit_profiles()["room_types"]}
        self.assertEqual(rows["meeting"]["gap_back_mm"], 1500)
        self.assertIsNone(rows["bedroom"]["gap_back_mm"])
        before = self.file.read_text(encoding="utf-8")
        for bad in (299, 10001, -5, "wide"):
            with self.subTest(bad=bad):
                with self.assertRaises(cad_tools.CadToolError):
                    cad_tools.set_unit_profile("bedroom", gap_back_mm=bad)
        self.assertEqual(self.file.read_text(encoding="utf-8"), before)

    def test_room_options_gap_back_b4(self):
        self.assertEqual(units.room_options([{"room": "R1", "gap_back_mm": 800}]), [{"room": "R1", "gap_back_mm": 800.0}])
        self.assertEqual(units.room_options([{"room": "R1", "gap_back_mm": 0}]), [{"room": "R1", "gap_back_mm": 0.0}])
        for bad in (100, 10001):
            with self.assertRaisesRegex(units.UnitsError, r"rooms\[0\]\.gap_back_mm"):
                units.room_options([{"room": "R1", "gap_back_mm": bad}])
        self.assertEqual(units.project_spacing(gap_back_mm=600), {"gap_back_mm": 600.0})
    def test_room_options_spacing_s6(self):
        rows = units.room_options([{"room": "R1", "wall_mm": 0, "gap_along_mm": 300, "gap_across_mm": 0, "rows": 4}])
        self.assertEqual(rows, [{"room": "R1", "wall_mm": 0.0, "gap_along_mm": 300.0, "gap_across_mm": 0.0, "rows": 4}])
        for bad in ({"wall_mm": 6000}, {"gap_along_mm": 150}, {"rows": 11}, {"rows": 2.5}, {"walls": 1}):
            with self.subTest(bad=bad):
                with self.assertRaises(units.UnitsError):
                    units.room_options([{"room": "R1", **bad}])
        with self.assertRaisesRegex(units.UnitsError, "rows"):
            units.room_options([{"room": "R1"}])

    def test_set_profile_refuses_bad_values_and_writes_nothing(self):
        before = self.file.read_bytes()
        for bad in ({"room_type": "kitchen", "flex_mm": 900}, {"room_type": "bedroom"},
                    {"room_type": "bedroom", "family": "FCU-ROUND"}, {"room_type": "bedroom", "flex_mm": 299},
                    {"room_type": "bedroom", "flex_mm": 3001}, {"room_type": "bedroom", "offset_mm": -1},
                    {"room_type": "bedroom", "variant": "x"}, {"room_type": "bedroom", "flex_mm": "long"}):
            with self.subTest(bad=bad):
                with self.assertRaises(cad_tools.CadToolError):
                    cad_tools.set_unit_profile(**bad)
        self.assertEqual(self.file.read_bytes(), before)


class PrivacyTests(Base):
    def test_redact_masks_client_names_but_keeps_labels_and_codes(self):
        self.assertEqual(privacy.mask_text("CÔNG TY ACME VIỆT NAM", "redact"), "[text]")
        self.assertEqual(privacy.mask_text("DT. 26,2M2", "redact"), "DT. 26,2M2")
        self.assertEqual(privacy.mask_text("SUP.04", "redact"), "SUP.04")
        self.assertEqual(privacy.mask_text("PHÒNG KHÁCH", "redact"), "PHÒNG KHÁCH")
        self.assertIsNone(privacy.mask_text("anything", "numbers_only"))

    def test_profile_redact_and_numbers_only_texts(self):
        doc = ezdxf.readfile(self.dxf)
        doc.modelspace().add_text("CONG TY ACME CORPORATION", dxfattribs={"layer": "A-Text", "insert": (0, 0)})
        doc.saveas(self.dxf)
        normal = {r["layer"]: r for r in profile.layer_profile(self.dxf)["layers"]}["A-Text"]
        self.assertIn("CONG TY ACME CORPORATION", normal["sample_texts"])
        red = {r["layer"]: r for r in profile.layer_profile(self.dxf, mode="redact")["layers"]}["A-Text"]
        self.assertNotIn("CONG TY ACME CORPORATION", json.dumps(red))
        self.assertIn("DT. 25,4M2", red["sample_texts"])
        num = {r["layer"]: r for r in profile.layer_profile(self.dxf, mode="numbers_only")["layers"]}["A-Text"]
        self.assertNotIn("sample_texts", num)
        self.assertEqual(num["text_count"], 3)

    def test_render_refused_in_numbers_only(self):
        with self.assertRaises(PermissionError):
            render.render_region(self.dxf, REGION, WALLS, mode="numbers_only")

    def test_configured_privacy_is_the_minimum(self):
        self.write_config(privacy="redact")
        self.assertEqual(privacy.effective_mode(), "redact")
        self.assertEqual(privacy.effective_mode("normal"), "redact")
        self.assertEqual(privacy.effective_mode("numbers_only"), "numbers_only")
        with self.assertRaises(ValueError):
            privacy.effective_mode("bogus")
        self.write_config(privacy="numbers_only")
        with self.assertRaises(PermissionError):
            render.render_region(self.dxf, REGION, WALLS)

    def test_file_names_only(self):
        self.assertEqual(privacy.safe_name(r"C:\Clients\Secret\a.dxf"), "a.dxf")
        self.assertEqual(overview_name(self.dxf), "plan.dxf")


def overview_name(dxf):
    return overview.drawing_overview(dxf)["drawing"]


class RenderRoomTests(Base):
    def test_find_rooms_then_render_and_load(self):
        found = rooms.find_rooms(self.dxf, REGION, WALLS)
        self.assertEqual(found["status"], "ok")
        self.assertEqual(sum(1 for r in found["rooms"] if r["kind"] == "room"), 3)
        self.assertEqual(sum(1 for r in found["rooms"] if r["kind"] == "shaft"), 1)
        self.assertNotIn("polygon", found["rooms"][0])
        self.assertTrue(Path(found["rooms_json"]).is_file())
        self.assertTrue((Path(found["rooms_json"]).parent / "request.json").is_file())
        with_poly = rooms.find_rooms(self.dxf, REGION, WALLS, include_polygons=True)
        self.assertIn("polygon", with_poly["rooms"][0])

        img = render.render_region(self.dxf, REGION, WALLS, found["rooms_json"], max_px=800)
        png = Path(img["path"])
        self.assertTrue(png.is_file())
        self.assertEqual(png.read_bytes()[:8], b"\x89PNG\r\n\x1a\n")
        self.assertEqual(img["rooms_drawn"], 4)
        self.assertLessEqual(max(img["width_px"], img["height_px"]), 800)

        res = load.cooling_load(found["rooms_json"])
        table = json.loads((REPO / "heat_load_table.json").read_text(encoding="utf-8"))
        living = table["types"]["living"]["w_per_m2"]
        big = max((r for r in res["rooms"] if r["type"] == "living"), key=lambda r: r["area_m2"])
        self.assertAlmostEqual(big["load_kw"], big["area_m2"] * living * res["safety_factor"] / 1000, places=3)
        self.assertEqual(sum(1 for r in res["rooms"] if not r["cooled"]), 1)   # the shaft
        self.assertAlmostEqual(res["total_kw"], sum(r["load_kw"] for r in res["rooms"]), places=2)
        self.assertTrue(res["table_is_placeholder"])

        ids = [r["id"] for r in res["rooms"] if r["type"] != "living" and r["cooled"]]
        over = load.cooling_load(found["rooms_json"], {ids[0]: "meeting"}, safety_factor=1.0)
        self.assertEqual({r["id"]: r for r in over["rooms"]}[ids[0]]["type"], "meeting")
        self.assertEqual(over["safety_factor"], 1.0)

    def test_redact_hides_room_name_in_find_rooms(self):
        doc = ezdxf.readfile(self.dxf)
        doc.modelspace().add_text("PHONG HOP CONG TY ACME CORPORATION", dxfattribs={"layer": "A-Text", "insert": (7500, 1500)})
        doc.saveas(self.dxf)
        found = rooms.find_rooms(self.dxf, REGION, WALLS, mode="redact")
        self.assertNotIn("ACME", json.dumps(found))

    def test_find_rooms_requires_layers(self):
        with self.assertRaises(ValueError):
            rooms.find_rooms(self.dxf, REGION, [])


class DrawingTests(Base):
    def test_list_and_convert_cache_with_fake_converter(self):
        dwg = self.tmp / "CAD" / "Plan A.dwg"
        dwg.write_bytes(b"fake dwg")
        calls = []

        def fake(src, out):
            calls.append(src)
            shutil.copyfile(self.dxf, out)

        listed = drawings.list_drawings()
        self.assertEqual(listed, [{"name": "Plan A.dwg", "type": "dwg", "size_mb": 0.0, "converted": False}])
        first = drawings.convert_dwg("Plan A.dwg", fake)
        self.assertFalse(first["cached"])
        self.assertTrue(Path(first["dxf"]).is_file())
        second = drawings.convert_dwg("plan a.dwg", fake)
        self.assertTrue(second["cached"])
        self.assertEqual(len(calls), 1)
        self.assertTrue(drawings.list_drawings()[0]["converted"])
        # source changed -> new cache key -> converts again
        dwg.write_bytes(b"fake dwg, edited")
        third = drawings.convert_dwg("Plan A.dwg", fake)
        self.assertFalse(third["cached"])
        self.assertEqual(len(calls), 2)
        self.assertEqual(drawings.resolve_dxf("Plan A.dwg", fake), Path(third["dxf"]))

    def test_incomplete_dxf_is_rejected(self):
        dwg = self.tmp / "CAD" / "x.dwg"
        dwg.write_bytes(b"x")

        def truncated(src, out):
            out.write_text("0\nSECTION\n", encoding="ascii")

        with self.assertRaises(RuntimeError):
            drawings.convert_dwg("x.dwg", truncated)

    def test_unknown_drawing(self):
        with self.assertRaises(FileNotFoundError):
            drawings.convert_dwg("nope.dwg")

    def test_overview_is_cached_and_never_writes_next_to_the_source(self):
        before = sorted(p.name for p in self.tmp.iterdir() if p.name != "work")
        first = overview.drawing_overview(self.dxf)
        second = overview.drawing_overview(self.dxf)
        self.assertFalse(first["cached"])
        self.assertTrue(second["cached"])
        self.assertEqual(first["views"], second["views"])
        self.assertEqual(before, sorted(p.name for p in self.tmp.iterdir() if p.name != "work"))


class MepMapTests(Base):
    def setUp(self):
        super().setUp()
        from tests.test_mep_normalize import build_mep
        self.mep = self.tmp / "mep.dxf"
        build_mep(self.mep)

    def test_proposal_then_saved_map_then_reuse(self):
        from aitools import mep
        first = mep.mep_map(self.mep)
        self.assertFalse(first["map_confirmed"])
        self.assertEqual(first["map"], {"M-P-WS": "WS", "M-HVAC-DUCT-SA": "SA"})
        self.assertIn("WS", first["system_codes"])
        self.assertTrue(any(r["layer"] == "M-P-WS" and r["sample_labels"] for r in first["proposal"]))
        self.assertTrue(Path(first["result_json"]).is_file())
        saved = mep.mep_map(self.mep, {"M-P-WS": "ws", "M-HVAC-DUCT-SA": {"system": "SA"}}, "Project A")
        self.assertTrue(saved["map_confirmed"])
        self.assertTrue(Path(saved["map_path"]).is_file())
        self.assertEqual(Path(saved["map_path"]).parent, config.work_dir().parent / "mep_maps")
        again = mep.mep_map(self.mep, map_name="Project A")
        self.assertEqual(again["map"], {"M-P-WS": "WS", "M-HVAC-DUCT-SA": "SA"})
        self.assertEqual(again["stats"], saved["stats"])
        self.assertEqual(mep.list_maps(), ["Project A"])
        with self.assertRaises(FileNotFoundError):
            mep.mep_map(self.mep, map_name="Nope")
        with self.assertRaises(ValueError):
            mep.mep_map(self.mep, {"M-P-WS": "WS"}, "../escape")

    def test_numbers_only_hides_label_texts(self):
        from aitools import mep
        out = mep.mep_map(self.mep, mode="numbers_only")
        self.assertTrue(all("text" not in i for i in out["issues"]))
        self.assertTrue(all(r["sample_labels"] == [] for r in out["proposal"]))
        redact = mep.mep_map(self.mep, mode="redact")
        self.assertTrue(any(i.get("text") == "WS-PPR-DN90" for i in redact["issues"]))


class McpEndToEndTests(Base):
    def test_stdio_server_lists_tools_and_profiles(self):
        from mcp import Client
        from mcp.client.stdio import StdioServerParameters

        params = StdioServerParameters(
            command=sys.executable, args=[str(REPO / "mcp_server.py")], cwd=str(REPO),
            env={"AITOOLS_CONFIG": os.environ["AITOOLS_CONFIG"], "HVACAI_BRIDGE_HOME": str(self.tmp / "bridge-home")})

        async def go():
            async with Client(params) as client:
                tools = {t.name for t in (await client.list_tools()).tools}
                prof = await client.call_tool("layer_profile", {"drawing": str(self.dxf)})
                bad = await client.call_tool("layer_profile", {"drawing": "missing.dxf"})
                img = await client.call_tool("render_region", {"drawing": str(self.dxf), "region": REGION,
                                                               "wall_layers": WALLS})
                sessions = await client.call_tool("cad_sessions", {})
                no_cad = await client.call_tool("cad_selection", {})
                return tools, prof, bad, img, sessions, no_cad

        tools, prof, bad, img, sessions, no_cad = asyncio.run(go())
        self.assertEqual(tools, {"list_drawings", "convert_dwg", "drawing_overview", "layer_profile",
                                 "render_region", "find_rooms", "cooling_load", "mep_map", "get_privacy_mode",
                                 "cad_sessions", "cad_drawing_info", "cad_selection", "cad_tagged", "cad_result",
                                 "propose_norm", "propose_ductline", "export_boq", "propose_rooms", "propose_loads",
                                 "propose_units", "propose_load_units", "propose_routes", "propose_water_sizes",
                                 "get_unit_profiles", "set_unit_profile", "move_unit", "propose_risers",
                                 "review_read", "review_edit"})
        # the CAD bridge over stdio: no session in the (empty) bridge home -> the model is told to start HVACAIBRIDGE
        self.assertEqual(sessions.structured_content["count"], 0)
        self.assertTrue(no_cad.is_error)
        self.assertIn("HVACAIBRIDGE", no_cad.content[0].text)
        self.assertFalse(prof.is_error)
        data = json.loads(prof.content[0].text)
        self.assertEqual(data["layers"][0]["layer"], "A-Tuong")
        self.assertTrue(bad.is_error)
        self.assertIn("failed", bad.content[0].text)
        self.assertFalse(img.is_error)
        self.assertEqual({c.type for c in img.content}, {"image", "text"})
        self.assertTrue((self.tmp / "work" / "mcp_server.log").is_file())

    def test_stdio_annotations_structured_output_prompt_and_progress(self):
        from mcp import Client
        from mcp.client.stdio import StdioServerParameters

        params = StdioServerParameters(
            command=sys.executable, args=[str(REPO / "mcp_server.py")], cwd=str(REPO),
            env={"AITOOLS_CONFIG": os.environ["AITOOLS_CONFIG"]})
        seen = []

        async def on_progress(progress, total, message):
            seen.append((progress, total, message))

        async def go():
            async with Client(params) as client:
                tools = {t.name: t for t in (await client.list_tools()).tools}
                prompts = {p.name: p for p in (await client.list_prompts()).prompts}
                prompt = await client.get_prompt("hvac_assistant", {"drawing": "plan.dxf"})
                bare_prompt = await client.get_prompt("hvac_assistant")
                with_token = await client.call_tool("drawing_overview", {"drawing": str(self.dxf)},
                                                    progress_callback=on_progress)
                no_token = await client.call_tool("drawing_overview", {"drawing": str(self.dxf)})
                conv = await client.call_tool("convert_dwg", {"drawing": str(self.dxf)})
                privacy_mode = await client.call_tool("get_privacy_mode", {})
                listed = await client.call_tool("list_drawings", {})
                return tools, prompts, prompt, bare_prompt, with_token, no_token, conv, privacy_mode, listed

        tools, prompts, prompt, bare_prompt, with_token, no_token, conv, privacy_mode, listed = asyncio.run(go())

        self.assertEqual(len(tools), 29)
        proposals = {"propose_norm", "propose_ductline", "export_boq", "propose_rooms", "propose_loads", "propose_units",
                     "propose_load_units", "propose_routes", "propose_water_sizes", "set_unit_profile", "move_unit", "propose_risers",
                     "review_edit"}
        for name, t in tools.items():
            a = t.annotations
            self.assertIsNotNone(a, name)
            # the CAD-bridge proposals change the open drawing (or write the BOQ) after the user's Yes / Save in CAD
            self.assertEqual(a.read_only_hint, name not in proposals, name)
            self.assertEqual(a.destructive_hint, name in proposals, name)
            self.assertFalse(a.open_world_hint, name)
            self.assertIsNotNone(a.idempotent_hint, name)
            self.assertNotIn("ctx", t.input_schema.get("properties", {}), name)
        self.assertFalse(tools["render_region"].annotations.idempotent_hint)
        self.assertTrue(tools["layer_profile"].annotations.idempotent_hint)
        # structured output on every tool except the image tool
        for name, t in tools.items():
            if name == "render_region":
                self.assertIsNone(t.output_schema)
            else:
                self.assertEqual(t.output_schema.get("type"), "object", name)
        self.assertIn("views", tools["drawing_overview"].output_schema["properties"])
        self.assertIn("mode", tools["get_privacy_mode"].output_schema["required"])

        self.assertIn("hvac_assistant", prompts)
        self.assertEqual([a.name for a in prompts["hvac_assistant"].arguments], ["drawing"])
        self.assertFalse(prompts["hvac_assistant"].arguments[0].required)
        text = prompt.messages[0].content.text
        for word in ("get_privacy_mode", "list_drawings", "drawing_overview", "layer_profile", "render_region",
                     "find_rooms", "cooling_load", "mep_map", "placeholder", "plan.dxf",
                     "HVACAIBRIDGE", "cad_sessions", "propose_norm", "propose_ductline", "export_boq", "cad_result"):
            self.assertIn(word, text)
        self.assertNotIn("plan.dxf", bare_prompt.messages[0].content.text)

        # Phase C2 (docs/SIZING_REVIEW_PLAN.md): propose_rooms opens the review window by default, cad_result reads its end.
        review = tools["propose_rooms"].input_schema["properties"]["review"]
        self.assertEqual((review.get("type"), review.get("default")), ("boolean", True))
        self.assertNotIn("review", tools["propose_rooms"].input_schema.get("required", []))
        self.assertNotIn("review", tools["propose_loads"].input_schema["properties"])      # the other proposals are unchanged
        rooms_doc = tools["propose_rooms"].description
        for word in ("review_open", "review_id", "cad_result", "Commit", "Cancel", "abandoned", "review=false"):
            self.assertIn(word, rooms_doc)
        result_doc = tools["cad_result"].description
        for word in ("review_open", "committed", "cancelled", "abandoned"):
            self.assertIn(word, result_doc)
        for word in ("review_open", "review_id", "committed", "abandoned", "HVAC-ROOM-DRAFT", "review=false"):
            self.assertIn(word, text)
        self.assertEqual(set(tools["cad_result"].output_schema["properties"]) >= {"state", "status"}, True)

        # Phase D2: propose_load_units is the loads + units review (no Yes/No path), documented for the model.
        lu = tools["propose_load_units"]
        self.assertTrue({"safety_factor", "max_kw", "max_units", "clearance", "tolerance_pct", "review"} <= set(lu.input_schema["properties"]))
        self.assertEqual((lu.input_schema["properties"]["review"].get("type"), lu.input_schema["properties"]["review"].get("default")),
                         ("boolean", True))
        for word in ("review_open", "review_id", "cad_result", "Commit", "Cancel", "abandoned", "PLACEHOLDER", "propose_routes"):
            self.assertIn(word, lu.description)
        for word in ("propose_load_units", "review_open"):
            self.assertIn(word, text)
        self.assertIn("propose_load_units", tools["cad_result"].description)

        # propose_routes pick_ports: optional, documented (the user picks the ports in CAD, `ports` tells the source).
        routes = tools["propose_routes"]
        self.assertIn("pick_ports", routes.input_schema["properties"])
        self.assertNotIn("pick_ports", routes.input_schema.get("required", []))
        for word in ("pick_ports", "missing", "highlighted", "Esc", "ASSUMPTIONS", "`ports`", "picked", "insertion"):
            self.assertIn(word, routes.description)
        self.assertIn("pick_ports", text)

        # the JSON text content is unchanged and structuredContent carries the same keys
        for result in (with_token, no_token, conv, privacy_mode):
            self.assertFalse(result.is_error, result.content)
            self.assertEqual(result.structured_content, json.loads(result.content[0].text))
        self.assertFalse(json.loads(with_token.content[0].text)["cached"])
        self.assertTrue(json.loads(no_token.content[0].text)["cached"])
        self.assertEqual(json.loads(conv.content[0].text)["note"], "already a DXF")
        self.assertEqual(listed.structured_content, {"result": []})

        # progress: sent with a token, increasing, ending at the total
        self.assertGreaterEqual(len(seen), 3, seen)
        values = [p for p, _, _ in seen]
        self.assertEqual(values, sorted(set(values)))
        self.assertTrue(all(total == 100 for _, total, _ in seen))
        self.assertEqual(values[-1], 100)
        self.assertTrue(any("DXF loaded" in (m or "") for _, _, m in seen))


class StructuredOutputTests(Base):
    def test_real_results_pass_the_output_schemas_in_process(self):
        sys.path.insert(0, str(REPO))
        import mcp_server
        from mcp import Client
        from tests.test_mep_normalize import build_mep
        mep_dxf = self.tmp / "mep.dxf"
        build_mep(mep_dxf)

        async def go():
            async with Client(mcp_server.server) as client:
                prof = await client.call_tool("layer_profile", {"drawing": str(self.dxf), "region": REGION})
                found = await client.call_tool("find_rooms", {"drawing": str(self.dxf), "region": REGION,
                                                              "wall_layers": WALLS, "include_polygons": True})
                rooms_json = json.loads(found.content[0].text)["rooms_json"]
                cool = await client.call_tool("cooling_load", {"rooms_json": rooms_json})
                mep = await client.call_tool("mep_map", {"drawing": str(mep_dxf)})
                return prof, found, cool, mep

        for result in asyncio.run(go()):
            self.assertFalse(result.is_error, result.content)
            self.assertEqual(result.structured_content, json.loads(result.content[0].text))


class ProgressTests(Base):
    def test_convert_reports_increasing_progress(self):
        dwg = self.tmp / "CAD" / "P.dwg"
        dwg.write_bytes(b"fake dwg")
        seen = []
        drawings.convert_dwg("P.dwg", lambda src, out: shutil.copyfile(self.dxf, out),
                             progress=lambda f, m: seen.append((f, m)))
        self.assertEqual(seen[0][0], 0.0)
        self.assertEqual(seen[-1], (1.0, "DXF cached"))
        seen.clear()
        drawings.convert_dwg("P.dwg", progress=lambda f, m: seen.append((f, m)))   # cached, no converter run
        self.assertEqual(seen, [(1.0, "converted DXF found in the cache")])

    def test_scaled_maps_a_stage_into_its_range(self):
        seen = []
        part = drawings.scaled(lambda f, m: seen.append(f), 0.5, 1.0)
        part(0.0, "a")
        part(0.5, "b")
        part(2.0, "c")
        self.assertEqual(seen, [0.5, 0.75, 1.0])
        drawings.scaled(None, 0, 1)(0.3, "nothing happens")

    def test_running_accoreconsole_ticks_and_is_killed_on_timeout(self):
        seen = []
        with mock.patch.object(drawings, "ACCORE_TICK_S", 0.1):
            drawings._run_accore([sys.executable, "-c", "import time; time.sleep(0.6)"], 30,
                                 lambda f, m: seen.append(f))
            self.assertGreaterEqual(len(seen), 2)
            self.assertEqual(seen, sorted(seen))
            self.assertTrue(all(0 < f < 1 for f in seen))
            with self.assertRaises(subprocess.TimeoutExpired):
                drawings._run_accore([sys.executable, "-c", "import time; time.sleep(30)"], 0.3,
                                     drawings.no_progress)

    def test_server_progress_is_a_no_op_without_a_request(self):
        sys.path.insert(0, str(REPO))
        import mcp_server
        self.assertIsNone(mcp_server._progress(None))
        result = mcp_server.drawings.convert_dwg(str(self.dxf), progress=mcp_server._progress(None))
        self.assertEqual(result["note"], "already a DXF")


class FakeKey:
    def __init__(self, node):
        self.node = node

    def __enter__(self):
        return self

    def __exit__(self, *exc):
        return False


def fake_winreg(tree):
    """A winreg stand-in over {"keys": {name: node}, "values": {name: value}} nodes."""
    mod = types.ModuleType("winreg")
    mod.HKEY_LOCAL_MACHINE = "HKLM"
    mod.KEY_READ = 0x20019
    mod.KEY_WOW64_64KEY = 0x0100
    mod.access = []

    def open_key(key, sub, reserved=0, access=0):
        node = tree if key == "HKLM" else key.node
        for part in sub.split("\\"):
            if part not in node.get("keys", {}):
                raise FileNotFoundError(sub)
            node = node["keys"][part]
        mod.access.append(access)
        return FakeKey(node)

    def enum_key(key, i):
        names = list(key.node.get("keys", {}))
        if i >= len(names):
            raise OSError("no more")
        return names[i]

    def query_value(key, name):
        values = key.node.get("values", {})
        if name not in values:
            raise FileNotFoundError(name)
        return values[name], 1

    mod.OpenKey, mod.EnumKey, mod.QueryValueEx = open_key, enum_key, query_value
    return mod


def product(location=None, name=None):
    values = {}
    if location is not None:
        values["AcadLocation"] = location
    if name is not None:
        values["ProductName"] = name
    return {"values": values}


class RegistryDiscoveryTests(Base):
    def setUp(self):
        super().setUp()
        self.root = self.tmp / "Autodesk"
        self.a21 = self.root / "AutoCAD 2021"
        self.a24 = self.tmp / "elsewhere" / "AutoCAD 2024"
        self.a25 = self.tmp / "elsewhere" / "AutoCAD 2025"
        self.a23 = self.root / "AutoCAD 2023"
        for folder in (self.a21, self.a24, self.a25, self.a23):
            folder.mkdir(parents=True)
            (folder / "accoreconsole.exe").write_bytes(b"")
        self.tree = {"keys": {"SOFTWARE": {"keys": {"Autodesk": {"keys": {"AutoCAD": {"keys": {
            "R24.0": {"keys": {"ACAD-4101": product(),
                               "ACAD-4101:409": product(str(self.a21), "AutoCAD 2021 - English"),
                               "InstalledProducts": product(str(self.tmp / "nope"))}},
            "R24.3": {"keys": {"ACAD-7101:409": product(str(self.a24) + "\\")}},     # year from R24.3
            "R25.0": {"keys": {"ACAD-8101:409": product(str(self.a25), "AutoCAD 2025 - English")}},
            "R99.9": {"keys": {"ACAD-9101:409": product(str(self.tmp / "unknown"))}},  # no year: skipped
        }}}}}}}}

    def discover(self, tree):
        reg = fake_winreg(tree)
        with mock.patch.dict(sys.modules, {"winreg": reg}), mock.patch.object(drawings, "ACAD_ROOT", self.root):
            return drawings.registry_installs(), drawings.find_accoreconsole(), reg

    def test_registry_installs_and_years(self):
        installs, _, reg = self.discover(self.tree)
        self.assertEqual(sorted(y for y, _ in installs), ["2021", "2024", "2025"])
        self.assertEqual(dict(installs)["2024"], self.a24)
        self.assertTrue(reg.access)
        self.assertTrue(all(a == reg.KEY_READ | reg.KEY_WOW64_64KEY for a in reg.access))   # read-only

    def test_acad_order_first_then_other_versions_newest_first_no_duplicates(self):
        _, exes, _ = self.discover(self.tree)
        # default acad_order 2023, 2021, 2024: 2023 only from the folder fallback, 2021 found twice
        self.assertEqual(exes, [self.a23 / "accoreconsole.exe", self.a21 / "accoreconsole.exe",
                                self.a24 / "accoreconsole.exe", self.a25 / "accoreconsole.exe"])
        self.write_config(acad_order=["2024"])
        _, exes, _ = self.discover(self.tree)
        self.assertEqual(exes, [self.a24 / "accoreconsole.exe", self.a25 / "accoreconsole.exe",
                                self.a21 / "accoreconsole.exe"])

    def test_without_registry_the_folder_fallback_remains(self):
        _, exes, _ = self.discover({"keys": {}})
        self.assertEqual(exes, [self.a23 / "accoreconsole.exe", self.a21 / "accoreconsole.exe"])

    def test_release_year_mapping(self):
        self.assertEqual(drawings._release_year("R24.0", None), "2021")
        self.assertEqual(drawings._release_year("R24.1", None), "2022")
        self.assertEqual(drawings._release_year("R24.2", None), "2023")
        self.assertEqual(drawings._release_year("R24.3", ""), "2024")
        self.assertEqual(drawings._release_year("R25.0", None), "2025")
        self.assertEqual(drawings._release_year("R24.3", "AutoCAD 2024 - English"), "2024")
        self.assertIsNone(drawings._release_year("R99.9", "AutoCAD LT"))


if __name__ == "__main__":
    unittest.main()
