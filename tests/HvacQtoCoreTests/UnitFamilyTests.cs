using System.Collections.Generic;
using System.IO;
using System.Linq;
using HvacAiCadAddin.Takeoff;

namespace HvacQtoCoreTests
{
    /// <summary>
    /// Step U6 of docs/UNIT_FAMILIES_PLAN.md: the blocks placed by HVACPLACEUNITS / HVACLOADUNITS / HVACPLACEODU. Indoor units of every family
    /// and the local outdoor plan views get a BOQ wording from the block name (the shared local wall block from its HVACAI_PLACED kW); the
    /// committed parts of a ducted unit's assembly (HVACAI_UNITPART) become air boxes, grilles / diffusers and VCDs by name and layer; the
    /// flexible ducts are one length row under the duct bands; REC_ duct blocks of an assembly stay ducts. Expected texts are the wording the
    /// U6 defaults chose (plan section 6), not read back from the code.
    /// </summary>
    internal static class UnitFamilyTests
    {
        public static void Run(string tempDirectory)
        {
            IndoorUnits();
            OutdoorUnits();
            NotUnits();
            LocalWallUnit();
            AssemblyParts();
            UntaggedPartsUnchanged();
            Aggregate();
            Workbook(tempDirectory);
        }

        private static void Describe(string name, TakeoffBlockInput block, string text, string unit)
        {
            Check.Case(name, () =>
            {
                EquipmentDescription description = TakeoffClassifier.DescribeEquipment(block);
                Check.Equal(name + " text", text, description.Text);
                Check.Equal(name + " unit", unit, description.Unit);
            });
        }

        private static TakeoffBlockInput Part(string name, string layer, string kind)
        {
            return new TakeoffBlockInput(name) { Layer = layer, UnitPartKind = kind };
        }

        private static void IndoorUnits()
        {
            Describe("u6 VRV wall", new TakeoffBlockInput("FCU - WALL - 2.2 kW"), "Dàn lạnh VRV treo tường Inverter 2.2 kW", "bộ");
            Describe("u6 VRV ducted", new TakeoffBlockInput("FCU-7.1 kW"), "Dàn lạnh VRV giấu trần nối ống gió Inverter 7.1 kW", "bộ");
            Describe("u6 VRV ducted 14.0", new TakeoffBlockInput("FCU-14.0 kW"), "Dàn lạnh VRV giấu trần nối ống gió Inverter 14 kW", "bộ");
            Describe("u6 VRV ducted 16", new TakeoffBlockInput("FCU-16 kW"), "Dàn lạnh VRV giấu trần nối ống gió Inverter 16 kW", "bộ");
            Describe("u6 local cassette", new TakeoffBlockInput("IU-CAS 5.0 kW"), "Dàn lạnh cục bộ Cassette âm trần 5 kW", "bộ");
            Describe("u6 local ducted", new TakeoffBlockInput("IU-12.5 kW"), "Dàn lạnh cục bộ giấu trần nối ống gió 12.5 kW", "bộ");
            Describe("u6 local ceiling", new TakeoffBlockInput("IU-Ap tran 7.1 kW"), "Dàn lạnh cục bộ áp trần 7.1 kW", "bộ");
            Describe("u6 local floor (capital KW)", new TakeoffBlockInput("IU-TU DUNG 10.0 KW"), "Dàn lạnh cục bộ tủ đứng 10 kW", "bộ");
            Describe("u6 packaged", new TakeoffBlockInput("IDU-120000 BTUH"), "Dàn lạnh cục bộ nối ống gió dạng packaged 120000 BTU/h", "bộ");
            // the cassette keeps its own wording, a placed unit's tag changes nothing for a named model
            Describe("u6 cassette unchanged", new TakeoffBlockInput("FCU-CAS-7.1 kW") { UnitKw = 7.1 },
                "Dàn lạnh VRV Cassette âm trần Inverter 7.1 kW", "bộ");
        }

