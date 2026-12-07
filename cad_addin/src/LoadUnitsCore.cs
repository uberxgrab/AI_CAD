using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using HvacAiCadAddin.Review;
using HvacAiCadAddin.Units;

namespace HvacAiCadAddin.Load
{
    // AutoCAD-free core of HVACLOADUNITS, the review of loads and indoor units (phase D1 of docs/SIZING_REVIEW_PLAN.md,
    // section 3.D): one row per room with its type, W/m2, kW and the units chosen for it, the edits the review window makes
    // (type, W/m2, safety factor, model and number of units, skip, place the units again), what each edit does to the draft
    // units in the drawing, the warnings, and the extended data of the drafts. Plain values only, so a console test project
    // links this file (tests/LoadCoreTests) with LoadCore.cs and UnitPlacementCore.cs.
    //
    // The drawing keeps the state (section 2 of the plan): each room under review carries
    //   [1001 HVACAI_LOADDRAFT][1000 type][1040 W/m2 override, -1 = the table's][1040 safety factor]
    //   [1070 flags: 1 type set by the user, 2 skipped][1071 pinned Daikin index, 0 = auto][1070 pinned number of units, 0 = auto]
    // and each draft unit is a real FCU-CAS-n kW block on the unit layer with
    //   [1001 HVACAI_UNITDRAFT][1000 room id][1071 index][1040 kW][1070 n][1070 of]   (as HVACAI_PLACED)
    //   [1040 x][1040 y][1040 rotation of the insertion when the command placed it][1000 handle of the room outline]
    // Commit runs heat_load.py once more with the rows' types and W/m2 overrides, writes HVACAI_LOAD and the label line as
    // HVACLOAD does, and turns the draft tags into HVACAI_PLACED where the units stand; Cancel erases the draft units.

    /// <summary>One draft indoor unit (a block reference with the HVACAI_UNITDRAFT tag).</summary>
    public sealed class LoadUnitsUnit
    {
        /// <summary>Movements smaller than this (mm) or turns smaller than <see cref="TurnTolerance"/> (radians) are not "moved".</summary>
        public const double MoveTolerance = 1.0;
        public const double TurnTolerance = 1e-4;

        public string Key;
        public string RoomKey;
        public string RoomId;
        public int Index;
        public double Kw;
        public int Number;
        public int Of;

        /// <summary>The block the draft unit is (set from the drawing; null: not known): tells the family and model of units of families without a Daikin index.</summary>
        public string BlockName;

        /// <summary>The insertion point and rotation now, and when the command placed the unit.</summary>
        public double X, Y, Rotation;
        public double OrigX, OrigY, OrigRotation;

        public bool Moved
        {
            get
            {
                double dx = X - OrigX, dy = Y - OrigY;
                double turn = Math.Abs(Math.IEEERemainder(Rotation - OrigRotation, 2 * Math.PI));
                return Math.Sqrt(dx * dx + dy * dy) > MoveTolerance || turn > TurnTolerance;
            }
        }
    }

    /// <summary>One room of the review: what the drawing says about it, and what the model computed.</summary>
    public sealed class LoadUnitsRow
    {
        /// <summary>Handle of the room outline (rows of several plans may share a room id).</summary>
        public string Key;
        public string Id;
        public string Name;
        public string Kind = "room";
        public double AreaM2;
        public double[][] Polygon = new double[0][];

        /// <summary>The floor number the model gave the row at its last Sync (docs/ROOM_ORDER_PLAN.md); 0 before.</summary>
        public int Floor;

        // ---- the review's values (the HVACAI_LOADDRAFT tag)
        public string Type = LoadCore.OtherType;
        public bool TypeByUser;
        public double? WOverride;
        public bool Skipped;
        public int PinIndex;
        public int PinCount;

        /// <summary>Unit family chosen for this room (a UnitCatalog name); null or unknown = the project default (UnitSettings.Family).</summary>
        public string Family;

        /// <summary>Ducted families: the assembly variant (null: the room type's profile) and the flexible duct length in mm (0: the profile's).</summary>
        public string Variant;
        public double FlexMm;

        /// <summary>Ducted and packaged units: the distance from the unit to the wall in mm (null: the room type's profile; plan P1, op set_offset).</summary>
        public double? OffsetMm;

        /// <summary>Ducted and packaged units: the distance from the unit to its supply diffusers in mm (0: the room type's profile; plan P3, op set_reach).</summary>
        public double ReachMm;

        /// <summary>Plan S4 (docs/UNIT_SPACING_PLAN.md): this room's own wall distance, gap along, gap across (mm) and rows; null = the project's / the room type's value (ops set_wall, set_gap_along, set_gap_across, set_rows).</summary>
        public double? WallMm;
        public double? GapAlongMm;
        public double? GapAcrossMm;
        public int? Rows;

        /// <summary>Plan F2 (docs/UNIT_FACING_PLAN.md): this room's own row facing "same" | "face" | "back"; null = the project's / the room type's (op set_facing).</summary>
        public string RowFacing;

        /// <summary>B2 (docs/UNIT_BACKGAP_PLAN.md): this room's own gap at the rear-to-rear pairs of rows in mm; null = the project's / the room type's (op set_gap_back).</summary>
        public double? GapBackMm;

        /// <summary>True when the row sets any of the four spacing values, the row facing or the back gap.</summary>
        public bool HasSpacing { get { return WallMm.HasValue || GapAlongMm.HasValue || GapAcrossMm.HasValue || Rows.HasValue || RowFacing != null || GapBackMm.HasValue; } }

        // ---- computed by LoadUnitsModel.Compute
        public bool Cooled;
        public double WPerM2;
        public double LoadKw;

        /// <summary>The units the row asks for (null: none: not cooled, no load or skipped).</summary>
        public UnitChoice Choice;

        public List<LoadUnitsUnit> Units = new List<LoadUnitsUnit>();

        public bool IsShaft { get { return string.Equals(Kind, "shaft", StringComparison.Ordinal); } }

        public bool Pinned { get { return PinIndex > 0 || PinCount > 0; } }

        /// <summary>Part C of docs/UNIT_BACKGAP_PLAN.md (3.3): the total capacity of the row's units, model kW x number of units; null without a choice.</summary>
        public double? UnitKwTotal
        {
            get { return Choice == null || Choice.Model == null || Choice.Units <= 0 ? (double?)null : Choice.Model.Kw * Choice.Units; }
        }

        public int MovedUnits
        {
            get
            {
                int moved = 0;
                foreach (LoadUnitsUnit unit in Units)
                {
                    if (unit.Moved)
                        moved++;
                }

                return moved;
            }
        }

