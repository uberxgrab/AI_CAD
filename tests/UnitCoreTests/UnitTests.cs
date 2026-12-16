using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using HvacAiCadAddin.Load;
using HvacAiCadAddin.Units;
using PipeCoreTests;

namespace UnitCoreTests
{
    internal static class UnitTests
    {
        private const double W = 950, H = 950;

        public static void Run()
        {
            Check.Case("catalog", CatalogChecks);
            Check.Case("unit families catalog", FamilyCatalog);
            Check.Case("unit families choice", FamilyChoose);
            Check.Case("local outdoor pairing", LocalPairing);
            Check.Case("choose one unit", ChooseOne);
            Check.Case("choose tolerance", ChooseTolerance);
            Check.Case("choose split", ChooseSplit);
            Check.Case("choose limits", ChooseLimits);
            Check.Case("choose with a pinned model / number (plan P1)", ChoosePinnedCase);
            Check.Case("settings round trip", SettingsRoundTrip);
            Check.Case("settings bad values", SettingsBad);
            Check.Case("room and load tags", Tags);
            Check.Case("dominant angle", DominantAngle);
            Check.Case("pole", Pole);
            Check.Case("place one in rectangle", OneInRectangle);
            Check.Case("place two in long room", TwoInLongRoom);
            Check.Case("place in rotated room", RotatedRoom);
            Check.Case("place in L room", LRoom);
            Check.Case("place in narrow room", NarrowRoom);
            Check.Case("place in tiny room", TinyRoom);
            Check.Case("insertion point", Insertion);
            Check.Case("cassette footprint from the block definition (F0)", DrawnFootprint);
            Check.Case("local outdoor units are plan views", OutdoorPlanViews);
            Check.Case("assembly files load", AssemblyLoad);
            Check.Case("extractor matches the golden table of the former unit_assemblies.json", AssemblyGolden);
            Check.Case("assembly fit: rigid, reducer, flex last, too deep (U4b)", AssemblyFitting);
            Check.Case("local outdoor units: identify, line layout (U4c)", LocalOutdoorCase);
            Check.Case("assembly pick", AssemblyPick);
            Check.Case("assembly place", AssemblyPlace);
            Check.Case("assembly flex length", AssemblyFlex);
            Check.Case("assembly flex length keeps the sample layout sideways (regression 05/12)", AssemblyFlexNoSideways);
            Check.Case("assembly flex length puts the diffusers of a role in one row (user 05/12)", AssemblyFlexOneRow);
            Check.Case("assembly checks", AssemblyChecksCase);
            Check.Case("wall choice", WallChoiceCase);
            Check.Case("wall-backed placement", BackedPlacement);
            Check.Case("ducted placement", DuctedCase);
            Check.Case("move a unit with its assembly (U5)", UnitMoveCase);
            Check.Case("flexible duct symbol: the template samples' rule (P2)", FlexSampleRule);
            Check.Case("flexible duct symbol: straight, bend, limits, names (P2)", FlexBuildCase);
            Check.Case("flexible duct along many bends, arcs and lines; centre length", FlexAlongCase);
            Check.Case("flexible duct with flat ends: the edges on the ends of the line", FlexFlatCase);
            Check.Case("flexible duct reconnect after a part moved (P2)", FlexReconnectCase);
            Check.Case("assembly reach: rigid duct first, then flexible ducts, room limit (P3)", AssemblyReachCase);
            Check.Case("rigid duct lengthened after diffusers moved further (P3)", AssemblyStretchCase);
            Check.Case("move a unit keeping its supply diffusers (P3, keep_diffusers)", KeepDiffusersCase);
            Check.Case("diffusers recognised by name and carried by a rigid duct (S0 of UNIT_SPACING_PLAN)", DiffuserNameAndCarrierCase);
            Check.Case("a carried diffuser moves with the duct end: reach, cut, keep_diffusers (S0)", CarriedDiffuserPlacementCase);
            Check.Case("unit grid: rows, pitch, cells, ranges (S1 of UNIT_SPACING_PLAN)", UnitGridCase);
            Check.Case("cassette grid: fixed gaps, partial row, auto = slabs (S2)", CassetteGridCase);
            Check.Case("cassette grid: wall, gap and fit conflicts (S2)", CassetteGridConflicts);
            Check.Case("backed units: wall distance, gap along, rows, conflicts (S2)", BackedGridCase);
            Check.Case("ducted: wall by diffuser edge, gap along, rows, overlap (S3a)", DuctedSpacingCase);
            Check.Case("settings: wall / gaps / rows text, clearance alias, ranges (S2)", SettingsSpacingCase);
            Check.Case("ducted: gap between the diffusers of one unit (S3b)", InUnitDiffuserGapCase);
            Check.Case("row facing: settings text, profile keys, precedence (F1 of UNIT_FACING_PLAN)", RowFacingSettingsCase);
            Check.Case("ducted rows face / back: rotations, gaps at diffuser edges, wall, centring (F1)", DuctedFacingCase);
            Check.Case("cassette rows face / back: rotations across the rows, 3000 mm default (F1)", CassetteFacingCase);
            Check.Case("gap_back_mm: settings text, profile keys, precedence (B1 of UNIT_BACKGAP_PLAN)", GapBackSettingsCase);
            Check.Case("ducted rows: gap_back_mm at rear pairs, nearest solid part (B1)", DuctedGapBackCase);
            Check.Case("cassette rows: gap_back_mm at rear pairs, notes (B1)", CassetteGapBackCase);
        }

        // ---- S1 of docs/UNIT_SPACING_PLAN.md

        private static void UnitGridCase()
        {
            int cols;
            Check.Equal("count 2 -> 1 row", 1, UnitGrid.Shape(2, 0, 10000, 8000, out cols));
            Check.Equal("count 3 -> 1 row", 1, UnitGrid.Shape(3, 0, 10000, 8000, out cols));
            Check.Equal("count 3 cols", 3, cols);
            Check.Equal("6 in 10x8 -> 2 rows", 2, UnitGrid.Shape(6, 0, 10000, 8000, out cols));
            Check.Equal("6 in 10x8 -> 3 cols", 3, cols);
            Check.Equal("ratio >= 2 -> 1 row", 1, UnitGrid.Shape(8, 0, 20000, 5000, out cols));
            Check.Equal("ratio >= 2 cols", 8, cols);
            Check.Equal("7 in 2 rows", 2, UnitGrid.Shape(7, 2, 10000, 8000, out cols));
            Check.Equal("7 in 2 rows cols", 4, cols);
            Check.Equal("row counts 4,3", "4,3", string.Join(",", UnitGrid.RowCounts(7, 2, cols)));
            Check.Equal("rows > count clamped", 3, UnitGrid.Shape(3, 10, 10000, 8000, out cols));
            Check.Equal("rows > count cols", 1, cols);
            Check.Equal("count 0", 0, UnitGrid.Shape(0, 2, 1, 1, out cols));
            Check.Equal("count 0 cols", 0, cols);

            bool fits; double used;
            var p = UnitGrid.Pitch(1000, 500, 10000, 3, out fits, out used);
            Check.True("pitch fits", fits);
            Check.Near("pitch gap used", 500, used);
            Check.Near("pitch centred first", 5000 - 1500, p[0]);
            Check.Near("pitch centred last", 5000 + 1500, p[2]);
            p = UnitGrid.Pitch(1000, 2000, 5000, 3, out fits, out used);
            Check.True("shrunk gap fits", fits);
            Check.Near("shrunk gap", 1000, used);
            Check.Near("shrunk first", 500, p[0]);
            p = UnitGrid.Pitch(1000, 1000, 3500, 3, out fits, out used);
            Check.True("below 300 falls back, no fit", !fits);
            Check.Near("fallback equal spread", 3500 * 0.5 / 3, p[0]);
            Check.Near("fallback gap", 3500.0 / 3 - 1000, used);
            p = UnitGrid.Pitch(1000, 0, 6000, 3, out fits, out used);
            Check.True("gap 0 fits", fits);
            Check.Near("gap 0 spread", 3000, p[1]);
            Check.Near("gap 0 gap", 1000, used);
            UnitGrid.Pitch(1000, 0, 3500, 3, out fits, out used);
            Check.True("gap 0 does not fit", !fits);
            p = UnitGrid.Pitch(1000, 500, 4000, 1, out fits, out used);
            Check.Near("one item centred", 2000, p[0]);

            var cells = UnitGrid.Cells(100, 200, 700, 600, 2, 3);
            Check.Equal("cell count", 6, cells.Length);
            Check.Near("cell 0 centre U", 200, cells[0].CenterU);
            Check.Near("cell 0 centre V", 300, cells[0].CenterV);
            Check.Near("cell 5 centre U", 600, cells[5].CenterU);
            Check.Near("cell 5 centre V", 500, cells[5].CenterV);
            Check.Equal("cell 4 row", 1, cells[4].Row);
            Check.Equal("cell 4 col", 1, cells[4].Col);

            string w;
            Check.True("gap 0 valid", UnitGrid.ValidGap(0, out w) && w == null);
            Check.True("gap 300 valid", UnitGrid.ValidGap(300, out w) && w == null);
            Check.True("gap 100 warned", UnitGrid.ValidGap(100, out w) && w != null);
            Check.True("gap 10000 valid", UnitGrid.ValidGap(10000, out w));
            Check.True("gap 10001 refused", !UnitGrid.ValidGap(10001, out w));
            Check.True("gap -1 refused", !UnitGrid.ValidGap(-1, out w));
            Check.True("rows 0..10", UnitGrid.ValidRows(0) && UnitGrid.ValidRows(10) && !UnitGrid.ValidRows(11) && !UnitGrid.ValidRows(-1));
            Check.True("wall 0..5000", UnitGrid.ValidWall(0) && UnitGrid.ValidWall(5000) && !UnitGrid.ValidWall(5001) && !UnitGrid.ValidWall(-1));
            Check.Near("default wall unit", 0, UnitGrid.DefaultWallMm(true));
            Check.Near("default wall other", 2000, UnitGrid.DefaultWallMm(false));
        }

        // ---- S0 of docs/UNIT_SPACING_PLAN.md

        private static SampleEntity EInsert(string handle, string name, string layer, double x, double y, double rotation, double[] box, double length = 0)
        {
            return new SampleEntity { Handle = handle, Name = name, TrueName = name, Layer = layer, X = x, Y = y, Rotation = rotation, Box = box, LengthMm = length };
        }

        private static AssemblyPart ByName(AssemblySample sample, string trueName)
        {
            return sample.Parts.FirstOrDefault(p => p.TrueName == trueName);
        }

        private static void DiffuserNameAndCarrierCase()
        {
            const string sa = "EIA_1 SUPPLY AIR", ra = "EIA_1 RETURN AIR";
            Check.True("name: Supply Air Diffuser", AssemblyExtractor.IsDiffuserName("Supply Air Diffuser"));
            Check.True("name: linear slot", AssemblyExtractor.IsDiffuserName("HVAC-Linear Slot Diffuser_Return"));
            Check.True("name: Return Air Grill", AssemblyExtractor.IsDiffuserName("Return Air Grill"));
            Check.True("name: case-insensitive", AssemblyExtractor.IsDiffuserName("return air GRILL") && AssemblyExtractor.IsDiffuserName("LINEAR 200"));
            Check.True("name: louver, FD, silencer are not", !AssemblyExtractor.IsDiffuserName("Louver 700 - W") && !AssemblyExtractor.IsDiffuserName("FD 200x200")
                && !AssemblyExtractor.IsDiffuserName("silencer") && !AssemblyExtractor.IsDiffuserName(null));

            // unit at (1000, 2000): a supply REC_ duct up to y = 2800 with a diffuser on its end (no flexible duct), a return REC_ duct down to y = 1200
            // with a "Return Air Grill" on its end; a flexible duct above the supply duct with a diffuser touching its BODY and a louver touching it too
            List<double[]> zig = new List<double[]>();
            for (int i = 0; i < 10; i++)
                zig.Add(new[] { 1000.0 + (i % 2 == 0 ? -20 : 20), 2800.0 + i * 111.0, 0.0 });
            List<SampleEntity> entities = new List<SampleEntity>
            {
                EInsert("U1", "FCU-9.0 kW", "EIA_1 MECHANICAL EQUIPMENT", 1000, 2000, 0, new[] { 600.0, 1700.0, 1400.0, 2300.0 }),
                EInsert("D1", "REC_400x300", sa, 1000, 2300, 90, new[] { 800.0, 2300.0, 1200.0, 2800.0 }, 500),
                EInsert("D2", "HVAC-Linear Slot Diffuser", sa, 1000, 2850, 0, new[] { 600.0, 2790.0, 1400.0, 2890.0 }),
                EInsert("R1", "REC_400x350", ra, 1000, 1700, 270, new[] { 800.0, 1200.0, 1200.0, 1700.0 }, 500),
                EInsert("R2", "Return Air Grill", ra, 1000, 1150, 0, new[] { 600.0, 1100.0, 1400.0, 1210.0 }),
                new SampleEntity { Handle = "F1", Layer = sa, Points = zig, Box = new[] { 980.0, 2800.0, 1020.0, 3800.0 } },
                EInsert("D3", "Supply Air Diffuser", sa, 1000, 3050, 0, new[] { 600.0, 3000.0, 1400.0, 3100.0 }),
                EInsert("L1", "Louver 700 - W", sa, 1250, 3350, 0, new[] { 1000.0, 3300.0, 1500.0, 3400.0 })
            };
            AssemblyFile file = AssemblyExtractor.Extract(entities);
            Check.Equal("one sample", 1, file.Assemblies.Count);
            AssemblySample sample = file.Assemblies[0];
            AssemblyPart diffuser = sample.Parts.FirstOrDefault(p => p.Handle == "D2"), grill = sample.Parts.FirstOrDefault(p => p.Handle == "R2");
            AssemblyPart duct = sample.Parts.FirstOrDefault(p => p.Handle == "D1"), returnDuct = sample.Parts.FirstOrDefault(p => p.Handle == "R1");
            Check.True("the diffuser on the rigid duct is claimed", diffuser != null && diffuser.Kind == "diffuser" && diffuser.Role == "supply");
            Check.True("the diffuser is carried by the rigid duct", diffuser != null && duct != null && diffuser.On == duct.Id);
            Check.True("Return Air Grill is a carried return diffuser", grill != null && grill.Kind == "diffuser" && grill.Role == "return" && returnDuct != null && grill.On == returnDuct.Id);
            AssemblyPart bodyDiffuser = sample.Parts.FirstOrDefault(p => p.Handle == "D3");
            Check.True("a diffuser touching the body of a flexible duct is claimed (not carried: it is no duct)", bodyDiffuser != null && bodyDiffuser.On == null);
            Check.True("a louver touching the flexible duct is not claimed (as before)", sample.Parts.All(p => p.Handle != "L1"));
            Check.Equal("supply diffusers counted", 2, sample.SupplyCount);
            Check.Equal("return diffusers counted", 1, sample.ReturnCount);

            // without the new rule's reach: a diffuser at a flexible duct END is never carried, a diffuser name that touches nothing is not found
            List<SampleEntity> flexEnd = new List<SampleEntity>
            {
                EInsert("U1", "FCU-9.0 kW", "EIA_1 MECHANICAL EQUIPMENT", 1000, 2000, 0, new[] { 600.0, 1700.0, 1400.0, 2300.0 }),
                EInsert("D1", "REC_400x300", sa, 1000, 2300, 90, new[] { 800.0, 2300.0, 1200.0, 2800.0 }, 500),
                new SampleEntity { Handle = "F1", Layer = sa, Points = zig, Box = new[] { 980.0, 2800.0, 1020.0, 3800.0 } },
                EInsert("D2", "Supply Air Diffuser", sa, 1000, 3850, 0, new[] { 600.0, 3790.0, 1400.0, 3890.0 }),
                EInsert("D9", "Supply Air Diffuser", sa, 9000, 9000, 0, new[] { 8600.0, 8990.0, 9400.0, 9090.0 })
            };
            AssemblySample ended = AssemblyExtractor.Extract(flexEnd).Assemblies[0];
            AssemblyPart endDiffuser = ended.Parts.First(p => p.Handle == "D2");
            Check.True("a flexible duct's end diffuser is not carried", endDiffuser.On == null && ended.Parts.First(p => p.Kind == "flex").End == endDiffuser.Id);
            Check.True("a diffuser touching nothing is not found", ended.Parts.All(p => p.Handle != "D9"));
        }

        // supply side: REC_400x300 duct of 500 mm from the unit face (y = 300) to y = 800 (not a "diffuser" part: Kind duct) and a diffuser carried by it
        private static AssemblySample CarriedSample(bool atEnd)
        {
            AssemblyPart duct = Insert("p3", "duct", "supply", "REC_400x300", new[] { 0.0, 300.0 }, 90, new[] { -200.0, 300.0, 200.0, 800.0 }, 500);
            AssemblyPart diffuser = atEnd
                ? Insert("p4", "diffuser", "supply", "HVAC-Linear Slot Diffuser", new[] { 0.0, 850.0 }, 0, new[] { -400.0, 800.0, 400.0, 900.0 })
                : Insert("p4", "diffuser", "supply", "HVAC-Linear Slot Diffuser", new[] { 400.0, 370.0 }, 0, new[] { 200.0, 320.0, 600.0, 420.0 });   // beside the near half
            diffuser.On = "p3";
            return new AssemblySample
            {
                Family = "FCU-DUCT", Model = "FCU-X", Variant = "1", Kw = 9, SupplyCount = 1,
                Unit = new AssemblyUnit { Handle = "HU", Footprint = new[] { -400.0, -300.0, 400.0, 300.0 }, World = new[] { 0.0, 0.0 }, Scale = new[] { 1.0, 1.0 } },
                Parts = new List<AssemblyPart> { duct, diffuser }
            };
        }

        private static void CarriedDiffuserPlacementCase()
        {
            double[][] deep = RoomUpTo(5000);

            // reach: the duct is lengthened and the carried diffuser (also one beside the near half of the duct) goes out with its far end
            foreach (bool atEnd in new[] { true, false })
            {
                string what = atEnd ? "end: " : "beside: ";
                AssemblySample sample = CarriedSample(atEnd);
                PlacedAssembly flat = AssemblyFit.Place(sample, 0, 0, 0, false, 0, 3000, deep);
                double reach = AssemblyFit.SupplyReach(flat, 0);
                double y0 = CentreOf(flat, "p4")[1];
                PlacedAssembly longer = AssemblyFit.Place(sample, 0, 0, 0, false, 0, 3000, deep, reach + 500);
                Check.Near(what + "the duct 500 mm longer", 1000, longer.Sample.Part("p3").LengthMm, 1e-6);
                Check.Near(what + "the carried diffuser moved out with the duct end", y0 + 500, CentreOf(longer, "p4")[1], 1e-6);
                Check.Near(what + "reach reached", reach + 500, AssemblyFit.SupplyReach(longer, 0), 1e-6);
                Check.True(what + "the library sample is not changed", sample.Part("p4").Offset[1] == (atEnd ? 850 : 370) && sample.Part("p3").LengthMm == 500);
            }

            // cut for a shallow room: the diffuser at the end goes back with the duct
            AssemblySample end = CarriedSample(true);
            PlacedAssembly cut = AssemblyFit.Place(end, 0, 0, 0, false, 0, 3000, RoomUpTo(850));
            Check.Near("cut: the duct 50 mm shorter", 450, cut.Sample.Part("p3").LengthMm, 1e-6);
            Check.Near("cut: the diffuser went back with it", 800, CentreOf(cut, "p4")[1], 1e-6);
            Check.True("cut: nothing left outside the room", !OutsideWarning(cut, RoomUpTo(850)));

            // a duct is never cut so short that a carried diffuser leaves it: the diffuser beside the near half (y 320) allows 20 mm only
            AssemblySample beside = CarriedSample(false);
            PlacedAssembly stopped = AssemblyFit.Place(beside, 0, 0, 0, false, 0, 3000, RoomUpTo(700));
            Check.Near("beside: the cut stops at the diffuser", 480, stopped.Sample.Part("p3").LengthMm, 1e-6);
            Check.True("beside: the rest is reported", HasNote(stopped, "không vừa phòng"));
            AssemblySample plainBeside = CarriedSample(false);
            plainBeside.Part("p4").On = null;
            Check.Near("beside, not carried: the duct is cut as far as needed (as before)", 400, AssemblyFit.Place(plainBeside, 0, 0, 0, false, 0, 3000, RoomUpTo(700)).Sample.Part("p3").LengthMm, 1e-6);

            // keep_diffusers: the carried diffuser keeps its place along the duct, the duct end only follows sideways
            PlacedAssembly placed = AssemblyFit.Place(end, 0, 0, 0, false, 0, 3000, null);
            Dictionary<string, PartPose> poses;
            Dictionary<string, double> lengths;
            Dictionary<string, IList<double[]>> flexes;
            Drawn(placed, out poses, out lengths, out flexes);
            List<string> ids = placed.Parts.Select(p => p.Source.Id).ToList();
            UnitMoveStretch away = AssemblyStretch.ForUnitMove(end, poses, lengths, ids, 0, -200);
            Check.Near("away: the duct 200 mm longer", 700, away.LengthMm, 1e-6);
            Check.True("away: the carried diffuser stays where it is (on its duct)", Math.Abs(away.Shift["p4"][0]) < 1e-9 && Math.Abs(away.Shift["p4"][1]) < 1e-9 && away.Kept.Contains("p4"));
            UnitMoveStretch side = AssemblyStretch.ForUnitMove(end, poses, lengths, ids, 300, 100);
            Check.Near("sideways + closer: the duct 100 mm shorter", 400, side.LengthMm, 1e-6);
            Check.True("sideways: the carried diffuser follows the duct end sideways, not along", Math.Abs(side.Shift["p4"][0] - 300) < 1e-9 && Math.Abs(side.Shift["p4"][1]) < 1e-9);
            AssemblySample loose = CarriedSample(true);
            loose.Part("p4").On = null;
            UnitMoveStretch pinned = AssemblyStretch.ForUnitMove(loose, poses, lengths, ids, 300, 100);
            Check.True("not carried: the supply diffuser is pinned as before", pinned.Kept.Contains("p4") && pinned.Shift["p4"][0] == 0 && pinned.Shift["p4"][1] == 0);

            // reconnect: a carried diffuser rides on the duct that is lengthened for moved flex ends (Downstream with the sample)
            AssemblyPart carriedPart = end.Part("p4"), ductPart = end.Part("p3");
            Check.True("Downstream: a carried part is downstream of its carrier", AssemblyFit.Downstream(end, ductPart, carriedPart, 1));
            Check.True("Downstream: a carried part is not decided by the middle heuristic", AssemblyFit.Downstream(CarriedSample(false), CarriedSample(false).Part("p3"), CarriedSample(false).Part("p4"), 1)
                && !AssemblyFit.Downstream(plainBeside.Part("p3"), plainBeside.Part("p4"), 1));
        }

        private static void KeepDiffusersCase()
        {
            AssemblyLibrary library = Library();
            AssemblySample c2 = WithRecLength(Sample(library, "FCU-9.0 kW", "2c"), "p8", 3045);
            PlacedAssembly placed = AssemblyFit.Place(c2, 1000, 2000, 0, false, 1500, 3000, null);
            Dictionary<string, PartPose> poses;
            Dictionary<string, double> lengths;
            Dictionary<string, IList<double[]>> flexes;
            Drawn(placed, out poses, out lengths, out flexes);
            List<string> ids = placed.Parts.Select(p => p.Source.Id).ToList();

            // the unit moves 1000 mm away from its diffusers (-Y, toward the wall behind it): the duct takes it
            UnitMoveStretch away = AssemblyStretch.ForUnitMove(c2, poses, lengths, ids, 0, -1000);
            Check.Equal("away: the REC_ duct", "p8", away.DuctId);
            Check.Near("away: 1000 mm longer", 4045, away.LengthMm, 1e-6);
            Check.Near("away: change", 1000, away.ChangeMm, 1e-6);
            Check.True("away: the supply diffusers stay", away.Kept.Count == 2 && away.Kept.Contains("p4") && away.Kept.Contains("p6")
                && away.Shift["p4"][0] == 0 && away.Shift["p4"][1] == 0);
            foreach (string id in new[] { "p7", "p9", "p17", "p18", "p13", "p15" })
                Check.True("away: " + id + " (past the duct) stays", Math.Abs(away.Shift[id][0]) < 1e-9 && Math.Abs(away.Shift[id][1]) < 1e-9);
            foreach (string id in new[] { "p1", "p2", "p3", "p5", "p10", "p11", "p12", "p16" })
                Check.True("away: " + id + " moves with the unit", Math.Abs(away.Shift[id][1] + 1000) < 1e-9);
            Check.True("away: the reconnected flex keeps its length", Math.Abs(FlexDuctCore.Reconnect(c2, "p13", poses, flexes["p13"]).ChordMm
                - FlexDuctCore.Chord(flexes["p13"])) < 1e-6);

            // closer and sideways: the duct is cut by the part along it, the far end follows sideways only
            UnitMoveStretch closer = AssemblyStretch.ForUnitMove(c2, poses, lengths, ids, 300, 500);
            Check.Near("closer: 500 mm shorter", 2545, closer.LengthMm, 1e-6);
            Check.True("closer: the parts past the duct move sideways only", Math.Abs(closer.Shift["p17"][0] - 300) < 1e-9 && Math.Abs(closer.Shift["p17"][1]) < 1e-9);
            Check.True("closer: the unit side moves fully", Math.Abs(closer.Shift["p2"][0] - 300) < 1e-9 && Math.Abs(closer.Shift["p2"][1] - 500) < 1e-9);

            // much closer: the duct stops at 200 mm and the parts past it are pushed on
            UnitMoveStretch floor = AssemblyStretch.ForUnitMove(c2, poses, lengths, ids, 0, 3000);
            Check.True("minimum: at 200 mm", floor.AtMinimum && Math.Abs(floor.LengthMm - AssemblyFit.MinRigidMm) < 1e-9);
            Check.Near("minimum: the far end goes on by the rest", 3000 - (3045 - 200), floor.Shift["p17"][1], 1e-6);
            Check.True("minimum: the diffusers still stay", floor.Shift["p4"][1] == 0);

            // no rigid duct (FCU-7.1 variant 1): everything but the supply diffuser moves with the unit; its flex moves with its box
            AssemblySample real = Sample(library, "FCU-7.1 kW", "1");
            PlacedAssembly realPlaced = AssemblyPlacer.Place(real, 0, 0, 0, false, 1500);
            UnitMoveStretch flexOnly = AssemblyStretch.ForUnitMove(real, null, null, realPlaced.Parts.Select(p => p.Source.Id), 0, -600);
            Check.True("no rigid duct: no duct", flexOnly.DuctId == null);
            Check.True("no rigid duct: the supply diffuser stays, the return grille moves", flexOnly.Shift["p4"][1] == 0 && flexOnly.Shift["p3"][1] == -600);
            Check.True("no rigid duct: the flexes move with their boxes", flexOnly.Shift["p6"][1] == -600 && flexOnly.Shift["p5"][1] == -600);

            // the sample of a drawn assembly from its part ids and kinds (the drawing does not keep the variant)
            Dictionary<string, string> kinds = c2.Parts.ToDictionary(p => p.Id, p => p.Kind);
            kinds["x1"] = "flex";
            AssemblySample found = library.SampleOfDrawn("FCU-9.0 kW", kinds);
            Check.True("drawn 2c: found", found != null && found.Model == "FCU-9.0 kW" && found.Variant == "2c");
            kinds.Remove("p2");
            Check.True("a dropped box: still found", library.SampleOfDrawn("FCU-9.0 kW", kinds) != null && library.SampleOfDrawn("FCU-9.0 kW", kinds).Variant == "2c");
            Check.True("an unknown id: none", library.SampleOfDrawn("FCU-9.0 kW", new Dictionary<string, string> { { "p99", "box" } }) == null);
            Check.Equal("7.1 variant 1 by its own parts", "1", library.SampleOfDrawn("FCU-7.1 kW", real.Parts.ToDictionary(p => p.Id, p => p.Kind)).Variant);

            // the checks of the move with per-part displacements: the kept diffuser adds no warning in a room that ends just past it
            List<DrawnPart> drawnParts = realPlaced.Parts.Select(p => new DrawnPart
            {
                Kind = p.Source.Kind, Id = p.Source.Id, Box = BoxOfPoints(p.Corners), Vertices = p.Vertices
            }).ToList();
            double[] unitBox = BoxOfPoints(realPlaced.UnitCorners);
            double top = drawnParts.Max(p => p.Box[3]);
            double[][] room = { new[] { -5000.0, -5000.0 }, new[] { 5000.0, -5000.0 }, new[] { 5000.0, top + 10 }, new[] { -5000.0, top + 10 } };
            Check.Equal("kept: moving the unit back adds no warning", 0, UnitMoveCore.NewWarnings(drawnParts, unitBox, room, 3000, 0, -600, flexOnly.Shift).Count);
            Check.True("rigid: moving the whole group forward puts the diffuser out", UnitMoveCore.NewWarnings(drawnParts, unitBox, room, 3000, 0, 600, null).Count > 0);
        }

        // ---- step P3 of docs/AI_EDIT_FLEX_PLAN.md: rigid duct extension (reach_mm, reconnect_flex)

        // The fixture has no Distance3 (the light entities were read without it): a copy of a sample with the drawn length of a REC_ block and the
        // footprint the reader gives it at run time (from the base point along the block's X axis, rotated 90 degrees: along +Y).
        private static AssemblySample WithRecLength(AssemblySample sample, string id, double length)
        {
            AssemblySample copy = sample.Copy();
            AssemblyPart part = copy.Part(id);
            double w = double.Parse(part.TrueName.Substring(4).Split('x')[0], CultureInfo.InvariantCulture) / 2;
            part.LengthMm = length;
            part.Footprint = new[] { part.Offset[0] - w, part.Offset[1], part.Offset[0] + w, part.Offset[1] + length };
            return copy;
        }

        private static double[] CentreOf(PlacedAssembly placed, string id)
        {
            double[][] c = placed.Parts.First(p => p.Source.Id == id).Corners;
            return new[] { c.Average(p => p[0]), c.Average(p => p[1]) };
        }

