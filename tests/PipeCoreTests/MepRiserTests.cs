using System;
using System.Collections.Generic;
using HvacAiCadAddin.Ducts;
using HvacAiCadAddin.Pipes;
using HvacAiCadAddin.Risers;
using HvacAiCadAddin.Sizing;

namespace PipeCoreTests
{
    /// <summary>
    /// Step R1 of docs/MEP_RISER_PLAN.md: MepRiserCore. The expected sizes of the water and drain risers and every layout number
    /// are worked out by hand (pipe areas from the user's steel table, the 1.2 m/s small-pipe limit, the Daikin drain bands, the
    /// 100 / 50 / 0 mm gaps); the duct sizes are checked against the preset's limits, not against a copy of the sizer.
    /// </summary>
    internal static class MepRiserTests
    {
        public static void Run()
        {
            FloorsTests();
            DuctSizing();
            WaterSizing();
            DrainSizing();
            Caps();
            Layout();
            Overlap();
            TableEdit();
        }

        // docs/SIZING_TABLE_EDIT_PLAN.md: one typed text to the cells of one column on several floors (MepRiserTableEdit).
        private static void TableEdit()
        {
            Check.Case("mr table edit", () =>
            {
                List<MepRiserFloor> floors = MepRiserFloors.Create(new[] { "L1", "L2", "L3" });
                Dictionary<string, string> overrides = new Dictionary<string, string>();
                Check.Equal("mr table key", "1:2", MepRiserTableEdit.OverrideKey(1, 2));

                TableEditResult r = MepRiserTableEdit.Apply(MepRiserKind.Duct, MepRiserColumn.Height, "4200", floors, new[] { 0, 2 }, -1, overrides);
                Check.True("mr table height", r.Valid && floors[0].HeightMm == 4200 && floors[1].HeightMm == 3600 && floors[2].HeightMm == 4200);
                Check.Equal("mr table status", "Edited 2 rows, skipped 0.", r.Status());
                Check.Equal("mr table status with cells of another column", "Edited 2 rows, skipped 3.", r.Status(3));
                foreach (string bad in new[] { "", "-1", "0", "abc" })
                {
                    r = MepRiserTableEdit.Apply(MepRiserKind.Duct, MepRiserColumn.Height, bad, floors, new[] { 0, 1 }, -1, overrides);
                    Check.True("mr table height '" + bad + "' is not valid", !r.Valid && floors[0].HeightMm == 4200 && floors[1].HeightMm == 3600);
                }

                r = MepRiserTableEdit.Apply(MepRiserKind.Duct, MepRiserColumn.Height, "3000", floors, new[] { 1, 7 }, -1, overrides);
                Check.True("mr table floor out of range skipped", r.Edited.Count == 1 && r.Skipped.Count == 1 && floors[1].HeightMm == 3000);

                r = MepRiserTableEdit.Apply(MepRiserKind.Duct, MepRiserColumn.Demand, "1200", floors, new[] { 0, 1 }, -1, overrides);
                Check.True("mr table duct demand", r.Valid && floors[0].Demand == 1200 && floors[1].Demand == 1200 && floors[2].Demand == null);
                r = MepRiserTableEdit.Apply(MepRiserKind.Duct, MepRiserColumn.Demand, "", floors, new[] { 1 }, -1, overrides);
                Check.True("mr table demand empty clears", r.Valid && floors[1].Demand == null && floors[0].Demand == 1200);
                r = MepRiserTableEdit.Apply(MepRiserKind.Duct, MepRiserColumn.Demand, "abc", floors, new[] { 0 }, -1, overrides);
                Check.True("mr table demand 'abc' is not valid", !r.Valid && floors[0].Demand == 1200);
                r = MepRiserTableEdit.Apply(MepRiserKind.Water, MepRiserColumn.Demand, "300 LPM", floors, new[] { 2 }, -1, overrides);
                Check.True("mr table water demand in LPM", r.Valid && floors[2].DemandIsLpm && Math.Abs((floors[2].Demand ?? 0) - 300) < 1e-6,
                    floors[2].Demand.ToString());
                MepRiserTableEdit.Apply(MepRiserKind.Water, MepRiserColumn.Demand, "15", floors, new[] { 2 }, -1, overrides);
                Check.True("mr table water demand in kW", !floors[2].DemandIsLpm && floors[2].Demand == 15);

                r = MepRiserTableEdit.Apply(MepRiserKind.Duct, MepRiserColumn.Units, "2", floors, new[] { 0 }, -1, overrides);
                Check.True("mr table units only for drain risers", !r.Valid && floors[0].Units == 0);
                r = MepRiserTableEdit.Apply(MepRiserKind.Drain, MepRiserColumn.Units, "2", floors, new[] { 0, 1 }, -1, overrides);
                Check.True("mr table drain units", r.Valid && floors[0].Units == 2 && floors[1].Units == 2 && floors[2].Units == 0);
                r = MepRiserTableEdit.Apply(MepRiserKind.Drain, MepRiserColumn.Units, "-1", floors, new[] { 0 }, -1, overrides);
                Check.True("mr table drain units -1 is not valid", !r.Valid && floors[0].Units == 2);

                r = MepRiserTableEdit.Apply(MepRiserKind.Duct, MepRiserColumn.Size, "500x400", floors, new[] { 0, 1 }, 0, overrides);
                Check.True("mr table duct size", r.Valid && overrides.Count == 2 && overrides["0:0"] == "500x400" && overrides["0:1"] == "500x400");
                foreach (string bad in new[] { "D300", "abc", "DN80" })
                {
                    r = MepRiserTableEdit.Apply(MepRiserKind.Duct, MepRiserColumn.Size, bad, floors, new[] { 2 }, 0, overrides);
                    Check.True("mr table duct size '" + bad + "' is not valid", !r.Valid && overrides.Count == 2);
                }

                r = MepRiserTableEdit.Apply(MepRiserKind.Duct, MepRiserColumn.Size, "", floors, new[] { 0 }, 0, overrides);
                Check.True("mr table size empty = calculated", r.Valid && !overrides.ContainsKey("0:0") && overrides.ContainsKey("0:1"));
                r = MepRiserTableEdit.Apply(MepRiserKind.Water, MepRiserColumn.Size, "DN80", floors, new[] { 0, 2 }, 1, overrides);
                Check.True("mr table water size by owner", r.Valid && overrides["1:0"] == "DN80" && overrides["1:2"] == "DN80");
                r = MepRiserTableEdit.Apply(MepRiserKind.Water, MepRiserColumn.Size, "DN47", floors, new[] { 1 }, 1, overrides);
                Check.True("mr table water DN47 is not valid", !r.Valid && !overrides.ContainsKey("1:1"));
                r = MepRiserTableEdit.Apply(MepRiserKind.Drain, MepRiserColumn.Size, "D34", floors, new[] { 1 }, 2, overrides);
                Check.True("mr table drain D34", r.Valid && overrides["2:1"] == "D34");
                r = MepRiserTableEdit.Apply(MepRiserKind.Drain, MepRiserColumn.Size, "D35", floors, new[] { 1 }, 2, overrides);
                Check.True("mr table drain D35 is not valid", !r.Valid && overrides["2:1"] == "D34");
            });
        }

