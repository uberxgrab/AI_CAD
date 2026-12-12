using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace HvacAiCadAddin.Units
{
    // AutoCAD-free core of HVACPLACEUNITS: which indoor unit (Daikin VRV IV cassette) a room needs, and
    // where in the room polygon the units go. Plain doubles only, so a console test project links this
    // file (tests/UnitCoreTests). Coordinates are drawing units (mm).

    /// <summary>One block of a unit family: Daikin capacity index, nominal kW and the template block name.</summary>
    public sealed class UnitModel
    {
        /// <summary>Daikin capacity index; 0 for a family without one (local units).</summary>
        public int Index;
        public double Kw;
        public string BlockName;

        /// <summary>Capacity in BTU/h for the packaged `IDU-` units (0 otherwise).</summary>
        public int Btuh;

        /// <summary>Visibility state of a dynamic block shared by the models (local wall unit); null when the block name is the model.</summary>
        public string Visibility;

        /// <summary>
        /// Own footprint from the block extents (width along block X, depth along block Y, centre in block coordinates); used when
        /// <see cref="Width"/> is above zero, else the family's body is used (the cassettes).
        /// </summary>
        public double Width;
        public double Depth;
        public double CentreX;
        public double CentreY;
    }

    public enum UnitSystem { Vrv, Local }

    public enum UnitMount { Cassette, Wall, Ducted, CeilingSuspended, FloorStanding, Packaged }

    /// <summary>
    /// A family of indoor unit blocks. The body is a square of <see cref="Width"/> x <see cref="Height"/>
    /// whose centre is at (<see cref="CentreX"/>, <see cref="CentreY"/>) in block coordinates (the template cassettes have
    /// their base point at the middle of the body's -X edge, plan F0). Families added for the unit-families plan carry their footprint
    /// per model (<see cref="UnitModel.Width"/>); read it with <see cref="WidthOf"/> and the other *Of methods. A cassette model whose
    /// block definition is in the drawing gets its footprint from there (<see cref="UnitFootprint"/>, plan F0).
    /// </summary>
    public sealed class UnitFamily
    {
        public string Name;
        public double Width;
        public double Height;
        public double CentreX;
        public double CentreY;
        public UnitModel[] Models;

        public UnitSystem System = UnitSystem.Vrv;
        public UnitMount Mount = UnitMount.Cassette;

        /// <summary>True when UnitSettings.MaxIndex limits the models (the cassettes; the other families offer every model).</summary>
        public bool UsesMaxIndex;

        /// <summary>The base point convention, in words (block coordinates).</summary>
        public string BasePoint;

        public double WidthOf(UnitModel model) { return model != null && model.Width > 0 ? model.Width : Width; }
        public double HeightOf(UnitModel model) { return model != null && model.Width > 0 ? model.Depth : Height; }
        public double CentreXOf(UnitModel model) { return model != null && model.Width > 0 ? model.CentreX : CentreX; }
        public double CentreYOf(UnitModel model) { return model != null && model.Width > 0 ? model.CentreY : CentreY; }
    }

    /// <summary>
    /// Plan F0: the body of a unit block read from its definition in the drawing, so drawings that still hold an older definition of a
    /// cassette (base point at the middle of the top edge) place as well as the new one (base point at the middle of the -X edge). The
    /// AutoCAD side passes the closed outlines of the definition (vertex lists in block coordinates); texts, stubs and open curves are left out.
    /// </summary>
    public static class UnitFootprint
    {
        /// <summary>
        /// The body: the bounding box of the closed outline of largest area, as { width (block X), depth (block Y), centre x, centre y };
        /// null when no outline has an area (the catalog footprint is used then).
        /// </summary>
        public static double[] Body(IEnumerable<double[][]> closedOutlines)
        {
            double[][] best = null;
            double bestArea = 1.0;
            if (closedOutlines == null)
                return null;
            foreach (double[][] outline in closedOutlines)
            {
                if (outline == null || outline.Length < 3)
                    continue;
                double twice = 0;
                for (int i = 0; i < outline.Length; i++)
                {
                    double[] a = outline[i], b = outline[(i + 1) % outline.Length];
                    twice += a[0] * b[1] - b[0] * a[1];
                }

                double area = Math.Abs(twice) / 2;
                if (area > bestArea)
                {
                    bestArea = area;
                    best = outline;
                }
            }

            if (best == null)
                return null;
            double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
            foreach (double[] p in best)
            {
                minX = Math.Min(minX, p[0]);
                maxX = Math.Max(maxX, p[0]);
                minY = Math.Min(minY, p[1]);
                maxY = Math.Max(maxY, p[1]);
            }

            return new[] { maxX - minX, maxY - minY, (minX + maxX) / 2, (minY + maxY) / 2 };
        }

        /// <summary>
        /// A copy of <paramref name="model"/> (or a bare model of <paramref name="blockName"/> when it is null) with the footprint
        /// <paramref name="body"/> of <see cref="Body"/>; the model itself when <paramref name="body"/> is null.
        /// </summary>
        public static UnitModel Apply(UnitModel model, string blockName, double[] body)
        {
            if (body == null || body.Length < 4 || body[0] <= 0 || body[1] <= 0)
                return model;
            UnitModel copy = model == null
                ? new UnitModel { BlockName = blockName }
                : new UnitModel { Index = model.Index, Kw = model.Kw, BlockName = model.BlockName, Btuh = model.Btuh, Visibility = model.Visibility };
            copy.Width = body[0];
            copy.Depth = body[1];
            copy.CentreX = body[2];
            copy.CentreY = body[3];
            return copy;
        }
    }

    public static class UnitCatalog
    {
        /// <summary>
        /// FCU-CAS-n kW of CAD\MEP_DWT_3.dwg (blocks changed by the user 06/12, plan F0): 950 x 950 plan view, body spans x = 0..950 and
        /// y = -475..475; the base point is the middle of the body's -X edge, the pipe connection. Only the fallback: the footprint is read
        /// from the block definition in the drawing when it is there (UnitFootprint). The template has no 71 (8.0 kW) or 15/20 cassette,
        /// so those are not offered.
        /// </summary>
        public static readonly UnitFamily Cassette = new UnitFamily
        {
            Name = "FCU-CAS",
            UsesMaxIndex = true,
            BasePoint = "middle of the -X edge (pipe connection), body x = 0..950, y = -475..475",
            Width = 950,
            Height = 950,
            CentreX = 475,
            CentreY = 0,
            Models = new[]
            {
                new UnitModel { Index = 25, Kw = 2.8, BlockName = "FCU-CAS-2.8 kW" },
                new UnitModel { Index = 32, Kw = 3.6, BlockName = "FCU-CAS-3.6 kW" },
                new UnitModel { Index = 40, Kw = 4.5, BlockName = "FCU-CAS-4.5 kW" },
                new UnitModel { Index = 50, Kw = 5.6, BlockName = "FCU-CAS-5.6 kW" },
                new UnitModel { Index = 63, Kw = 7.1, BlockName = "FCU-CAS-7.1 kW" },
                new UnitModel { Index = 80, Kw = 9.0, BlockName = "FCU-CAS-9.0 kW" },
                new UnitModel { Index = 100, Kw = 11.2, BlockName = "FCU-CAS-11.2 kW" },
                new UnitModel { Index = 125, Kw = 14.0, BlockName = "FCU-CAS-14 kW" },
                new UnitModel { Index = 140, Kw = 16.0, BlockName = "FCU-CAS-16 kW" }
            }
        };

        // ---- the other families of docs/UNIT_FAMILIES_PLAN.md (footprints from the block extents of CAD\MEP_DWT_3.dwg)

        private static UnitModel M(int index, double kw, string block, double w, double d, double cx, double cy)
        {
            return new UnitModel { Index = index, Kw = kw, BlockName = block, Width = w, Depth = d, CentreX = cx, CentreY = cy };
        }

        private static string Kw(double kw)
        {
            return kw.ToString("0.0", CultureInfo.InvariantCulture);
        }

        /// <summary>`FCU - WALL - n kW`: back at y = 0, front towards -Y, centred on x.</summary>
        public static readonly UnitFamily VrvWall = new UnitFamily
        {
            Name = "FCU-WALL", System = UnitSystem.Vrv, Mount = UnitMount.Wall, Width = 1050, Height = 230, CentreY = -115,
            BasePoint = "middle of the back edge, body y = -230..0",
            Models = new[]
            {
                M(20, 2.2, "FCU - WALL - 2.2 kW", 795, 230, 0, -115), M(25, 2.8, "FCU - WALL - 2.8 kW", 795, 230, 0, -115),
                M(32, 3.6, "FCU - WALL - 3.6 kW", 795, 230, 0, -115), M(40, 4.5, "FCU - WALL - 4.5 kW", 1050, 230, 0, -115),
                M(50, 5.6, "FCU - WALL - 5.6 kW", 1050, 230, 0, -115), M(63, 7.1, "FCU - WALL - 7.1 kW", 1050, 230, 0, -115)
            }
        };

        /// <summary>`FCU-n kW` (VRV ducted; the names are not uniform: `FCU-16 kW`, `FCU-14.0 kW`).</summary>
        public static readonly UnitFamily VrvDucted = new UnitFamily
        {
            Name = "FCU-DUCT", System = UnitSystem.Vrv, Mount = UnitMount.Ducted, Width = 1506, Height = 850, CentreY = 66,
            BasePoint = "near the middle of the body, centre offset in the model",
            Models = new[]
            {
                M(20, 2.2, "FCU-2.2 kW", 656, 849, -12, 58.5), M(25, 2.8, "FCU-2.8 kW", 656, 849, -12, 58.5),
                M(32, 3.6, "FCU-3.6 kW", 656, 849, -12, 66.5), M(40, 4.5, "FCU-4.5 kW", 806, 850, -12, 59),
                M(50, 5.6, "FCU-5.6 kW", 1106, 850, -12, 31), M(63, 7.1, "FCU-7.1 kW", 1106, 849, -12, 66),
                M(80, 9.0, "FCU-9.0 kW", 1106, 850, -12, 66), M(100, 11.2, "FCU-11.2 kW", 1506, 850, -12, 66),
                M(125, 14.0, "FCU-14.0 kW", 1506, 850, -12, 66), M(140, 16.0, "FCU-16 kW", 1656, 850, -12, 59),
                M(200, 22.4, "FCU-22.4 kW", 1480, 1260, -50, 0), M(250, 28.0, "FCU-28.0 kW", 1480, 1260, -50, 0)
            }
        };

        /// <summary>
        /// `FCU-CES-n kW`: Daikin VRV ceiling-suspended units (FXHQ32MAVE / 63MAVE / 100MAVE, FXHQ125AVM / 140AVM; blocks added to the template
        /// by the user 12/12, not dynamic, no attributes). Base point at the middle of the back edge, body y = -681..0, front towards -Y (as
        /// `FCU - WALL - n kW`), so it is placed back on the wall by UnitWalls.PlaceBacked like IU-AP-TRAN, with the same default wall distance (UnitGrid.DefaultWallMm(false)). The kW is the one in the block name (user decision
        /// 12/12: 14.1 and 15.5, not the 14.0 / 16.0 of the other families); the index is the one of the model code.
        /// </summary>
        public static readonly UnitFamily VrvCeiling = new UnitFamily
        {
            Name = "FCU-CES", System = UnitSystem.Vrv, Mount = UnitMount.CeilingSuspended, Width = 1590, Height = 681, CentreY = -340.5,
            BasePoint = "middle of the back edge, body y = -681..0",
            Models = new[]
            {
                M(32, 3.6, "FCU-CES-3.6 kW", 960, 681, 0, -340.5), M(63, 7.1, "FCU-CES-7.1 kW", 1160, 681, 0, -340.5),
                M(100, 11.2, "FCU-CES-11.2 kW", 1400, 681, 0, -340.5), M(125, 14.1, "FCU-CES-14.1 kW", 1590, 681, 0, -340.5),
                M(140, 15.5, "FCU-CES-15.5 kW", 1590, 681, 0, -340.5)
            }
        };

        /// <summary>Capacities of the local `IU-` blocks (the template has no other sizes).</summary>
        private static readonly double[] LocalKw = { 5.0, 6.0, 7.1, 10.0, 12.5, 14.0 };

        private static UnitModel[] LocalModels(string prefix, string suffix, Func<double, double[]> footprint)
        {
            UnitModel[] models = new UnitModel[LocalKw.Length];
            for (int i = 0; i < LocalKw.Length; i++)
            {
                double[] f = footprint(LocalKw[i]);
                models[i] = M(0, LocalKw[i], prefix + Kw(LocalKw[i]) + suffix, f[0], f[1], f[2], f[3]);
            }

            return models;
        }

        /// <summary>Local ducted `IU-n kW` (the bodies of the VRV ducted ones).</summary>
        public static readonly UnitFamily LocalDucted = new UnitFamily
        {
            Name = "IU-DUCT", System = UnitSystem.Local, Mount = UnitMount.Ducted, Width = 1106, Height = 850, CentreY = 66,
            BasePoint = "near the middle of the body, centre offset in the model",
            Models = LocalModels("IU-", " kW", kw => new[]
            {
                kw < 8 ? 1106.0 : 1506.0, kw == 6.0 || kw == 14.0 ? 849.0 : 850.0, -12, kw == 6.0 || kw == 14.0 ? 59.0 : 66.0
            })
        };

        /// <summary>Local cassette `IU-CAS n kW` (same body and base point as `FCU-CAS-n kW`, so the cassette footprint).</summary>
        public static readonly UnitFamily LocalCassette = new UnitFamily
        {
            Name = "IU-CAS", System = UnitSystem.Local, Mount = UnitMount.Cassette, Width = 950, Height = 950, CentreX = 475, CentreY = 0,
            BasePoint = "middle of the -X edge (pipe connection), body x = 0..950, y = -475..475",
            Models = LocalModels("IU-CAS ", " kW", kw => new[] { 0.0, 0, 0, 0 })
        };

        /// <summary>Local ceiling-suspended `IU-Ap tran n kW`: base point at the left end of the body.</summary>
        public static readonly UnitFamily LocalCeiling = new UnitFamily
        {
            Name = "IU-AP-TRAN", System = UnitSystem.Local, Mount = UnitMount.CeilingSuspended, Width = 1159, Height = 960, CentreY = 0,
            BasePoint = "middle of the left end, body x = 0..1159",
            Models = LocalModels("IU-Ap tran ", " kW", kw => new[] { 1159.0, kw < 7 ? 960.0 : kw < 8 ? 1270.0 : 1590.0, 579.5, 0 })
        };

        /// <summary>Local floor-standing `IU-TU DUNG n KW` (capital KW in the template): base point at the left end.</summary>
        public static readonly UnitFamily LocalFloor = new UnitFamily
        {
            Name = "IU-TU-DUNG", System = UnitSystem.Local, Mount = UnitMount.FloorStanding, Width = 576, Height = 600, CentreY = 0,
            BasePoint = "middle of the left end, body x = 0..width",
            Models = LocalModels("IU-TU DUNG ", " KW", kw => kw < 8 ? new[] { 576.0, 600, 288, 0 } : new[] { 656.0, 600, 328, 0 })
        };

        /// <summary>The dynamic block of the local wall unit and its two visibility states (the model is a state).</summary>
        public const string LocalWallBlock = "HVAC-WALL MOUNTED UNIT FOR SCHEMATIC";
        public const string LocalWallSmall = "9000/12000 btu/h";
        public const string LocalWallLarge = "15000/18000/24000 btu/h";

        private static UnitModel WallModel(double kw)
        {
            return new UnitModel
            {
                Index = 0, Kw = kw, BlockName = LocalWallBlock, Visibility = kw <= 3.5 ? LocalWallSmall : LocalWallLarge,
                Width = 1050, Depth = 230, CentreX = -5, CentreY = -115
            };
        }

        /// <summary>Local wall unit (assumption A of the plan: 2.5 / 3.5 / 5.0 / 6.0 / 7.1 kW).</summary>
        public static readonly UnitFamily LocalWall = new UnitFamily
        {
            Name = "IU-WALL", System = UnitSystem.Local, Mount = UnitMount.Wall, Width = 1050, Height = 230, CentreY = -115,
            BasePoint = "middle of the back edge, body y = -230..0",
            Models = new[] { WallModel(2.5), WallModel(3.5), WallModel(5.0), WallModel(6.0), WallModel(7.1) }
        };

        public const double BtuhPerKw = 3412.14;

        private static UnitModel Idu(int btuh, double w, double d, double cx, double cy)
        {
            return new UnitModel
            {
                Index = 0, Btuh = btuh, Kw = btuh / BtuhPerKw, BlockName = "IDU-" + btuh.ToString(CultureInfo.InvariantCulture) + " BTUH",
                Width = w, Depth = d, CentreX = cx, CentreY = cy
            };
        }

        /// <summary>Local packaged ducted `IDU-n BTUH`: base point at the right end of the body.</summary>
        public static readonly UnitFamily Packaged = new UnitFamily
        {
            Name = "IDU", System = UnitSystem.Local, Mount = UnitMount.Packaged, Width = 2080, Height = 944, CentreY = 0,
            BasePoint = "middle of the right end, body x = -width..0",
            Models = new[]
            {
                Idu(100000, 1430, 977, -715, -16.5), Idu(120000, 2080, 944, -1040, 0), Idu(160000, 2080, 944, -1040, 0),
                Idu(180000, 2295, 944, -1147.5, 0), Idu(200000, 2295, 944, -1147.5, 0)
            }
        };

        /// <summary>The families the dialogs offer (step U3 of the unit-families plan places all of them; the cassette stays the default).</summary>
        public static UnitFamily[] Families { get { return AllFamilies; } }

        /// <summary>Every family of the catalog, VRV first.</summary>
        public static readonly UnitFamily[] AllFamilies =
        {
            Cassette, VrvWall, VrvDucted, VrvCeiling, LocalCassette, LocalWall, LocalDucted, LocalCeiling, LocalFloor, Packaged
        };

        /// <summary>The family of a name (case-insensitive); the cassette when unknown.</summary>
        public static UnitFamily Find(string name)
        {
            return TryFind(name) ?? Cassette;
        }

        /// <summary>The family chosen for one room (null or unknown name: the project default of the settings).</summary>
        public static UnitFamily FamilyFor(string roomFamily, UnitSettings settings)
        {
            return TryFind(roomFamily) ?? Find(settings == null ? null : settings.Family);
        }

        /// <summary>The family that has a model drawn with this block (the local wall units share one block), or null.</summary>
        public static UnitFamily FamilyOfBlock(string blockName)
        {
            if (string.IsNullOrEmpty(blockName))
                return null;
            foreach (UnitFamily family in AllFamilies)
            {
                foreach (UnitModel model in family.Models)
                {
                    if (string.Equals(model.BlockName, blockName, StringComparison.OrdinalIgnoreCase))
                        return family;
                }
            }

            return null;
        }

        /// <summary>
        /// The key a room pins a model with (HVACLOADUNITS, the AI's per-room model; plan P1 of docs/AI_EDIT_FLEX_PLAN.md): the Daikin index, or for a
        /// family without one (the local units, index 0) 1000 + ten times the kW (7.1 kW = 1071), so every model of every family can be pinned.
        /// </summary>
        public static int PinKeyOf(UnitModel model)
        {
            return model == null ? 0 : model.Index > 0 ? model.Index : 1000 + (int)Math.Round(model.Kw * 10);
        }

        /// <summary>The model of a family with this pin key (<see cref="PinKeyOf"/>), or null (0: none).</summary>
        public static UnitModel ModelOfPin(UnitFamily family, int pin)
        {
            if (family == null || pin <= 0)
                return null;
            foreach (UnitModel model in family.Models)
            {
                if (PinKeyOf(model) == pin)
                    return model;
            }

            return null;
        }

        /// <summary>The model of a family with this capacity in kW (within 0.06 kW: 7.1, 29.3 for IDU-100000 BTUH), or null.</summary>
        public static UnitModel ModelOfKw(UnitFamily family, double kw)
        {
            if (family == null || double.IsNaN(kw) || double.IsInfinity(kw))
                return null;
            UnitModel best = null;
            foreach (UnitModel model in family.Models)
            {
                if (Math.Abs(model.Kw - kw) <= 0.06 && (best == null || Math.Abs(model.Kw - kw) < Math.Abs(best.Kw - kw)))
                    best = model;
            }

            return best;
        }

        /// <summary>"2.8, 3.6, 4.5 kW": the capacities of a family, for the messages that refuse a model.</summary>
        public static string KwListText(UnitFamily family)
        {
            List<string> values = new List<string>();
            foreach (UnitModel model in family.Models)
                values.Add(model.Kw.ToString("0.0##", CultureInfo.InvariantCulture));
            return string.Join(", ", values.ToArray()) + " kW";
        }

        /// <summary>The family of a name (case-insensitive), or null.</summary>
        public static UnitFamily TryFind(string name)
        {
            foreach (UnitFamily family in AllFamilies)
            {
                if (string.Equals(family.Name, name, StringComparison.OrdinalIgnoreCase))
                    return family;
            }

            return null;
        }
    }

    /// <summary>HVACPLACEUNITS values remembered between runs, and the names of the data it uses.</summary>
    public sealed class UnitSettings
    {
        /// <summary>The layer the template uses for its indoor units.</summary>
        public const string UnitLayer = "EIA_1 MECHANICAL EQUIPMENT";

        /// <summary>Colour of the layer when the template has none.</summary>
        public const short UnitLayerColor = 4;

        /// <summary>Extended-data application the placed units are tagged with.</summary>
        public const string PlacedApp = "HVACAI_PLACED";

        /// <summary>
        /// Draft units of the HVACLOADUNITS review (phase D1): [room id][1071 index][1040 kW][1070 n][1070 of] as HVACAI_PLACED, then
        /// [1040 x][1040 y][1040 rotation] of the insertion when placed and [1000 handle of the room outline].
        /// </summary>
        public const string DraftApp = "HVACAI_UNITDRAFT";

        /// <summary>
        /// Extended-data application of the parts of a ducted unit's assembly (boxes, diffusers, VCDs, flexible ducts; unit-families plan U3):
        /// [room id][1070 unit number][kind][part id]. A rerun for the same room replaces them; HVACQTO counts them by kind.
        /// </summary>
        public const string PartApp = "HVACAI_UNITPART";

        /// <summary>The same parts as drafts of the HVACLOADUNITS review: [room id][unit number][kind][part id][handle of the room outline].</summary>
        public const string PartDraftApp = "HVACAI_UNITPARTDRAFT";

        /// <summary>Extended-data application of the room polylines (HVACROOMS).</summary>
        public const string RoomApp = "HVACAI_ROOM";

        /// <summary>Extended-data application of the room load (heat-load command).</summary>
        public const string LoadApp = "HVACAI_LOAD";

        public const string RoomLayer = "HVAC-ROOM";

        /// <summary>Minimum distance to the walls (mm); -1 = the family default (<see cref="UnitGrid.DefaultWallMm"/>). Section 3 of docs/UNIT_SPACING_PLAN.md.</summary>
        public double WallMm = -1;

        /// <summary>Clear distance between neighbours in a row (mm); 0 = auto (equal spread).</summary>
        public double GapAlongMm;

        /// <summary>Clear distance between rows (mm); 0 = auto.</summary>
        public double GapAcrossMm;

        /// <summary>Number of rows; 0 = auto.</summary>
        public int Rows;

        /// <summary>Facing of the rows (docs/UNIT_FACING_PLAN.md F1): "same" (default, as before), "face" or "back"; ducted units and cassettes only.</summary>
        public string RowFacing = UnitSpacing.FacingSame;

        /// <summary>B1 (docs/UNIT_BACKGAP_PLAN.md): clear distance between two rows whose backs face each other (mm); 0 = not set (file line gapback=).</summary>
        public double GapBackMm;

        /// <summary>True when WallMm came only from the old clearance setting (key clearance=, untouched dialog value, bridge clearance):
        /// it then applies to NON-ducted units only (user rule 05/12: ducted units get a wall distance only from an explicit wall / wall_mm).</summary>
        public bool WallIsLegacyClearance;

        /// <summary>The old setting: the wall distance of NON-ducted units (sets <see cref="WallMm"/> with <see cref="WallIsLegacyClearance"/>).
        /// Reads the default of a non-wall family when nothing is set; a negative value is invalid.</summary>
        public double Clearance
        {
            get { return WallMm >= 0 ? WallMm : WallMm == -1 ? UnitGrid.DefaultWallMm(false) : WallMm; }
            set { WallMm = value < 0 || double.IsNaN(value) ? -2 : value; WallIsLegacyClearance = true; }
        }

        /// <summary>The wall distance for a family: the set value, else the family default (0 for wall units, 2000 for the others).</summary>
        public double WallFor(UnitFamily family)
        {
            return WallMm >= 0 ? WallMm : UnitGrid.DefaultWallMm(family != null && family.Mount == UnitMount.Wall);
        }

        /// <summary>The largest Daikin index a room may use for one unit.</summary>
        public int MaxIndex = 140;

        /// <summary>A unit may be this fraction smaller than the load it serves (0.03 = 3 percent).</summary>
        public double Tolerance = 0.03;

        public int MaxUnitsPerRoom = 6;

        public string Family = UnitCatalog.Cassette.Name;

        public bool IsValid(out string error)
        {
            error = null;
            string gapWarning;
            if (double.IsNaN(WallMm) || (WallMm != -1 && !UnitGrid.ValidWall(WallMm)))
                error = "The wall clearance must be between 0 and 5000 mm.";
            else if (!UnitGrid.ValidGap(GapAlongMm, out gapWarning))
                error = "The gap along must be 0 (auto) or 300 to 10000 mm.";
            else if (!UnitGrid.ValidGap(GapAcrossMm, out gapWarning))
                error = "The gap across must be 0 (auto) or 300 to 10000 mm.";
            else if (!UnitGrid.ValidRows(Rows))
                error = "The number of rows must be between 0 (auto) and 10.";
            else if (UnitSpacing.NormalizeFacing(RowFacing) == null)
                error = "The row facing must be same, face or back.";
            else if (!UnitGrid.ValidGap(GapBackMm, out gapWarning))
                error = "The back gap must be 0 (not set) or 300 to 10000 mm.";
            else if (double.IsNaN(Tolerance) || Tolerance < 0 || Tolerance > 0.5)
                error = "The tolerance must be between 0 and 50 percent.";
            else if (MaxUnitsPerRoom < 1 || MaxUnitsPerRoom > 50)
                error = "The most units per room must be between 1 and 50.";
            else if (MaxIndex < UnitCatalog.Find(Family).Models[0].Index)
                error = "The largest index is smaller than the smallest unit.";
            return error == null;
        }

        /// <summary>
        /// S5, the placement dialog's four spacing fields as text (comma or point as the decimal mark): the wall distance is stored only when
        /// <paramref name="wallExplicit"/> (the user changed it or it was already set; else WallMm stays -1, the family default); a gap is 0
        /// (auto) or 300 to 10000 (a value in (0, 300) is accepted with <paramref name="warning"/>); rows a whole 0 to 10. Returns false with
        /// <paramref name="error"/> and changes nothing when a field is refused.
        /// </summary>
        public bool TryApplySpacingText(string wallText, bool wallExplicit, string gapAlongText, string gapAcrossText, string rowsText,
            out string error, out string warning)
        {
            error = null;
            warning = null;
            double wall = -1, along = 0, across = 0;
            int rows = 0;
            string note;
            if (wallExplicit && (!TryNumber(Fix(wallText), out wall) || !UnitGrid.ValidWall(wall)))
                error = "The wall distance must be between 0 and 5000 mm.";
            else if (!TryNumber(Fix(gapAlongText), out along) || !UnitGrid.ValidGap(along, out note))
                error = "The gap along must be 0 (auto) or 300 to 10000 mm.";
            else if (!TryNumber(Fix(gapAcrossText), out across) || !UnitGrid.ValidGap(across, out note))
                error = "The gap across must be 0 (auto) or 300 to 10000 mm.";
            else if (!int.TryParse(Fix(rowsText), NumberStyles.Integer, CultureInfo.InvariantCulture, out rows) || !UnitGrid.ValidRows(rows))
                error = "The number of rows must be a whole number from 0 (auto) to " + UnitGrid.RowsMax.ToString(CultureInfo.InvariantCulture) + ".";
            if (error != null)
                return false;

            if ((along > 0 && along < UnitGrid.GapMin) || (across > 0 && across < UnitGrid.GapMin))
                warning = "A gap below " + UnitGrid.GapMin.ToString("0", CultureInfo.InvariantCulture) + " mm is accepted but the units will be tight.";
            if (wallExplicit)
            {
                WallMm = wall;
                WallIsLegacyClearance = false;
            }
            GapAlongMm = along;
            GapAcrossMm = across;
            Rows = rows;
            return true;
        }

        /// <summary>
        /// B2 (docs/UNIT_BACKGAP_PLAN.md): the placement dialog's "Back gap" field as text (comma or point as the decimal mark; empty = 0, not
        /// set): 0 or 300 to 10000 (a value in (0, 300) is accepted with <paramref name="warning"/>). Returns false with <paramref name="error"/>
        /// and changes nothing when the text is refused.
        /// </summary>
        public bool TryApplyGapBackText(string gapBackText, out string error, out string warning)
        {
            error = null;
            warning = null;
            string text = Fix(gapBackText);
            double back = 0;
            string note;
            if (text.Length > 0 && (!TryNumber(text, out back) || !UnitGrid.ValidGap(back, out note)))
            {
                error = "The back gap must be 0 (not set) or 300 to 10000 mm.";
                return false;
            }

            if (back > 0 && back < UnitGrid.GapMin)
                warning = "A gap below " + UnitGrid.GapMin.ToString("0", CultureInfo.InvariantCulture) + " mm is accepted but the units will be tight.";
            GapBackMm = back;
            return true;
        }

        private static string Fix(string text)
        {
            return (text ?? "").Trim().Replace(',', '.');
        }

        public string Serialize()
        {
            StringBuilder text = new StringBuilder();
            text.Append(WallIsLegacyClearance && WallMm >= 0 ? "clearance=" : "wall=").Append(WallMm.ToString("R", CultureInfo.InvariantCulture)).Append('\n');
            text.Append("gapalong=").Append(GapAlongMm.ToString("R", CultureInfo.InvariantCulture)).Append('\n');
            text.Append("gapacross=").Append(GapAcrossMm.ToString("R", CultureInfo.InvariantCulture)).Append('\n');
            text.Append("rows=").Append(Rows.ToString(CultureInfo.InvariantCulture)).Append('\n');
            text.Append("row_facing=").Append(UnitSpacing.NormalizeFacing(RowFacing) ?? UnitSpacing.FacingSame).Append('\n');
            if (GapBackMm > 0)      // B1: written only when set, so a file without a back gap stays as before
                text.Append("gapback=").Append(GapBackMm.ToString("R", CultureInfo.InvariantCulture)).Append('\n');
            text.Append("maxindex=").Append(MaxIndex.ToString(CultureInfo.InvariantCulture)).Append('\n');
            text.Append("tolerance=").Append(Tolerance.ToString("R", CultureInfo.InvariantCulture)).Append('\n');
            text.Append("maxunits=").Append(MaxUnitsPerRoom.ToString(CultureInfo.InvariantCulture)).Append('\n');
            text.Append("family=").Append((Family ?? "").Replace('\n', ' ').Replace('\r', ' ')).Append('\n');
            return text.ToString();
        }

        /// <summary>Never throws: unknown keys and bad values keep the defaults.</summary>
        public static UnitSettings Deserialize(string text)
        {
            UnitSettings settings = new UnitSettings();
            if (string.IsNullOrEmpty(text))
                return settings;

            foreach (string rawLine in text.Split('\n'))
            {
                string line = rawLine.TrimEnd('\r');
                int equals = line.IndexOf('=');
                if (equals <= 0)
                    continue;
                string key = line.Substring(0, equals).Trim();
                string value = line.Substring(equals + 1).Trim();
                double number;
                int whole;
                switch (key)
                {
                    case "clearance":
                    case "wall":
                        if (TryNumber(value, out number) && ((number >= 0 && number <= 5000) || (key == "wall" && number == -1)))
                        {
                            settings.WallMm = number;
                            settings.WallIsLegacyClearance = key == "clearance";
                        }
                        break;
                    case "gapalong":
                        string ignored;
                        if (TryNumber(value, out number) && UnitGrid.ValidGap(number, out ignored))
                            settings.GapAlongMm = number;
                        break;
                    case "gapacross":
                        if (TryNumber(value, out number) && UnitGrid.ValidGap(number, out ignored))
                            settings.GapAcrossMm = number;
                        break;
                    case "gapback":
                        if (TryNumber(value, out number) && UnitGrid.ValidGap(number, out ignored))
                            settings.GapBackMm = number;
                        break;
                    case "rows":
                        if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out whole) && UnitGrid.ValidRows(whole))
                            settings.Rows = whole;
                        break;
                    case "row_facing":
                        if (UnitSpacing.NormalizeFacing(value) != null)
                            settings.RowFacing = UnitSpacing.NormalizeFacing(value);
                        break;
                    case "maxindex":
                        if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out whole) && whole > 0)
                            settings.MaxIndex = whole;
                        break;
                    case "tolerance":
                        if (TryNumber(value, out number) && number >= 0 && number <= 0.5)
                            settings.Tolerance = number;
                        break;
                    case "maxunits":
                        if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out whole) && whole >= 1 && whole <= 50)
                            settings.MaxUnitsPerRoom = whole;
                        break;
                    case "family":
                        if (value.Length > 0)
                            settings.Family = value;
                        break;
                }
            }

            return settings;
        }

        private static bool TryNumber(string text, out double value)
        {
            return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
                && !double.IsNaN(value) && !double.IsInfinity(value);
        }
    }

    /// <summary>Reads the HVACAI_ROOM and HVACAI_LOAD extended data (values after the application name).</summary>
    public static class RoomTags
    {
        public sealed class RoomTag
        {
            public string Id;
            public string Kind;
            public string Name;
            public double AreaM2;
            public bool IsShaft { get { return string.Equals(Kind, "shaft", StringComparison.OrdinalIgnoreCase); } }
        }

        public sealed class LoadTag
        {
            public string RoomType;
            public double WattsPerM2;
            public double LoadKw;
            public double SafetyFactor;
        }

        /// <summary>values: the xdata values in order, the 1001 application name first (it is skipped).</summary>
        public static RoomTag ParseRoom(IList<object> values)
        {
            List<object> rest = Rest(values);
            if (rest.Count < 4)
                return null;
            string id = rest[0] as string;
            if (string.IsNullOrEmpty(id))
                return null;
            double area;
            if (!AsDouble(rest[3], out area))
                return null;
            return new RoomTag { Id = id, Kind = rest[1] as string ?? "room", Name = rest[2] as string ?? "", AreaM2 = area };
        }

        public static LoadTag ParseLoad(IList<object> values)
        {
            List<object> rest = Rest(values);
            if (rest.Count < 4)
                return null;
            LoadTag tag = new LoadTag { RoomType = rest[0] as string ?? "" };
            if (!AsDouble(rest[1], out tag.WattsPerM2) || !AsDouble(rest[2], out tag.LoadKw)
                || !AsDouble(rest[3], out tag.SafetyFactor))
                return null;
            return tag;
        }

        private static List<object> Rest(IList<object> values)
        {
            List<object> rest = new List<object>();
            if (values == null)
                return rest;
            for (int i = 1; i < values.Count; i++)
                rest.Add(values[i]);
            return rest;
        }

        private static bool AsDouble(object value, out double result)
        {
            result = 0;
            if (value is double)
                result = (double)value;
            else if (value is int)
                result = (int)value;
            else if (value is short)
                result = (short)value;
            else
                return false;
            return !double.IsNaN(result) && !double.IsInfinity(result);
        }
    }

    /// <summary>How many units a load needs and which model each one is.</summary>
    public sealed class UnitChoice
    {
        public int Units;
        public UnitModel Model;
        public double PerUnitKw;

        /// <summary>True when even the largest allowed model, at the most units, is too small.</summary>
        public bool Undersized;
    }

    public static class UnitSelector
    {
        /// <summary>
        /// The smallest model whose capacity covers the load (within the tolerance). When the load exceeds
        /// the largest allowed model, the load is split into the smallest number of equal units that each
        /// fit. <paramref name="unitsOverride"/> above zero fixes the number of units instead. Returns
        /// null for a load of zero or less.
        /// </summary>
        public static UnitChoice Choose(double loadKw, UnitFamily family, UnitSettings settings, int unitsOverride)
        {
            if (family == null || settings == null || double.IsNaN(loadKw) || loadKw <= 0)
                return null;

            List<UnitModel> allowed = new List<UnitModel>();
            foreach (UnitModel model in family.Models)
            {
                if (!family.UsesMaxIndex || model.Index <= settings.MaxIndex)
                    allowed.Add(model);
            }

            if (allowed.Count == 0)
                allowed.Add(family.Models[0]);

            double largest = allowed[allowed.Count - 1].Kw;
            double slack = 1 + settings.Tolerance;
            int units = unitsOverride > 0 ? unitsOverride : 1;
            if (unitsOverride <= 0)
            {
                while (loadKw / units > largest * slack && units < settings.MaxUnitsPerRoom)
                    units++;
            }

            double per = loadKw / units;
            UnitModel pick = null;
            foreach (UnitModel model in allowed)
            {
                if (model.Kw * slack >= per)
                {
                    pick = model;
                    break;
                }
            }

            UnitChoice choice = new UnitChoice { Units = units, PerUnitKw = per };
            if (pick == null)
            {
                pick = allowed[allowed.Count - 1];
                choice.Undersized = true;
            }

            choice.Model = pick;
            return choice;
        }

        /// <summary>
        /// The units for a load with a pinned model and / or number (HVACLOADUNITS's Model and n columns, the AI's per-room model and units):
        /// <see cref="Choose"/> first; a pinned model replaces the chosen one and, without a pinned number, the units are as many as that model needs
        /// (at most the settings' most units per room). Undersized when the units together are smaller than the load, with the tolerance: such a
        /// choice is still placed (the caller warns).
        /// </summary>
        public static UnitChoice ChoosePinned(double loadKw, UnitFamily family, UnitSettings settings, UnitModel pinned, int pinCount)
        {
            UnitChoice choice = Choose(loadKw, family, settings, pinCount);
            if (choice == null || pinned == null)
                return choice;
            double slack = 1 + settings.Tolerance;
            int units = pinCount;
            if (units <= 0)
            {
                units = 1;
                while (pinned.Kw * units * slack < loadKw && units < settings.MaxUnitsPerRoom)
                    units++;
            }

            choice.Model = pinned;
            choice.Units = units;
            choice.PerUnitKw = loadKw / units;
            choice.Undersized = pinned.Kw * units * slack < loadKw;
            return choice;
        }
    }

    /// <summary>The outdoor unit paired with a local indoor unit.</summary>
    public sealed class OutdoorPair
    {
        /// <summary>Template block name, or null when no outdoor unit fits.</summary>
        public string BlockName;
        public double Kw;

        /// <summary>Vietnamese warning (empty when the exact pair exists).</summary>
        public string Warning = "";
    }

    /// <summary>
    /// Local pairing of the unit-families plan: IU / IU-CAS / IU-Ap tran / IU-TU DUNG / local wall x kW to `OU-NIV x kW-Plan view`
    /// (`OU-HP x kW-Plan view` for a heat-pump project), `IDU-x BTUH` to `OU-x BTUH`.
    /// </summary>
    public static class LocalOutdoor
    {
        private static readonly double[] NivKw = { 2.5, 3.5, 5.0, 6.0, 7.1, 10.0, 12.5, 14.0 };
        private static readonly double[] HeatPumpKw = { 10.0, 12.5, 14.0 };

        private static string Text(double kw)
        {
            return kw.ToString("0.0", CultureInfo.InvariantCulture);
        }

        /// <summary>`OU-NIV 14 kW-Plan view` is the only block of the template without the decimal.</summary>
        public static string NivBlock(double kw)
        {
            return "OU-NIV " + (Math.Abs(kw - 14.0) < 1e-9 ? "14" : Text(kw)) + " kW-Plan view";
        }

        public static string HeatPumpBlock(double kw)
        {
            return "OU-HP " + Text(kw) + " kW-Plan view";
        }

        private static bool Has(double[] sizes, double kw)
        {
            foreach (double size in sizes)
            {
                if (Math.Abs(size - kw) < 1e-6)
                    return true;
            }

            return false;
        }

        /// <summary>
        /// The outdoor unit of one local indoor model. The same kW when the template has it; a heat pump of a size the template
        /// lacks (OU-HP exists for 10-14 kW only) falls back to the OU-NIV of that size with a warning; a size above every outdoor unit
        /// gives the largest one with a warning. A VRV family has no local outdoor unit (null block name and a warning).
        /// </summary>
        public static OutdoorPair Pair(UnitFamily family, UnitModel model, bool heatPump)
        {
            OutdoorPair pair = new OutdoorPair();
            if (family == null || model == null)
            {
                pair.Warning = "Không có dàn nóng: thiếu cụm lạnh.";
                return pair;
            }

            if (family.System != UnitSystem.Local)
            {
                pair.Warning = "Cụm " + family.Name + " thuộc hệ VRV, dàn nóng chọn bằng HVACPLACEODU.";
                return pair;
            }

            pair.Kw = model.Kw;
            if (family.Mount == UnitMount.Packaged)
            {
                pair.BlockName = "OU-" + model.Btuh.ToString(CultureInfo.InvariantCulture) + " BTUH";
                return pair;
            }

            double kw = model.Kw;
            if (heatPump && Has(HeatPumpKw, kw))
            {
                pair.BlockName = HeatPumpBlock(kw);
                return pair;
            }

            if (heatPump)
                pair.Warning = "Dàn nóng bơm nhiệt OU-HP chỉ có 10-14 kW, không có " + Text(kw) + " kW: dùng OU-NIV cùng công suất.";
            if (Has(NivKw, kw))
            {
                pair.BlockName = NivBlock(kw);
                return pair;
            }

            double pick = NivKw[NivKw.Length - 1];
            foreach (double size in NivKw)
            {
                if (size >= kw)
                {
                    pick = size;
                    break;
                }
            }

            pair.Kw = pick;
            pair.BlockName = NivBlock(pick);
            pair.Warning += (pair.Warning.Length > 0 ? " " : "") + "Không có dàn nóng " + Text(kw) + " kW: dùng OU-NIV " + Text(pick) + " kW.";
            return pair;
        }
    }

    /// <summary>One outdoor unit position of <see cref="LocalOutdoorLayout"/>: centre and the rotation (radians) of the block's X axis.</summary>
    public sealed class OutdoorSpot
    {
        public double X;
        public double Y;
        public double Angle;

        /// <summary>True when the spot lies beyond the end of the path (the last segment was extended).</summary>
        public bool Beyond;
    }

    /// <summary>Where the outdoor units of the local mode of HVACPLACEODU stand (AutoCAD-free; HVACPLACEODU step U4c).</summary>
    public static class LocalOutdoorLayout
    {
        /// <summary>The clearance between two outdoor units along a line (the setting's default), mm.</summary>
        public const double DefaultClearance = 300;

        /// <summary>
        /// The local indoor unit a block stands for: the model whose block is named <paramref name="blockName"/> (the shared local wall block
        /// by the kW of its HVACAI_PLACED tag, <paramref name="tagKw"/>, 0 when there is none). Null for every other block (the VRV families too).
        /// </summary>
        public static UnitModel Identify(string blockName, double tagKw, out UnitFamily family)
        {
            family = null;
            if (string.IsNullOrEmpty(blockName))
                return null;
            foreach (UnitFamily candidate in UnitCatalog.AllFamilies)
            {
                if (candidate.System != UnitSystem.Local)
                    continue;
                foreach (UnitModel model in candidate.Models)
                {
                    if (!string.Equals(model.BlockName, blockName, StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (model.Visibility != null && Math.Abs(model.Kw - tagKw) > 1e-6)
                        continue;
                    family = candidate;
                    return model;
                }
            }

            return null;
        }

        /// <summary>
        /// Positions along a path (a line or a polyline, at least two points) for units of the given widths, in order: the first starts at the
        /// path's start, each next one a <paramref name="clearance"/> after the previous; the angle is the direction of the segment under the
        /// centre. Spots past the end continue along the last segment (Beyond).
        /// </summary>
        public static List<OutdoorSpot> AlongPath(IList<double[]> path, IList<double> widths, double clearance)
        {
            List<OutdoorSpot> spots = new List<OutdoorSpot>();
            List<double[]> segments = new List<double[]>();   // x1, y1, x2, y2, start distance, length
            double total = 0;
            for (int i = 0; path != null && i + 1 < path.Count; i++)
            {
                double dx = path[i + 1][0] - path[i][0], dy = path[i + 1][1] - path[i][1];
                double length = Math.Sqrt(dx * dx + dy * dy);
                if (length < 1e-9)
                    continue;
                segments.Add(new[] { path[i][0], path[i][1], path[i + 1][0], path[i + 1][1], total, length });
                total += length;
            }

            if (segments.Count == 0)
                return spots;
            double at = 0;
            for (int k = 0; k < widths.Count; k++)
            {
                double centre = at + widths[k] / 2;
                double[] seg = segments[segments.Count - 1];
                foreach (double[] candidate in segments)
                {
                    if (centre <= candidate[4] + candidate[5] + 1e-9)
                    {
                        seg = candidate;
                        break;
                    }
                }

                double ux = (seg[2] - seg[0]) / seg[5], uy = (seg[3] - seg[1]) / seg[5];
                double along = centre - seg[4];
                spots.Add(new OutdoorSpot
                {
                    X = seg[0] + ux * along, Y = seg[1] + uy * along, Angle = Math.Atan2(uy, ux), Beyond = centre > total + 1e-9
                });
                at += widths[k] + clearance;
            }

            return spots;
        }
    }

    public sealed class PlacedUnitPose
    {
        /// <summary>Centre of the unit body.</summary>
        public double X;
        public double Y;

        /// <summary>Rotation in radians (the block rotation).</summary>
        public double Rotation;

        /// <summary>False when the room is too small for the unit with its clearance (it is still placed).</summary>
        public bool Fits = true;

        /// <summary>Vietnamese warnings of the grid placement (wall distance or gap reduced, grid does not fit), on the first unit of a room; "" when none.</summary>
        public string Warning = "";
    }

    public static class UnitPlacer
    {
        /// <summary>Gap kept between two units (mm).</summary>
        public const double UnitGap = 300;

        /// <summary>
        /// The direction the walls mostly run in, in radians within (-pi/4, pi/4]: the length-weighted mean
        /// of the edge directions taken modulo 90 degrees (so a room with a short slanted corner still
        /// follows its long walls).
        /// </summary>
        public static double DominantAngle(double[][] polygon)
        {
            double sx = 0, sy = 0;
            int n = polygon.Length;
            for (int i = 0; i < n; i++)
            {
                double[] a = polygon[i];
                double[] b = polygon[(i + 1) % n];
                double dx = b[0] - a[0], dy = b[1] - a[1];
                double length = Math.Sqrt(dx * dx + dy * dy);
                if (length < 1e-9)
                    continue;
                double angle = Math.Atan2(dy, dx);
                sx += length * Math.Cos(4 * angle);
                sy += length * Math.Sin(4 * angle);
            }

            if (Math.Abs(sx) < 1e-9 && Math.Abs(sy) < 1e-9)
                return 0;
            double result = Math.Atan2(sy, sx) / 4;
            if (Math.Abs(result) < 1e-9)
                result = 0;
            return result;
        }

        /// <summary>The point of the polygon farthest from its boundary and that distance: x, y, distance.</summary>
        public static double[] Pole(double[][] polygon)
        {
            double minX, minY, maxX, maxY;
            Bounds(polygon, out minX, out minY, out maxX, out maxY);
            double step = GridStep(minX, minY, maxX, maxY, 0);
            double bx = (minX + maxX) / 2, by = (minY + maxY) / 2, best = -1;
            Search(polygon, minX, minY, maxX, maxY, step, ref bx, ref by, ref best);
            double fine = step / 4;
            Search(polygon, bx - step, by - step, bx + step, by + step, fine, ref bx, ref by, ref best);
            return new[] { bx, by, best };
        }

        private static void Search(double[][] polygon, double x0, double y0, double x1, double y1, double step,
            ref double bx, ref double by, ref double best)
        {
            for (double y = y0; y <= y1 + 1e-9; y += step)
            {
                for (double x = x0; x <= x1 + 1e-9; x += step)
                {
                    if (!Inside(polygon, x, y))
                        continue;
                    double d = DistanceToBoundary(polygon, x, y);
                    if (d > best + 1e-9)
                    {
                        best = d;
                        bx = x;
                        by = y;
                    }
                }
            }
        }

        /// <summary>
        /// Places <paramref name="count"/> square-ish units (width x height, mm) in the polygon: one at the
        /// roomiest point, several spread at equal spacing along the room's long direction. Each keeps the
        /// clearance from the walls and a gap from the others. Rotation is the dominant wall direction.
        /// </summary>
        public static List<PlacedUnitPose> Place(double[][] polygon, int count, double width, double height, double clearance)
        {
            List<PlacedUnitPose> result = new List<PlacedUnitPose>();
            if (polygon == null || polygon.Length < 3 || count < 1)
                return result;

            double angle = DominantAngle(polygon);
            double cos = Math.Cos(angle), sin = Math.Sin(angle);

            // Work in a frame where the walls run along x and y.
            double[][] local = new double[polygon.Length][];
            for (int i = 0; i < polygon.Length; i++)
                local[i] = new[] { polygon[i][0] * cos + polygon[i][1] * sin, -polygon[i][0] * sin + polygon[i][1] * cos };

            double minX, minY, maxX, maxY;
            Bounds(local, out minX, out minY, out maxX, out maxY);
            bool alongX = (maxX - minX) >= (maxY - minY);
            double lo = alongX ? minX : minY;
            double hi = alongX ? maxX : maxY;

            List<double[]> placed = new List<double[]>();
            double[] clearances = clearance > 0 ? new[] { clearance, 0 } : new[] { 0.0 };
            for (int unit = 0; unit < count; unit++)
            {
                double slabLo = lo + (hi - lo) * unit / count;
                double slabHi = lo + (hi - lo) * (unit + 1) / count;
                double[] spot = null;
                bool fits = true;
                for (int c = 0; c < clearances.Length && spot == null; c++)
                {
                    double hw = width / 2 + clearances[c], hh = height / 2 + clearances[c];
                    spot = Find(local, minX, minY, maxX, maxY, hw, hh, width, height, placed, alongX,
                        count > 1 ? slabLo : lo, count > 1 ? slabHi : hi, double.NegativeInfinity, double.PositiveInfinity);
                    if (spot == null && count > 1)
                        spot = Find(local, minX, minY, maxX, maxY, hw, hh, width, height, placed, alongX, lo, hi,
                            double.NegativeInfinity, double.PositiveInfinity);
                    if (spot != null && c > 0)
                        fits = false;
                }

                if (spot == null)
                {
                    // No clear spot: the roomiest point of the slab, flagged.
                    fits = false;
                    double[] pole = Pole(local);
                    spot = new[] { pole[0], pole[1] };
                    if (count > 1)
                    {
                        double middle = (slabLo + slabHi) / 2;
                        spot = alongX ? new[] { middle, pole[1] } : new[] { pole[0], middle };
                    }
                }

                placed.Add(spot);
                double wx = spot[0] * cos - spot[1] * sin;
                double wy = spot[0] * sin + spot[1] * cos;
                result.Add(new PlacedUnitPose { X = wx, Y = wy, Rotation = angle, Fits = fits });
            }

            return result;
        }

        /// <summary>
        /// Grid placement of cassettes (docs/UNIT_SPACING_PLAN.md S2): frame = dominant wall angle, along = long axis of the room; rows x columns
        /// from <see cref="UnitGrid.Shape"/> (rows 0 = auto). Both gaps 0: each unit in its cell at the roomiest point (the wall distance is
        /// reduced in steps when nothing fits). A gap above 0: pitch width + gap, group centred; conflicts: wall distance down to 0 first, then the
        /// gap down to 300, then equal spread with Fits = false. Warnings (Vietnamese, no diacritics) are on the first pose.
        /// </summary>
        /// <remarks>
        /// F1 (docs/UNIT_FACING_PLAN.md 3.3): <paramref name="rowFacing"/> "face" / "back" with two or more rows turns every unit so the block X axis
        /// (pipe side -X = tail, +X = head) runs across the rows, alternating per row from the low side: face = row 0 head toward row 1, row 1 head
        /// toward row 0, ...; back = row 0 tail toward row 1, row 1 tail toward row 0, ... Positions are as for "same" except that a gap across
        /// of 0 becomes <see cref="UnitSpacing.FacingGapMm"/> body to body. "same", null or one row: unchanged.
        /// B1 (docs/UNIT_BACKGAP_PLAN.md 3.1): <paramref name="gapBack"/> above 0 is the body-to-body gap of every rear-to-rear pair of rows
        /// (pipe sides toward each other); the other pairs keep the gap across. Without such a pair: a note, nothing else changes.
        /// </remarks>
        public static List<PlacedUnitPose> Place(double[][] polygon, int count, double width, double height,
            double wall, double gapAlong, double gapAcross, int rows, string rowFacing = UnitSpacing.FacingSame, double gapBack = 0)
        {
            List<PlacedUnitPose> result = new List<PlacedUnitPose>();
            if (polygon == null || polygon.Length < 3 || count < 1)
                return result;
            if (wall < 0 || double.IsNaN(wall))
                wall = 0;
            List<string> notes = new List<string>();
            if (gapAlong > 0 && gapAlong < UnitGap)
            {
                notes.Add("khe doc nho hon " + UnitGap.ToString("0", CultureInfo.InvariantCulture) + " mm, dung " + UnitGap.ToString("0", CultureInfo.InvariantCulture) + " mm");
                gapAlong = UnitGap;
            }

            if (gapAcross > 0 && gapAcross < UnitGap)
            {
                notes.Add("khe ngang nho hon " + UnitGap.ToString("0", CultureInfo.InvariantCulture) + " mm, dung " + UnitGap.ToString("0", CultureInfo.InvariantCulture) + " mm");
                gapAcross = UnitGap;
            }

            double angle = DominantAngle(polygon);
            double cos = Math.Cos(angle), sin = Math.Sin(angle);
            double[][] local = new double[polygon.Length][];
            for (int i = 0; i < polygon.Length; i++)
                local[i] = new[] { polygon[i][0] * cos + polygon[i][1] * sin, -polygon[i][0] * sin + polygon[i][1] * cos };

            double minX, minY, maxX, maxY;
            Bounds(local, out minX, out minY, out maxX, out maxY);
            bool alongX = (maxX - minX) >= (maxY - minY);
            double lo = alongX ? minX : minY, hi = alongX ? maxX : maxY;
            double vLo = alongX ? minY : minX, vHi = alongX ? maxY : maxX;
            double sizeU = alongX ? width : height, sizeV = alongX ? height : width;
            double length = hi - lo, shortSide = vHi - vLo;

            int cols;
            int shaped = UnitGrid.Shape(count, rows, length, shortSide, out cols);
            int[] rowCounts = UnitGrid.RowCounts(count, shaped, cols);
            int nrows = 0;
            foreach (int n in rowCounts)
                if (n > 0)
                    nrows++;

            // F1: face / back turn the units across the rows (block X along V); the body extents in the local frame follow the turn
            string facing = UnitSpacing.NormalizeFacing(rowFacing);
            bool turned = nrows >= 2 && UnitSpacing.Alternates(facing);
            // B1: gap_back_mm at the rear-to-rear pairs only (pair p = rows p and p + 1)
            bool useBack = gapBack > 0 && turned && UnitSpacing.HasRearPair(facing, nrows);
            bool frontPair = false;
            for (int p = 0; p + 1 < nrows; p++)
                frontPair |= !UnitSpacing.IsRearPair(facing, p);
            if (gapBack > 0 && !useBack)
                notes.Add(UnitSpacing.GapBackIgnoredNote.TrimEnd('.'));
            if (useBack && gapBack < UnitGap)
            {
                notes.Add("khe quay lung nho hon " + UnitGap.ToString("0", CultureInfo.InvariantCulture) + " mm, dung " + UnitGap.ToString("0", CultureInfo.InvariantCulture) + " mm");
                gapBack = UnitGap;
            }

            if (turned)
            {
                if (alongX)
                {
                    double swap = width;
                    width = height;
                    height = swap;
                    sizeU = width;
                    sizeV = height;
                }

                if (!(gapAcross > 0))
                {
                    gapAcross = UnitSpacing.FacingGapMm;
                    if (!useBack || frontPair)
                        notes.Add("khe giua hang " + gapAcross.ToString("0", CultureInfo.InvariantCulture) + " mm (mac dinh khi hang doi mat / quay lung)");
                }
            }

            List<double[]> spots = new List<double[]>();
            List<int> rowOf = new List<int>();
            List<bool> fitted = new List<bool>();
            if (gapAlong > 0 || gapAcross > 0)
            {
                double needU = gapAlong > 0 ? cols * sizeU + (cols - 1) * gapAlong : cols * sizeU;
                double needV = gapAcross > 0 ? nrows * sizeV + (nrows - 1) * gapAcross : nrows * sizeV;
                double[] pairGaps = null;
                if (useBack)
                {
                    // B1: the gap of each pair (gapAcross is above 0 here: turned rows default to 3000)
                    pairGaps = new double[nrows - 1];
                    needV = nrows * sizeV;
                    for (int p = 0; p + 1 < nrows; p++)
                    {
                        pairGaps[p] = UnitSpacing.IsRearPair(facing, p) ? gapBack : gapAcross;
                        needV += pairGaps[p];
                    }
                }
                double usedWall = Math.Min(wall, Math.Max(0, Math.Min((length - needU) / 2, (shortSide - needV) / 2)));
                if (usedWall < wall - 1e-6)
                    notes.Add("khoang cach tuong giam con " + usedWall.ToString("0", CultureInfo.InvariantCulture) + " mm");
                bool fitsU, fitsV;
                double gapU, gapV;
                double[] cu = UnitGrid.Pitch(sizeU, gapAlong, length - 2 * usedWall, cols, out fitsU, out gapU);
                double[] cv;
                if (pairGaps == null)
                    cv = UnitGrid.Pitch(sizeV, gapAcross, shortSide - 2 * usedWall, nrows, out fitsV, out gapV);
                else
                {
                    double scale;
                    cv = UnitGrid.PitchGaps(sizeV, pairGaps, shortSide - 2 * usedWall, out fitsV, out scale);
                    gapV = gapAcross;      // the note below replaces the plain "khe giua hang giam con" one
                    if (fitsV && scale < 1 - 1e-9)
                        notes.Add((frontPair ? "khe giua hang giam con " + (gapAcross * scale).ToString("0", CultureInfo.InvariantCulture) + " mm, " : "")
                            + "khe quay lung giam con " + (gapBack * scale).ToString("0", CultureInfo.InvariantCulture) + " mm");
                }
                if (gapAlong > 0 && fitsU && cols > 1 && gapU < gapAlong - 1e-6)
                    notes.Add("khe giua may giam con " + gapU.ToString("0", CultureInfo.InvariantCulture) + " mm");
                if (gapAcross > 0 && fitsV && nrows > 1 && gapV < gapAcross - 1e-6)
                    notes.Add("khe giua hang giam con " + gapV.ToString("0", CultureInfo.InvariantCulture) + " mm");
                bool grid = fitsU && fitsV;
                int index = 0;
                for (int r = 0; r < nrows; r++)
                {
                    int m = rowCounts[r];
                    double shift = cols > 0 && m > 0 ? (cu[cols - 1] - cu[m - 1]) / 2 : 0;
                    for (int k = 0; k < m; k++, index++)
                    {
                        double u = lo + usedWall + cu[k] + shift, v = vLo + usedWall + cv[r];
                        double[] spot = alongX ? new[] { u, v } : new[] { v, u };
                        spots.Add(spot);
                        rowOf.Add(r);
                        fitted.Add(grid && BoxInside(local, spot[0], spot[1], width / 2, height / 2));
                    }
                }

                if (!grid || fitted.Contains(false))
                    notes.Add("luoi khong vua phong");
            }
            else
            {
                List<double[]> placed = new List<double[]>();
                double minUsed = wall;
                bool anyFail = false;
                int index = 0;
                for (int r = 0; r < nrows; r++)
                {
                    int m = rowCounts[r];
                    double rowLo = vLo + shortSide * r / nrows, rowHi = vLo + shortSide * (r + 1) / nrows;
                    for (int k = 0; k < m; k++, index++)
                    {
                        double slabLo = lo + length * k / m, slabHi = lo + length * (k + 1) / m;
                        double acrossLo = nrows > 1 ? rowLo : double.NegativeInfinity;
                        double acrossHi = nrows > 1 ? rowHi : double.PositiveInfinity;
                        double[] spot = null;
                        double used = wall;
                        while (spot == null)
                        {
                            double hw = width / 2 + used, hh = height / 2 + used;
                            spot = Find(local, minX, minY, maxX, maxY, hw, hh, width, height, placed, alongX,
                                m > 1 ? slabLo : lo, m > 1 ? slabHi : hi, acrossLo, acrossHi);
                            if (spot == null && (count > 1))
                                spot = Find(local, minX, minY, maxX, maxY, hw, hh, width, height, placed, alongX, lo, hi,
                                    double.NegativeInfinity, double.PositiveInfinity);
                            if (spot != null || used <= 0)
                                break;
                            used = Math.Max(0, used - 250);
                        }

                        bool ok = spot != null;
                        if (ok)
                            minUsed = Math.Min(minUsed, used);
                        else
                        {
                            anyFail = true;
                            double[] pole = Pole(local);
                            spot = new[] { pole[0], pole[1] };
                            if (count > 1)
                            {
                                double middle = (slabLo + slabHi) / 2;
                                spot = alongX ? new[] { middle, pole[1] } : new[] { pole[0], middle };
                            }
                        }

                        placed.Add(spot);
                        spots.Add(spot);
                        rowOf.Add(r);
                        fitted.Add(ok);
                    }
                }

                if (minUsed < wall - 1e-6)
                    notes.Add("khoang cach tuong giam con " + minUsed.ToString("0", CultureInfo.InvariantCulture) + " mm");
                if (anyFail)
                    notes.Add("luoi khong vua phong");
            }

            // F1: +V is local +y when the rows run along local x, else local +x; head (+X) toward +V or -V per row
            double angleV = alongX ? angle + Math.PI / 2 : angle;
            for (int i = 0; i < spots.Count; i++)
            {
                double wx = spots[i][0] * cos - spots[i][1] * sin;
                double wy = spots[i][0] * sin + spots[i][1] * cos;
                double rotation = angle;
                if (turned)
                {
                    bool headUp = (rowOf[i] % 2 == 0) == (facing == UnitSpacing.FacingFace);
                    rotation = headUp ? angleV : angleV + Math.PI;
                    rotation -= 2 * Math.PI * Math.Floor(rotation / (2 * Math.PI));
                }

                result.Add(new PlacedUnitPose
                {
                    X = wx, Y = wy, Rotation = rotation, Fits = fitted[i], Warning = i == 0 ? string.Join("; ", notes) : ""
                });
            }

            return result;
        }

        /// <summary>The block insertion point for a unit body centre, given where the base point is.</summary>
        public static double[] InsertionPoint(PlacedUnitPose pose, UnitFamily family)
        {
            return InsertionPoint(pose, family, null);
        }

        /// <summary>
        /// The block insertion point for a unit body centre; the model's own body centre (its footprint, U1) when it has one, else the
        /// family's (CentreX, CentreY). The body centre is at (cx, cy) in block coordinates: insertion = centre - R * (cx, cy).
        /// </summary>
        public static double[] InsertionPoint(PlacedUnitPose pose, UnitFamily family, UnitModel model)
        {
            double cx = family.CentreXOf(model), cy = family.CentreYOf(model);
            double cos = Math.Cos(pose.Rotation), sin = Math.Sin(pose.Rotation);
            return new[] { pose.X - (cx * cos - cy * sin), pose.Y - (cx * sin + cy * cos) };
        }

        /// <summary>The four corners of the unit body in drawing coordinates.</summary>
        public static double[][] Corners(PlacedUnitPose pose, double width, double height)
        {
            double cos = Math.Cos(pose.Rotation), sin = Math.Sin(pose.Rotation);
            double[][] corners = new double[4][];
            double[] sx = { -1, 1, 1, -1 };
            double[] sy = { -1, -1, 1, 1 };
            for (int i = 0; i < 4; i++)
            {
                double lx = sx[i] * width / 2, ly = sy[i] * height / 2;
                corners[i] = new[] { pose.X + lx * cos - ly * sin, pose.Y + lx * sin + ly * cos };
            }

            return corners;
        }

        // The best centre in the slab: the farthest from the walls whose clearance box fits the room and
        // does not touch an earlier unit. Ties go to the middle of the slab.
        private static double[] Find(double[][] local, double minX, double minY, double maxX, double maxY,
            double hw, double hh, double width, double height, List<double[]> placed, bool alongX, double slabLo, double slabHi,
            double acrossLo, double acrossHi)
        {
            double need = Math.Min(hw, hh);
            double step = GridStep(minX, minY, maxX, maxY, need);
            double middle = (slabLo + slabHi) / 2;
            double bestX = 0, bestY = 0, bestScore = double.NegativeInfinity;
            bool found = false;
            Scan(local, minX, minY, maxX, maxY, step, hw, hh, width, height, need, placed, alongX, slabLo, slabHi, middle,
                acrossLo, acrossHi, ref bestX, ref bestY, ref bestScore, ref found);
            if (!found)
                return null;
            double fine = step / 4;
            Scan(local, bestX - step, bestY - step, bestX + step, bestY + step, fine, hw, hh, width, height, need, placed,
                alongX, slabLo, slabHi, middle, acrossLo, acrossHi, ref bestX, ref bestY, ref bestScore, ref found);
            return new[] { bestX, bestY };
        }

        private static void Scan(double[][] local, double x0, double y0, double x1, double y1, double step,
            double hw, double hh, double width, double height, double need, List<double[]> placed, bool alongX,
            double slabLo, double slabHi, double middle, double acrossLo, double acrossHi,
            ref double bestX, ref double bestY, ref double bestScore, ref bool found)
        {
            bool bounded = !double.IsInfinity(acrossLo) && !double.IsInfinity(acrossHi);
            double middleAcross = bounded ? (acrossLo + acrossHi) / 2 : 0;
            for (double y = y0; y <= y1 + 1e-9; y += step)
            {
                for (double x = x0; x <= x1 + 1e-9; x += step)
                {
                    double along = alongX ? x : y;
                    if (along < slabLo - 1e-9 || along > slabHi + 1e-9)
                        continue;
                    double across = alongX ? y : x;
                    if (across < acrossLo - 1e-9 || across > acrossHi + 1e-9)
                        continue;
                    if (!Inside(local, x, y))
                        continue;
                    double d = DistanceToBoundary(local, x, y);
                    if (d < need - 1e-9)
                        continue;
                    if (Overlaps(placed, x, y, width, height))
                        continue;
                    if (!BoxInside(local, x, y, hw, hh))
                        continue;
                    // several rows: the centre of the row band first (the roomiest point of a band is on its edge); one row: the roomiest point
                    double score = bounded
                        ? 0.001 * d - Math.Abs(across - middleAcross) - 0.001 * Math.Abs(along - middle)
                        : d - 0.001 * Math.Abs(along - middle);
                    if (!found || score > bestScore)
                    {
                        found = true;
                        bestScore = score;
                        bestX = x;
                        bestY = y;
                    }
                }
            }
        }

        private static bool Overlaps(List<double[]> placed, double x, double y, double width, double height)
        {
            foreach (double[] other in placed)
            {
                if (Math.Abs(other[0] - x) < width + UnitGap - 1e-9 && Math.Abs(other[1] - y) < height + UnitGap - 1e-9)
                    return true;
            }

            return false;
        }

        private static double GridStep(double minX, double minY, double maxX, double maxY, double need)
        {
            double smaller = Math.Min(maxX - minX, maxY - minY);
            double step = Math.Max(25, Math.Min(150, smaller / 40));
            double cells = ((maxX - minX) / step + 1) * ((maxY - minY) / step + 1);
            while (cells > 90000)
            {
                step *= 1.5;
                cells = ((maxX - minX) / step + 1) * ((maxY - minY) / step + 1);
            }

            return step;
        }

        private static void Bounds(double[][] polygon, out double minX, out double minY, out double maxX, out double maxY)
        {
            minX = minY = double.MaxValue;
            maxX = maxY = double.MinValue;
            foreach (double[] p in polygon)
            {
                minX = Math.Min(minX, p[0]);
                maxX = Math.Max(maxX, p[0]);
                minY = Math.Min(minY, p[1]);
                maxY = Math.Max(maxY, p[1]);
            }
        }

        public static bool Inside(double[][] polygon, double x, double y)
        {
            bool inside = false;
            int n = polygon.Length;
            for (int i = 0, j = n - 1; i < n; j = i++)
            {
                double xi = polygon[i][0], yi = polygon[i][1], xj = polygon[j][0], yj = polygon[j][1];
                if ((yi > y) != (yj > y) && x < (xj - xi) * (y - yi) / (yj - yi) + xi)
                    inside = !inside;
            }

            return inside;
        }

        public static double DistanceToBoundary(double[][] polygon, double x, double y)
        {
            double best = double.MaxValue;
            int n = polygon.Length;
            for (int i = 0; i < n; i++)
            {
                double[] a = polygon[i];
                double[] b = polygon[(i + 1) % n];
                double dx = b[0] - a[0], dy = b[1] - a[1];
                double length2 = dx * dx + dy * dy;
                double t = length2 < 1e-18 ? 0 : ((x - a[0]) * dx + (y - a[1]) * dy) / length2;
                t = Math.Max(0, Math.Min(1, t));
                double px = a[0] + t * dx - x, py = a[1] + t * dy - y;
                best = Math.Min(best, Math.Sqrt(px * px + py * py));
            }

            return best;
        }

        /// <summary>True when the box (centre, half extents) lies inside the polygon (touching a wall is fine).</summary>
        public static bool BoxInside(double[][] polygon, double cx, double cy, double hw, double hh)
        {
            if (!Inside(polygon, cx, cy))
                return false;
            const double eps = 1e-6;
            double x0 = cx - hw + eps, x1 = cx + hw - eps, y0 = cy - hh + eps, y1 = cy + hh - eps;
            int n = polygon.Length;
            for (int i = 0; i < n; i++)
            {
                double[] a = polygon[i];
                double[] b = polygon[(i + 1) % n];
                if (SegmentHitsBox(a[0], a[1], b[0], b[1], x0, y0, x1, y1))
                    return false;
            }

            return true;
        }

        // Liang-Barsky: does the segment pass through the (shrunk) box?
        private static bool SegmentHitsBox(double ax, double ay, double bx, double by, double x0, double y0, double x1, double y1)
        {
            double dx = bx - ax, dy = by - ay;
            double t0 = 0, t1 = 1;
            double[] p = { -dx, dx, -dy, dy };
            double[] q = { ax - x0, x1 - ax, ay - y0, y1 - ay };
            for (int i = 0; i < 4; i++)
            {
                if (Math.Abs(p[i]) < 1e-12)
                {
                    if (q[i] < 0)
                        return false;
                }
                else
                {
                    double t = q[i] / p[i];
                    if (p[i] < 0)
                    {
                        if (t > t1)
                            return false;
                        if (t > t0)
                            t0 = t;
                    }
                    else
                    {
                        if (t < t0)
                            return false;
                        if (t < t1)
                            t1 = t;
                    }
                }
            }

            return t0 <= t1;
        }
    }

    /// <summary>One cell of a rows x cols subdivision: U along the long axis, V across.</summary>
    public struct GridCell
    {
        public int Row, Col;
        public double MinU, MinV, MaxU, MaxV;
        public double CenterU { get { return (MinU + MaxU) / 2; } }
        public double CenterV { get { return (MinV + MaxV) / 2; } }
    }

    /// <summary>Grid arithmetic of docs/UNIT_SPACING_PLAN.md section 3 / 3.1 (S1): rows, columns, pitch, cells and setting ranges. No CAD.</summary>
    public static class UnitGrid
    {
        public const double GapMin = UnitPlacer.UnitGap;
        public const double GapMax = 10000;
        public const int RowsMax = 10;
        public const double WallMax = 5000;

        /// <summary>Rows actually used for <paramref name="count"/> units (0 = auto); <paramref name="cols"/> = columns of the full rows.</summary>
        public static int Shape(int count, int rows, double longSide, double shortSide, out int cols)
        {
            cols = 0;
            if (count <= 0) return 0;
            int used;
            if (rows > 0) used = Math.Min(rows, count);
            else if (count <= 3 || shortSide <= 0 || longSide / shortSide >= 2) used = 1;
            else used = Math.Max(1, Math.Min(count, (int)Math.Round(Math.Sqrt(count * shortSide / longSide), MidpointRounding.AwayFromZero)));
            cols = (count + used - 1) / used;
            return used;
        }

        /// <summary>Units per row: full rows first, the last row holds the remainder. A partial row is centred by calling <see cref="Pitch"/> with its own count.</summary>
        public static int[] RowCounts(int count, int rows, int cols)
        {
            if (count <= 0 || rows <= 0 || cols <= 0) return new int[0];
            var result = new int[rows];
            int left = count;
            for (int r = 0; r < rows; r++)
            {
                result[r] = Math.Max(0, Math.Min(cols, left));
                left -= result[r];
            }
            return result;
        }

        /// <summary>
        /// Centres (from the span start) of <paramref name="n"/> items of <paramref name="size"/> along <paramref name="span"/>.
        /// gap above 0: pitch size + gap, group centred, gap shrunk down to GapMin when needed, else equal spread with fits = false.
        /// gap 0: equal spread. gapUsed is the clear distance between neighbours.
        /// </summary>
        public static double[] Pitch(double size, double gap, double span, int n, out bool fits, out double gapUsed)
        {
            fits = true;
            gapUsed = 0;
            if (n <= 0) return new double[0];
            var c = new double[n];
            if (gap > 0)
            {
                double g = gap;
                if (n * size + (n - 1) * g > span + 1e-6)
                    g = n > 1 ? (span - n * size) / (n - 1) : -1;
                bool ok = n == 1 ? size <= span + 1e-6 : g >= GapMin - 1e-6 && g <= gap;
                if (n > 1 && g > gap) g = gap;
                if (ok)
                {
                    double start = (span - (n * size + (n - 1) * g)) / 2;
                    for (int k = 0; k < n; k++) c[k] = start + size / 2 + k * (size + g);
                    gapUsed = n > 1 ? g : 0;
                    return c;
                }
            }
            for (int k = 0; k < n; k++) c[k] = (k + 0.5) / n * span;
            gapUsed = span / n - size;
            fits = gap > 0 ? false : n * size + (n - 1) * GapMin <= span + 1e-6;
            return c;
        }

        /// <summary>
        /// B1 (docs/UNIT_BACKGAP_PLAN.md 3.1): centres of gaps.Length + 1 items of <paramref name="size"/> along <paramref name="span"/> with
        /// a gap of its own between each pair; group centred. Too long: every gap scaled by the same factor (<paramref name="scale"/>) as long as
        /// the smallest stays at least GapMin, else equal spread with fits = false (as <see cref="Pitch"/>).
        /// </summary>
        public static double[] PitchGaps(double size, double[] gaps, double span, out bool fits, out double scale)
        {
            fits = true;
            scale = 1;
            int n = gaps.Length + 1;
            var c = new double[n];
            double sum = 0, smallest = double.PositiveInfinity;
            foreach (double g in gaps)
            {
                sum += g;
                smallest = Math.Min(smallest, g);
            }

            if (n * size + sum > span + 1e-6)
                scale = sum > 0 ? Math.Max(0, (span - n * size) / sum) : 0;
            if (n == 1 ? size <= span + 1e-6 : smallest * scale >= GapMin - 1e-6)
            {
                double start = (span - (n * size + sum * scale)) / 2, at = start + size / 2;
                for (int k = 0; k < n; k++)
                {
                    c[k] = at;
                    if (k < gaps.Length)
                        at += size + gaps[k] * scale;
                }
                return c;
            }
            for (int k = 0; k < n; k++) c[k] = (k + 0.5) / n * span;
            fits = false;
            return c;
        }

        /// <summary>rows x cols cells of the box, row-major, row 0 nearest MinV.</summary>
        public static GridCell[] Cells(double minU, double minV, double maxU, double maxV, int rows, int cols)
        {
            if (rows <= 0 || cols <= 0) return new GridCell[0];
            var cells = new GridCell[rows * cols];
            double du = (maxU - minU) / cols, dv = (maxV - minV) / rows;
            for (int r = 0; r < rows; r++)
                for (int k = 0; k < cols; k++)
                    cells[r * cols + k] = new GridCell
                    {
                        Row = r, Col = k,
                        MinU = minU + k * du, MaxU = minU + (k + 1) * du,
                        MinV = minV + r * dv, MaxV = minV + (r + 1) * dv
                    };
            return cells;
        }

        /// <summary>0 (auto) or 300..10000 is valid; 0..300 exclusive is accepted with a warning; the rest is refused.</summary>
        public static bool ValidGap(double g, out string warning)
        {
            warning = null;
            if (double.IsNaN(g) || g < 0 || g > GapMax) return false;
            if (g > 0 && g < GapMin) warning = "khoang cach < " + GapMin.ToString("0", System.Globalization.CultureInfo.InvariantCulture) + " mm";
            return true;
        }

        public static bool ValidRows(int r) { return r >= 0 && r <= RowsMax; }

        public static bool ValidWall(double w) { return !double.IsNaN(w) && w >= 0 && w <= WallMax; }

        /// <summary>Default wall distance: 0 for wall units (backed), 2000 for every other family (user 05/12).</summary>
        public static double DefaultWallMm(bool wallMounted) { return wallMounted ? 0 : 2000; }
    }

    /// <summary>A room next to the one being placed: its outline and whether it is a WC / bathroom / balcony.</summary>
    public sealed class RoomNeighbour
    {
        public double[][] Polygon;
        public bool Wet;
    }

    /// <summary>The wall (a polygon edge) a wall or ducted unit goes against.</summary>
    public sealed class WallChoice
    {
        public int Edge;
        public double[] A;
        public double[] B;
        public double Length;

        /// <summary>Unit vector along the edge, A to B.</summary>
        public double[] Tangent;

        /// <summary>Unit vector perpendicular to the edge, into the room.</summary>
        public double[] Normal;

        /// <summary>wet (next to a WC / bathroom / balcony), exterior (no room behind it) or longest.</summary>
        public string Reason;

        /// <summary>Block rotation that turns the local -Y axis (the front of a wall unit) into the room.</summary>
        public double FrontRotation { get { return Math.Atan2(Normal[0], -Normal[1]); } }

        /// <summary>Block rotation that turns the local +Y axis (the supply side of a ducted unit) into the room.</summary>
        public double SupplyRotation { get { return Math.Atan2(-Normal[0], Normal[1]); } }

        /// <summary>The point at <paramref name="along"/> mm from A on the edge.</summary>
        public double[] PointAt(double along)
        {
            return new[] { A[0] + Tangent[0] * along, A[1] + Tangent[1] * along };
        }
    }

    /// <summary>Which wall of a room a wall or ducted unit goes on, and wall-backed placement (docs/UNIT_FAMILIES_PLAN.md answers 2-3).</summary>
    public static class UnitWalls
    {
        /// <summary>The widest wall between two rooms (the room outlines of HVACROOMS are separated by the wall thickness), mm.</summary>
        public const double MaxWallGap = 500;

        /// <summary>The shortest common length that makes a neighbour count, mm.</summary>
        public const double MinShared = 300;

        /// <summary>
        /// The best wall: the edge shared with / next to a WC, bathroom or balcony (most common length first), else an exterior edge
        /// (at least half of it has no room behind; the longest), else the longest edge. Null for a polygon without edges.
        /// </summary>
        public static WallChoice Choose(double[][] polygon, IList<RoomNeighbour> neighbours)
        {
            if (polygon == null || polygon.Length < 3)
                return null;
            double area = 0;
            for (int i = 0; i < polygon.Length; i++)
            {
                double[] p = polygon[i], q = polygon[(i + 1) % polygon.Length];
                area += p[0] * q[1] - q[0] * p[1];
            }

            double sign = area >= 0 ? 1 : -1;
            WallChoice wetBest = null, exteriorBest = null, longest = null;
            double wetLength = 0;
            for (int i = 0; i < polygon.Length; i++)
            {
                double[] a = polygon[i], b = polygon[(i + 1) % polygon.Length];
                double dx = b[0] - a[0], dy = b[1] - a[1];
                double length = Math.Sqrt(dx * dx + dy * dy);
                if (length < 1)
                    continue;
                double[] t = { dx / length, dy / length };
                WallChoice wall = new WallChoice
                {
                    Edge = i, A = a, B = b, Length = length, Tangent = t, Normal = new[] { -sign * t[1], sign * t[0] }
                };
                double wet = 0, covered = 0;
                if (neighbours != null)
                {
                    foreach (RoomNeighbour other in neighbours)
                    {
                        double shared = SharedLength(wall, other.Polygon);
                        covered += shared;
                        if (other.Wet)
                            wet += shared;
                    }
                }

                if (longest == null || length > longest.Length)
                    longest = Copy(wall, "longest");
                if (wet >= MinShared && (wetBest == null || wet > wetLength + 1e-6 || (Math.Abs(wet - wetLength) <= 1e-6 && length > wetBest.Length)))
                {
                    wetBest = Copy(wall, "wet");
                    wetLength = wet;
                }

                if (covered < length / 2 && (exteriorBest == null || length > exteriorBest.Length))
                    exteriorBest = Copy(wall, "exterior");
            }

            return wetBest ?? exteriorBest ?? longest;
        }

        private static WallChoice Copy(WallChoice wall, string reason)
        {
            return new WallChoice
            {
                Edge = wall.Edge, A = wall.A, B = wall.B, Length = wall.Length, Tangent = wall.Tangent, Normal = wall.Normal, Reason = reason
            };
        }

        // The length of the wall that edges of the other room run along, at most MaxWallGap behind it.
        private static double SharedLength(WallChoice wall, double[][] other)
        {
            if (other == null)
                return 0;
            double total = 0;
            for (int i = 0; i < other.Length; i++)
            {
                double[] c = other[i], d = other[(i + 1) % other.Length];
                double cdx = d[0] - c[0], cdy = d[1] - c[1];
                double len = Math.Sqrt(cdx * cdx + cdy * cdy);
                if (len < 1 || Math.Abs(wall.Tangent[0] * cdy - wall.Tangent[1] * cdx) / len > 0.02)
                    continue;
                double dc = wall.Normal[0] * (c[0] - wall.A[0]) + wall.Normal[1] * (c[1] - wall.A[1]);
                double dd = wall.Normal[0] * (d[0] - wall.A[0]) + wall.Normal[1] * (d[1] - wall.A[1]);
                if (dc > 50 || dd > 50 || dc < -MaxWallGap || dd < -MaxWallGap)
                    continue;
                double s1 = wall.Tangent[0] * (c[0] - wall.A[0]) + wall.Tangent[1] * (c[1] - wall.A[1]);
                double s2 = wall.Tangent[0] * (d[0] - wall.A[0]) + wall.Tangent[1] * (d[1] - wall.A[1]);
                double lo = Math.Max(0, Math.Min(s1, s2)), hi = Math.Min(wall.Length, Math.Max(s1, s2));
                if (hi > lo)
                    total += hi - lo;
            }

            return total;
        }

        /// <summary>
        /// Units of a wall, ceiling-suspended or floor-standing family with their back on the wall, front into the room (block -Y is the
        /// front), spread at equal spacing along the edge: the first of one is centred on it. Fits is false when they do not all
        /// fit along the edge.
        /// </summary>
        public static List<PlacedUnitPose> PlaceBacked(WallChoice wall, UnitFamily family, UnitModel model, int count)
        {
            return PlaceBacked(wall, family, model, count, 0, 0, 0, 0, null);
        }

        /// <summary>
        /// Rows of backed units (docs/UNIT_SPACING_PLAN.md S2): row 1 at <paramref name="wallMm"/> from the wall (0 = back on the wall), further rows at
        /// depth + gap across; along the wall the pitch is width + gap along (centred), or the equal spread when gap along is 0. rows 0 = one row.
        /// Conflicts: the wall distance is reduced first (down to 0), then the gap across down to 300, then Fits = false; the room depth comes from
        /// <paramref name="polygon"/> (null: unlimited). Warnings are on the first pose.
        /// </summary>
        public static List<PlacedUnitPose> PlaceBacked(WallChoice wall, UnitFamily family, UnitModel model, int count,
            double wallMm, double gapAlong, double gapAcross, int rows, double[][] polygon)
        {
            List<PlacedUnitPose> poses = new List<PlacedUnitPose>();
            if (wall == null || count < 1)
                return poses;
            double width = family.WidthOf(model), depth = family.HeightOf(model);
            List<string> notes = new List<string>();
            if (gapAlong > 0 && gapAlong < UnitPlacer.UnitGap)
                gapAlong = UnitPlacer.UnitGap;
            if (gapAcross > 0 && gapAcross < UnitPlacer.UnitGap)
                gapAcross = UnitPlacer.UnitGap;
            int cols = count;
            int nrows = 1;
            if (rows > 1)
            {
                nrows = Math.Min(rows, count);
                cols = (count + nrows - 1) / nrows;
            }

            int[] rowCounts = UnitGrid.RowCounts(count, nrows, cols);
            nrows = 0;
            foreach (int n in rowCounts)
                if (n > 0)
                    nrows++;

            double room = double.PositiveInfinity;
            if (polygon != null)
            {
                room = 0;
                foreach (double[] p in polygon)
                    room = Math.Max(room, (p[0] - wall.A[0]) * wall.Normal[0] + (p[1] - wall.A[1]) * wall.Normal[1]);
            }

            double usedWall = Math.Max(0, wallMm);
            bool fits = true;
            if (!double.IsInfinity(room))
            {
                double rowsDepth = nrows * depth;
                if (usedWall + rowsDepth + (nrows - 1) * (nrows > 1 && gapAcross > 0 ? gapAcross : 0) > room + 1e-6)
                {
                    double allowed = room - rowsDepth - (nrows - 1) * (nrows > 1 && gapAcross > 0 ? gapAcross : 0);
                    if (allowed >= 0)
                        usedWall = Math.Min(usedWall, allowed);
                    else
                    {
                        usedWall = 0;
                        if (nrows > 1 && gapAcross > 0)
                        {
                            double g = (room - rowsDepth) / (nrows - 1);
                            if (g >= UnitGrid.GapMin - 1e-6)
                            {
                                gapAcross = g;
                                notes.Add("khe giua hang giam con " + g.ToString("0", CultureInfo.InvariantCulture) + " mm");
                            }
                            else
                            {
                                gapAcross = UnitGrid.GapMin;
                                fits = false;
                            }
                        }
                        else
                            fits = false;
                    }

                    if (usedWall < wallMm - 1e-6)
                        notes.Add("khoang cach tuong giam con " + usedWall.ToString("0", CultureInfo.InvariantCulture) + " mm");
                }
            }

            double[] rowCentre = new double[nrows];
            for (int r = 0; r < nrows; r++)
            {
                if (nrows > 1 && gapAcross <= 0 && !double.IsInfinity(room))
                    rowCentre[r] = usedWall + (r + 0.5) / nrows * Math.Max(room - usedWall, nrows * depth);
                else
                    rowCentre[r] = usedWall + depth / 2 + r * (depth + (gapAcross > 0 ? gapAcross : UnitPlacer.UnitGap));
            }

            bool fitsAlong;
            double gapUsed;
            double[] cu = UnitGrid.Pitch(width, gapAlong, wall.Length, cols, out fitsAlong, out gapUsed);
            if (gapAlong > 0 && fitsAlong && cols > 1 && gapUsed < gapAlong - 1e-6)
                notes.Add("khe giua may giam con " + gapUsed.ToString("0", CultureInfo.InvariantCulture) + " mm");
            if (!fitsAlong)
                fits = false;
            if (!fits)
                notes.Add("luoi khong vua phong");

            for (int r = 0; r < nrows; r++)
            {
                int m = rowCounts[r];
                double shift = (cu[cols - 1] - cu[m - 1]) / 2;
                for (int k = 0; k < m; k++)
                {
                    double[] on = wall.PointAt(cu[k] + shift);
                    double d = rowCentre[r];
                    poses.Add(new PlacedUnitPose
                    {
                        X = on[0] + wall.Normal[0] * d, Y = on[1] + wall.Normal[1] * d, Rotation = wall.FrontRotation, Fits = fits,
                        Warning = poses.Count == 0 ? string.Join("; ", notes) : ""
                    });
                }
            }

            return poses;
        }
    }
}