        private static void OutdoorUnits()
        {
            Describe("u6 OU-NIV", new TakeoffBlockInput("OU-NIV 5.0 kW-Plan view"), "Dàn nóng cục bộ 5 kW", "bộ");
            Describe("u6 OU-NIV 14", new TakeoffBlockInput("OU-NIV 14 kW-Plan view"), "Dàn nóng cục bộ 14 kW", "bộ");
            Describe("u6 OU-HP", new TakeoffBlockInput("OU-HP 12.5 kW-Plan view"), "Dàn nóng cục bộ bơm nhiệt 12.5 kW", "bộ");
            Describe("u6 OU BTUH", new TakeoffBlockInput("OU-160000 BTUH"), "Dàn nóng cục bộ 160000 BTU/h", "bộ");
            Describe("u6 VRV ODU unchanged", new TakeoffBlockInput("ODU-10 HP"), "Dàn nóng ODU 10 HP", "bộ");
        }

        // Names that look alike but are not a unit of the plan keep the fallback (block name and CAD parameters, "cái").
        private static void NotUnits()
        {
            Describe("u6 chiller FCU-23.0 kW is not VRV ducted", new TakeoffBlockInput("FCU-23.0 kW"), "FCU-23.0 kW", "cái");
            Describe("u6 water FCU", new TakeoffBlockInput("Water-FCU 2.2 KW"), "Water-FCU 2.2 KW", "cái");
            Describe("u6 OU side view", new TakeoffBlockInput("OU-NIV 5.0 kW"), "OU-NIV 5.0 kW", "cái");
            Describe("u6 IU without kW", new TakeoffBlockInput("IU-CAS"), "IU-CAS", "cái");
        }

        private static void LocalWallUnit()
        {
            const string block = "HVAC-WALL MOUNTED UNIT FOR SCHEMATIC";
            Describe("u6 local wall by its tag", new TakeoffBlockInput(block) { UnitKw = 3.5 }.AddDynamicProperty("Visibility1", "9000/12000 btu/h"),
                "Dàn lạnh cục bộ treo tường 3.5 kW", "bộ");
            Describe("u6 local wall without a tag keeps the fallback",
                new TakeoffBlockInput(block).AddDynamicProperty("Visibility1", "9000/12000 btu/h"),
                block + "\nDynamic:Visibility1=9000/12000 btu/h", "cái");
        }

        private static void AssemblyParts()
        {
            Describe("u6 supply box", Part("Sa box-500x800x400", "EIA_1 SUPPLY AIR", "box"), "Hộp gió cấp 500x800x400 mm", "cái");
            Describe("u6 return box", Part("Ra box 400x500x300", "EIA_1 RETURN AIR", "box"), "Hộp gió hồi 400x500x300 mm", "cái");
            Describe("u6 box copy -2 joins its size", Part("Sa box-500x800x400-2", "EIA_1 SUPPLY AIR", "box"), "Hộp gió cấp 500x800x400 mm", "cái");
            Describe("u6 air box on the return layer", Part("Air box 500x1200x400", "EIA_1 RETURN AIR", "box"), "Hộp gió hồi 500x1200x400 mm", "cái");
            Describe("u6 VCD", Part("VCD D300", "EIA_1 SUPPLY AIR", "vcd"), "Van điều chỉnh lưu lượng gió (VCD) D300", "cái");
            Describe("u6 VCD on the return side is the same item", Part("VCD D300", "EIA_1 RETURN AIR", "vcd"),
                "Van điều chỉnh lưu lượng gió (VCD) D300", "cái");
            Describe("u6 dynamic VCD (tagged diffuser in the template)",
                Part("HVAC_VCD", "EIA_1 SUPPLY AIR", "diffuser").AddDynamicProperty("Distance1", "250"),
                "Van điều chỉnh lưu lượng gió (VCD) (HVAC_VCD)\nDynamic:Distance1=250", "cái");
            Describe("u6 supply diffuser, size from the visibility state",
                Part("Supply Air Diffuser", "EIA_1 SUPPLY AIR", "diffuser").AddDynamicProperty("Visibility1", "600x600"),
                "Miệng gió cấp 600x600 mm (Supply Air Diffuser)", "cái");
            Describe("u6 return grille",
                Part("Return Air Grill", "EIA_1 RETURN AIR", "diffuser").AddDynamicProperty("Visibility1", "600 x 300"),
                "Miệng gió hồi 600x300 mm (Return Air Grill)", "cái");
            Describe("u6 linear slot without a size keeps its parameters",
                Part("HVAC-Linear Slot Diffuser", "EIA_1 SUPPLY AIR", "diffuser").AddDynamicProperty("Distance1", "1200"),
                "Miệng gió cấp (HVAC-Linear Slot Diffuser)\nDynamic:Distance1=1200", "cái");
            Describe("u6 other part", Part("silencer", "EIA_1 OUTSIDE AIR", "diffuser"), "Phụ kiện ống gió gió tươi (silencer)", "cái");
            Describe("u6 part on another layer has no role", Part("Sa box-400x400x300", "0", "box"), "Hộp gió 400x400x300 mm", "cái");
        }