        /// <summary>A copy of the review's values (not of the units and not computed).</summary>
        public LoadUnitsRow CloneValues()
        {
            return new LoadUnitsRow
            {
                Key = Key, Id = Id, Name = Name, Kind = Kind, AreaM2 = AreaM2, Polygon = Polygon, Floor = Floor,
                Type = Type, TypeByUser = TypeByUser, WOverride = WOverride, Skipped = Skipped, PinIndex = PinIndex, PinCount = PinCount,
                Family = Family, Variant = Variant, FlexMm = FlexMm, OffsetMm = OffsetMm, ReachMm = ReachMm, Units = Units,
                WallMm = WallMm, GapAlongMm = GapAlongMm, GapAcrossMm = GapAcrossMm, Rows = Rows, RowFacing = RowFacing, GapBackMm = GapBackMm
            };
        }
    }

    /// <summary>What an edit does to the draft units of its row.</summary>
    public enum UnitAction
    {
        /// <summary>The units already match the choice.</summary>
        None,

        /// <summary>Same number, another model: each block is swapped where it stands (moved units keep their place).</summary>
        Swap,

        /// <summary>Another number (and no unit was moved by hand): the room's units are placed again.</summary>
        Replace,

        /// <summary>Another number, but the user moved some units: they stay, the row warns, "Reset units" places them again.</summary>
        Keep,

        /// <summary>No unit wanted (not cooled, no load, skipped): the room's draft units are erased.</summary>
        Erase
    }

    public enum LoadUnitsEditKind
    {
        /// <summary>The row's values change (type, W/m2, pinned model / number, skipped).</summary>
        Row,

        /// <summary>The safety factor of every row.</summary>
        Safety,

        /// <summary>Assembly variant, flexible duct length or reach (plan P3): the assemblies of the row's units are drawn again where the units stand.</summary>
        Assembly,

        /// <summary>"Reset units": the row's units are placed again by the program, moved ones too.</summary>
        ResetUnits,

        /// <summary>Test only: a draft unit is moved, as the user does with MOVE.</summary>
        MoveUnit,

        /// <summary>The unit to wall offset (plan P1): the row's units are placed again by the program, moved ones too.</summary>
        Placement,

        /// <summary>One draft part of an assembly (a box, VCD or diffuser) is moved, as the user does with MOVE (plan P2, op move_part).</summary>
        MovePart,

        /// <summary>The flexible ducts of the row's ducted units are drawn again between their end parts where they stand (plan P2, op reconnect_flex).</summary>
        Reconnect
    }

    /// <summary>A checked edit, ready to be applied in command context.</summary>
    public sealed class LoadUnitsEdit
    {
        public LoadUnitsEditKind Kind;
        public string Op;
        public string RowKey;
        public string RowId;

        /// <summary>Row: the row's new values (computed, with its units as they are).</summary>
        public LoadUnitsRow Row;

        /// <summary>Safety: the new factor.</summary>
        public double Safety;

        /// <summary>MoveUnit / MovePart: the unit number and the new insertion point.</summary>
        public int Unit;
        public double X;
        public double Y;

        /// <summary>MovePart: the part id of the assembly (p4).</summary>
        public string Part;

        /// <summary>MoveUnit (plan P3): the supply diffusers stay, the rigid duct in between takes the move, then the flexible ducts.</summary>
        public bool KeepDiffusers;

        public string Describe()
        {
            return Kind == LoadUnitsEditKind.Safety
                ? "safety factor " + Safety.ToString("0.###", CultureInfo.InvariantCulture)
                : Op + " " + RowId;
        }
    }

    /// <summary>One test operation of HVACAI_TEST_REVIEW for HVACLOADUNITS (see <see cref="LoadUnitsScript"/>).</summary>
    [DataContract]
    public sealed class LoadUnitsOp
    {
        [DataMember(Name = "op")] public string Op;
        [DataMember(Name = "id")] public string Id;
        [DataMember(Name = "type")] public string Type;
        [DataMember(Name = "value")] public double? Value;
        [DataMember(Name = "index")] public int Index;
        [DataMember(Name = "count")] public int Count;
        [DataMember(Name = "family")] public string Family;
        [DataMember(Name = "variant")] public string Variant;
        [DataMember(Name = "x")] public double X;
        [DataMember(Name = "y")] public double Y;

        /// <summary>set_model: the model as its capacity in kW within the row's family (7.1), instead of the pin key in <see cref="Index"/> (plan P1).</summary>
        [DataMember(Name = "model")] public double? Model;

        /// <summary>move_part: the part id of the assembly (p4: a box, VCD or diffuser; plan P2).</summary>
        [DataMember(Name = "part")] public string Part;

        /// <summary>move_unit (plan P3): keep the supply diffusers (and the parts past the rigid duct) where they are; the duct takes the move.</summary>
        [DataMember(Name = "keep_diffusers")] public bool KeepDiffusers;

        /// <summary>set_facing (plan F2 of docs/UNIT_FACING_PLAN.md): "same" | "face" | "back"; null or empty clears (the project's / the room type's).</summary>
        [DataMember(Name = "facing")] public string Facing;

        public bool IsEnd { get { return IsOp("commit") || IsOp("cancel"); } }

        public bool IsOp(string name)
        {
            return string.Equals(Op, name, StringComparison.OrdinalIgnoreCase);
        }
    }

    [DataContract]
    public sealed class LoadUnitsScript
    {
        [DataMember(Name = "ops")] public LoadUnitsOp[] Ops;

        /// <summary>
        /// {"ops": [{"op":"set_type","id":"R3","type":"meeting"} ("auto": the type by the name), {"op":"set_wm2","id":"R2","value":200}
        /// (no value or a negative one: the table's), {"op":"set_safety","value":1.2}, {"op":"set_model","id":"R3","index":50,"count":2}
        /// (index 0 / count 0: chosen by the program; or "model":7.1, the kW of a model of the row's family), {"op":"auto_model","id":"R3"}, {"op":"skip","id":"R1"} (again: included),
        /// {"op":"reset_units","id":"R2"}, {"op":"set_family","id":"R2","family":"FCU-DUCT"} (empty: the project default), {"op":"set_variant","id":"R2",
        /// "variant":"2"} (empty: the profile's), {"op":"set_flex","id":"R2","value":2000} (0: the profile's, mm), {"op":"set_offset","id":"R2","value":800}
        /// (unit to wall in mm, ducted / packaged units; negative or none: the profile's), {"op":"set_reach","id":"R2","value":4500} (unit to the supply
        /// diffusers in mm, plan P3; 0 or none: the profile's), {"op":"move_unit","id":"R2","index":1,"x":2000,"y":3475} (the user's MOVE of unit 1;
        /// "keep_diffusers":true, plan P3: its supply diffusers stay, the rigid duct between is lengthened or cut, then the flexible ducts),
        /// {"op":"move_part","id":"R2","index":1,"part":"p4","x":5000,"y":3000} (the user's MOVE of a draft part of unit 1: the new insertion point),
        /// {"op":"reconnect_flex","id":"R2"} (the flexible ducts drawn again between their end parts, the rigid duct lengthened first when diffusers
        /// moved further; plans P2, P3), {"op":"set_facing","id":"R2","facing":"face"} (same / face / back; empty or none: the project's / the room
        /// type's; plan F2), {"op":"commit"}]}. Without a final commit or cancel the review stays open.
        /// </summary>
        public static LoadUnitsScript Parse(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
                throw new FormatException("The review script is empty.");
            DataContractJsonSerializer serializer = new DataContractJsonSerializer(typeof(LoadUnitsScript));
            try
            {
                using (MemoryStream stream = new MemoryStream(Encoding.UTF8.GetBytes(json.TrimStart('﻿'))))
                {
                    LoadUnitsScript script = (LoadUnitsScript)serializer.ReadObject(stream);
                    if (script == null || script.Ops == null)
                        throw new FormatException("The review script has no ops.");
                    return script;
                }
            }
            catch (SerializationException ex)
            {
                throw new FormatException("The review script is not valid JSON: " + ex.Message, ex);
            }
        }
    }

