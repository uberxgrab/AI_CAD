using System;
using System.Collections.Generic;
using System.Globalization;
using HvacAiCadAddin.Pipes;
using HvacAiCadAddin.Vrv;
using PipeCoreTests;

namespace OduRiserCoreTests
{
    // Hand-computed expectations come from the Daikin tables in RefrigSizingCore.cs (VrvTables):
    // ODU index = HP x 25 (kW from OduKw), ratio 50-130 %, between-refnet size by downstream index
    // (<150 15.9/9.5, <200 19.1/9.5, <290 22.2/9.5, <420 28.6/12.7), main pipe by HP
    // (<=16 HP 28.6/12.7), kits (first: <=6 KHRQ22M20T, <=10 M29T9, <=22 M64T; later: <200 M20T, <290 M29T9, <640 M64T).
    internal static class OduRiserTests
    {
        public static void Run()
        {
            Capacity();
            Planning();
            Blocks();
            Footprint();
            Combinations();
            KwInformation();
            ModuleTag();
            ReplaceChoice();
            Split();
            Settings();
            Riser();
            RiserSettingsRoundTrip();
        }

        private static OduIndoorUnit U(int index)
        {
            return new OduIndoorUnit { Index = index, Kw = index * 0.112, Nominal = true, BlockName = "U" + index };
        }

        private static void Capacity()
        {
            Check.Case("capacity", () =>
            {
                OduIndoorUnit unit;
                Check.True("name 2.8", IndoorCapacity.TryFromName("FCU-CAS-2.8 kW", out unit));
                Check.Equal("index 25", 25, unit.Index);
                Check.Near("kw 2.8", 2.8, unit.Kw);
                Check.True("name 14", IndoorCapacity.TryFromName("FCU-CAS-14 kW", out unit));
                Check.Equal("index 125", 125, unit.Index);
                Check.True("name 16", IndoorCapacity.TryFromName("FCU-CAS-16 kW", out unit));
                Check.Equal("index 140", 140, unit.Index);
                Check.True("comma", IndoorCapacity.TryFromName("IU-5,6 kW", out unit));
                Check.Equal("index 50", 50, unit.Index);
                Check.False("odu has no kW", IndoorCapacity.TryFromName("ODU-12 HP", out unit));
                Check.False("btuh not kw", IndoorCapacity.TryFromName("TRANE_ODU_240000 BTUH", out unit));
                Check.False("empty", IndoorCapacity.TryFromName("", out unit));
                Check.False("null", IndoorCapacity.TryFromName(null, out unit));

                Check.True("label", IndoorCapacity.TryFromLabel("FCU-1", "Cooling 4.5kW 220V", out unit));
                Check.Equal("label index", 40, unit.Index);
                Check.Equal("label name", "FCU-1", unit.BlockName);

                object[] tag = { "HVACAI_PLACED", "R12", 63, 7.1, (short)1, (short)2 };
                Check.True("placed", IndoorCapacity.TryFromPlacedTag(tag, "FCU-CAS-7.1 kW", out unit));
                Check.Equal("placed index", 63, unit.Index);
                Check.Near("placed kw", 7.1, unit.Kw);
                Check.Equal("placed source", "placed", unit.Source);
                Check.False("placed short", IndoorCapacity.TryFromPlacedTag(new object[] { "A", "R" }, "x", out unit));
                Check.False("placed zero", IndoorCapacity.TryFromPlacedTag(new object[] { "A", "R", 0, 1.0 }, "x", out unit));
            });
        }