        // Without the HVACAI_UNITPART tag the same blocks keep the old fallback rows (another office's drawing is not reinterpreted).
        private static void UntaggedPartsUnchanged()
        {
            Describe("u6 untagged diffuser", new TakeoffBlockInput("Supply Air Diffuser") { Layer = "EIA_1 SUPPLY AIR" }
                .AddDynamicProperty("Visibility1", "600x600"), "Supply Air Diffuser\nDynamic:Visibility1=600x600", "cái");
            Describe("u6 untagged box", new TakeoffBlockInput("Sa box-500x800x400") { Layer = "EIA_1 SUPPLY AIR" }, "Sa box-500x800x400", "cái");
        }

        private static TakeoffResult AssemblyResult()
        {
            TakeoffBlockInput[] blocks =
            {
                new TakeoffBlockInput("FCU-7.1 kW") { UnitKw = 7.1, Layer = "EIA_1 MECHANICAL EQUIPMENT" },
                new TakeoffBlockInput("FCU-7.1 kW") { UnitKw = 7.1, Layer = "EIA_1 MECHANICAL EQUIPMENT" },
                Part("Ra box-500x900x400", "EIA_1 RETURN AIR", "box"),
                Part("Sa box-500x800x400", "EIA_1 SUPPLY AIR", "box"),
                Part("Sa box-500x800x400", "EIA_1 SUPPLY AIR", "box"),
                Part("Supply Air Diffuser", "EIA_1 SUPPLY AIR", "diffuser").AddDynamicProperty("Visibility1", "600x600"),
                Part("Supply Air Diffuser", "EIA_1 SUPPLY AIR", "diffuser").AddDynamicProperty("Visibility1", "600x600"),
                Part("Return Air Grill", "EIA_1 RETURN AIR", "diffuser").AddDynamicProperty("Visibility1", "600x600"),
                Part("VCD D300", "EIA_1 SUPPLY AIR", "vcd"),
                // a rigid duct of an assembly (REC_ block, tagged like a part) is a duct, never an equipment row
                new TakeoffBlockInput("REC_400x350") { Layer = "EIA_1 SUPPLY AIR", UnitPartKind = "diffuser", Distance3 = 1200 },
                new TakeoffBlockInput("OU-NIV 7.1 kW-Plan view"),
            };
            TakeoffCurveInput[] curves =
            {
                new TakeoffCurveInput("EIA_1 SUPPLY AIR", 1500) { UnitPartKind = "flex" },
                new TakeoffCurveInput("EIA_1 RETURN AIR", 1500) { UnitPartKind = "flex" },
                new TakeoffCurveInput("EIA_1 SUPPLY AIR", 2000) { UnitPartKind = "flex" },
                new TakeoffCurveInput("EIA_1 SUPPLY AIR", 900) { UnitPartKind = "duct" },
                // an untagged curve on the air layer is still reported as not exported
                new TakeoffCurveInput("EIA_1 SUPPLY AIR", 700),
            };
            return TakeoffAggregator.Aggregate(blocks, curves, TakeoffOptions.CreateDefault());
        }

        private static int Count(TakeoffResult result, string description)
        {
            EquipmentRow row = result.EquipmentRows.SingleOrDefault(r => r.Description == description);
            return row == null ? -1 : row.Count;
        }

