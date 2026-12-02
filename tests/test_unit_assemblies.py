import json
import shutil
import unittest
import uuid
from pathlib import Path

import ezdxf

import unit_assemblies as ua

REPO = Path(__file__).resolve().parents[1]
VRV_DUCTED_KW = ["2.2", "2.8", "3.6", "4.5", "5.6", "7.1", "9.0", "11.2", "14.0", "16", "22.4", "28.0"]
SUPPLY = "EIA_1 SUPPLY AIR"
RETURN = "EIA_1 RETURN AIR"


def rect_block(doc, name: str, w: float, h: float):
    block = doc.blocks.new(name)
    block.add_lwpolyline([(-w / 2, -h / 2), (w / 2, -h / 2), (w / 2, h / 2), (-w / 2, h / 2)], close=True)
    return block


def zigzag(x0: float, x1: float, y: float = 0.0, n: int = 12) -> list:
    """A flexible-duct symbol: `n` vertices alternating around y from x0 to x1."""
    step = (x1 - x0) / (n - 1)
    return [(x0 + i * step, y + (30 if i % 2 else -30)) for i in range(n)]


def build_template(path: Path) -> None:
    """Template with ducted units rotated 270 (local +Y is world +X), each with its own assembly."""
    doc = ezdxf.new("R2013")
    for layer in (SUPPLY, RETURN, "EIA_1 MECHANICAL EQUIPMENT"):
        doc.layers.add(layer)
    msp = doc.modelspace()
    for name in ("FCU-2.2 kW", "FCU-2.8 kW", "FCU-4.5 kW", "FCU-23.0 kW"):
        rect_block(doc, name, 656, 850)
    rect_block(doc, "Sa box-400x400x300", 400, 400)
    rect_block(doc, "Ra box 400x500x300", 400, 400)
    rect_block(doc, "Supply Air Diffuser", 300, 300)
    rect_block(doc, "Return Air Grill", 300, 300)
    rect_block(doc, "VCD D300", 100, 300)
    # anonymous copies of the dynamic blocks, pointing at their definitions as AutoCAD writes them
    for anon, true in (("*U91", "Supply Air Diffuser"), ("*U90", "Return Air Grill")):
        rect_block(doc, anon, 300, 300)
        doc.block_records.get(anon).set_xdata("AcDbBlockRepBTag", [(1070, 1), (1005, doc.block_records.get(true).dxf.handle)])

    def unit(name: str, x: float, y: float):
        return msp.add_blockref(name, (x, y), dxfattribs={"rotation": 270, "layer": "EIA_1 MECHANICAL EQUIPMENT"})

    def assembly(name: str, x: float, y: float, vcd: bool = False, diffusers: bool = True):
        unit(name, x, y)
        msp.add_blockref("Sa box-400x400x300", (x + 625, y), dxfattribs={"layer": SUPPLY})
        msp.add_blockref("Ra box 400x500x300", (x - 625, y), dxfattribs={"layer": RETURN})
        if not diffusers:
            return
        msp.add_lwpolyline(zigzag(x + 825, x + 2400, y), dxfattribs={"layer": SUPPLY})
        msp.add_lwpolyline(zigzag(x - 825, x - 2400, y), dxfattribs={"layer": RETURN})
        msp.add_blockref("*U91", (x + 2500, y), dxfattribs={"layer": SUPPLY})
        msp.add_blockref("*U90", (x - 2500, y), dxfattribs={"layer": RETURN})
        if vcd:
            msp.add_blockref("VCD D300", (x + 875, y), dxfattribs={"layer": SUPPLY})

    assembly("FCU-2.2 kW", 0, 0, vcd=True)
    assembly("FCU-2.8 kW", 0, 5000, diffusers=False)
    assembly("FCU-4.5 kW", 0, 15000)
    assembly("FCU-4.5 kW", 20000, 15000)
    unit("FCU-23.0 kW", 0, 10000)           # a chiller unit: not part of the VRV ducted family
    # strays: a diffuser touching the middle of a flexible duct (not its end), a VCD far away
    msp.add_blockref("*U91", (1500, 180), dxfattribs={"layer": SUPPLY})
    msp.add_blockref("VCD D300", (9000, 9000), dxfattribs={"layer": SUPPLY})
    doc.saveas(path)