        private static MepRiserFloor Floor(string name, double? demand)
        {
            return new MepRiserFloor { Name = name, Demand = demand };
        }

        private static List<MepRiserFloor> Floors(params double?[] demands)
        {
            List<MepRiserFloor> floors = new List<MepRiserFloor>();
            for (int i = 0; i < demands.Length; i++)
                floors.Add(Floor("F" + (i + 1), demands[i]));
            return floors;
        }

        // ---- 1. floors -----------------------------------------------------------------------------------------------------

        private static void FloorsTests()
        {
            Check.Case("mr floors", () =>
            {
                List<MepRiserFloor> floors = MepRiserFloors.Create(new[] { "L3", "L2", "L1" });
                Check.Equal("mr three floors", 3, floors.Count);
                Check.Near("mr default height 3600", 3600, floors[0].HeightMm);
                Check.Near("mr total 3 x 3600", 10800, MepRiserFloors.TotalLength(floors));
                floors[1].HeightMm = 4200;
                Check.Near("mr override raises the total", 11400, MepRiserFloors.TotalLength(floors));
                Check.Near("mr override height used", 4200, MepRiserFloors.EffectiveHeight(floors[1]));
                Check.Equal("mr farthest floor first", "L3", floors[0].Name);

                List<MepRiserFloor> custom = MepRiserFloors.Create(new[] { "A", "B" }, 3000);
                Check.Near("mr create with a height", 6000, MepRiserFloors.TotalLength(custom));

                floors[2].HeightMm = 0;
                Check.Near("mr zero height falls back to 3600", 3600, MepRiserFloors.EffectiveHeight(floors[2]));
                Check.Equal("mr the zero height is warned", 1, MepRiserFloors.Validate(floors).Count);
                floors[2].HeightMm = -5;
                Check.Near("mr negative height falls back", 3600, MepRiserFloors.EffectiveHeight(floors[2]));

                List<MepRiserFloor> twice = MepRiserFloors.Create(new[] { "L1", "l1" });
                twice[0].Demand = -3;
                List<string> warnings = MepRiserFloors.Validate(twice);
                Check.Equal("mr duplicate name and negative demand warned", 2, warnings.Count);
                Check.Contains("mr duplicate text", string.Join("|", warnings), "dùng hai lần");

                // Segment lengths per floor follow the heights.
                MepRiserSizing sizing = MepRiserSizer.SizeDuct(floors, DuctSizingSettings.ForPreset(DuctPreset.Supply));
                Check.Near("mr segment 0 length", 3600, sizing.Segments[0].LengthMm);
                Check.Near("mr segment 1 length", 4200, sizing.Segments[1].LengthMm);
                Check.Near("mr segment 2 length (fallback)", 3600, sizing.Segments[2].LengthMm);
                Check.Near("mr sizing total", 11400, sizing.TotalLengthMm);

                MepRiserSizing none = MepRiserSizer.SizeDuct(new List<MepRiserFloor>(), DuctSizingSettings.ForPreset(DuctPreset.Supply));
                Check.Equal("mr no floors, no segments", 0, none.Segments.Count);
                Check.Contains("mr no floors warned", string.Join("|", none.Warnings), "Chưa có tầng");
            });
        }

        // ---- 2 + 3. duct ---------------------------------------------------------------------------------------------------