        private static void AssemblyReachCase()
        {
            // the synthetic sample: box, REC_ duct of 500 mm, flexible duct of 1000 mm, diffuser; the unit face is at y = 300
            AssemblySample withFlex = SyntheticSample(false, 500, true);
            double[][] deep = RoomUpTo(20000);
            PlacedAssembly drawn = AssemblyFit.Place(withFlex, 0, 0, 0, false, 1000, 3000, deep);
            double r0 = AssemblyFit.SupplyReach(drawn, 0);
            Check.Near("reach of the sample: unit face 300 to the diffuser centre 2250", 1950, r0, 1e-6);
            PlacedAssembly zero = AssemblyFit.Place(withFlex, 0, 0, 0, false, 1000, 3000, deep, 0);
            Check.True("reach 0: as the sample (nothing changes)", zero.Warnings.Count == 0 && zero.Sample.Part("p3").LengthMm == 500);
            PlacedAssembly same = AssemblyFit.Place(withFlex, 0, 0, 0, false, 1000, 3000, deep, r0 + 3);
            Check.True("reach within 5 mm of the sample: nothing changes", same.Warnings.Count == 0 && same.Sample.Part("p3").LengthMm == 500);

            // (a) a longer reach: the rigid duct takes it all, the flexible duct keeps its length, everything beyond moves out
            PlacedAssembly longer = AssemblyFit.Place(withFlex, 0, 0, 0, false, 1000, 3000, deep, r0 + 800);
            Check.Near("longer: the REC_ duct 800 mm longer", 1300, longer.Sample.Part("p3").LengthMm);
            Check.Near("longer: the lengthening is recorded for the writer", 800, longer.Sample.Part("p3").AddedMm);
            Check.True("longer: the writer sets Distance3", longer.Sample.Part("p3").Resized && !drawn.Sample.Part("p3").Resized);
            Check.Near("longer: the reach is reached", r0 + 800, AssemblyFit.SupplyReach(longer, 0), 1e-6);
            Check.Near("longer: the flexible duct keeps 1000 mm", 1000, Chord(longer, "p4"), 1e-6);
            Check.Near("longer: the flexible duct starts at the new duct end", 1200 + 800, longer.Parts.First(p => p.Source.Id == "p4").Vertices[0][1], 1e-6);
            Check.True("longer: noted", HasNote(longer, "kéo dài ống gió cứng phía cấp 800 mm"));
            Check.True("longer: the library sample is not changed", withFlex.Part("p3").LengthMm == 500 && withFlex.Part("p3").AddedMm == 0);
            Check.True("longer: the box stays", Math.Abs(longer.Sample.Part("p1").Footprint[1] - 300) < 1e-9);

            // the room stops the duct: the deepest it allows, with a note that the reach was not reached
            double top = MaxY(drawn, "supply");
            double[][] room = RoomUpTo(top + 300);
            PlacedAssembly stopped = AssemblyFit.Place(withFlex, 0, 0, 0, false, 1000, 3000, room, r0 + 800);
            Check.Near("room limit: the duct only 300 mm longer", 800, stopped.Sample.Part("p3").LengthMm, 1e-6);
            Check.Near("room limit: the assembly ends at the wall", top + 300, MaxY(stopped, "supply"), 1e-6);
            Check.True("room limit: noted", HasNote(stopped, "phòng chỉ cho đến đó") && HasNote(stopped, "chưa đạt"));
            Check.True("room limit: nothing outside the room", !OutsideWarning(stopped, room));

            // a shallow room shortens first and the reach is not used
            PlacedAssembly shallow = AssemblyFit.Place(withFlex, 0, 0, 0, false, 1000, 3000, RoomUpTo(top - 250), r0 + 1000);
            Check.Near("shallow: the duct is cut as before", 250, shallow.Sample.Part("p3").LengthMm);
            Check.True("shallow: no reach note", !HasNote(shallow, "Khoảng cách máy"));

            // a shorter reach: the rigid duct only, down to its minimum; the flexible duct keeps its length
            PlacedAssembly nearer = AssemblyFit.Place(withFlex, 0, 0, 0, false, 1000, 3000, deep, r0 - 200);
            Check.Near("shorter: the duct 200 mm shorter", 300, nearer.Sample.Part("p3").LengthMm);
            Check.Near("shorter: reached", r0 - 200, AssemblyFit.SupplyReach(nearer, 0), 1e-6);
            Check.Near("shorter: flexible duct kept", 1000, Chord(nearer, "p4"), 1e-6);
            PlacedAssembly floor = AssemblyFit.Place(withFlex, 0, 0, 0, false, 1000, 3000, deep, r0 - 1000);
            Check.Near("much shorter: the duct at its minimum", AssemblyFit.MinRigidMm, floor.Sample.Part("p3").LengthMm);
            Check.True("much shorter: the box is never dropped for a reach", floor.Sample.Part("p1") != null);
            Check.True("much shorter: noted", HasNote(floor, "không rút ngắn thêm được"));

            // without a room the reach still applies
            Check.Near("no room: lengthened all the same", 1300, AssemblyFit.Place(withFlex, 0, 0, 0, false, 1000, 3000, null, r0 + 800).Sample.Part("p3").LengthMm);

            // rotated and away from the origin: the supply flows east, the reach is measured along it
            PlacedAssembly east = AssemblyFit.Place(withFlex, 1000, 2000, -Math.PI / 2, false, 1000, 3000, null, r0 + 500);
            Check.Near("rotated: reached along the flow", r0 + 500, AssemblyFit.SupplyReach(east, -Math.PI / 2), 1e-6);
            Check.Near("rotated: the diffuser 500 mm further east", CentreOf(AssemblyFit.Place(withFlex, 1000, 2000, -Math.PI / 2, false, 1000, 3000, null), "p5")[0] + 500,
                CentreOf(east, "p5")[0], 1e-6);

            // (a) answer 9: no rigid duct (the real FCU-7.1 variant 1: box, flexible duct, diffuser): the flexible duct takes it
            AssemblyLibrary library = Library();
            AssemblySample boxes = Sample(library, "IU-7.1 kW", "0");
            Check.True("no supply diffuser (IU-DUCT boxes): NaN, the reach is not used", double.IsNaN(AssemblyFit.SupplyReach(AssemblyFit.Place(boxes, 0, 0, 0, false, 0, 3000, deep), 0))
                && AssemblyFit.Place(boxes, 0, 0, 0, false, 0, 3000, deep, 5000).Warnings.Count == 0);
            AssemblySample real = Sample(library, "FCU-7.1 kW", "1");
            PlacedAssembly realDrawn = AssemblyFit.Place(real, 0, 0, 0, false, 1500, 3000, deep);
            double realReach = AssemblyFit.SupplyReach(realDrawn, 0);
            PlacedAssembly flexed = AssemblyFit.Place(real, 0, 0, 0, false, 1500, 3000, deep, realReach + 600);
            Check.Near("no rigid duct: the flexible duct reaches it", realReach + 600, AssemblyFit.SupplyReach(flexed, 0), 5);
            Check.True("no rigid duct: the supply flexible duct is longer", Chord(flexed, "p6") > 1500 + 500 && Chord(flexed, "p6") < 3000);
            Check.Near("no rigid duct: the return flexible duct is untouched", 1500, Chord(flexed, "p5"), 1.0);
            Check.True("no rigid duct: noted", HasNote(flexed, "kéo dài ống mềm phía cấp"));
            PlacedAssembly capped = AssemblyFit.Place(real, 0, 0, 0, false, 1500, 3000, deep, realReach + 5000);
            Check.True("beyond the longest flexible duct: 3000 mm at most", Chord(capped, "p6") <= 3000 + 1 && Chord(capped, "p6") > 2900);
            Check.True("beyond the longest flexible duct: noted", HasNote(capped, "chưa đạt"));
            Check.True("beyond: no flexible duct over the maximum", !AssemblyChecks.Run(capped, deep).Any(w => w.Contains("vượt")));

            // a real sample with a REC_ duct (FCU-9.0 variant 2c, its Distance3 as the template has it at run time): the branch outlines, VCDs,
            // flexible ducts and diffusers beside the far end of the duct move out with it
            AssemblySample c2 = WithRecLength(Sample(library, "FCU-9.0 kW", "2c"), "p8", 3045);
            PlacedAssembly c2Drawn = AssemblyFit.Place(c2, 0, 0, 0, false, 0, 3000, deep);
            double c2Reach = AssemblyFit.SupplyReach(c2Drawn, 0);
            PlacedAssembly c2Long = AssemblyFit.Place(c2, 0, 0, 0, false, 0, 3000, deep, c2Reach + 1000);
            Check.Near("2c: the REC_ duct 1000 mm longer", 4045, c2Long.Sample.Part("p8").LengthMm);
            foreach (string id in new[] { "p4", "p6", "p7", "p9", "p17", "p18" })
                Check.Near("2c: " + id + " moved out 1000 mm", CentreOf(c2Drawn, id)[1] + 1000, CentreOf(c2Long, id)[1], 1e-6);
            foreach (string id in new[] { "p2", "p10", "p11", "p3", "p5" })
                Check.Near("2c: " + id + " stays", CentreOf(c2Drawn, id)[1], CentreOf(c2Long, id)[1], 1e-6);
            Check.Near("2c: the supply flexible duct keeps its length", Chord(c2Drawn, "p13"), Chord(c2Long, "p13"), 1e-6);

            // the shared rule fixes the cut of U4b for such samples: the diffusers beside the far end move back with the VCDs
            double c2Top = MaxY(c2Drawn, "supply");
            PlacedAssembly c2Cut = AssemblyFit.Place(c2, 0, 0, 0, false, 0, 3000, RoomUpTo(c2Top - 500));
            double vcdBack = CentreOf(c2Drawn, "p17")[1] - CentreOf(c2Cut, "p17")[1];
            Check.True("2c shallow: the VCD moves back", vcdBack > 100, vcdBack.ToString(CultureInfo.InvariantCulture));
            Check.Near("2c shallow: the diffuser moves back with its VCD", vcdBack, CentreOf(c2Drawn, "p4")[1] - CentreOf(c2Cut, "p4")[1], 1e-6);
            Check.Near("2c shallow: the other diffuser too", CentreOf(c2Drawn, "p18")[1] - CentreOf(c2Cut, "p18")[1],
                CentreOf(c2Drawn, "p6")[1] - CentreOf(c2Cut, "p6")[1], 1e-6);

            // two rows (FCU-22.4 kW): the farthest duct is lengthened, the first row stays
            AssemblySample rows = WithRecLength(WithRecLength(Sample(library, "FCU-22.4 kW", "4"), "p19", 1960), "p20", 4900);
            PlacedAssembly rowsDrawn = AssemblyFit.Place(rows, 0, 0, 0, false, 0, 3000, deep);
            PlacedAssembly rowsLong = AssemblyFit.Place(rows, 0, 0, 0, false, 0, 3000, deep, AssemblyFit.SupplyReach(rowsDrawn, 0) + 700);
            Check.Near("two rows: the far duct 700 mm longer", 5600, rowsLong.Sample.Part("p20").LengthMm);
            Check.Near("two rows: the near duct unchanged", 1960, rowsLong.Sample.Part("p19").LengthMm);
            Check.Near("two rows: the far row moves", CentreOf(rowsDrawn, "p6")[1] + 700, CentreOf(rowsLong, "p6")[1], 1e-6);
            Check.Near("two rows: the near row stays", CentreOf(rowsDrawn, "p5")[1], CentreOf(rowsLong, "p5")[1], 1e-6);
            Check.Near("two rows: the return side stays", CentreOf(rowsDrawn, "p3")[1], CentreOf(rowsLong, "p3")[1], 1e-6);

            // the ducted placement passes the reach on; the profile field reads, 0 when absent
            WallChoice wall = UnitWalls.Choose(RoomUpTo(20000).Select(p => new[] { p[0], p[1] }).ToArray(), new List<RoomNeighbour>());
            UnitModel model = UnitCatalog.VrvDucted.Models.First(m => m.Kw == 7.1);
            DuctedPlacement plain = DuctedPlacement.Place(wall, UnitCatalog.VrvDucted, model, real, 1, 400, 1500, 3000, deep)[0];
            DuctedPlacement reached = DuctedPlacement.Place(wall, UnitCatalog.VrvDucted, model, real, 1, 400, 1500, 3000, deep,
                AssemblyFit.SupplyReach(plain.Assembly, wall.SupplyRotation) + 400)[0];
            Check.Near("ducted placement: the reach is used", AssemblyFit.SupplyReach(plain.Assembly, wall.SupplyRotation) + 400,
                AssemblyFit.SupplyReach(reached.Assembly, wall.SupplyRotation), 5);
            Check.Near("ducted placement: the unit stays where the wall offset put it", plain.Origin[0], reached.Origin[0], 1e-9);
            Check.Near("profiles: no reach_mm in the repository file", 0, library.ProfileFor(RoomProfiles.Office).ReachMm);
            AssemblyLibrary withReach = AssemblyLibrary.Create(library.Assemblies,
                "{\"version\":1,\"max_flex_mm\":3000,\"profiles\":{\"other\":{\"family\":\"FCU-DUCT\",\"variant\":\"1\",\"flex_mm\":1500,\"offset_mm\":500,\"reach_mm\":4200}}}");
            Check.Near("profiles: reach_mm read", 4200, withReach.ProfileFor("office").ReachMm);

            // plan S4: spacing keys of a profile, the "layout" block of the other families, and the precedence
            Check.True("S4 repository file sets no spacing", !library.ProfileFor(RoomProfiles.Office).WallMm.HasValue && !library.SpacingFor("office", false).WallMm.HasValue
                && !library.SpacingFor("office", true).Rows.HasValue);
            AssemblyLibrary spaced = AssemblyLibrary.Create(library.Assemblies,
                "{\"version\":1,\"max_flex_mm\":3000,\"profiles\":{\"other\":{\"family\":\"FCU-DUCT\",\"variant\":\"1\",\"flex_mm\":1500,\"offset_mm\":500},"
                + "\"office\":{\"family\":\"FCU-DUCT\",\"variant\":\"2\",\"flex_mm\":2000,\"offset_mm\":600,\"wall_mm\":1800,\"gap_along_mm\":900,\"gap_across_mm\":0,\"rows\":2}},"
                + "\"layout\":{\"office\":{\"wall_mm\":1000,\"gap_along_mm\":500,\"rows\":3},\"other\":{\"wall_mm\":700}}}");
            RoomSpacing ductedSp = spaced.SpacingFor("office", true), layoutSp = spaced.SpacingFor("office", false);
            Check.True("S4 profile keys read", ductedSp.WallMm == 1800 && ductedSp.GapAlongMm == 900 && ductedSp.GapAcrossMm == 0 && ductedSp.Rows == 2);
            Check.True("S4 layout keys read", layoutSp.WallMm == 1000 && layoutSp.GapAlongMm == 500 && layoutSp.Rows == 3 && !layoutSp.GapAcrossMm.HasValue);
            Check.True("S4 layout of an unknown type takes other", spaced.SpacingFor("nope", false).WallMm == 700);
            Check.True("S4 ducted unknown type takes other (no keys)", !spaced.SpacingFor("nope", true).WallMm.HasValue);
            UnitSettings none = new UnitSettings();
            SpacingValues sv = UnitSpacing.Resolve(null, none, null, false, false);
            Check.True("S4 default non-ducted wall 2000", sv.WallMm == 2000 && sv.GapAlongMm == 0 && sv.GapAcrossMm == 0 && sv.Rows == 0);
            Check.Near("S4 default wall unit 0", 0, UnitSpacing.Resolve(null, none, null, false, true).WallMm);
            Check.Near("S4 default ducted: today's offset (provisional)", UnitSpacing.DuctedDefaultWallMm, UnitSpacing.Resolve(null, none, null, true, false).WallMm);
            sv = UnitSpacing.Resolve(null, none, layoutSp, false, false);
            Check.True("S4 room type beats default", sv.WallMm == 1000 && sv.GapAlongMm == 500 && sv.Rows == 3);
            UnitSettings project = new UnitSettings { WallMm = 1200, GapAlongMm = 800, Rows = 4 };
            sv = UnitSpacing.Resolve(null, project, layoutSp, false, false);
            Check.True("S4 project beats room type", sv.WallMm == 1200 && sv.GapAlongMm == 800 && sv.Rows == 4 && sv.GapAcrossMm == 0);
            sv = UnitSpacing.Resolve(new RoomSpacing { WallMm = 0, GapAlongMm = 0, Rows = 0 }, project, layoutSp, false, false);
            Check.True("S4 row beats project (0 is a value)", sv.WallMm == 0 && sv.GapAlongMm == 0 && sv.Rows == 0);
            sv = UnitSpacing.Resolve(new RoomSpacing { GapAcrossMm = 450 }, project, layoutSp, true, false);
            Check.True("S4 per value precedence", sv.WallMm == 1200 && sv.GapAcrossMm == 450 && sv.GapAlongMm == 800);
            // S5: the dialog's four fields as text
            string e5, w5;
            UnitSettings d = new UnitSettings();
            Check.True("S5 dialog defaults: wall stays -1 unless explicit", d.TryApplySpacingText("2000", false, "0", "0", "0", out e5, out w5)
                && d.WallMm == -1 && d.GapAlongMm == 0 && d.GapAcrossMm == 0 && d.Rows == 0 && w5 == null);
            Check.True("S5 dialog explicit values (comma decimal)", d.TryApplySpacingText("1500,5", true, "600", "450.5", "3", out e5, out w5)
                && d.WallMm == 1500.5 && d.GapAlongMm == 600 && d.GapAcrossMm == 450.5 && d.Rows == 3 && w5 == null);
            UnitSettings back = UnitSettings.Deserialize(d.Serialize());
            Check.True("S5 dialog values survive Serialize/Deserialize", back.WallMm == 1500.5 && back.GapAlongMm == 600 && back.GapAcrossMm == 450.5 && back.Rows == 3);
            Check.True("S5 dialog small gap warns", d.TryApplySpacingText("0", true, "200", "0", "0", out e5, out w5) && w5 != null && d.GapAlongMm == 200 && d.WallMm == 0);
            double keepWall = d.WallMm;
            foreach (string[] bad in new[] { new[] { "6000", "0", "0", "0" }, new[] { "10", "11000", "0", "0" }, new[] { "10", "0", "-5", "0" },
                new[] { "10", "0", "0", "11" }, new[] { "10", "0", "0", "1.5" }, new[] { "x", "0", "0", "0" }, new[] { "10", "", "0", "0" } })
            {
                Check.True("S5 dialog refuses " + string.Join("|", bad), !d.TryApplySpacingText(bad[0], true, bad[1], bad[2], bad[3], out e5, out w5)
                    && e5 != null && d.WallMm == keepWall && d.GapAlongMm == 200 && d.Rows == 0);
            }
            Check.True("S5 not explicit wall text is ignored", d.TryApplySpacingText("garbage", false, "0", "0", "2", out e5, out w5) && d.WallMm == keepWall && d.Rows == 2);
            Check.True("S5 settings text carries the four keys", d.Serialize().Contains("wall=") && d.Serialize().Contains("gapalong=")
                && d.Serialize().Contains("gapacross=") && d.Serialize().Contains("rows=2"));
            Check.True("S5 palette cell text", UnitSpacing.CellText(null, -1, false) == "" && UnitSpacing.CellText(null, 2000, false) == "2000"
                && UnitSpacing.CellText(null, 0, true) == "auto" && UnitSpacing.CellText(0, 0, true) == "0" && UnitSpacing.CellText(350.5, 0, true) == "350.5");
            // B2 (docs/UNIT_BACKGAP_PLAN.md): the dialog's Back gap field as text (empty or 0 = not set)
            UnitSettings g = new UnitSettings();
            Check.True("B2 dialog back gap (comma decimal)", g.TryApplyGapBackText("1200,5", out e5, out w5) && g.GapBackMm == 1200.5 && w5 == null);
            Check.True("B2 dialog back gap survives Serialize/Deserialize", UnitSettings.Deserialize(g.Serialize()).GapBackMm == 1200.5);
            Check.True("B2 dialog back gap small warns", g.TryApplyGapBackText("200", out e5, out w5) && g.GapBackMm == 200 && w5 != null);
            foreach (string bad in new[] { "-5", "11000", "x" })
                Check.True("B2 dialog refuses back gap " + bad, !g.TryApplyGapBackText(bad, out e5, out w5) && e5 != null && g.GapBackMm == 200);
            Check.True("B2 dialog empty back gap: not set", g.TryApplyGapBackText(" ", out e5, out w5) && g.GapBackMm == 0 && !g.Serialize().Contains("gapback="));
        }

        // The poses, REC_ lengths and polyline vertices (flexible ducts and duct outlines) of a placed assembly, as UnitMover reads them from the drawing.
        private static void Drawn(PlacedAssembly placed, out Dictionary<string, PartPose> poses, out Dictionary<string, double> lengths,
            out Dictionary<string, IList<double[]>> flexes)
        {
            poses = placed.Parts.Where(p => p.Source.IsInsert).ToDictionary(p => p.Source.Id, p => new PartPose(p.X, p.Y, p.Rotation, p.ScaleX, p.ScaleY));
            lengths = placed.Parts.Where(p => p.Source.IsInsert && p.Source.LengthMm > 0).ToDictionary(p => p.Source.Id, p => p.Source.LengthMm);
            flexes = placed.Parts.Where(p => p.Vertices != null).ToDictionary(p => p.Source.Id, p => (IList<double[]>)p.Vertices);
        }

        private static PartPose MovedBy(PartPose pose, double dx, double dy)
        {
            return new PartPose(pose.X + dx, pose.Y + dy, pose.Rotation, pose.ScaleX, pose.ScaleY);
        }

        private static void AssemblyStretchCase()
        {
            AssemblyLibrary library = Library();
            AssemblySample c2 = WithRecLength(Sample(library, "FCU-9.0 kW", "2c"), "p8", 3045);
            PlacedAssembly placed = AssemblyFit.Place(c2, 1000, 2000, 0, false, 1500, 3000, null);
            Dictionary<string, PartPose> poses;
            Dictionary<string, double> lengths;
            Dictionary<string, IList<double[]>> flexes;
            Drawn(placed, out poses, out lengths, out flexes);
            Check.Equal("nothing moved: nothing lengthened", 0, AssemblyStretch.ForMovedEnds(c2, poses, lengths, flexes).Count);

            // both supply diffusers moved 700 mm further along the flow (+Y): the duct takes the 700 mm, its far end carries the rest
            Dictionary<string, PartPose> moved = new Dictionary<string, PartPose>(poses);
            moved["p4"] = MovedBy(poses["p4"], 0, 700);
            moved["p6"] = MovedBy(poses["p6"], 0, 700);
            List<DuctStretch> both = AssemblyStretch.ForMovedEnds(c2, moved, lengths, flexes);
            Check.Equal("both moved: one duct", 1, both.Count);
            Check.Equal("both moved: the REC_ duct p8", "p8", both.Count > 0 ? both[0].DuctId : null);
            Check.Near("both moved: 700 mm longer", 3045 + 700, both[0].LengthMm, 1e-6);
            Check.True("both moved: along +Y", Math.Abs(both[0].Dx) < 1e-6 && Math.Abs(both[0].Dy - 700) < 1e-6);
            foreach (string id in new[] { "p7", "p9", "p17", "p18", "p13", "p15" })
                Check.True("both moved: " + id + " is carried", both[0].Carried.Contains(id));
            foreach (string id in new[] { "p4", "p6", "p2", "p3", "p5", "p12", "p16" })
                Check.False("both moved: " + id + " is not carried", both[0].Carried.Contains(id));

            // the flexible ducts drawn again from the carried VCDs keep their length (rigid first: nothing left for them)
            Dictionary<string, PartPose> after = new Dictionary<string, PartPose>(moved);
            foreach (string id in both[0].Carried.Where(after.ContainsKey).ToList())
                after[id] = MovedBy(after[id], both[0].Dx, both[0].Dy);
            foreach (string id in new[] { "p13", "p15" })
            {
                IList<double[]> carried = flexes[id].Select(v => new[] { v[0] + both[0].Dx, v[1] + both[0].Dy }).ToList();
                FlexDuct again = FlexDuctCore.Reconnect(c2, id, after, carried);
                Check.Near(id + ": the flexible duct keeps its length", FlexDuctCore.Chord(flexes[id]), again.ChordMm, 1e-6);
            }

            // only one diffuser moved: its flexible duct takes it (the other diffuser would be dragged otherwise)
            Dictionary<string, PartPose> one = new Dictionary<string, PartPose>(poses);
            one["p4"] = MovedBy(poses["p4"], 0, 700);
            Check.Equal("one moved: no rigid duct lengthened", 0, AssemblyStretch.ForMovedEnds(c2, one, lengths, flexes).Count);
            // the smaller of two gains, a sideways part ignored; moved closer: nothing
            one["p6"] = MovedBy(poses["p6"], 300, 400);
            List<DuctStretch> least = AssemblyStretch.ForMovedEnds(c2, one, lengths, flexes);
            Check.Near("the smaller gain", 3045 + 400, least.Count == 1 ? least[0].LengthMm : 0, 1e-6);
            Dictionary<string, PartPose> closer = new Dictionary<string, PartPose>(poses);
            closer["p4"] = MovedBy(poses["p4"], 0, -400);
            closer["p6"] = MovedBy(poses["p6"], 0, -400);
            Check.Equal("moved closer: no rigid duct changes", 0, AssemblyStretch.ForMovedEnds(c2, closer, lengths, flexes).Count);
            // reconnecting a second time finds nothing more (the drawn flexible ducts already end at the diffusers)
            Dictionary<string, IList<double[]>> redrawn = new Dictionary<string, IList<double[]>>(flexes);
            foreach (string id in new[] { "p13", "p15" })
                redrawn[id] = FlexDuctCore.Reconnect(c2, id, after, flexes[id].Select(v => new[] { v[0], v[1] + 700 }).ToList()).Vertices.Select(v => new[] { v[0], v[1] }).ToList();
            Dictionary<string, double> longer = new Dictionary<string, double>(lengths);
            longer["p8"] = 3745;
            Check.Equal("again: nothing more", 0, AssemblyStretch.ForMovedEnds(c2, after, longer, redrawn).Count);
            Check.Equal("no Distance3 known: nothing", 0, AssemblyStretch.ForMovedEnds(c2, moved, new Dictionary<string, double>(), flexes).Count);

            // a unit turned 90 degrees (supply toward -X): the duct direction comes from the drawn block
            PlacedAssembly turned = AssemblyFit.Place(c2, 0, 0, Math.PI / 2, false, 1500, 3000, null);
            Drawn(turned, out poses, out lengths, out flexes);
            moved = new Dictionary<string, PartPose>(poses);
            moved["p4"] = MovedBy(poses["p4"], -600, 0);
            moved["p6"] = MovedBy(poses["p6"], -600, 0);
            List<DuctStretch> west = AssemblyStretch.ForMovedEnds(c2, moved, lengths, flexes);
            Check.True("turned: 600 mm toward -X", west.Count == 1 && Math.Abs(west[0].AddedMm - 600) < 1e-6 && Math.Abs(west[0].Dx + 600) < 1e-6);

            // two rows (FCU-22.4 kW): the far row moved lengthens the far duct only; all four moved lengthen the near duct only
            AssemblySample rows = WithRecLength(WithRecLength(Sample(library, "FCU-22.4 kW", "4"), "p19", 1960), "p20", 4900);
            PlacedAssembly rowsPlaced = AssemblyFit.Place(rows, 0, 0, 0, false, 1500, 3000, null);
            Drawn(rowsPlaced, out poses, out lengths, out flexes);
            Dictionary<string, PartPose> far = new Dictionary<string, PartPose>(poses);
            far["p6"] = MovedBy(poses["p6"], 0, 500);
            far["p10"] = MovedBy(poses["p10"], 0, 500);
            List<DuctStretch> farOnly = AssemblyStretch.ForMovedEnds(rows, far, lengths, flexes);
            Check.True("far row: the far duct only", farOnly.Count == 1 && farOnly[0].DuctId == "p20" && Math.Abs(farOnly[0].LengthMm - 5400) < 1e-6);
            Check.False("far row: the near row is not carried", farOnly.Count == 1 && farOnly[0].Carried.Contains("p34"));
            Dictionary<string, PartPose> all = new Dictionary<string, PartPose>(far);
            all["p5"] = MovedBy(poses["p5"], 0, 500);
            all["p9"] = MovedBy(poses["p9"], 0, 500);
            List<DuctStretch> allFour = AssemblyStretch.ForMovedEnds(rows, all, lengths, flexes);
            Check.True("all four: the near duct only (the far row rides on it)", allFour.Count == 1 && allFour[0].DuctId == "p19"
                && Math.Abs(allFour[0].LengthMm - 2460) < 1e-6 && allFour[0].Carried.Contains("p20") && allFour[0].Carried.Contains("p38"));
            // the return ducts of this sample are drawn toward the unit (insertion at the far end): not lengthened, as U4b does not cut them
            Dictionary<string, PartPose> back = new Dictionary<string, PartPose>(poses);
            back["p3"] = MovedBy(poses["p3"], 0, -300);
            back["p7"] = MovedBy(poses["p7"], 0, -300);
            Check.Equal("return ducts drawn toward the unit: left alone", 0, AssemblyStretch.ForMovedEnds(WithRecLength(WithRecLength(rows, "p17", 4900), "p18", 2900), back,
                new Dictionary<string, double>(lengths) { { "p17", 4900 }, { "p18", 2900 } }, flexes).Count);
        }

        // ---- step P2 of docs/AI_EDIT_FLEX_PLAN.md: the flexible duct symbol (FlexDuctCore)

        // Every sample flexible duct that ends at a diffuser: D wide, 5 n + 7 vertices with n = floor(centre length / (D / 4)), the bulge pattern of
        // the core, and drawn again between its own ends it keeps its first and last vertex (so its chord, the length HVACQTO counts).
        private static void FlexSampleRule()
        {
            AssemblyLibrary library = Library();
            Dictionary<string, SampleEntity> byHandle = _entities.ToDictionary(e => e.Handle);
            int checkedFlexes = 0;
            foreach (AssemblySample sample in library.Assemblies.Assemblies)
            {
                foreach (AssemblyPart flex in sample.Parts.Where(p => p.Kind == "flex"))
                {
                    AssemblyPart end = sample.Part(flex.End);
                    if (end == null || end.Kind != "diffuser")
                        continue;
                    string what = sample.Model + " " + sample.Variant + " " + flex.Id;
                    FlexEnds ends = FlexDuctCore.EndsOf(flex.Vertices);
                    Check.True(what + ": the sample is the symbol", ends != null);
                    if (ends == null)
                        continue;
                    checkedFlexes++;
                    List<double[]> v = flex.Vertices;
                    int n = (v.Count - 7) / 5;
                    double path = 0;
                    double[] previous = Mid(v[0], v[1]);
                    for (int k = 1; k <= n; k++)
                    {
                        double[] centre = Mid(v[4 + 5 * (k - 1) + 1], v[4 + 5 * (k - 1) + 2]);
                        path += Dist(previous, centre);
                        previous = centre;
                    }

                    Check.Equal(what + ": cells = floor(length / (D / 4))", (int)Math.Floor(path / (ends.Diameter / 4) + 1e-9), n);
                    AssemblyPart start = sample.Part(flex.Start);
                    double named = start == null ? 0 : FlexDuctCore.DiameterOfName(start.TrueName);
                    if (named > 0)
                        Check.Near(what + ": D = the VCD's name", named, ends.Diameter, 0.01);

                    FlexDuct again = FlexDuctCore.Build(ends);
                    Check.Near(what + ": same first vertex", 0, Dist(v[0], again.Vertices[0]), 1e-6);
                    Check.Near(what + ": same last vertex", 0, Dist(v[v.Count - 1], again.Vertices[again.Vertices.Count - 1]), 1e-6);
                    Check.Near(what + ": same chord", Dist(v[0], v[v.Count - 1]), again.ChordMm, 1e-6);
                    Check.True(what + ": pitch D/4 to 0.28 D", again.Pitch >= ends.Diameter * 0.25 - 1e-9 && again.Pitch <= ends.Diameter * 0.28);
                    Check.Equal(what + ": 5 n + 7 vertices", 5 * again.Cells + 7, again.Vertices.Count);

                    // the bulges of the template entity (in the unit's frame: negated when the sample unit is mirrored)
                    SampleEntity entity = byHandle[flex.Handle];
                    double mirror = sample.Unit.Scale != null && sample.Unit.Scale[0] < 0 ? -1 : 1;
                    int m = entity.Points.Count;
                    bool same = true;
                    foreach (int i in new[] { 0, 1, 2, 3, 4, 5, 6, 7, 8, m - 3, m - 2, m - 1 })
                    {
                        int j = i < 9 ? i : again.Vertices.Count - (m - i);
                        same &= Math.Abs(mirror * entity.Points[i][2] - again.Vertices[j][2]) < 1e-6;
                    }

                    Check.True(what + ": the bulge pattern of the sample (" + (ends.LeftHanded ? "mirrored" : "plain") + ")", same);
                }
            }

            Check.True("the samples hold many flexible ducts to diffusers", checkedFlexes > 100);
        }

        private static void FlexBuildCase()
        {
            // straight, D 250 along +X: A on the right of the flow (y = -125)
            FlexDuct straight = FlexDuctCore.Build(new[] { 0.0, 0.0 }, new[] { 1000.0, 0.0 }, 250);
            Check.Equal("straight: n = floor(1000 / 62.5)", 16, straight.Cells);
            Check.Equal("straight: 5 n + 7 vertices", 87, straight.Vertices.Count);
            Check.Near("straight: chord = length", 1000, straight.ChordMm, 1e-9);
            Check.Near("straight: path", 1000, straight.PathMm, 1e-9);
            Check.Near("straight: first vertex x", 0, straight.Vertices[0][0], 1e-9);
            Check.Near("straight: first vertex y (A on the right)", -125, straight.Vertices[0][1], 1e-9);
            Check.Near("straight: B0 y", 125, straight.Vertices[1][1], 1e-9);
            Check.Near("straight: the cap is behind the start", -62.5, straight.Vertices[2][0], 1e-9);
            Check.Near("straight: last vertex", 0, Dist(new[] { 1000.0, -125.0 }, straight.Vertices[86]), 1e-9);
            Check.Equal("straight: bulges 0.5, 0.15, 0.5, -0.15, 0.5", "0,0,0,0,0.5,0.15,0.5,-0.15,0.5",
                string.Join(",", straight.Vertices.Take(9).Select(p => p[2].ToString("0.##", System.Globalization.CultureInfo.InvariantCulture))));
            Check.Equal("straight: end 1, -0.4, 0", "1,-0.4,0",
                string.Join(",", straight.Vertices.Skip(84).Select(p => p[2].ToString("0.##", System.Globalization.CultureInfo.InvariantCulture))));
            Check.Equal("straight: no warning", 0, straight.Warnings.Count);
            FlexEnds read = FlexDuctCore.EndsOf(straight.Vertices);
            Check.True("straight: its ends read back", read != null && Math.Abs(read.Diameter - 250) < 1e-9 && !read.LeftHanded
                && Dist(read.Start, new[] { 0.0, 0.0 }) < 1e-9 && Dist(read.End, new[] { 1000.0, 0.0 }) < 1e-9 && Math.Abs(read.StartDir[0] - 1) < 1e-12);

            // one bend at (0, -1500), legs 1500 + 1500, D 200: a 200 mm radius arc
            FlexDuct bent = FlexDuctCore.BuildAlong(new[] { new[] { 0.0, 0.0 }, new[] { 0.0, -1500.0 }, new[] { 1500.0, -1500.0 } }, 200);
            Check.Near("bend: centre length = legs - 2 R + quarter circle", 3000 - 400 + Math.PI * 100, bent.PathMm, 0.5);
            Check.Near("bend: first vertex (A right of -Y flow)", 0, Dist(new[] { -100.0, 0.0 }, bent.Vertices[0]), 1e-9);
            Check.Near("bend: last vertex (A right of +X flow)", 0, Dist(new[] { 1500.0, -1600.0 }, bent.Vertices[bent.Vertices.Count - 1]), 1e-9);
            Check.Near("bend: chord between the first and last vertex", Math.Sqrt(2) * 1600, bent.ChordMm, 1e-6);
            Check.Equal("bend: cells", (int)Math.Floor(bent.PathMm / 50 + 1e-9), bent.Cells);
            // every rung is D wide and its centre within the legs / arc: none beyond the bend corner
            bool inside = true;
            for (int k = 0; k <= bent.Cells; k++)
            {
                double[] a = k == 0 ? bent.Vertices[0] : bent.Vertices[4 + 5 * (k - 1) + 1];
                double[] b = k == 0 ? bent.Vertices[1] : bent.Vertices[4 + 5 * (k - 1) + 2];
                inside &= Math.Abs(Dist(a, b) - 200) < 1e-6;
                double[] c = Mid(a, b);
                inside &= c[0] > -1e-6 && c[1] > -1500 - 1e-6;
            }

            Check.True("bend: rungs D wide, centres inside the corner", inside);
            FlexDuct noBend = FlexDuctCore.BuildAlong(new[] { new[] { 0.0, 0.0 }, new[] { 250.0, 0.0 }, new[] { 500.0, 0.0 } }, 200);
            Check.Near("a bend point on the line: straight", 500, noBend.PathMm, 1e-9);

            // limits (the chord)
            Check.True("3200 mm: over the limit", FlexDuctCore.Build(new[] { 0.0, 0.0 }, new[] { 3200.0, 0.0 }, 250).Warnings.Any(w => w.Contains("vượt")));
            Check.True("200 mm: too short", FlexDuctCore.Build(new[] { 0.0, 0.0 }, new[] { 0.0, 200.0 }, 250).Warnings.Any(w => w.Contains("ngắn")));
            Check.Equal("3000 mm: fine", 0, FlexDuctCore.Build(new[] { 0.0, 0.0 }, new[] { 3000.0, 0.0 }, 250).Warnings.Count);
            Check.Equal("300 mm: fine", 0, FlexDuctCore.Build(new[] { 0.0, 0.0 }, new[] { 300.0, 0.0 }, 250).Warnings.Count);
            bool threw = false;
            try
            {
                FlexDuctCore.Build(new[] { 5.0, 5.0 }, new[] { 5.0, 5.0 }, 250);
            }
            catch (ArgumentException)
            {
                threw = true;
            }

            Check.True("start = end is refused", threw);

            // curved: given end directions are kept exactly
            FlexDuct curved = FlexDuctCore.Build(new FlexEnds
            {
                Start = new[] { 0.0, 0.0 }, StartDir = new[] { 0.0, -1.0 }, End = new[] { 800.0, -1200.0 }, EndDir = new[] { 0.0, -1.0 }, Diameter = 300
            });
            FlexEnds curvedEnds = FlexDuctCore.EndsOf(curved.Vertices);
            Check.True("curve: start direction kept", Math.Abs(curvedEnds.StartDir[1] + 1) < 1e-9 && Math.Abs(curvedEnds.StartDir[0]) < 1e-9);
            Check.True("curve: end direction kept", Math.Abs(curvedEnds.EndDir[1] + 1) < 1e-9 && Math.Abs(curvedEnds.EndDir[0]) < 1e-9);
            Check.Near("curve: end centre", 0, Dist(curvedEnds.End, new[] { 800.0, -1200.0 }), 1e-9);

            Check.False("the round end reads back as round", FlexDuctCore.EndsOf(straight.Vertices).FlatEnd);
            Check.True("flat end in the test settings", FlexDuctInput.Parse("start=0,0\nend=1,1\nend_shape=flat").FlatEnd && !FlexDuctInput.Parse("start=0,0").FlatEnd);

            // mirrored: the A side on the left, every bulge negated, and it reads back as mirrored
            FlexDuct mirrored = FlexDuctCore.Build(new FlexEnds { Start = new[] { 0.0, 0.0 }, End = new[] { 1000.0, 0.0 }, Diameter = 250, LeftHanded = true });
            Check.Near("mirrored: first vertex y", 125, mirrored.Vertices[0][1], 1e-9);
            Check.True("mirrored: bulges negated", mirrored.Vertices.Select(p => p[2]).SequenceEqual(straight.Vertices.Select(p => -p[2])));
            Check.True("mirrored: reads back as mirrored", FlexDuctCore.EndsOf(mirrored.Vertices).LeftHanded);
            Check.True("not the symbol: 4 vertices", FlexDuctCore.EndsOf(new List<double[]> { new[] { 0.0, 0 }, new[] { 1.0, 0 }, new[] { 2.0, 0 }, new[] { 3.0, 0 } }) == null);

            // the diameter of a picked block
            Check.Near("VCD D250", 250, FlexDuctCore.DiameterOfName("VCD D250"));
            Check.Near("VCD D100", 100, FlexDuctCore.DiameterOfName("VCD D100"));
            Check.Near("Round D200", 200, FlexDuctCore.DiameterOfName("Round D200"));
            Check.Near("a rectangular VCD gives none", 0, FlexDuctCore.DiameterOfName("VCD 500x300"));
            Check.Near("a diffuser gives none", 0, FlexDuctCore.DiameterOfName("Supply Air Diffuser"));
            Check.Near("a box gives none", 0, FlexDuctCore.DiameterOfName("Sa box-400x400x300"));
            Check.Near("HVAC_VCD gives none", 0, FlexDuctCore.DiameterOfName("HVAC_VCD"));

            // HVACFLEXDUCT helpers: the role of a layer, the next part id, the test-mode input
            Check.Equal("supply layer", "supply", FlexDuctCore.RoleOfLayer("EIA_1 SUPPLY AIR"));
            Check.Equal("return layer", "return", FlexDuctCore.RoleOfLayer("EIA_1 RETURN AIR"));
            Check.True("a room layer has no role", FlexDuctCore.RoleOfLayer("HVAC-ROOM") == null);
            Check.Equal("return role layer", "EIA_1 RETURN AIR", FlexDuctCore.LayerOfRole("Return"));
            Check.Equal("default role layer", "EIA_1 SUPPLY AIR", FlexDuctCore.LayerOfRole(null));
            Check.Equal("first part id", "x1", FlexDuctCore.NextPartId(new string[0]));
            Check.Equal("after x2 and p6", "x3", FlexDuctCore.NextPartId(new[] { "p6", "x2", "x1", null }));
            FlexDuctInput input = FlexDuctInput.Parse("; test\r\nstart=0,0\r\nbend=0, -1500\nend=1500,-1500\ndiameter=200\nrole=Return\n");
            Check.True("input points", Dist(input.Start, new[] { 0.0, 0.0 }) < 1e-12 && input.Bends.Count == 1 && Dist(input.Bends[0], new[] { 0.0, -1500.0 }) < 1e-12
                && Dist(input.End, new[] { 1500.0, -1500.0 }) < 1e-12);
            Check.Near("input diameter", 200, input.Diameter);
            Check.Equal("input role", "return", input.Role);
            Check.True("no bend, no diameter", FlexDuctInput.Parse("start=1,2\nend=3,4").Bends.Count == 0 && FlexDuctInput.Parse("start=1,2").Diameter == 0);
        }