        private static void Planning()
        {
            Check.Case("plan default HP", () =>
            {
                OduPlan plan = OduPlanner.Plan(4, 250, 0);
                Check.Equal("hp 10", 10, plan.Hp);
                Check.True("default flag", plan.HpIsDefault);
                Check.Equal("index 250", 250, plan.OduIndex);
                Check.Near("ratio 100", 100, plan.Ratio);
                Check.False("no ratio warning", plan.RatioOutside);
                Check.Equal("block", "ODU-10 HP", plan.BlockName);
                Check.Equal("no warnings", 0, plan.Warnings.Count);
                Check.Equal("no notes", 0, plan.Notes.Count);

                plan = OduPlanner.Plan(5, 251, 0);
                Check.Equal("251 -> 12 HP", 12, plan.Hp);
                Check.Near("ratio 83.67", 100.0 * 251 / 300, plan.Ratio, 1e-9);

                plan = OduPlanner.Plan(2, 100, 0);
                Check.Equal("100 -> 6 HP, the smallest size", 6, plan.Hp);
                Check.Equal("6 HP block", "ODU-6 HP", plan.BlockName);

                plan = OduPlanner.Plan(1, 60, 0);
                Check.Equal("60 -> 6 HP", 6, plan.Hp);
                Check.Near("ratio 40", 40, plan.Ratio);
                Check.True("under 50 warns", plan.RatioOutside);
                Check.Equal("one warning", 1, plan.Warnings.Count);
                Check.Contains("warning text", plan.Warnings[0], "outside 50-130 %");
            });

            Check.Case("plan chosen HP", () =>
            {
                OduPlan plan = OduPlanner.Plan(4, 250, 8);
                Check.Equal("hp 8", 8, plan.Hp);
                Check.False("not default", plan.HpIsDefault);
                Check.Near("125 %", 125, plan.Ratio);
                Check.False("125 is inside", plan.RatioOutside);

                plan = OduPlanner.Plan(4, 250, 6);
                Check.Near("166.7 %", 100.0 * 250 / 150, plan.Ratio, 1e-9);
                Check.True("over 130", plan.RatioOutside);
                Check.Equal("two warnings", 2, plan.Warnings.Count);
                Check.Contains("smaller", plan.Warnings[1], "smaller than the smallest HP");

                // 130 % exactly is allowed; 7 HP is not in the table so the default is used.
                plan = OduPlanner.Plan(1, 260, 8);
                Check.Near("130 %", 130, plan.Ratio);
                Check.False("130 inside", plan.RatioOutside);
                plan = OduPlanner.Plan(1, 100, 7);
                Check.True("7 HP falls back to default", plan.HpIsDefault);
                Check.Equal("default 6", 6, plan.Hp);
                foreach (int small in new[] { 4, 5 })
                {
                    plan = OduPlanner.Plan(1, 100, small);
                    Check.True(small + " HP falls back to default", plan.HpIsDefault && plan.Hp == 6);
                }

                plan = OduPlanner.Plan(1, 1450, 56);
                Check.True("56 HP can be chosen", !plan.HpIsDefault && plan.Hp == 56 && plan.OduIndex == 1400);
            });

            Check.Case("plan too large", () =>
            {
                OduPlan plan = OduPlanner.Plan(30, 1350, 0);
                Check.Equal("54 HP", 54, plan.Hp);
                plan = OduPlanner.Plan(30, 1351, 0);
                Check.Equal("1351 -> 56 HP", 56, plan.Hp);
                plan = OduPlanner.Plan(30, 1401, 0);
                Check.Equal("1401 -> 58 HP", 58, plan.Hp);
                plan = OduPlanner.Plan(30, 1500, 0);
                Check.Equal("60 HP", 60, plan.Hp);
                Check.False("1500 fits", plan.OverLargest);
                plan = OduPlanner.Plan(30, 1501, 0);
                Check.Equal("still 60 HP", 60, plan.Hp);
                Check.True("over", plan.OverLargest);
                Check.Contains("split", plan.Warnings[0], "split the units into several systems");
                Check.Contains("limit", plan.Warnings[0], "(60 HP, index 1500)");
                plan = OduPlanner.Plan(0, 0, 0);
                Check.Contains("no units", plan.Warnings[0], "No indoor unit");
            });

            Check.Case("unit notes", () =>
            {
                OduPlan plan = OduPlanner.Plan(2, 86, 0);
                OduPlanner.AddUnitNotes(plan, new[] { U(15), U(71), U(71) });
                int unconfirmed = 0;
                foreach (string note in plan.Notes)
                {
                    if (note.Contains("unconfirmed in the tables"))
                        unconfirmed++;
                }

                Check.Equal("15 and 71 once each", 2, unconfirmed);
                Check.Equal("sum", 86, OduPlanner.Sum(new[] { U(15), U(71) }));
            });

            Check.Case("label", () =>
            {
                OduPlan plan = OduPlanner.Plan(5, 251, 0);
                Check.Equal("label", "ODU-12 HP\\PΣ index 251 / 300\\P84 %", OduPlanner.LabelText(plan, ""));
                Check.Equal("label with model", "ODU-12 HP\\PRXYQ12T\\PΣ index 251 / 300\\P84 %",
                    OduPlanner.LabelText(plan, " RXYQ12T "));

                plan = OduPlanner.Plan(9, 940, 40);
                Check.Equal("label with modules", "ODU-40 HP (20+20)\\PΣ index 940 / 1000\\P94 %", OduPlanner.LabelText(plan, ""));
                Check.Equal("block name stays the size's", "ODU-40 HP", plan.BlockName);
                Check.Equal("three modules", "ODU-50 HP (20+18+12)", OduPlanner.Plan(9, 1250, 50).DisplayName);
            });
        }

        private static Func<string, bool> Has(params int[] hps)
        {
            HashSet<string> names = new HashSet<string>();
            foreach (int hp in hps)
                names.Add(OduPlanner.BlockNameFor(hp));
            return names.Contains;
        }