    /// <summary>The extended data of the drafts, as plain values (the 1001 application name first, as the CAD returns them).</summary>
    public static class LoadUnitsTags
    {
        public const string RoomDraftApp = "HVACAI_LOADDRAFT";
        public const string UnitDraftApp = UnitSettings.DraftApp;

        public const int FlagTypeByUser = 1;
        public const int FlagSkipped = 2;

        /// <summary>
        /// The values after the application name: type, W/m2 override (-1 none), safety, flags, pinned index, pinned count; then, only when
        /// the room has them (unit-families plan U3b), family name ("" = the project default), assembly variant ("" = the profile's) and flexible
        /// duct length (0 = the profile's); then, only when the room has one (plan P1 of docs/AI_EDIT_FLEX_PLAN.md), the unit to wall offset in mm
        /// (-1 = the profile's when only a reach follows); then, only when the room has one (plan P3), the unit to supply diffuser distance in mm;
        /// then, only when the room has any (plan S4), wall distance, gap along, gap across (mm) and rows (-1 = not set for each); then, only
        /// when the room has one (plan F2 of docs/UNIT_FACING_PLAN.md), the row facing as an integer (<see cref="FacingCode"/>: 0 same, 1 face, 2 back);
        /// then, only when the room has one (B2 of docs/UNIT_BACKGAP_PLAN.md), the back gap in mm at index 16, the facing at 15 then always written
        /// (-1 = not set). Rows without a back gap keep their older tags byte for byte.
        /// </summary>
        public static object[] RoomValues(LoadUnitsRow row, double safety)
        {
            int flags = (row.TypeByUser ? FlagTypeByUser : 0) | (row.Skipped ? FlagSkipped : 0);
            int facing = FacingCode(row.RowFacing);
            if (row.GapBackMm.HasValue)
            {
                return new object[]
                {
                    row.Type ?? LoadCore.OtherType,
                    row.WOverride.HasValue ? row.WOverride.Value : -1.0,
                    safety,
                    (short)flags,
                    row.PinIndex,
                    (short)row.PinCount,
                    row.Family ?? "",
                    row.Variant ?? "",
                    row.FlexMm,
                    row.OffsetMm.HasValue ? row.OffsetMm.Value : -1.0,
                    row.ReachMm,
                    row.WallMm.HasValue ? row.WallMm.Value : -1.0,
                    row.GapAlongMm.HasValue ? row.GapAlongMm.Value : -1.0,
                    row.GapAcrossMm.HasValue ? row.GapAcrossMm.Value : -1.0,
                    row.Rows.HasValue ? row.Rows.Value : -1,
                    facing,
                    row.GapBackMm.Value
                };
            }

            if (row.HasSpacing && facing >= 0)
            {
                return new object[]
                {
                    row.Type ?? LoadCore.OtherType,
                    row.WOverride.HasValue ? row.WOverride.Value : -1.0,
                    safety,
                    (short)flags,
                    row.PinIndex,
                    (short)row.PinCount,
                    row.Family ?? "",
                    row.Variant ?? "",
                    row.FlexMm,
                    row.OffsetMm.HasValue ? row.OffsetMm.Value : -1.0,
                    row.ReachMm,
                    row.WallMm.HasValue ? row.WallMm.Value : -1.0,
                    row.GapAlongMm.HasValue ? row.GapAlongMm.Value : -1.0,
                    row.GapAcrossMm.HasValue ? row.GapAcrossMm.Value : -1.0,
                    row.Rows.HasValue ? row.Rows.Value : -1,
                    facing
                };
            }

            if (row.HasSpacing)
            {
                return new object[]
                {
                    row.Type ?? LoadCore.OtherType,
                    row.WOverride.HasValue ? row.WOverride.Value : -1.0,
                    safety,
                    (short)flags,
                    row.PinIndex,
                    (short)row.PinCount,
                    row.Family ?? "",
                    row.Variant ?? "",
                    row.FlexMm,
                    row.OffsetMm.HasValue ? row.OffsetMm.Value : -1.0,
                    row.ReachMm,
                    row.WallMm.HasValue ? row.WallMm.Value : -1.0,
                    row.GapAlongMm.HasValue ? row.GapAlongMm.Value : -1.0,
                    row.GapAcrossMm.HasValue ? row.GapAcrossMm.Value : -1.0,
                    row.Rows.HasValue ? row.Rows.Value : -1
                };
            }

            if (row.ReachMm > 0)
            {
                return new object[]
                {
                    row.Type ?? LoadCore.OtherType,
                    row.WOverride.HasValue ? row.WOverride.Value : -1.0,
                    safety,
                    (short)flags,
                    row.PinIndex,
                    (short)row.PinCount,
                    row.Family ?? "",
                    row.Variant ?? "",
                    row.FlexMm,
                    row.OffsetMm.HasValue ? row.OffsetMm.Value : -1.0,
                    row.ReachMm
                };
            }

            if (row.OffsetMm.HasValue)
            {
                return new object[]
                {
                    row.Type ?? LoadCore.OtherType,
                    row.WOverride.HasValue ? row.WOverride.Value : -1.0,
                    safety,
                    (short)flags,
                    row.PinIndex,
                    (short)row.PinCount,
                    row.Family ?? "",
                    row.Variant ?? "",
                    row.FlexMm,
                    row.OffsetMm.Value
                };
            }

            if (!string.IsNullOrEmpty(row.Family) || !string.IsNullOrEmpty(row.Variant) || row.FlexMm > 0)
            {
                return new object[]
                {
                    row.Type ?? LoadCore.OtherType,
                    row.WOverride.HasValue ? row.WOverride.Value : -1.0,
                    safety,
                    (short)flags,
                    row.PinIndex,
                    (short)row.PinCount,
                    row.Family ?? "",
                    row.Variant ?? "",
                    row.FlexMm
                };
            }

            return new object[]
            {
                row.Type ?? LoadCore.OtherType,
                row.WOverride.HasValue ? row.WOverride.Value : -1.0,
                safety,
                (short)flags,
                row.PinIndex,
                (short)row.PinCount
            };
        }