        // The two straight edges of a symbol with a flat end (user request 16/12): exactly on the ends of the line, square to it, D wide, centred.
        private static void FlatEdges(string name, FlexDuct flat, double[] start, double[] startDir, double[] end, double[] endDir, double d,
            double chords = 0.003)
        {
            List<double[]> v = flat.Vertices;
            int m = v.Count;
            Check.Equal(name + "5 n + 9 vertices", 5 * flat.Cells + 9, m);
            foreach (var edge in new[]
            {
                new { Name = "start", A = v[3], B = v[2], At = start, Dir = startDir }, new { Name = "end", A = v[m - 4], B = v[m - 3], At = end, Dir = endDir }
            })
            {
                Check.Near(name + edge.Name + " edge centred on the end of the line", 0, Dist(Mid(edge.A, edge.B), edge.At), 1e-6);
                Check.Near(name + edge.Name + " edge D wide", d, Dist(edge.A, edge.B), 1e-6);
                Check.Near(name + edge.Name + " edge square to the line", 0,
                    (edge.A[0] - edge.B[0]) * edge.Dir[0] + (edge.A[1] - edge.B[1]) * edge.Dir[1], 1e-6);
            }

            Check.True(name + "the edges are straight", new[] { 0, 1, 2, 3, m - 5, m - 4, m - 3, m - 2, m - 1 }.All(i => v[i][2] == 0));
            FlexEnds read = FlexDuctCore.EndsOf(v);
            Check.True(name + "reads back as flat", read != null && read.FlatEnd);
            if (read == null)
                return;
            Check.Near(name + "start read back", 0, Dist(read.Start, start) + Dist(read.StartDir, startDir), 1e-6);
            Check.Near(name + "end read back", 0, Dist(read.End, end) + Dist(read.EndDir, endDir), 1e-6);
            Check.Near(name + "the length from edge to edge", flat.PathMm, FlexDuctCore.CentreLength(v), flat.PathMm * chords + 1e-6);
            Check.Near(name + "chord from edge to edge", Dist(start, end), FlexDuctCore.Chord(v), 1e-6);
            Check.Near(name + "ChordMm from edge to edge", Dist(start, end), flat.ChordMm, 1e-6);
            List<double[]> again = FlexDuctCore.Build(read).Vertices;
            int r = again.Count;
            Check.Near(name + "drawn again between its ends: the same edges", 0,
                Dist(v[2], again[2]) + Dist(v[3], again[3]) + Dist(v[m - 4], again[r - 4]) + Dist(v[m - 3], again[r - 3]), 1e-6);
        }

        private static void FlexFlatCase()
        {
            double[] east = { 1.0, 0.0 }, north = { 0.0, 1.0 };
            foreach (bool left in new[] { false, true })
            {
                // 1000 mm, D 250: floor(1000 / 62.5) - 2 = 14 cells, pitch 1000 / 16, the 15 rungs at 62.5 ... 937.5
                string name = left ? "flat, mirrored: " : "flat: ";
                FlexDuct flat = FlexDuctCore.Build(new FlexEnds
                {
                    Start = new[] { 0.0, 0.0 }, End = new[] { 1000.0, 0.0 }, Diameter = 250, LeftHanded = left, FlatEnd = true
                });
                FlatEdges(name, flat, new[] { 0.0, 0.0 }, east, new[] { 1000.0, 0.0 }, east, 250);
                double a = left ? 125 : -125;
                Check.Equal(name + "cells", 14, flat.Cells);
                Check.Near(name + "pitch", 62.5, flat.Pitch, 1e-9);
                double[][] first = { new[] { 62.5, a }, new[] { 62.5, -a }, new[] { 0, -a }, new[] { 0, a }, new[] { 62.5, a } };
                double[][] last = { new[] { 937.5, a }, new[] { 1000, a }, new[] { 1000, -a }, new[] { 937.5, -a }, new[] { 937.5, a } };
                Check.Near(name + "the first vertices", 0, flat.Vertices.Take(5).Select((p, i) => Dist(p, first[i])).Max(), 1e-9);
                Check.Near(name + "the last vertices", 0, flat.Vertices.Skip(74).Select((p, i) => Dist(p, last[i])).Max(), 1e-9);
                Check.Near(name + "nothing outside the line", 1000, flat.Vertices.Max(p => p[0]) - flat.Vertices.Min(p => p[0]), 1e-9);
                Check.Near(name + "counted: the length of the line", 1000, FlexDuctCore.CentreLength(flat.Vertices), 1e-6);
                Check.True(name + "its hand", FlexDuctCore.EndsOf(flat.Vertices).LeftHanded == left);
                Check.Equal(name + "the cells as in the round symbol", left ? "-0.5,-0.15,-0.5,0.15,-0.5" : "0.5,0.15,0.5,-0.15,0.5",
                    string.Join(",", flat.Vertices.Skip(4).Take(5).Select(p => p[2].ToString("0.##", System.Globalization.CultureInfo.InvariantCulture))));
                Check.Near(name + "a copy redraws the same", 0, FlexDuctCore.Build(FlexDuctCore.EndsOf(flat.Vertices).Copy()).Vertices
                    .Select((p, i) => Dist(p, flat.Vertices[i])).Max(), 1e-9);

                // no symbol: an edge missing, an edge inside the duct, a rung off its place
                foreach (int i in new[] { 2, 3, 8, 75, 76 })
                {
                    List<double[]> broken = flat.Vertices.Select(p => (double[])p.Clone()).ToList();
                    broken[i][0] = 500;
                    Check.True(name + "vertex " + i + " elsewhere: no symbol", FlexDuctCore.EndsOf(broken) == null);
                }

                List<double[]> inside = flat.Vertices.Select(p => (double[])p.Clone()).ToList();
                inside[75][0] = inside[76][0] = 800;
                Check.True(name + "the end edge before the last rung: no symbol", FlexDuctCore.EndsOf(inside) == null);

                // the symbol as it was drawn from 11/12 to 15/12: 16 cells from 0 to 1000, an edge 62.5 mm outside each end
                List<double[]> old = new List<double[]> { new[] { 0, a }, new[] { 0, -a }, new[] { -62.5, -a }, new[] { -62.5, a } };
                for (int k = 1; k <= 16; k++)
                {
                    double x0 = (k - 1) * 62.5, x1 = k * 62.5;
                    old.AddRange(new[] { new[] { x0, a }, new[] { x1, a }, new[] { x1, -a }, new[] { x0, -a }, new[] { x0, a } });
                }

                old.AddRange(new[] { new[] { 1000, a }, new[] { 1062.5, a }, new[] { 1062.5, -a }, new[] { 1000, -a }, new[] { 1000, a } });
                FlexEnds oldEnds = FlexDuctCore.EndsOf(old);
                Check.True(name + "drawn before 16/12: read by its edges", oldEnds != null && oldEnds.FlatEnd && oldEnds.LeftHanded == left
                    && Dist(oldEnds.Start, new[] { -62.5, 0.0 }) < 1e-9 && Dist(oldEnds.End, new[] { 1062.5, 0.0 }) < 1e-9);
                Check.Near(name + "drawn before 16/12: length as drawn", 1125, FlexDuctCore.CentreLength(old), 1e-6);
                FlatEdges(name + "drawn before 16/12, drawn again: ", FlexDuctCore.Build(oldEnds), new[] { -62.5, 0.0 }, east, new[] { 1062.5, 0.0 }, east, 250);
            }

            // an L (arc of radius D at the corner), an S with two bends, a drawn quarter circle from end to end, a curve with given directions
            FlatEdges("flat L: ", FlexDuctCore.BuildAlong(new[] { new[] { 0.0, 0.0 }, new[] { 1500.0, 0.0 }, new[] { 1500.0, 1500.0 } }, 250, true),
                new[] { 0.0, 0.0 }, east, new[] { 1500.0, 1500.0 }, north, 250);
            FlatEdges("flat, two bends: ", FlexDuctCore.BuildAlong(new[] { new[] { 0.0, 0.0 }, new[] { 900.0, 0.0 }, new[] { 900.0, 700.0 },
                new[] { 1700.0, 700.0 } }, 200, true), new[] { 0.0, 0.0 }, east, new[] { 1700.0, 700.0 }, east, 200);
            double quarter = Math.Tan(Math.PI / 8);
            FlexDuct arc = FlexDuctCore.BuildAlong(new[] { new[] { 0.0, 0.0, quarter }, new[] { 600.0, 600.0, 0.0 } }, 250, true);
            FlatEdges("flat arc: ", arc, new[] { 0.0, 0.0 }, east, new[] { 600.0, 600.0 }, north, 250);
            Check.Near("flat arc: the first rung is on it, one pitch in", 600, Dist(Mid(arc.Vertices[0], arc.Vertices[1]), new[] { 0.0, 600.0 }), 0.5);
            // R = D / 2, the tightest without a warning: three pieces of 30 degrees, whose chords are 1.2 % shorter than the arc
            FlexDuct tight = FlexDuctCore.BuildAlong(new[] { new[] { 0.0, 0.0, quarter }, new[] { 125.0, 125.0, 0.0 } }, 250, true);
            FlatEdges("flat arc of radius D / 2: ", tight, new[] { 0.0, 0.0 }, east, new[] { 125.0, 125.0 }, north, 250, 0.012);
            FlatEdges("flat curve: ", FlexDuctCore.Build(new FlexEnds
            {
                Start = new[] { 5000.0, 425.0 }, StartDir = north, End = new[] { 5600.0, 1200.0 }, EndDir = new[] { 1.0, 0.0 }, Diameter = 250, FlatEnd = true
            }), new[] { 5000.0, 425.0 }, north, new[] { 5600.0, 1200.0 }, east, 250);

            // short: 300 mm = floor(4.8) - 2 = 2 cells, pitch 75; 100 mm = one cell, pitch a third
            FlexDuct at300 = FlexDuctCore.Build(new FlexEnds { Start = new[] { 0.0, 0.0 }, End = new[] { 0.0, 300.0 }, Diameter = 250, FlatEnd = true });
            FlatEdges("flat 300 mm: ", at300, new[] { 0.0, 0.0 }, north, new[] { 0.0, 300.0 }, north, 250);
            Check.Equal("flat 300 mm: cells", 2, at300.Cells);
            Check.Equal("flat 300 mm: fine", 0, at300.Warnings.Count);
            FlexDuct at100 = FlexDuctCore.Build(new FlexEnds { Start = new[] { 0.0, 0.0 }, End = new[] { 0.0, 100.0 }, Diameter = 250, FlatEnd = true });
            FlatEdges("flat 100 mm: ", at100, new[] { 0.0, 0.0 }, north, new[] { 0.0, 100.0 }, north, 250);
            Check.Equal("flat 100 mm: one cell", 1, at100.Cells);
            Check.True("flat 100 mm: too short", at100.Warnings.Any(w => w.Contains("ngắn")));
            FlexDuct at3000 = FlexDuctCore.Build(new FlexEnds { Start = new[] { 0.0, 0.0 }, End = new[] { 0.0, 3000.0 }, Diameter = 250, FlatEnd = true });
            Check.Equal("flat 3000 mm: fine", 0, at3000.Warnings.Count);

            // a flexible duct of a unit drawn flat follows its diffuser from edge to edge
            AssemblySample s = Sample(Library(), "FCU-7.1 kW", "1");
            PlacedAssembly placed = AssemblyPlacer.Place(s, 4000, 6000, Math.PI, false, 1500);
            Dictionary<string, PartPose> poses = placed.Parts.Where(p => p.Source.IsInsert)
                .ToDictionary(p => p.Source.Id, p => new PartPose(p.X, p.Y, p.Rotation, p.ScaleX, p.ScaleY));
            PlacedPart supply = placed.Parts.First(p => p.Source.Kind == "flex" && p.Source.Role == "supply");
            FlexEnds ends = FlexDuctCore.EndsOf(supply.Vertices);
            ends.FlatEnd = true;
            List<double[]> drawn = FlexDuctCore.Build(ends).Vertices;
            PartPose old1 = poses[supply.Source.End];
            poses[supply.Source.End] = new PartPose(old1.X + 300, old1.Y, old1.Rotation, old1.ScaleX, old1.ScaleY);
            FlexDuct follow = FlexDuctCore.Reconnect(s, supply.Source.Id, poses, drawn);
            FlexEnds now = FlexDuctCore.EndsOf(follow.Vertices);
            Check.True("flat flexible duct of a unit: stays flat", now != null && now.FlatEnd);
            Check.Near("flat flexible duct of a unit: both edges on its ends", 0,
                Dist(now.Start, ends.Start) + Dist(now.End, new[] { ends.End[0] + 300, ends.End[1] }), 1e-6);
            double[] from, to;
            FlexDuctCore.EndPoints(follow.Vertices, out from, out to);
            Check.Near("flat: the end points are the edges", 0, Dist(from, now.Start) + Dist(to, now.End), 1e-9);
            FlexDuctCore.EndPoints(supply.Vertices, out from, out to);
            Check.True("round: the end points are the first and last vertex", from == supply.Vertices[0] && to == supply.Vertices[supply.Vertices.Length - 1]);
        }

        // HVACFLEXDUCT with many bend points or along a picked line (user request 10/12), and the centre length HVACQTO counts.
        private static void FlexAlongCase()
        {
            // D 250, legs 1500 east, 1000 north, 1500 east: two quarter arcs of 250 mm radius
            double[][] z = { new[] { 0.0, 0.0 }, new[] { 1500.0, 0.0 }, new[] { 1500.0, 1000.0 }, new[] { 3000.0, 1000.0 } };
            FlexDuct two = FlexDuctCore.BuildAlong(z, 250);
            Check.Near("two bends: centre length", 4000 - 4 * 250 + Math.PI * 250, two.PathMm, 0.5);
            Check.True("two bends: the symbol", (two.Vertices.Count - 7) % 5 == 0 && two.Vertices.Count == 5 * two.Cells + 7);
            FlexEnds ends = FlexDuctCore.EndsOf(two.Vertices);
            Check.True("two bends: starts and ends on the picked points", Dist(ends.Start, z[0]) < 1e-9 && Dist(ends.End, z[3]) < 1e-9);
            Check.True("two bends: both ends run east", Math.Abs(ends.StartDir[0] - 1) < 1e-9 && Math.Abs(ends.EndDir[0] - 1) < 1e-9);
            Check.Near("two bends: the centre length read back", two.PathMm, FlexDuctCore.CentreLength(two.Vertices), two.PathMm * 0.002);
            Check.True("two bends: longer than the chord", two.PathMm > two.ChordMm + 300);
            Check.True("two bends: the limit is on the centre line", two.Warnings.Count == 1 && two.Warnings[0].Contains("vượt"));

            // the L of 1500 + 1500: 2.89 m along the duct, 2.1 m from end to end: no warning
            FlexDuct ell = FlexDuctCore.BuildAlong(new[] { new[] { 0.0, 0.0 }, new[] { 1500.0, 0.0 }, new[] { 1500.0, 1500.0 } }, 250);
            Check.Near("L: centre length", 3000 - 500 + Math.PI * 125, ell.PathMm, 0.5);
            Check.Equal("L: no warning", 0, ell.Warnings.Count);

            // two corners share a short leg: arcs shrink, no overlap, a warning
            FlexDuct tight = FlexDuctCore.BuildAlong(new[] { new[] { 0.0, 0.0 }, new[] { 800.0, 0.0 }, new[] { 800.0, 200.0 }, new[] { 1600.0, 200.0 } }, 250);
            Check.Near("short leg: each arc takes 95 mm of it", 1800 - 4 * 95 + Math.PI * 95, tight.PathMm, 0.5);
            Check.True("short leg: the tight bend is reported", tight.Warnings.Count == 1 && tight.Warnings[0].Contains("gấp hơn"));
            Check.True("short leg: ends kept", Dist(FlexDuctCore.EndsOf(tight.Vertices).End, new[] { 1600.0, 200.0 }) < 1e-9);

            // back on itself: no arc possible, still drawn, the first leg keeps its direction
            FlexDuct back = FlexDuctCore.BuildAlong(new[] { new[] { 0.0, 0.0 }, new[] { 1000.0, 0.0 }, new[] { 0.0, 0.0 } }, 250);
            Check.Near("back on itself: length", 2000, back.PathMm, 1);
            Check.True("back on itself: every vertex is a number", back.Vertices.All(v => !double.IsNaN(v[0]) && !double.IsNaN(v[1])));
            Check.Near("back on itself: rung 4 square to the first leg", back.Vertices[20][0], back.Vertices[21][0], 1e-9);
            Check.True("back on itself: reported", back.Warnings.Any(w => w.Contains("gấp hơn")));

            // a polyline with an arc: a left quarter circle of radius 600 (bulge tan 22.5) between two legs, followed exactly
            double quarter = Math.Tan(Math.PI / 8);
            FlexDuct arc = FlexDuctCore.BuildAlong(new[]
            {
                new[] { 0.0, 0.0, 0.0 }, new[] { 500.0, 0.0, quarter }, new[] { 1100.0, 600.0, 0.0 }, new[] { 1100.0, 1200.0, 0.0 }
            }, 200);
            Check.Near("arc: length", 500 + Math.PI * 300 + 600, arc.PathMm, 0.5);
            Check.True("arc: no warning", arc.Warnings.Count == 0);
            bool onArc = true;
            for (int i = 5; i + 1 < arc.Vertices.Count - 3; i += 5)
            {
                double[] c = Mid(arc.Vertices[i], arc.Vertices[i + 1]);
                if (c[0] > 500 && c[1] < 600)
                    onArc &= Math.Abs(Dist(c, new[] { 500.0, 600.0 }) - 600) < 0.5;
            }

            Check.True("arc: the rungs are centred on it", onArc);
            FlexDuct right = FlexDuctCore.BuildAlong(new[] { new[] { 0.0, 0.0, -quarter }, new[] { 600.0, -600.0, 0.0 } }, 200);
            Check.Near("right arc: length", Math.PI * 300, right.PathMm, 0.5);
            Check.True("right arc: leaves east, arrives south", Math.Abs(FlexDuctCore.EndsOf(right.Vertices).StartDir[0] - 1) < 1e-9
                && Math.Abs(FlexDuctCore.EndsOf(right.Vertices).EndDir[1] + 1) < 1e-9);

            // a spline read as dense points: a circle of radius 1000, every degree
            FlexDuct dense = FlexDuctCore.BuildAlong(Enumerable.Range(0, 91)
                .Select(i => new[] { 1000 * Math.Cos(i * Math.PI / 180), 1000 * Math.Sin(i * Math.PI / 180) }).ToList(), 250);
            Check.Near("dense points: length", Math.PI * 500, dense.PathMm, 1);
            Check.Equal("dense points: no warning", 0, dense.Warnings.Count);

            // double points and refusals
            Check.Near("a double point counts once", 1000, FlexDuctCore.BuildAlong(
                new[] { new[] { 0.0, 0.0 }, new[] { 400.0, 0.0 }, new[] { 400.0, 0.0 }, new[] { 1000.0, 0.0 } }, 250).PathMm, 1e-9);
            foreach (double[][] bad in new[] { new double[0][], new[] { new[] { 1.0, 1.0 } }, new[] { new[] { 1.0, 1.0 }, new[] { 1.0, 1.0 } },
                new[] { new[] { 0.0, 0.0 }, new[] { 1e6, 0.0 } } })
            {
                bool refused = false;
                try
                {
                    FlexDuctCore.BuildAlong(bad, 250);
                }
                catch (ArgumentException)
                {
                    refused = true;
                }

                Check.True("refused: " + bad.Length + " points, the same point or a kilometre", refused);
            }

            // the length HVACQTO counts: a straight duct its chord, anything else than the symbol its chord too
            Check.Near("centre length: straight", 1000, FlexDuctCore.CentreLength(FlexDuctCore.Build(new[] { 0.0, 0.0 }, new[] { 1000.0, 0.0 }, 250).Vertices), 1e-6);
            Check.Near("centre length: not the symbol", 5, FlexDuctCore.CentreLength(new List<double[]> { new[] { 0.0, 0 }, new[] { 9.0, 9 }, new[] { 3.0, 4 } }), 1e-9);

            FlexDuctInput many = FlexDuctInput.Parse("start=0,0\nbend=1,0\nbend=1,1\nend=2,1");
            Check.Equal("input: four points in order", "0,0 1,0 1,1 2,1", string.Join(" ", many.Points().Select(p => p[0] + "," + p[1])));
            Check.True("input: a line", FlexDuctInput.Parse("line=5,6").Points() == null && FlexDuctInput.Parse("line=5,6").Line[1] == 6);
        }

        private static void FlexReconnectCase()
        {
            AssemblyLibrary library = Library();
            AssemblySample s = Sample(library, "FCU-7.1 kW", "1");
            PlacedAssembly placed = AssemblyPlacer.Place(s, 4000, 6000, Math.PI, false, 1500);
            Dictionary<string, PartPose> poses = placed.Parts.Where(p => p.Source.IsInsert)
                .ToDictionary(p => p.Source.Id, p => new PartPose(p.X, p.Y, p.Rotation, p.ScaleX, p.ScaleY));
            foreach (PlacedPart flex in placed.Parts.Where(p => p.Source.Kind == "flex"))
            {
                Check.True(flex.Source.Id + ": placed as the symbol", flex.Bulges != null);
                FlexDuct same = FlexDuctCore.Reconnect(s, flex.Source.Id, poses, flex.Vertices);
                Check.True(flex.Source.Id + ": nothing moved, nothing changes", same != null && same.Vertices.Count == flex.Vertices.Length
                    && same.Vertices.Select((v, i) => Dist(v, flex.Vertices[i]) < 1e-6 && Math.Abs(v[2] - flex.Bulges[i]) < 1e-9).All(ok => ok));
            }

            // the supply diffuser moved 800 mm sideways: the duct follows it, the box end stays
            PlacedPart supply = placed.Parts.First(p => p.Source.Kind == "flex" && p.Source.Role == "supply");
            string diffuserId = supply.Source.End;
            Dictionary<string, PartPose> moved = new Dictionary<string, PartPose>(poses);
            PartPose old = poses[diffuserId];
            moved[diffuserId] = new PartPose(old.X + 800, old.Y, old.Rotation, old.ScaleX, old.ScaleY);
            FlexDuct follow = FlexDuctCore.Reconnect(s, supply.Source.Id, moved, supply.Vertices);
            double[] last = supply.Vertices[supply.Vertices.Length - 1];
            Check.Near("moved: the first vertex stays", 0, Dist(supply.Vertices[0], follow.Vertices[0]), 1e-6);
            Check.Near("moved: the last vertex moves with the diffuser", 0, Dist(new[] { last[0] + 800, last[1] }, follow.Vertices[follow.Vertices.Count - 1]), 1e-6);
            Check.Equal("moved: still the symbol", 5 * follow.Cells + 7, follow.Vertices.Count);
            Check.Near("moved: chord", Dist(supply.Vertices[0], new[] { last[0] + 800, last[1] }), follow.ChordMm, 1e-6);

            // turned by 90 degrees about its insertion: the end direction turns with it
            moved[diffuserId] = new PartPose(old.X, old.Y - 2500, old.Rotation + Math.PI / 2, old.ScaleX, old.ScaleY);
            FlexDuct far = FlexDuctCore.Reconnect(s, supply.Source.Id, moved, supply.Vertices);
            Check.True("moved 2500 mm further: over 3000 mm is warned", far.ChordMm > 3000 && far.Warnings.Any(w => w.Contains("vượt")));

            // a part that is not drawn: that end keeps the duct as drawn
            Dictionary<string, PartPose> onlyEnd = new Dictionary<string, PartPose> { { diffuserId, poses[diffuserId] } };
            FlexDuct kept = FlexDuctCore.Reconnect(s, supply.Source.Id, onlyEnd, supply.Vertices);
            Check.Near("start not drawn: its end as drawn", 0, Dist(supply.Vertices[0], kept.Vertices[0]), 1e-6);
            Check.True("not a flexible duct of the sample: null", FlexDuctCore.Reconnect(s, "p1", poses, supply.Vertices) == null);

            // a mirrored placement: bulges negated, reconnect keeps them
            PlacedAssembly flipped = AssemblyPlacer.Place(s, 0, 0, 0, true, 1500);
            PlacedPart flippedFlex = flipped.Parts.First(p => p.Source.Kind == "flex");
            Check.True("mirrored placement: the symbol reads mirrored", FlexDuctCore.EndsOf(flippedFlex.Vertices).LeftHanded
                != FlexDuctCore.EndsOf(flippedFlex.Source.Vertices).LeftHanded);
            Dictionary<string, PartPose> flippedPoses = flipped.Parts.Where(p => p.Source.IsInsert)
                .ToDictionary(p => p.Source.Id, p => new PartPose(p.X, p.Y, p.Rotation, p.ScaleX, p.ScaleY));
            FlexDuct flippedAgain = FlexDuctCore.Reconnect(s, flippedFlex.Source.Id, flippedPoses, flippedFlex.Vertices);
            Check.True("mirrored placement: reconnect draws the same", flippedAgain.Vertices.Select((v, i) => Dist(v, flippedFlex.Vertices[i]) < 1e-6
                && Math.Abs(v[2] - flippedFlex.Bulges[i]) < 1e-9).All(ok => ok));
        }

        private static double[] Mid(double[] a, double[] b)
        {
            return new[] { (a[0] + b[0]) / 2, (a[1] + b[1]) / 2 };
        }

        // ---- U5: moving a placed unit with the parts of its assembly (UnitMoveCore)

        private static double[] BoxOfPoints(IEnumerable<double[]> points)
        {
            double[][] p = points.ToArray();
            return new[] { p.Min(q => q[0]), p.Min(q => q[1]), p.Max(q => q[0]), p.Max(q => q[1]) };
        }

        private static void UnitMoveCase()
        {
            AssemblyLibrary library = Library();
            AssemblySample sample = Sample(library, "FCU-2.2 kW", "1");
            PlacedAssembly placed = AssemblyPlacer.Place(sample, 0, 0, 0, false, 1500);
            List<DrawnPart> parts = placed.Parts.Select(p => new DrawnPart
            {
                Kind = p.Source.Kind, Id = p.Source.Id, TrueName = p.Source.TrueName,
                Box = BoxOfPoints(p.Vertices != null ? p.Vertices : p.Corners), Vertices = p.Vertices
            }).ToList();
            double[] unitBox = BoxOfPoints(placed.UnitCorners);
            double[] group = unitBox.ToArray();
            foreach (DrawnPart part in parts)
            {
                group[0] = Math.Min(group[0], part.Box[0]); group[1] = Math.Min(group[1], part.Box[1]);
                group[2] = Math.Max(group[2], part.Box[2]); group[3] = Math.Max(group[3], part.Box[3]);
            }

            double[][] big = Rect(-20000, -20000, 20000, 20000);
            double width = group[2] - group[0], height = group[3] - group[1];

            // to a point: the insertion point (0, 0) goes there, the box with it
            UnitMovePlan toPoint = UnitMoveCore.Plan(new UnitMoveRequest { X = 1000, Y = 500 }, 0, 0, 0, group, big);
            Check.True("point: ok", toPoint.Ok);
            Check.Near("point: dx", 1000, toPoint.Dx);
            Check.Near("point: dy", 500, toPoint.Dy);
            Check.Near("point: the box moved by the same", group[0] + 1000, toPoint.Box[0]);
            Check.Near("point: the box keeps its size", height, toPoint.Box[3] - toPoint.Box[1]);

            // against a side of the room at an offset: the nearest edge of the group is offset mm from it, only the perpendicular axis moves
            foreach (string wall in UnitMoveCore.Walls)
            {
                UnitMovePlan p = UnitMoveCore.Plan(new UnitMoveRequest { Mode = UnitMoveRequest.ModeWall, Wall = wall, OffsetMm = 400 }, 0, 0, 0, group, big);
                Check.True("wall " + wall + ": ok", p.Ok);
                double[] moved = p.Box;
                if (wall == "north") { Check.Near("north: 400 below the wall", 20000 - 400, moved[3]); Check.Near("north: x unchanged", 0, p.Dx); }
                if (wall == "south") { Check.Near("south: 400 above the wall", -20000 + 400, moved[1]); Check.Near("south: x unchanged", 0, p.Dx); }
                if (wall == "east") { Check.Near("east: 400 inside the wall", 20000 - 400, moved[2]); Check.Near("east: y unchanged", 0, p.Dy); }
                if (wall == "west") { Check.Near("west: 400 inside the wall", -20000 + 400, moved[0]); Check.Near("west: y unchanged", 0, p.Dy); }
            }

            Check.False("wall without a room outline is refused", UnitMoveCore.Plan(
                new UnitMoveRequest { Mode = UnitMoveRequest.ModeWall, Wall = "north" }, 0, 0, 0, group, null).Ok);
            Check.False("an unknown wall is refused", UnitMoveCore.Plan(
                new UnitMoveRequest { Mode = UnitMoveRequest.ModeWall, Wall = "up" }, 0, 0, 0, group, big).Ok);

            // a turn of 90 degrees about the insertion point swaps width and height, a unit already at that rotation does not turn
            UnitMovePlan turn = UnitMoveCore.Plan(new UnitMoveRequest { Mode = UnitMoveRequest.ModePoint, X = 0, Y = 0, RotationDeg = 90 }, 0, 0, 0, group, big);
            Check.Near("turn: 90 degrees", Math.PI / 2, turn.RotateRad, 1e-9);
            Check.Near("turn: width and height swap", width, turn.Box[3] - turn.Box[1], 1e-6);
            Check.Near("turn: height becomes the width", height, turn.Box[2] - turn.Box[0], 1e-6);
            UnitMovePlan same = UnitMoveCore.Plan(new UnitMoveRequest { X = 5, Y = 5, RotationDeg = 90 }, 0, 0, 90, group, big);
            Check.Near("no turn when the unit already has the rotation", 0, same.RotateRad, 1e-12);
            UnitMovePlan wrap = UnitMoveCore.Plan(new UnitMoveRequest { X = 0, Y = 0, RotationDeg = 350 }, 0, 0, 10, group, big);
            Check.Near("the shortest turn: 10 to 350 is minus 20 degrees", -20.0 * Math.PI / 180.0, wrap.RotateRad, 1e-9);
            DrawnPart flex = parts.First(p => p.Vertices != null);
            DrawnPart turnedFlex = UnitMoveCore.Moved(flex, UnitMoveCore.Plan(
                new UnitMoveRequest { X = 0, Y = 0, RotationDeg = 90 }, 0, 0, 0, group, big));
            double before = Math.Sqrt(Math.Pow(flex.Vertices[0][0] - flex.Vertices[flex.Vertices.Length - 1][0], 2) + Math.Pow(flex.Vertices[0][1] - flex.Vertices[flex.Vertices.Length - 1][1], 2));
            double after = Math.Sqrt(Math.Pow(turnedFlex.Vertices[0][0] - turnedFlex.Vertices[turnedFlex.Vertices.Length - 1][0], 2) + Math.Pow(turnedFlex.Vertices[0][1] - turnedFlex.Vertices[turnedFlex.Vertices.Length - 1][1], 2));
            Check.Near("a rigid turn keeps the flexible duct length", before, after, 1e-6);

            // the checks run again: only what the move adds is reported
            UnitMovePlan far = UnitMoveCore.Plan(new UnitMoveRequest { X = 3000, Y = 0 }, 0, 0, 0, group, big);
            Check.Equal("a move inside a big room adds no warning", 0, UnitMoveCore.NewWarnings(parts, unitBox, big, 3000, far).Count);
            double[][] snug = Rect(group[0] - 200, group[1] - 200, group[2] + 200, group[3] + 200);
            Check.Equal("the group fits its snug room as it stands", 0, UnitMoveCore.Checks(parts, unitBox, snug, 3000).Where(w => w.StartsWith("Cửa gió", StringComparison.Ordinal)).Count());
            List<string> out2 = UnitMoveCore.NewWarnings(parts, unitBox, snug, 3000, far);
            Check.True("moved out of a snug room: the diffusers are outside: " + string.Join(" | ", out2),
                out2.Count(w => w.StartsWith("Cửa gió", StringComparison.Ordinal)) >= 1);
            UnitMovePlan back = UnitMoveCore.Plan(new UnitMoveRequest { X = 0, Y = 0 }, 0, 0, 0, group, snug);
            Check.Equal("not moving adds nothing", 0, UnitMoveCore.NewWarnings(parts, unitBox, snug, 3000, back).Count);
        }