        private static void Blocks()
        {
            Check.Case("block resolution", () =>
            {
                Func<string, bool> template = Has(6, 8, 10, 12, 14, 16, 18, 20, 22, 24);
                OduBlockChoice choice = OduPlanner.ResolveBlock(12, template);
                Check.Equal("exact", "ODU-12 HP", choice.BlockName);
                Check.False("exact is not a substitute", choice.Substitute);
                Check.Equal("exact warning", null, choice.Warning);

                choice = OduPlanner.ResolveBlock(4, template);
                Check.Equal("4 -> 6", "ODU-6 HP", choice.BlockName);
                Check.True("substitute", choice.Substitute);
                Check.False("not drawn", choice.Fallback);
                Check.Contains("warns", choice.Warning, "ODU-4 HP is not in the template");

                choice = OduPlanner.ResolveBlock(5, template);
                Check.Equal("5 -> 6", "ODU-6 HP", choice.BlockName);
                choice = OduPlanner.ResolveBlock(26, template);
                Check.Equal("26 -> 24", "ODU-24 HP", choice.BlockName);
                choice = OduPlanner.ResolveBlock(54, template);
                Check.Equal("54 -> 24", "ODU-24 HP", choice.BlockName);

                choice = OduPlanner.ResolveBlock(20, Has(40, 8));
                Check.Equal("a block of a whole system is no module", "ODU-8 HP", choice.BlockName);
                List<OduBlockChoice> pair = new List<OduBlockChoice> { OduPlanner.ResolveBlock(20, Has(18)), OduPlanner.ResolveBlock(20, Has(18)) };
                Check.Equal("names of the blocks", "ODU-18 HP + ODU-18 HP", OduPlanner.BlockNames(pair));
                Check.Equal("the same warning once", 1, OduPlanner.BlockWarnings(pair).Count);

                // Tie: the larger neighbour (7 is 1 from 6 and 1 from 8 in a table without 7).
                choice = OduPlanner.ResolveBlock(7, Has(6, 8));
                Check.Equal("tie takes larger", "ODU-8 HP", choice.BlockName);

                int parsed;
                Check.True("parse hp", OduPlanner.TryParseHp("ODU-12 HP", out parsed));
                Check.Equal("parsed 12", 12, parsed);
                Check.True("parse hp lowercase tr", OduPlanner.TryParseHp("odu-8 hp", out parsed));
                Check.False("parse pana", OduPlanner.TryParseHp("ODU_Pana_8HP_Cooling Only", out parsed));
                Check.False("parse odd hp", OduPlanner.TryParseHp("ODU-7 HP", out parsed));
                Check.True("parse 4 HP still", OduPlanner.TryParseHp("ODU-4 HP", out parsed) && parsed == 4);
                Check.True("parse 54 HP still", OduPlanner.TryParseHp("ODU-54 HP", out parsed) && parsed == 54);

                choice = OduPlanner.ResolveBlock(12, Has());
                Check.True("fallback", choice.Fallback);
                Check.Equal("fallback name", "ODU-12 HP", choice.BlockName);
                Check.Contains("fallback text", choice.Warning, "drawn as a simple block");
            });
        }

        private static void Footprint()
        {
            Check.Case("footprint", () =>
            {
                double w, h;
                OduPlanner.Footprint(6, out w, out h);
                Check.Near("6 w", 930, w);
                Check.Near("6 h", 766, h);
                OduPlanner.Footprint(12, out w, out h);
                Check.Near("12 w", 930, w);
                OduPlanner.Footprint(16, out w, out h);
                Check.Near("16 w", 1240, w);
                Check.Near("16 h", 765, h);
                OduPlanner.Footprint(24, out w, out h);
                Check.Near("24 w", 1880, w);
                OduPlanner.Footprint(30, out w, out h);
                Check.Near("30 w", 3760, w);

                double[][] c = OduPlanner.Corners(100, 200, 0, 930, 766);
                Check.Near("c0x", 100 - 465, c[0][0]);
                Check.Near("c0y", 200 - 766, c[0][1]);
                Check.Near("c2x", 100 + 465, c[2][0]);
                Check.Near("c2y", 200, c[2][1]);

                c = OduPlanner.Corners(100, 200, Math.PI / 2, 930, 766);
                // Local (-465,-766) rotated 90 degrees: (766, -465).
                Check.Near("rot c0x", 100 + 766, c[0][0], 1e-9);
                Check.Near("rot c0y", 200 - 465, c[0][1], 1e-9);
            });
        }