class AssemblyTests(unittest.TestCase):
    def setUp(self):
        root = REPO / ".tmp_test_runs"
        root.mkdir(exist_ok=True)
        self.tmp = root / f"ua_{uuid.uuid4().hex}"
        self.tmp.mkdir()
        self.addCleanup(shutil.rmtree, self.tmp, True)
        self.dxf = self.tmp / "template.dxf"
        build_template(self.dxf)
        self.data = ua.extract(ua.ax.load_drawing(self.dxf))

    def find(self, model: str, variant: str) -> dict:
        for item in self.data["assemblies"]:
            if item["model"] == model and item["variant"] == variant:
                return item
        self.fail("no assembly %s %s in %s" % (model, variant, [(a["model"], a["variant"]) for a in self.data["assemblies"]]))

    def test_units_found_and_chiller_ignored(self):
        models = sorted((a["model"], a["variant"]) for a in self.data["assemblies"])
        self.assertEqual(models, [("FCU-2.2 kW", "1"), ("FCU-2.8 kW", "0"), ("FCU-4.5 kW", "1"), ("FCU-4.5 kW", "1b")])
        self.assertTrue(all(a["family"] == "FCU-DUCT" for a in self.data["assemblies"]))

    def test_parts_by_connectivity(self):
        item = self.find("FCU-2.2 kW", "1")
        kinds = sorted(p["kind"] for p in item["parts"])
        self.assertEqual(kinds, ["box", "box", "diffuser", "diffuser", "flex", "flex", "vcd"])
        self.assertEqual((item["n_supply"], item["n_return"], item["has_vcd"]), (1, 1, True))
        handles = {p["handle"] for p in item["parts"]}
        self.assertEqual(len(handles), 7)   # the stray diffuser and the far VCD are not claimed

    def test_boxes_only_sample(self):
        item = self.find("FCU-2.8 kW", "0")
        self.assertEqual(sorted(p["kind"] for p in item["parts"]), ["box", "box"])
        self.assertEqual((item["n_supply"], item["n_return"]), (0, 0))

    def test_local_frame_of_a_rotated_unit(self):
        item = self.find("FCU-2.2 kW", "1")
        sa = next(p for p in item["parts"] if p["block"].startswith("Sa box"))
        ra = next(p for p in item["parts"] if p["block"].startswith("Ra box"))
        # unit rotated 270: world +X is local +Y
        self.assertEqual(sa["offset"], [0.0, 625.0])
        self.assertEqual(ra["offset"], [0.0, -625.0])
        self.assertEqual(sa["rotation"], 90.0)   # block rotation 0 minus the unit's 270
        self.assertEqual(item["unit"]["footprint"], [-328.0, -425.0, 328.0, 425.0])
        self.assertEqual(item["unit"]["rotation"], 270.0)

    def test_true_name_of_anonymous_dynamic_block(self):
        item = self.find("FCU-2.2 kW", "1")
        diffusers = {p["role"]: p for p in item["parts"] if p["kind"] == "diffuser"}
        self.assertEqual(diffusers["supply"]["block"], "*U91")
        self.assertEqual(diffusers["supply"]["true_name"], "Supply Air Diffuser")
        self.assertEqual(diffusers["return"]["true_name"], "Return Air Grill")

    def test_flexible_duct_vertices_and_ends(self):
        item = self.find("FCU-2.2 kW", "1")
        by_id = {p["id"]: p for p in item["parts"]}
        flexes = [p for p in item["parts"] if p["kind"] == "flex"]
        self.assertEqual(len(flexes), 2)
        supply = next(p for p in flexes if p["role"] == "supply")
        self.assertEqual(len(supply["vertices"]), 12)
        self.assertAlmostEqual(supply["chord_mm"], 1576.1, delta=0.5)   # 1575 along the duct, 60 across the zigzag
        self.assertEqual(by_id[supply["start"]]["kind"], "vcd")      # the VCD sits at the box end of the supply flexible duct
        self.assertEqual(by_id[supply["end"]]["kind"], "diffuser")
        ret = next(p for p in flexes if p["role"] == "return")
        self.assertEqual(by_id[ret["start"]]["kind"], "box")
        self.assertEqual(by_id[ret["end"]]["role"], "return")
        self.assertAlmostEqual(supply["vertices"][0][1], 825.0, delta=1.0)   # local Y runs along world X

    def test_variant_letters_for_equal_counts(self):
        a = self.find("FCU-4.5 kW", "1")
        b = self.find("FCU-4.5 kW", "1b")
        self.assertGreater(a["unit"]["world"][0], b["unit"]["world"][0])   # the sample farthest right keeps the plain id

    def test_cli_writes_json(self):
        out = self.tmp / "out.json"
        self.assertEqual(ua.main(["--template", str(self.dxf), "--out", str(out)]), 0)
        data = json.loads(out.read_text(encoding="utf-8"))
        self.assertEqual(data["version"], ua.SCHEMA_VERSION)
        self.assertEqual(len(data["assemblies"]), 4)
        self.assertEqual(data["source"], "template.dxf")
        self.assertTrue(self.dxf.is_file())   # the input is only read

    def test_unit_names(self):
        self.assertEqual(ua.parse_unit("FCU-2.2 kW")["family"], "FCU-DUCT")
        self.assertEqual(ua.parse_unit("FCU-28.0 kW")["kw"], 28.0)
        self.assertIsNone(ua.parse_unit("FCU-23.0 kW"))
        self.assertIsNone(ua.parse_unit("FCU-117 kW"))
        self.assertIsNone(ua.parse_unit("FCU-CAS-2.8 kW"))
        self.assertEqual(ua.parse_unit("IU-5.0 kW")["family"], "IU-DUCT")
        self.assertIsNone(ua.parse_unit("IU-CAS 5.0 kW"))
        idu = ua.parse_unit("IDU-100000 BTUH")
        self.assertEqual((idu["family"], idu["btuh"]), ("IDU", 100000))