        private static double[][] Rect(double x0, double y0, double x1, double y1)
        {
            return new[] { new[] { x0, y0 }, new[] { x1, y0 }, new[] { x1, y1 }, new[] { x0, y1 } };
        }

        private static void AssertAllInside(string name, double[][] polygon, List<PlacedUnitPose> poses, double clearance)
        {
            for (int i = 0; i < poses.Count; i++)
            {
                double[] centre = { poses[i].X, poses[i].Y };
                // Rotate into the wall frame by testing the four rotated corners with the clearance added.
                double[][] corners = UnitPlacer.Corners(poses[i], W + 2 * clearance, H + 2 * clearance);
                bool inside = true;
                foreach (double[] corner in corners)
                    inside &= UnitPlacer.Inside(polygon, corner[0], corner[1]);
                Check.True(name + " unit " + i + " inside with clearance", inside,
                    "centre " + centre[0] + "," + centre[1]);
                Check.True(name + " unit " + i + " fits flag", poses[i].Fits);
                for (int j = i + 1; j < poses.Count; j++)
                {
                    double d = Math.Sqrt(Math.Pow(poses[i].X - poses[j].X, 2) + Math.Pow(poses[i].Y - poses[j].Y, 2));
                    Check.True(name + " units " + i + "," + j + " apart", d >= W + UnitPlacer.UnitGap - 1,
                        d.ToString("0.0"));
                }
            }
        }

        private static void CatalogChecks()
        {
            UnitFamily f = UnitCatalog.Cassette;
            Check.Equal("9 models", 9, f.Models.Length);
            Check.Equal("first", "FCU-CAS-2.8 kW", f.Models[0].BlockName);
            Check.Equal("14 name", "FCU-CAS-14 kW", f.Models[7].BlockName);
            Check.Equal("9.0 name", "FCU-CAS-9.0 kW", f.Models[5].BlockName);
            for (int i = 1; i < f.Models.Length; i++)
                Check.True("ascending " + i, f.Models[i].Index > f.Models[i - 1].Index && f.Models[i].Kw > f.Models[i - 1].Kw);
            Check.True("unknown family falls back", ReferenceEquals(UnitCatalog.Find("nope"), UnitCatalog.Cassette));
            Check.True("find case-insensitive", ReferenceEquals(UnitCatalog.Find("fcu-cas"), UnitCatalog.Cassette));
        }

        // ---- unit families plan, step U1 (docs/UNIT_FAMILIES_PLAN.md): catalog, selection, local outdoor pairing

        private static UnitModel Named(UnitFamily family, string block)
        {
            foreach (UnitModel model in family.Models)
            {
                if (model.BlockName == block)
                    return model;
            }

            return null;
        }

        private static void FamilyCatalog()
        {
            Check.Equal("ten families (FCU-CES added 12/12)", 10, UnitCatalog.AllFamilies.Length);
            Check.Equal("dialogs offer every family", 10, UnitCatalog.Families.Length);
            Check.True("FCU-CES comes after FCU-DUCT (VRV families together)",
                Array.IndexOf(UnitCatalog.AllFamilies, UnitCatalog.VrvCeiling) == Array.IndexOf(UnitCatalog.AllFamilies, UnitCatalog.VrvDucted) + 1);
            UnitFamily ces = UnitCatalog.VrvCeiling;
            Check.Equal("FCU-CES name", "FCU-CES", ces.Name);
            Check.True("FCU-CES found by name", ReferenceEquals(UnitCatalog.TryFind("fcu-ces"), ces));
            Check.Equal("FCU-CES is VRV", UnitSystem.Vrv, ces.System);
            Check.Equal("FCU-CES is ceiling-suspended", UnitMount.CeilingSuspended, ces.Mount);
            Check.False("FCU-CES offers every model (no max index)", ces.UsesMaxIndex);
            Check.Equal("FCU-CES models", 5, ces.Models.Length);
            string[] cesBlocks = { "FCU-CES-3.6 kW", "FCU-CES-7.1 kW", "FCU-CES-11.2 kW", "FCU-CES-14.1 kW", "FCU-CES-15.5 kW" };
            int[] cesIndex = { 32, 63, 100, 125, 140 };
            double[] cesKw = { 3.6, 7.1, 11.2, 14.1, 15.5 };
            double[] cesWidth = { 960, 1160, 1400, 1590, 1590 };
            for (int i = 0; i < 5; i++)
            {
                UnitModel m = ces.Models[i];
                Check.Equal("FCU-CES block " + i, cesBlocks[i], m.BlockName);
                Check.Equal("FCU-CES index " + cesBlocks[i], cesIndex[i], m.Index);
                Check.Near("FCU-CES kW " + cesBlocks[i], cesKw[i], m.Kw);
                Check.Near("FCU-CES width " + cesBlocks[i], cesWidth[i], ces.WidthOf(m));
                Check.Near("FCU-CES depth " + cesBlocks[i], 681, ces.HeightOf(m));
                Check.Near("FCU-CES centre x " + cesBlocks[i], 0, ces.CentreXOf(m));
                Check.Near("FCU-CES centre y (back edge at y = 0) " + cesBlocks[i], -340.5, ces.CentreYOf(m));
                Check.True("FCU-CES block maps to its family " + i, ReferenceEquals(UnitCatalog.FamilyOfBlock(cesBlocks[i]), ces));
                Check.True("FCU-CES pin key is the Daikin index " + i, UnitCatalog.PinKeyOf(m) == cesIndex[i] && ReferenceEquals(UnitCatalog.ModelOfPin(ces, cesIndex[i]), m));
            }
            Check.Equal("FCU-CES kW list", "3.6, 7.1, 11.2, 14.1, 15.5 kW", UnitCatalog.KwListText(ces));
            Check.True("FCU-CES 14.1 by kW", ReferenceEquals(UnitCatalog.ModelOfKw(ces, 14.1), ces.Models[3]));
            Check.True("FCU-CES 14.0 is none (the block says 14.1)", UnitCatalog.ModelOfKw(ces, 14.0) == null);
            UnitFamily cesLocal;
            Check.True("not a local unit (no local outdoor pairing)", LocalOutdoorLayout.Identify("FCU-CES-7.1 kW", 0, out cesLocal) == null && cesLocal == null);
            Check.True("the cassette is the first (default) family", ReferenceEquals(UnitCatalog.Families[0], UnitCatalog.Cassette));
            Check.True("every name is found", UnitCatalog.AllFamilies.All(f => ReferenceEquals(UnitCatalog.TryFind(f.Name), f)));
            Check.True("unknown name has no family", UnitCatalog.TryFind("nope") == null);
            Check.True("find is case-insensitive", ReferenceEquals(UnitCatalog.Find("iu-wall"), UnitCatalog.LocalWall));
            Check.Equal("VRV wall models", 6, UnitCatalog.VrvWall.Models.Length);
            Check.Equal("VRV wall first", "FCU - WALL - 2.2 kW", UnitCatalog.VrvWall.Models[0].BlockName);
            Check.Equal("VRV wall last", "FCU - WALL - 7.1 kW", UnitCatalog.VrvWall.Models[5].BlockName);
            Check.Near("VRV wall 2.2 width", 795, UnitCatalog.VrvWall.WidthOf(UnitCatalog.VrvWall.Models[0]));
            Check.Near("VRV wall 4.5 width", 1050, UnitCatalog.VrvWall.WidthOf(UnitCatalog.VrvWall.Models[3]));
            Check.Equal("VRV ducted models", 12, UnitCatalog.VrvDucted.Models.Length);
            Check.Equal("VRV ducted 16 name is not uniform", "FCU-16 kW", UnitCatalog.VrvDucted.Models[9].BlockName);
            Check.Equal("VRV ducted 14.0 name", "FCU-14.0 kW", UnitCatalog.VrvDucted.Models[8].BlockName);
            Check.Equal("VRV ducted last", "FCU-28.0 kW", UnitCatalog.VrvDucted.Models[11].BlockName);
            Check.Near("VRV ducted 28 width", 1480, UnitCatalog.VrvDucted.WidthOf(UnitCatalog.VrvDucted.Models[11]));
            Check.Near("VRV ducted 28 depth", 1260, UnitCatalog.VrvDucted.HeightOf(UnitCatalog.VrvDucted.Models[11]));
            Check.Near("VRV ducted 2.2 width", 656, UnitCatalog.VrvDucted.WidthOf(UnitCatalog.VrvDucted.Models[0]));
            Check.Equal("local ducted", "IU-12.5 kW", UnitCatalog.LocalDucted.Models[4].BlockName);
            Check.Equal("local cassette", "IU-CAS 7.1 kW", UnitCatalog.LocalCassette.Models[2].BlockName);
            Check.Equal("local ceiling", "IU-Ap tran 10.0 kW", UnitCatalog.LocalCeiling.Models[3].BlockName);
            Check.Equal("local floor keeps the capital KW", "IU-TU DUNG 14.0 KW", UnitCatalog.LocalFloor.Models[5].BlockName);
            Check.Near("ceiling 7.1 depth", 1270, UnitCatalog.LocalCeiling.HeightOf(UnitCatalog.LocalCeiling.Models[2]));
            Check.Near("ceiling base is the left end", 579.5, UnitCatalog.LocalCeiling.CentreXOf(UnitCatalog.LocalCeiling.Models[0]));
            Check.Near("local cassette keeps the cassette body", 950, UnitCatalog.LocalCassette.WidthOf(UnitCatalog.LocalCassette.Models[0]));
            Check.Near("local cassette centre y (F0: base point on the -X edge)", 0, UnitCatalog.LocalCassette.CentreYOf(UnitCatalog.LocalCassette.Models[0]));
            Check.Near("local cassette centre x (F0)", 475, UnitCatalog.LocalCassette.CentreXOf(UnitCatalog.LocalCassette.Models[0]));
            Check.Equal("local wall models", 5, UnitCatalog.LocalWall.Models.Length);
            Check.True("local wall is one dynamic block", UnitCatalog.LocalWall.Models.All(m => m.BlockName == UnitCatalog.LocalWallBlock));
            Check.Equal("local wall 2.5 state", "9000/12000 btu/h", UnitCatalog.LocalWall.Models[0].Visibility);
            Check.Equal("local wall 3.5 state", "9000/12000 btu/h", UnitCatalog.LocalWall.Models[1].Visibility);
            Check.Equal("local wall 5.0 state", "15000/18000/24000 btu/h", UnitCatalog.LocalWall.Models[2].Visibility);
            Check.Equal("local wall 7.1 state", "15000/18000/24000 btu/h", UnitCatalog.LocalWall.Models[4].Visibility);
            Check.Equal("packaged models", 5, UnitCatalog.Packaged.Models.Length);
            Check.Equal("packaged name", "IDU-100000 BTUH", UnitCatalog.Packaged.Models[0].BlockName);
            Check.Near("100000 BTUH is 29.31 kW", 29.3071, UnitCatalog.Packaged.Models[0].Kw, 1e-3);
            Check.Near("200000 BTUH is 58.61 kW", 58.6143, UnitCatalog.Packaged.Models[4].Kw, 1e-3);
            Check.Equal("systems", UnitSystem.Vrv, UnitCatalog.VrvDucted.System);
            Check.Equal("local system", UnitSystem.Local, UnitCatalog.Packaged.System);
            Check.Equal("mounts", UnitMount.FloorStanding, UnitCatalog.LocalFloor.Mount);
            Check.Equal("wall mount", UnitMount.Wall, UnitCatalog.VrvWall.Mount);
            foreach (UnitFamily family in UnitCatalog.AllFamilies)
            {
                Check.True(family.Name + " has a base point note", !string.IsNullOrEmpty(family.BasePoint));
                for (int i = 1; i < family.Models.Length; i++)
                    Check.True(family.Name + " ascending " + i, family.Models[i].Kw > family.Models[i - 1].Kw);
                foreach (UnitModel model in family.Models)
                    Check.True(family.Name + " " + model.BlockName + " has a body", family.WidthOf(model) > 0 && family.HeightOf(model) > 0);
            }

            Check.Equal("the cassette is unchanged", 9, UnitCatalog.Cassette.Models.Length);
            Check.Near("the cassette body is unchanged", 950, UnitCatalog.Cassette.WidthOf(UnitCatalog.Cassette.Models[0]));
            Check.Near("the cassette centre y (F0)", 0, UnitCatalog.Cassette.CentreYOf(UnitCatalog.Cassette.Models[0]));
            Check.Near("the cassette centre x (F0)", 475, UnitCatalog.Cassette.CentreXOf(UnitCatalog.Cassette.Models[0]));
        }

        private static void FamilyChoose()
        {
            UnitSettings s = new UnitSettings();
            Check.Equal("VRV wall 3.0 kW is 3.6", "FCU - WALL - 3.6 kW", UnitSelector.Choose(3.0, UnitCatalog.VrvWall, s, 0).Model.BlockName);
            Check.Equal("VRV wall 8 kW needs two", 2, UnitSelector.Choose(8.0, UnitCatalog.VrvWall, s, 0).Units);
            Check.Equal("VRV ducted 10 kW is 11.2", "FCU-11.2 kW", UnitSelector.Choose(10.0, UnitCatalog.VrvDucted, s, 0).Model.BlockName);
            // the default MaxIndex 140 limits the cassettes only: ducted 22.4 (index 200) and 28 (index 250) are offered.
            Check.Equal("VRV ducted 25 kW is 28.0", "FCU-28.0 kW", UnitSelector.Choose(25.0, UnitCatalog.VrvDucted, s, 0).Model.BlockName);
            Check.Equal("VRV ducted 25 kW is one unit", 1, UnitSelector.Choose(25.0, UnitCatalog.VrvDucted, s, 0).Units);
            Check.Equal("cassette 25 kW still splits", 2, UnitSelector.Choose(25.0, UnitCatalog.Cassette, s, 0).Units);
            Check.Equal("local ducted 5.5 kW is 6.0", "IU-6.0 kW", UnitSelector.Choose(5.5, UnitCatalog.LocalDucted, s, 0).Model.BlockName);
            Check.Equal("local ducted 5.0 kW is 5.0", "IU-5.0 kW", UnitSelector.Choose(5.0, UnitCatalog.LocalDucted, s, 0).Model.BlockName);
            Check.Equal("local wall 4.0 kW is 5.0", 5.0, UnitSelector.Choose(4.0, UnitCatalog.LocalWall, s, 0).Model.Kw);
            Check.Equal("local wall 2.0 kW is 2.5", 2.5, UnitSelector.Choose(2.0, UnitCatalog.LocalWall, s, 0).Model.Kw);
            Check.Equal("local wall 3.5 kW is 3.5", 3.5, UnitSelector.Choose(3.5, UnitCatalog.LocalWall, s, 0).Model.Kw);
            Check.Equal("local floor 6.5 kW is 7.1", "IU-TU DUNG 7.1 KW", UnitSelector.Choose(6.5, UnitCatalog.LocalFloor, s, 0).Model.BlockName);
            // 100000 BTUH = 29.31 kW, with the 3 percent tolerance it covers up to 30.19 kW.
            Check.Equal("packaged 31 kW is 120000", "IDU-120000 BTUH", UnitSelector.Choose(31.0, UnitCatalog.Packaged, s, 0).Model.BlockName);
            Check.True("packaged 70 kW is undersized", UnitSelector.Choose(70.0, UnitCatalog.Packaged, new UnitSettings { MaxUnitsPerRoom = 1 }, 0).Undersized);
            // FCU-CES (12/12): selection by the kW of the block name, 14.1 and 15.5 included
            UnitFamily ces = UnitCatalog.VrvCeiling;
            Check.Equal("FCU-CES 3.0 kW is 3.6", "FCU-CES-3.6 kW", UnitSelector.Choose(3.0, ces, s, 0).Model.BlockName);
            Check.Equal("FCU-CES 5.0 kW is 7.1", "FCU-CES-7.1 kW", UnitSelector.Choose(5.0, ces, s, 0).Model.BlockName);
            Check.Equal("FCU-CES 12.0 kW is 14.1", "FCU-CES-14.1 kW", UnitSelector.Choose(12.0, ces, s, 0).Model.BlockName);
            Check.Equal("FCU-CES 14.5 kW is 14.1 (3 percent tolerance: 14.52)", "FCU-CES-14.1 kW", UnitSelector.Choose(14.5, ces, s, 0).Model.BlockName);
            Check.Equal("FCU-CES 14.6 kW is 15.5", "FCU-CES-15.5 kW", UnitSelector.Choose(14.6, ces, s, 0).Model.BlockName);
            Check.Equal("FCU-CES 15.5 kW is 15.5, one unit", 1, UnitSelector.Choose(15.5, ces, s, 0).Units);
            Check.Equal("FCU-CES 20 kW needs two", 2, UnitSelector.Choose(20.0, ces, s, 0).Units);
            Check.Equal("FCU-CES 20 kW: two 11.2", "FCU-CES-11.2 kW", UnitSelector.Choose(20.0, ces, s, 0).Model.BlockName);
            Check.Equal("FCU-CES ignores a low max index", "FCU-CES-15.5 kW",
                UnitSelector.Choose(15.0, ces, new UnitSettings { MaxIndex = 50 }, 0).Model.BlockName);
            UnitChoice cesPin = UnitSelector.ChoosePinned(20.0, ces, s, UnitCatalog.ModelOfPin(ces, 125), 0);
            Check.True("FCU-CES pinned index 125: two 14.1 kW", cesPin.Units == 2 && cesPin.Model.BlockName == "FCU-CES-14.1 kW" && !cesPin.Undersized);
            Check.True("FCU-CES as the project default", ReferenceEquals(UnitCatalog.FamilyFor(null, new UnitSettings { Family = "FCU-CES" }), ces));
            Check.True("FCU-CES settings round trip", UnitSettings.Deserialize(new UnitSettings { Family = "FCU-CES" }.Serialize()).Family == "FCU-CES");
            string cesError;
            Check.True("FCU-CES settings are valid", new UnitSettings { Family = "FCU-CES" }.IsValid(out cesError));
            UnitSettings wall = new UnitSettings { Family = "FCU-WALL" };
            Check.True("project default family", ReferenceEquals(UnitCatalog.FamilyFor(null, wall), UnitCatalog.VrvWall));
            Check.True("room family wins", ReferenceEquals(UnitCatalog.FamilyFor("FCU-DUCT", wall), UnitCatalog.VrvDucted));
            Check.True("unknown room family is the default", ReferenceEquals(UnitCatalog.FamilyFor("nope", wall), UnitCatalog.VrvWall));
            Check.True("no settings is the cassette", ReferenceEquals(UnitCatalog.FamilyFor(null, null), UnitCatalog.Cassette));
            Check.True("settings family survives a round trip", UnitSettings.Deserialize(wall.Serialize()).Family == "FCU-WALL");
        }

        private static void LocalPairing()
        {
            OutdoorPair p = LocalOutdoor.Pair(UnitCatalog.LocalDucted, Named(UnitCatalog.LocalDucted, "IU-5.0 kW"), false);
            Check.Equal("IU 5.0 to NIV 5.0", "OU-NIV 5.0 kW-Plan view", p.BlockName);
            Check.Equal("no warning", "", p.Warning);
            p = LocalOutdoor.Pair(UnitCatalog.LocalCassette, Named(UnitCatalog.LocalCassette, "IU-CAS 14.0 kW"), false);
            Check.Equal("14 kW is `14 kW` (template name)", "OU-NIV 14 kW-Plan view", p.BlockName);
            p = LocalOutdoor.Pair(UnitCatalog.LocalCeiling, Named(UnitCatalog.LocalCeiling, "IU-Ap tran 12.5 kW"), false);
            Check.Equal("ceiling 12.5", "OU-NIV 12.5 kW-Plan view", p.BlockName);
            p = LocalOutdoor.Pair(UnitCatalog.LocalFloor, Named(UnitCatalog.LocalFloor, "IU-TU DUNG 10.0 KW"), false);
            Check.Equal("floor 10.0", "OU-NIV 10.0 kW-Plan view", p.BlockName);
            p = LocalOutdoor.Pair(UnitCatalog.LocalWall, UnitCatalog.LocalWall.Models[0], false);
            Check.Equal("wall 2.5", "OU-NIV 2.5 kW-Plan view", p.BlockName);
            p = LocalOutdoor.Pair(UnitCatalog.LocalWall, UnitCatalog.LocalWall.Models[1], false);
            Check.Equal("wall 3.5", "OU-NIV 3.5 kW-Plan view", p.BlockName);
            p = LocalOutdoor.Pair(UnitCatalog.LocalDucted, Named(UnitCatalog.LocalDucted, "IU-12.5 kW"), true);
            Check.Equal("heat pump 12.5", "OU-HP 12.5 kW-Plan view", p.BlockName);
            Check.Equal("heat pump has no warning at 12.5", "", p.Warning);
            p = LocalOutdoor.Pair(UnitCatalog.LocalDucted, Named(UnitCatalog.LocalDucted, "IU-5.0 kW"), true);
            Check.Equal("heat pump 5.0 falls back to NIV", "OU-NIV 5.0 kW-Plan view", p.BlockName);
            Check.Contains("heat pump 5.0 warns", p.Warning, "OU-HP");
            Check.Contains("the warning is Vietnamese", p.Warning, "Dàn nóng");
            p = LocalOutdoor.Pair(UnitCatalog.Packaged, UnitCatalog.Packaged.Models[2], false);
            Check.Equal("IDU 160000", "OU-160000 BTUH", p.BlockName);
            p = LocalOutdoor.Pair(UnitCatalog.VrvDucted, UnitCatalog.VrvDucted.Models[0], false);
            Check.True("VRV has no local pair", p.BlockName == null);
            Check.True("VRV warns", p.Warning.Length > 0);
            p = LocalOutdoor.Pair(null, null, false);
            Check.True("no unit, no pair", p.BlockName == null && p.Warning.Length > 0);
            p = LocalOutdoor.Pair(UnitCatalog.LocalDucted, new UnitModel { Kw = 4.0, BlockName = "x" }, false);
            Check.Equal("4.0 kW has no NIV: next size up", "OU-NIV 5.0 kW-Plan view", p.BlockName);
            Check.True("and warns", p.Warning.Length > 0);
            p = LocalOutdoor.Pair(UnitCatalog.LocalDucted, new UnitModel { Kw = 20.0, BlockName = "x" }, false);
            Check.Equal("20 kW: the largest", "OU-NIV 14 kW-Plan view", p.BlockName);
            Check.True("and warns too", p.Warning.Length > 0);
        }

        private static void ChooseOne()
        {
            UnitSettings s = new UnitSettings();
            UnitFamily f = UnitCatalog.Cassette;
            Check.Equal("2.0 -> 25", 25, UnitSelector.Choose(2.0, f, s, 0).Model.Index);
            Check.Equal("2.8 -> 25", 25, UnitSelector.Choose(2.8, f, s, 0).Model.Index);
            Check.Equal("3.0 -> 32", 32, UnitSelector.Choose(3.0, f, s, 0).Model.Index);
            Check.Equal("5.6 -> 50", 50, UnitSelector.Choose(5.6, f, s, 0).Model.Index);
            Check.Equal("7.5 -> 80", 80, UnitSelector.Choose(7.5, f, s, 0).Model.Index);
            Check.Equal("16 -> 140", 140, UnitSelector.Choose(16, f, s, 0).Model.Index);
            Check.Equal("units", 1, UnitSelector.Choose(5.0, f, s, 0).Units);
            Check.True("no load", UnitSelector.Choose(0, f, s, 0) == null);
            Check.True("negative load", UnitSelector.Choose(-1, f, s, 0) == null);
            Check.True("NaN load", UnitSelector.Choose(double.NaN, f, s, 0) == null);
        }

        private static void ChooseTolerance()
        {
            UnitFamily f = UnitCatalog.Cassette;
            UnitSettings s = new UnitSettings { Tolerance = 0.03 };
            Check.Equal("2.85 within 3 percent -> 25", 25, UnitSelector.Choose(2.85, f, s, 0).Model.Index);
            Check.Equal("2.95 over 3 percent -> 32", 32, UnitSelector.Choose(2.95, f, s, 0).Model.Index);
            s.Tolerance = 0;
            Check.Equal("2.85 no tolerance -> 32", 32, UnitSelector.Choose(2.85, f, s, 0).Model.Index);
        }

        private static void ChooseSplit()
        {
            UnitFamily f = UnitCatalog.Cassette;
            UnitSettings s = new UnitSettings();
            UnitChoice two = UnitSelector.Choose(17, f, s, 0);
            Check.Equal("17 kW -> 2 units", 2, two.Units);
            Check.Equal("17 kW -> 80 each", 80, two.Model.Index);
            Check.Near("per unit", 8.5, two.PerUnitKw);
            UnitChoice three = UnitSelector.Choose(40, f, s, 0);
            Check.Equal("40 kW -> 3 units", 3, three.Units);
            Check.Equal("40 kW -> 125 each", 125, three.Model.Index);
            Check.False("not undersized", three.Undersized);
            UnitChoice forced = UnitSelector.Choose(10, f, s, 4);
            Check.Equal("override units", 4, forced.Units);
            Check.Equal("override index", 25, forced.Model.Index);

            s.MaxIndex = 100;
            UnitChoice capped = UnitSelector.Choose(17, f, s, 0);
            Check.Equal("max index 100: 2 units", 2, capped.Units);
            Check.Equal("max index 100: index", 80, capped.Model.Index);
            UnitChoice capped2 = UnitSelector.Choose(30, f, s, 0);
            Check.Equal("max index 100, 30 kW: 3 units", 3, capped2.Units);
            Check.Equal("max index 100, 30 kW: index", 100, capped2.Model.Index);
        }

        private static void ChooseLimits()
        {
            UnitFamily f = UnitCatalog.Cassette;
            UnitSettings s = new UnitSettings { MaxUnitsPerRoom = 2 };
            UnitChoice c = UnitSelector.Choose(60, f, s, 0);
            Check.Equal("capped units", 2, c.Units);
            Check.Equal("largest model", 140, c.Model.Index);
            Check.True("flagged undersized", c.Undersized);
            s.MaxIndex = 10;
            Check.Equal("tiny max index keeps smallest", 25, UnitSelector.Choose(1, f, s, 0).Model.Index);
        }

        private static void SettingsRoundTrip()
        {
            UnitSettings s = new UnitSettings { Clearance = 450.5, MaxIndex = 100, Tolerance = 0.05, MaxUnitsPerRoom = 4, Family = "FCU-CAS" };
            UnitSettings back = UnitSettings.Deserialize(s.Serialize());
            Check.Near("clearance", 450.5, back.Clearance);
            Check.Equal("max index", 100, back.MaxIndex);
            Check.Near("tolerance", 0.05, back.Tolerance);
            Check.Equal("units", 4, back.MaxUnitsPerRoom);
            Check.Equal("family", "FCU-CAS", back.Family);
            string error;
            Check.True("valid", back.IsValid(out error), error);
        }

        private static void SettingsBad()
        {
            UnitSettings d = new UnitSettings();
            UnitSettings s = UnitSettings.Deserialize("clearance=abc\nmaxindex=-4\ntolerance=9\nmaxunits=0\nfoo\n=3\nfamily=");
            Check.Near("clearance default", d.Clearance, s.Clearance);
            Check.Equal("index default", d.MaxIndex, s.MaxIndex);
            Check.Near("tolerance default", d.Tolerance, s.Tolerance);
            Check.Equal("units default", d.MaxUnitsPerRoom, s.MaxUnitsPerRoom);
            Check.Equal("family default", d.Family, s.Family);
            Check.Near("null text", d.Clearance, UnitSettings.Deserialize(null).Clearance);
            string error;
            Check.False("invalid clearance", new UnitSettings { Clearance = -1 }.IsValid(out error));
            Check.False("invalid units", new UnitSettings { MaxUnitsPerRoom = 0 }.IsValid(out error));
        }

        private static void Tags()
        {
            RoomTags.RoomTag room = RoomTags.ParseRoom(new object[] { "HVACAI_ROOM", "R7", "room", "PHÒNG KHÁCH", 25.44 });
            Check.True("room parsed", room != null);
            Check.Equal("room id", "R7", room.Id);
            Check.False("room not shaft", room.IsShaft);
            Check.Near("room area", 25.44, room.AreaM2);
            Check.True("shaft", RoomTags.ParseRoom(new object[] { "HVACAI_ROOM", "R2", "shaft", "", 1.4 }).IsShaft);
            Check.True("short room tag", RoomTags.ParseRoom(new object[] { "HVACAI_ROOM", "R2" }) == null);
            Check.True("bad area", RoomTags.ParseRoom(new object[] { "HVACAI_ROOM", "R2", "room", "x", "n" }) == null);
            Check.True("null values", RoomTags.ParseRoom(null) == null);

            RoomTags.LoadTag load = RoomTags.ParseLoad(new object[] { "HVACAI_LOAD", "office", 130.0, 3.9, 1.1 });
            Check.True("load parsed", load != null);
            Check.Equal("room type", "office", load.RoomType);
            Check.Near("w per m2", 130, load.WattsPerM2);
            Check.Near("load kw", 3.9, load.LoadKw);
            Check.Near("safety", 1.1, load.SafetyFactor);
            Check.True("short load tag", RoomTags.ParseLoad(new object[] { "HVACAI_LOAD", "office", 1.0 }) == null);
        }

        private static void DominantAngle()
        {
            Check.Near("axis aligned", 0, UnitPlacer.DominantAngle(Rect(0, 0, 8000, 3000)), 1e-9);
            double a = 30 * Math.PI / 180;
            double[][] rotated = RotatedRect(0, 0, 8000, 3000, a);
            Check.Near("rotated 30", a, UnitPlacer.DominantAngle(rotated), 1e-6);
            double b = 60 * Math.PI / 180; // equals -30 degrees modulo 90
            Check.Near("60 degrees folds to -30", b - Math.PI / 2, UnitPlacer.DominantAngle(RotatedRect(0, 0, 8000, 3000, b)), 1e-6);
            // A short chamfer does not turn the room.
            double[][] chamfer =
            {
                new[] { 0.0, 0.0 }, new[] { 8000.0, 0.0 }, new[] { 8000.0, 2500.0 }, new[] { 7500.0, 3000.0 }, new[] { 0.0, 3000.0 }
            };
            Check.Near("chamfer ignored", 0, UnitPlacer.DominantAngle(chamfer), 0.05);
        }

        private static double[][] RotatedRect(double x0, double y0, double x1, double y1, double angle)
        {
            double[][] r = Rect(x0, y0, x1, y1);
            double cos = Math.Cos(angle), sin = Math.Sin(angle);
            for (int i = 0; i < r.Length; i++)
                r[i] = new[] { r[i][0] * cos - r[i][1] * sin + 1000, r[i][0] * sin + r[i][1] * cos + 500 };
            return r;
        }

        private static void Pole()
        {
            double[] pole = UnitPlacer.Pole(Rect(0, 0, 4000, 4000));
            Check.Near("square pole x", 2000, pole[0], 60);
            Check.Near("square pole y", 2000, pole[1], 60);
            Check.Near("square pole distance", 2000, pole[2], 60);
            double[] strip = UnitPlacer.Pole(Rect(0, 0, 10000, 2000));
            Check.Near("strip pole y", 1000, strip[1], 60);
            Check.Near("strip pole distance", 1000, strip[2], 60);
        }

        private static void OneInRectangle()
        {
            double[][] room = Rect(0, 0, 5000, 4000);
            List<PlacedUnitPose> poses = UnitPlacer.Place(room, 1, W, H, 600);
            Check.Equal("count", 1, poses.Count);
            Check.Near("x centre", 2500, poses[0].X, 100);
            Check.Near("y centre", 2000, poses[0].Y, 100);
            Check.Near("rotation", 0, poses[0].Rotation, 1e-9);
            AssertAllInside("rect", room, poses, 600);
        }

        private static void TwoInLongRoom()
        {
            double[][] room = Rect(0, 0, 10000, 4000);
            List<PlacedUnitPose> poses = UnitPlacer.Place(room, 2, W, H, 600);
            Check.Equal("count", 2, poses.Count);
            Check.Near("first x", 2500, poses[0].X, 150);
            Check.Near("second x", 7500, poses[1].X, 150);
            Check.Near("same y", poses[0].Y, poses[1].Y, 150);
            AssertAllInside("long", room, poses, 600);

            List<PlacedUnitPose> three = UnitPlacer.Place(room, 3, W, H, 600);
            Check.Equal("three count", 3, three.Count);
            AssertAllInside("long3", room, three, 600);
            double s1 = three[1].X - three[0].X, s2 = three[2].X - three[1].X;
            Check.Near("equal spacing", s1, s2, 250);

            // Tall room: units spread along y.
            double[][] tall = Rect(0, 0, 3500, 9000);
            List<PlacedUnitPose> column = UnitPlacer.Place(tall, 2, W, H, 600);
            Check.True("second above first", column[1].Y - column[0].Y > 3000, (column[1].Y - column[0].Y).ToString("0"));
            AssertAllInside("tall", tall, column, 600);
        }

        private static void RotatedRoom()
        {
            double a = 30 * Math.PI / 180;
            double[][] room = RotatedRect(0, 0, 8000, 4000, a);
            List<PlacedUnitPose> poses = UnitPlacer.Place(room, 2, W, H, 600);
            Check.Equal("count", 2, poses.Count);
            Check.Near("rotation follows walls", a, poses[0].Rotation, 1e-6);
            AssertAllInside("rotated", room, poses, 600);
            double[][] corners = UnitPlacer.Corners(poses[0], W, H);
            double edge = Math.Atan2(corners[1][1] - corners[0][1], corners[1][0] - corners[0][0]);
            Check.Near("body edge direction", a, edge, 1e-6);
        }