        private static void DuctSizing()
        {
            Check.Case("mr duct cumulative and sizes", () =>
            {
                DuctSizingSettings supply = DuctSizingSettings.ForPreset(DuctPreset.Supply);   // 7 m/s, 0.8 Pa/m
                // Farthest floor first; floor 3 has no demand; floor 4 has no reading at all.
                List<MepRiserFloor> floors = Floors(1000, 1500, 0, 2000, null);
                MepRiserSizing sizing = MepRiserSizer.SizeDuct(floors, supply);
                double[] cumulative = { 1000, 2500, 2500, 4500, 4500 };
                Check.Equal("mr duct segments", 5, sizing.Segments.Count);
                Check.Equal("mr duct system", RiserSystem.Duct, sizing.System);
                double lastArea = 0;
                for (int k = 0; k < 5; k++)
                {
                    MepRiserSegment segment = sizing.Segments[k];
                    Check.Near("mr duct cumulative " + k, cumulative[k], segment.Cumulative);
                    Check.Near("mr duct flow m3/s " + k, cumulative[k] / 3600.0, segment.Duct.FlowM3s, 1e-12);
                    Check.True("mr duct velocity under 7 m/s " + k, segment.Duct.Velocity <= 7.0 + 1e-9, segment.Duct.Velocity.ToString());
                    Check.True("mr duct friction under 0.8 Pa/m " + k, segment.Duct.PaPerM <= 0.8 + 1e-9, segment.Duct.PaPerM.ToString());
                    Check.True("mr duct main role " + k, segment.Duct.Role == FlowRole.Main);
                    Check.True("mr duct never smaller toward the source " + k, segment.Duct.AreaM2 >= lastArea - 1e-12);
                    Check.Near("mr duct width on the 50 grid " + k, 0, segment.Width % 50.0);
                    Check.Near("mr duct footprint width " + k, segment.Duct.Width, segment.Width);
                    Check.Near("mr duct footprint depth " + k, segment.Duct.Height, segment.Depth);
                    Check.True("mr duct size text " + k, segment.SizeText == segment.Width.ToString("0") + "x" + segment.Depth.ToString("0"));
                    Check.True("mr duct rectangular " + k, !segment.IsCircle);
                    lastArea = segment.Duct.AreaM2;
                }

                Check.Near("mr duct own demand", 1500, sizing.Segments[1].Demand);
                Check.Near("mr duct missing reading counts as 0", 0, sizing.Segments[4].Demand);
                Check.Near("mr duct zero floor keeps the size", sizing.Segments[1].Duct.AreaM2, sizing.Segments[2].Duct.AreaM2, 1e-12);
                Check.Equal("mr duct lengths", 3600.0, sizing.Segments[3].LengthMm);

                // The return preset has the lower R: never a smaller section than supply for the same flow.
                MepRiserSizing ret = MepRiserSizer.SizeDuct(floors, DuctSizingSettings.ForPreset(DuctPreset.Return));
                Check.True("mr return section not smaller", ret.Segments[4].Duct.AreaM2 >= sizing.Segments[4].Duct.AreaM2 - 1e-12);
                Check.True("mr return friction under 0.65", ret.Segments[4].Duct.PaPerM <= 0.65 + 1e-9);

                // The largest footprint is the biggest side of each kind (the segment nearest the source).
                RiserFootprint largest = sizing.LargestFootprint("SA");
                Check.Equal("mr largest name", "SA", largest.Name);
                Check.Near("mr largest width", sizing.Segments[4].Width, largest.Width);
                Check.Near("mr largest depth", sizing.Segments[4].Depth, largest.Depth);
                Check.False("mr largest is a rectangle", largest.IsCircle);
            });

            Check.Case("mr duct zero demand everywhere", () =>
            {
                MepRiserSizing sizing = MepRiserSizer.SizeDuct(Floors(0, 0), DuctSizingSettings.ForPreset(DuctPreset.Supply));
                Check.Equal("mr zero demand smallest size 0", "150x150", sizing.Segments[0].SizeText);
                Check.Equal("mr zero demand smallest size 1", "150x150", sizing.Segments[1].SizeText);
                Check.Contains("mr zero demand segment warning", sizing.Segments[0].Warning, "chưa có nhu cầu");
                Check.Equal("mr zero demand warnings", 2, sizing.Warnings.Count);
                Check.Contains("mr zero demand warning names the floor", sizing.Warnings[0], "Tầng F1");

                // A zero floor in front of real demand: the first segment warns, the next does not.
                MepRiserSizing front = MepRiserSizer.SizeDuct(Floors(0, 1200), DuctSizingSettings.ForPreset(DuctPreset.Supply));
                Check.Contains("mr empty far floor warns", front.Segments[0].Warning, "chưa có nhu cầu");
                Check.Equal("mr next floor has demand", "", front.Segments[1].Warning);
            });

            Check.Case("mr duct round", () =>
            {
                DuctSizingSettings round = DuctSizingSettings.ForPreset(DuctPreset.Supply);
                round.Round = true;
                MepRiserSizing sizing = MepRiserSizer.SizeDuct(Floors(800, 800), round);
                MepRiserSegment last = sizing.Segments[1];
                Check.True("mr round circle", last.IsCircle);
                Check.True("mr round diameter on the series", Array.IndexOf(DuctSizer.RoundSeries, last.Diameter) >= 0);
                Check.Equal("mr round text", "Ø" + last.Diameter.ToString("0"), last.SizeText);
                Check.True("mr round largest is a circle", sizing.LargestFootprint("SA").IsCircle);
                Check.Near("mr round largest diameter", last.Diameter, sizing.LargestFootprint("SA").Diameter);
            });
        }

        // ---- 2 + 3. water --------------------------------------------------------------------------------------------------

        private static void WaterSizing()
        {
            Check.Case("mr water kW", () =>
            {
                // Chilled water, delta T 5 K: 0.1718 m3/h per kW. 10 kW = 0.000477 m3/s: DN20 (inside 21.45 mm) is 1.32 m/s, over
                // 1.2, so DN25 (27.1 mm, 0.83 m/s). 30 kW = 0.001432 m3/s: DN32 (35.8 mm) 1.42 m/s, DN40 (41.7 mm) 1.05 m/s.
                // 60 kW = 0.002861 m3/s: DN50 (52.7 mm) 1.31 m/s, DN65 (68.4 mm) 0.78 m/s.
                WaterSizingSettings settings = new WaterSizingSettings();
                List<MepRiserFloor> floors = Floors(10, 20, 0, 30);
                MepRiserSizing sizing = MepRiserSizer.SizeWater(floors, settings);
                Check.Equal("mr water system", RiserSystem.ChilledWater, sizing.System);
                double[] kw = { 10, 30, 30, 60 };
                string[] size = { "DN25", "DN40", "DN40", "DN65" };
                double[] outside = { 33.5, 48.1, 48.1, 75.6 };
                for (int k = 0; k < 4; k++)
                {
                    MepRiserSegment segment = sizing.Segments[k];
                    Check.Near("mr water cumulative kW " + k, kw[k], segment.Cumulative);
                    Check.Equal("mr water size " + k, size[k], segment.SizeText);
                    Check.Near("mr water outside diameter " + k, outside[k], segment.Diameter);
                    Check.True("mr water circle " + k, segment.IsCircle && segment.Width == segment.Diameter && segment.Depth == segment.Diameter);
                    Check.Equal("mr water no warning " + k, "", segment.Warning);
                }

                double perKw = 3600.0 / (FluidProps.Water.Density * 4.192 * 5.0);
                Check.Near("mr water cumulative LPM", 60 * perKw / 0.06, sizing.Segments[3].CumulativeLpm, 1e-9);
                Check.Near("mr water 0.1718 m3/h per kW", 0.1718, perKw, 1e-3);

                // The largest footprint is the biggest outside diameter.
                RiserFootprint largest = sizing.LargestFootprint("CHWS");
                Check.True("mr water largest circle", largest.IsCircle);
                Check.Near("mr water largest diameter", 75.6, largest.Diameter);
            });

            Check.Case("mr water LPM and condenser", () =>
            {
                // 100 LPM is a real flow of 6.0 m3/h: the thermal factor of condenser water must not change it.
                List<MepRiserFloor> floors = Floors(100, 0);
                floors[0].DemandIsLpm = true;
                MepRiserSizing chilled = MepRiserSizer.SizeWater(floors, new WaterSizingSettings());
                Check.Near("mr water LPM is 6 m3/h", 6.0, chilled.Segments[0].Water.FlowM3h, 1e-9);
                Check.Near("mr water LPM back to 100", 100, chilled.Segments[0].CumulativeLpm, 1e-9);
                Check.Near("mr water LPM carried up", 6.0, chilled.Segments[1].Water.FlowM3h, 1e-9);

                WaterSizingSettings condenser = new WaterSizingSettings { Service = WaterService.Condenser };
                MepRiserSizing cw = MepRiserSizer.SizeWater(floors, condenser);
                Check.Equal("mr condenser system", RiserSystem.CondenserWater, cw.System);
                Check.Near("mr condenser LPM is still 6 m3/h", 6.0, cw.Segments[0].Water.FlowM3h, 1e-9);

                // kW on a condenser circuit: kW (1 + 1/5) of heat, so 1.2 times the chilled flow.
                MepRiserSizing kwChilled = MepRiserSizer.SizeWater(Floors(50), new WaterSizingSettings());
                MepRiserSizing kwCondenser = MepRiserSizer.SizeWater(Floors(50), condenser);
                Check.Near("mr condenser kW flow is 1.2 x", 1.2 * kwChilled.Segments[0].Water.FlowM3h, kwCondenser.Segments[0].Water.FlowM3h, 1e-9);
            });

            Check.Case("mr water zero demand and limits", () =>
            {
                MepRiserSizing zero = MepRiserSizer.SizeWater(Floors(0, 0), new WaterSizingSettings());
                Check.Equal("mr water zero demand uses DN20", "DN20", zero.Segments[0].SizeText);
                Check.Contains("mr water zero demand warns", zero.Segments[0].Warning, "chưa có nhu cầu");

                MepRiserSizing huge = MepRiserSizer.SizeWater(Floors(500000), new WaterSizingSettings());
                Check.Equal("mr water over the table", "DN600", huge.Segments[0].SizeText);
                Check.Contains("mr water over the table warns", huge.Segments[0].Warning, "vượt cỡ ống lớn nhất");
            });
        }