        private static void Combinations()
        {
            Check.Case("module combinations", () =>
            {
                string[] multi =
                {
                    "14+12", "16+12", "18+12", "20+12", "20+14", "20+16", "20+18", "20+20", "22+20", "24+20", "24+22", "24+24",
                    "20+18+12", "20+20+12", "20+20+14", "20+20+16", "20+20+18", "20+20+20"
                };
                int count = 0;
                foreach (int hp in OduCombinations.Sizes)
                {
                    Check.Equal("size " + count, 6 + 2 * count, hp);
                    count++;
                    int[] modules = OduCombinations.ModulesOf(hp);
                    int sum = 0;
                    for (int i = 0; i < modules.Length; i++)
                    {
                        sum += modules[i];
                        Check.True(hp + " HP module is a single unit", modules[i] >= 6 && modules[i] <= 24 && modules[i] % 2 == 0);
                        Check.True(hp + " HP largest first", i == 0 || modules[i] <= modules[i - 1]);
                    }

                    Check.Equal(hp + " HP sum", hp, sum);
                    Check.True(hp + " HP is in the table", OduCombinations.IsSize(hp) && VrvTables.IsHp(hp));
                    Check.Equal(hp + " HP modules", hp <= 24 ? hp.ToString(CultureInfo.InvariantCulture) : multi[(hp - 26) / 2],
                        string.Join("+", modules));
                }

                Check.Equal("28 sizes", 28, count);
                Check.Equal("largest", 60, OduCombinations.LargestHp);
                foreach (int hp in new[] { 0, 4, 5, 7, 25, 62, -6 })
                    Check.True(hp + " HP is no size", !OduCombinations.IsSize(hp) && OduCombinations.ModulesOf(hp).Length == 0);
                OduCombinations.ModulesOf(40)[0] = 1;
                Check.Equal("the table cannot be changed from outside", 20, OduCombinations.ModulesOf(40)[0]);
            });

            Check.Case("module layout", () =>
            {
                OduLayout one = OduCombinations.Layout(new[] { 12 });
                Check.Near("one module on the base point", 0, one.Modules[0].OffsetX);
                Check.Near("one module width", 930, one.Width);

                // 18+12: 1240 + 200 + 930 = 2370; centres at -1185 + 620 and 1185 - 465.
                OduLayout two = OduCombinations.Layout(new[] { 18, 12 });
                Check.Near("30 HP width", 2370, two.Width);
                Check.Near("30 HP module 1", -565, two.Modules[0].OffsetX);
                Check.Near("30 HP module 2", 720, two.Modules[1].OffsetX);
                Check.Equal("numbers", 2, two.Modules[1].Number);

                foreach (int hp in OduCombinations.Sizes)
                {
                    OduLayout layout = OduCombinations.Layout(OduCombinations.ModulesOf(hp));
                    double right = -layout.Width / 2 - 200;
                    foreach (OduModule module in layout.Modules)
                    {
                        Check.Near(hp + " HP gap before module " + module.Number, 200, module.OffsetX - module.Width / 2 - right, 1e-9);
                        right = module.OffsetX + module.Width / 2;
                    }

                    Check.Near(hp + " HP right end", layout.Width / 2, right, 1e-9);
                }

                // The label of one module stays where it was; of several it is right of the last one.
                double x, y;
                one.LabelOffset(150, out x, out y);
                Check.Near("label x, one module", 465 + 200, x);
                Check.Near("label y, one module", -383 + 225, y);
                two.LabelOffset(150, out x, out y);
                Check.Near("label x, two modules", 1185 + 200, x);

                OduLayout.ToWorld(1000, 2000, Math.PI / 2, 720, 0, out x, out y);
                Check.Near("rotated x", 1000, x, 1e-9);
                Check.Near("rotated y", 2720, y, 1e-9);
            });
        }

        private static void KwInformation()
        {
            Check.Case("kW information", () =>
            {
                // 376 = 125 + 125 + 63 + 63: 14 + 14 + 7.1 + 7.1 = 42.2 kW, 16 HP.
                OduIndoorUnit a = U(125), b = U(125), c = U(63), d = U(63);
                a.Kw = b.Kw = 14;
                c.Kw = d.Kw = 7.1;
                OduPlan plan = OduPlanner.Plan(new[] { a, b, c, d }, 0);
                Check.Equal("hp", 16, plan.Hp);
                Check.Equal("units", 4, plan.UnitCount);
                Check.Equal("indoor text", "total index 376 = 42.2 kW", OduPlanner.IndoorText(plan));
                Check.Equal("outdoor text", "16 HP (index 400, 45.0 kW)", OduPlanner.OutdoorText(plan));
                Check.Equal("no note", 0, plan.Notes.Count);
                Check.Equal("indoor text without kW", "total index 376", OduPlanner.IndoorText(OduPlanner.Plan(4, 376, 0)));

                // Index 400 of 400, but the units' own kW are 46 of 45.
                OduIndoorUnit e = U(200), f = U(200);
                e.Kw = f.Kw = 23;
                plan = OduPlanner.Plan(new[] { e, f }, 0);
                Check.Equal("still 16 HP: the kW do not choose", 16, plan.Hp);
                Check.Equal("kW note", 1, plan.Notes.Count);
                Check.Contains("kW note text", plan.Notes[0], "46.0 kW, more than the outdoor unit's catalogue 45.0 kW");
                plan = OduPlanner.Plan(new[] { e, f }, 14);
                Check.Equal("above 100 % the ratio already says it", 0, plan.Notes.Count);

                // 10 x 2.8 = 28.0 kW at 10 HP (28.0): a rounding difference is no note.
                List<OduIndoorUnit> ten = new List<OduIndoorUnit>();
                for (int i = 0; i < 10; i++)
                    ten.Add(new OduIndoorUnit { Index = 25, Kw = 2.8, Nominal = true, BlockName = "U" });
                Check.Equal("equal kW", 0, OduPlanner.Plan(ten, 0).Notes.Count);

                OduIndoorUnit odd = new OduIndoorUnit { Index = 50, Kw = 6.2, Nominal = false, BlockName = "FCU-6.2 kW" };
                plan = OduPlanner.Plan(new[] { odd, U(100) }, 0);
                Check.Equal("not nominal", "FCU-6.2 kW  (50, 6.2 kW): the kW is not a nominal capacity, rounded up to index 50 (nominal 5.6 kW).",
                    plan.Notes[plan.Notes.Count - 1]);

                // Four units of 5.0 kW read from block names: each rounds up to index 50 (user decision 11/12).
                List<OduIndoorUnit> four = new List<OduIndoorUnit>();
                for (int i = 0; i < 4; i++)
                {
                    OduIndoorUnit five;
                    Check.True("name 5.0", IndoorCapacity.TryFromName("FCU-CAS-5.0 kW", out five));
                    Check.Equal("5.0 kW index 50", 50, five.Index);
                    four.Add(five);
                }

                plan = OduPlanner.Plan(four, 0);
                Check.Equal("four 5.0 kW: total index 200", 200, plan.IndoorTotal);
                Check.Equal("four 5.0 kW: 8 HP", 8, plan.Hp);
                Check.Contains("rounded-up note", plan.Notes[plan.Notes.Count - 1], "rounded up to index 50 (nominal 5.6 kW).");

                // A unit above the largest index (28.0 kW + 3 %) is counted as 250 only: a warning.
                OduIndoorUnit big;
                Check.True("name 30", IndoorCapacity.TryFromName("FCU-30 kW", out big));
                Check.Equal("30 kW index 250", 250, big.Index);
                plan = OduPlanner.Plan(new[] { big }, 0);
                Check.True("above-the-list warning", plan.Warnings.Exists(w => w.Contains("above the largest indoor index")));
            });
        }