        private static void LRoom()
        {
            // L: 8000 x 6000 with the upper-right 4000 x 3000 corner cut out.
            double[][] room =
            {
                new[] { 0.0, 0.0 }, new[] { 8000.0, 0.0 }, new[] { 8000.0, 3000.0 }, new[] { 4000.0, 3000.0 },
                new[] { 4000.0, 6000.0 }, new[] { 0.0, 6000.0 }
            };
            List<PlacedUnitPose> one = UnitPlacer.Place(room, 1, W, H, 600);
            AssertAllInside("L one", room, one, 600);
            List<PlacedUnitPose> two = UnitPlacer.Place(room, 2, W, H, 600);
            Check.Equal("L two count", 2, two.Count);
            AssertAllInside("L two", room, two, 600);
            List<PlacedUnitPose> three = UnitPlacer.Place(room, 3, W, H, 600);
            AssertAllInside("L three", room, three, 600);
            foreach (PlacedUnitPose pose in three)
                Check.False("not in the cut-out", pose.X > 4000 && pose.Y > 3000);
        }

        private static void NarrowRoom()
        {
            // 1900 wide: 950 + 2 x 600 does not fit, so the clearance drops to zero and the unit is flagged.
            double[][] room = Rect(0, 0, 9000, 1900);
            List<PlacedUnitPose> poses = UnitPlacer.Place(room, 2, W, H, 600);
            Check.Equal("count", 2, poses.Count);
            foreach (PlacedUnitPose pose in poses)
            {
                Check.False("flagged tight", pose.Fits);
                Check.Near("centred across", 950, pose.Y, 60);
            }

            Check.True("apart", Math.Abs(poses[1].X - poses[0].X) >= W + UnitPlacer.UnitGap - 1);

            // 3000 wide corridor: fits with clearance.
            double[][] corridor = Rect(0, 0, 12000, 2400);
            List<PlacedUnitPose> ok = UnitPlacer.Place(corridor, 3, W, H, 600);
            AssertAllInside("corridor", corridor, ok, 600);
        }

        private static void TinyRoom()
        {
            double[][] room = Rect(0, 0, 900, 900);
            List<PlacedUnitPose> poses = UnitPlacer.Place(room, 1, W, H, 600);
            Check.Equal("count", 1, poses.Count);
            Check.False("does not fit", poses[0].Fits);
            Check.Near("still at the middle", 450, poses[0].X, 60);
            Check.Equal("empty polygon", 0, UnitPlacer.Place(new double[0][], 1, W, H, 600).Count);
            Check.Equal("zero units", 0, UnitPlacer.Place(room, 0, W, H, 600).Count);
        }

        private static void Insertion()
        {
            // plan F0: the new cassette blocks have the base point at the middle of the body's -X edge, body centre (475, 0)
            UnitFamily f = UnitCatalog.Cassette;
            double[] p0 = UnitPlacer.InsertionPoint(new PlacedUnitPose { X = 1000, Y = 2000, Rotation = 0 }, f);
            Check.Near("x", 525, p0[0]);
            Check.Near("y", 2000, p0[1]);
            // Rotated 90 degrees: the body (475, 0) maps to (0, 475) from the base point.
            double[] p90 = UnitPlacer.InsertionPoint(new PlacedUnitPose { X = 1000, Y = 2000, Rotation = Math.PI / 2 }, f);
            Check.Near("x 90", 1000, p90[0], 1e-6);
            Check.Near("y 90", 1525, p90[1], 1e-6);
        }

        private static void DrawnFootprint()
        {
            // plan F0: the body is the closed outline of largest area; the stub and a small outline are left out
            double[][] body = { new[] { 0.0, -475 }, new[] { 950.0, -475 }, new[] { 950.0, 475 }, new[] { 0.0, 475 } };
            double[][] stub = { new[] { -185.0, 316 }, new[] { 0.0, 316 }, new[] { 0.0, 364 }, new[] { -185.0, 364 } };
            double[] fp = UnitFootprint.Body(new[] { stub, body });
            Check.True("a body is found", fp != null);
            Check.Near("width", 950, fp[0]);
            Check.Near("depth", 950, fp[1]);
            Check.Near("centre x", 475, fp[2]);
            Check.Near("centre y", 0, fp[3]);
            Check.True("no outline: none", UnitFootprint.Body(new double[0][][]) == null);
            Check.True("a degenerate outline: none", UnitFootprint.Body(new[] { new[] { new[] { 0.0, 0 }, new[] { 10.0, 0 }, new[] { 20.0, 0 } } }) == null);

            // an OLD definition (base point at the middle of the top edge) still places the body where the core put it
            UnitFamily f = UnitCatalog.Cassette;
            UnitModel catalog = f.Models[3];
            double[][] oldBody = { new[] { -475.0, -950 }, new[] { 475.0, -950 }, new[] { 475.0, 0 }, new[] { -475.0, 0 } };
            UnitModel old = UnitFootprint.Apply(catalog, catalog.BlockName, UnitFootprint.Body(new[] { oldBody }));
            Check.True("a copy, the catalog model is unchanged", !ReferenceEquals(old, catalog) && catalog.Width == 0);
            Check.Equal("the copy keeps the block", catalog.BlockName, old.BlockName);
            Check.Near("the copy keeps the kW", catalog.Kw, old.Kw);
            Check.Near("old centre x", 0, f.CentreXOf(old));
            Check.Near("old centre y", -475, f.CentreYOf(old));
            PlacedUnitPose pose = new PlacedUnitPose { X = 1000, Y = 2000, Rotation = Math.PI / 2 };
            double[] at = UnitPlacer.InsertionPoint(pose, f, old);
            Check.Near("old block at 90: x", 525, at[0], 1e-6);
            Check.Near("old block at 90: y", 2000, at[1], 1e-6);
            // the new definition read from the drawing gives the catalog's insertion
            UnitModel drawn = UnitFootprint.Apply(catalog, null, fp);
            double[] atNew = UnitPlacer.InsertionPoint(pose, f, drawn), atCatalog = UnitPlacer.InsertionPoint(pose, f, catalog);
            Check.Near("new block = catalog: x", atCatalog[0], atNew[0], 1e-6);
            Check.Near("new block = catalog: y", atCatalog[1], atNew[1], 1e-6);
            Check.True("no body: the model itself", ReferenceEquals(UnitFootprint.Apply(catalog, null, null), catalog));
            Check.Equal("no model: a bare one of the block", "FCU-CAS-x", UnitFootprint.Apply(null, "FCU-CAS-x", fp).BlockName);
        }
        // ---- unit assemblies (step U2)

        private static string RepoFile(string name, [CallerFilePath] string here = "")
        {
            return Path.Combine(Path.GetDirectoryName(here), "..", "..", name);
        }

        private static string Fixture(string name, [CallerFilePath] string here = "")
        {
            return Path.Combine(Path.GetDirectoryName(here), name);
        }

        // The light entities of the template (tests/UnitCoreTests/template_entities.json: what TemplateSource.ReadSampleEntities gives
        // for the unit inserts and the air-layer parts of CAD/MEP_DWT_3.dwg) through the C# extractor (step U4a).
        private static List<SampleEntity> _entities;

        private static AssemblyLibrary Library()
        {
            if (_entities == null)
                _entities = LoadCore.Read<SampleEntityFile>(File.ReadAllText(Fixture("template_entities.json")), "template_entities.json").Entities;
            return AssemblyLibrary.FromEntities(_entities, File.ReadAllText(RepoFile(AssemblyLibrary.ProfilesName)), "MEP_DWT_3.dwg");
        }

        private static AssemblySample Sample(AssemblyLibrary library, string model, string variant)
        {
            AssemblySample sample = library.Assemblies.Assemblies.FirstOrDefault(s => s.Model == model && s.Variant == variant);
            Check.True("sample " + model + " " + variant + " exists", sample != null);
            return sample;
        }

        private static AssemblyPart OfKind(AssemblySample sample, string kind, string role)
        {
            return sample.Parts.First(p => p.Kind == kind && p.Role == role);
        }

        private static double Dist(double[] a, double[] b)
        {
            return Math.Sqrt((a[0] - b[0]) * (a[0] - b[0]) + (a[1] - b[1]) * (a[1] - b[1]));
        }

        private static void OutdoorPlanViews()
        {
            // every outdoor block the pairing can return is a plan view (OU-<BTUH> BTUH has no front view in the template)
            foreach (UnitFamily family in UnitCatalog.AllFamilies.Where(f => f.System == UnitSystem.Local))
            {
                foreach (UnitModel model in family.Models)
                {
                    foreach (bool heatPump in new[] { false, true })
                    {
                        string name = LocalOutdoor.Pair(family, model, heatPump).BlockName;
                        Check.True(family.Name + " " + model.BlockName + " has an outdoor unit", name != null);
                        Check.True(name + " is not a front view", name != null && name.IndexOf("Front view", StringComparison.OrdinalIgnoreCase) < 0);
                        Check.True(name + " is a plan view or a packaged OU-BTUH block",
                            name != null && (name.EndsWith("Plan view", StringComparison.Ordinal) || name.EndsWith(" BTUH", StringComparison.Ordinal)));
                    }
                }
            }

            foreach (double kw in new[] { 2.5, 3.5, 5.0, 6.0, 7.1, 10.0, 12.5, 14.0 })
                Check.True("NIV " + kw + " plan view", LocalOutdoor.NivBlock(kw).EndsWith("-Plan view", StringComparison.Ordinal));
            foreach (double kw in new[] { 10.0, 12.5, 14.0 })
                Check.True("HP " + kw + " plan view", LocalOutdoor.HeatPumpBlock(kw).EndsWith("-Plan view", StringComparison.Ordinal));
        }

        private static void AssemblyLoad()
        {
            AssemblyLibrary library = Library();
            Check.Equal("38 samples", 38, library.Assemblies.Assemblies.Count);
            Check.Equal("six room profiles", 6, library.Profiles.Profiles.Count);
            Check.Near("bedroom flex", 1500, library.ProfileFor(RoomProfiles.Bedroom).FlexMm);
            Check.Equal("bedroom family", "FCU-DUCT", library.ProfileFor(RoomProfiles.Bedroom).Family);
            Check.True("an unknown type takes other", ReferenceEquals(library.ProfileFor("nope"), library.ProfileFor(RoomProfiles.Other)));
            Check.True("null takes other", ReferenceEquals(library.ProfileFor(null), library.ProfileFor(RoomProfiles.Other)));
            Check.Near("max flex", 3000, library.MaxFlex);
            foreach (string type in new[] { RoomProfiles.Bedroom, RoomProfiles.Living, RoomProfiles.Office, RoomProfiles.Meeting, RoomProfiles.Corridor, RoomProfiles.Other })
            {
                RoomAssemblyProfile profile = library.ProfileFor(type);
                Check.True(type + " flex within the limit", profile.FlexMm > 0 && profile.FlexMm <= 3000);
                AssemblyPick pick = library.Pick(UnitCatalog.VrvDucted, UnitCatalog.VrvDucted.Models.First(m => m.Kw == 7.1), profile.Variant);
                Check.True(type + " variant exists for 7.1 kW", pick.Sample != null && pick.Sample.Variant == profile.Variant && pick.Warnings.Count == 0);
            }

            bool threw = false;
            try
            {
                AssemblyLibrary.Create(new AssemblyFile { Assemblies = new List<AssemblySample>() }, "{}");
            }
            catch (FormatException)
            {
                threw = true;
            }

            Check.True("an empty assembly file is refused", threw);
            Check.True("FindProfiles finds the file above the start folder", AssemblyLibrary.FindProfiles(Path.GetDirectoryName(Fixture("x"))) != null);
            Check.True("FindProfiles answers null when there is none", AssemblyLibrary.FindProfiles(Path.Combine(Path.GetTempPath(), "no_such_folder_u4a")) == null);
        }

        // unit_assemblies_golden.txt: per sample of the former Python extractor's unit_assemblies.json, model | variant | parts | supply |
        // return | flex | unit handle | duct outlines | VCDs | part ids with handles and the ends of the flexible ducts. The C# extractor must find the same samples with the same variants.
        private static void AssemblyGolden()
        {
            AssemblyLibrary library = Library();
            // UNIT_GOLDEN_OUT=<path> rewrites the golden table from the extractor (review the diff before committing it)
            string outPath = Environment.GetEnvironmentVariable("UNIT_GOLDEN_OUT");
            if (!string.IsNullOrEmpty(outPath) && Check.Scope == "en-US")
                File.WriteAllLines(outPath, library.Assemblies.Assemblies.Select(GoldenLine).ToArray());
            string[] lines = File.ReadAllLines(Fixture("unit_assemblies_golden.txt")).Where(l => l.Length > 0).ToArray();
            Check.Equal("sample count", lines.Length, library.Assemblies.Assemblies.Count);
            Check.Equal("no extraction warnings", 0, library.Assemblies.Warnings.Count);
            for (int i = 0; i < lines.Length && i < library.Assemblies.Assemblies.Count; i++)
            {
                string[] f = lines[i].Split('|');
                AssemblySample s = library.Assemblies.Assemblies[i];
                string what = f[1] + " " + f[2];
                Check.Equal(what + " family", f[0], s.Family);
                Check.Equal(what + " model", f[1], s.Model);
                Check.Equal(what + " variant", f[2], s.Variant);
                Check.Equal(what + " parts", int.Parse(f[3]), s.Parts.Count);
                Check.Equal(what + " supply", int.Parse(f[4]), s.SupplyCount);
                Check.Equal(what + " return", int.Parse(f[5]), s.ReturnCount);
                Check.Equal(what + " flex", int.Parse(f[6]), s.Parts.Count(p => p.Kind == "flex"));
                Check.Equal(what + " unit handle", f[7], s.Unit.Handle);
                Check.Equal(what + " duct outlines", int.Parse(f[8]), s.Parts.Count(p => p.Kind == "duct"));
                Check.Equal(what + " VCDs", int.Parse(f[9]), s.Parts.Count(p => p.Kind == "vcd"));
                Check.Equal(what + " part ids, handles and flexible duct ends", f[10],
                    string.Join(",", s.Parts.Select(p => p.Id + "=" + p.Handle + (p.Kind == "flex" ? "(" + (p.Start ?? "-") + ">" + (p.End ?? "-") + ")" : ""))));
                // S0: the diffusers carried by a rigid duct, "<diffuser id>><duct id>" (empty: none)
                Check.Equal(what + " carried diffusers", f.Length > 11 ? f[11] : "", CarriedOf(s));
            }
        }

        private static string CarriedOf(AssemblySample s)
        {
            return string.Join(",", s.Parts.Where(p => p.On != null).Select(p => p.Id + ">" + p.On));
        }

        private static string GoldenLine(AssemblySample s)
        {
            return string.Join("|", new[]
            {
                s.Family, s.Model, s.Variant, s.Parts.Count.ToString(CultureInfo.InvariantCulture), s.SupplyCount.ToString(CultureInfo.InvariantCulture),
                s.ReturnCount.ToString(CultureInfo.InvariantCulture), s.Parts.Count(p => p.Kind == "flex").ToString(CultureInfo.InvariantCulture), s.Unit.Handle,
                s.Parts.Count(p => p.Kind == "duct").ToString(CultureInfo.InvariantCulture), s.Parts.Count(p => p.Kind == "vcd").ToString(CultureInfo.InvariantCulture),
                string.Join(",", s.Parts.Select(p => p.Id + "=" + p.Handle + (p.Kind == "flex" ? "(" + (p.Start ?? "-") + ">" + (p.End ?? "-") + ")" : ""))),
                CarriedOf(s)
            });
        }

        // ---- fitting the assembly into a shallow room (step U4b)

        private static AssemblyPart Insert(string id, string kind, string role, string trueName, double[] offset, double rotation, double[] footprint, double length = 0)
        {
            return new AssemblyPart
            {
                Id = id, Handle = "H" + id, Kind = kind, Role = role, Layer = "L", TrueName = trueName, Block = trueName,
                Offset = offset, Rotation = rotation, Scale = new[] { 1.0, 1.0 }, Footprint = footprint, LengthMm = length
            };
        }

        private static AssemblyPart Outline(string id, string role, double[][] points)
        {
            return new AssemblyPart
            {
                Id = id, Handle = "H" + id, Kind = "duct", Role = role, Layer = "L", Closed = true,
                Vertices = points.Select(p => new[] { p[0], p[1] }).ToList(),
                Footprint = new[] { points.Min(p => p[0]), points.Min(p => p[1]), points.Max(p => p[0]), points.Max(p => p[1]) }
            };
        }

        // unit [-400,-300,400,300]; supply: box 300..700, optional reducer 700..1000 (400 wide at the box, 200 at the far end),
        // a REC_ duct block of the given drawn length, optionally a flexible duct of 1000 mm with its diffuser behind the duct
        private static AssemblySample SyntheticSample(bool reducer, double recLength, bool flex)
        {
            List<AssemblyPart> parts = new List<AssemblyPart>
            {
                Insert("p1", "box", "supply", "Sa box-500x400x300", new[] { 0.0, 300.0 }, 0, new[] { -200.0, 300.0, 200.0, 700.0 })
            };
            double top = 700;
            if (reducer)
            {
                parts.Add(Outline("p2", "supply", new[] { new[] { 200.0, 700.0 }, new[] { -200.0, 700.0 }, new[] { -100.0, 1000.0 }, new[] { 100.0, 1000.0 } }));
                top = 1000;
            }

            parts.Add(Insert("p3", "diffuser", "supply", "REC_400x300", new[] { 0.0, top }, 90, new[] { -200.0, top, 200.0, top + recLength }, recLength));
            top += recLength;
            if (flex)
            {
                parts.Add(new AssemblyPart
                {
                    Id = "p4", Handle = "Hp4", Kind = "flex", Role = "supply", Layer = "L", Closed = false, End = "p5", Start = "p3",
                    Vertices = new List<double[]> { new[] { 0.0, top }, new[] { 20.0, top + 250 }, new[] { -20.0, top + 500 }, new[] { 0.0, top + 1000 } },
                    Footprint = new[] { -20.0, top, 20.0, top + 1000 }
                });
                parts.Add(Insert("p5", "diffuser", "supply", "Supply Air Diffuser", new[] { 0.0, top + 1000 }, 0, new[] { -400.0, top + 1000, 400.0, top + 1100 }));
            }

            return new AssemblySample
            {
                Family = "FCU-DUCT", Model = "FCU-X", Variant = "1", Kw = 9, SupplyCount = 1,
                Unit = new AssemblyUnit { Handle = "HU", Footprint = new[] { -400.0, -300.0, 400.0, 300.0 }, World = new[] { 0.0, 0.0 }, Scale = new[] { 1.0, 1.0 } },
                Parts = parts
            };
        }

        private static double[][] RoomUpTo(double top)
        {
            return new[] { new[] { -5000.0, -5000.0 }, new[] { 5000.0, -5000.0 }, new[] { 5000.0, top }, new[] { -5000.0, top } };
        }

        private static double MaxY(PlacedAssembly placed, string role)
        {
            return placed.Parts.Where(p => p.Source.Role == role).Max(p => p.Vertices != null ? p.Vertices.Max(v => v[1]) : p.Corners.Max(c => c[1]));
        }

        private static double Chord(PlacedAssembly placed, string id)
        {
            double[][] v = placed.Parts.First(p => p.Source.Id == id).Vertices;
            return Dist(v[0], v[v.Length - 1]);
        }

        private static bool HasNote(PlacedAssembly placed, string text)
        {
            return placed.Warnings.Any(w => w.Contains(text));
        }

        private static bool OutsideWarning(PlacedAssembly placed, double[][] room)
        {
            return AssemblyChecks.Run(placed, room).Any(w => w.Contains("ngoài phòng") || w.Contains("cắt biên"));
        }

        private static void AssemblyFitting()
        {
            // a room that holds the whole assembly changes nothing, and neither does no room
            AssemblySample plain = SyntheticSample(true, 400, false);
            PlacedAssembly loose = AssemblyFit.Place(plain, 0, 0, 0, false, 0, 3000, RoomUpTo(5000));
            Check.Equal("a deep room adds no note", 0, loose.Warnings.Count);
            Check.Near("a deep room keeps the duct length", 400, loose.Sample.Part("p3").LengthMm);
            Check.True("no room, no fit", AssemblyFit.Place(plain, 0, 0, 0, false, 0, 3000, null).Warnings.Count == 0);

            // stage 1: the rigid duct block is shortened first (a 100 mm excess: 400 -> 300 mm; the box and the reducer stay)
            double top = MaxY(loose, "supply");
            Check.Near("drawn top", 1400, top);
            double[][] room = RoomUpTo(top - 100);
            PlacedAssembly rigid = AssemblyFit.Place(plain, 0, 0, 0, false, 0, 3000, room);
            Check.Near("rigid: the duct block 100 mm shorter", 300, rigid.Sample.Part("p3").LengthMm);
            Check.Near("rigid: the cut is recorded for the writer", 100, rigid.Sample.Part("p3").CutMm);
            Check.True("rigid: the box is kept", rigid.Sample.Part("p1") != null);
            Check.Near("rigid: the assembly now ends in the room", top - 100, MaxY(rigid, "supply"), 1e-6);
            Check.True("rigid: noted", HasNote(rigid, "ống gió cứng"));
            Check.True("rigid: the library sample is not changed", plain.Part("p3").LengthMm == 400 && plain.Part("p3").Footprint[3] == 1400);
            Check.True("rigid: nothing left outside the room", !OutsideWarning(rigid, room));

            // stage 2: the rigid duct is at its minimum (200 mm) and the reducer is there: the box goes, the reducer joins the unit
            room = RoomUpTo(top - 300);
            PlacedAssembly reduced = AssemblyFit.Place(plain, 0, 0, 0, false, 0, 3000, room);
            Check.Near("reducer: the rigid duct is cut to the minimum", AssemblyFit.MinRigidMm, reduced.Sample.Part("p3").LengthMm);
            Check.True("reducer: the supply box is dropped", reduced.Sample.Part("p1") == null && reduced.Parts.All(p => p.Source.Id != "p1"));
            Check.Near("reducer: it now starts at the unit", 300, reduced.Sample.Part("p2").Footprint[1]);
            Check.Near("reducer: the assembly ends 200 + 400 mm shorter", top - 600, MaxY(reduced, "supply"), 1e-6);
            Check.True("reducer: noted", HasNote(reduced, "côn thu"));
            Check.True("reducer: nothing left outside the room", !OutsideWarning(reduced, room));

            // the box is not dropped while the rigid duct alone is enough
            Check.True("a 200 mm excess comes from the rigid duct, not the box", AssemblyFit.Place(plain, 0, 0, 0, false, 0, 3000, RoomUpTo(top - 200)).Sample.Part("p1") != null);

            // no reducer in the sample: the box stays, whatever the excess
            AssemblySample noReducer = SyntheticSample(false, 400, false);
            room = RoomUpTo(700);
            PlacedAssembly kept = AssemblyFit.Place(noReducer, 0, 0, 0, false, 0, 3000, room);
            Check.True("no reducer: the box stays", kept.Sample.Part("p1") != null);
            Check.True("no reducer: too deep warns", HasNote(kept, "không vừa phòng"));
            Check.True("no reducer: the parts left outside are reported by the checks", OutsideWarning(kept, room));

            // stage 3: the flexible duct only after the rigid duct is at its minimum
            AssemblySample withFlex = SyntheticSample(false, 500, true);
            double deepTop = MaxY(AssemblyFit.Place(withFlex, 0, 0, 0, false, 1000, 3000, RoomUpTo(9000)), "supply");
            PlacedAssembly rigidOnly = AssemblyFit.Place(withFlex, 0, 0, 0, false, 1000, 3000, RoomUpTo(deepTop - 250));
            Check.Near("flex last: the rigid duct took 250 mm", 250, rigidOnly.Sample.Part("p3").LengthMm);
            Check.Near("flex last: the flexible duct kept its 1000 mm", 1000, Chord(rigidOnly, "p4"), 1e-6);
            room = RoomUpTo(deepTop - 400);
            PlacedAssembly flexLast = AssemblyFit.Place(withFlex, 0, 0, 0, false, 1000, 3000, room);
            Check.Near("flex last: the rigid duct is at its minimum first", 200, flexLast.Sample.Part("p3").LengthMm);
            // 0.05 mm: the shortening is found by bisection on the row position (ChordShortenedBy), accurate to ~0.01 mm
            Check.Near("flex last: the flexible duct 100 mm shorter", 900, Chord(flexLast, "p4"), 0.05);
            Check.True("flex last: noted", HasNote(flexLast, "ống mềm phía cấp"));
            Check.Near("flex last: the diffuser moved with it", deepTop - 400, MaxY(flexLast, "supply"), 6);
            Check.True("flex last: nothing left outside the room", !OutsideWarning(flexLast, room));

            // the flexible duct never goes below 300 mm
            room = RoomUpTo(1000);
            PlacedAssembly shortest = AssemblyFit.Place(withFlex, 0, 0, 0, false, 1000, 3000, room);
            Check.Near("too deep: the flexible duct stops at the minimum", AssemblyLibrary.MinFlexMm, Chord(shortest, "p4"), 1e-6);
            Check.True("too deep: warns", HasNote(shortest, "không vừa phòng"));
            Check.True("too deep: the diffuser is reported outside", OutsideWarning(shortest, room));
            // and never above the profile length: a flexible duct of 600 mm asked for stays at or below 600 when shortened
            Check.True("never longer than asked", Chord(AssemblyFit.Place(withFlex, 0, 0, 0, false, 600, 3000, RoomUpTo(deepTop - 300)), "p4") <= 600 + 1e-6);

            // a real sample (variant 1 of FCU-7.1: boxes, flexible ducts, grilles): the flexible duct is the only thing to shorten
            AssemblySample real = Sample(Library(), "FCU-7.1 kW", "1");
            double realTop = MaxY(AssemblyFit.Place(real, 0, 0, 0, false, 1500, 3000, RoomUpTo(20000)), "supply");
            PlacedAssembly fitted = AssemblyFit.Place(real, 0, 0, 0, false, 1500, 3000, RoomUpTo(realTop - 400));
            Check.Near("real sample: the supply side ends in the room", realTop - 400, MaxY(fitted, "supply"), 6);
            Check.True("real sample: the supply flexible duct is about 400 mm shorter", Chord(fitted, "p6") < 1150 && Chord(fitted, "p6") > 1000);
            Check.Near("real sample: the return flexible duct is untouched", 1500, Chord(fitted, "p5"), 1.0);

            // a real sample with a reducer (FCU-9.0 variant 2c, the former variant 1: Sa box p2, two tapered outlines p10 / p11, the REC_
            // duct block p8 whose length the fixture does not know, then two branch outlines, VCDs, flexible ducts and the two diffusers)
            AssemblySample withReducer = Sample(Library(), "FCU-9.0 kW", "2c");
            Check.True("template: the reducer outlines are ducts between the box and the REC_ duct",
                withReducer.Parts.Count(p => p.Kind == "duct" && p.Role == "supply" && !p.IsInsert && p.Footprint[1] >= withReducer.Part("p2").Footprint[3] - 1
                    && p.Footprint[3] <= withReducer.Part("p8").Footprint[1] + 1) == 2
                && withReducer.Part("p8").TrueName == "REC_400x300" && withReducer.Part("p8").Kind == "duct");
            Check.Equal("template: the REC_ duct leads on to two supply diffusers", 2, withReducer.SupplyCount);
            double reducerTop = MaxY(AssemblyFit.Place(withReducer, 0, 0, 0, false, 1500, 3000, RoomUpTo(20000)), "supply");
            PlacedAssembly joined = AssemblyFit.Place(withReducer, 0, 0, 0, false, 1500, 3000, RoomUpTo(reducerTop - 300));
            Check.True("template reducer: the supply box is dropped", joined.Sample.Part("p2") == null && joined.Sample.Part("p8") != null);
            Check.Near("template reducer: the reducer outline now starts at the unit body", withReducer.Unit.Footprint[3], joined.Sample.Part("p11").Footprint[1], 1);

            // rotated and away from the origin: the unit faces east and the room ends 200 mm before the drawn end
            double[][] eastRoom = { new[] { -4000.0, -4000.0 }, new[] { 2200.0, -4000.0 }, new[] { 2200.0, 6000.0 }, new[] { -4000.0, 6000.0 } };
            PlacedAssembly east = AssemblyFit.Place(plain, 1000, 2000, -Math.PI / 2, false, 0, 3000, eastRoom);
            Check.Near("rotated: the supply side ends at the east wall", 2200, east.Parts.Where(p => p.Source.Role == "supply").Max(p => p.Corners.Max(c => c[0])), 1e-6);
            Check.Near("rotated: the duct block is 200 mm shorter", 200, east.Sample.Part("p3").LengthMm);
        }

        // ---- HVACPLACEODU local mode (step U4c)

        private static void LocalOutdoorCase()
        {
            UnitFamily family;
            UnitModel cas = LocalOutdoorLayout.Identify("IU-CAS 5.0 kW", 0, out family);
            Check.True("IU-CAS 5.0 kW is a local cassette", cas != null && family.Name == "IU-CAS" && Math.Abs(cas.Kw - 5.0) < 1e-9);
            UnitModel duct = LocalOutdoorLayout.Identify("iu-7.1 kw", 0, out family);
            Check.True("IU-7.1 kW is a local ducted unit (any case)", duct != null && family.Name == "IU-DUCT");
            UnitModel idu = LocalOutdoorLayout.Identify("IDU-120000 BTUH", 0, out family);
            Check.True("IDU-120000 BTUH is a packaged unit", idu != null && family.Name == "IDU" && idu.Btuh == 120000);
            UnitModel wall = LocalOutdoorLayout.Identify(UnitCatalog.LocalWallBlock, 5.0, out family);
            Check.True("the shared wall block is told by the kW of its tag", wall != null && family.Name == "IU-WALL" && Math.Abs(wall.Kw - 5.0) < 1e-9);
            Check.True("the shared wall block without a kW is not identified", LocalOutdoorLayout.Identify(UnitCatalog.LocalWallBlock, 0, out family) == null);
            Check.True("a VRV block is not local", LocalOutdoorLayout.Identify("FCU-CAS-7.1 kW", 0, out family) == null && family == null);
            Check.True("no name, no unit", LocalOutdoorLayout.Identify(null, 0, out family) == null);

            // along a straight line: the first unit starts at the start of the line, the next one a clearance after it
            List<double[]> line = new List<double[]> { new[] { 1000.0, 5000.0 }, new[] { 11000.0, 5000.0 } };
            List<OutdoorSpot> spots = LocalOutdoorLayout.AlongPath(line, new[] { 930.0, 930.0, 1240.0 }, LocalOutdoorLayout.DefaultClearance);
            Check.Equal("three spots", 3, spots.Count);
            Check.Near("first centre", 1000 + 465, spots[0].X, 1e-6);
            Check.Near("second centre: width + clearance", 1000 + 465 + 930 + 300, spots[1].X, 1e-6);
            Check.Near("third centre: its own width", 1000 + 930 + 300 + 930 + 300 + 620, spots[2].X, 1e-6);
            Check.True("on the line, along it", spots.All(s => Math.Abs(s.Y - 5000) < 1e-9 && Math.Abs(s.Angle) < 1e-9 && !s.Beyond));

            // a line that is too short continues along its last segment; a polyline turns with its segments
            List<OutdoorSpot> beyond = LocalOutdoorLayout.AlongPath(new List<double[]> { new[] { 0.0, 0.0 }, new[] { 0.0, 1500.0 } }, new[] { 900.0, 900.0 }, 300);
            Check.True("the first unit fits, the second lies beyond", !beyond[0].Beyond && beyond[1].Beyond);
            Check.Near("it goes on along the line", 1650, beyond[1].Y, 1e-6);
            Check.Near("vertical line: angle 90 degrees", Math.PI / 2, beyond[0].Angle, 1e-9);
            List<OutdoorSpot> bend = LocalOutdoorLayout.AlongPath(new List<double[]> { new[] { 0.0, 0.0 }, new[] { 1000.0, 0.0 }, new[] { 1000.0, 3000.0 } }, new[] { 900.0, 900.0, 900.0 }, 300);
            Check.Near("on the first segment: angle 0", 0, bend[0].Angle, 1e-9);
            Check.Near("past the bend: angle 90 degrees", Math.PI / 2, bend[2].Angle, 1e-9);
            Check.True("a path without length gives no spot", LocalOutdoorLayout.AlongPath(new List<double[]> { new[] { 1.0, 1.0 }, new[] { 1.0, 1.0 } }, new[] { 900.0 }, 300).Count == 0);
        }