class CommittedFileTests(unittest.TestCase):
    """The committed unit_assemblies.json / unit_profiles.json (rerun unit_assemblies.py when the template changes)."""

    @classmethod
    def setUpClass(cls):
        cls.data = json.loads((REPO / "unit_assemblies.json").read_text(encoding="utf-8"))
        cls.profiles = json.loads((REPO / "unit_profiles.json").read_text(encoding="utf-8"))

    def test_every_vrv_ducted_model_has_an_assembly(self):
        models = {a["model"] for a in self.data["assemblies"] if a["family"] == "FCU-DUCT"}
        self.assertEqual(models, {"FCU-%s kW" % kw for kw in VRV_DUCTED_KW})

    def test_every_vrv_ducted_model_has_diffusers(self):
        for kw in VRV_DUCTED_KW:
            samples = [a for a in self.data["assemblies"] if a["model"] == "FCU-%s kW" % kw and a["n_supply"] > 0]
            self.assertTrue(samples, "FCU-%s kW has no sample with a supply diffuser" % kw)

    def test_local_units_have_assemblies(self):
        self.assertEqual({a["model"] for a in self.data["assemblies"] if a["family"] == "IU-DUCT"},
                         {"IU-%s kW" % kw for kw in ("5.0", "6.0", "7.1", "10.0", "12.5", "14.0")})
        self.assertEqual({a["model"] for a in self.data["assemblies"] if a["family"] == "IDU"},
                         {"IDU-%d BTUH" % b for b in (100000, 120000, 160000, 180000, 200000)})

    def test_variant_ids_are_unique_per_model_and_parts_resolve(self):
        seen = set()
        for a in self.data["assemblies"]:
            key = (a["family"], a["model"], a["variant"])
            self.assertNotIn(key, seen)
            seen.add(key)
            ids = {p["id"] for p in a["parts"]}
            self.assertEqual(len(ids), len(a["parts"]))
            self.assertTrue(all(p["handle"] for p in a["parts"]))
            for p in a["parts"]:
                for end in ("start", "end"):
                    if p.get(end):
                        self.assertIn(p[end], ids)
                if p["kind"] == "diffuser":
                    self.assertTrue(p["true_name"] and not p["true_name"].startswith("*"), (a["model"], p["handle"], p["true_name"]))
                    self.assertIn(p["role"], ("supply", "return"))
                if p["kind"] == "flex":
                    self.assertGreaterEqual(len(p["vertices"]), ua.FLEX_MIN_VERTICES)

    def test_profiles_cover_the_room_types(self):
        types = self.profiles["profiles"]
        self.assertEqual(set(types), {"bedroom", "living", "office", "meeting", "corridor", "other"})
        variants = {(a["family"], a["variant"]) for a in self.data["assemblies"]}
        for name, row in types.items():
            self.assertIn((row["family"], row["variant"]), variants, name)
            self.assertLessEqual(row["flex_mm"], self.profiles["max_flex_mm"], name)
            self.assertGreater(row["offset_mm"], 0, name)
        self.assertLessEqual(self.profiles["max_flex_mm"], 3000)


if __name__ == "__main__":
    unittest.main()