        /// <summary>Reads a HVACAI_LOADDRAFT tag into the row; false when the values are not one.</summary>
        public static bool ReadRoom(IList<object> values, LoadUnitsRow row, out double safety)
        {
            safety = 0;
            if (values == null || values.Count < 7)
                return false;
            double w, s;
            if (!AsDouble(values[2], out w) || !AsDouble(values[3], out s))
                return false;
            string type = values[1] as string;
            row.Type = string.IsNullOrEmpty(type) ? LoadCore.OtherType : type;
            row.WOverride = w >= 0 ? (double?)w : null;
            int flags = AsInt(values[4]);
            row.TypeByUser = (flags & FlagTypeByUser) != 0;
            row.Skipped = (flags & FlagSkipped) != 0;
            row.PinIndex = Math.Max(0, AsInt(values[5]));
            row.PinCount = Math.Max(0, AsInt(values[6]));
            row.Family = null;
            row.Variant = null;
            row.FlexMm = 0;
            row.OffsetMm = null;
            row.ReachMm = 0;
            row.WallMm = null;
            row.GapAlongMm = null;
            row.GapAcrossMm = null;
            row.Rows = null;
            row.RowFacing = null;
            row.GapBackMm = null;
            if (values.Count >= 10)
            {
                string family = values[7] as string, variant = values[8] as string;
                double flex;
                row.Family = string.IsNullOrEmpty(family) ? null : family;
                row.Variant = string.IsNullOrEmpty(variant) ? null : variant;
                row.FlexMm = AsDouble(values[9], out flex) && flex > 0 ? flex : 0;
            }

            double offset;
            if (values.Count >= 11 && AsDouble(values[10], out offset) && offset >= 0)
                row.OffsetMm = offset;
            double reach;
            if (values.Count >= 12 && AsDouble(values[11], out reach) && reach > 0)
                row.ReachMm = reach;
            double spacing;
            if (values.Count >= 16)
            {
                if (AsDouble(values[12], out spacing) && spacing >= 0) row.WallMm = spacing;
                if (AsDouble(values[13], out spacing) && spacing >= 0) row.GapAlongMm = spacing;
                if (AsDouble(values[14], out spacing) && spacing >= 0) row.GapAcrossMm = spacing;
                if (AsDouble(values[15], out spacing) && spacing >= 0) row.Rows = (int)Math.Round(spacing);
            }

            // plan F2: the row facing at index 15 (16 with the application name); older tags stop before it (not set)
            if (values.Count >= 17 && AsDouble(values[16], out spacing))
                row.RowFacing = FacingOfCode((int)Math.Round(spacing));

            // B2: the back gap at index 16 (17 with the application name); older tags stop before it (not set)
            if (values.Count >= 18 && AsDouble(values[17], out spacing) && spacing >= 0)
                row.GapBackMm = spacing;

            safety = s;
            return true;
        }

        /// <summary>Plan F2: the tag integer of a row facing: 0 same, 1 face, 2 back; -1 for null or unknown text (not set).</summary>
        public static int FacingCode(string facing)
        {
            string t = UnitSpacing.NormalizeFacing(facing);
            return t == UnitSpacing.FacingSame ? 0 : t == UnitSpacing.FacingFace ? 1 : t == UnitSpacing.FacingBack ? 2 : -1;
        }

        /// <summary>Plan F2: the row facing of a tag integer (null for any other value).</summary>
        public static string FacingOfCode(int code)
        {
            return code == 0 ? UnitSpacing.FacingSame : code == 1 ? UnitSpacing.FacingFace : code == 2 ? UnitSpacing.FacingBack : null;
        }

        /// <summary>Reads a HVACAI_UNITDRAFT tag; null when the values are not one. The insertion now is set by the caller.</summary>
        public static LoadUnitsUnit ReadUnit(IList<object> values)
        {
            if (values == null || values.Count < 10)
                return null;
            LoadUnitsUnit unit = new LoadUnitsUnit
            {
                RoomId = values[1] as string ?? "",
                Index = AsInt(values[2]),
                Number = AsInt(values[4]),
                Of = AsInt(values[5]),
                RoomKey = values[9] as string ?? ""
            };
            if (!AsDouble(values[3], out unit.Kw) || !AsDouble(values[6], out unit.OrigX) || !AsDouble(values[7], out unit.OrigY)
                || !AsDouble(values[8], out unit.OrigRotation))
                return null;
            return unit;
        }

        private static bool AsDouble(object value, out double result)
        {
            result = 0;
            if (value is double)
                result = (double)value;
            else if (value is int || value is short || value is long)
                result = Convert.ToDouble(value, CultureInfo.InvariantCulture);
            else
                return false;
            return !double.IsNaN(result) && !double.IsInfinity(result);
        }

        private static int AsInt(object value)
        {
            if (value is int || value is short || value is long)
                return Convert.ToInt32(value, CultureInfo.InvariantCulture);
            if (value is double)
                return (int)Math.Round((double)value);
            return 0;
        }
    }

    /// <summary>
    /// Room kinds of the unit-families plan (assumption B), taken from the heat-load type that LoadCore.Classify finds in the room name
    /// (accent- and case-insensitive, Vietnamese and English keywords of heat_load_table.json), plus the rooms a wall unit goes next to.
    /// </summary>
    public static class RoomProfiles
    {
        public const string Bedroom = "bedroom";
        public const string Living = "living";
        public const string Office = "office";
        public const string Meeting = "meeting";
        public const string Corridor = "corridor";
        public const string Other = "other";

        /// <summary>Profile of a heat-load type: hotel rooms are bedrooms, lobby / reception is the corridor profile, the rest other.</summary>
        public static string OfType(string loadType)
        {
            switch (loadType)
            {
                case "bedroom":
                case "hotel":
                    return Bedroom;
                case "living":
                    return Living;
                case "office":
                    return Office;
                case "meeting":
                    return Meeting;
                case "lobby":
                    return Corridor;
                default:
                    return Other;
            }
        }

        public static string OfName(string name, LoadTable table)
        {
            return OfType(LoadCore.Classify(name, "room", table));
        }

        /// <summary>
        /// True for a WC / bathroom / balcony: the heat-load types wc and balcony (wc, toilet, ve sinh, bathroom, ban cong, lo gia,
        /// balcony, ...) or the abbreviation `VS` / `VSH` (also `VS1`), which the table does not list.
        /// </summary>
        public static bool IsWetOrBalcony(string name, LoadTable table)
        {
            string type = LoadCore.Classify(name, "room", table);
            if (type == "wc" || type == "balcony")
                return true;
            return System.Text.RegularExpressions.Regex.IsMatch(LoadCore.Normalize(name), "(?<![a-z0-9])vsh?(?![a-z])");
        }
    }

    /// <summary>The rows of one review, the table and the unit settings they are computed with, and the edits.</summary>
    public sealed class LoadUnitsModel
    {
        public LoadTable Table;
        public UnitSettings Settings = new UnitSettings();
        public double Safety = 1.1;
        public readonly List<LoadUnitsRow> Rows = new List<LoadUnitsRow>();