        private static void Aggregate()
        {
            Check.Case("u6 aggregate", () =>
            {
                TakeoffResult result = AssemblyResult();
                Check.Equal("u6 units", 2, Count(result, "Dàn lạnh VRV giấu trần nối ống gió Inverter 7.1 kW"));
                Check.Equal("u6 outdoor", 1, Count(result, "Dàn nóng cục bộ 7.1 kW"));
                Check.Equal("u6 supply boxes", 2, Count(result, "Hộp gió cấp 500x800x400 mm"));
                Check.Equal("u6 return box", 1, Count(result, "Hộp gió hồi 500x900x400 mm"));
                Check.Equal("u6 diffusers", 2, Count(result, "Miệng gió cấp 600x600 mm (Supply Air Diffuser)"));
                Check.Equal("u6 grille", 1, Count(result, "Miệng gió hồi 600x600 mm (Return Air Grill)"));
                Check.Equal("u6 vcd", 1, Count(result, "Van điều chỉnh lưu lượng gió (VCD) D300"));
                Check.Equal("u6 equipment rows", 7, result.EquipmentRows.Count);
                Check.Sequence("u6 order: outdoor, indoor, then the air parts",
                    new[]
                    {
                        "Dàn nóng cục bộ 7.1 kW", "Dàn lạnh VRV giấu trần nối ống gió Inverter 7.1 kW", "Hộp gió cấp 500x800x400 mm",
                        "Hộp gió hồi 500x900x400 mm", "Miệng gió cấp 600x600 mm (Supply Air Diffuser)",
                        "Miệng gió hồi 600x600 mm (Return Air Grill)", "Van điều chỉnh lưu lượng gió (VCD) D300"
                    },
                    result.EquipmentRows.Select(r => r.Description));

                Check.Equal("u6 the assembly REC_ block is a duct", 1, result.DuctSizeRows.Count);
                Check.Near("u6 duct length", 1.2, result.DuctSizeRows[0].LengthMeters, 1e-9);

                Check.Equal("u6 one flexible duct row", 1, result.FlexRows.Count);
                Check.Equal("u6 flexible duct wording", TakeoffAggregator.FlexDuctDescription, result.FlexRows[0].Description);
                Check.Near("u6 flexible duct metres", 5.0, result.FlexRows[0].LengthMeters, 1e-9);
                Check.Equal("u6 flexible duct terms", 3, result.FlexRows[0].Terms.Count);
                Check.Equal("u6 flex is no pipe row", 0, result.CopperRows.Count + result.UpvcRows.Count + result.SteelRows.Count + result.OtherRows.Count);
                Check.Equal("u6 assembly outline skipped", 1, result.SkippedAssemblyOutlineCount);
                Check.Equal("u6 only the untagged curve is not exported", 1, result.NotExportedCurveCount);

                TakeoffResult none = TakeoffAggregator.Aggregate(new TakeoffBlockInput[0], new TakeoffCurveInput[0], TakeoffOptions.CreateDefault());
                Check.Equal("u6 no flex row without parts", 0, none.FlexRows.Count);
                Check.Equal("u6 no skipped outline without parts", 0, none.SkippedAssemblyOutlineCount);
            });
        }

        private static void Workbook(string tempDirectory)
        {
            Check.Case("u6 workbook", () =>
            {
                TakeoffResult result = AssemblyResult();
                string path = Path.Combine(tempDirectory, "u6.xml");
                TakeoffWorkbookWriter.Write(path, result);
                WorkbookModel model = WorkbookModel.Load(path);
                List<RowInfo> rows = model.Main.Rows.Values.ToList();
                int ducts = rows.FindIndex(r => r.Text('A') == "I.2");
                int pipes = rows.FindIndex(r => r.Text('A') == "I.3");
                int flex = rows.FindIndex(r => r.Text('B') == TakeoffAggregator.FlexDuctDescription);
                Check.True("u6 flex row between I.2 and I.3", ducts >= 0 && ducts < flex && flex < pipes, ducts + "/" + flex + "/" + pipes);
                RowInfo row = rows[flex];
                Check.Equal("u6 flex unit", "m", row.Text('E'));
                Check.Equal("u6 flex formula", "=(1.5+1.5+2)*R6C6", row['F'].Formula);
                Check.Near("u6 flex value", 5.0, double.Parse(row.Text('F'), System.Globalization.CultureInfo.InvariantCulture), 1e-9);
                Check.True("u6 box row in I.1", rows.Take(ducts).Any(r => r.Text('B') == "Hộp gió cấp 500x800x400 mm" && r.Text('E') == "cái"));
            });
        }
    }
}