        private static void ModuleTag()
        {
            Check.Case("module tag", () =>
            {
                List<object> values = new List<object>
                {
                    "HVACAI_ODU", (short)40, 1000, 940, 94.0, (short)9, (short)20, (short)2, (short)2, "1A3"
                };
                OduModuleTag tag = OduModuleTag.Read(values);
                Check.True("read", tag != null && tag.SystemHp == 40 && tag.ModuleHp == 20 && tag.Number == 2 && tag.Count == 2 && tag.System == "1A3");
                Check.True("five values (before the modules)", OduModuleTag.Read(values.GetRange(0, 6)) == null);
                Check.True("local unit", OduModuleTag.Read(new object[] { "HVACAI_ODU", (short)0, 0, 0, 0.0, (short)1, "2F" }) == null);
                Check.True("null", OduModuleTag.Read(null) == null);
                values[8] = (short)3;
                Check.True("40 HP has two modules, not three", OduModuleTag.Read(values) == null);
            });
        }

        // The modules and the label (text height 150) of a system written at a base point.
        private static void Cluster(
            int hp, string system, string prefix, double x, double y, double rotation,
            List<OduModulePart> modules, List<OduLabelPart> labels)
        {
            OduLayout layout = OduCombinations.Layout(OduCombinations.ModulesOf(hp));
            foreach (OduModule module in layout.Modules)
            {
                OduModulePart part = new OduModulePart
                {
                    Handle = prefix + module.Number,
                    Rotation = rotation,
                    Tag = new OduModuleTag
                    {
                        SystemHp = hp, ModuleHp = module.Hp, Number = module.Number, Count = layout.Modules.Count, System = system
                    }
                };
                OduLayout.ToWorld(x, y, rotation, module.OffsetX, 0, out part.X, out part.Y);
                modules.Add(part);
            }

            double localX, localY;
            layout.LabelOffset(150, out localX, out localY);
            OduLabelPart label = new OduLabelPart { Handle = prefix + "L", System = system, TextHeight = 150 };
            OduLayout.ToWorld(x, y, rotation, localX, localY, out label.X, out label.Y);
            labels.Add(label);
        }

        private static string Chosen(string picked, List<OduModulePart> modules, List<OduLabelPart> labels, out int notes)
        {
            OduReplaceChoice choice = OduReplace.Choose(modules.Find(m => m.Handle == picked), modules, labels);
            notes = choice.Notes.Count;
            return string.Join(",", choice.ModuleHandles) + "|" + choice.LabelHandle;
        }