        /// <summary>docs/ROOM_ORDER_PLAN.md: the floor frames of the drawing and the floor gap (mm); the rows are listed in floor order.</summary>
        public IList<FloorFrame> Frames = new List<FloorFrame>();
        public double FloorGapMm = RoomOrder.DefaultGapMm;

        /// <summary>Draft units whose room is not under review (its outline erased): erased at Commit and Cancel.</summary>
        public readonly List<LoadUnitsUnit> Orphans = new List<LoadUnitsUnit>();

        public UnitFamily Family { get { return UnitCatalog.Find(Settings.Family); } }

        /// <summary>True for the families that have an assembly (boxes, diffusers, flexible ducts): ducted and packaged.</summary>
        public static bool IsAssemblyFamily(UnitFamily family)
        {
            return family != null && (family.Mount == UnitMount.Ducted || family.Mount == UnitMount.Packaged);
        }

        /// <summary>The sample assembly library for the Var. check and list (S4a); null or returning null: no library (no template), every variant is accepted.</summary>
        public Func<AssemblyLibrary> LibraryProvider;

        /// <summary>
        /// The variants available for a row (its family and the model it uses: the pinned one, else the chosen one), or null when that
        /// is not known (no library, not an assembly family, no model yet).
        /// </summary>
        public List<string> VariantsFor(LoadUnitsRow row)
        {
            AssemblyLibrary library = LibraryProvider == null ? null : LibraryProvider();
            UnitFamily family = FamilyOf(row);
            if (library == null || row == null || !IsAssemblyFamily(family))
                return null;
            UnitModel model = row.PinIndex > 0 ? ModelOf(row.PinIndex, family) : (row.Choice == null ? null : row.Choice.Model);
            if (model == null)
                return null;
            List<string> list = library.VariantsFor(family, model);
            return list.Count == 0 ? null : list;
        }

        /// <summary>True when the W/m2 table says its values are placeholders (the window says so in red).</summary>
        public bool Placeholder
        {
            get { return Table != null && (Table.Note ?? "").IndexOf("PLACEHOLDER", StringComparison.OrdinalIgnoreCase) >= 0; }
        }

        /// <summary>The type keys of the table, in table order (the choices of the Type column).</summary>
        public List<string> TypeKeys()
        {
            return Table == null ? new List<string> { LoadCore.OtherType } : Table.Keys();
        }

        /// <summary>Takes the rows and units read from the drawing: units go to their room (by outline handle), rows are sorted by id and computed.</summary>
        public void Sync(IEnumerable<LoadUnitsRow> rows, IEnumerable<LoadUnitsUnit> units)
        {
            Rows.Clear();
            Orphans.Clear();
            Dictionary<string, LoadUnitsRow> byKey = new Dictionary<string, LoadUnitsRow>(StringComparer.OrdinalIgnoreCase);
            foreach (LoadUnitsRow row in rows)
            {
                row.Units = new List<LoadUnitsUnit>();
                Rows.Add(row);
                if (row.Key != null)
                    byKey[row.Key] = row;
            }

            foreach (LoadUnitsUnit unit in units)
            {
                LoadUnitsRow row;
                if (unit.RoomKey != null && byKey.TryGetValue(unit.RoomKey, out row))
                    row.Units.Add(unit);
                else
                    Orphans.Add(unit);
            }

            foreach (LoadUnitsRow row in Rows)
            {
                row.Units.Sort((a, b) => a.Number.CompareTo(b.Number));
                Compute(row);
            }

            // The list order of the room review (floors left to right and top to bottom, rows, left to right): the id and the key
            // only break a tie, so the order is the same on every refresh.
            Rows.Sort((a, b) =>
            {
                int byId = string.Compare(a.Id, b.Id, StringComparison.OrdinalIgnoreCase);
                return byId != 0 ? byId : string.Compare(a.Key, b.Key, StringComparison.OrdinalIgnoreCase);
            });
            // O5: the rows are committed rooms, so a floor keeps the number its ids show (201... is floor 2 even when floor 1 is not selected).
            List<double[][]> polygons = new List<double[][]>();
            List<string> ids = new List<string>();
            foreach (LoadUnitsRow row in Rows)
            {
                polygons.Add(row.Polygon);
                ids.Add(row.Id);
            }

            FloorLayout layout = RoomOrder.Layout(polygons, null, Frames, FloorGapMm, null, ids);
            List<LoadUnitsRow> ordered = new List<LoadUnitsRow>();
            foreach (int index in layout.Order)
            {
                Rows[index].Floor = layout.Floor[index];
                ordered.Add(Rows[index]);
            }

            Rows.Clear();
            Rows.AddRange(ordered);
        }

        /// <summary>The row's W/m2 and kW (LoadCore.RoomLoad, the formula of heat_load.py) and the units it asks for.</summary>
        public void Compute(LoadUnitsRow row)
        {
            bool cooled;
            double w;
            row.LoadKw = LoadCore.RoomLoad(Table, row.Type, row.Kind, row.AreaM2, row.WOverride, Safety, out cooled, out w);
            row.Cooled = cooled;
            row.WPerM2 = w;
            row.Choice = row.Skipped ? null : ChoiceFor(row.LoadKw, cooled, row.PinIndex, row.PinCount, FamilyOf(row));
        }

        /// <summary>
        /// The units for a load: UnitSelector.Choose (what HVACPLACEUNITS's dialog chooses), with the pinned number of units. A pinned
        /// model replaces the chosen one; without a pinned number the units are as many as that model needs (at most the settings'
        /// most units per room). Undersized when the units together are smaller than the load, with the tolerance.
        /// </summary>
        public UnitChoice ChoiceFor(double loadKw, bool cooled, int pinIndex, int pinCount, UnitFamily family = null)
        {
            if (!cooled || double.IsNaN(loadKw) || loadKw <= 0)
                return null;
            family = family ?? Family;
            return UnitSelector.ChoosePinned(loadKw, family, Settings, pinIndex > 0 ? ModelOf(pinIndex, family) : null, pinCount);
        }

        /// <summary>The family of a room: its own choice, else the project default.</summary>
        public UnitFamily FamilyOf(LoadUnitsRow row)
        {
            return UnitCatalog.FamilyFor(row == null ? null : row.Family, Settings);
        }

        /// <summary>The manual pick list of a family's Model cell: pin key and label ("7.1 kW") of each of its models, in catalog order.</summary>
        public static List<KeyValuePair<int, string>> ModelChoices(UnitFamily family)
        {
            List<KeyValuePair<int, string>> list = new List<KeyValuePair<int, string>>();
            if (family != null)
            {
                foreach (UnitModel model in family.Models)
                    list.Add(new KeyValuePair<int, string>(UnitCatalog.PinKeyOf(model), model.Kw.ToString("0.0##", CultureInfo.InvariantCulture) + " kW"));
            }

            return list;
        }