        // ---- 2. drain ------------------------------------------------------------------------------------------------------

        private static void DrainSizing()
        {
            Check.Case("mr drain", () =>
            {
                // Daikin bands at 1/100 and 0.71 L/h per kW: a single unit is D27; up to 120 kW D34; up to 245 kW D48; up to 900 kW D90 (extrapolated).
                List<MepRiserFloor> floors = Floors(2.8, 8.4, 0, 200, 300);
                floors[0].Units = 1;
                floors[1].Units = 3;
                floors[3].Units = 40;
                floors[4].Units = 50;
                MepRiserSizing sizing = MepRiserSizer.SizeDrain(floors, DrainSlope.OneIn100, 0.71);
                Check.Equal("mr drain system", RiserSystem.Drain, sizing.System);
                double[] kw = { 2.8, 11.2, 11.2, 211.2, 511.2 };
                int[] units = { 1, 4, 4, 44, 94 };
                int[] size = { 27, 34, 34, 48, 90 };
                for (int k = 0; k < 5; k++)
                {
                    Check.Near("mr drain kW " + k, kw[k], sizing.Segments[k].Cumulative, 1e-9);
                    Check.Equal("mr drain units " + k, units[k], sizing.Segments[k].CumulativeUnits);
                    Check.Equal("mr drain size " + k, size[k], sizing.Segments[k].DrainSize);
                    Check.Near("mr drain diameter " + k, size[k], sizing.Segments[k].Diameter);
                    Check.True("mr drain circle " + k, sizing.Segments[k].IsCircle);
                }

                Check.Equal("mr drain text", "D34", sizing.Segments[1].SizeText);
                Check.Equal("mr drain no warning below D90", "", sizing.Segments[3].Warning);
                Check.Contains("mr drain D90 is extrapolated", sizing.Segments[4].Warning, "ngoại suy");

                // A floor with kW but no unit count counts one unit.
                MepRiserSizing one = MepRiserSizer.SizeDrain(Floors(2.8), DrainSlope.OneIn100, 0.71);
                Check.Equal("mr drain one unit assumed", 1, one.Segments[0].CumulativeUnits);
                Check.Equal("mr drain one unit D27", 27, one.Segments[0].DrainSize);

                // Zero demand: no unit, the smallest size and a warning.
                MepRiserSizing zero = MepRiserSizer.SizeDrain(Floors(0), DrainSlope.OneIn100, 0.71);
                Check.Equal("mr drain zero demand D27", 27, zero.Segments[0].DrainSize);
                Check.Contains("mr drain zero demand warns", zero.Segments[0].Warning, "chưa có nhu cầu");

                // The condensate factor and the slope move the bands: 70 kW over 4 units.
                List<MepRiserFloor> four = Floors(70);
                four[0].Units = 4;
                Check.Equal("mr drain 70 kW is D34", 34, MepRiserSizer.SizeDrain(four, DrainSlope.OneIn100, 0.71).Segments[0].DrainSize);
                Check.Equal("mr drain doubled factor halves the limits", 48, MepRiserSizer.SizeDrain(four, DrainSlope.OneIn100, 1.42).Segments[0].DrainSize);
                List<MepRiserFloor> five = Floors(150);
                five[0].Units = 5;
                Check.Equal("mr drain 150 kW at 1/100", 48, MepRiserSizer.SizeDrain(five, DrainSlope.OneIn100, 0.71).Segments[0].DrainSize);
                Check.Equal("mr drain 150 kW at 1/50", 34, MepRiserSizer.SizeDrain(five, DrainSlope.OneIn50, 0.71).Segments[0].DrainSize);
            });
        }

        // ---- 3. the shaft cap on the duct sides ----------------------------------------------------------------------------

        private static RiserShaft Shaft(double width, double depth)
        {
            return new RiserShaft { Width = width, Depth = depth };
        }