        private static void ReplaceChoice()
        {
            Check.Case("replace: parts of the picked system", () =>
            {
                List<OduModulePart> modules = new List<OduModulePart>();
                List<OduLabelPart> labels = new List<OduLabelPart>();
                int notes;
                Cluster(50, "A1", "A", 10000, 5000, Math.PI / 2, modules, labels);
                Cluster(40, "B1", "B", 10500, 5000, 0, modules, labels); // another system close by
                Check.Equal("by module 1", "A2,A3|AL", Chosen("A1", modules, labels, out notes));
                Check.Equal("by module 3", "A1,A2|AL", Chosen("A3", modules, labels, out notes));
                Check.Equal("no note", 0, notes);
                foreach (OduModulePart part in modules.FindAll(m => m.Tag.System == "A1"))
                {
                    double x, y;
                    OduReplace.BasePoint(part, out x, out y);
                    Check.Near("base x from module " + part.Tag.Number, 10000, x, 1e-6);
                    Check.Near("base y from module " + part.Tag.Number, 5000, y, 1e-6);
                }

                // A single unit: only its label.
                Cluster(12, "C1", "C", 40000, 0, 0, modules, labels);
                Check.Equal("one module", "|CL", Chosen("C1", modules, labels, out notes));
                Check.Equal("no note for one module", 0, notes);
            });

            Check.Case("replace: a copied cluster", () =>
            {
                // The copy has the same system id. 1440 mm right puts its module 1 exactly on the original's module 2.
                foreach (double shift in new[] { 100.0, 1440.0, 1480.0, 2880.0, 50000.0 })
                {
                    List<OduModulePart> modules = new List<OduModulePart>();
                    List<OduLabelPart> labels = new List<OduLabelPart>();
                    int notes;
                    Cluster(40, "A1", "A", 0, 0, 0, modules, labels);
                    Cluster(40, "A1", "K", shift, 0, 0, modules, labels);
                    Check.Equal("original by module 1, copy at " + shift, "A2|AL", Chosen("A1", modules, labels, out notes));
                    Check.Equal("original by module 2, copy at " + shift, "A1|AL", Chosen("A2", modules, labels, out notes));
                    Check.Equal("copy by module 1 at " + shift, "K2|KL", Chosen("K1", modules, labels, out notes));
                    Check.Equal("copy by module 2 at " + shift, "K1|KL", Chosen("K2", modules, labels, out notes));
                    Check.Equal("no note", 0, notes);

                    // The original's second module and label are gone: the copy's are not taken instead.
                    modules.RemoveAll(m => m.Handle == "A2");
                    labels.RemoveAll(l => l.Handle == "AL");
                    Check.Equal("the copy's parts are left, copy at " + shift, "|", Chosen("A1", modules, labels, out notes));
                    Check.Equal("two notes", 2, notes);
                }

                // A copy turned by 180 degrees on the same base point.
                List<OduModulePart> turned = new List<OduModulePart>();
                List<OduLabelPart> turnedLabels = new List<OduLabelPart>();
                int none;
                Cluster(38, "A1", "A", 0, 0, 0, turned, turnedLabels);
                Cluster(38, "A1", "K", 0, 0, Math.PI, turned, turnedLabels);
                Check.Equal("turned original", "A2|AL", Chosen("A1", turned, turnedLabels, out none));
                Check.Equal("turned copy", "K1|KL", Chosen("K2", turned, turnedLabels, out none));
            });

            Check.Case("replace: moved parts", () =>
            {
                List<OduModulePart> modules = new List<OduModulePart>();
                List<OduLabelPart> labels = new List<OduLabelPart>();
                int notes;
                Cluster(40, "A1", "A", 0, 0, 0, modules, labels);
                OduModulePart second = modules.Find(m => m.Handle == "A2");
                second.Y += 2900;
                labels[0].X += 2900;
                Check.Equal("moved within 3000 mm", "A2|AL", Chosen("A1", modules, labels, out notes));
                second.Y += 200;
                labels[0].X += 200;
                Check.Equal("moved farther", "|", Chosen("A1", modules, labels, out notes));
                Check.Equal("notes", 2, notes);
            });
        }

        private static void Split()
        {
            Check.Case("split", () =>
            {
                List<OduIndoorUnit> units = new List<OduIndoorUnit>();
                for (int i = 0; i < 30; i++)
                    units.Add(U(63));
                List<List<int>> groups = OduPlanner.SplitProposal(units, 1350);
                Check.Equal("two systems", 2, groups.Count);
                int total = 0;
                foreach (List<int> group in groups)
                {
                    int sum = 0;
                    foreach (int position in group)
                        sum += units[position].Index;
                    Check.True("group within limit", sum <= 1350, sum.ToString(CultureInfo.InvariantCulture));
                    total += group.Count;
                }

                Check.Equal("every unit once", 30, total);
                Check.Equal("empty", 0, OduPlanner.SplitProposal(new List<OduIndoorUnit>(), 1350).Count);

                // 1000 + 1000 does not fit one system of 1350 and 3 units of 200,250,250.. stay balanced.
                List<OduIndoorUnit> big = new List<OduIndoorUnit> { U(250), U(250), U(250), U(250), U(250), U(250), U(250) };
                groups = OduPlanner.SplitProposal(big, 1350);
                Check.Equal("1750 -> 2 systems", 2, groups.Count);
                Check.Equal("4+3", 7, groups[0].Count + groups[1].Count);
            });
        }