        /// <summary>The model of a pin key (the Daikin index, or 1000 + 10 x kW for the local units: UnitCatalog.PinKeyOf), or null.</summary>
        public UnitModel ModelOf(int index, UnitFamily family = null)
        {
            return UnitCatalog.ModelOfPin(family ?? Family, index);
        }

        /// <summary>The row of an id (the first one when ids repeat) or of an outline handle.</summary>
        public LoadUnitsRow Find(string idOrKey)
        {
            if (string.IsNullOrEmpty(idOrKey))
                return null;
            foreach (LoadUnitsRow row in Rows)
            {
                if (string.Equals(row.Key, idOrKey, StringComparison.OrdinalIgnoreCase))
                    return row;
            }

            foreach (LoadUnitsRow row in Rows)
            {
                if (string.Equals(row.Id, idOrKey, StringComparison.OrdinalIgnoreCase))
                    return row;
            }

            return null;
        }

        /// <summary>What has to happen to the row's units so that they match its choice (<see cref="UnitAction"/>).</summary>
        public static UnitAction ActionFor(LoadUnitsRow row)
        {
            int wanted = row.Choice == null ? 0 : row.Choice.Units;
            int have = row.Units.Count;
            if (wanted == 0)
                return have == 0 ? UnitAction.None : UnitAction.Erase;
            if (have == wanted)
            {
                // another family: the units are placed again, wherever the old ones stand (the mount decides where they go)
                UnitFamily wantedFamily = UnitCatalog.FamilyOfBlock(row.Choice.Model.BlockName);
                foreach (LoadUnitsUnit unit in row.Units)
                {
                    UnitFamily was = UnitCatalog.FamilyOfBlock(unit.BlockName);
                    if (was != null && wantedFamily != null && !ReferenceEquals(was, wantedFamily))
                        return UnitAction.Replace;
                }

                foreach (LoadUnitsUnit unit in row.Units)
                {
                    UnitModel model = row.Choice.Model;
                    if (unit.Index != model.Index || Math.Abs(unit.Kw - model.Kw) > 1e-6
                        || (unit.BlockName != null && !string.Equals(unit.BlockName, model.BlockName, StringComparison.OrdinalIgnoreCase)))
                        return UnitAction.Swap;
                }

                return UnitAction.None;
            }

            return have > 0 && row.MovedUnits > 0 ? UnitAction.Keep : UnitAction.Replace;
        }

        public const string FlagUndersized = "dàn nhỏ hơn tải";
        public const string FlagUnitsDiffer = "dàn khác với lựa chọn: bấm Reset units";
        public const string FlagSkipped = "bỏ qua: không ghi gì cho phòng này";
        public const string FlagNoUnits = "có làm lạnh nhưng không có dàn (tải 0)";

        /// <summary>The warnings of a row (the window's last column; a row with one is coloured).</summary>
        public List<string> FlagsOf(LoadUnitsRow row)
        {
            List<string> flags = new List<string>();
            if (row.Skipped)
            {
                flags.Add(FlagSkipped);
                if (row.Units.Count > 0)
                    flags.Add(FlagUnitsDiffer);
                return flags;
            }

            if (row.Choice != null && row.Choice.Undersized)
                flags.Add(FlagUndersized);
            if (ActionFor(row) != UnitAction.None)
                flags.Add(FlagUnitsDiffer);
            if (row.Cooled && row.Choice == null)
                flags.Add(FlagNoUnits);
            return flags;
        }

        public string FlagTextOf(LoadUnitsRow row)
        {
            return string.Join("; ", FlagsOf(row).ToArray());
        }

        public double TotalKw
        {
            get
            {
                double total = 0;
                foreach (LoadUnitsRow row in Rows)
                {
                    if (!row.Skipped)
                        total += row.LoadKw;
                }

                return total;
            }
        }

        public int UnitCount
        {
            get
            {
                int units = 0;
                foreach (LoadUnitsRow row in Rows)
                    units += row.Units.Count;
                return units;
            }
        }

        public int MovedCount
        {
            get
            {
                int moved = 0;
                foreach (LoadUnitsRow row in Rows)
                    moved += row.MovedUnits;
                return moved;
            }
        }

        /// <summary>"3 rooms, 10.3 kW, 2 units".</summary>
        public string Summary()
        {
            int skipped = 0;
            foreach (LoadUnitsRow row in Rows)
            {
                if (row.Skipped)
                    skipped++;
            }

            return string.Format(CultureInfo.InvariantCulture, "{0} rooms{1}, {2:0.0} kW, {3} units",
                Rows.Count, skipped > 0 ? string.Format(CultureInfo.InvariantCulture, " ({0} skipped)", skipped) : "", TotalKw, UnitCount);
        }

        /// <summary>"Units moved by hand: 3 (they keep their place when the load changes)."</summary>
        public string MovedText()
        {
            return string.Format(CultureInfo.InvariantCulture, "Units moved by hand: {0} (they keep their place when the load changes).", MovedCount);
        }

        /// <summary>The model text of a row's choice: "7.1 kW", "2 x 11.2 kW", "-" for none.</summary>
        public static string UnitsText(LoadUnitsRow row)
        {
            if (row.Choice == null)
                return "-";
            string kw = row.Choice.Model.Kw.ToString("0.0##", CultureInfo.InvariantCulture) + " kW";
            return row.Choice.Units == 1 ? kw : row.Choice.Units.ToString(CultureInfo.InvariantCulture) + " x " + kw;
        }

        /// <summary>The largest unit to wall offset of set_offset (mm), as set_unit_profile's offset_mm.</summary>
        public const double MaxOffsetMm = 5000;

        /// <summary>
        /// Checks the value of one of the four spacing ops (plan S4): null / negative clears (the project's / room type's value); wall 0 to
        /// <see cref="UnitGrid.WallMax"/>; gaps 0 or 300 to 10000 (a value in (0, 300) is accepted with <paramref name="warning"/>); rows a whole 0 to 10.
        /// Returns false with <paramref name="error"/> when the value is refused.
        /// </summary>
        public static bool CheckSpacing(string op, double? value, out double? result, out string warning, out string error)
        {
            result = null;
            warning = null;
            error = null;
            if (!value.HasValue || value.Value < 0)
                return true;
            double v = value.Value;
            if (double.IsNaN(v) || double.IsInfinity(v))
            {
                error = "the value must be a finite number (negative or none: the project's / the room type's value)";
                return false;
            }

            if (op == "set_wall")
            {
                if (!UnitGrid.ValidWall(v))
                {
                    error = "the wall distance must be 0 to " + UnitGrid.WallMax.ToString("0", CultureInfo.InvariantCulture) + " mm (negative or none: the project's / the room type's)";
                    return false;
                }
            }
            else if (op == "set_rows")
            {
                if (Math.Abs(v - Math.Round(v)) > 1e-9 || !UnitGrid.ValidRows((int)Math.Round(v)))
                {
                    error = "the number of rows must be a whole number 0 to " + UnitGrid.RowsMax.ToString(CultureInfo.InvariantCulture)
                        + " (0 = automatic; negative or none: the project's / the room type's)";
                    return false;
                }
            }
            else if (!UnitGrid.ValidGap(v, out warning))
            {
                error = "the gap must be 0 or " + UnitGrid.GapMin.ToString("0", CultureInfo.InvariantCulture) + " to "
                    + UnitGrid.GapMax.ToString("0", CultureInfo.InvariantCulture) + " mm (negative or none: the project's / the room type's)";
                return false;
            }

            result = v;
            return true;
        }