        private static void AssemblyPick()
        {
            AssemblyLibrary library = Library();
            // below 9 kW every ducted FCU has a variant 1; from 9 kW on the samples have 2 supply diffusers (9.0-16: 2, 2b, 2c) or 4
            // (22.4, 28): variant 1 takes the nearest plain variant of the same model, with a warning
            Dictionary<string, string> nearestOfOne = new Dictionary<string, string>
            {
                { "FCU-9.0 kW", "2" }, { "FCU-11.2 kW", "2" }, { "FCU-14.0 kW", "2" }, { "FCU-16 kW", "2" }, { "FCU-22.4 kW", "4" }, { "FCU-28.0 kW", "4" }
            };
            foreach (UnitModel model in UnitCatalog.VrvDucted.Models)
            {
                AssemblyPick pick = library.Pick(UnitCatalog.VrvDucted, model, "1");
                string expected;
                if (!nearestOfOne.TryGetValue(model.BlockName, out expected))
                    Check.True(model.BlockName + " has the exact variant 1", pick.Sample != null && pick.Sample.Model == model.BlockName
                        && pick.Sample.Variant == "1" && pick.Warnings.Count == 0);
                else
                    Check.True(model.BlockName + " variant 1 takes its own variant " + expected + " with a warning", pick.Sample != null
                        && pick.Sample.Model == model.BlockName && pick.Sample.Variant == expected && pick.Warnings.Count == 1
                        && pick.Warnings[0].StartsWith("Không có cụm", StringComparison.Ordinal));
            }

            // packaged IDU: one sample per model, named by its supply diffusers (100000: 4, 120000 / 160000: 6, 180000 / 200000: 8)
            Dictionary<int, string> iduVariant = new Dictionary<int, string> { { 100000, "4" }, { 120000, "6" }, { 160000, "6" }, { 180000, "8" }, { 200000, "8" } };
            foreach (UnitModel model in UnitCatalog.Packaged.Models)
            {
                AssemblyPick pick = library.Pick(UnitCatalog.Packaged, model, "1");
                Check.True(model.BlockName + " has its own assembly", pick.Sample != null && pick.Sample.Model == model.BlockName
                    && iduVariant.ContainsKey(model.Btuh) && pick.Sample.Variant == iduVariant[model.Btuh] && pick.Warnings.Count == 1);
                AssemblyPick exact = library.Pick(UnitCatalog.Packaged, model, pick.Sample == null ? "" : pick.Sample.Variant);
                Check.True(model.BlockName + " its variant has no warning", exact.Sample != null && exact.Warnings.Count == 0);
            }

            AssemblyPick two = library.Pick(UnitCatalog.VrvDucted, Named(UnitCatalog.VrvDucted, "FCU-2.2 kW"), "2");
            Check.Equal("2.2 kW has no variant 2: variant 1", "1", two.Sample.Variant);
            Check.True("and warns in Vietnamese", two.Warnings.Count == 1 && two.Warnings[0].StartsWith("Không có cụm", StringComparison.Ordinal));
            AssemblyPick outside = library.Pick(UnitCatalog.VrvDucted, Named(UnitCatalog.VrvDucted, "FCU-9.0 kW"), "2b");
            Check.True("9.0 kW 2b exists, with the outside-air line", outside.Sample.Variant == "2b" && outside.Sample.HasOutsideAir && outside.Warnings.Count == 0);
            AssemblyPick plain = library.Pick(UnitCatalog.VrvDucted, Named(UnitCatalog.VrvDucted, "FCU-7.1 kW"), null);
            Check.True("no variant means 1", plain.Sample.Variant == "1" && plain.Warnings.Count == 0);
            AssemblyPick plain9 = library.Pick(UnitCatalog.VrvDucted, Named(UnitCatalog.VrvDucted, "FCU-9.0 kW"), null);
            Check.True("no variant means 1: 9.0 kW takes 2", plain9.Sample.Variant == "2" && plain9.Warnings.Count == 1);

            // IU-<kW>: boxes only in the template, so a variant with diffusers comes from the FCU assembly of the nearest width
            AssemblyPick iuBoxes = library.Pick(UnitCatalog.LocalDucted, Named(UnitCatalog.LocalDucted, "IU-5.0 kW"), "0");
            Check.True("IU-5.0 own boxes sample", iuBoxes.Sample.Model == "IU-5.0 kW" && iuBoxes.Warnings.Count == 0);
            AssemblyPick iu = library.Pick(UnitCatalog.LocalDucted, Named(UnitCatalog.LocalDucted, "IU-5.0 kW"), "1");
            Check.True("IU-5.0 variant 1 uses an FCU-DUCT sample of width 1106", iu.Sample.Family == "FCU-DUCT" && iu.Sample.Variant == "1"
                && Math.Abs(iu.Sample.UnitWidth - 1106) < 2);
            Check.Equal("nearest kW among the same width", "FCU-5.6 kW", iu.Sample.Model);
            Check.True("assumption C warns", iu.Warnings.Count == 1 && iu.Warnings[0].Contains("1106"));
            AssemblyPick iu14 = library.Pick(UnitCatalog.LocalDucted, Named(UnitCatalog.LocalDucted, "IU-14.0 kW"), "2");
            Check.True("IU-14.0 variant 2 uses width 1506", iu14.Sample.Family == "FCU-DUCT" && Math.Abs(iu14.Sample.UnitWidth - 1506) < 2 && iu14.Sample.Variant == "2");
            Check.Equal("14.0 kW", "FCU-14.0 kW", iu14.Sample.Model);

            AssemblyPick none = library.Pick(UnitCatalog.Cassette, UnitCatalog.Cassette.Models[0], "1");
            Check.True("a family without samples gives no sample and a warning", none.Sample == null && none.Warnings.Count == 1);
            Check.True("no model", library.Pick(null, null, "1").Sample == null);

            // S4a: the variants the library holds for a family and model (the Var. drop-down, the set_variant check)
            List<string> v9 = library.VariantsFor(UnitCatalog.VrvDucted, Named(UnitCatalog.VrvDucted, "FCU-9.0 kW"));
            Check.True("FCU-9.0 kW: 2, 2b, 2c", v9.Contains("2") && v9.Contains("2b") && v9.Contains("2c") && !v9.Contains("1"));
            Check.True("sorted by number, then letter", v9.IndexOf("2") < v9.IndexOf("2b") && v9.IndexOf("2b") < v9.IndexOf("2c"));
            Check.True("FCU-7.1 kW has variant 1", library.VariantsFor(UnitCatalog.VrvDucted, Named(UnitCatalog.VrvDucted, "FCU-7.1 kW")).Contains("1"));
            List<string> iuV = library.VariantsFor(UnitCatalog.LocalDucted, Named(UnitCatalog.LocalDucted, "IU-5.0 kW"));
            Check.True("IU-5.0 kW: its boxes variant and the FCU ones", iuV.Contains("0") && iuV.Contains("1"));
            Check.Equal("a family without samples has none", 0, library.VariantsFor(UnitCatalog.Cassette, UnitCatalog.Cassette.Models[0]).Count);
            Check.Equal("no family", 0, library.VariantsFor(null, null).Count);
            foreach (string variant in v9)
                Check.True("every listed variant of FCU-9.0 kW is served exactly",
                    library.Pick(UnitCatalog.VrvDucted, Named(UnitCatalog.VrvDucted, "FCU-9.0 kW"), variant).Warnings.Count == 0);
        }

        private static void AssemblyPlace()
        {
            AssemblyLibrary library = Library();
            AssemblySample s = Sample(library, "FCU-2.2 kW", "1");
            AssemblyPart sa = s.Parts.First(p => p.Block != null && p.Block.StartsWith("Sa box", StringComparison.Ordinal));
            AssemblyPart diffuser = OfKind(s, "diffuser", "supply");
            PlacedAssembly flat = AssemblyPlacer.Place(s, 10000, 5000, 0, false, 0);
            PlacedPart saFlat = flat.Parts.First(p => p.Source == sa);
            Check.Near("sa box x", 10000 + sa.Offset[0], saFlat.X, 1e-6);
            Check.Near("sa box y", 5000 + sa.Offset[1], saFlat.Y, 1e-6);
            Check.Near("sa box rotation", sa.Rotation * Math.PI / 180.0, saFlat.Rotation, 1e-9);
            Check.Equal("parts", s.Parts.Count, flat.Parts.Count);
            Check.Equal("no warnings", 0, flat.Warnings.Count);

            PlacedAssembly turned = AssemblyPlacer.Place(s, 10000, 5000, Math.PI / 2, false, 0);
            PlacedPart saTurned = turned.Parts.First(p => p.Source == sa);
            Check.Near("turned sa x", 10000 - sa.Offset[1], saTurned.X, 1e-6);
            Check.Near("turned sa y", 5000 + sa.Offset[0], saTurned.Y, 1e-6);
            Check.Near("turned rotation", (sa.Rotation + 90) * Math.PI / 180.0, saTurned.Rotation, 1e-9);

            PlacedAssembly mirrored = AssemblyPlacer.Place(s, 10000, 5000, 0, true, 0);
            PlacedPart dm = mirrored.Parts.First(p => p.Source == diffuser);
            Check.Near("mirrored diffuser x", 10000 - diffuser.Offset[0], dm.X, 1e-6);
            Check.Near("mirrored diffuser y", 5000 + diffuser.Offset[1], dm.Y, 1e-6);
            Check.Near("mirrored scale x", -diffuser.Scale[0], dm.ScaleX, 1e-9);
            Check.Near("mirrored rotation", -diffuser.Rotation * Math.PI / 180.0, dm.Rotation, 1e-9);
            // the distance of a part from the unit insert does not change under rotation
            PlacedPart d0 = flat.Parts.First(p => p.Source == diffuser);
            PlacedPart d1 = turned.Parts.First(p => p.Source == diffuser);
            Check.Near("distance to the unit insert is kept by the rotation", Dist(new[] { d0.X, d0.Y }, new[] { 10000.0, 5000.0 }), Dist(new[] { d1.X, d1.Y }, new[] { 10000.0, 5000.0 }), 1e-6);
            AssemblyPart flex = s.Parts.First(p => p.Kind == "flex" && p.Role == "supply");
            PlacedPart fm = mirrored.Parts.First(p => p.Source == flex);
            Check.Near("mirrored flex vertex x", 10000 - flex.Vertices[0][0], fm.Vertices[0][0], 1e-6);
            Check.Equal("vertices kept", flex.Vertices.Count, fm.Vertices.Length);
        }

        // Regression (user report 05/12, units placed with flexible ducts, diffusers and ducts shifted sideways): many samples draw their
        // flexible ducts splayed; a flex length (the profile's flex_mm) moved the diffuser along that diagonal chord. Now it moves along
        // the flow axis only and every other part stays where the sample has it, at any rotation and mirrored.
        private static void AssemblyFlexNoSideways()
        {
            AssemblyLibrary library = Library();
            int checkedFlexes = 0;
            foreach (AssemblySample s in library.Assemblies.Assemblies)
            {
                foreach (double rot in new[] { 0.0, Math.PI / 2, Math.PI, -0.6 })
                {
                    foreach (bool mirror in new[] { false, true })
                    {
                        PlacedAssembly keep = AssemblyPlacer.Place(s, 100, 200, rot, mirror, 0);
                        PlacedAssembly flexed = AssemblyPlacer.Place(s, 100, 200, rot, mirror, 1500);
                        foreach (AssemblyPart part in s.Parts.Where(p => p.IsInsert))
                        {
                            PlacedPart a = keep.Parts.First(p => p.Source == part), b = flexed.Parts.First(p => p.Source == part);
                            double dx = b.X - a.X, dy = b.Y - a.Y;
                            AssemblyPart flex = s.Parts.FirstOrDefault(f => f.Kind == "flex" && f.End == part.Id);
                            if (flex == null)
                            {
                                Check.True(s.Model + " " + s.Variant + " " + part.Id + " stays at the sample's place", Math.Abs(dx) < 1e-6 && Math.Abs(dy) < 1e-6);
                                continue;
                            }

                            // a diffuser moves along the flow axis of its side (world: (-sin, cos) for supply), nothing across it
                            double across = dx * Math.Cos(rot) + dy * Math.Sin(rot);
                            Check.True(s.Model + " " + s.Variant + " " + part.Id + " does not move across the flow, rot " + rot + (mirror ? " mirrored" : ""),
                                Math.Abs(across) < 1e-6);
                            checkedFlexes++;
                        }
                    }
                }
            }

            Check.True("samples with flexible ducts were checked", checkedFlexes > 100);
        }

        // User requirement 05/12: with a flex length every supply diffuser stands at the same distance from the unit, every return diffuser
        // too (same local Y, measured along the flow axis); flex lengths differ for splayed samples; the longest equals the target unless
        // the minimum flex length pushes the row out.
        private static void AssemblyFlexOneRow()
        {
            AssemblyLibrary library = Library();
            int rows = 0, pushedRows = 0;
            foreach (AssemblySample s in library.Assemblies.Assemblies)
            {
                foreach (double rot in new[] { 0.0, Math.PI / 2, Math.PI, -0.6 })
                {
                    foreach (bool mirror in new[] { false, true })
                    {
                        foreach (double target in new[] { 400.0, 1000.0, 2000.0 })
                        {
                            PlacedAssembly placed = AssemblyPlacer.Place(s, 100, 200, rot, mirror, target);
                            PlacedAssembly keep = AssemblyPlacer.Place(s, 100, 200, rot, mirror, 0);
                            foreach (string role in new[] { "supply", "return" })
                            {
                                double ay = role == "supply" ? 1 : -1;
                                List<AssemblyPart> flexes = s.Parts.Where(p => p.Kind == "flex" && p.Role == role && p.Vertices.Count >= 2
                                    && s.Part(p.End) != null && s.Part(p.End).Kind == "diffuser").ToList();
                                if (flexes.Count == 0)
                                    continue;
                                string tag = s.Model + " " + s.Variant + " " + role + " rot " + rot + (mirror ? " mirrored" : "") + " " + target;
                                List<double> axial = new List<double>(), chords = new List<double>();
                                // rows: diffusers of the sample within AssemblyPlacer.RowGapMm along the axis (a sample with diffusers spread along a long duct keeps its rows)
                                double firstOff = flexes.Min(f => ay * s.Part(f.End).Offset[1]);
                                flexes = flexes.Where(f => ay * s.Part(f.End).Offset[1] - firstOff <= 1000).ToList();
                                bool multiRow = s.Parts.Count(p => p.Kind == "flex" && p.Role == role) > flexes.Count;
                                foreach (AssemblyPart flex in flexes)
                                {
                                    AssemblyPart end = s.Part(flex.End);
                                    PlacedPart d = placed.Parts.First(p => p.Source == end), k = keep.Parts.First(p => p.Source == end);
                                    double dx = d.X - k.X, dy = d.Y - k.Y;
                                    Check.True(tag + " no sideways move", Math.Abs(dx * Math.Cos(rot) + dy * Math.Sin(rot)) < 1e-6);
                                    double lx = d.X - 100, ly = d.Y - 200;
                                    axial.Add(ay * (-lx * Math.Sin(rot) + ly * Math.Cos(rot)));
                                    PlacedPart f = placed.Parts.First(p => p.Source == flex);
                                    double[] a = f.Vertices[0], b = f.Vertices[f.Vertices.Length - 1];
                                    chords.Add(Dist(a, b));
                                }

                                Check.True(tag + " one row", axial.Max() - axial.Min() < 1.0);
                                if (multiRow)
                                {
                                    Check.True(tag + " nearest row is one row", axial.Max() - axial.Min() < 1.0);
                                    rows++;
                                    continue;
                                }

                                bool pushed = placed.Warnings.Any(w => w.Contains("phía " + (role == "supply" ? "cấp" : "hồi") + " dài hơn") && w.Contains("cách đều máy"));
                                double max = chords.Max();
                                if (!pushed)
                                {
                                    // a flex drawn with more sideways run than the target cannot reach the target: only the one-row check applies to such samples
                                    double lateral = flexes.Max(fl => Math.Abs(fl.Vertices[fl.Vertices.Count - 1][0] - fl.Vertices[0][0]));
                                    if (lateral < target - 1)
                                        Check.Near(tag + " longest flex is the target", Math.Max(target, AssemblyLibrary.MinFlexMm), max, 1.0);
                                    Check.True(tag + " no flex under the minimum", chords.Min() >= AssemblyLibrary.MinFlexMm - 1.0);
                                }
                                else
                                {
                                    pushedRows++;
                                    Check.Near(tag + " shortest flex is the minimum", AssemblyLibrary.MinFlexMm, chords.Min(), 1.0);
                                    Check.True(tag + " pushed flexes exceed the target", max > target);
                                }

                                rows++;
                            }
                        }
                    }
                }
            }

            Check.True("rows were checked", rows > 300);
            Console.WriteLine("  (rows checked " + rows + ", pushed by the minimum " + pushedRows + ")");
        }

        private static void AssemblyFlex()
        {
            AssemblyLibrary library = Library();
            AssemblySample s = Sample(library, "FCU-2.2 kW", "1");
            AssemblyPart flexPart = s.Parts.First(p => p.Kind == "flex" && p.Role == "supply");
            AssemblyPart diffuser = s.Part(flexPart.End);
            Check.True("the supply flex ends at the supply diffuser", diffuser != null && diffuser.Kind == "diffuser" && diffuser.Role == "supply");
            double drawn = Dist(flexPart.Vertices[0], flexPart.Vertices[flexPart.Vertices.Count - 1]);
            PlacedAssembly keep = AssemblyPlacer.Place(s, 0, 0, 0, false, 0);
            PlacedPart f0 = keep.Parts.First(p => p.Source == flexPart);
            Check.Near("0 keeps the drawn length", drawn, Dist(f0.Vertices[0], f0.Vertices[f0.Vertices.Length - 1]), 1e-6);
            PlacedPart kd = keep.Parts.First(p => p.Source == diffuser);

            foreach (double wanted in new[] { 1000.0, 2400.0, 3000.0 })
            {
                PlacedAssembly placed = AssemblyPlacer.Place(s, 0, 0, 0.7, false, wanted);
                PlacedPart f = placed.Parts.First(p => p.Source == flexPart);
                Check.Near("flex " + wanted + " ends " + wanted + " apart", wanted, Dist(f.Vertices[0], f.Vertices[f.Vertices.Length - 1]), 1e-6);
                // step P2: drawn again by FlexDuctCore (the template's zigzag, 5 n + 7 vertices with their bulges), no longer the sample stretched
                Check.True("drawn again as the zigzag symbol " + wanted, f.Bulges != null && f.Bulges.Length == f.Vertices.Length
                    && (f.Vertices.Length - 7) % 5 == 0 && FlexDuctCore.EndsOf(f.Vertices) != null);
                Check.Equal("no clamp warning " + wanted, 0, placed.Warnings.Count);

                // at rotation 0 the first vertex stays and the diffuser moves by the length change along the chord
                PlacedAssembly flat = AssemblyPlacer.Place(s, 0, 0, 0, false, wanted);
                PlacedPart ff = flat.Parts.First(p => p.Source == flexPart);
                PlacedPart fd = flat.Parts.First(p => p.Source == diffuser);
                Check.Near("first vertex does not move " + wanted, 0, Dist(ff.Vertices[0], f0.Vertices[0]), 1e-6);
                // regression (user report 05/12): the diffuser moves along the flow axis only, never sideways along a splayed chord
                Check.Near("diffuser does not move sideways " + wanted, 0, fd.X - kd.X, 1e-6);
                Check.True("diffuser moved toward the room " + wanted, wanted > drawn ? fd.Y > kd.Y : fd.Y < kd.Y);
                double[] last = ff.Vertices[ff.Vertices.Length - 1];
                double[] lastDrawn = f0.Vertices[f0.Vertices.Length - 1];
                Check.Near("flex end keeps its place on the diffuser " + wanted,
                    Dist(new[] { lastDrawn[0] - kd.X, lastDrawn[1] - kd.Y }, new[] { 0.0, 0.0 }),
                    Dist(new[] { last[0] - fd.X, last[1] - fd.Y }, new[] { 0.0, 0.0 }), 1e-6);
            }

            PlacedAssembly clamped = AssemblyPlacer.Place(s, 0, 0, 0, false, 5000);
            PlacedPart fc = clamped.Parts.First(p => p.Source == flexPart);
            Check.Near("5000 is clamped to 3000", 3000, Dist(fc.Vertices[0], fc.Vertices[fc.Vertices.Length - 1]), 1e-6);
            Check.True("and warns", clamped.Warnings.Count == 1 && clamped.Warnings[0].Contains("vượt"));
            PlacedAssembly shortened = AssemblyPlacer.Place(s, 0, 0, 0, false, 50);
            PlacedPart fs = shortened.Parts.First(p => p.Source == flexPart);
            Check.Near("50 is clamped to the minimum", AssemblyLibrary.MinFlexMm, Dist(fs.Vertices[0], fs.Vertices[fs.Vertices.Length - 1]), 1e-6);
            Check.True("and warns too", shortened.Warnings.Count == 1);

            // boxes-only sample: nothing to stretch
            AssemblySample boxes = Sample(library, "FCU-2.8 kW", "0");
            PlacedAssembly b = AssemblyPlacer.Place(boxes, 0, 0, 0, false, 2000);
            Check.Equal("boxes only: parts kept", boxes.Parts.Count, b.Parts.Count);
        }

        // Plan P1 of docs/AI_EDIT_FLEX_PLAN.md: the model per room as the kW of its family, pinned with or without a number of units.
        private static void ChoosePinnedCase()
        {
            UnitSettings s = new UnitSettings();
            UnitModel cas71 = UnitCatalog.ModelOfKw(UnitCatalog.Cassette, 7.1);
            Check.Equal("7.1 kW cassette by kW", "FCU-CAS-7.1 kW", cas71.BlockName);
            Check.Equal("7.12 kW is still 7.1 (0.06 kW)", "FCU-CAS-7.1 kW", UnitCatalog.ModelOfKw(UnitCatalog.Cassette, 7.12).BlockName);
            Check.True("7.5 kW is none", UnitCatalog.ModelOfKw(UnitCatalog.Cassette, 7.5) == null);
            UnitChoice c = UnitSelector.ChoosePinned(10.0, UnitCatalog.Cassette, s, cas71, 0);
            Check.Equal("10 kW over 7.1: two units", 2, c.Units);
            Check.Equal("the pinned model", "FCU-CAS-7.1 kW", c.Model.BlockName);
            Check.False("covered", c.Undersized);
            c = UnitSelector.ChoosePinned(10.0, UnitCatalog.Cassette, s, cas71, 1);
            Check.Equal("one pinned unit", 1, c.Units);
            Check.True("smaller than the load: undersized but chosen", c.Undersized);
            c = UnitSelector.ChoosePinned(10.0, UnitCatalog.Cassette, s, null, 3);
            Check.Equal("only the number: three units", 3, c.Units);
            Check.Equal("chosen for 3.33 kW each: 3.6", "FCU-CAS-3.6 kW", c.Model.BlockName);
            c = UnitSelector.ChoosePinned(10.0, UnitCatalog.Cassette, s, null, 0);
            UnitChoice plain = UnitSelector.Choose(10.0, UnitCatalog.Cassette, s, 0);
            Check.True("nothing pinned = Choose", c.Units == plain.Units && ReferenceEquals(c.Model, plain.Model));
            Check.True("no load: no choice", UnitSelector.ChoosePinned(0, UnitCatalog.Cassette, s, cas71, 1) == null);
            UnitModel wall50 = UnitCatalog.ModelOfKw(UnitCatalog.LocalWall, 5.0);
            Check.Equal("local wall pin key", 1050, UnitCatalog.PinKeyOf(wall50));
            Check.True("pin key back", ReferenceEquals(wall50, UnitCatalog.ModelOfPin(UnitCatalog.LocalWall, 1050)));
            Check.True("pin 0 is none", UnitCatalog.ModelOfPin(UnitCatalog.LocalWall, 0) == null);
            Check.Equal("kW list", "2.5, 3.5, 5.0, 6.0, 7.1 kW", UnitCatalog.KwListText(UnitCatalog.LocalWall));
        }

        private static void AssemblyChecksCase()
        {
            AssemblyLibrary library = Library();
            double[][] big = Rect(-30000, -30000, 30000, 30000);
            // every drawn sample, placed in a big room at the drawn length, passes (IDU-180000 / 200000 reach about 21 m)
            foreach (AssemblySample sample in library.Assemblies.Assemblies)
            {
                List<string> warnings = AssemblyChecks.Run(AssemblyPlacer.Place(sample, 0, 0, 0, false, 0), big);
                Check.True(sample.Model + " " + sample.Variant + " as drawn has no warnings: " + string.Join(" | ", warnings), warnings.Count == 0);
            }

            AssemblySample s = Sample(library, "FCU-2.2 kW", "1");
            PlacedAssembly tight = AssemblyPlacer.Place(s, 0, 0, 0, false, 1500);
            Check.Equal("a big room: no warning", 0, AssemblyChecks.Run(tight, big).Count);
            // a room that holds the unit but not the diffusers
            List<string> outside = AssemblyChecks.Run(tight, Rect(-1500, -1000, 1500, 1000));
            Check.True("diffusers outside a small room", outside.Count(w => w.StartsWith("Cửa gió", StringComparison.Ordinal)) == 2);

            // a wall edge that cuts through the supply box only (a spike of the room boundary)
            PlacedPart supplyBox = tight.Parts.First(p => p.Source.Kind == "box" && p.Source.Role == "supply");
            double mx = (supplyBox.Corners[0][0] + supplyBox.Corners[2][0]) / 2, my = (supplyBox.Corners[0][1] + supplyBox.Corners[2][1]) / 2;
            double[][] withSpike =
            {
                new[] { -8000.0, -8000 }, new[] { 8000.0, -8000 }, new[] { 8000.0, 8000 }, new[] { mx + 60, 8000.0 },
                new[] { mx + 60, my }, new[] { mx - 60, my }, new[] { mx - 60, 8000.0 }, new[] { -8000.0, 8000 }
            };
            List<string> spike = AssemblyChecks.Run(tight, withSpike);
            Check.True("a wall edge through the supply box is reported: " + string.Join(" | ", spike),
                spike.Any(w => w.StartsWith("Chi tiết", StringComparison.Ordinal) && w.Contains("cắt biên")));

            // a flexible duct longer than 3 m: placed with a higher limit, checked against 3000
            PlacedAssembly longer = AssemblyPlacer.Place(s, 0, 0, 0, false, 4000, 6000);
            List<string> flexWarnings = AssemblyChecks.Run(longer, big);
            Check.Equal("both flexible ducts of 2.2 kW exceed 3 m", 2, flexWarnings.Count(w => w.StartsWith("Ống mềm", StringComparison.Ordinal)));

            // overlaps: a very short flexible duct brings the diffusers back onto the boxes and the unit body (a new overlap)
            PlacedAssembly squeezed = AssemblyPlacer.Place(s, 0, 0, 0, false, 300);
            List<string> overlap = AssemblyChecks.Run(squeezed, big);
            Check.True("short flex: a diffuser on the unit body or a box is reported: " + string.Join(" | ", overlap),
                overlap.Any(w => w.Contains("đè lên")));
            Check.Equal("the drawn contacts are not reported", 0, AssemblyChecks.Run(AssemblyPlacer.Place(s, 0, 0, 0.4, true, 0), big).Count);
            Check.Equal("no polygon: the flex and overlap checks only", 0, AssemblyChecks.Run(AssemblyPlacer.Place(s, 0, 0, 0, false, 0), null).Count);
        }

        // ---- U3: walls and placement of the wall / ducted units

        private static RoomNeighbour Next(double x0, double y0, double x1, double y1, bool wet)
        {
            return new RoomNeighbour { Polygon = Rect(x0, y0, x1, y1), Wet = wet };
        }

        private static void WallChoiceCase()
        {
            double[][] room = Rect(0, 0, 5000, 4000);
            // a WC behind the east wall (a 200 mm wall between the outlines), covering 2000 of its 4000 mm
            WallChoice wet = UnitWalls.Choose(room, new[] { Next(5200, 0, 7000, 2000, true), Next(0, 4200, 5000, 8000, false) });
            Check.Equal("wet neighbour: reason", "wet", wet.Reason);
            Check.Near("wet: the east edge starts at (5000,0)", 5000, wet.A[0]);
            Check.Near("wet: normal points west (into the room)", -1, wet.Normal[0], 1e-9);
            Check.Near("wet: normal y", 0, wet.Normal[1], 1e-9);
            Check.Near("wet: front rotation faces -X", 3 * Math.PI / 2, (wet.FrontRotation + 2 * Math.PI) % (2 * Math.PI), 1e-9);
            // the same neighbour not wet: the room has rooms on the east (half) and north; the west and south edges are exterior, the longest wins
            WallChoice dry = UnitWalls.Choose(room, new[] { Next(5200, 0, 7000, 2000, false), Next(0, 4200, 5000, 8000, false) });
            Check.Equal("no wet room: exterior wall", "exterior", dry.Reason);
            Check.Near("exterior: the 5000 mm south edge (longest exterior)", 5000, dry.Length);
            Check.Near("exterior: south edge, normal up", 1, dry.Normal[1], 1e-9);
            Check.Near("exterior: front rotation 180 deg (front -Y turned to +Y)", Math.PI, Math.Abs(dry.FrontRotation), 1e-9);
            // rooms all around: the longest edge, 5000 mm
            WallChoice all = UnitWalls.Choose(room, new[]
            {
                Next(5200, 0, 7000, 4000, false), Next(0, 4200, 5000, 8000, false), Next(-2000, 0, -200, 4000, false), Next(0, -2000, 5000, -200, false)
            });
            Check.Equal("rooms on every side: the longest edge", "longest", all.Reason);
            Check.Near("longest length", 5000, all.Length);
            // a wet room farther than the wall gap is not next to it
            WallChoice far = UnitWalls.Choose(room, new[] { Next(6000, 0, 7000, 2000, true) });
            Check.True("a wet room 1000 mm away does not count", far.Reason != "wet");
            // clockwise polygon: the normals still point into the room
            double[][] cw = { new[] { 0.0, 0 }, new[] { 0.0, 4000 }, new[] { 5000.0, 4000 }, new[] { 5000.0, 0 } };
            WallChoice cwWet = UnitWalls.Choose(cw, new[] { Next(5200, 0, 7000, 2000, true) });
            Check.Near("clockwise room: normal points west", -1, cwWet.Normal[0], 1e-9);
            // a wet room that is part of the same list as a neighbour on the same wall adds up
            WallChoice sum = UnitWalls.Choose(room, new[] { Next(5200, 0, 7000, 1000, true), Next(5200, 1000, 7000, 3000, true) });
            Check.Near("two wet neighbours behind one wall: that wall", 5000, sum.A[0]);
            Check.True("no polygon, no wall", UnitWalls.Choose(null, null) == null);
        }

        private static void BackedPlacement()
        {
            double[][] room = Rect(0, 0, 5000, 4000);
            WallChoice south = UnitWalls.Choose(room, new RoomNeighbour[0]);
            // no neighbours: every edge is exterior, the longest is the south one (first of equal length)
            UnitFamily wall = UnitCatalog.VrvWall;
            UnitModel model = wall.Models[3];
            List<PlacedUnitPose> poses = UnitWalls.PlaceBacked(south, wall, model, 1);
            Check.Equal("one pose", 1, poses.Count);
            double[] at = UnitPlacer.InsertionPoint(poses[0], wall, model);
            Check.Near("wall unit centred on the edge", 2500, at[0], 1e-6);
            Check.Near("back on the wall: insertion y is the wall", 0, at[1], 1e-6);
            Check.Near("body centre is half the depth in front", 115, poses[0].Y, 1e-6);
            Check.True("fits", poses[0].Fits);
            // the front (block -Y) faces into the room: rotation 180 on the south wall
            double[][] corners = UnitPlacer.Corners(poses[0], wall.WidthOf(model), wall.HeightOf(model));
            Check.True("the whole body is inside the room", corners.All(c => UnitPlacer.Inside(room, c[0], c[1]) || UnitPlacer.DistanceToBoundary(room, c[0], c[1]) < 1e-6));
            // west wall: block rotation turns -Y to +X
            WallChoice west = new WallChoice { A = new[] { 0.0, 4000 }, B = new[] { 0.0, 0 }, Length = 4000, Tangent = new[] { 0.0, -1 }, Normal = new[] { 1.0, 0 } };
            PlacedUnitPose onWest = UnitWalls.PlaceBacked(west, wall, model, 1)[0];
            double[] westAt = UnitPlacer.InsertionPoint(onWest, wall, model);
            Check.Near("west wall: insertion x on the wall", 0, westAt[0], 1e-6);
            Check.Near("west wall: centred (y)", 2000, westAt[1], 1e-6);
            Check.Near("west wall: body centre x", 115, onWest.X, 1e-6);
            // two units spread along the edge, too many do not fit
            List<PlacedUnitPose> two = UnitWalls.PlaceBacked(south, wall, model, 2);
            Check.Near("two units: the first body centre at a quarter of the edge", 1250, two[0].X, 1e-6);
            Check.Near("two units: the second at three quarters", 3750, two[1].X, 1e-6);
            Check.False("six units of 1050 on 5000 mm do not fit", UnitWalls.PlaceBacked(south, wall, model, 6)[0].Fits);
            // the local wall unit: its model keeps the visibility state, the footprint centre is (-5, -115)
            UnitFamily local = UnitCatalog.LocalWall;
            PlacedUnitPose lp = UnitWalls.PlaceBacked(south, local, local.Models[0], 1)[0];
            double[] lat = UnitPlacer.InsertionPoint(lp, local, local.Models[0]);
            Check.Near("local wall unit: the body centre (not the base point) is on the middle", 2500, lp.X, 1e-6);
            Check.Near("local wall unit: base point offset by the centre x (rotated 180)", 2495, lat[0], 1e-6);
            // a ceiling / floor family is backed the same way
            PlacedUnitPose floor = UnitWalls.PlaceBacked(south, UnitCatalog.LocalFloor, UnitCatalog.LocalFloor.Models[0], 1)[0];
            Check.Near("floor-standing unit: half its depth in front of the wall", 300, floor.Y, 1e-6);
            // FCU-CES (12/12): back on the wall like FCU-WALL, base point at the middle of the back edge
            UnitFamily ces = UnitCatalog.VrvCeiling;
            UnitModel ces141 = ces.Models[3];
            PlacedUnitPose cp = UnitWalls.PlaceBacked(south, ces, ces141, 1)[0];
            double[] cat = UnitPlacer.InsertionPoint(cp, ces, ces141);
            Check.Near("FCU-CES centred on the edge", 2500, cat[0], 1e-6);
            Check.Near("FCU-CES back on the wall: insertion y is the wall", 0, cat[1], 1e-6);
            Check.Near("FCU-CES body centre half its depth in front", 340.5, cp.Y, 1e-6);
            Check.Near("FCU-CES front into the room: rotation 180 on the south wall", Math.PI, Math.Abs(cp.Rotation), 1e-9);
            PlacedUnitPose cWest = UnitWalls.PlaceBacked(west, ces, ces141, 1)[0];
            double[] cWestAt = UnitPlacer.InsertionPoint(cWest, ces, ces141);
            Check.Near("FCU-CES west wall: insertion x on the wall", 0, cWestAt[0], 1e-6);
            Check.Near("FCU-CES west wall: centred", 2000, cWestAt[1], 1e-6);
            List<PlacedUnitPose> cTwo = UnitWalls.PlaceBacked(south, ces, ces141, 2);
            Check.Near("FCU-CES two units: a quarter of the edge", 1250, cTwo[0].X, 1e-6);
            Check.False("four 1590 mm units on 5000 mm do not fit", UnitWalls.PlaceBacked(south, ces, ces141, 4)[0].Fits);
            // the default wall distance is the one of the other non-wall families (IU-AP-TRAN): 2000, reduced in a shallow room
            UnitSettings d = new UnitSettings();
            Check.Near("FCU-CES default wall distance as IU-AP-TRAN", d.WallFor(UnitCatalog.LocalCeiling), d.WallFor(ces));
            Check.Near("FCU-CES default wall distance 2000", 2000, d.WallFor(ces));
            PlacedUnitPose cOff = UnitWalls.PlaceBacked(south, ces, ces141, 1, 2000, 0, 0, 0, room)[0];
            Check.Near("FCU-CES 2000 off the wall", 2000 + 340.5, cOff.Y, 1e-6);
            PlacedUnitPose cShallow = UnitWalls.PlaceBacked(south, ces, ces141, 1, 2000, 0, 0, 0, Rect(0, 0, 5000, 2200))[0];
            Check.Near("FCU-CES shallow room: wall distance reduced", 2200 - 340.5, cShallow.Y, 1e-6);
            Check.True("FCU-CES shallow room warns", cShallow.Warning.Contains("khoang cach tuong giam con 1519 mm"), cShallow.Warning);
        }