        private static void Caps()
        {
            Check.Case("mr duct cap", () =>
            {
                // 1000 x 600 shaft: 50 mm off the two near walls leaves 950 x 550.
                DuctSideCap one = MepRiserLayout.DuctCap(Shaft(1000, 600), 1);
                Check.Near("mr cap one width", 950, one.MaxWidth);
                Check.Near("mr cap one height", 550, one.MaxHeight);
                Check.Equal("mr cap one no warning", "", one.Warning);

                // A pair: across the short side each gets (550 - 50) / 2 = 250 (950 x 250 = 237500); along the long side
                // (950 - 50) / 2 = 450 (450 x 550 = 247500) is more.
                DuctSideCap pair = MepRiserLayout.DuctCap(Shaft(1000, 600), 2);
                Check.Near("mr cap pair width (the longer side of the 450 x 550 cell)", 550, pair.MaxWidth);
                Check.Near("mr cap pair height (the shorter side of the cell)", 450, pair.MaxHeight);
                // The same shaft turned: the cap does not care which wall is called width.
                DuctSideCap turned = MepRiserLayout.DuctCap(Shaft(600, 1000), 2);
                Check.Near("mr cap pair width turned", 550, turned.MaxWidth);
                Check.Near("mr cap pair height turned", 450, turned.MaxHeight);

                DuctSideCap open = MepRiserLayout.DuctCap(null, 2);
                Check.True("mr cap no shaft is no cap", double.IsPositiveInfinity(open.MaxWidth) && double.IsPositiveInfinity(open.MaxHeight));
                Check.True("mr cap open shaft is no cap", double.IsPositiveInfinity(MepRiserLayout.DuctCap(RiserShaft.Open(0, 0, 0, false), 1).MaxHeight));

                DuctSideCap tiny = MepRiserLayout.DuctCap(Shaft(100, 80), 1);
                Check.Near("mr cap too small height", 0, tiny.MaxHeight);
                Check.Contains("mr cap too small warns", tiny.Warning, "quá nhỏ");
            });

            Check.Case("mr a capped pair fits the shaft it was capped for", () =>
            {
                // 1000 x 600: the pair stands along the long wall, each duct gets a 450 x 550 cell, so its sides are limited to 550 / 450.
                RiserShaft shaft = Shaft(1000, 600);
                DuctSizingSettings supply = DuctSizingSettings.ForPreset(DuctPreset.Supply);
                DuctSideCap cap = MepRiserLayout.ApplyDuctCap(supply, shaft, 2);
                Check.Near("mr pair cap long side", 550, supply.MaxWidth.Value);
                Check.Near("mr pair cap short side", 450, supply.MaxHeight.Value);
                Check.Equal("mr pair cap no warning", "", cap.Warning);
                DuctSizingSettings ret = DuctSizingSettings.ForPreset(DuctPreset.Return);
                MepRiserLayout.ApplyDuctCap(ret, shaft, 2);
                MepRiserSizing sa = MepRiserSizer.SizeDuct(Floors(2400, 1200), supply);
                MepRiserSizing ra = MepRiserSizer.SizeDuct(Floors(2400, 1200), ret);
                RiserFit fit = MepRiserLayout.Place(RiserSystem.Duct, new[] { sa.LargestFootprint("SA"), ra.LargestFootprint("RA") }, shaft, null, null);
                Check.True("mr capped pair fits", fit.Fits, fit.Reason);
                foreach (MepRiserSegment segment in sa.Segments)
                {
                    Check.True("mr capped pair long side", segment.Width <= 550 + 1e-9, segment.Width.ToString());
                    Check.True("mr capped pair short side", segment.Depth <= 450 + 1e-9, segment.Depth.ToString());
                }
            });

            Check.Case("mr cap limits the duct sides", () =>
            {
                List<MepRiserFloor> floors = Floors(3000, 3000);
                // 1000 x 500 shaft: 950 x 450 for one duct.
                DuctSizingSettings capped = DuctSizingSettings.ForPreset(DuctPreset.Supply);
                MepRiserLayout.ApplyDuctCap(capped, Shaft(1000, 500), 1);
                Check.Near("mr applied max height", 450, capped.MaxHeight.Value);
                Check.Near("mr applied max width", 950, capped.MaxWidth.Value);
                MepRiserSizing sizing = MepRiserSizer.SizeDuct(floors, capped);
                foreach (MepRiserSegment segment in sizing.Segments)
                {
                    Check.True("mr capped height within the cap", segment.Depth <= 450 + 1e-9, segment.Depth.ToString());
                    Check.True("mr capped width within the cap", segment.Width <= 950 + 1e-9, segment.Width.ToString());
                    Check.True("mr capped velocity still met", segment.Duct.Velocity <= 7.0 + 1e-9);
                }

                RiserFit fit = MepRiserLayout.Place(RiserSystem.Duct, new[] { sizing.LargestFootprint("SA") }, Shaft(1000, 500), null, null);
                Check.True("mr capped duct fits the shaft it was capped for", fit.Fits, fit.Reason);

                // A user limit that is tighter than the shaft is kept; the cap never lowers it below the smallest size.
                DuctSizingSettings own = DuctSizingSettings.ForPreset(DuctPreset.Supply);
                own.MaxHeight = 300;
                MepRiserLayout.ApplyDuctCap(own, Shaft(1000, 500), 1);
                Check.Near("mr own tighter height kept", 300, own.MaxHeight.Value);
                DuctSizingSettings tiny = DuctSizingSettings.ForPreset(DuctPreset.Supply);
                MepRiserLayout.ApplyDuctCap(tiny, Shaft(150, 100), 1);
                Check.Near("mr cap clamped to the smallest size", 150, tiny.MaxHeight.Value);

                // A shaft too small for the flow: the sizer says no size meets the target, and the layout then says it does not fit.
                DuctSizingSettings narrow = DuctSizingSettings.ForPreset(DuctPreset.Supply);
                MepRiserLayout.ApplyDuctCap(narrow, Shaft(600, 350), 1);
                MepRiserSizing small = MepRiserSizer.SizeDuct(Floors(6000), narrow);
                Check.Contains("mr too small shaft warns on the size", small.Segments[0].Warning, "không có cỡ nào");
                Check.True("mr the NoFit flag is set", small.Segments[0].Duct.Has(DuctSizeFlags.NoFit));
                Check.True("mr the NoFit size is still inside the cap", small.Segments[0].Depth <= 300 + 1e-9);

                // No shaft: no cap at all.
                DuctSizingSettings none = DuctSizingSettings.ForPreset(DuctPreset.Supply);
                MepRiserLayout.ApplyDuctCap(none, null, 2);
                Check.True("mr no shaft leaves the limits", !none.MaxHeight.HasValue && !none.MaxWidth.HasValue);
            });
        }

        // ---- 4. layout and fit ---------------------------------------------------------------------------------------------