        /// <summary>Checks an operation against the rows; returns the edit, or null with the reason.</summary>
        public LoadUnitsEdit Plan(LoadUnitsOp op, out string error)
        {
            error = null;
            if (op == null || string.IsNullOrEmpty(op.Op))
            {
                error = "no operation";
                return null;
            }

            string name = op.Op.ToLowerInvariant();
            if (name == "set_safety")
            {
                double value = op.Value.HasValue ? op.Value.Value : double.NaN;
                string problem;
                if (!new LoadSettings { SafetyFactor = value }.IsValid(out problem))
                {
                    error = problem;
                    return null;
                }

                return new LoadUnitsEdit { Kind = LoadUnitsEditKind.Safety, Op = name, Safety = value };
            }

            LoadUnitsRow row = Find(op.Id);
            if (row == null)
            {
                error = "no row " + (op.Id ?? "(none)");
                return null;
            }

            LoadUnitsEdit edit = new LoadUnitsEdit { Op = name, RowKey = row.Key, RowId = row.Id, Kind = LoadUnitsEditKind.Row };
            LoadUnitsRow next = row.CloneValues();
            switch (name)
            {
                case "set_type":
                {
                    string type = (op.Type ?? "").Trim();
                    if (type.Length == 0 || string.Equals(type, "auto", StringComparison.OrdinalIgnoreCase))
                    {
                        next.Type = LoadCore.Classify(row.Name, row.Kind, Table);
                        next.TypeByUser = false;
                    }
                    else if (Table == null || !Table.Types.ContainsKey(type))
                    {
                        error = "unknown room type " + type;
                        return null;
                    }
                    else
                    {
                        next.Type = type;
                        next.TypeByUser = true;
                    }

                    break;
                }
                case "set_wm2":
                {
                    double value = op.Value.HasValue ? op.Value.Value : -1;
                    if (double.IsNaN(value) || double.IsInfinity(value) || value > 5000)
                    {
                        error = "W/m2 must be a number from 0 to 5000";
                        return null;
                    }

                    if (value >= 0 && !row.Cooled)
                    {
                        error = "the room type " + row.Type + " is not cooled; change the type first";
                        return null;
                    }

                    next.WOverride = value >= 0 ? (double?)value : null;
                    break;
                }
                case "set_model":
                {
                    int pin = op.Index;
                    if (op.Model.HasValue)
                    {
                        UnitModel wanted = op.Model.Value > 0 ? UnitCatalog.ModelOfKw(FamilyOf(row), op.Model.Value) : null;
                        if (op.Model.Value > 0 && wanted == null)
                        {
                            error = "no " + FamilyOf(row).Name + " model of " + op.Model.Value.ToString("0.0##", CultureInfo.InvariantCulture)
                                + " kW; the models are " + UnitCatalog.KwListText(FamilyOf(row));
                            return null;
                        }

                        pin = UnitCatalog.PinKeyOf(wanted);
                    }

                    if (pin < 0 || (pin > 0 && ModelOf(pin, FamilyOf(row)) == null))
                    {
                        error = "no " + FamilyOf(row).Name + " model with the index " + pin.ToString(CultureInfo.InvariantCulture)
                            + "; the models are " + UnitCatalog.KwListText(FamilyOf(row));
                        return null;
                    }

                    if (op.Count < 0 || op.Count > 50)
                    {
                        error = "the number of units must be from 1 to 50 (0: chosen by the program)";
                        return null;
                    }

                    if (!row.Cooled || row.LoadKw <= 0)
                    {
                        error = "the room has no load, so it gets no unit";
                        return null;
                    }

                    next.PinIndex = pin;
                    next.PinCount = op.Count;
                    break;
                }
                case "auto_model":
                    next.PinIndex = 0;
                    next.PinCount = 0;
                    break;
                case "set_family":
                {
                    string familyName = (op.Family ?? op.Type ?? "").Trim();
                    if (familyName.Length == 0 || string.Equals(familyName, "auto", StringComparison.OrdinalIgnoreCase) || familyName == "(default)")
                        next.Family = null;
                    else if (UnitCatalog.TryFind(familyName) == null)
                    {
                        error = "unknown unit family " + familyName;
                        return null;
                    }
                    else
                        next.Family = UnitCatalog.TryFind(familyName).Name;
                    next.PinIndex = 0;
                    break;
                }
                case "set_variant":
                {
                    string variant = (op.Variant ?? op.Type ?? "").Trim();
                    if (!IsAssemblyFamily(FamilyOf(row)))
                    {
                        error = "the family " + FamilyOf(row).Name + " has no assembly (ducted and packaged units only)";
                        return null;
                    }

                    bool autoVariant = variant.Length == 0 || string.Equals(variant, "auto", StringComparison.OrdinalIgnoreCase);
                    // S4a: an unknown variant is refused with the valid list. Without a library (no template loaded) or without a known
                    // model the list is unknown (null) and the variant is accepted as before.
                    List<string> valid = autoVariant ? null : VariantsFor(row);
                    if (valid != null && valid.IndexOf(variant) < 0)
                    {
                        error = "no variant " + variant + " for " + FamilyOf(row).Name + " with this unit model; the variants are " + string.Join(", ", valid);
                        return null;
                    }

                    next.Variant = autoVariant ? null : variant;
                    edit.Kind = LoadUnitsEditKind.Assembly;
                    break;
                }
                case "set_flex":
                {
                    double value = op.Value.HasValue ? op.Value.Value : 0;
                    if (!IsAssemblyFamily(FamilyOf(row)))
                    {
                        error = "the family " + FamilyOf(row).Name + " has no flexible ducts (ducted and packaged units only)";
                        return null;
                    }

                    if (double.IsNaN(value) || value < 0 || (value > 0 && (value < AssemblyLibrary.MinFlexMm || value > AssemblyLibrary.MaxFlexMm)))
                    {
                        error = "the flexible duct length must be " + AssemblyLibrary.MinFlexMm.ToString("0", CultureInfo.InvariantCulture) + " to "
                            + AssemblyLibrary.MaxFlexMm.ToString("0", CultureInfo.InvariantCulture) + " mm (0: the profile's)";
                        return null;
                    }

                    next.FlexMm = value;
                    edit.Kind = LoadUnitsEditKind.Assembly;
                    break;
                }
                case "set_offset":
                {
                    double value = op.Value.HasValue ? op.Value.Value : -1;
                    if (!IsAssemblyFamily(FamilyOf(row)))
                    {
                        error = "the family " + FamilyOf(row).Name + " has no wall offset (ducted and packaged units only)";
                        return null;
                    }

                    if (double.IsNaN(value) || double.IsInfinity(value) || value > MaxOffsetMm)
                    {
                        error = "the unit to wall offset must be 0 to " + MaxOffsetMm.ToString("0", CultureInfo.InvariantCulture)
                            + " mm (negative: the profile's)";
                        return null;
                    }

                    next.OffsetMm = value >= 0 ? (double?)value : null;
                    edit.Kind = LoadUnitsEditKind.Placement;
                    break;
                }
                case "set_reach":
                {
                    double value = op.Value.HasValue ? op.Value.Value : 0;
                    if (!IsAssemblyFamily(FamilyOf(row)))
                    {
                        error = "the family " + FamilyOf(row).Name + " has no supply diffusers of its own (ducted and packaged units only)";
                        return null;
                    }

                    if (double.IsNaN(value) || double.IsInfinity(value) || value < 0
                        || (value > 0 && (value < AssemblyLibrary.MinReachMm || value > AssemblyLibrary.MaxReachMm)))
                    {
                        error = "the unit to supply diffuser distance must be " + AssemblyLibrary.MinReachMm.ToString("0", CultureInfo.InvariantCulture)
                            + " to " + AssemblyLibrary.MaxReachMm.ToString("0", CultureInfo.InvariantCulture) + " mm (0: the profile's)";
                        return null;
                    }

                    // plan P3: the assemblies are drawn again where the units stand (rigid duct first, then the flexible ducts, within the room)
                    next.ReachMm = value;
                    edit.Kind = LoadUnitsEditKind.Assembly;
                    break;
                }
                case "set_wall":
                case "set_gap_along":
                case "set_gap_across":
                case "set_gap_back":
                case "set_rows":
                {
                    double? parsed;
                    string warning;
                    if (!CheckSpacing(name, op.Value, out parsed, out warning, out error))
                        return null;
                    if (name == "set_wall") next.WallMm = parsed;
                    else if (name == "set_gap_along") next.GapAlongMm = parsed;
                    else if (name == "set_gap_across") next.GapAcrossMm = parsed;
                    else if (name == "set_gap_back") next.GapBackMm = parsed;   // B2: rear-to-rear pairs of rows (docs/UNIT_BACKGAP_PLAN.md)
                    else next.Rows = parsed.HasValue ? (int?)(int)Math.Round(parsed.Value) : null;
                    // a gap in (0, 300) is accepted; the placement warns (UnitGrid), so the edit only redraws the room's units
                    edit.Kind = LoadUnitsEditKind.Placement;
                    break;
                }
                case "set_facing":
                {
                    // plan F2: same / face / back; none or empty clears (the project's / the room type's value)
                    string text = (op.Facing ?? "").Trim();
                    string facing = UnitSpacing.NormalizeFacing(text);
                    if (text.Length > 0 && facing == null)
                    {
                        error = "the row facing must be same, face or back (empty: the project's / the room type's)";
                        return null;
                    }

                    next.RowFacing = facing;
                    edit.Kind = LoadUnitsEditKind.Placement;
                    break;
                }
                case "skip":
                    next.Skipped = !row.Skipped;
                    break;
                case "reset_units":
                    edit.Kind = LoadUnitsEditKind.ResetUnits;
                    break;
                case "move_unit":
                {
                    if (double.IsNaN(op.X) || double.IsNaN(op.Y) || double.IsInfinity(op.X) || double.IsInfinity(op.Y))
                    {
                        error = "move_unit needs the new insertion point x, y (finite numbers, mm)";
                        return null;
                    }

                    bool found = false;
                    foreach (LoadUnitsUnit unit in row.Units)
                        found |= unit.Number == op.Index;
                    if (!found)
                    {
                        error = "room " + row.Id + " has no unit " + op.Index.ToString(CultureInfo.InvariantCulture);
                        return null;
                    }

                    if (op.KeepDiffusers && !IsAssemblyFamily(FamilyOf(row)))
                    {
                        error = "keep_diffusers is for ducted and packaged units only (the family " + FamilyOf(row).Name + " has no diffusers of its own)";
                        return null;
                    }

                    edit.Kind = LoadUnitsEditKind.MoveUnit;
                    edit.KeepDiffusers = op.KeepDiffusers;
                    edit.Unit = op.Index;
                    edit.X = op.X;
                    edit.Y = op.Y;
                    break;
                }
                case "move_part":
                {
                    if (string.IsNullOrWhiteSpace(op.Part))
                    {
                        error = "move_part needs part: the id of the assembly part (p4)";
                        return null;
                    }

                    if (double.IsNaN(op.X) || double.IsNaN(op.Y) || double.IsInfinity(op.X) || double.IsInfinity(op.Y))
                    {
                        error = "move_part needs the new insertion point x, y (finite numbers, mm)";
                        return null;
                    }

                    int number = op.Index > 0 ? op.Index : 1;
                    bool known = false;
                    foreach (LoadUnitsUnit unit in row.Units)
                        known |= unit.Number == number;
                    if (!known)
                    {
                        error = "room " + row.Id + " has no unit " + number.ToString(CultureInfo.InvariantCulture);
                        return null;
                    }

                    if (!IsAssemblyFamily(FamilyOf(row)))
                    {
                        error = "the family " + FamilyOf(row).Name + " has no assembly parts (ducted and packaged units only)";
                        return null;
                    }

                    edit.Kind = LoadUnitsEditKind.MovePart;
                    edit.Unit = number;
                    edit.Part = op.Part.Trim();
                    edit.X = op.X;
                    edit.Y = op.Y;
                    break;
                }
                case "reconnect_flex":
                {
                    if (!IsAssemblyFamily(FamilyOf(row)))
                    {
                        error = "the family " + FamilyOf(row).Name + " has no flexible ducts (ducted and packaged units only)";
                        return null;
                    }

                    if (row.Units.Count == 0)
                    {
                        error = "room " + row.Id + " has no draft unit";
                        return null;
                    }

                    edit.Kind = LoadUnitsEditKind.Reconnect;
                    break;
                }
                default:
                    error = "unknown operation " + op.Op;
                    return null;
            }

            Compute(next);
            edit.Row = next;
            return edit;
        }

        /// <summary>The model with the safety factor of an edit applied, for the actions it causes (every row recomputed).</summary>
        public List<KeyValuePair<LoadUnitsRow, UnitAction>> SafetyActions(double safety)
        {
            List<KeyValuePair<LoadUnitsRow, UnitAction>> actions = new List<KeyValuePair<LoadUnitsRow, UnitAction>>();
            double before = Safety;
            Safety = safety;
            try
            {
                foreach (LoadUnitsRow row in Rows)
                {
                    LoadUnitsRow next = row.CloneValues();
                    Compute(next);
                    actions.Add(new KeyValuePair<LoadUnitsRow, UnitAction>(next, ActionFor(next)));
                }
            }
            finally
            {
                Safety = before;
            }

            return actions;
        }
    }
}