        private static void CassetteGridCase()
        {
            double[][] room = Rect(0, 0, 10000, 8000);
            List<PlacedUnitPose> g = UnitPlacer.Place(room, 6, W, H, 500, 1000, 1000, 2);
            Check.Equal("six units", 6, g.Count);
            Check.Near("row 1 x 1", 3050, g[0].X, 1e-6);
            Check.Near("row 1 x 2 (pitch 1950)", 5000, g[1].X, 1e-6);
            Check.Near("row 1 x 3", 6950, g[2].X, 1e-6);
            Check.Near("row 1 y", 3025, g[0].Y, 1e-6);
            Check.Near("row 2 y (pitch 1950)", 4975, g[3].Y, 1e-6);
            Check.Near("row 2 x 3", 6950, g[5].X, 1e-6);
            Check.True("all fit, no warning", g.All(p => p.Fits) && g[0].Warning == "");
            // five units in two rows: the last row (two units) is centred
            List<PlacedUnitPose> five = UnitPlacer.Place(room, 5, W, H, 500, 1000, 1000, 2);
            Check.Near("partial row centred", 5000, (five[3].X + five[4].X) / 2, 1e-6);
            Check.Near("partial row pitch", 1950, five[4].X - five[3].X, 1e-6);
            // auto (no gap, rows 0) in one row equals the old slabs
            double[][] strip = Rect(0, 0, 10000, 4000);
            List<PlacedUnitPose> old = UnitPlacer.Place(strip, 2, W, H, 600);
            List<PlacedUnitPose> auto = UnitPlacer.Place(strip, 2, W, H, 600, 0, 0, 0);
            Check.Near("auto first x", old[0].X, auto[0].X, 1e-6);
            Check.Near("auto second x", old[1].X, auto[1].X, 1e-6);
            Check.Near("auto y", old[0].Y, auto[0].Y, 1e-6);
            Check.True("auto fits", auto.All(p => p.Fits) && auto[0].Warning == "");
            // auto rows: six units in a squarish room make two rows
            List<PlacedUnitPose> two = UnitPlacer.Place(Rect(0, 0, 9000, 8000), 6, W, H, 600, 0, 0, 0);
            Check.Equal("auto two rows", 2, two.Select(p => Math.Round(p.Y / 100)).Distinct().Count());
        }

        private static void CassetteGridConflicts()
        {
            // wall reduced first (gap kept)
            List<PlacedUnitPose> a = UnitPlacer.Place(Rect(0, 0, 5000, 3000), 2, W, H, 2000, 1000, 0, 0);
            Check.True("wall warning", a[0].Warning.Contains("khoang cach tuong giam con 1025 mm"), a[0].Warning);
            Check.Near("gap kept", 1950, a[1].X - a[0].X, 1e-6);
            Check.True("fits", a[0].Fits);
            // wall to 0, then the gap shrinks
            List<PlacedUnitPose> b = UnitPlacer.Place(Rect(0, 0, 2500, 2000), 2, W, H, 500, 1000, 0, 0);
            Check.True("wall to 0", b[0].Warning.Contains("khoang cach tuong giam con 0 mm"), b[0].Warning);
            Check.True("gap shrunk", b[0].Warning.Contains("khe giua may giam con 600 mm"), b[0].Warning);
            Check.Near("pitch with the shrunk gap", 950 + 600, b[1].X - b[0].X, 1e-6);
            // nothing fits: equal spread and Fits = false
            List<PlacedUnitPose> c = UnitPlacer.Place(Rect(0, 0, 2000, 2000), 2, W, H, 500, 1000, 0, 0);
            Check.False("does not fit", c[0].Fits);
            Check.True("grid warning", c[0].Warning.Contains("luoi khong vua phong"), c[0].Warning);
            Check.Near("equal spread", 500, c[0].X, 1e-6);
            // auto with a large wall distance steps down until the unit fits
            List<PlacedUnitPose> d = UnitPlacer.Place(Rect(0, 0, 4000, 4000), 1, W, H, 2000, 0, 0, 0);
            Check.True("auto fits after reducing", d[0].Fits);
            Check.True("auto wall warning", d[0].Warning.Contains("khoang cach tuong giam con"), d[0].Warning);
            // a gap below 300 is used as 300 with a warning
            List<PlacedUnitPose> e = UnitPlacer.Place(Rect(0, 0, 10000, 4000), 2, W, H, 0, 100, 0, 0);
            Check.Near("gap below 300 -> 300", 950 + 300, e[1].X - e[0].X, 1e-6);
            Check.True("small gap warned", e[0].Warning.Length > 0);
        }

        private static void BackedGridCase()
        {
            double[][] room = Rect(0, 0, 5000, 4000);
            WallChoice south = UnitWalls.Choose(room, new RoomNeighbour[0]);
            UnitFamily wall = UnitCatalog.VrvWall;
            UnitModel model = wall.Models[3];
            double w = wall.WidthOf(model), depth = wall.HeightOf(model);
            // defaults reproduce the old result
            PlacedUnitPose oldOne = UnitWalls.PlaceBacked(south, wall, model, 2)[1];
            PlacedUnitPose newOne = UnitWalls.PlaceBacked(south, wall, model, 2, 0, 0, 0, 0, room)[1];
            Check.Near("default x", oldOne.X, newOne.X, 1e-9);
            Check.Near("default y", oldOne.Y, newOne.Y, 1e-9);
            // wall distance lifts the unit off the wall
            PlacedUnitPose off = UnitWalls.PlaceBacked(south, wall, model, 1, 500, 0, 0, 0, room)[0];
            Check.Near("500 off the wall", 500 + depth / 2, off.Y, 1e-6);
            // gap along: pitch width + gap, centred
            List<PlacedUnitPose> along = UnitWalls.PlaceBacked(south, wall, model, 2, 0, 500, 0, 0, room);
            Check.Near("gap along pitch", w + 500, along[1].X - along[0].X, 1e-6);
            Check.Near("gap along centred", 2500, (along[0].X + along[1].X) / 2, 1e-6);
            // two rows: the second row depth + gap across further, same columns
            List<PlacedUnitPose> grid = UnitWalls.PlaceBacked(south, wall, model, 4, 0, 0, 400, 2, room);
            Check.Near("row 1 y", depth / 2, grid[0].Y, 1e-6);
            Check.Near("row 2 y", depth / 2 + depth + 400, grid[2].Y, 1e-6);
            Check.Near("row 2 same x", grid[0].X, grid[2].X, 1e-6);
            Check.True("fits", grid.All(p => p.Fits) && grid[0].Warning == "");
            // conflicts: wall reduced first, then the gap across, then Fits = false
            double[][] r1000 = Rect(0, 0, 5000, 1000);
            PlacedUnitPose c1 = UnitWalls.PlaceBacked(south, wall, model, 4, 500, 0, 400, 2, r1000)[0];
            Check.True("wall reduced", c1.Warning.Contains("khoang cach tuong giam con " + (1000 - 2 * depth - 400).ToString("0")), c1.Warning);
            Check.True("still fits", c1.Fits);
            double[][] r800 = Rect(0, 0, 5000, 800);
            PlacedUnitPose c2 = UnitWalls.PlaceBacked(south, wall, model, 4, 500, 0, 400, 2, r800)[0];
            Check.True("wall to 0", c2.Warning.Contains("khoang cach tuong giam con 0 mm"), c2.Warning);
            Check.True("gap reduced", c2.Warning.Contains("khe giua hang giam con " + (800 - 2 * depth).ToString("0") + " mm"), c2.Warning);
            double[][] r700 = Rect(0, 0, 5000, 700);
            PlacedUnitPose c3 = UnitWalls.PlaceBacked(south, wall, model, 4, 500, 0, 400, 2, r700)[0];
            Check.False("does not fit", c3.Fits);
            Check.True("grid warning", c3.Warning.Contains("luoi khong vua phong"), c3.Warning);
        }

        private static void SettingsSpacingCase()
        {
            UnitSettings d = new UnitSettings();
            Check.Near("wall unset", -1, d.WallMm);
            Check.Near("cassette default wall 2000 (user 05/12)", 2000, d.WallFor(UnitCatalog.Cassette));
            Check.Near("wall unit default 0", 0, d.WallFor(UnitCatalog.VrvWall));
            Check.Near("floor unit default 2000", 2000, d.WallFor(UnitCatalog.LocalFloor));
            UnitSettings s = new UnitSettings { WallMm = 500, GapAlongMm = 800, GapAcrossMm = 1200, Rows = 3 };
            UnitSettings back = UnitSettings.Deserialize(s.Serialize());
            Check.Near("wall", 500, back.WallMm);
            Check.Near("gap along", 800, back.GapAlongMm);
            Check.Near("gap across", 1200, back.GapAcrossMm);
            Check.Equal("rows", 3, back.Rows);
            Check.Near("unset wall round trip", -1, UnitSettings.Deserialize(d.Serialize()).WallMm);
            // the old key is an alias of wall
            UnitSettings alias = UnitSettings.Deserialize("clearance=700");
            Check.Near("clearance sets wall", 700, alias.WallMm);
            Check.Near("clearance reads wall", 700, alias.Clearance);
            Check.Near("wall key", 900, UnitSettings.Deserialize("wall=900").Clearance);
            // fix 05/12: a legacy clearance is for non-ducted units only; wall= also reaches ducted units; both survive save / load
            UnitSettings legacy = UnitSettings.Deserialize(UnitSettings.Deserialize("clearance=600").Serialize());
            Check.True("legacy clearance survives a round trip", legacy.WallIsLegacyClearance && legacy.WallMm == 600);
            Check.Near("legacy clearance: ducted keeps the offset", UnitSpacing.DuctedDefaultWallMm, UnitSpacing.Resolve(null, legacy, null, true, false).WallMm);
            Check.Near("legacy clearance: non-ducted uses it", 600, UnitSpacing.Resolve(null, legacy, null, false, false).WallMm);
            UnitSettings explicitWall = UnitSettings.Deserialize(UnitSettings.Deserialize("wall=2000").Serialize());
            Check.True("wall key is not legacy", !explicitWall.WallIsLegacyClearance && explicitWall.WallMm == 2000);
            Check.Near("wall=: ducted uses it", 2000, UnitSpacing.Resolve(null, explicitWall, null, true, false).WallMm);
            Check.Near("legacy clearance: a row wall still wins for ducted", 300,
                UnitSpacing.Resolve(new RoomSpacing { WallMm = 300 }, legacy, null, true, false).WallMm);
            // bad values keep the defaults
            UnitSettings bad = UnitSettings.Deserialize("wall=9000\ngapalong=9\ngapacross=20000\nrows=11\nrows=x");
            Check.Near("bad wall", -1, bad.WallMm);
            Check.Near("gap along 0..300 accepted", 9, bad.GapAlongMm);
            Check.Near("bad gap across", 0, bad.GapAcrossMm);
            Check.Equal("bad rows", 0, bad.Rows);
            string error;
            Check.False("invalid wall", new UnitSettings { WallMm = 6000 }.IsValid(out error));
            Check.False("invalid gap", new UnitSettings { GapAlongMm = 20000 }.IsValid(out error));
            Check.False("invalid rows", new UnitSettings { Rows = 11 }.IsValid(out error));
            Check.True("unset wall valid", d.IsValid(out error), error);
        }

        private static void DuctedCase()
        {
            AssemblyLibrary library = Library();
            double[][] room = Rect(0, 0, 8000, 9000);
            WallChoice north = new WallChoice { A = new[] { 8000.0, 9000 }, B = new[] { 0.0, 9000 }, Length = 8000, Tangent = new[] { -1.0, 0 }, Normal = new[] { 0.0, -1 } };
            UnitFamily family = UnitCatalog.VrvDucted;
            UnitModel model = family.Models.First(m => m.BlockName == "FCU-2.2 kW");
            AssemblySample sample = library.Pick(family, model, "1").Sample;
            Check.True("sample picked", sample != null);
            List<DuctedPlacement> list = DuctedPlacement.Place(north, family, model, sample, 1, 400, 1500);
            Check.Equal("one ducted unit", 1, list.Count);
            DuctedPlacement one = list[0];
            Check.Near("supply side faces down: block rotation 180", Math.PI, Math.Abs(one.Pose.Rotation), 1e-9);
            // the rear (the return box) is the offset from the wall; nothing crosses the wall
            double top = one.Assembly.Parts.Where(p => p.Source.Kind != "flex" && p.Source.Kind != "duct").SelectMany(p => p.Corners).Max(c => c[1]);
            top = Math.Max(top, one.Assembly.UnitCorners.Max(c => c[1]));
            Check.Near("the rear of the unit, boxes and grilles is 400 mm from the wall", 9000 - 400, top, 1e-6);
            Check.Near("the body centre is on the middle of the wall (x)", 4000, one.Assembly.UnitCorners.Average(c => c[0]), 1);
            // the pose gives the same insertion point as the origin of the assembly
            double[] insertion = UnitPlacer.InsertionPoint(one.Pose, family, model);
            Check.Near("insertion x = assembly origin x", one.Origin[0], insertion[0], 1e-6);
            Check.Near("insertion y = assembly origin y", one.Origin[1], insertion[1], 1e-6);
            Check.True("no warnings in a big room: " + string.Join(" | ", AssemblyChecks.Run(one.Assembly, room)), AssemblyChecks.Run(one.Assembly, room).Count == 0);
            // the flexible duct has the profile length
            PlacedPart flex = one.Assembly.Parts.First(p => p.Source.Kind == "flex");
            double[] a = flex.Vertices[0], b = flex.Vertices[flex.Vertices.Length - 1];
            Check.Near("flexible duct chord = 1500", 1500, Math.Sqrt((a[0] - b[0]) * (a[0] - b[0]) + (a[1] - b[1]) * (a[1] - b[1])), 1e-6);
            // two units share the wall, a family without a sample is placed as a body only
            Check.Equal("two ducted units", 2, DuctedPlacement.Place(north, family, model, sample, 2, 400, 1500).Count);
            List<DuctedPlacement> bare = DuctedPlacement.Place(north, family, model, null, 1, 400, 0);
            Check.True("no sample: no assembly", bare[0].Assembly == null);
            Check.Near("no sample: the body rear is 400 from the wall", 9000 - 400, UnitPlacer.Corners(bare[0].Pose, family.WidthOf(model), family.HeightOf(model)).Max(c => c[1]), 1e-6);
            // packaged IDU: the sample has an air box on the supply side, then rigid ducts, VCDs, flexible ducts and 4 diffusers
            UnitFamily idu = UnitCatalog.Packaged;
            UnitModel iduModel = idu.Models[0];
            DuctedPlacement packaged = DuctedPlacement.Place(north, idu, iduModel, library.Pick(idu, iduModel, "1").Sample, 1, 500, 1500)[0];
            Check.True("IDU assembly placed", packaged.Assembly != null && packaged.Assembly.Parts.Count == 20
                && packaged.Assembly.Parts.Count(p => p.Source.Kind == "diffuser") == 4);
        }

        private static IEnumerable<PlacedPart> Diffusers(PlacedAssembly a)
        {
            return a.Parts.Where(p => p.Source.Kind == "diffuser");
        }

        // sample for S3b: unit [-400,-300,400,300], supply diffusers 200 x 100 at the given local X on y = 1500, each with a straight flexible duct from the unit face
        private static AssemblySample RowSample(params double[] xs)
        {
            List<AssemblyPart> parts = new List<AssemblyPart>();
            for (int i = 0; i < xs.Length; i++)
            {
                parts.Add(Insert("d" + i, "diffuser", "supply", "HVAC-Linear Slot Diffuser", new[] { xs[i], 1500.0 }, 0, new[] { xs[i] - 100, 1450.0, xs[i] + 100, 1550.0 }));
                parts.Add(new AssemblyPart
                {
                    Id = "f" + i, Handle = "Hf" + i, Kind = "flex", Role = "supply", Layer = "L", End = "d" + i,
                    Vertices = new List<double[]> { new[] { xs[i], 300.0 }, new[] { xs[i], 1450.0 } },
                    Footprint = new[] { xs[i], 300.0, xs[i], 1450.0 }
                });
            }

            return new AssemblySample
            {
                Family = "FCU-DUCT", Model = "FCU-X", Variant = "1", Kw = 9, SupplyCount = xs.Length,
                Unit = new AssemblyUnit { Handle = "HU", Footprint = new[] { -400.0, -300.0, 400.0, 300.0 }, World = new[] { 0.0, 0.0 }, Scale = new[] { 1.0, 1.0 } },
                Parts = parts
            };
        }

        // plan S3b: diffusers of one ducted unit spaced edge to edge, flex limit, carried diffusers, centred unit
        private static void InUnitDiffuserGapCase()
        {
            WallChoice north = new WallChoice { A = new[] { 20000.0, 9000 }, B = new[] { 0.0, 9000 }, Length = 20000, Tangent = new[] { -1.0, 0 }, Normal = new[] { 0.0, -1 } };
            UnitFamily family = UnitCatalog.VrvDucted;
            UnitModel model = family.Models.First(m => m.BlockName == "FCU-2.2 kW");
            Func<AssemblySample, double, DuctedPlacement> one = (smp, gap) => DuctedPlacement.Place(north, family, model, smp, 1, 400, 0, 3000, null, 0, -1, gap, 0, 0)[0];
            Func<DuctedPlacement, string, double[]> box = (d, id) => AssemblyChecks.DiffuserBox(d.Assembly.Parts.First(q => q.Source.Id == id));
            Func<DuctedPlacement, double> bodyX = d => d.Assembly.UnitCorners.Average(c => c[0]);

            // two diffusers on opposite sides: the clear gap between their edges is the gap, the unit stays centred between them
            AssemblySample two = RowSample(-300, 300);
            DuctedPlacement spaced = one(two, 1000);
            double[] b0 = box(spaced, "d0"), b1 = box(spaced, "d1");
            double gapNow = Math.Max(b0[0], b1[0]) - Math.Min(b0[2], b1[2]);
            Check.Near("two diffusers: edge gap = gap_along", 1000, gapNow, 1e-6);
            Check.Near("two diffusers: the unit is centred between them", bodyX(spaced), (b0[0] + b0[2] + b1[0] + b1[2]) / 4, 1e-6);
            Check.Equal("no warning when the flex stays short", 0, spaced.Warnings.Count);
            PlacedPart flex0 = spaced.Assembly.Parts.First(q => q.Source.Id == "f0");
            double[] fl = flex0.Vertices[flex0.Vertices.Length - 1];
            Check.Near("the flexible duct follows its diffuser", (b0[0] + b0[2]) / 2, fl[0], 1e-6);
            Check.True("the library sample is not changed", two.Part("d0").Offset[0] == -300 && two.Part("f0").Vertices[1][0] == -300);

            // 4 diffusers: every neighbouring pair is gap_along apart, the row is centred on the unit
            DuctedPlacement four = one(RowSample(-900, -300, 300, 900), 500);
            double[][] fb = new[] { "d0", "d1", "d2", "d3" }.Select(id => box(four, id)).OrderBy(b => b[0]).ToArray();
            for (int i = 0; i + 1 < 4; i++)
                Check.Near("four diffusers: gap " + i, 500, fb[i + 1][0] - fb[i][2], 1e-6);
            Check.Near("four diffusers: centred", bodyX(four), (fb[0][0] + fb[3][2]) / 2, 1e-6);

            // a gap that needs a flex above 3000: limited, warns with the gap reached
            DuctedPlacement wide = one(two, 6000);
            double[] w0 = box(wide, "d0"), w1 = box(wide, "d1");
            double reached = Math.Max(w0[0], w1[0]) - Math.Min(w0[2], w1[2]);
            Check.True("flex limit: warning: " + string.Join(" | ", wide.Warnings), wide.Warnings.Any(s => s.Contains("ong mem toi da 3000") && s.Contains("khe giua cac cua gio")));
            Check.True("flex limit: the gap is between the sample's and the asked one: " + reached, reached > 400 + 1 && reached < 6000 - 1);
            Check.True("flex limit: every flex within 3000", wide.Assembly.Parts.Where(q => q.Source.Kind == "flex")
                .All(q => Dist(q.Vertices[0], q.Vertices[q.Vertices.Length - 1]) <= 3000 + 1));

            // a diffuser carried by a rigid duct does not move sideways: warning, row unchanged
            AssemblySample carried = RowSample(-300, 300);
            carried.Part("d1").On = "d1duct";
            DuctedPlacement stay = one(carried, 1000);
            Check.True("carried: warning: " + string.Join(" | ", stay.Warnings), stay.Warnings.Any(s => s.Contains("cua gio d1") && s.Contains("khong dich ngang")));
            double[] s0 = box(stay, "d0"), s1 = box(stay, "d1");
            Check.Near("carried: the row stays as drawn", 400, Math.Max(s0[0], s1[0]) - Math.Min(s0[2], s1[2]), 1e-6);

            // gap 0: the sample positions, same as the old overload
            DuctedPlacement zero = one(two, 0);
            DuctedPlacement oldWay = DuctedPlacement.Place(north, family, model, two, 1, 400, 0, 3000, null, 0)[0];
            Check.Near("gap 0: same origin x", oldWay.Origin[0], zero.Origin[0], 1e-9);
            Check.Near("gap 0: same origin y", oldWay.Origin[1], zero.Origin[1], 1e-9);
            Check.Near("gap 0: same diffuser x", box(oldWay, "d1")[0], box(zero, "d1")[0], 1e-9);

            // pitch between units uses the extent after the in-unit move
            List<DuctedPlacement> pair = DuctedPlacement.Place(north, family, model, two, 2, 400, 0, 3000, null, 0, -1, 1000, 0, 0);
            double extentAfter = Math.Max(box(pair[0], "d0")[2], box(pair[0], "d1")[2]) - Math.Min(box(pair[0], "d0")[0], box(pair[0], "d1")[0]);
            Check.Near("pitch = diffuser extent after the move + gap", extentAfter + 1000, Math.Abs(bodyX(pair[0]) - bodyX(pair[1])), 1e-6);
        }

        // plan S3a: spacing between ducted units, wall distance by diffuser edge, rows, overlap
        private static void DuctedSpacingCase()
        {
            AssemblyLibrary library = Library();
            double[][] room = Rect(0, 0, 8000, 9000);
            WallChoice north = new WallChoice { A = new[] { 8000.0, 9000 }, B = new[] { 0.0, 9000 }, Length = 8000, Tangent = new[] { -1.0, 0 }, Normal = new[] { 0.0, -1 } };
            UnitFamily family = UnitCatalog.VrvDucted;
            UnitModel model = family.Models.First(m => m.BlockName == "FCU-2.2 kW");
            AssemblySample sample = library.Pick(family, model, "1").Sample;

            // unchanged: unset wall, no gaps, one row
            DuctedPlacement oldOne = DuctedPlacement.Place(north, family, model, sample, 2, 400, 1500, 3000, room, 0)[1];
            foreach (int rows in new[] { 0, 1 })
            {
                DuctedPlacement same = DuctedPlacement.Place(north, family, model, sample, 2, 400, 1500, 3000, room, 0, -1, 0, 0, rows)[1];
                Check.Near("unchanged x rows=" + rows, oldOne.Origin[0], same.Origin[0], 1e-9);
                Check.Near("unchanged y rows=" + rows, oldOne.Origin[1], same.Origin[1], 1e-9);
            }

            // derived offset: the nearest diffuser EDGE is wall_mm from the wall
            DuctedPlacement w = DuctedPlacement.Place(north, family, model, sample, 1, 400, 1500, 3000, room, 0, 2000, 0, 0, 0)[0];
            double nearestEdge = Diffusers(w.Assembly).Min(p => 9000 - p.Corners.Max(c => c[1]));
            Check.Near("nearest diffuser edge is 2000 from the wall", 2000, nearestEdge, 1);
            double nearestCentre = Diffusers(w.Assembly).Min(p => 9000 - p.Corners.Average(c => c[1]));
            Check.True("the centre is farther than the edge", nearestCentre > nearestEdge + 1);
            WallChoice bigWall = new WallChoice { A = new[] { 20000.0, 20000 }, B = new[] { 0.0, 20000 }, Length = 20000, Tangent = new[] { -1.0, 0 }, Normal = new[] { 0.0, -1 } };
            DuctedPlacement big = DuctedPlacement.Place(bigWall, family, model, sample, 1, 400, 1500, 3000, Rect(0, 0, 20000, 20000), 0, 2000, 0, 0, 0)[0];
            Check.True("no wall warning in a big room: " + string.Join(" | ", big.Warnings), !big.Warnings.Any(s => s.Contains("nho hon wall_mm") || s.Contains("sau tuong")));
            // a wall distance that puts the rear behind the wall is clamped to 0 with a warning (a sample whose rearmost part is not a diffuser)
            AssemblySample behind = null;
            UnitFamily behindFamily = null;
            UnitModel behindModel = null;
            foreach (UnitFamily fam in new[] { UnitCatalog.VrvDucted, UnitCatalog.LocalDucted, UnitCatalog.Packaged })
                foreach (UnitModel m in fam.Models)
                {
                    AssemblyPick pick = library.Pick(fam, m, "1");
                    if (behind != null || pick.Sample == null)
                        continue;
                    PlacedAssembly fl = AssemblyPlacer.Place(pick.Sample, 0, 0, 0, false, 1500, 3000);
                    double[] dy = Diffusers(fl).Select(p => p.Corners.Min(c => c[1])).ToArray();
                    double rearAll = fl.Parts.Where(p => p.Source.Kind != "flex" && p.Source.Kind != "duct").SelectMany(p => p.Corners).Min(c => c[1]);
                    rearAll = Math.Min(rearAll, fl.UnitCorners.Min(c => c[1]));
                    if (dy.Length > 0 && dy.Min() - rearAll > 100)
                    {
                        behind = pick.Sample;
                        behindFamily = fam;
                        behindModel = m;
                    }
                }

            Check.True("a sample with the rear before the nearest diffuser exists", behind != null);
            if (behind != null)
            {
                DuctedPlacement clamp = DuctedPlacement.Place(north, behindFamily, behindModel, behind, 1, 400, 1500, 3000, null, 0, 0, 0, 0, 0)[0];
                double rearTop = clamp.Assembly.Parts.Where(p => p.Source.Kind != "flex" && p.Source.Kind != "duct").SelectMany(p => p.Corners).Max(c => c[1]);
                rearTop = Math.Max(rearTop, clamp.Assembly.UnitCorners.Max(c => c[1]));
                Check.Near("clamped: the rear is on the wall", 9000, rearTop, 1e-6);
                Check.True("clamped: warning", clamp.Warnings.Any(s => s.Contains("wall_mm") && s.Contains("sau tuong")));
            }

            // a narrow room: the side walls are only warned about, not moved
            WallChoice narrowWall = new WallChoice { A = new[] { 3000.0, 9000 }, B = new[] { 0.0, 9000 }, Length = 3000, Tangent = new[] { -1.0, 0 }, Normal = new[] { 0.0, -1 } };
            DuctedPlacement narrow = DuctedPlacement.Place(narrowWall, family, model, sample, 1, 400, 1500, 3000, Rect(0, 0, 3000, 9000), 0, 2000, 0, 0, 0)[0];
            Check.True("side wall closer than wall_mm: warning", narrow.Warnings.Any(s => s.Contains("nho hon wall_mm")));
            Check.Near("narrow: still centred", 1500, narrow.Assembly.UnitCorners.Average(c => c[0]), 1);

            // along: pitch = diffuser extent + gap, at least body width + 300, group centred
            PlacedAssembly flat = AssemblyPlacer.Place(sample, 0, 0, 0, false, 1500, 3000);
            double extent = Diffusers(flat).Max(p => p.Corners.Max(c => c[0])) - Diffusers(flat).Min(p => p.Corners.Min(c => c[0]));
            double width = sample.Unit.Footprint[2] - sample.Unit.Footprint[0];
            double size = Math.Max(extent, width);
            Func<DuctedPlacement, double> bodyX = d => d.Assembly.UnitCorners.Average(c => c[0]);
            List<DuctedPlacement> two = DuctedPlacement.Place(north, family, model, sample, 2, 400, 1500, 3000, room, 0, -1, 1000, 0, 0);
            Check.Near("pitch = max(extent + gap, width + 300)", Math.Max(extent + 1000, width + 300), Math.Abs(bodyX(two[0]) - bodyX(two[1])), 1);
            Func<DuctedPlacement, double> groupX = d => (Diffusers(d.Assembly).Min(p => p.Corners.Min(c => c[0])) + Diffusers(d.Assembly).Max(p => p.Corners.Max(c => c[0]))) / 2;
            Check.Near("group centred on the wall (the diffuser group, S3b)", 4000, (groupX(two[0]) + groupX(two[1])) / 2, 1);
            DuctedPlacement tiny = DuctedPlacement.Place(north, family, model, sample, 2, 400, 1500, 3000, room, 0, -1, 300, 0, 0)[0];
            Check.True("a small gap: never less than body width + 300",
                Math.Abs(bodyX(DuctedPlacement.Place(north, family, model, sample, 2, 400, 1500, 3000, room, 0, -1, 300, 0, 0)[1]) - bodyX(tiny)) >= width + 300 - 1);

            // conflict order: wall distance reduced first, then the gap, then the equal spread (Fits false)
            double needTarget = 8000 - 2 * 1000 + 400;                      // 400 over what the 1000 mm wall distance leaves
            double gapForWall = (needTarget - size) - extent;
            Check.True("test setup: gap is above 300", gapForWall > 300 && extent + gapForWall >= width + 300);
            List<DuctedPlacement> reducedWall = DuctedPlacement.Place(north, family, model, sample, 2, 400, 1500, 3000, room, 0, 1000, gapForWall, 0, 0);
            Check.True("wall distance reduced: warning: " + string.Join(" | ", reducedWall[0].Warnings), reducedWall[0].Warnings.Any(s => s.Contains("khoang cach tuong giam con 800")));
            Check.Near("wall reduced: the gap is kept", extent + gapForWall, Math.Abs(bodyX(reducedWall[0]) - bodyX(reducedWall[1])), 1);
            double pitchShrunk = 8000 - size + 500 - extent;               // asks for a pitch that needs 500 more than the wall
            List<DuctedPlacement> shrunk = DuctedPlacement.Place(north, family, model, sample, 2, 400, 1500, 3000, room, 0, 1000, pitchShrunk, 0, 0);
            Check.True("gap shrunk: warning: " + string.Join(" | ", shrunk[0].Warnings), shrunk[0].Warnings.Any(s => s.Contains("khe giua cua gio giam con")));
            Check.Near("gap shrunk: pitch fills the wall", 8000 - size, Math.Abs(bodyX(shrunk[0]) - bodyX(shrunk[1])), 1);
            WallChoice shortWall = new WallChoice { A = new[] { 1500.0, 9000 }, B = new[] { 0.0, 9000 }, Length = 1500, Tangent = new[] { -1.0, 0 }, Normal = new[] { 0.0, -1 } };
            List<DuctedPlacement> spread = DuctedPlacement.Place(shortWall, family, model, sample, 2, 400, 1500, 3000, null, 0, -1, 1000, 0, 0);
            Check.False("equal spread: Fits false", spread[0].Pose.Fits);
            Check.True("equal spread: warning", spread[0].Warnings.Any(s => s.Contains("khong vua")));
            Check.Near("equal spread: positions (k+0.5)/n", 750, Math.Abs(bodyX(spread[0]) - bodyX(spread[1])), 1);

            // overlap of neighbouring assemblies
            WallChoice crowded = new WallChoice { A = new[] { 1200.0, 9000 }, B = new[] { 0.0, 9000 }, Length = 1200, Tangent = new[] { -1.0, 0 }, Normal = new[] { 0.0, -1 } };
            List<DuctedPlacement> overlap = DuctedPlacement.Place(crowded, family, model, sample, 2, 400, 1500, 3000, null, 0, 500, 0, 0, 0);
            Check.True("overlap: warning on the second unit", overlap[1].Warnings.Any(s => s.Contains("de len cum")));
            Check.True("no overlap warning for well spaced units", !two[1].Warnings.Any(s => s.Contains("de len cum")));

            // rows: all face the same way; clear distance diffuser edge to the next row's nearest solid edge = gap across
            double top = flat.UnitCorners.Max(c => c[1]), rear = flat.UnitCorners.Min(c => c[1]);
            foreach (PlacedPart p in flat.Parts.Where(p => p.Source.Kind != "flex" && p.Source.Kind != "duct"))
            {
                top = Math.Max(top, p.Corners.Max(c => c[1]));
                rear = Math.Min(rear, p.Corners.Min(c => c[1]));
            }

            foreach (double across in new[] { 1000.0, 0 })
            {
                List<DuctedPlacement> grid = DuctedPlacement.Place(north, family, model, sample, 4, 400, 1500, 3000, room, 0, -1, 0, across, 2);
                Check.Equal("four units in two rows", 4, grid.Count);
                Check.True("rows face the same way", grid.All(g => Math.Abs(g.Pose.Rotation - grid[0].Pose.Rotation) < 1e-9));
                double minDiff0 = Math.Min(Diffusers(grid[0].Assembly).Min(p => p.Corners.Min(c => c[1])), Diffusers(grid[1].Assembly).Min(p => p.Corners.Min(c => c[1])));
                double maxSolid1 = grid[2].Assembly.Parts.Where(p => p.Source.Kind != "flex" && p.Source.Kind != "duct").SelectMany(p => p.Corners).Max(c => c[1]);
                maxSolid1 = Math.Max(maxSolid1, grid[2].Assembly.UnitCorners.Max(c => c[1]));
                Check.Near("clear gap across (" + across + ")", across > 0 ? across : top - rear + 300, minDiff0 - maxSolid1, 1);
                Check.Near("second row keeps the column x", grid[0].Origin[0], grid[2].Origin[0], 1e-6);
            }
        }

        // ---- F1 of docs/UNIT_FACING_PLAN.md: row_facing

        private static bool SameAngle(double a, double b)
        {
            return Math.Abs(Math.IEEERemainder(a - b, 2 * Math.PI)) < 1e-9;
        }