        private static void Layout()
        {
            Check.Case("mr gaps", () =>
            {
                Check.Near("mr gap duct", 50, RiserGaps.Of(RiserSystem.Duct));
                Check.Near("mr gap drain", 50, RiserGaps.Of(RiserSystem.Drain));
                Check.Near("mr gap refrigerant", 0, RiserGaps.Of(RiserSystem.Refrigerant));
                Check.Near("mr gap chilled", 100, RiserGaps.Of(RiserSystem.ChilledWater));
                Check.Near("mr gap condenser", 100, RiserGaps.Of(RiserSystem.CondenserWater));
                Check.Near("mr gap hot", 100, RiserGaps.Of(RiserSystem.HotWater));
            });

            Check.Case("mr refrigerant c-sec pair touches", () =>
            {
                double gx, lx;
                MepRiserLayout.RefrigPair(15.9, 9.5, 1000, 2000, out gx, out lx);
                Check.Near("mr pair centre distance = sum of radii", (15.9 + 9.5) / 2.0, lx - gx, 1e-9);
                Check.True("mr pair gas on the left", gx < lx);
                Check.Near("mr pair centred", 1000, (gx - 15.9 / 2.0 + lx + 9.5 / 2.0) / 2.0, 1e-9);
                Check.Near("mr pair gas centre", 1000 - (15.9 + 9.5) / 2.0 + 15.9 / 2.0, gx, 1e-9);
            });

            Check.Case("mr wall clearances", () =>
            {
                // User decision 02/12: 50 mm for duct, drain and refrigerant, 100 mm for the water pipes.
                Check.Near("mr wall duct", 50, RiserGaps.WallOf(RiserSystem.Duct));
                Check.Near("mr wall drain", 50, RiserGaps.WallOf(RiserSystem.Drain));
                Check.Near("mr wall refrigerant", 50, RiserGaps.WallOf(RiserSystem.Refrigerant));
                Check.Near("mr wall chilled", 100, RiserGaps.WallOf(RiserSystem.ChilledWater));
                Check.Near("mr wall condenser", 100, RiserGaps.WallOf(RiserSystem.CondenserWater));
                Check.Near("mr wall hot", 100, RiserGaps.WallOf(RiserSystem.HotWater));

                // One 600 x 300 duct in an open shaft at (1000, 2000), u along +X: the duct's near corner stands 50 mm off both walls,
                // and REC-UP (fixed corner (-100, 100) from its base, Distance2 grows toward -X, Distance1 toward -Y) is inserted at
                // the corner moved 100 mm back along the width and 100 mm in along the depth.
                RiserFit one = MepRiserLayout.Place(RiserSystem.Duct, new[] { RiserFootprint.Rect("SA", 600, 300) },
                    RiserShaft.Open(1000, 2000, 0, false), null, null);
                RiserFootprint box = one.Placements[0].Footprint;
                Check.Near("mr duct near wall u", 50, box.CenterX - 1000 - box.Width / 2);
                Check.Near("mr duct near wall v", 50, box.CenterY - 2000 - box.Depth / 2);
                Check.Near("mr REC-UP base x", 950, one.Placements[0].BaseX);
                Check.Near("mr REC-UP base y", 2150, one.Placements[0].BaseY);
                // The block's fixed corner is its base moved (-100, +100) in the block's frame, which is turned 180 degrees here:
                // the base moved (+100, -100) in the world is the duct's near corner.
                Check.Near("mr REC-UP corner x", 1050, one.Placements[0].BaseX + 100);
                Check.Near("mr REC-UP corner y", 2050, one.Placements[0].BaseY - 100);
            });

            Check.Case("mr duct pair fits", () =>
            {
                // 600 x 300 + 500 x 300 in 1500 x 800: side by side along the width needs 50 + 600 + 50 + 500 = 1200 by 50 + 300 = 350
                // (420000 mm2, the smallest box of the eight arrangements; stacked along the depth it is 650 x 700 = 455000).
                RiserFootprint[] pair = { RiserFootprint.Rect("SA", 600, 300), RiserFootprint.Rect("RA", 500, 300) };
                RiserFit fit = MepRiserLayout.Place(RiserSystem.Duct, pair, Shaft(1500, 800), null, null);
                Check.True("mr pair fits", fit.Fits, fit.Reason);
                Check.Contains("mr pair fit reason", fit.Reason, "Vừa hố kỹ thuật");
                Check.True("mr pair along the width", fit.AlongWidth);
                Check.Near("mr pair needs width", 1200, fit.NeededWidth);
                Check.Near("mr pair needs depth", 350, fit.NeededDepth);
                Check.Equal("mr pair placements", 2, fit.Placements.Count);
                RiserPlacement a = fit.Placements[0];
                RiserPlacement b = fit.Placements[1];
                Check.False("mr first not swapped", a.Swapped);
                Check.Near("mr first base u (near corner 50 less the block offset 100)", -50, a.BaseU);
                Check.Near("mr first base v (near corner 50 plus the block offset 100)", 150, a.BaseV);
                Check.Near("mr first centre u", 350, a.LocalU);
                Check.Near("mr first centre v", 200, a.LocalV);
                Check.Near("mr second base u", 600, b.BaseU);
                Check.Near("mr second base v", 150, b.BaseV);
                Check.Near("mr second centre u", 950, b.LocalU);
                Check.Near("mr second centre v", 200, b.LocalV);
                Check.Near("mr the pair edge to edge gap is 50", 50,
                    (b.LocalU - b.Footprint.Width / 2) - (a.LocalU + a.Footprint.Width / 2));
                Check.Equal("mr names kept", "RA", b.Footprint.Name);
                Check.False("mr placed pair does not overlap itself", RiserOverlap.Intersects(a.Footprint, b.Footprint));

                // The shaft in the drawing: origin (1000, 2000), u along +Y (angle 90), v along -X.
                RiserShaft turned = new RiserShaft { OriginX = 1000, OriginY = 2000, AngleDeg = 90, Width = 1500, Depth = 800 };
                RiserFit world = MepRiserLayout.Place(RiserSystem.Duct, pair, turned, null, null);
                Check.Near("mr turned first centre x", 800, world.Placements[0].Footprint.CenterX);
                Check.Near("mr turned first centre y", 2350, world.Placements[0].Footprint.CenterY);
                Check.Near("mr turned second base x", 850, world.Placements[1].BaseX);
                Check.Near("mr turned second base y", 2600, world.Placements[1].BaseY);
                Check.Near("mr turned footprint direction", 90, world.Placements[0].Footprint.AngleDeg);
                Check.Near("mr turned first base x", 850, world.Placements[0].BaseX);
                Check.Near("mr turned first base y", 1950, world.Placements[0].BaseY);
                turned.FlipV = true;
                RiserFit flipped = MepRiserLayout.Place(RiserSystem.Duct, pair, turned, null, null);
                Check.Near("mr flipped first centre x", 1200, flipped.Placements[0].Footprint.CenterX);
                Check.Near("mr flipped first centre y", 2350, flipped.Placements[0].Footprint.CenterY);

                // A gap override.
                RiserFit tight = MepRiserLayout.Place(RiserSystem.Duct, pair, Shaft(1500, 800), 0.0, null);
                Check.Near("mr gap override", 1150, tight.NeededWidth);
            });

            Check.Case("mr duct pair does not fit", () =>
            {
                RiserFootprint[] pair = { RiserFootprint.Rect("SA", 600, 300), RiserFootprint.Rect("RA", 500, 300) };
                RiserFit fit = MepRiserLayout.Place(RiserSystem.Duct, pair, Shaft(1000, 500), null, null);
                Check.False("mr pair does not fit", fit.Fits);
                Check.Contains("mr no fit reason", fit.Reason, "không vừa");
                Check.Contains("mr no fit reason names the shaft", fit.Reason, "1000 x 500");
                Check.Equal("mr no fit still has placements", 2, fit.Placements.Count);

                // A single duct of the same size does fit (50 + 600 = 650 by 350): the pair is what is too big.
                Check.True("mr one duct fits", MepRiserLayout.Place(RiserSystem.Duct, new[] { pair[0] }, Shaft(1000, 500), null, null).Fits);
                // Exactly the room needed fits (no rounding trouble).
                Check.True("mr exact room fits", MepRiserLayout.Place(RiserSystem.Duct, pair, Shaft(1200, 350), null, null).Fits);
                Check.False("mr one mm short does not fit", MepRiserLayout.Place(RiserSystem.Duct, pair, Shaft(1200, 349), null, null).Fits);

                RiserFit bad = MepRiserLayout.Place(RiserSystem.Duct, pair, Shaft(0, 500), null, null);
                Check.False("mr invalid shaft does not fit", bad.Fits);
                Check.Contains("mr invalid shaft reason", bad.Reason, "không hợp lệ");
            });

            Check.Case("mr turns a rectangle to fit", () =>
            {
                RiserFootprint[] one = { RiserFootprint.Rect("SA", 800, 200) };
                RiserFit fit = MepRiserLayout.Place(RiserSystem.Duct, one, Shaft(400, 1000), null, null);
                Check.True("mr turned fits", fit.Fits, fit.Reason);
                Check.True("mr turned flag", fit.Placements[0].Swapped);
                Check.Near("mr turned footprint width", 200, fit.Placements[0].Footprint.Width);
                Check.Near("mr turned footprint depth", 800, fit.Placements[0].Footprint.Depth);
                Check.Near("mr turned base u", -50, fit.Placements[0].BaseU);
                Check.Near("mr turned base v", 150, fit.Placements[0].BaseV);
            });

            Check.Case("mr no shaft", () =>
            {
                RiserFootprint[] pair = { RiserFootprint.Rect("SA", 600, 300), RiserFootprint.Rect("RA", 500, 300) };
                RiserFit fit = MepRiserLayout.Place(RiserSystem.Duct, pair, null, null, null);
                Check.True("mr no shaft always fits", fit.Fits);
                Check.Contains("mr no shaft says so", fit.Reason, "Không giới hạn");
                Check.Near("mr no shaft first base", -50, fit.Placements[0].BaseX);
                Check.Near("mr no shaft first base y", 150, fit.Placements[0].BaseY);
                Check.Near("mr no shaft second base", 600, fit.Placements[1].BaseX);
                Check.Near("mr no shaft same row", 150, fit.Placements[1].BaseY);

                RiserFit picked = MepRiserLayout.Place(RiserSystem.Duct, pair, RiserShaft.Open(10, 20, 0, false), null, null);
                Check.True("mr open shaft fits", picked.Fits);
                Check.Near("mr open shaft base x", -40, picked.Placements[0].BaseX);
                Check.Near("mr open shaft base y", 170, picked.Placements[0].BaseY);
                Check.Near("mr open shaft second base x", 610, picked.Placements[1].BaseX);
            });

            Check.Case("mr pipes pair", () =>
            {
                // Refrigerant: gap 0 and 50 mm wall clearance, so two 22 mm pipes touch and fill 94 x 72 exactly.
                RiserFootprint[] gas = { RiserFootprint.Circle("GAS", 22), RiserFootprint.Circle("LIQ", 22) };
                RiserFit refrig = MepRiserLayout.Place(RiserSystem.Refrigerant, gas, Shaft(94, 72), null, null);
                Check.True("mr refrigerant fits exactly", refrig.Fits, refrig.Reason);
                Check.Near("mr refrigerant first centre", 61, refrig.Placements[0].LocalU);
                Check.Near("mr refrigerant second centre", 83, refrig.Placements[1].LocalU);
                Check.Near("mr refrigerant circle base is the centre u", 83, refrig.Placements[1].BaseU);
                Check.Near("mr refrigerant circle base is the centre v", 61, refrig.Placements[1].BaseV);
                Check.False("mr touching pipes do not overlap",
                    RiserOverlap.Intersects(refrig.Placements[0].Footprint, refrig.Placements[1].Footprint));
                Check.False("mr refrigerant 93.9 does not fit", MepRiserLayout.Place(RiserSystem.Refrigerant, gas, Shaft(93.9, 72), null, null).Fits);

                // Chilled water 100 mm: wall 100, gap 100. Two 75.6 mm pipes need 100 + 75.6 + 100 + 75.6 = 351.2 by 175.6.
                RiserFootprint[] water = { RiserFootprint.Circle("CHWS", 75.6), RiserFootprint.Circle("CHWR", 75.6) };
                RiserFit chilled = MepRiserLayout.Place(RiserSystem.ChilledWater, water, Shaft(400, 300), null, null);
                Check.True("mr chilled fits", chilled.Fits, chilled.Reason);
                Check.Near("mr chilled needs", 351.2, Math.Max(chilled.NeededWidth, chilled.NeededDepth), 1e-9);
                Check.Near("mr chilled other side", 175.6, Math.Min(chilled.NeededWidth, chilled.NeededDepth), 1e-9);
                double edge = (chilled.Placements[1].LocalU - 37.8) - (chilled.Placements[0].LocalU + 37.8);
                double edgeV = (chilled.Placements[1].LocalV - 37.8) - (chilled.Placements[0].LocalV + 37.8);
                Check.Near("mr chilled edge to edge gap", 100, Math.Max(edge, edgeV), 1e-9);
                Check.False("mr chilled 340 x 300 does not fit", MepRiserLayout.Place(RiserSystem.ChilledWater, water, Shaft(340, 300), null, null).Fits);

                // Drain 50 mm.
                RiserFootprint[] drain = { RiserFootprint.Circle("D1", 60), RiserFootprint.Circle("D2", 60) };
                Check.Near("mr drain pair needs", 220, MepRiserLayout.Place(RiserSystem.Drain, drain, Shaft(500, 500), null, null).NeededWidth);

                // A wall override.
                Check.Near("mr wall override", 20 + 60 + 50 + 60,
                    MepRiserLayout.Place(RiserSystem.Drain, drain, Shaft(500, 500), null, 20.0).NeededWidth);

                // A round duct is a circle: the block offset does not apply to its base, the 50 mm wall clearance does.
                RiserFit round = MepRiserLayout.Place(RiserSystem.Duct, new[] { RiserFootprint.Circle("SA", 315) }, Shaft(600, 600), null, null);
                Check.True("mr round duct fits", round.Fits, round.Reason);
                Check.Near("mr round duct base is the centre", 50 + 157.5, round.Placements[0].BaseU);
            });

            Check.Case("mr largest segment decides the fit", () =>
            {
                WaterSizingSettings settings = new WaterSizingSettings();
                MepRiserSizing sizing = MepRiserSizer.SizeWater(Floors(10, 20, 0, 30), settings);   // DN25, DN40, DN40, DN65
                RiserFootprint largest = sizing.LargestFootprint("CHW");
                RiserFootprint[] pair = { largest, RiserFootprint.Circle("CHWR", largest.Diameter) };
                Check.False("mr the largest pipe pair does not fit 340 x 300", MepRiserLayout.Place(RiserSystem.ChilledWater, pair, Shaft(340, 300), null, null).Fits);
                RiserFootprint[] first = { RiserFootprint.Circle("a", sizing.Segments[0].Diameter), RiserFootprint.Circle("b", sizing.Segments[0].Diameter) };
                Check.True("mr the smallest segment alone would have fitted", MepRiserLayout.Place(RiserSystem.ChilledWater, first, Shaft(340, 300), null, null).Fits);
            });

            Check.Case("mr layout arguments", () =>
            {
                bool threw = false;
                try
                {
                    MepRiserLayout.Place(RiserSystem.Duct, new RiserFootprint[0], null, null, null);
                }
                catch (ArgumentException)
                {
                    threw = true;
                }

                Check.True("mr no items is an error", threw);
            });
        }