        private static void Settings()
        {
            Check.Case("odu settings", () =>
            {
                OduSettings settings = new OduSettings { TextHeight = 212.5, ModelText = "RXYQ12T", WriteLabel = false };
                OduSettings back = OduSettings.Deserialize(settings.Serialize());
                Check.Near("height", 212.5, back.TextHeight);
                Check.Equal("model", "RXYQ12T", back.ModelText);
                Check.False("label", back.WriteLabel);

                OduSettings defaults = OduSettings.Deserialize("textheight=abc\nmodel=\nlabel=1\nnonsense\nx=y");
                Check.Near("bad value keeps default", 150, defaults.TextHeight);
                Check.True("label on", defaults.WriteLabel);
                Check.Near("null text", 150, OduSettings.Deserialize(null).TextHeight);
                Check.Near("out of range", 150, OduSettings.Deserialize("textheight=5").TextHeight);

                string error;
                Check.True("valid", new OduSettings().IsValid(out error));
                Check.False("invalid", new OduSettings { TextHeight = 1 }.IsValid(out error));
                Check.Contains("error text", error, "text height");

                // local mode settings (U4c): clearance 300 mm and heat pump off by default, remembered, bad values ignored
                OduSettings local = new OduSettings();
                Check.Near("default clearance", 300, local.LocalClearance);
                Check.False("heat pump off by default", local.HeatPump);
                OduSettings localBack = OduSettings.Deserialize(new OduSettings { LocalClearance = 450, HeatPump = true }.Serialize());
                Check.Near("clearance remembered", 450, localBack.LocalClearance);
                Check.True("heat pump remembered", localBack.HeatPump);
                Check.Near("negative clearance ignored", 300, OduSettings.Deserialize("clearance=-5").LocalClearance);
                Check.False("invalid clearance", new OduSettings { LocalClearance = 9000 }.IsValid(out error));
                Check.Contains("clearance error text", error, "clearance");
            });
        }

        private static RiserFloorInput F(string name, int units, int index)
        {
            return new RiserFloorInput { Name = name, UnitCount = units, FloorIndex = index, X = 1000, Y = 2000 };
        }