        private static void RowFacingSettingsCase()
        {
            UnitSettings d = new UnitSettings();
            Check.Equal("default same", "same", d.RowFacing);
            Check.True("saved as row_facing=", d.Serialize().Contains("row_facing=same\n"), d.Serialize());
            Check.Equal("round trip back", "back", UnitSettings.Deserialize(new UnitSettings { RowFacing = "back" }.Serialize()).RowFacing);
            Check.Equal("parse trims and ignores case", "face", UnitSettings.Deserialize("row_facing= Face ").RowFacing);
            Check.Equal("unknown text ignored", "same", UnitSettings.Deserialize("row_facing=sideways").RowFacing);
            string error;
            Check.False("unknown value refused", new UnitSettings { RowFacing = "x" }.IsValid(out error));
            Check.True("face is valid", new UnitSettings { RowFacing = "face" }.IsValid(out error), error);

            AssemblyLibrary library = Library();
            Check.True("repository profiles set no row_facing", library.SpacingFor("office", true).RowFacing == null && library.SpacingFor("office", false).RowFacing == null);
            AssemblyLibrary spaced = AssemblyLibrary.Create(library.Assemblies,
                "{\"version\":1,\"max_flex_mm\":3000,\"profiles\":{\"other\":{\"family\":\"FCU-DUCT\",\"variant\":\"1\",\"flex_mm\":1500,\"offset_mm\":500},"
                + "\"office\":{\"family\":\"FCU-DUCT\",\"variant\":\"1\",\"flex_mm\":1500,\"offset_mm\":500,\"row_facing\":\"back\"}},"
                + "\"layout\":{\"office\":{\"row_facing\":\"face\"}}}");
            Check.Equal("profile key read", "back", spaced.SpacingFor("office", true).RowFacing);
            Check.Equal("layout key read", "face", spaced.SpacingFor("office", false).RowFacing);

            RoomSpacing type = new RoomSpacing { RowFacing = "back" };
            Check.Equal("default same", "same", UnitSpacing.Resolve(null, new UnitSettings(), null, true, false).RowFacing);
            Check.Equal("room type beats default (project same = not set)", "back", UnitSpacing.Resolve(null, new UnitSettings(), type, true, false).RowFacing);
            Check.Equal("project beats room type", "face", UnitSpacing.Resolve(null, new UnitSettings { RowFacing = "face" }, type, true, false).RowFacing);
            Check.Equal("row beats project", "same",
                UnitSpacing.Resolve(new RoomSpacing { RowFacing = "same" }, new UnitSettings { RowFacing = "face" }, type, true, false).RowFacing);
            Check.Equal("unknown row text ignored", "face",
                UnitSpacing.Resolve(new RoomSpacing { RowFacing = "up" }, new UnitSettings { RowFacing = "face" }, type, true, false).RowFacing);
            Check.Equal("unknown room-type text -> same", "same", UnitSpacing.Resolve(null, new UnitSettings(), new RoomSpacing { RowFacing = "up" }, false, false).RowFacing);
        }

        /// <summary>F1: supply (front) and rear edges of a ducted unit as distances from a wall at y = wallY (rear: the diffusers behind the body, else the nearest supply diffuser).</summary>
        private static void FacingEdges(DuctedPlacement unit, double wallY, bool intoRoom, out double frontEdge, out double rearEdge)
        {
            double body = wallY - unit.Assembly.UnitCorners.Average(c => c[1]);
            double sign = intoRoom ? 1 : -1;
            var boxes = Diffusers(unit.Assembly).Select(p => new
            {
                Lo = p.Corners.Min(c => sign * (wallY - c[1] - body)),
                Hi = p.Corners.Max(c => sign * (wallY - c[1] - body))
            }).ToList();
            var supply = boxes.Where(x => (x.Lo + x.Hi) / 2 >= 0).ToList();
            var behind = boxes.Where(x => (x.Lo + x.Hi) / 2 < 0).ToList();
            frontEdge = body + sign * supply.Max(x => x.Hi);
            double rearS = behind.Count > 0 ? behind.Min(x => x.Lo) : supply.OrderBy(x => (x.Lo + x.Hi) / 2).First().Lo;
            rearEdge = body + sign * rearS;
        }

        private static void DuctedFacingCase()
        {
            AssemblyLibrary library = Library();
            const double wallY = 40000;      // deep enough that no row is shortened by the far wall
            double[][] room = Rect(0, 0, 8000, wallY);
            WallChoice north = new WallChoice { A = new[] { 8000.0, wallY }, B = new[] { 0.0, wallY }, Length = 8000, Tangent = new[] { -1.0, 0 }, Normal = new[] { 0.0, -1 } };

            // one sample with a diffuser behind the body (return grille) and one without (the rear is measured at the nearest supply diffuser)
            AssemblySample withBehind = null, noBehind = null;
            UnitFamily famB = null, famN = null;
            UnitModel modB = null, modN = null;
            foreach (UnitFamily fam in new[] { UnitCatalog.VrvDucted, UnitCatalog.LocalDucted, UnitCatalog.Packaged })
                foreach (UnitModel m in fam.Models)
                    foreach (string v in new[] { "1", "2", "2c", "3", "4", "5", "6", "7", "8" })
                    {
                        AssemblyPick pick = library.Pick(fam, m, v);
                        if (pick == null || pick.Sample == null)
                            continue;
                        PlacedAssembly fl = AssemblyPlacer.Place(pick.Sample, 0, 0, 0, false, 1500, 3000);
                        double by = fl.UnitCorners.Average(c => c[1]);
                        Func<PlacedPart, double> centre = p => (p.Corners.Min(c => c[1]) + p.Corners.Max(c => c[1])) / 2;
                        if (!Diffusers(fl).Any(p => centre(p) >= by))
                            continue;
                        bool behind = Diffusers(fl).Any(p => centre(p) < by);
                        if (behind && withBehind == null)
                        {
                            withBehind = pick.Sample;
                            famB = fam;
                            modB = m;
                        }
                        else if (!behind && noBehind == null)
                        {
                            noBehind = pick.Sample;
                            famN = fam;
                            modN = m;
                        }
                    }

            Check.True("a sample with a diffuser behind the body exists", withBehind != null);
            Check.True("a sample without a diffuser behind the body exists", noBehind != null);
            foreach (int which in new[] { 0, 1 })
            {
                AssemblySample smp = which == 0 ? withBehind : noBehind;
                UnitFamily fam = which == 0 ? famB : famN;
                UnitModel model = which == 0 ? modB : modN;
                if (smp == null)
                    continue;
                string tag = which == 0 ? " (diffuser behind)" : " (no diffuser behind)";
                Func<string, double, double, int, int, List<DuctedPlacement>> place = (facing, wallMm, across, count, rows) =>
                    DuctedPlacement.Place(north, fam, model, smp, count, 400, 1500, 3000, room, 0, wallMm, 0, across, rows, facing);

                // same: identical to the call without the facing; one row: facing has no effect
                List<DuctedPlacement> same = DuctedPlacement.Place(north, fam, model, smp, 4, 400, 1500, 3000, room, 0, -1, 0, 2500, 2);
                List<DuctedPlacement> sameNamed = place("same", -1, 2500, 4, 2);
                Check.True("same = today" + tag, same.Zip(sameNamed, (a, b) => a.Origin[0] == b.Origin[0] && a.Origin[1] == b.Origin[1] && a.Pose.Rotation == b.Pose.Rotation).All(x => x));
                double theta0 = same[0].Pose.Rotation;
                List<DuctedPlacement> oneSame = place("same", -1, 2500, 2, 1), oneFace = place("face", -1, 2500, 2, 1), oneBack = place("back", -1, 2500, 2, 1);
                Check.True("one row: face has no effect" + tag, oneSame.Zip(oneFace, (a, b) => a.Origin[1] == b.Origin[1] && a.Pose.Rotation == b.Pose.Rotation).All(x => x));
                Check.True("one row: back has no effect" + tag, oneSame.Zip(oneBack, (a, b) => a.Origin[1] == b.Origin[1] && a.Pose.Rotation == b.Pose.Rotation).All(x => x));

                // face, three rows: row 0 as today, row 1 turned, row 2 as row 0; fronts and rears 2500 apart at the diffuser edges
                List<DuctedPlacement> face = place("face", -1, 2500, 6, 3);
                Check.Equal("face: six units" + tag, 6, face.Count);
                Check.True("face: rotations per row" + tag, SameAngle(face[0].Pose.Rotation, theta0) && SameAngle(face[1].Pose.Rotation, theta0)
                    && SameAngle(face[2].Pose.Rotation, theta0 + Math.PI) && SameAngle(face[3].Pose.Rotation, theta0 + Math.PI) && SameAngle(face[4].Pose.Rotation, theta0));
                Check.Near("face: row 0 where same puts it" + tag, same[0].Origin[1], face[0].Origin[1], 1e-6);
                Check.Near("face: row 1 keeps the column x" + tag, face[0].Assembly.UnitCorners.Average(c => c[0]), face[2].Assembly.UnitCorners.Average(c => c[0]), 1e-6);
                double f0, r0, f1, r1, f2, r2;
                FacingEdges(face[0], wallY, true, out f0, out r0);
                FacingEdges(face[2], wallY, false, out f1, out r1);
                FacingEdges(face[4], wallY, true, out f2, out r2);
                Check.Near("face: front to front at the supply diffuser edges" + tag, 2500, f1 - f0, 1);
                Check.Near("face: rear to rear at the rear diffuser edges" + tag, 2500, r2 - r1, 1);

                // face, default gap 3000 with a note
                List<DuctedPlacement> faceDefault = place("face", -1, 0, 4, 2);
                FacingEdges(faceDefault[0], wallY, true, out f0, out r0);
                FacingEdges(faceDefault[2], wallY, false, out f1, out r1);
                Check.Near("face: default 3000 front to front" + tag, 3000, f1 - f0, 1);
                Check.True("face: default gap note" + tag, faceDefault[0].Warnings.Any(s => s.Contains("khe giua hang 3000")), string.Join(" | ", faceDefault[0].Warnings));

                // back with wall_mm: row 0 turned, its supply diffuser edges wall_mm from the wall; rear to rear = gap
                List<DuctedPlacement> back = place("back", 1500, 2500, 4, 2);
                Check.True("back: rotations per row" + tag, SameAngle(back[0].Pose.Rotation, theta0 + Math.PI) && SameAngle(back[2].Pose.Rotation, theta0));
                double nearest = Diffusers(back[0].Assembly).Min(p => wallY - p.Corners.Max(c => c[1]));
                Check.Near("back: supply diffuser edges wall_mm from the wall" + tag, 1500, nearest, 1);
                FacingEdges(back[0], wallY, false, out f0, out r0);
                FacingEdges(back[2], wallY, true, out f1, out r1);
                Check.Near("back: rear to rear" + tag, 2500, r1 - r0, 1);
                Check.Near("back: front edge of row 0 = wall_mm" + tag, 1500, f0, 1);

                // back without wall_mm: the group centred across the room depth, default gap 3000
                List<DuctedPlacement> centred = place("back", -1, 0, 4, 2);
                double lo = double.PositiveInfinity, hi = double.NegativeInfinity;
                foreach (DuctedPlacement u in centred)
                {
                    IEnumerable<double[]> solid = u.Assembly.Parts.Where(p => p.Source.Kind != "flex" && p.Source.Kind != "duct").SelectMany(p => p.Corners).Concat(u.Assembly.UnitCorners);
                    lo = Math.Min(lo, solid.Min(c => wallY - c[1]));
                    hi = Math.Max(hi, solid.Max(c => wallY - c[1]));
                }

                Check.Near("back centred: group in the middle of the depth" + tag, wallY / 2, (lo + hi) / 2, 1);
                Check.True("back centred: note" + tag, centred[0].Warnings.Any(s => s.Contains("giua chieu sau phong")), string.Join(" | ", centred[0].Warnings));
                FacingEdges(centred[0], wallY, false, out f0, out r0);
                FacingEdges(centred[2], wallY, true, out f1, out r1);
                Check.Near("back centred: rear to rear 3000" + tag, 3000, r1 - r0, 1);
            }
        }

        private static void CassetteFacingCase()
        {
            double[][] room = Rect(0, 0, 10000, 8000);
            List<PlacedUnitPose> same = UnitPlacer.Place(room, 6, W, H, 500, 1000, 0, 2);
            List<PlacedUnitPose> sameNamed = UnitPlacer.Place(room, 6, W, H, 500, 1000, 0, 2, "same");
            Check.True("same = today", same.Zip(sameNamed, (a, b) => a.X == b.X && a.Y == b.Y && a.Rotation == b.Rotation).All(x => x));
            Check.True("same: rotation 0", same.All(p => p.Rotation == 0));

            List<PlacedUnitPose> face = UnitPlacer.Place(room, 6, W, H, 500, 1000, 0, 2, "face");
            List<PlacedUnitPose> fixedGap = UnitPlacer.Place(room, 6, W, H, 500, 1000, 3000, 2);
            Check.True("face: row 0 head +y (toward row 1)", face.Take(3).All(p => SameAngle(p.Rotation, Math.PI / 2)));
            Check.True("face: row 1 head -y (toward row 0)", face.Skip(3).All(p => SameAngle(p.Rotation, 3 * Math.PI / 2)));
            Check.Near("face: 3000 mm body to body by default", H + 3000, face[3].Y - face[0].Y, 1e-6);
            Check.True("face: positions of the 3000 mm grid", face.Zip(fixedGap, (a, b) => Math.Abs(a.X - b.X) < 1e-6 && Math.Abs(a.Y - b.Y) < 1e-6).All(x => x));
            Check.True("face: default gap note", face[0].Warning.Contains("khe giua hang 3000"), face[0].Warning);
            Check.True("face: all fit", face.All(p => p.Fits));
            double[] tail0 = UnitPlacer.InsertionPoint(face[0], UnitCatalog.Cassette), tail1 = UnitPlacer.InsertionPoint(face[3], UnitCatalog.Cassette);
            Check.True("face: pipe sides away from each other", tail0[1] < face[0].Y && tail1[1] > face[3].Y);

            List<PlacedUnitPose> back = UnitPlacer.Place(room, 6, W, H, 500, 1000, 1000, 2, "back");
            Check.True("back: row 0 tail toward row 1", back.Take(3).All(p => SameAngle(p.Rotation, 3 * Math.PI / 2)));
            Check.True("back: row 1 tail toward row 0", back.Skip(3).All(p => SameAngle(p.Rotation, Math.PI / 2)));
            Check.Near("back: the set gap across is kept", H + 1000, back[3].Y - back[0].Y, 1e-6);
            Check.True("back: no default note with a set gap", !back[0].Warning.Contains("khe giua hang 3000"), back[0].Warning);
            tail0 = UnitPlacer.InsertionPoint(back[0], UnitCatalog.Cassette);
            tail1 = UnitPlacer.InsertionPoint(back[3], UnitCatalog.Cassette);
            Check.True("back: pipe sides toward each other", tail0[1] > back[0].Y && tail1[1] < back[3].Y);

            // rows along y (a tall room): the units turn along x
            List<PlacedUnitPose> tall = UnitPlacer.Place(Rect(0, 0, 8000, 10000), 6, W, H, 500, 1000, 0, 2, "face");
            Check.True("tall room: row 0 head +x", tall.Take(3).All(p => SameAngle(p.Rotation, 0)));
            Check.True("tall room: row 1 head -x", tall.Skip(3).All(p => SameAngle(p.Rotation, Math.PI)));
            Check.Near("tall room: 3000 mm body to body", W + 3000, tall[3].X - tall[0].X, 1e-6);

            // one row: facing has no effect
            List<PlacedUnitPose> oneSame = UnitPlacer.Place(Rect(0, 0, 10000, 4000), 2, W, H, 600, 0, 0, 1);
            List<PlacedUnitPose> oneFace = UnitPlacer.Place(Rect(0, 0, 10000, 4000), 2, W, H, 600, 0, 0, 1, "face");
            Check.True("one row: unchanged", oneSame.Zip(oneFace, (a, b) => a.X == b.X && a.Y == b.Y && a.Rotation == b.Rotation && a.Warning == b.Warning).All(x => x));
        }

        // ---- B1 of docs/UNIT_BACKGAP_PLAN.md: gap_back_mm

        private static void GapBackSettingsCase()
        {
            UnitSettings d = new UnitSettings();
            Check.Near("default not set", 0, d.GapBackMm);
            Check.False("not written when not set (file as before)", d.Serialize().Contains("gapback="), d.Serialize());
            Check.Near("round trip", 1800, UnitSettings.Deserialize(new UnitSettings { GapBackMm = 1800 }.Serialize()).GapBackMm);
            Check.True("written as gapback=", new UnitSettings { GapBackMm = 1800 }.Serialize().Contains("gapback=1800\n"));
            Check.Near("out of range ignored", 0, UnitSettings.Deserialize("gapback=20000").GapBackMm);
            Check.Near("bad text ignored", 0, UnitSettings.Deserialize("gapback=abc").GapBackMm);
            string error;
            Check.False("negative refused", new UnitSettings { GapBackMm = -5 }.IsValid(out error));
            Check.False("above 10000 refused", new UnitSettings { GapBackMm = 12000 }.IsValid(out error));
            Check.True("1500 valid", new UnitSettings { GapBackMm = 1500 }.IsValid(out error), error);

            AssemblyLibrary library = Library();
            Check.True("repository profiles set no gap_back_mm", library.SpacingFor("office", true).GapBackMm == null && library.SpacingFor("office", false).GapBackMm == null);
            AssemblyLibrary spaced = AssemblyLibrary.Create(library.Assemblies,
                "{\"version\":1,\"max_flex_mm\":3000,\"profiles\":{\"other\":{\"family\":\"FCU-DUCT\",\"variant\":\"1\",\"flex_mm\":1500,\"offset_mm\":500},"
                + "\"office\":{\"family\":\"FCU-DUCT\",\"variant\":\"1\",\"flex_mm\":1500,\"offset_mm\":500,\"gap_back_mm\":1200}},"
                + "\"layout\":{\"office\":{\"gap_back_mm\":900}}}");
            Check.Near("profile key read", 1200, spaced.SpacingFor("office", true).GapBackMm.Value);
            Check.Near("layout key read", 900, spaced.SpacingFor("office", false).GapBackMm.Value);

            RoomSpacing type = new RoomSpacing { GapBackMm = 1200 };
            Check.Near("default 0 (not set)", 0, UnitSpacing.Resolve(null, new UnitSettings(), null, true, false).GapBackMm);
            Check.Near("room type beats default", 1200, UnitSpacing.Resolve(null, new UnitSettings(), type, true, false).GapBackMm);
            Check.Near("project beats room type", 1500, UnitSpacing.Resolve(null, new UnitSettings { GapBackMm = 1500 }, type, true, false).GapBackMm);
            Check.Near("row beats project", 2000,
                UnitSpacing.Resolve(new RoomSpacing { GapBackMm = 2000 }, new UnitSettings { GapBackMm = 1500 }, type, true, false).GapBackMm);
            Check.Near("row 0 beats project (explicit not set)", 0,
                UnitSpacing.Resolve(new RoomSpacing { GapBackMm = 0 }, new UnitSettings { GapBackMm = 1500 }, type, true, false).GapBackMm);
            Check.Near("gap across unaffected", 450, UnitSpacing.Resolve(new RoomSpacing { GapAcrossMm = 450, GapBackMm = 2000 }, null, null, true, false).GapAcrossMm);

            Check.True("rear pairs of back: 0-1, 2-3", UnitSpacing.IsRearPair("back", 0) && !UnitSpacing.IsRearPair("back", 1) && UnitSpacing.IsRearPair("back", 2));
            Check.True("rear pairs of face: 1-2, 3-4", !UnitSpacing.IsRearPair("face", 0) && UnitSpacing.IsRearPair("face", 1) && UnitSpacing.IsRearPair("Face ", 3));
            Check.True("same has none", !UnitSpacing.HasRearPair("same", 5) && !UnitSpacing.HasRearPair(null, 5));
            Check.True("face needs three rows", !UnitSpacing.HasRearPair("face", 2) && UnitSpacing.HasRearPair("face", 3));
            Check.True("back needs two rows", !UnitSpacing.HasRearPair("back", 1) && UnitSpacing.HasRearPair("back", 2));
        }

        /// <summary>B1: the rear of a ducted unit as a distance from a wall at y = wallY, at the nearest solid part (body rear edge or rear diffuser edge).</summary>
        private static double SolidRear(DuctedPlacement unit, double wallY, bool intoRoom, out bool bodyWins)
        {
            double body = wallY - unit.Assembly.UnitCorners.Average(c => c[1]);
            double sign = intoRoom ? 1 : -1;
            Func<double[], double> s = c => sign * (wallY - c[1] - body);
            double bodyRear = unit.Assembly.UnitCorners.Min(s);
            double rear = bodyRear;
            foreach (PlacedPart p in Diffusers(unit.Assembly))
            {
                double lo = p.Corners.Min(s), hi = p.Corners.Max(s);
                if ((lo + hi) / 2 < 0)
                    rear = Math.Min(rear, lo);
            }

            bodyWins = rear == bodyRear;
            return body + sign * rear;
        }

        private static void DuctedGapBackCase()
        {
            AssemblyLibrary library = Library();
            const double wallY = 40000;
            double[][] room = Rect(0, 0, 8000, wallY);
            WallChoice north = new WallChoice { A = new[] { 8000.0, wallY }, B = new[] { 0.0, wallY }, Length = 8000, Tangent = new[] { -1.0, 0 }, Normal = new[] { 0.0, -1 } };

            // the same two kinds of sample as F1: with a diffuser behind the body (return grille) and without one (the body rear edge is the measure)
            AssemblySample withBehind = null, noBehind = null;
            UnitFamily famB = null, famN = null;
            UnitModel modB = null, modN = null;
            foreach (UnitFamily fam in new[] { UnitCatalog.VrvDucted, UnitCatalog.LocalDucted, UnitCatalog.Packaged })
                foreach (UnitModel m in fam.Models)
                    foreach (string v in new[] { "1", "2", "2c", "3", "4", "5", "6", "7", "8" })
                    {
                        AssemblyPick pick = library.Pick(fam, m, v);
                        if (pick == null || pick.Sample == null)
                            continue;
                        PlacedAssembly fl = AssemblyPlacer.Place(pick.Sample, 0, 0, 0, false, 1500, 3000);
                        double by = fl.UnitCorners.Average(c => c[1]);
                        Func<PlacedPart, double> centre = p => (p.Corners.Min(c => c[1]) + p.Corners.Max(c => c[1])) / 2;
                        if (!Diffusers(fl).Any(p => centre(p) >= by))
                            continue;
                        bool behind = Diffusers(fl).Any(p => centre(p) < by);
                        if (behind && withBehind == null) { withBehind = pick.Sample; famB = fam; modB = m; }
                        else if (!behind && noBehind == null) { noBehind = pick.Sample; famN = fam; modN = m; }
                    }

            Check.True("B1: a sample with a diffuser behind the body exists", withBehind != null);
            Check.True("B1: a sample without a diffuser behind the body exists", noBehind != null);
            foreach (int which in new[] { 0, 1 })
            {
                AssemblySample smp = which == 0 ? withBehind : noBehind;
                UnitFamily fam = which == 0 ? famB : famN;
                UnitModel model = which == 0 ? modB : modN;
                if (smp == null)
                    continue;
                string tag = which == 0 ? " (diffuser behind)" : " (no diffuser behind)";
                Func<string, double, double, double, int, int, List<DuctedPlacement>> place = (facing, wallMm, across, gapBack, count, rows) =>
                    DuctedPlacement.Place(north, fam, model, smp, count, 400, 1500, 3000, room, 0, wallMm, 0, across, rows, facing, gapBack);
                Func<List<DuctedPlacement>, List<DuctedPlacement>, bool> samePositions = (a, b) => a.Count == b.Count
                    && a.Zip(b, (x, y) => x.Origin[0] == y.Origin[0] && x.Origin[1] == y.Origin[1] && x.Pose.Rotation == y.Pose.Rotation).All(x => x);
                double f0, r0, f1, r1, f2, r2;
                bool bw0, bw1;

                // not set: exactly the F1 placement (the optional argument omitted)
                List<DuctedPlacement> old = DuctedPlacement.Place(north, fam, model, smp, 4, 400, 1500, 3000, room, 0, 1500, 0, 2500, 2, "back");
                Check.True("not set = F1" + tag, samePositions(old, place("back", 1500, 2500, 0, 4, 2)));
                Check.True("not set: same warnings" + tag, old[0].Warnings.SequenceEqual(place("back", 1500, 2500, 0, 4, 2)[0].Warnings));

                // back, two rows: rows 0-1 rear to rear at gap_back_mm, measured at the nearest solid part; row 0 front at wall_mm as F1
                List<DuctedPlacement> back = place("back", 1500, 2500, 1800, 4, 2);
                double s0 = SolidRear(back[0], wallY, false, out bw0), s1 = SolidRear(back[2], wallY, true, out bw1);
                Check.Near("back 2 rows: solid rear to solid rear = gap_back_mm" + tag, 1800, s1 - s0, 1);
                Check.Near("back 2 rows: row 0 as F1" + tag, old[0].Origin[1], back[0].Origin[1], 1e-6);
                Check.True("back 2 rows: rotations as F1" + tag, SameAngle(back[0].Pose.Rotation, old[0].Pose.Rotation) && SameAngle(back[2].Pose.Rotation, old[2].Pose.Rotation));
                if (which == 1)
                    Check.True("no diffuser behind: the body rear edge is the measure" + tag, bw0 && bw1);
                Console.WriteLine("    B1" + tag + ": rear measure at the " + (bw0 ? "body rear edge" : "rear diffuser / grille edge"));

                // back, three rows: pair 0-1 rear (gap_back_mm), pair 1-2 front (gap_across_mm at the supply diffuser edges)
                List<DuctedPlacement> back3 = place("back", 1500, 2500, 1800, 6, 3);
                s0 = SolidRear(back3[0], wallY, false, out bw0);
                s1 = SolidRear(back3[2], wallY, true, out bw1);
                FacingEdges(back3[2], wallY, true, out f1, out r1);
                FacingEdges(back3[4], wallY, false, out f2, out r2);
                Check.Near("back 3 rows: pair 0-1 at gap_back_mm" + tag, 1800, s1 - s0, 1);
                Check.Near("back 3 rows: pair 1-2 front to front at gap_across_mm" + tag, 2500, f2 - f1, 1);

                // face, three rows: pair 0-1 front (gap_across_mm), pair 1-2 rear (gap_back_mm)
                List<DuctedPlacement> face3 = place("face", -1, 2500, 1800, 6, 3);
                FacingEdges(face3[0], wallY, true, out f0, out r0);
                FacingEdges(face3[2], wallY, false, out f1, out r1);
                Check.Near("face 3 rows: pair 0-1 front to front at gap_across_mm" + tag, 2500, f1 - f0, 1);
                s1 = SolidRear(face3[2], wallY, false, out bw1);
                double s2 = SolidRear(face3[4], wallY, true, out bw0);
                Check.Near("face 3 rows: pair 1-2 at gap_back_mm" + tag, 1800, s2 - s1, 1);
                Check.Near("face 3 rows: row 0 as F1" + tag, place("face", -1, 2500, 0, 6, 3)[0].Origin[1], face3[0].Origin[1], 1e-6);

                // gap_back_mm with no gap across: rear pair at gap_back_mm, front pair at the 3000 default (with its note only when used)
                List<DuctedPlacement> backOnly = place("back", 1500, 0, 1800, 4, 2);
                s0 = SolidRear(backOnly[0], wallY, false, out bw0);
                s1 = SolidRear(backOnly[2], wallY, true, out bw1);
                Check.Near("gap across unset, back 2 rows: gap_back_mm" + tag, 1800, s1 - s0, 1);
                Check.False("gap across unset, back 2 rows: no 3000 default note" + tag, backOnly[0].Warnings.Any(w => w.Contains("khe giua hang 3000")), string.Join(" | ", backOnly[0].Warnings));
                List<DuctedPlacement> backOnly3 = place("back", 1500, 0, 1800, 6, 3);
                FacingEdges(backOnly3[2], wallY, true, out f1, out r1);
                FacingEdges(backOnly3[4], wallY, false, out f2, out r2);
                Check.Near("gap across unset, back 3 rows: front pair 3000" + tag, 3000, f2 - f1, 1);
                Check.True("gap across unset, back 3 rows: 3000 default note" + tag, backOnly3[0].Warnings.Any(w => w.Contains("khe giua hang 3000")), string.Join(" | ", backOnly3[0].Warnings));

                // no rear pair (face with two rows, same, one row): placement unchanged, a note
                List<DuctedPlacement> face2 = place("face", -1, 2500, 1800, 4, 2);
                Check.True("face 2 rows: unchanged" + tag, samePositions(face2, place("face", -1, 2500, 0, 4, 2)));
                Check.True("face 2 rows: ignored note" + tag, face2[0].Warnings.Contains(UnitSpacing.GapBackIgnoredNote), string.Join(" | ", face2[0].Warnings));
                List<DuctedPlacement> same2 = place("same", -1, 2500, 1800, 4, 2);
                Check.True("same: unchanged" + tag, samePositions(same2, place("same", -1, 2500, 0, 4, 2)));
                Check.True("same: ignored note" + tag, same2[0].Warnings.Contains(UnitSpacing.GapBackIgnoredNote));
                List<DuctedPlacement> one = place("back", -1, 0, 1800, 2, 1);
                Check.True("one row (old overload path): unchanged" + tag, samePositions(one, place("back", -1, 0, 0, 2, 1)));
                Check.True("one row: ignored note" + tag, one[0].Warnings.Contains(UnitSpacing.GapBackIgnoredNote));
            }

            // the nearest-part measure itself on one placed assembly: solidBack = min(body rear, rear diffuser edges), never behind lo
            if (withBehind != null)
            {
                PlacedAssembly flat = AssemblyPlacer.Place(withBehind, 0, 0, 0, false, 1500, 3000);
                double fr, bk, sb, lo, hi;
                DuctedPlacement.RowSides(flat, 0, 0, 0, 1, out fr, out bk, out sb, out lo, out hi);
                double bodyRear = flat.UnitCorners.Min(c => c[1]);
                Check.Near("RowSides: solid back = min(body rear, rear diffusers)", Math.Min(bodyRear, bk), sb, 1e-9);
                Check.True("RowSides: solid back not behind the solid parts", sb >= lo - 1e-9);
            }
        }

        private static void CassetteGapBackCase()
        {
            double[][] room = Rect(0, 0, 10000, 8000);
            // not set: identical to F1, warnings included
            List<PlacedUnitPose> back = UnitPlacer.Place(room, 6, W, H, 500, 1000, 1000, 2, "back");
            List<PlacedUnitPose> back0 = UnitPlacer.Place(room, 6, W, H, 500, 1000, 1000, 2, "back", 0);
            Check.True("not set = F1", back.Zip(back0, (a, b) => a.X == b.X && a.Y == b.Y && a.Rotation == b.Rotation && a.Warning == b.Warning).All(x => x));

            // back, two rows: body to body gap_back_mm (pipe sides toward each other)
            List<PlacedUnitPose> back2 = UnitPlacer.Place(room, 6, W, H, 500, 1000, 1000, 2, "back", 1500);
            Check.Near("back 2 rows: gap_back_mm body to body", H + 1500, back2[3].Y - back2[0].Y, 1e-6);
            Check.True("back 2 rows: rotations as F1", back2.Zip(back, (a, b) => a.Rotation == b.Rotation).All(x => x));
            Check.True("back 2 rows: all fit", back2.All(p => p.Fits));

            // three rows in a deeper room: back = pair 0-1 rear, 1-2 front; face = pair 0-1 front, 1-2 rear
            double[][] deep = Rect(0, 0, 12000, 11000);
            List<PlacedUnitPose> back3 = UnitPlacer.Place(deep, 6, W, H, 500, 1000, 1000, 3, "back", 1500);
            Check.Near("back 3 rows: pair 0-1 at gap_back_mm", H + 1500, back3[2].Y - back3[0].Y, 1e-6);
            Check.Near("back 3 rows: pair 1-2 at gap_across_mm", H + 1000, back3[4].Y - back3[2].Y, 1e-6);
            List<PlacedUnitPose> face3 = UnitPlacer.Place(deep, 6, W, H, 500, 1000, 1000, 3, "face", 1500);
            Check.Near("face 3 rows: pair 0-1 at gap_across_mm", H + 1000, face3[2].Y - face3[0].Y, 1e-6);
            Check.Near("face 3 rows: pair 1-2 at gap_back_mm", H + 1500, face3[4].Y - face3[2].Y, 1e-6);
            Check.True("face 3 rows: group centred", Math.Abs((face3[0].Y + face3[4].Y) / 2 - 5500) < 1e-6);

            // gap across unset: rear pair at gap_back_mm, no 3000 note when every pair is a rear pair
            List<PlacedUnitPose> backOnly = UnitPlacer.Place(room, 6, W, H, 500, 1000, 0, 2, "back", 1500);
            Check.Near("gap across unset: gap_back_mm", H + 1500, backOnly[3].Y - backOnly[0].Y, 1e-6);
            Check.False("gap across unset: no 3000 note", backOnly[0].Warning.Contains("khe giua hang 3000"), backOnly[0].Warning);
            List<PlacedUnitPose> faceOnly3 = UnitPlacer.Place(deep, 6, W, H, 500, 1000, 0, 3, "face", 1500);
            Check.Near("gap across unset, face 3 rows: front pair 3000", H + 3000, faceOnly3[2].Y - faceOnly3[0].Y, 1e-6);
            Check.True("gap across unset, face 3 rows: 3000 note", faceOnly3[0].Warning.Contains("khe giua hang 3000"), faceOnly3[0].Warning);

            // too deep for the gaps: both scaled, still at least 300
            List<PlacedUnitPose> tight = UnitPlacer.Place(Rect(0, 0, 12000, 6000), 6, W, H, 500, 1000, 2000, 3, "back", 3000);
            double g01 = tight[2].Y - tight[0].Y - H, g12 = tight[4].Y - tight[2].Y - H;
            Check.Near("tight: the gaps keep their ratio", 1.5, g01 / g12, 1e-6);
            Check.True("tight: scaled note", tight[0].Warning.Contains("khe quay lung giam con"), tight[0].Warning);

            // no rear pair: unchanged positions, a note
            List<PlacedUnitPose> face2 = UnitPlacer.Place(room, 6, W, H, 500, 1000, 1000, 2, "face", 1500);
            List<PlacedUnitPose> face2Old = UnitPlacer.Place(room, 6, W, H, 500, 1000, 1000, 2, "face");
            Check.True("face 2 rows: unchanged", face2.Zip(face2Old, (a, b) => a.X == b.X && a.Y == b.Y && a.Rotation == b.Rotation).All(x => x));
            Check.True("face 2 rows: ignored note", face2[0].Warning.Contains("gap_back_mm bo qua"), face2[0].Warning);
            List<PlacedUnitPose> same = UnitPlacer.Place(room, 6, W, H, 500, 1000, 1000, 2, "same", 1500);
            Check.True("same: ignored note", same[0].Warning.Contains("gap_back_mm bo qua"), same[0].Warning);

            // the pitch with a gap per pair
            bool fits;
            double scale;
            double[] c = UnitGrid.PitchGaps(1000, new[] { 500.0, 1500.0 }, 10000, out fits, out scale);
            Check.True("PitchGaps: fits, no scale", fits && scale == 1);
            Check.Near("PitchGaps: first gap", 1500, c[1] - c[0], 1e-9);
            Check.Near("PitchGaps: second gap", 2500, c[2] - c[1], 1e-9);
            Check.Near("PitchGaps: centred", c[0] - 500, 10000 - (c[2] + 500), 1e-9);
            c = UnitGrid.PitchGaps(1000, new[] { 400.0, 800.0 }, 3900, out fits, out scale);
            Check.True("PitchGaps: scaled to fit", fits && Math.Abs(scale - 0.75) < 1e-9);
            c = UnitGrid.PitchGaps(1000, new[] { 400.0, 800.0 }, 3300, out fits, out scale);
            Check.False("PitchGaps: below 300 -> equal spread, not fitting", fits);
        }
    }
}