        // ---- 5. overlap ----------------------------------------------------------------------------------------------------

        private static RiserFootprint At(RiserFootprint f, double x, double y, double angle)
        {
            f.CenterX = x;
            f.CenterY = y;
            f.AngleDeg = angle;
            return f;
        }

        private static void Overlap()
        {
            Check.Case("mr overlap rectangles", () =>
            {
                RiserFootprint a = At(RiserFootprint.Rect("A", 600, 300), 0, 0, 0);
                Check.True("mr rects overlap", RiserOverlap.Intersects(a, At(RiserFootprint.Rect("B", 600, 300), 500, 0, 0)));
                Check.False("mr rects touching in x", RiserOverlap.Intersects(a, At(RiserFootprint.Rect("B", 600, 300), 600, 0, 0)));
                Check.False("mr rects touching in y", RiserOverlap.Intersects(a, At(RiserFootprint.Rect("B", 600, 300), 0, 300, 0)));
                Check.False("mr rects apart", RiserOverlap.Intersects(a, At(RiserFootprint.Rect("B", 600, 300), 0, 310, 0)));
                // Turned a quarter: it spans y 100 to 700 and x -150 to 150.
                Check.True("mr turned rect overlaps", RiserOverlap.Intersects(a, At(RiserFootprint.Rect("B", 600, 300), 0, 400, 90)));
                Check.False("mr turned rect clear", RiserOverlap.Intersects(a, At(RiserFootprint.Rect("B", 600, 300), 0, 460, 90)));
                // A diamond (45 degrees, half diagonal 70.71) against a 100 x 100 square.
                RiserFootprint square = At(RiserFootprint.Rect("S", 100, 100), 0, 0, 0);
                Check.True("mr diamond overlaps", RiserOverlap.Intersects(square, At(RiserFootprint.Rect("D", 100, 100), 120, 0, 45)));
                Check.False("mr diamond clear", RiserOverlap.Intersects(square, At(RiserFootprint.Rect("D", 100, 100), 121, 0, 45)));
                Check.True("mr same footprint overlaps itself", RiserOverlap.Intersects(a, a));
            });

            Check.Case("mr overlap circles", () =>
            {
                RiserFootprint c = At(RiserFootprint.Circle("C", 100), 0, 0, 0);
                Check.True("mr circles overlap", RiserOverlap.Intersects(c, At(RiserFootprint.Circle("D", 100), 99, 0, 0)));
                Check.False("mr circles touching", RiserOverlap.Intersects(c, At(RiserFootprint.Circle("D", 100), 100, 0, 0)));

                RiserFootprint rect = At(RiserFootprint.Rect("R", 100, 100), 0, 0, 0);
                Check.True("mr circle over the side", RiserOverlap.Intersects(At(RiserFootprint.Circle("C", 50), 60, 0, 0), rect));
                Check.False("mr circle touching the side", RiserOverlap.Intersects(At(RiserFootprint.Circle("C", 50), 75, 0, 0), rect));
                Check.True("mr circle over the corner", RiserOverlap.Intersects(At(RiserFootprint.Circle("C", 50), 60, 60, 0), rect));
                Check.False("mr circle clear of the corner", RiserOverlap.Intersects(At(RiserFootprint.Circle("C", 50), 70, 70, 0), rect));
                Check.True("mr circle inside the rectangle", RiserOverlap.Intersects(At(RiserFootprint.Circle("C", 10), 0, 0, 0), rect));
                Check.True("mr rectangle first, circle second", RiserOverlap.Intersects(rect, At(RiserFootprint.Circle("C", 50), 60, 0, 0)));
                // The rectangle turned 90 degrees: its 100 x 40 body now runs along y.
                RiserFootprint slim = At(RiserFootprint.Rect("R", 100, 40), 0, 0, 90);
                Check.False("mr circle beside a turned rectangle", RiserOverlap.Intersects(At(RiserFootprint.Circle("C", 20), 40, 0, 0), slim));
                Check.True("mr circle at the end of a turned rectangle", RiserOverlap.Intersects(At(RiserFootprint.Circle("C", 20), 0, 55, 0), slim));
            });

            Check.Case("mr overlap check warnings", () =>
            {
                RiserFootprint[] placed =
                {
                    At(RiserFootprint.Rect("SA", 600, 300), 0, 0, 0),
                    At(RiserFootprint.Rect("RA", 500, 300), 650, 0, 0)
                };
                RiserFootprint[] drawn =
                {
                    At(RiserFootprint.Rect("EA-old", 400, 400), 1500, 0, 0),
                    At(RiserFootprint.Circle("CHWS-old", 100), 700, 100, 0)
                };
                List<string> warnings = RiserOverlap.Check(placed, drawn);
                Check.Equal("mr one overlap", 1, warnings.Count);
                Check.Contains("mr warning names the new riser", warnings[0], "\"RA\"");
                Check.Contains("mr warning names the drawn riser", warnings[0], "\"CHWS-old\"");
                Check.Equal("mr nothing drawn, nothing to warn", 0, RiserOverlap.Check(placed, new RiserFootprint[0]).Count);
                Check.Equal("mr nothing placed, nothing to warn", 0, RiserOverlap.Check(new RiserFootprint[0], drawn).Count);
            });
        }
    }
}