        private static void Riser()
        {
            Check.Case("riser three floors", () =>
            {
                // Floor 3 is the farthest, floor 1 the nearest. Cumulative 100, 225, 365 -> 16 HP (index 400).
                List<RiserFloorInput> input = new List<RiserFloorInput>
                {
                    F("Floor 3", 2, 100), F("Floor 2", 3, 125), F("Floor 1", 4, 140)
                };
                RiserPlan plan = RiserPlanner.Plan("R1", input, 0, 3600, false);
                Check.Equal("total", 365, plan.TotalIndex);
                Check.Equal("hp", 16, plan.Hp);
                Check.Near("ratio", 91.25, plan.Ratio, 1e-9);
                Check.Equal("floors", 3, plan.Floors.Count);
                Check.Equal("cum 0", 100, plan.Floors[0].Cumulative);
                Check.Equal("cum 1", 225, plan.Floors[1].Cumulative);
                Check.Equal("cum 2", 365, plan.Floors[2].Cumulative);
                Check.Equal("order", 0, plan.Floors[0].Order);
                Check.Equal("order 2", 2, plan.Floors[2].Order);
                Check.True("pair 0", plan.Floors[0].Pair == new PipePair(15.9, 9.5));
                Check.True("pair 1", plan.Floors[1].Pair == new PipePair(22.2, 9.5));
                Check.True("main", plan.Floors[2].Pair == new PipePair(28.6, 12.7));
                Check.True("only the last is main", plan.Floors[2].IsMain && !plan.Floors[0].IsMain && !plan.Floors[1].IsMain);
                Check.Equal("no kit on the farthest floor", null, plan.Floors[0].Kit);
                Check.Equal("kit 1", "KHRQ22M29T9", plan.Floors[1].Kit);
                Check.Equal("first kit 16 HP", "KHRQ22M64T", plan.Floors[2].Kit);
                Check.Equal("label text", "%%C15.9/9.5", plan.Floors[0].PairLabel);
                Check.Equal("marker text",
                    "Riser R1 · Floor 2 · %%C22.2/9.5 · Σ225", plan.MarkerText(plan.Floors[1]));
                Check.Equal("no warnings", 0, plan.Warnings.Count);
                Check.Equal("title", "Riser R1 schedule - ODU 16 HP, Σ index 365 / 400 (91 %)", plan.ScheduleTitle);

                List<string[]> rows = plan.ScheduleRows();
                Check.Equal("rows", 3, rows.Count);
                Check.Equal("row 1 cells", 6, rows[1].Length);
                Check.Equal("row 1 floor", "Floor 2", rows[1][0]);
                Check.Equal("row 1 units", "3", rows[1][1]);
                Check.Equal("row 1 floor idx", "125", rows[1][2]);
                Check.Equal("row 1 cum", "225", rows[1][3]);
                Check.Equal("row 1 size", "22.2 / 9.5", rows[1][4]);
                Check.Equal("row 0 kit", "-", rows[0][5]);
            });

            Check.Case("riser sizes by index bands", () =>
            {
                // A big outdoor unit: segments are capped by the main pipe, never larger.
                List<RiserFloorInput> input = new List<RiserFloorInput>
                {
                    F("A", 1, 150), F("B", 1, 50), F("C", 1, 100), F("D", 1, 400)
                };
                RiserPlan plan = RiserPlanner.Plan("R2", input, 0, 3600, false);
                Check.Equal("cum A", 150, plan.Floors[0].Cumulative);
                Check.True("150 -> 19.1/9.5", plan.Floors[0].Pair == new PipePair(19.1, 9.5));
                Check.Equal("cum B", 200, plan.Floors[1].Cumulative);
                Check.True("200 -> 22.2/9.5", plan.Floors[1].Pair == new PipePair(22.2, 9.5));
                Check.Equal("cum C", 300, plan.Floors[2].Cumulative);
                Check.True("300 -> 28.6/12.7", plan.Floors[2].Pair == new PipePair(28.6, 12.7));
                Check.Equal("total 700", 700, plan.TotalIndex);
                Check.Equal("hp 28", 28, plan.Hp);
                Check.True("main 28 HP", plan.Floors[3].Pair == VrvTables.MainByHp(28));
                Check.Equal("kit later 300", "KHRQ22M64T", plan.Floors[2].Kit);
                Check.Equal("first kit 28 HP", "KHRQ22M75T", plan.Floors[3].Kit);

                // Capped by a small main pipe: HP 6 main is 19.1/9.5, a 300 index segment would be 28.6/12.7.
                plan = RiserPlanner.Plan("R3", new List<RiserFloorInput> { F("A", 3, 300), F("B", 1, 25) }, 6, 3600, false);
                Check.True("capped gas", plan.Floors[0].Pair == new PipePair(19.1, 9.5));
                Check.True("ratio warning", plan.Warnings.Exists(w => w.Contains("outside 50-130 %")));
            });

            Check.Case("riser one floor and edge cases", () =>
            {
                RiserPlan plan = RiserPlanner.Plan("", new List<RiserFloorInput> { F("", 2, 100) }, 0, 3600, false);
                Check.Equal("default riser name", "R1", plan.Name);
                Check.Equal("default floor name", "Floor 1", plan.Floors[0].Name);
                Check.True("single floor is main", plan.Floors[0].IsMain);
                Check.Equal("no refnet", null, plan.Floors[0].Kit);
                Check.True("main by 4 HP", plan.Floors[0].Pair == VrvTables.MainByHp(4));

                plan = RiserPlanner.Plan("R1", new List<RiserFloorInput> { F("X", 1, 0), F("X", 1, 50) }, 0, 3600, false);
                Check.True("duplicate name warns", plan.Warnings.Exists(w => w.Contains("used twice")));
                Check.True("no capacity warns", plan.Warnings.Exists(w => w.Contains("no indoor unit capacity")));
                Check.False("no pair without capacity", plan.Floors[0].HasPair);
                Check.Equal("dash", "-", plan.Floors[0].PairLabel);
                Check.Equal("DefaultFloorName", "Floor 3", RiserPlanner.DefaultFloorName(2));
            });

            Check.Case("riser main upsizing", () =>
            {
                List<RiserFloorInput> input = new List<RiserFloorInput> { F("A", 3, 200), F("B", 3, 200) };
                RiserPlan plan = RiserPlanner.Plan("R1", input, 0, 3600, false);
                Check.False("short riser no suggestion", plan.UpsizeSuggested);
                Check.Near("equivalent 3600*2+500", 7700, plan.EquivalentLength);

                RiserPlan longPlan = RiserPlanner.Plan("R1", input, 0, 45000, false);
                Check.True("long riser suggests", longPlan.UpsizeSuggested);
                Check.True("not applied", longPlan.MainPair == longPlan.StandardMain);
                Check.True("warns", longPlan.Warnings.Exists(w => w.Contains("up-sized")));

                RiserPlan applied = RiserPlanner.Plan("R1", input, 0, 45000, true);
                Check.True("main changed", applied.MainPair != applied.StandardMain);
                Check.True("last floor takes it", applied.Floors[1].Pair == applied.MainPair);
                Check.True("between segment keeps the standard cap", applied.Floors[0].Pair != applied.MainPair
                    || applied.Floors[0].Pair == applied.StandardMain);
                Check.True("upsize result", applied.Warnings.Count >= 1);
            });
        }

        private static void RiserSettingsRoundTrip()
        {
            Check.Case("riser settings", () =>
            {
                RiserSettings settings = new RiserSettings { TextHeight = 180.5, MarkerRadius = 250, FloorHeight = 4200, LastName = "R7" };
                RiserSettings back = RiserSettings.Deserialize(settings.Serialize());
                Check.Near("height", 180.5, back.TextHeight);
                Check.Near("radius", 250, back.MarkerRadius);
                Check.Near("floor height", 4200, back.FloorHeight);
                Check.Equal("name", "R7", back.LastName);
                Check.False("c-sec option off by default", back.CsecPair);
                Check.True("c-sec option remembered", RiserSettings.Deserialize(new RiserSettings { CsecPair = true }.Serialize()).CsecPair);
                RiserSettings defaults = RiserSettings.Deserialize("radius=-4\nfloorheight=x\nname=");
                Check.Near("radius default", 300, defaults.MarkerRadius);
                Check.Near("floor height default", 3600, defaults.FloorHeight);
                Check.Equal("name default", "R1", defaults.LastName);
                string error;
                Check.False("invalid", new RiserSettings { MarkerRadius = 0 }.IsValid(out error));
                Check.True("valid", new RiserSettings().IsValid(out error));
            });
        }
    }
}
