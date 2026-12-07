using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Text.RegularExpressions;
using HvacAiCadAddin.Load;

namespace HvacAiCadAddin.Units
{
    // AutoCAD-free core of the unit assemblies (docs/UNIT_FAMILIES_PLAN.md, steps U2 and U4a). AssemblyExtractor reads, from the light
    // entities of the template's model space (UnitSampleReader.Read fills them at run time), per ducted unit model and
    // variant the boxes, diffusers, VCDs and flexible ducts drawn around the sample unit, in the local frame of the unit insert;
    // unit_profiles.json maps a room type to family, variant,
    // flexible duct length and unit offset. This core loads both, picks the assembly of a model / variant, transforms it to a placed
    // unit (position, rotation, mirror), sets the flexible duct length and checks the result against the room polygon. The writer
    // (step U3) clones the parts from the template by `Handle` (TemplateSource), so the dynamic properties come along.
    // Coordinates are mm; angles in radians in the placed parts, in degrees in the JSON.

    [DataContract]
    public sealed class AssemblyUnit
    {
        [DataMember(Name = "handle")] public string Handle;
        [DataMember(Name = "block")] public string Block;
        [DataMember(Name = "layer")] public string Layer;
        [DataMember(Name = "world")] public double[] World;
        [DataMember(Name = "rotation")] public double Rotation;
        [DataMember(Name = "scale")] public double[] Scale;

        /// <summary>minX, minY, maxX, maxY of the unit body in its local frame.</summary>
        [DataMember(Name = "footprint")] public double[] Footprint;
    }

    [DataContract]
    public sealed class AssemblyPart
    {
        [DataMember(Name = "id")] public string Id;
        [DataMember(Name = "handle")] public string Handle;

        /// <summary>box, vcd, diffuser, flex (a flexible duct symbol) or duct (a transition / outline polyline).</summary>
        [DataMember(Name = "kind")] public string Kind;

        /// <summary>supply, return, outside, ...: from the layer.</summary>
        [DataMember(Name = "role")] public string Role;
        [DataMember(Name = "layer")] public string Layer;
        [DataMember(Name = "footprint")] public double[] Footprint;

        // inserts
        [DataMember(Name = "block")] public string Block;
        [DataMember(Name = "true_name")] public string TrueName;
        [DataMember(Name = "offset")] public double[] Offset;
        [DataMember(Name = "rotation")] public double Rotation;
        [DataMember(Name = "scale")] public double[] Scale;

        // polylines
        [DataMember(Name = "vertices")] public List<double[]> Vertices;
        [DataMember(Name = "closed")] public bool Closed;
        [DataMember(Name = "bulges")] public double[] Bulges;
        [DataMember(Name = "chord_mm")] public double ChordMm;

        /// <summary>Flexible ducts: the ids of the part at the first and the last vertex.</summary>
        [DataMember(Name = "start")] public string Start;
        [DataMember(Name = "end")] public string End;

        /// <summary>
        /// Diffusers recognised by name only (plan docs/UNIT_SPACING_PLAN.md S0): the id of the rigid duct part (REC_ block or duct outline) that carries
        /// the diffuser, when it touches that duct and is not the end of a flexible duct; null otherwise. A carried diffuser is fixed to the far end of
        /// its duct: it moves with that end when the duct is lengthened or cut (<see cref="AssemblyFit.Downstream(AssemblySample, AssemblyPart, AssemblyPart, double)"/>).
        /// </summary>
        [DataMember(Name = "on", EmitDefaultValue = false)] public string On;

        /// <summary>
        /// REC_ duct blocks only: the drawn length of the visible duct outline (the dynamic parameter Distance3 along the block's X axis;
        /// 0 when it was not read). The footprint of such a part is that outline, not the block's extents with its invisible helpers.
        /// </summary>
        [DataMember(Name = "length_mm")] public double LengthMm;

        /// <summary>How much <see cref="AssemblyFit"/> shortened the length of a REC_ duct block (the writer sets Distance3 to <see cref="LengthMm"/> when above 0).</summary>
        public double CutMm;

        /// <summary>How much <see cref="AssemblyFit"/> lengthened a REC_ duct block toward reach_mm (plan P3; the writer sets Distance3 as for a cut).</summary>
        public double AddedMm;

        /// <summary>True when the fit changed the length of this REC_ duct block: the writer sets its Distance3 to <see cref="LengthMm"/>.</summary>
        public bool Resized { get { return CutMm > 0 || AddedMm > 0; } }

        public bool IsInsert { get { return Vertices == null; } }

        public AssemblyPart Copy()
        {
            AssemblyPart copy = (AssemblyPart)MemberwiseClone();
            copy.Footprint = (double[])Footprint.Clone();
            if (Offset != null)
                copy.Offset = (double[])Offset.Clone();
            if (Vertices != null)
                copy.Vertices = Vertices.Select(v => (double[])v.Clone()).ToList();
            return copy;
        }
    }

    [DataContract]
    public sealed class AssemblySample
    {
        [DataMember(Name = "family")] public string Family;
        [DataMember(Name = "model")] public string Model;
        [DataMember(Name = "kw")] public double Kw;
        [DataMember(Name = "btuh")] public int Btuh;
        [DataMember(Name = "variant")] public string Variant;
        [DataMember(Name = "unit")] public AssemblyUnit Unit;
        [DataMember(Name = "n_supply")] public int SupplyCount;
        [DataMember(Name = "n_return")] public int ReturnCount;
        [DataMember(Name = "has_vcd")] public bool HasVcd;
        [DataMember(Name = "has_outside_air")] public bool HasOutsideAir;
        [DataMember(Name = "parts")] public List<AssemblyPart> Parts;

        public AssemblyPart Part(string id)
        {
            return id == null ? null : Parts.FirstOrDefault(p => p.Id == id);
        }

        /// <summary>A copy whose parts can be shortened / moved without touching the library (the unit is shared).</summary>
        public AssemblySample Copy()
        {
            AssemblySample copy = (AssemblySample)MemberwiseClone();
            copy.Parts = Parts.Select(p => p.Copy()).ToList();
            return copy;
        }

        /// <summary>Width of the sample unit body (along its local X).</summary>
        public double UnitWidth { get { return Unit.Footprint[2] - Unit.Footprint[0]; } }
    }

    [DataContract]
    public sealed class AssemblyFile
    {
        [DataMember(Name = "version")] public int Version;
        [DataMember(Name = "source")] public string Source;
        [DataMember(Name = "assemblies")] public List<AssemblySample> Assemblies;
        [DataMember(Name = "warnings")] public List<string> Warnings;
    }

    /// <summary>One row of unit_profiles.json.</summary>
    [DataContract]
    public sealed class RoomAssemblyProfile
    {
        [DataMember(Name = "label_vi")] public string LabelVi;
        [DataMember(Name = "family")] public string Family;
        [DataMember(Name = "variant")] public string Variant;

        /// <summary>Distance between a flexible duct's two ends, mm (at most <see cref="AssemblyLibrary.MaxFlexMm"/>).</summary>
        [DataMember(Name = "flex_mm")] public double FlexMm;

        /// <summary>Distance of the unit from the wall behind it, mm.</summary>
        [DataMember(Name = "offset_mm")] public double OffsetMm;

        /// <summary>
        /// Plan P3 of docs/AI_EDIT_FLEX_PLAN.md: distance from the unit body's supply face to the centre of the farthest supply diffuser, mm,
        /// along the flow axis (<see cref="AssemblyFit.SupplyReach"/>); 0 or absent: as the sample places it (nothing changes).
        /// </summary>
        [DataMember(Name = "reach_mm")] public double ReachMm;

        /// <summary>Plan S4 of docs/UNIT_SPACING_PLAN.md: optional spacing of the room type (wall_mm, gap_along_mm, gap_across_mm, rows); absent = not set.</summary>
        [DataMember(Name = "wall_mm", EmitDefaultValue = false)] public double? WallMm;
        [DataMember(Name = "gap_along_mm", EmitDefaultValue = false)] public double? GapAlongMm;
        [DataMember(Name = "gap_across_mm", EmitDefaultValue = false)] public double? GapAcrossMm;
        [DataMember(Name = "rows", EmitDefaultValue = false)] public int? Rows;

        /// <summary>Plan F1 of docs/UNIT_FACING_PLAN.md: "same" | "face" | "back"; absent = not set.</summary>
        [DataMember(Name = "row_facing", EmitDefaultValue = false)] public string RowFacing;

        /// <summary>Plan B1 of docs/UNIT_BACKGAP_PLAN.md: clear distance between two rows whose backs face each other; absent = not set.</summary>
        [DataMember(Name = "gap_back_mm", EmitDefaultValue = false)] public double? GapBackMm;

        public RoomSpacing Spacing()
        {
            return new RoomSpacing { WallMm = WallMm, GapAlongMm = GapAlongMm, GapAcrossMm = GapAcrossMm, Rows = Rows, RowFacing = RowFacing, GapBackMm = GapBackMm };
        }
    }

    /// <summary>
    /// The four spacing values of one level (a review row, a room type's profile or its "layout" block); null = not set at that level
    /// (docs/UNIT_SPACING_PLAN.md S4).
    /// </summary>
    [DataContract]
    public sealed class RoomSpacing
    {
        [DataMember(Name = "wall_mm", EmitDefaultValue = false)] public double? WallMm;
        [DataMember(Name = "gap_along_mm", EmitDefaultValue = false)] public double? GapAlongMm;
        [DataMember(Name = "gap_across_mm", EmitDefaultValue = false)] public double? GapAcrossMm;
        [DataMember(Name = "rows", EmitDefaultValue = false)] public int? Rows;

        /// <summary>Plan F1 of docs/UNIT_FACING_PLAN.md: "same" | "face" | "back"; null (or unknown text) = not set at this level.</summary>
        [DataMember(Name = "row_facing", EmitDefaultValue = false)] public string RowFacing;

        /// <summary>Plan B1 of docs/UNIT_BACKGAP_PLAN.md: the gap between two rows whose backs face each other (mm); null = not set at this level.</summary>
        [DataMember(Name = "gap_back_mm", EmitDefaultValue = false)] public double? GapBackMm;
    }

    /// <summary>The spacing a room is placed with after <see cref="UnitSpacing.Resolve"/> (WallMm -1 = the ducted unit's offset_mm behaviour).</summary>
    public sealed class SpacingValues
    {
        public double WallMm;
        public double GapAlongMm;
        public double GapAcrossMm;
        public int Rows;

        /// <summary>F1: <see cref="UnitSpacing.FacingSame"/> (default), <see cref="UnitSpacing.FacingFace"/> or <see cref="UnitSpacing.FacingBack"/>.</summary>
        public string RowFacing = UnitSpacing.FacingSame;

        /// <summary>B1 (docs/UNIT_BACKGAP_PLAN.md 3.1): the clear distance at every rear-to-rear pair of rows; 0 = not set (GapAcrossMm, else 3000).</summary>
        public double GapBackMm;
    }

    public static class UnitSpacing
    {
        /// <summary>S5: the review cell of a spacing value: the row's own value, else the effective one (0 of a gap / rows: "auto"; a negative wall: empty).</summary>
        public static string CellText(double? own, double effective, bool autoWhenZero)
        {
            double v = own.HasValue ? own.Value : effective;
            if (v < 0)
                return "";
            if (v == 0 && autoWhenZero && !own.HasValue)
                return "auto";
            return v.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
        }
        /// <summary>
        /// Wall distance of ducted units when no level sets one: -1 = keep today's behaviour (the profile's / room's offset_mm decides).
        /// User decision 05/12: keep it (no default wall distance for ducted units; "giu nguyen nhu ban dau").
        /// </summary>
        public const double DuctedDefaultWallMm = -1;

        /// <summary>Row facing (docs/UNIT_FACING_PLAN.md 3.1): all rows as today / rows alternate heads toward each other / rows alternate backs toward each other.</summary>
        public const string FacingSame = "same", FacingFace = "face", FacingBack = "back";

        /// <summary>F1: the clear distance between rows of <see cref="FacingFace"/> / <see cref="FacingBack"/> when gap_across_mm is not set (plan 3.2).</summary>
        public const double FacingGapMm = 3000;

        /// <summary>F1: "same" / "face" / "back" (any case, trimmed); null for null, empty or unknown text.</summary>
        public static string NormalizeFacing(string text)
        {
            string t = (text ?? "").Trim().ToLowerInvariant();
            return t == FacingSame || t == FacingFace || t == FacingBack ? t : null;
        }

        /// <summary>F1: the note of a family that row_facing does not apply to (wall, ceiling-suspended, floor-standing units).</summary>
        public const string FacingIgnoredNote = "row_facing chi ap dung cho may giau tran va cassette: bo qua.";

        /// <summary>B1: the note when gap_back_mm is set but no two rows have their backs to each other (same, one row, face with two rows).</summary>
        public const string GapBackIgnoredNote = "gap_back_mm bo qua: khong co hai hang quay lung vao nhau.";

        /// <summary>
        /// B1 (docs/UNIT_BACKGAP_PLAN.md 3.1): true when the pair of rows <paramref name="pair"/> and <paramref name="pair"/> + 1 (0-based) has
        /// the backs toward each other: back = pairs 0-1, 2-3, ...; face = pairs 1-2, 3-4, ...; same: never.
        /// </summary>
        public static bool IsRearPair(string facing, int pair)
        {
            string t = NormalizeFacing(facing);
            if (t == FacingBack) return pair % 2 == 0;
            if (t == FacingFace) return pair % 2 == 1;
            return false;
        }

        /// <summary>B1: true when <paramref name="rows"/> rows of <paramref name="facing"/> have at least one rear-to-rear pair.</summary>
        public static bool HasRearPair(string facing, int rows)
        {
            for (int p = 0; p + 1 < rows; p++)
                if (IsRearPair(facing, p))
                    return true;
            return false;
        }

        /// <summary>F1: true for "face" and "back" (rows alternate).</summary>
        public static bool Alternates(string facing)
        {
            string t = NormalizeFacing(facing);
            return t == FacingFace || t == FacingBack;
        }

        /// <summary>
        /// Precedence per value: review row / room item > project settings (only when the user set it: wall >= 0, a legacy clearance only for non-ducted units, gaps and rows above 0)
        /// > room type (profile of a ducted family, "layout" block of the others) > default (non-ducted: UnitGrid.DefaultWallMm; ducted:
        /// <see cref="DuctedDefaultWallMm"/>; gaps 0; rows 0 = auto; row_facing "same", project settings only when not "same"; gap_back_mm 0 = not set).
        /// </summary>
        public static SpacingValues Resolve(RoomSpacing row, UnitSettings settings, RoomSpacing type, bool ducted, bool wallMounted)
        {
            row = row ?? new RoomSpacing();
            type = type ?? new RoomSpacing();
            settings = settings ?? new UnitSettings();
            SpacingValues v = new SpacingValues();
            if (row.WallMm.HasValue) v.WallMm = row.WallMm.Value;
            else if (settings.WallMm >= 0 && !(ducted && settings.WallIsLegacyClearance)) v.WallMm = settings.WallMm;
            else if (type.WallMm.HasValue) v.WallMm = type.WallMm.Value;
            else v.WallMm = ducted ? DuctedDefaultWallMm : UnitGrid.DefaultWallMm(wallMounted);
            if (row.GapAlongMm.HasValue) v.GapAlongMm = row.GapAlongMm.Value;
            else if (settings.GapAlongMm > 0) v.GapAlongMm = settings.GapAlongMm;
            else v.GapAlongMm = type.GapAlongMm ?? 0;
            if (row.GapAcrossMm.HasValue) v.GapAcrossMm = row.GapAcrossMm.Value;
            else if (settings.GapAcrossMm > 0) v.GapAcrossMm = settings.GapAcrossMm;
            else v.GapAcrossMm = type.GapAcrossMm ?? 0;
            if (row.Rows.HasValue) v.Rows = row.Rows.Value;
            else if (settings.Rows > 0) v.Rows = settings.Rows;
            else v.Rows = type.Rows ?? 0;
            // F1: row_facing, same precedence; project settings count only when not "same" (the default, as a gap of 0); unknown text is ignored
            string facing = NormalizeFacing(row.RowFacing);
            if (facing == null && NormalizeFacing(settings.RowFacing) != null && NormalizeFacing(settings.RowFacing) != FacingSame)
                facing = NormalizeFacing(settings.RowFacing);
            if (facing == null)
                facing = NormalizeFacing(type.RowFacing);
            v.RowFacing = facing ?? FacingSame;
            // B1: gap_back_mm, same precedence as the gaps (project value only when above 0); 0 = not set (the consumer falls back to the gap across)
            if (row.GapBackMm.HasValue) v.GapBackMm = row.GapBackMm.Value;
            else if (settings.GapBackMm > 0) v.GapBackMm = settings.GapBackMm;
            else v.GapBackMm = type.GapBackMm ?? 0;
            return v;
        }
    }

    [DataContract]
    public sealed class ProfileFile
    {
        [DataMember(Name = "version")] public int Version;
        [DataMember(Name = "max_flex_mm")] public double MaxFlexMm;
        [DataMember(Name = "profiles")] public Dictionary<string, RoomAssemblyProfile> Profiles;

        /// <summary>Optional (plan S4, ASSUMPTION of section 4): spacing per room type for the non-ducted families; same keys as a profile.</summary>
        [DataMember(Name = "layout", EmitDefaultValue = false)] public Dictionary<string, RoomSpacing> Layout;

        /// <summary>
        /// The room type's spacing: a ducted family reads its profile, the other families the "layout" block (an unknown type takes "other");
        /// never null (all values null when the file sets none).
        /// </summary>
        public RoomSpacing SpacingFor(string roomType, bool ducted)
        {
            RoomAssemblyProfile profile;
            RoomSpacing layout;
            if (ducted)
            {
                if (Profiles != null && roomType != null && Profiles.TryGetValue(roomType, out profile) && profile != null)
                    return profile.Spacing();
                if (Profiles != null && Profiles.TryGetValue("other", out profile) && profile != null)
                    return profile.Spacing();
                return new RoomSpacing();
            }

            if (Layout != null)
            {
                if (roomType != null && Layout.TryGetValue(roomType, out layout) && layout != null)
                    return layout;
                if (Layout.TryGetValue("other", out layout) && layout != null)
                    return layout;
            }

            return new RoomSpacing();
        }
    }

    public sealed class AssemblyPick
    {
        public AssemblySample Sample;

        /// <summary>Warnings in Vietnamese (a variant or model that was not found and was replaced).</summary>
        public List<string> Warnings = new List<string>();
    }

    public sealed class AssemblyLibrary
    {
        public const string ProfilesName = "unit_profiles.json";

        /// <summary>The longest flexible duct a drawing may hold (plan section 1, answer 4).</summary>
        public const double MaxFlexMm = 3000;

        public const double MinFlexMm = 300;

        /// <summary>The limits of reach_mm (plan P3: unit to the supply diffusers; the IDU samples reach about 20 m); 0 means the sample's.</summary>
        public const double MinReachMm = 300;
        public const double MaxReachMm = 30000;

        public AssemblyFile Assemblies;
        public ProfileFile Profiles;

        /// <summary>The library from sample assemblies (read from the template by <see cref="AssemblyExtractor"/>) and the profiles file.</summary>
        public static AssemblyLibrary Create(AssemblyFile assemblies, string profilesJson)
        {
            AssemblyLibrary library = new AssemblyLibrary();
            library.Assemblies = assemblies;
            if (assemblies == null || assemblies.Assemblies == null || assemblies.Assemblies.Count == 0)
                throw new FormatException("The template holds no sample unit assemblies.");
            library.Profiles = LoadCore.Read<ProfileFile>(profilesJson, ProfilesName);
            if (library.Profiles.Profiles == null || !library.Profiles.Profiles.ContainsKey(RoomProfilesOther))
                throw new FormatException(ProfilesName + " needs a profile named \"" + RoomProfilesOther + "\".");
            return library;
        }

        /// <summary>The library from the light entities of the template's model space (step U4a: no unit_assemblies.json).</summary>
        public static AssemblyLibrary FromEntities(IEnumerable<SampleEntity> entities, string profilesJson, string source)
        {
            AssemblyFile file = AssemblyExtractor.Extract(entities);
            file.Source = source;
            return Create(file, profilesJson);
        }

        private const string RoomProfilesOther = "other";

        /// <summary>The text of unit_profiles.json from <paramref name="startDir"/> or one of its parents (the add-in folder, the repository); null when it is not there.</summary>
        public static string FindProfiles(string startDir)
        {
            string path = LoadCore.FindFile(startDir, ProfilesName);
            return path == null ? null : File.ReadAllText(path);
        }

        /// <summary>The profile of a room type (<see cref="RoomProfiles"/>); an unknown type takes "other".</summary>
        public RoomAssemblyProfile ProfileFor(string roomType)
        {
            RoomAssemblyProfile profile;
            if (roomType != null && Profiles.Profiles.TryGetValue(roomType, out profile) && profile != null)
                return profile;
            return Profiles.Profiles[RoomProfilesOther];
        }

        /// <summary>The room type's spacing (S4), see <see cref="ProfileFile.SpacingFor"/>.</summary>
        public RoomSpacing SpacingFor(string roomType, bool ducted)
        {
            return Profiles.SpacingFor(roomType, ducted);
        }

        public double MaxFlex
        {
            get { return Profiles.MaxFlexMm > 0 ? Math.Min(Profiles.MaxFlexMm, MaxFlexMm) : MaxFlexMm; }
        }

        /// <summary>
        /// The sample a drawn assembly was placed with (move_unit keep_diffusers, plan P3: the drawing keeps the part ids and kinds, not the variant):
        /// among the samples whose parts include every drawn id with the same kind (ids `x..` added by HVACFLEXDUCT are ignored), the one of the
        /// unit's own model first, then the one with the fewest parts beyond the drawn ones. Null when none matches.
        /// </summary>
        public AssemblySample SampleOfDrawn(string unitBlock, IDictionary<string, string> kindsById)
        {
            if (kindsById == null)
                return null;
            List<KeyValuePair<string, string>> own = kindsById.Where(p => !p.Key.StartsWith("x", StringComparison.OrdinalIgnoreCase)).ToList();
            if (own.Count == 0)
                return null;
            return Assemblies.Assemblies
                .Where(s => own.All(p => { AssemblyPart part = s.Part(p.Key); return part != null && string.Equals(part.Kind, p.Value, StringComparison.Ordinal); }))
                .OrderBy(s => string.Equals(s.Model, unitBlock, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .ThenBy(s => s.Parts.Count - own.Count)
                .FirstOrDefault();
        }

        /// <summary>
        /// The variants the library holds for a family and model (S4a, the Var. drop-down and the set_variant check), in number then
        /// letter order. IU-DUCT adds the FCU-DUCT samples <see cref="Pick"/> borrows; a model without its own sample takes the
        /// family's pool, so every listed variant is one Pick can serve. Empty when the library has no sample for the family.
        /// </summary>
        public List<string> VariantsFor(UnitFamily family, UnitModel model)
        {
            if (family == null)
                return new List<string>();
            IEnumerable<AssemblySample> pool = Assemblies.Assemblies.Where(s => string.Equals(s.Family, family.Name, StringComparison.OrdinalIgnoreCase));
            List<AssemblySample> own = model == null ? new List<AssemblySample>() : pool.Where(s => s.Model == model.BlockName).ToList();
            if (family.Name == "IU-DUCT")   // its own boxes sample plus the FCU-DUCT ones Pick borrows (assumption C)
                own = own.Concat(Assemblies.Assemblies.Where(s => s.Family == "FCU-DUCT")).ToList();
            if (own.Count == 0)
                own = pool.ToList();
            return own.Select(s => s.Variant).Where(v => !string.IsNullOrEmpty(v)).Distinct()
                .OrderBy(v => VariantNumber(v)).ThenBy(v => v, StringComparer.Ordinal).ToList();
        }

        /// <summary>Leading number of a variant id (`2b` gives 2); -1 when it has none.</summary>
        public static int VariantNumber(string variant)
        {
            int n = 0, i = 0;
            if (string.IsNullOrEmpty(variant))
                return -1;
            while (i < variant.Length && char.IsDigit(variant[i]))
                n = n * 10 + (variant[i++] - '0');
            return i == 0 ? -1 : n;
        }

        private static double VariantDistance(string wanted, string found)
        {
            int a = VariantNumber(wanted), b = VariantNumber(found);
            double d = Math.Abs(a - b) * 2.0;
            // the plain variant of that number before its lettered twins (outside-air samples)
            if (found != null && found.Length > 0 && !char.IsDigit(found[found.Length - 1]))
                d += 1;
            return d;
        }

        /// <summary>
        /// The assembly of a model and variant. Order: the exact model and variant; the same model with the nearest variant (not for
        /// IU-DUCT, whose samples hold boxes only); the sample of the nearest body width (then nearest kW) of the same family, for
        /// IU-DUCT of the FCU-DUCT family (assumption C: the bodies are the same size), with the nearest variant. Every replacement
        /// adds a warning. Returns a pick without a sample (and a warning) when the family has no sample at all.
        /// </summary>
        public AssemblyPick Pick(UnitFamily family, UnitModel model, string variant)
        {
            AssemblyPick pick = new AssemblyPick();
            if (family == null || model == null)
            {
                pick.Warnings.Add("Không chọn được cụm ống gió: thiếu dòng máy.");
                return pick;
            }

            List<AssemblySample> own = Assemblies.Assemblies.Where(s => string.Equals(s.Family, family.Name, StringComparison.OrdinalIgnoreCase)).ToList();
            string wanted = string.IsNullOrEmpty(variant) ? "1" : variant;
            AssemblySample exact = own.FirstOrDefault(s => s.Model == model.BlockName && s.Variant == wanted);
            if (exact != null)
            {
                pick.Sample = exact;
                return pick;
            }

            bool boxesOnly = family.Name == "IU-DUCT";
            if (!boxesOnly)
            {
                AssemblySample same = own.Where(s => s.Model == model.BlockName).OrderBy(s => VariantDistance(wanted, s.Variant)).FirstOrDefault();
                if (same != null)
                {
                    pick.Sample = same;
                    pick.Warnings.Add("Không có cụm \"" + wanted + "\" cho " + model.BlockName + ": dùng cụm \"" + same.Variant + "\".");
                    return pick;
                }
            }

            List<AssemblySample> pool = boxesOnly
                ? Assemblies.Assemblies.Where(s => s.Family == "FCU-DUCT").ToList()
                : own;
            double width = family.WidthOf(model);
            AssemblySample near = pool
                .OrderBy(s => VariantDistance(wanted, s.Variant))
                .ThenBy(s => Math.Round(Math.Abs(s.UnitWidth - width)))
                .ThenBy(s => Math.Abs(s.Kw - model.Kw))
                .FirstOrDefault();
            if (near == null)
            {
                pick.Warnings.Add("Không có cụm ống gió mẫu cho " + family.Name + ".");
                return pick;
            }

            pick.Sample = near;
            pick.Warnings.Add("Không có cụm mẫu \"" + wanted + "\" cho " + model.BlockName + ": dùng cụm \"" + near.Variant + "\" của " + near.Model
                              + " (thân máy rộng " + near.UnitWidth.ToString("0", CultureInfo.InvariantCulture) + " mm, cần "
                              + width.ToString("0", CultureInfo.InvariantCulture) + " mm).");
            return pick;
        }
    }

    /// <summary>One part of a placed assembly, in world coordinates.</summary>
    public sealed class PlacedPart
    {
        public AssemblyPart Source;

        /// <summary>World insertion point of an insert part.</summary>
        public double X;
        public double Y;

        /// <summary>Rotation in radians and scale of an insert part (a mirrored unit gives a negative X scale).</summary>
        public double Rotation;
        public double ScaleX = 1;
        public double ScaleY = 1;

        /// <summary>World vertices of a polyline part.</summary>
        public double[][] Vertices;

        /// <summary>
        /// A flexible duct drawn again by <see cref="FlexDuctCore"/> (step P2): the bulge of each vertex, in the world (negated for a mirrored
        /// unit); the writer replaces the vertices and bulges of the template copy. Null: the sample's vertices, moved, bulges kept.
        /// </summary>
        public double[] Bulges;

        /// <summary>The footprint as a rectangle, four corners in world coordinates.</summary>
        public double[][] Corners;
    }

    public sealed class PlacedAssembly
    {
        public AssemblySample Sample;
        public List<PlacedPart> Parts = new List<PlacedPart>();

        /// <summary>The unit body as four world corners.</summary>
        public double[][] UnitCorners;

        public List<string> Warnings = new List<string>();

        /// <summary>
        /// Pairs of parts ("p1|p2", "p3|unit") whose footprints already overlap in the drawn sample (a VCD over the end of a box, an
        /// air box into the body of a packaged unit): the template draws them that way, so only a NEW overlap is reported.
        /// </summary>
        public HashSet<string> DrawnOverlaps = new HashSet<string>();
    }

    public static class AssemblyPlacer
    {
        /// <summary>
        /// The sample transformed to a unit inserted at (x, y) with <paramref name="rotation"/> (radians, the block rotation) and
        /// <paramref name="mirror"/> (X scale -1). The flexible ducts are set to <paramref name="flexMm"/> (the distance between
        /// their ends; 0 keeps the drawn sample): the diffuser at the end moves along the chord by the change and the duct is drawn again
        /// by <see cref="FlexDuctCore"/> between its first rung (at the box / VCD) and its moved last rung, with the sample's end directions
        /// (step P2; a polyline that is not the zigzag symbol is still stretched along its chord).
        /// A length above the maximum (or below the minimum) is clamped with a warning.
        /// </summary>
        public static PlacedAssembly Place(AssemblySample sample, double x, double y, double rotation, bool mirror, double flexMm, double maxFlexMm = AssemblyLibrary.MaxFlexMm,
            Dictionary<string, double> flexByRole = null)
        {
            PlacedAssembly placed = new PlacedAssembly { Sample = sample };
            double sx = mirror ? -1 : 1;
            double cos = Math.Cos(rotation), sin = Math.Sin(rotation);
            Func<double, double, double[]> world = (lx, ly) =>
            {
                double ax = sx * lx;
                return new[] { x + ax * cos - ly * sin, y + ax * sin + ly * cos };
            };

            // local copies first: the flexible ducts move the diffusers and stretch in the local frame
            Dictionary<string, double[]> offsets = new Dictionary<string, double[]>();
            Dictionary<string, double[][]> footprints = new Dictionary<string, double[][]>();
            Dictionary<string, List<double[]>> vertices = new Dictionary<string, List<double[]>>();
            Dictionary<string, double[]> bulges = new Dictionary<string, double[]>();
            foreach (AssemblyPart part in sample.Parts)
            {
                footprints[part.Id] = Rectangle(part.Footprint);
                if (part.IsInsert)
                    offsets[part.Id] = new[] { part.Offset[0], part.Offset[1] };
                else
                    vertices[part.Id] = part.Vertices.Select(v => new[] { v[0], v[1] }).ToList();
            }

            List<AssemblyPart> solid = sample.Parts.Where(p => p.Kind != "flex" && p.Kind != "duct").ToList();
            double[][] drawnUnit = Rectangle(sample.Unit.Footprint);
            for (int i = 0; i < solid.Count; i++)
            {
                if (AssemblyChecks.Overlap(drawnUnit, footprints[solid[i].Id]))
                    placed.DrawnOverlaps.Add(AssemblyChecks.PairKey("unit", solid[i].Id));
                for (int j = i + 1; j < solid.Count; j++)
                {
                    if (AssemblyChecks.Overlap(footprints[solid[i].Id], footprints[solid[j].Id]))
                        placed.DrawnOverlaps.Add(AssemblyChecks.PairKey(solid[i].Id, solid[j].Id));
                }
            }

            if (flexMm > 0 || (flexByRole != null && flexByRole.Count > 0))
                StretchFlex(sample, flexMm, maxFlexMm, flexByRole, offsets, footprints, vertices, bulges, placed.Warnings);

            foreach (AssemblyPart part in sample.Parts)
            {
                PlacedPart item = new PlacedPart { Source = part };
                item.Corners = footprints[part.Id].Select(c => world(c[0], c[1])).ToArray();
                if (part.IsInsert)
                {
                    double[] o = world(offsets[part.Id][0], offsets[part.Id][1]);
                    item.X = o[0];
                    item.Y = o[1];
                    double rel = part.Rotation * Math.PI / 180.0;
                    item.Rotation = rotation + sx * rel;
                    item.ScaleX = sx * (part.Scale != null ? part.Scale[0] : 1);
                    item.ScaleY = part.Scale != null ? part.Scale[1] : 1;
                }
                else
                {
                    item.Vertices = vertices[part.Id].Select(v => world(v[0], v[1])).ToArray();
                    double[] drawn;
                    if (bulges.TryGetValue(part.Id, out drawn))
                        item.Bulges = drawn.Select(b => sx * b).ToArray();
                }

                placed.Parts.Add(item);
            }

            placed.UnitCorners = Rectangle(sample.Unit.Footprint).Select(c => world(c[0], c[1])).ToArray();
            return placed;
        }

        private static double[][] Rectangle(double[] box)
        {
            return new[]
            {
                new[] { box[0], box[1] }, new[] { box[2], box[1] }, new[] { box[2], box[3] }, new[] { box[0], box[3] }
            };
        }

        private static void StretchFlex(AssemblySample sample, double flexMm, double maxFlexMm, Dictionary<string, double> flexByRole,
            Dictionary<string, double[]> offsets, Dictionary<string, double[][]> footprints, Dictionary<string, List<double[]>> vertices,
            Dictionary<string, double[]> bulges, List<string> warnings)
        {
            HashSet<double> warned = new HashSet<double>();
            HashSet<string> moved = new HashSet<string>();
            Dictionary<string, Dictionary<string, double>> rowsOf = null;
            foreach (AssemblyPart flex in sample.Parts.Where(p => p.Kind == "flex" && p.Vertices.Count >= 2))
            {
                AssemblyPart end = sample.Part(flex.End);
                if (end == null || end.Kind != "diffuser")
                    continue;
                // the length of this side (AssemblyFit shortens one side only); 0 keeps the drawn length
                double want;
                if (flexByRole == null || !flexByRole.TryGetValue(flex.Role ?? "", out want))
                    want = flexMm;
                if (want <= 0)
                    continue;
                double target = ClampTarget(want, maxFlexMm);
                if (want > maxFlexMm)
                {
                    if (warned.Add(want))
                        warnings.Add("Ống mềm " + Mm(want) + " mm vượt giới hạn " + Mm(maxFlexMm) + " mm: dùng " + Mm(maxFlexMm) + " mm.");
                }
                else if (want < AssemblyLibrary.MinFlexMm)
                {
                    if (warned.Add(want))
                        warnings.Add("Ống mềm " + Mm(want) + " mm quá ngắn: dùng " + Mm(AssemblyLibrary.MinFlexMm) + " mm.");
                }

                List<double[]> v = vertices[flex.Id];
                double[] first = v[0], last = v[v.Count - 1];
                double cx = last[0] - first[0], cy = last[1] - first[1];
                double length = Math.Sqrt(cx * cx + cy * cy);
                if (length < 1e-6)
                    continue;
                double ux = cx / length, uy = cy / length;
                double delta = target - length;
                double mx = delta * ux, my = delta * uy;
                if (flex.Role == "supply" || flex.Role == "return")
                {
                    // One row per role (user requirement 05/12): every diffuser of the role stands at the same local Y, so the flexes of a
                    // splayed sample differ in length. The diffuser moves along the flow axis only (never sideways).
                    if (rowsOf == null)
                        rowsOf = new Dictionary<string, Dictionary<string, double>>();
                    Dictionary<string, double> byDiffuser;
                    if (!rowsOf.TryGetValue(flex.Role, out byDiffuser))
                    {
                        bool pushed;
                        byDiffuser = RoleRows(sample, flex.Role, target, out pushed);
                        rowsOf[flex.Role] = byDiffuser;
                        if (pushed)
                            warnings.Add("Ống mềm phía " + (flex.Role == "supply" ? "cấp" : "hồi") + " dài hơn " + Mm(target)
                                + " mm để các cửa gió " + (flex.Role == "supply" ? "cấp" : "hồi") + " cách đều máy.");
                    }

                    double row = byDiffuser[end.Id];
                    mx = 0;
                    my = row - end.Offset[1];
                }

                FlexEnds ends = FlexDuctCore.EndsOf(v);
                if (ends != null)
                {
                    // the zigzag symbol drawn again from its first rung to its last rung moved with the diffuser: the chord is the target
                    ends.End = new[] { ends.End[0] + mx, ends.End[1] + my };
                    FlexDuct drawn = FlexDuctCore.Build(ends);
                    v.Clear();
                    v.AddRange(drawn.Vertices.Select(p => new[] { p[0], p[1] }));
                    bulges[flex.Id] = drawn.Vertices.Select(p => p[2]).ToArray();
                }
                else
                {
                    foreach (double[] p in v)
                    {
                        double t = ((p[0] - first[0]) * ux + (p[1] - first[1]) * uy) / length;
                        p[0] += t * mx;
                        p[1] += t * my;
                    }
                }

                // grow the footprint of the flexible duct over its stretch
                double minX = v.Min(p => p[0]), maxX = v.Max(p => p[0]), minY = v.Min(p => p[1]), maxY = v.Max(p => p[1]);
                double[] old = flex.Footprint;
                footprints[flex.Id] = Rectangle(new[] { Math.Min(old[0], minX), Math.Min(old[1], minY), Math.Max(old[2], maxX), Math.Max(old[3], maxY) });

                if (moved.Add(end.Id))
                {
                    offsets[end.Id][0] += mx;
                    offsets[end.Id][1] += my;
                    foreach (double[] c in footprints[end.Id])
                    {
                        c[0] += mx;
                        c[1] += my;
                    }
                }
            }
        }

        private static double ClampTarget(double want, double maxFlexMm)
        {
            return Math.Min(maxFlexMm, Math.Max(AssemblyLibrary.MinFlexMm, want));
        }

        /// <summary>Diffusers of a side whose offsets along the flow axis are within this many mm form one row (a sample with diffusers spread along a long duct keeps its rows).</summary>
        internal const double RowGapMm = 1000;

        /// <summary>
        /// The common local Y of the diffuser offsets, per diffuser id, of each row of a side (supply: local +Y, return: -Y) when its flexible
        /// ducts are stretched to <paramref name="target"/>: the candidate nearest the unit (the most splayed flex gets exactly the target, the
        /// others are shorter), moved outward when the shortest flex of the row would be under the minimum length (<paramref name="pushed"/>).
        /// </summary>
        internal static Dictionary<string, double> RoleRows(AssemblySample sample, string role, double target, out bool pushed)
        {
            pushed = false;
            double ay = role == "supply" ? 1 : -1;
            List<KeyValuePair<AssemblyPart, AssemblyPart>> pairs = new List<KeyValuePair<AssemblyPart, AssemblyPart>>();
            foreach (AssemblyPart flex in sample.Parts.Where(p => p.Kind == "flex" && p.Role == role && p.Vertices != null && p.Vertices.Count >= 2))
            {
                AssemblyPart end = sample.Part(flex.End);
                if (end != null && end.Kind == "diffuser" && end.IsInsert)
                    pairs.Add(new KeyValuePair<AssemblyPart, AssemblyPart>(flex, end));
            }

            Dictionary<string, double> result = new Dictionary<string, double>();
            List<List<KeyValuePair<AssemblyPart, AssemblyPart>>> clusters = new List<List<KeyValuePair<AssemblyPart, AssemblyPart>>>();
            foreach (KeyValuePair<AssemblyPart, AssemblyPart> pair in pairs.OrderBy(q => ay * q.Value.Offset[1]))
            {
                List<KeyValuePair<AssemblyPart, AssemblyPart>> last = clusters.Count == 0 ? null : clusters[clusters.Count - 1];
                if (last != null && ay * pair.Value.Offset[1] - ay * last[last.Count - 1].Value.Offset[1] <= RowGapMm)
                    last.Add(pair);
                else
                    clusters.Add(new List<KeyValuePair<AssemblyPart, AssemblyPart>> { pair });
            }

            foreach (List<KeyValuePair<AssemblyPart, AssemblyPart>> cluster in clusters)
            {
                double best = double.PositiveInfinity, floor = double.NegativeInfinity;
                foreach (KeyValuePair<AssemblyPart, AssemblyPart> pair in cluster)
                {
                    double[] a = pair.Key.Vertices[0], b = pair.Key.Vertices[pair.Key.Vertices.Count - 1];
                    double lateral = b[0] - a[0], axial = ay * (b[1] - a[1]);
                    double off = ay * pair.Value.Offset[1];
                    best = Math.Min(best, off + Math.Sqrt(Math.Max(0, target * target - lateral * lateral)) - axial);
                    if (Math.Abs(lateral) < AssemblyLibrary.MinFlexMm)
                        floor = Math.Max(floor, off + Math.Sqrt(AssemblyLibrary.MinFlexMm * AssemblyLibrary.MinFlexMm - lateral * lateral) - axial);
                }

                double at = best;
                if (floor > best + 0.5)
                {
                    at = floor;
                    pushed = true;
                }

                foreach (KeyValuePair<AssemblyPart, AssemblyPart> pair in cluster)
                    result[pair.Value.Id] = ay * at;
            }

            return result;
        }

        /// <summary>The row farthest from the unit (the one that decides the fit in a room); NaN: none.</summary>
        internal static double OuterRow(Dictionary<string, double> rows, string role)
        {
            if (rows.Count == 0)
                return double.NaN;
            double ay = role == "supply" ? 1 : -1;
            return ay * rows.Values.Max(r => ay * r);
        }

        private static string Mm(double value)
        {
            return value.ToString("0", CultureInfo.InvariantCulture);
        }
    }

    public static class AssemblyChecks
    {
        /// <summary>Overlap tolerance (mm): parts that only touch, or are drawn a few mm into each other, are fine.</summary>
        public const double Tolerance = 5;

        /// <summary>
        /// Checks a placed assembly: flexible ducts longer than the maximum, diffusers outside the room, parts crossing the room
        /// boundary, parts newly overlapping another part or the unit (an overlap the template drawing already has is not reported). Warnings in Vietnamese; an empty list means everything is fine.
        /// </summary>
        public static List<string> Run(PlacedAssembly placed, double[][] room, double maxFlexMm = AssemblyLibrary.MaxFlexMm)
        {
            List<string> warnings = new List<string>();
            List<PlacedPart> solid = placed.Parts.Where(p => p.Source.Kind != "flex" && p.Source.Kind != "duct").ToList();

            foreach (PlacedPart part in placed.Parts.Where(p => p.Source.Kind == "flex"))
            {
                double[] a = part.Vertices[0], b = part.Vertices[part.Vertices.Length - 1];
                double length = Math.Sqrt((a[0] - b[0]) * (a[0] - b[0]) + (a[1] - b[1]) * (a[1] - b[1]));
                if (length > maxFlexMm + 1)
                    warnings.Add("Ống mềm " + part.Source.Id + " dài " + Mm(length) + " mm, vượt " + Mm(maxFlexMm) + " mm.");
            }

            if (room != null && room.Length >= 3)
            {
                foreach (PlacedPart part in solid)
                {
                    if (part.Source.Kind == "diffuser")
                    {
                        if (!AllInside(room, part.Corners))
                            warnings.Add("Cửa gió " + part.Source.Id + " (" + Name(part) + ") nằm ngoài phòng.");
                    }
                    else if (CrossesBoundary(room, part.Corners))
                    {
                        warnings.Add("Chi tiết " + part.Source.Id + " (" + Name(part) + ") cắt biên phòng.");
                    }
                }
            }

            for (int i = 0; i < solid.Count; i++)
            {
                if (Overlap(placed.UnitCorners, solid[i].Corners) && !placed.DrawnOverlaps.Contains(PairKey("unit", solid[i].Source.Id)))
                    warnings.Add("Chi tiết " + solid[i].Source.Id + " (" + Name(solid[i]) + ") đè lên thân máy.");
                for (int j = i + 1; j < solid.Count; j++)
                {
                    if (Overlap(solid[i].Corners, solid[j].Corners) && !placed.DrawnOverlaps.Contains(PairKey(solid[i].Source.Id, solid[j].Source.Id)))
                        warnings.Add("Chi tiết " + solid[i].Source.Id + " (" + Name(solid[i]) + ") đè lên " + solid[j].Source.Id + " (" + Name(solid[j]) + ").");
                }
            }

            return warnings;
        }

        /// <summary>Plan view bounding box {minX, minY, maxX, maxY} of a placed part's footprint (a diffuser's edges; a round diffuser's quadrant points).</summary>
        public static double[] DiffuserBox(PlacedPart part)
        {
            return new[] { part.Corners.Min(c => c[0]), part.Corners.Min(c => c[1]), part.Corners.Max(c => c[0]), part.Corners.Max(c => c[1]) };
        }

        /// <summary>Warnings for diffuser edges closer than <paramref name="wallMm"/> to any wall of the room (plan S3a); empty when wallMm is negative or no room.</summary>
        public static List<string> WallDistance(PlacedAssembly placed, double[][] room, double wallMm)
        {
            List<string> warnings = new List<string>();
            if (placed == null || room == null || room.Length < 3 || wallMm < 0)
                return warnings;
            foreach (PlacedPart part in placed.Parts.Where(p => p.Source.Kind == "diffuser" && p.Corners != null))
            {
                double[] b = DiffuserBox(part);
                double mx = (b[0] + b[2]) / 2, my = (b[1] + b[3]) / 2;
                double[][] edges = { new[] { b[0], my }, new[] { b[2], my }, new[] { mx, b[1] }, new[] { mx, b[3] } };
                double nearest = edges.Min(e => UnitPlacer.DistanceToBoundary(room, e[0], e[1]));
                if (nearest < wallMm - Tolerance)
                    warnings.Add("cua gio " + part.Source.Id + " cach tuong " + Mm(nearest) + " mm, nho hon wall_mm " + Mm(wallMm) + " mm.");
            }

            return warnings;
        }

        /// <summary>True when a solid part (or the body) of one placed assembly overlaps one of the other (plan S3a).</summary>
        public static bool AssembliesOverlap(PlacedAssembly a, PlacedAssembly b)
        {
            if (a == null || b == null)
                return false;
            List<double[][]> pa = Solid(a), pb = Solid(b);
            foreach (double[][] x in pa)
                foreach (double[][] y in pb)
                    if (Overlap(x, y))
                        return true;
            return false;
        }

        private static List<double[][]> Solid(PlacedAssembly placed)
        {
            List<double[][]> list = new List<double[][]> { placed.UnitCorners };
            list.AddRange(placed.Parts.Where(p => p.Source.Kind != "flex" && p.Source.Kind != "duct" && p.Corners != null).Select(p => p.Corners));
            return list;
        }

        public static string PairKey(string a, string b)
        {
            return string.CompareOrdinal(a, b) <= 0 ? a + "|" + b : b + "|" + a;
        }

        private static string Name(PlacedPart part)
        {
            return string.IsNullOrEmpty(part.Source.TrueName) ? part.Source.Kind : part.Source.TrueName;
        }

        private static string Mm(double value)
        {
            return value.ToString("0", CultureInfo.InvariantCulture);
        }

        private static bool AllInside(double[][] room, double[][] corners)
        {
            foreach (double[] c in corners)
            {
                if (!UnitPlacer.Inside(room, c[0], c[1]) && UnitPlacer.DistanceToBoundary(room, c[0], c[1]) > Tolerance)
                    return false;
            }

            return true;
        }

        /// <summary>True when an edge of the rectangle properly crosses an edge of the room (more than the tolerance).</summary>
        private static bool CrossesBoundary(double[][] room, double[][] corners)
        {
            if (!AllInside(room, corners))
                return true;
            for (int i = 0; i < corners.Length; i++)
            {
                double[] a = corners[i], b = corners[(i + 1) % corners.Length];
                for (int j = 0; j < room.Length; j++)
                {
                    double[] c = room[j], d = room[(j + 1) % room.Length];
                    if (ProperCross(a, b, c, d, Tolerance))
                        return true;
                }
            }

            return false;
        }

        // The two segments cross at an interior point of both, each end farther than tol from the other segment's line.
        private static bool ProperCross(double[] a, double[] b, double[] c, double[] d, double tol)
        {
            double d1 = Side(c, d, a), d2 = Side(c, d, b), d3 = Side(a, b, c), d4 = Side(a, b, d);
            return d1 * d2 < 0 && d3 * d4 < 0 && Math.Min(Math.Abs(d1), Math.Abs(d2)) > tol && Math.Min(Math.Abs(d3), Math.Abs(d4)) > tol;
        }

        // Signed distance of p from the line c-d.
        private static double Side(double[] c, double[] d, double[] p)
        {
            double dx = d[0] - c[0], dy = d[1] - c[1];
            double length = Math.Sqrt(dx * dx + dy * dy);
            return length < 1e-12 ? 0 : (dx * (p[1] - c[1]) - dy * (p[0] - c[0])) / length;
        }

        /// <summary>Separating-axis test of two convex quadrilaterals; they overlap when each penetrates the other by more than the tolerance.</summary>
        public static bool Overlap(double[][] a, double[][] b)
        {
            foreach (double[][] shape in new[] { a, b })
            {
                for (int i = 0; i < shape.Length; i++)
                {
                    double[] p = shape[i], q = shape[(i + 1) % shape.Length];
                    double nx = q[1] - p[1], ny = p[0] - q[0];
                    double length = Math.Sqrt(nx * nx + ny * ny);
                    if (length < 1e-12)
                        continue;
                    nx /= length;
                    ny /= length;
                    double minA, maxA, minB, maxB;
                    Project(a, nx, ny, out minA, out maxA);
                    Project(b, nx, ny, out minB, out maxB);
                    if (Math.Min(maxA, maxB) - Math.Max(minA, minB) <= Tolerance)
                        return false;
                }
            }

            return true;
        }

        private static void Project(double[][] shape, double nx, double ny, out double min, out double max)
        {
            min = double.MaxValue;
            max = double.MinValue;
            foreach (double[] p in shape)
            {
                double v = p[0] * nx + p[1] * ny;
                min = Math.Min(min, v);
                max = Math.Max(max, v);
            }
        }
    }

    /// <summary>
    /// Fits a placed assembly into the room along the flow axis (step U4b). When parts of a side lie outside the room polygon, in this
    /// order: 1) the rigid duct parts of that side are shortened (REC_ duct blocks with a known length, straight duct outlines; down to
    /// <see cref="MinRigidMm"/> each; everything beyond a cut, or beside its far half (<see cref="Downstream"/>), moves toward the unit), 2) when that side has a reducer (a tapered duct
    /// outline between the unit and the duct) the box is dropped and the reducer joins the unit, 3) only last the flexible ducts of that
    /// side are shortened (down to <see cref="AssemblyLibrary.MinFlexMm"/>, never above the profile length). Supply first, then return.
    /// What still does not fit stays as the shortest arrangement, with a warning in Vietnamese (the checks of <see cref="AssemblyChecks"/>
    /// report the parts left outside).
    /// Plan P3 (docs/AI_EDIT_FLEX_PLAN.md): with <c>reachMm</c> above 0 and a supply side that was not shortened, the supply diffusers are set
    /// at that distance from the unit (<see cref="SupplyReach"/>): a longer reach lengthens the farthest REC_ duct block of the supply side
    /// first (everything beyond it moves out), then the supply flexible ducts take the rest (at most the maximum length), both only as far as
    /// the room allows; a shorter reach shortens the rigid duct only (down to <see cref="MinRigidMm"/>; never the box or the flexible ducts).
    /// </summary>
    public static class AssemblyFit
    {
        /// <summary>The shortest a rigid duct part is made, mm.</summary>
        public const double MinRigidMm = 200;

        private const double Tol = AssemblyChecks.Tolerance;

        /// <summary>A flexible duct is lengthened for reach_mm only when its diffuser gains at least this much reach per mm of duct (not a duct sideways).</summary>
        public const double MinFlexReachGain = 0.5;

        public static PlacedAssembly Place(AssemblySample sample, double x, double y, double rotation, bool mirror, double flexMm,
            double maxFlexMm, double[][] room, double reachMm = 0)
        {
            Dictionary<string, double> flexBy = null;
            PlacedAssembly placed = AssemblyPlacer.Place(sample, x, y, rotation, mirror, flexMm, maxFlexMm);
            bool hasRoom = room != null && room.Length >= 3;
            if (!hasRoom && !(reachMm > 0))
                return placed;
            AssemblySample work = sample;
            List<string> notes = new List<string>();
            bool supplyShortened = false;
            foreach (string role in hasRoom ? new[] { "supply", "return" } : new string[0])
            {
                double excess = Excess(placed, room, role, rotation);
                if (excess <= Tol)
                    continue;
                if (role == "supply")
                    supplyShortened = true;
                string side = role == "supply" ? "cấp" : "hồi";
                if (ReferenceEquals(work, sample))
                    work = sample.Copy();

                double cut = TrimRigid(work, role, excess);
                if (cut > 0)
                {
                    notes.Add("Phòng nông: rút ngắn ống gió cứng phía " + side + " " + Mm(cut) + " mm.");
                    placed = AssemblyPlacer.Place(work, x, y, rotation, mirror, flexMm, maxFlexMm, flexBy);
                    excess = Excess(placed, room, role, rotation);
                }

                if (excess > Tol && HasReducer(work, role))
                {
                    int dropped = DropBox(work, role);
                    if (dropped > 0)
                    {
                        notes.Add("Phòng nông: bỏ hộp gió phía " + side + ", nối thẳng qua côn thu.");
                        placed = AssemblyPlacer.Place(work, x, y, rotation, mirror, flexMm, maxFlexMm, flexBy);
                        excess = Excess(placed, room, role, rotation);
                    }
                }

                // the flexible duct is not exactly along the axis, so a pass can leave a little: repeat
                double before = excess, first = 0, last = 0;
                for (int pass = 0; pass < 4 && excess > Tol; pass++)
                {
                    double current = FlexLength(placed, role);
                    if (current <= AssemblyLibrary.MinFlexMm + 1)
                        break;
                    if (pass == 0)
                        first = current;
                    last = Math.Max(AssemblyLibrary.MinFlexMm, ChordShortenedBy(work, role, current, excess));
                    if (flexBy == null)
                        flexBy = new Dictionary<string, double>();
                    flexBy[role] = last;
                    placed = AssemblyPlacer.Place(work, x, y, rotation, mirror, flexMm, maxFlexMm, flexBy);
                    excess = Excess(placed, room, role, rotation);
                }

                if (before > Tol && last > 0)
                    notes.Add("Phòng nông: rút ngắn ống mềm phía " + side + " từ " + Mm(first) + " xuống " + Mm(FlexLength(placed, role)) + " mm.");

                if (excess > Tol)
                    notes.Add("Cụm ống gió phía " + side + " không vừa phòng: giữ phương án ngắn nhất, còn thừa " + Mm(excess) + " mm.");
            }

            if (reachMm > 0 && !supplyShortened)
                placed = ToReach(placed, ref work, x, y, rotation, mirror, flexMm, maxFlexMm, hasRoom ? room : null, reachMm, ref flexBy, notes);
            placed.Warnings.AddRange(notes);
            return placed;
        }

        /// <summary>
        /// The target chord (mm) of the flexible ducts of a side so that its diffuser row (<see cref="AssemblyPlacer.RoleRows"/>) moves back by
        /// <paramref name="mm"/> along the flow axis (bisection: the row is not linear in the chord for splayed samples).
        /// </summary>
        private static double ChordShortenedBy(AssemblySample work, string role, double chord, double mm)
        {
            bool pushed;
            double row = AssemblyPlacer.OuterRow(AssemblyPlacer.RoleRows(work, role, chord, out pushed), role);
            if (double.IsNaN(row))
                return chord - mm;
            double ay = role == "supply" ? 1 : -1;
            double wanted = ay * row - mm;
            double lo = AssemblyLibrary.MinFlexMm, hi = chord;
            if (ay * AssemblyPlacer.OuterRow(AssemblyPlacer.RoleRows(work, role, lo, out pushed), role) >= wanted)
                return lo;
            for (int i = 0; i < 40 && hi - lo > 0.01; i++)
            {
                double mid = (lo + hi) / 2;
                if (ay * AssemblyPlacer.OuterRow(AssemblyPlacer.RoleRows(work, role, mid, out pushed), role) > wanted)
                    hi = mid;
                else
                    lo = mid;
            }

            return lo;
        }

        // ---- plan P3: the supply diffusers at reach_mm from the unit (rigid duct first, then the flexible ducts)

        /// <summary>
        /// The distance (mm) along the flow axis from the supply face of the unit body to the centre of the farthest supply diffuser of a placed
        /// assembly whose unit has the block rotation <paramref name="rotation"/>; NaN when it has no supply diffuser.
        /// </summary>
        public static double SupplyReach(PlacedAssembly placed, double rotation)
        {
            if (placed == null || placed.UnitCorners == null)
                return double.NaN;
            double dx = -Math.Sin(rotation), dy = Math.Cos(rotation);
            double face = placed.UnitCorners.Max(c => c[0] * dx + c[1] * dy);
            double best = double.NaN;
            foreach (PlacedPart part in placed.Parts)
            {
                if (part.Source.Kind != "diffuser" || part.Source.Role != "supply" || part.Corners == null)
                    continue;
                double cx = part.Corners.Average(c => c[0]), cy = part.Corners.Average(c => c[1]);
                double reach = cx * dx + cy * dy - face;
                if (double.IsNaN(best) || reach > best)
                    best = reach;
            }

            return best;
        }

        private static PlacedAssembly ToReach(PlacedAssembly placed, ref AssemblySample work, double x, double y, double rotation, bool mirror,
            double flexMm, double maxFlexMm, double[][] room, double reachMm, ref Dictionary<string, double> flexBy, List<string> notes)
        {
            double current = SupplyReach(placed, rotation);
            if (double.IsNaN(current))
                return placed;
            double want = reachMm - current;
            string asked = "Khoảng cách máy tới cửa gió cấp " + Mm(reachMm) + " mm";
            if (Math.Abs(want) <= Tol)
                return placed;

            if (want < 0)
            {
                // a shorter reach: the rigid duct only (the box and the flexible ducts stay as the profile has them)
                AssemblySample shorter = work.Copy();
                double cut = TrimRigid(shorter, "supply", -want);
                if (cut > 0)
                {
                    work = shorter;
                    placed = AssemblyPlacer.Place(work, x, y, rotation, mirror, flexMm, maxFlexMm, flexBy);
                    notes.Add(asked + ": rút ngắn ống gió cứng phía cấp " + Mm(cut) + " mm.");
                }

                double now = SupplyReach(placed, rotation);
                if (now - reachMm > Tol)
                    notes.Add(asked + " ngắn hơn cụm mẫu: không rút ngắn thêm được ống gió cứng, cửa gió cấp cách máy " + Mm(now) + " mm.");
                return placed;
            }

            // 1) the rigid duct: as far as asked, less what would leave the room
            bool roomFull = false;
            if (FarthestRigid(work, "supply") != null)
            {
                double extend = want;
                for (int pass = 0; pass < 4 && extend > Tol; pass++)
                {
                    AssemblySample longer = work.Copy();
                    ExtendRigid(longer, "supply", extend);
                    PlacedAssembly trial = AssemblyPlacer.Place(longer, x, y, rotation, mirror, flexMm, maxFlexMm, flexBy);
                    double excess = room == null ? 0 : Excess(trial, room, "supply", rotation);
                    if (excess <= Tol)
                    {
                        work = longer;
                        placed = trial;
                        roomFull = extend < want - Tol;
                        notes.Add(asked + ": kéo dài ống gió cứng phía cấp " + Mm(extend) + " mm" + (roomFull ? " (phòng chỉ cho đến đó)." : "."));
                        break;
                    }

                    extend -= excess;
                    roomFull = true;
                }
            }

            // 2) the flexible ducts of the supply side take the rest (not when the room already stopped the rigid duct: the far parts are at the wall)
            double rest = reachMm - SupplyReach(placed, rotation);
            double flexNow = FlexLength(placed, "supply");
            if (!roomFull && rest > Tol && flexNow > 0 && flexNow < maxFlexMm - 1)
            {
                AssemblySample fixedWork = work;
                Dictionary<string, double> baseFlex = flexBy;
                Func<double, PlacedAssembly> at = length =>
                {
                    Dictionary<string, double> by = baseFlex == null ? new Dictionary<string, double>() : new Dictionary<string, double>(baseFlex);
                    by["supply"] = length;
                    return AssemblyPlacer.Place(fixedWork, x, y, rotation, mirror, flexMm, maxFlexMm, by);
                };
                Func<PlacedAssembly, bool> fits = p => (room == null || Excess(p, room, "supply", rotation) <= Tol)
                                                      && SupplyReach(p, rotation) <= reachMm + 0.5;
                double step = Math.Min(100, maxFlexMm - flexNow);
                double gain = (SupplyReach(at(flexNow + step), rotation) - (reachMm - rest)) / step;
                if (gain >= MinFlexReachGain)
                {
                    // the longest flexible duct that keeps the diffusers in the room and not beyond the reach (both grow with the length)
                    double lo = flexNow, hi = Math.Min(maxFlexMm, flexNow + rest / gain + Tol);
                    if (fits(at(hi)))
                        lo = hi;
                    else
                    {
                        for (int i = 0; i < 16 && hi - lo > 1; i++)
                        {
                            double mid = (lo + hi) / 2;
                            if (fits(at(mid)))
                                lo = mid;
                            else
                                hi = mid;
                        }
                    }

                    if (lo > flexNow + Tol)
                    {
                        if (flexBy == null)
                            flexBy = new Dictionary<string, double>();
                        flexBy["supply"] = lo;
                        placed = at(lo);
                        notes.Add(asked + ": kéo dài ống mềm phía cấp từ " + Mm(flexNow) + " lên " + Mm(FlexLength(placed, "supply")) + " mm.");
                    }
                }
            }

            double reached = SupplyReach(placed, rotation);
            if (reachMm - reached > Tol)
                notes.Add(asked + " chưa đạt: cửa gió cấp cách máy " + Mm(reached) + " mm (giới hạn của phòng, của ống mềm "
                          + Mm(maxFlexMm) + " mm hoặc cụm không có ống gió cứng thẳng theo hướng gió).");
            return placed;
        }

        /// <summary>The REC_ duct block of a side that is lengthened for reach_mm: the farthest one along the flow whose length is known.</summary>
        private static AssemblyPart FarthestRigid(AssemblySample work, string role)
        {
            double s = role == "supply" ? 1 : -1;
            return work.Parts.Where(p => p.Role == role && IsStraightRec(p, s)).OrderByDescending(p => Hi(p, s)).FirstOrDefault();
        }

        // A REC_ duct block of known length whose X axis (the way it grows) points along the flow of its side.
        internal static bool IsStraightRec(AssemblyPart p, double s)
        {
            if (!p.IsInsert || p.LengthMm <= 0 || p.TrueName == null || !p.TrueName.StartsWith("REC_", StringComparison.OrdinalIgnoreCase))
                return false;
            double rel = p.Rotation * Math.PI / 180.0;
            return Math.Sin(rel) * s >= 0.99;
        }

        /// <summary>Lengthens the farthest REC_ duct block of the side by <paramref name="mm"/> and moves everything beyond it out by as much.</summary>
        private static void ExtendRigid(AssemblySample work, string role, double mm)
        {
            double s = role == "supply" ? 1 : -1;
            AssemblyPart part = FarthestRigid(work, role);
            if (part == null || mm <= 0)
                return;
            List<AssemblyPart> beyond = work.Parts.Where(p => Downstream(work, part, p, s)).ToList();
            part.LengthMm += mm;
            part.AddedMm += mm;
            if (s > 0)
                part.Footprint[3] += mm;
            else
                part.Footprint[1] -= mm;
            foreach (AssemblyPart other in beyond)
                Shift(other, s, -mm);
        }

        /// <summary>
        /// True when <paramref name="part"/> is carried by the far end of the rigid duct part <paramref name="duct"/> (same side): it starts at or
        /// beyond the far end, or its middle lies beyond the duct's middle (the branch outlines, VCDs and diffusers drawn beside the end of the
        /// duct). These parts move when the duct is cut or lengthened (plan P3; also the cut of step U4b).
        /// </summary>
        internal static bool Downstream(AssemblyPart duct, AssemblyPart part, double s)
        {
            if (ReferenceEquals(duct, part) || part.Role != duct.Role)
                return false;
            double far = Hi(duct, s), mid = (Lo(duct, s) + far) / 2;
            return Lo(part, s) >= far - Tol || (Lo(part, s) + Hi(part, s)) / 2 > mid;
        }

        /// <summary>
        /// <see cref="Downstream(AssemblyPart, AssemblyPart, double)"/> with the carried diffusers (<see cref="AssemblyPart.On"/>) of the sample: a carried
        /// part is downstream of a duct exactly when its carrier is that duct or is itself downstream of it (the middle heuristic does not apply to it).
        /// </summary>
        internal static bool Downstream(AssemblySample work, AssemblyPart duct, AssemblyPart part, double s)
        {
            if (part.On != null && !ReferenceEquals(duct, part))
            {
                if (part.On == duct.Id)
                    return true;
                AssemblyPart carrier = work == null ? null : work.Part(part.On);
                return carrier != null && !ReferenceEquals(carrier, part) && Downstream(work, duct, carrier, s);
            }

            return Downstream(duct, part, s);
        }

        // ---- measuring

        // How far (mm) the parts of a side must move back along the flow axis (toward the unit) to lie inside the room; a point that
        // misses the room sideways does not count.
        private static double Excess(PlacedAssembly placed, double[][] room, string role, double rotation)
        {
            double s = role == "supply" ? 1 : -1;
            double dx = -s * Math.Sin(rotation), dy = s * Math.Cos(rotation);
            double worst = 0;
            foreach (PlacedPart part in placed.Parts)
            {
                if (part.Source.Role != role)
                    continue;
                IEnumerable<double[]> points = part.Vertices != null ? part.Vertices : part.Corners;
                foreach (double[] p in points)
                    worst = Math.Max(worst, Back(room, p, dx, dy));
            }

            return worst;
        }

        private static double Back(double[][] room, double[] p, double dx, double dy)
        {
            if (UnitPlacer.Inside(room, p[0], p[1]) || UnitPlacer.DistanceToBoundary(room, p[0], p[1]) <= Tol)
                return 0;
            double best = double.MaxValue;
            for (int i = 0; i < room.Length; i++)
            {
                double[] a = room[i], b = room[(i + 1) % room.Length];
                double ex = b[0] - a[0], ey = b[1] - a[1];
                // p - t d = a + u e
                double det = dx * ey - dy * ex;
                if (Math.Abs(det) < 1e-12)
                    continue;
                double qx = a[0] - p[0], qy = a[1] - p[1];
                double t = (-qx * ey + qy * ex) / det;
                double u = (-dx * qy + dy * qx) / det;
                if (t <= 1e-9 || u < -1e-9 || u > 1 + 1e-9 || t >= best)
                    continue;
                if (UnitPlacer.Inside(room, p[0] - (t + 1) * dx, p[1] - (t + 1) * dy))
                    best = t;
            }

            return best == double.MaxValue ? 0 : best;
        }

        private static double FlexLength(PlacedAssembly placed, string role)
        {
            double longest = 0;
            foreach (PlacedPart part in placed.Parts.Where(p => p.Source.Kind == "flex" && p.Source.Role == role))
            {
                AssemblyPart end = placed.Sample.Part(part.Source.End);
                if (end == null || end.Kind != "diffuser")
                    continue;
                double[] a = part.Vertices[0], b = part.Vertices[part.Vertices.Length - 1];
                longest = Math.Max(longest, Math.Sqrt((a[0] - b[0]) * (a[0] - b[0]) + (a[1] - b[1]) * (a[1] - b[1])));
            }

            return longest;
        }

        // ---- the sample, in the unit's local frame: the flow axis is +Y for the supply side and -Y for the return side

        internal static double Lo(AssemblyPart p, double s)
        {
            return s > 0 ? p.Footprint[1] : -p.Footprint[3];
        }

        internal static double Hi(AssemblyPart p, double s)
        {
            return s > 0 ? p.Footprint[3] : -p.Footprint[1];
        }

        // Moves a part toward the unit by c along the axis (its far end for a cut when shrink).
        private static void Shift(AssemblyPart p, double s, double c)
        {
            p.Footprint[1] -= s * c;
            p.Footprint[3] -= s * c;
            if (p.Offset != null)
                p.Offset[1] -= s * c;
            if (p.Vertices != null)
            {
                foreach (double[] v in p.Vertices)
                    v[1] -= s * c;
            }
        }

        private static bool IsTaper(AssemblyPart p, double s)
        {
            if (p.Kind != "duct" || p.Vertices == null || p.Vertices.Count < 3)
                return false;
            double lo = p.Vertices.Min(v => s * v[1]), hi = p.Vertices.Max(v => s * v[1]);
            if (hi - lo < 1)
                return false;
            double[] near = p.Vertices.Where(v => s * v[1] - lo < 1).Select(v => v[0]).ToArray();
            double[] far = p.Vertices.Where(v => hi - s * v[1] < 1).Select(v => v[0]).ToArray();
            double wNear = near.Max() - near.Min(), wFar = far.Max() - far.Min();
            return Math.Abs(wNear - wFar) > 0.05 * Math.Max(wNear, wFar);
        }

        private static bool HasReducer(AssemblySample sample, string role)
        {
            double s = role == "supply" ? 1 : -1;
            return sample.Parts.Any(p => p.Role == role && IsTaper(p, s)) && sample.Parts.Any(p => p.Role == role && p.Kind == "box");
        }

        // A rigid duct part whose length can be cut along the flow axis.
        private static double RigidCapacity(AssemblySample work, AssemblyPart p, double s)
        {
            double capacity;
            if (p.IsInsert)
                capacity = IsStraightRec(p, s) ? Math.Max(0, p.LengthMm - MinRigidMm) : 0;   // the duct grows along the block's X axis: along the flow
            else if (p.Kind != "duct" || !p.Closed || p.Vertices.Count < 4 || IsTaper(p, s))
                return 0;
            else
                capacity = Math.Max(0, Hi(p, s) - Lo(p, s) - MinRigidMm);

            // a diffuser carried by the duct moves with its far end: never cut so far that it leaves the duct (it keeps touching the start side)
            foreach (AssemblyPart d in work.Parts.Where(q => q.On == p.Id))
            {
                double lo = Lo(p, s), dl = Lo(d, s), dh = Hi(d, s);
                capacity = Math.Min(capacity, Math.Max(0, dl >= lo - Tol ? dl - lo : dh - lo));
            }

            return capacity;
        }

        private static double TrimRigid(AssemblySample work, string role, double need)
        {
            double s = role == "supply" ? 1 : -1;
            double total = 0;
            for (int guard = 0; guard < 8 && need - total > Tol; guard++)
            {
                AssemblyPart part = work.Parts.Where(p => p.Role == role && RigidCapacity(work, p, s) > 0).OrderByDescending(p => Hi(p, s)).FirstOrDefault();
                if (part == null)
                    break;
                double c = Math.Min(RigidCapacity(work, part, s), need - total);
                double mid = (Lo(part, s) + Hi(part, s)) / 2;
                List<AssemblyPart> beyond = work.Parts.Where(p => Downstream(work, part, p, s)).ToList();
                if (part.IsInsert)
                {
                    part.LengthMm -= c;
                    part.CutMm += c;
                }
                else
                {
                    foreach (double[] v in part.Vertices.Where(v => s * v[1] > mid))
                        v[1] -= s * c;
                }

                if (s > 0)
                    part.Footprint[3] -= c;
                else
                    part.Footprint[1] += c;
                foreach (AssemblyPart other in beyond)
                    Shift(other, s, c);
                total += c;
            }

            return total;
        }

        // Drops the boxes of a side (and the VCDs over them) and joins what lay beyond them to the unit; returns how many parts went.
        private static int DropBox(AssemblySample work, string role)
        {
            double s = role == "supply" ? 1 : -1;
            int dropped = 0;
            foreach (AssemblyPart box in work.Parts.Where(p => p.Role == role && p.Kind == "box").OrderBy(p => Lo(p, s)).ToList())
            {
                double length = Hi(box, s) - Lo(box, s);
                double far = Hi(box, s);
                List<AssemblyPart> gone = work.Parts.Where(p => p.Role == role && (ReferenceEquals(p, box) || (p.Kind == "vcd" && AssemblyChecks.Overlap(Rect(p.Footprint), Rect(box.Footprint))))).ToList();
                foreach (AssemblyPart g in gone)
                    work.Parts.Remove(g);
                foreach (AssemblyPart other in work.Parts.Where(p => p.Role == role && Lo(p, s) >= far - Tol))
                    Shift(other, s, length);
                dropped += gone.Count;
            }

            return dropped;
        }

        private static double[][] Rect(double[] f)
        {
            return new[] { new[] { f[0], f[1] }, new[] { f[2], f[1] }, new[] { f[2], f[3] }, new[] { f[0], f[3] } };
        }

        private static string Mm(double value)
        {
            return value.ToString("0", CultureInfo.InvariantCulture);
        }
    }

    /// <summary>
    /// Plan S3b (docs/UNIT_SPACING_PLAN.md 3.3): the diffusers of ONE unit that stand side by side across the flow (one row of a role) are spaced so that the
    /// clear gap between their EDGES is the wanted gap. They move along the local X axis (the flexible ducts are drawn again between their first rung and
    /// the moved end, like move_part + reconnect_flex); a flexible duct stays within the maximum (the spread is limited with a warning); a diffuser carried
    /// by a rigid duct (<see cref="AssemblyPart.On"/>) cannot move sideways (its row stays as drawn, with a warning). A row that lies on both sides of
    /// the unit stays centred on the unit (equal distance, as the equal-row rule of <see cref="AssemblyPlacer.RoleRows"/>).
    /// </summary>
    public static class AssemblySpread
    {
        /// <summary>A copy of <paramref name="sample"/> with the diffuser rows spaced by <paramref name="gapMm"/>; the sample itself when nothing moves (gap 0 or no row).</summary>
        public static AssemblySample Apply(AssemblySample sample, double gapMm, double maxFlexMm, List<string> notes)
        {
            if (sample == null || gapMm <= 0)
                return sample;
            AssemblySample work = null;
            double unitCentre = (sample.Unit.Footprint[0] + sample.Unit.Footprint[2]) / 2;
            foreach (string role in new[] { "supply", "return" })
            {
                List<AssemblyPart> all = sample.Parts.Where(p => p.Kind == "diffuser" && p.Role == role && p.IsInsert && p.Footprint != null).ToList();
                List<List<AssemblyPart>> rows = new List<List<AssemblyPart>>();
                foreach (AssemblyPart d in all.OrderBy(q => (q.Footprint[1] + q.Footprint[3]) / 2))
                {
                    List<AssemblyPart> last = rows.Count == 0 ? null : rows[rows.Count - 1];
                    double y = (d.Footprint[1] + d.Footprint[3]) / 2;
                    if (last != null && y - (last[last.Count - 1].Footprint[1] + last[last.Count - 1].Footprint[3]) / 2 <= AssemblyPlacer.RowGapMm)
                        last.Add(d);
                    else
                        rows.Add(new List<AssemblyPart> { d });
                }

                foreach (List<AssemblyPart> row in rows.Where(r => r.Count >= 2))
                {
                    AssemblyPart carried = row.FirstOrDefault(d => d.On != null);
                    if (carried != null)
                    {
                        notes.Add("cua gio " + carried.Id + " nam tren ong gio cung, chi truot doc ong: khong dich ngang duoc, giu nguyen hang cua gio.");
                        continue;
                    }

                    List<AssemblyPart> ordered = row.OrderBy(d => (d.Footprint[0] + d.Footprint[2]) / 2).ToList();
                    List<AssemblyPart> flexes = new List<AssemblyPart>();
                    foreach (AssemblyPart d in ordered)
                        flexes.Add(sample.Parts.FirstOrDefault(p => p.Kind == "flex" && p.End == d.Id && p.Vertices != null && p.Vertices.Count >= 2));
                    if (flexes.Any(f => f == null))
                        continue;

                    int n = ordered.Count;
                    double[] centre = ordered.Select(d => (d.Footprint[0] + d.Footprint[2]) / 2).ToArray();
                    double[] width = ordered.Select(d => d.Footprint[2] - d.Footprint[0]).ToArray();
                    double span = width.Sum() + (n - 1) * gapMm;
                    double groupCentre = (centre[0] - width[0] / 2 + centre[n - 1] + width[n - 1] / 2) / 2;
                    if (centre[0] < unitCentre && centre[n - 1] > unitCentre)
                        groupCentre = unitCentre;
                    double[] want = new double[n];
                    double left = groupCentre - span / 2;
                    for (int i = 0; i < n; i++)
                    {
                        want[i] = left + width[i] / 2;
                        left += width[i] + gapMm;
                    }

                    double[] delta = new double[n];
                    for (int i = 0; i < n; i++)
                        delta[i] = want[i] - centre[i];
                    if (delta.All(v => Math.Abs(v) < 0.5))
                        continue;

                    // the largest part of the move that keeps every flexible duct within the maximum
                    Func<double, bool> within = s =>
                    {
                        for (int i = 0; i < n; i++)
                        {
                            double[] a = flexes[i].Vertices[0], b = flexes[i].Vertices[flexes[i].Vertices.Count - 1];
                            double cx = b[0] + s * delta[i] - a[0], cy = b[1] - a[1];
                            if (Math.Sqrt(cx * cx + cy * cy) > maxFlexMm + 0.5)
                                return false;
                        }

                        return true;
                    };
                    double scale = 1;
                    if (!within(1))
                    {
                        double lo = 0, hi = 1;
                        for (int i = 0; i < 40; i++)
                        {
                            double mid = (lo + hi) / 2;
                            if (within(mid))
                                lo = mid;
                            else
                                hi = mid;
                        }

                        scale = lo;
                        double reached = double.PositiveInfinity;
                        for (int i = 0; i + 1 < n; i++)
                            reached = Math.Min(reached, (centre[i + 1] + scale * delta[i + 1] - width[i + 1] / 2) - (centre[i] + scale * delta[i] + width[i] / 2));
                        notes.Add("ong mem toi da " + Mm(maxFlexMm) + " mm: khe giua cac cua gio " + (role == "supply" ? "cap" : "hoi") + " chi dat "
                            + Mm(reached) + " mm (yeu cau " + Mm(gapMm) + " mm).");
                        if (scale <= 0)
                            continue;
                    }

                    if (work == null)
                        work = sample.Copy();
                    for (int i = 0; i < n; i++)
                        Shift(work, ordered[i].Id, flexes[i].Id, scale * delta[i]);
                }
            }

            return work ?? sample;
        }

        private static void Shift(AssemblySample work, string diffuserId, string flexId, double dx)
        {
            AssemblyPart d = work.Part(diffuserId), f = work.Part(flexId);
            d.Offset[0] += dx;
            d.Footprint = new[] { d.Footprint[0] + dx, d.Footprint[1], d.Footprint[2] + dx, d.Footprint[3] };
            List<double[]> v = f.Vertices;
            double[] first = v[0], last = v[v.Count - 1];
            double cx = last[0] - first[0], cy = last[1] - first[1];
            double length = Math.Sqrt(cx * cx + cy * cy);
            FlexEnds ends = FlexDuctCore.EndsOf(v);
            if (ends != null)
            {
                ends.End = new[] { ends.End[0] + dx, ends.End[1] };
                FlexDuct drawn = FlexDuctCore.Build(ends);
                v.Clear();
                v.AddRange(drawn.Vertices.Select(p => new[] { p[0], p[1] }));
                f.Bulges = drawn.Vertices.Select(p => p[2]).ToArray();
            }
            else if (length > 1e-6)
            {
                double ux = cx / length, uy = cy / length;
                foreach (double[] p in v)
                {
                    double t = ((p[0] - first[0]) * ux + (p[1] - first[1]) * uy) / length;
                    p[0] += t * dx;
                }
            }

            double[] old = f.Footprint;
            f.Footprint = new[] { Math.Min(old[0], v.Min(p => p[0])), Math.Min(old[1], v.Min(p => p[1])), Math.Max(old[2], v.Max(p => p[0])), Math.Max(old[3], v.Max(p => p[1])) };
        }

        private static string Mm(double value)
        {
            return value.ToString("0", CultureInfo.InvariantCulture);
        }
    }

    /// <summary>One ducted unit placed against a wall with its assembly.</summary>
    public sealed class DuctedPlacement
    {
        public PlacedUnitPose Pose;

        /// <summary>The assembly at the pose; null when the family has no sample assembly.</summary>
        public PlacedAssembly Assembly;

        /// <summary>The unit's insertion point (the origin of the assembly's local frame).</summary>
        public double[] Origin;

        /// <summary>
        /// Ducted units (VRV FCU, local IU, packaged IDU) inside a room: the supply side (block +Y) faces into the room, the rear of the
        /// assembly (the unit body, the boxes and the grilles behind it) is <paramref name="offsetMm"/> from the wall, spread at equal spacing along the
        /// edge, each with the assembly of <paramref name="sample"/> at <paramref name="flexMm"/>; a <paramref name="room"/> that is too
        /// shallow shortens the assembly (<see cref="AssemblyFit"/>); <paramref name="reachMm"/> above 0 sets the supply diffusers at that
        /// distance from the unit (plan P3: rigid duct first, then the flexible ducts, within the room).
        /// </summary>
        public static List<DuctedPlacement> Place(WallChoice wall, UnitFamily family, UnitModel model, AssemblySample sample, int count,
            double offsetMm, double flexMm, double maxFlexMm = AssemblyLibrary.MaxFlexMm, double[][] room = null, double reachMm = 0)
        {
            List<DuctedPlacement> result = new List<DuctedPlacement>();
            if (wall == null || count < 1)
                return result;

            // local frame: the unit body and the boxes give the rear (smallest local y) and the body centre
            double mcx = family.CentreXOf(model), mcy = family.CentreYOf(model);
            double width = family.WidthOf(model), depth = family.HeightOf(model);
            double rear = mcy - depth / 2, cx = mcx, cy = mcy;
            if (sample != null)
            {
                double[] f = sample.Unit.Footprint;
                width = f[2] - f[0];
                cx = (f[0] + f[2]) / 2;
                cy = (f[1] + f[3]) / 2;
                // the rear is the rearmost solid part of the assembly as stretched (the return grille is behind the return box): nothing
                // of it may end up behind the wall
                PlacedAssembly flat = AssemblyPlacer.Place(sample, 0, 0, 0, false, flexMm, maxFlexMm);
                rear = flat.UnitCorners.Min(c => c[1]);
                foreach (PlacedPart part in flat.Parts)
                {
                    if (part.Source.Kind != "flex" && part.Source.Kind != "duct")
                        rear = Math.Min(rear, part.Corners.Min(c => c[1]));
                }
            }

            double theta = wall.SupplyRotation, cos = Math.Cos(theta), sin = Math.Sin(theta);
            double[] t = wall.Tangent, n = wall.Normal;
            // the body centre of the sample on the wall's middle: origin = on + n * (offset - rear) - t * ((R c) . t)
            double along = (cx * cos - cy * sin) * t[0] + (cx * sin + cy * cos) * t[1];
            bool fits = count * width + (count - 1) * UnitPlacer.UnitGap <= wall.Length + 1e-6;
            for (int k = 0; k < count; k++)
            {
                double[] on = wall.PointAt((k + 0.5) / count * wall.Length);
                double ox = on[0] + n[0] * (offsetMm - rear) - t[0] * along;
                double oy = on[1] + n[1] * (offsetMm - rear) - t[1] * along;
                DuctedPlacement item = new DuctedPlacement { Origin = new[] { ox, oy } };
                item.Pose = new PlacedUnitPose
                {
                    X = ox + mcx * cos - mcy * sin, Y = oy + mcx * sin + mcy * cos, Rotation = theta, Fits = fits
                };
                if (sample != null)
                    item.Assembly = AssemblyFit.Place(sample, ox, oy, theta, false, flexMm, maxFlexMm, room, reachMm);
                result.Add(item);
            }

            return result;
        }

        /// <summary>
        /// Plan S3a (docs/UNIT_SPACING_PLAN.md 3.1, 3.3): the same placement with the spacing settings. <paramref name="wallMm"/> (-1 = unset: the
        /// old <paramref name="offsetMm"/> is used as it is) is the minimum distance from every diffuser EDGE to the walls: the rear offset is derived
        /// from the nearest diffuser edge (clamped to 0 with a warning); the other walls are only checked. <paramref name="gapAlongMm"/> above 0 spaces
        /// the units by (extent of the diffusers of one unit + gap), at least body width + <see cref="UnitPlacer.UnitGap"/> (the end-wall
        /// distance is reduced first, then the gap down to 300, then the equal spread with Fits = false). <paramref name="rows"/> above 1 puts the
        /// units in rows that all face the wall's room side; the clear distance between the diffuser edges of a row and the next row is
        /// <paramref name="gapAcrossMm"/> (0 = assembly depth + UnitGap). Warnings are in <see cref="Warnings"/>.
        /// F1 (docs/UNIT_FACING_PLAN.md 3.1, 3.2): <paramref name="rowFacing"/> "face" / "back" with two or more rows alternates the rows
        /// (see <see cref="PlaceFacing"/>); "same", null or one row: as before.
        /// B1 (docs/UNIT_BACKGAP_PLAN.md 3.1): <paramref name="gapBackMm"/> above 0 is the clear distance at every rear-to-rear pair of rows
        /// (measured at the nearest solid part: body rear edge or rear diffuser edge); 0 = not set (as before). Without such a pair: a note.
        /// </summary>
        public static List<DuctedPlacement> Place(WallChoice wall, UnitFamily family, UnitModel model, AssemblySample sample, int count,
            double offsetMm, double flexMm, double maxFlexMm, double[][] room, double reachMm,
            double wallMm, double gapAlongMm, double gapAcrossMm, int rows, string rowFacing = UnitSpacing.FacingSame, double gapBackMm = 0)
        {
            if (wall == null || count < 1 || sample == null || (wallMm < 0 && gapAlongMm <= 0 && gapAcrossMm <= 0 && rows <= 1))
            {
                List<DuctedPlacement> plain = Place(wall, family, model, sample, count, offsetMm, flexMm, maxFlexMm, room, reachMm);
                if (gapBackMm > 0 && plain.Count > 0)
                    plain[0].Warnings.Add(UnitSpacing.GapBackIgnoredNote);
                return plain;
            }

            List<DuctedPlacement> result = new List<DuctedPlacement>();
            List<string> notes = new List<string>();
            // S3b: the diffusers of one unit are spaced first, so that the pitch below uses their extent after the move
            sample = AssemblySpread.Apply(sample, gapAlongMm, maxFlexMm, notes);
            double[] f = sample.Unit.Footprint;
            double width = f[2] - f[0];
            double cx = (f[0] + f[2]) / 2, cy = (f[1] + f[3]) / 2;
            double mcx = family.CentreXOf(model), mcy = family.CentreYOf(model);
            PlacedAssembly flat = AssemblyPlacer.Place(sample, 0, 0, 0, false, flexMm, maxFlexMm);
            double rear = flat.UnitCorners.Min(c => c[1]), top = flat.UnitCorners.Max(c => c[1]);
            double dMinY = double.NaN, dMinX = double.NaN, dMaxX = double.NaN;
            foreach (PlacedPart part in flat.Parts)
            {
                if (part.Source.Kind == "flex" || part.Source.Kind == "duct")
                    continue;
                rear = Math.Min(rear, part.Corners.Min(c => c[1]));
                top = Math.Max(top, part.Corners.Max(c => c[1]));
                if (part.Source.Kind == "diffuser")
                {
                    double[] box = AssemblyChecks.DiffuserBox(part);
                    dMinY = double.IsNaN(dMinY) ? box[1] : Math.Min(dMinY, box[1]);
                    dMinX = double.IsNaN(dMinX) ? box[0] : Math.Min(dMinX, box[0]);
                    dMaxX = double.IsNaN(dMaxX) ? box[2] : Math.Max(dMaxX, box[2]);
                }
            }

            double offset = offsetMm;
            if (gapAlongMm > 0 && !double.IsNaN(dMinX))
                cx = (dMinX + dMaxX) / 2;      // the row is centred on the diffuser group, not on the body
            if (wallMm >= 0 && !double.IsNaN(dMinY))
            {
                double toEdge = dMinY - rear;
                offset = wallMm - toEdge;
                if (offset < 0)
                {
                    offset = 0;
                    notes.Add("wall_mm " + Mm(wallMm) + " mm dat cum may sau tuong: dich sat tuong, cua gio gan tuong nhat cach tuong " + Mm(toEdge) + " mm.");
                }
            }

            double theta = wall.SupplyRotation, cos = Math.Cos(theta), sin = Math.Sin(theta);
            double[] t = wall.Tangent, n = wall.Normal;
            double along = (cx * cos - cy * sin) * t[0] + (cx * sin + cy * cos) * t[1];
            double depth = top - rear;
            double extent = double.IsNaN(dMinX) ? width : dMaxX - dMinX;
            double size = Math.Max(extent, width);
            double pitch = Math.Max(extent + gapAlongMm, width + UnitPlacer.UnitGap);
            double gap = Math.Max(pitch - size, UnitPlacer.UnitGap);
            double gapClear = gapAcrossMm > 0 ? gapAcrossMm : depth + UnitPlacer.UnitGap;
            if (gapAlongMm > 0 && gapAlongMm < UnitGrid.GapMin)
                notes.Add("khe doc " + Mm(gapAlongMm) + " mm nho hon " + Mm(UnitGrid.GapMin) + " mm.");
            if (gapAcrossMm > 0 && gapAcrossMm < UnitGrid.GapMin)
                notes.Add("khe ngang " + Mm(gapAcrossMm) + " mm nho hon " + Mm(UnitGrid.GapMin) + " mm.");

            int nrows = Math.Min(Math.Max(rows, 1), count);
            // B1: gap_back_mm only where two rows have their backs to each other
            bool useBack = gapBackMm > 0 && UnitSpacing.HasRearPair(rowFacing, nrows);
            if (gapBackMm > 0 && !useBack)
                notes.Add(UnitSpacing.GapBackIgnoredNote);
            if (useBack && gapBackMm < UnitGrid.GapMin)
                notes.Add("khe quay lung " + Mm(gapBackMm) + " mm nho hon " + Mm(UnitGrid.GapMin) + " mm.");
            int cols = (count + nrows - 1) / nrows;
            int[] rowCounts = UnitGrid.RowCounts(count, nrows, cols);
            bool fits = true;
            double[] cu;
            double margin = Math.Max(0, wallMm);
            if (gapAlongMm > 0)
            {
                double need = cols * size + (cols - 1) * gap;
                bool fitsAlong;
                double gapUsed;
                if (need <= wall.Length - 2 * margin + 1e-6)
                    cu = Shift(UnitGrid.Pitch(size, gap, wall.Length - 2 * margin, cols, out fitsAlong, out gapUsed), margin);
                else if (need <= wall.Length + 1e-6)
                {
                    double w2 = (wall.Length - need) / 2;
                    cu = Shift(UnitGrid.Pitch(size, gap, wall.Length - 2 * w2, cols, out fitsAlong, out gapUsed), w2);
                    notes.Add("khoang cach tuong giam con " + Mm(w2) + " mm (khe giua cac may duoc giu).");
                }
                else
                {
                    cu = UnitGrid.Pitch(size, gap, wall.Length, cols, out fitsAlong, out gapUsed);
                    if (fitsAlong)
                        notes.Add("khe giua cua gio giam con " + Mm(gapUsed) + " mm, khoang cach tuong con 0.");
                    else
                        notes.Add("luoi may khong vua tuong: dat deu (khe giua cac may " + Mm(gapUsed) + " mm).");
                    fits = fitsAlong;
                }
            }
            else
            {
                cu = new double[cols];
                for (int k = 0; k < cols; k++)
                    cu[k] = (k + 0.5) / cols * wall.Length;
                fits = cols * width + (cols - 1) * UnitPlacer.UnitGap <= wall.Length + 1e-6;
            }

            if (nrows >= 2 && UnitSpacing.Alternates(rowFacing))
            {
                bool fitsRow = gapAlongMm > 0 ? fits : cols * width + (cols - 1) * UnitPlacer.UnitGap <= wall.Length + 1e-6;
                return PlaceFacing(wall, family, model, sample, flexMm, maxFlexMm, room, reachMm, wallMm, gapAlongMm, gapAcrossMm,
                    UnitSpacing.NormalizeFacing(rowFacing) == UnitSpacing.FacingBack, nrows, rowCounts, cols, cu, fitsRow,
                    offsetMm, offset, rear, flat, cx, cy, notes, useBack ? gapBackMm : 0);
            }

            double rowOffset = offset;
            for (int r = 0; r < nrows; r++)
            {
                int m = rowCounts[r];
                double shift = gapAlongMm > 0 ? (cu[cols - 1] - cu[m - 1]) / 2 : 0;
                double front = double.NegativeInfinity;
                for (int k = 0; k < m; k++)
                {
                    double pos = gapAlongMm > 0 ? cu[k] + shift : (k + 0.5) / m * wall.Length;
                    double[] on = wall.PointAt(pos);
                    double ox = on[0] + n[0] * (rowOffset - rear) - t[0] * along;
                    double oy = on[1] + n[1] * (rowOffset - rear) - t[1] * along;
                    DuctedPlacement item = new DuctedPlacement { Origin = new[] { ox, oy } };
                    item.Pose = new PlacedUnitPose
                    {
                        X = ox + mcx * cos - mcy * sin, Y = oy + mcx * sin + mcy * cos, Rotation = theta,
                        Fits = gapAlongMm > 0 ? fits : cols * width + (cols - 1) * UnitPlacer.UnitGap <= wall.Length + 1e-6
                    };
                    item.Assembly = AssemblyFit.Place(sample, ox, oy, theta, false, flexMm, maxFlexMm, room, reachMm);
                    if (result.Count == 0)
                        item.Warnings.AddRange(notes);
                    item.Warnings.AddRange(AssemblyChecks.WallDistance(item.Assembly, room, wallMm));
                    for (int i = 0; i < result.Count; i++)
                    {
                        if (AssemblyChecks.AssembliesOverlap(result[i].Assembly, item.Assembly))
                            item.Warnings.Add("cum ong gio cua may " + (result.Count + 1) + " de len cum cua may " + (i + 1) + ".");
                    }

                    foreach (PlacedPart part in item.Assembly.Parts)
                    {
                        if (part.Source.Kind != "diffuser")
                            continue;
                        foreach (double[] c in part.Corners)
                            front = Math.Max(front, (c[0] - wall.A[0]) * n[0] + (c[1] - wall.A[1]) * n[1]);
                    }

                    result.Add(item);
                }

                if (double.IsInfinity(front))
                    front = rowOffset + depth;
                rowOffset = front + gapClear;
            }

            return result;
        }

        /// <summary>Warnings of this unit from the spacing placement (plan S3a); empty for the old overload.</summary>
        public List<string> Warnings = new List<string>();

        /// <summary>
        /// F1 (docs/UNIT_FACING_PLAN.md 3.1, 3.2): rows that alternate. face: row 0 supply into the room (as today), row 1 turned 180 degrees, ...;
        /// back: row 0 turned (supply toward the wall), row 1 as today, ... Every clear distance between rows is <paramref name="gapAcrossMm"/>
        /// (0: <see cref="UnitSpacing.FacingGapMm"/>), measured at diffuser EDGES: fronts = the supply diffusers (ahead of the body along the flow
        /// axis); rears = the diffusers behind the body (return grilles), else the nearest supply diffuser's edge toward the gap; no diffuser at all:
        /// the solid parts. Row 0: rear to the wall as today (<paramref name="offset"/>); front to the wall (back): <paramref name="wallMm"/> to the
        /// supply diffuser edges, else the group of rows centred across the room depth along the wall normal, else (no room polygon)
        /// <paramref name="offsetMm"/> from the wall to the nearest solid part of row 0 (ASSUMPTION F1).
        /// B1 (docs/UNIT_BACKGAP_PLAN.md 3.1, user answer 07/12): <paramref name="gapBackMm"/> above 0 replaces the gap at every rear-to-rear
        /// pair, measured at the nearest solid part of each row toward the other (the body rear edge or the rear diffuser / grille edge,
        /// whichever is nearer); front-to-front pairs keep the gap above. 0: as F1.
        /// </summary>
        private static List<DuctedPlacement> PlaceFacing(WallChoice wall, UnitFamily family, UnitModel model, AssemblySample sample,
            double flexMm, double maxFlexMm, double[][] room, double reachMm, double wallMm, double gapAlongMm, double gapAcrossMm,
            bool back, int nrows, int[] rowCounts, int cols, double[] cu, bool fits, double offsetMm, double offset, double rear,
            PlacedAssembly flat, double cx, double cy, List<string> notes, double gapBackMm)
        {
            List<DuctedPlacement> result = new List<DuctedPlacement>();
            double mcx = family.CentreXOf(model), mcy = family.CentreYOf(model);
            double theta = wall.SupplyRotation;
            double[] t = wall.Tangent, n = wall.Normal;
            double gapRows = gapAcrossMm > 0 ? gapAcrossMm : UnitSpacing.FacingGapMm;
            if (back)
                notes.RemoveAll(x => x.StartsWith("wall_mm ", StringComparison.Ordinal));   // the rear clamp of row 0 does not apply: its front faces the wall
            bool[] reversed = new bool[nrows];
            for (int r = 0; r < nrows; r++)
                reversed[r] = (r % 2 == 0) == back;
            // B1: per pair (r - 1, r): the rear pairs are the ones after a turned row (its back faces the next row)
            bool useBack = gapBackMm > 0, frontPair = false;
            for (int r = 1; r < nrows; r++)
                frontPair |= !reversed[r - 1];
            if (!(gapAcrossMm > 0) && (!useBack || frontPair))
                notes.Add("khe giua hang " + Mm(gapRows) + " mm (mac dinh khi hang doi mat / quay lung).");

            // the sides of one row in the local frame (+y = supply), with the reach applied; sEdge = the nearest solid part at the rear (B1)
            PlacedAssembly local = reachMm > 0 ? AssemblyFit.Place(sample, 0, 0, 0, false, flexMm, maxFlexMm, null, reachMm) : flat;
            double fEdge, bEdge, sEdge, lo, hi;
            RowSides(local, 0, 0, 0, 1, out fEdge, out bEdge, out sEdge, out lo, out hi);
            // the gap and the rear measure of the pair (r - 1, r): gap_back_mm at the solid rear for a rear pair when set, else F1
            Func<int, bool> backPair = r => useBack && reversed[r - 1];
            Func<int, double> gapOf = r => backPair(r) ? gapBackMm : gapRows;
            Func<int, double> rearOf = r => backPair(r) ? sEdge : bEdge;

            // provisional distances of each row's origin from the wall (along n), from the local sides
            double[] o = new double[nrows];
            bool centred = false;
            if (!reversed[0])
                o[0] = offset - rear;
            else if (wallMm >= 0)
                o[0] = wallMm + fEdge;
            else if (room != null && room.Length >= 3)
                centred = true;
            else
            {
                o[0] = offsetMm + hi;
                notes.Add("khong co duong bao phong: hang 1 cach tuong offset_mm " + Mm(offsetMm) + " mm (phia cua gio cap).");
            }

            for (int r = 1; r < nrows; r++)
            {
                double far = reversed[r - 1] ? o[r - 1] - rearOf(r) : o[r - 1] + fEdge;
                o[r] = reversed[r] ? far + gapOf(r) + fEdge : far + gapOf(r) - rearOf(r);
            }

            if (centred)
            {
                double gLo = double.PositiveInfinity, gHi = double.NegativeInfinity;
                for (int r = 0; r < nrows; r++)
                {
                    gLo = Math.Min(gLo, reversed[r] ? o[r] - hi : o[r] + lo);
                    gHi = Math.Max(gHi, reversed[r] ? o[r] - lo : o[r] + hi);
                }

                double pLo = room.Min(p => (p[0] - wall.A[0]) * n[0] + (p[1] - wall.A[1]) * n[1]);
                double pHi = room.Max(p => (p[0] - wall.A[0]) * n[0] + (p[1] - wall.A[1]) * n[1]);
                o[0] += (pLo + pHi) / 2 - (gLo + gHi) / 2;
                notes.Add("khong co wall_mm: " + nrows + " hang dat giua chieu sau phong.");
            }

            double rowO = o[0], nextTarget = double.NaN;
            for (int r = 0; r < nrows; r++)
            {
                bool rev = reversed[r];
                double th = rev ? theta + Math.PI : theta;
                th -= 2 * Math.PI * Math.Floor(th / (2 * Math.PI));
                double cos = Math.Cos(th), sin = Math.Sin(th);
                double along = (cx * cos - cy * sin) * t[0] + (cx * sin + cy * cos) * t[1];
                double ux = rev ? -n[0] : n[0], uy = rev ? -n[1] : n[1];
                int m = rowCounts[r];
                double shift = gapAlongMm > 0 ? (cu[cols - 1] - cu[m - 1]) / 2 : 0;
                // the near side measured on the placed assembly (the room may shorten it, which moves the diffusers): a row after the first,
                // and a turned row 0 at wall_mm, is moved until its near edge is where the gap / wall_mm puts it (at most three corrections)
                double target = r > 0 ? nextTarget : rev && wallMm >= 0 ? wallMm : double.NaN;
                for (int pass = 0; pass < 3 && !double.IsNaN(target); pass++)
                {
                    double[] p0 = wall.PointAt(gapAlongMm > 0 ? cu[0] + shift : 0.5 / m * wall.Length);
                    double px = p0[0] + n[0] * rowO - t[0] * along, py = p0[1] + n[1] * rowO - t[1] * along;
                    double pf, pb, ps, pl, ph;
                    RowSides(AssemblyFit.Place(sample, px, py, th, false, flexMm, maxFlexMm, room, reachMm), px, py, ux, uy, out pf, out pb, out ps, out pl, out ph);
                    double near = rev ? rowO - pf : rowO + (r > 0 && backPair(r) ? ps : pb);
                    if (Math.Abs(near - target) < 0.01)
                        break;
                    rowO += target - near;
                }

                double far = double.NegativeInfinity;
                for (int k = 0; k < m; k++)
                {
                    double pos = gapAlongMm > 0 ? cu[k] + shift : (k + 0.5) / m * wall.Length;
                    double[] on = wall.PointAt(pos);
                    double ox = on[0] + n[0] * rowO - t[0] * along;
                    double oy = on[1] + n[1] * rowO - t[1] * along;
                    DuctedPlacement item = new DuctedPlacement { Origin = new[] { ox, oy } };
                    item.Pose = new PlacedUnitPose { X = ox + mcx * cos - mcy * sin, Y = oy + mcx * sin + mcy * cos, Rotation = th, Fits = fits };
                    item.Assembly = AssemblyFit.Place(sample, ox, oy, th, false, flexMm, maxFlexMm, room, reachMm);
                    if (result.Count == 0)
                        item.Warnings.AddRange(notes);
                    item.Warnings.AddRange(AssemblyChecks.WallDistance(item.Assembly, room, wallMm));
                    for (int i = 0; i < result.Count; i++)
                    {
                        if (AssemblyChecks.AssembliesOverlap(result[i].Assembly, item.Assembly))
                            item.Warnings.Add("cum ong gio cua may " + (result.Count + 1) + " de len cum cua may " + (i + 1) + ".");
                    }

                    double fe, be, se, l2, h2;
                    RowSides(item.Assembly, ox, oy, ux, uy, out fe, out be, out se, out l2, out h2);
                    // the far side toward the next row: the rear of a turned row (the solid rear at a gap_back_mm pair), else the front
                    bool nextBack = r + 1 < nrows && backPair(r + 1);
                    far = Math.Max(far, rev ? rowO - (nextBack ? se : be) : rowO + fe);
                    result.Add(item);
                }

                if (r + 1 < nrows)
                {
                    nextTarget = far + gapOf(r + 1);
                    rowO = reversed[r + 1] ? far + gapOf(r + 1) + fEdge : far + gapOf(r + 1) - rearOf(r + 1);
                }
            }

            return result;
        }

        /// <summary>
        /// F1: the sides of a placed assembly along the supply direction (ux, uy), measured from (ox, oy): <paramref name="front"/> = the farthest
        /// supply diffuser edge (diffusers whose centre is not behind the body centre), <paramref name="back"/> = the rearmost edge of the diffusers
        /// behind the body, else the near edge of the supply diffuser nearest the body, else the rear of the solid parts; lo / hi = the solid parts.
        /// </summary>
        internal static void RowSides(PlacedAssembly placed, double ox, double oy, double ux, double uy,
            out double front, out double back, out double lo, out double hi)
        {
            double solidBack;
            RowSides(placed, ox, oy, ux, uy, out front, out back, out solidBack, out lo, out hi);
        }

        /// <summary>
        /// B1 (docs/UNIT_BACKGAP_PLAN.md 3.1): as above, plus <paramref name="solidBack"/> = the rear measure of gap_back_mm: the nearest solid
        /// part toward the rear, i.e. the smaller of the unit body's rear edge and the rearmost edge of the diffusers behind the body (the body
        /// rear edge alone when there are none).
        /// </summary>
        internal static void RowSides(PlacedAssembly placed, double ox, double oy, double ux, double uy,
            out double front, out double back, out double solidBack, out double lo, out double hi)
        {
            Func<double[], double> s = p => (p[0] - ox) * ux + (p[1] - oy) * uy;
            lo = placed.UnitCorners.Min(s);
            hi = placed.UnitCorners.Max(s);
            double body = placed.UnitCorners.Average(s);
            solidBack = lo;
            front = double.NaN;
            back = double.NaN;
            double nearestCentre = double.PositiveInfinity, nearestEdge = double.NaN;
            foreach (PlacedPart part in placed.Parts)
            {
                if (part.Source.Kind == "flex" || part.Source.Kind == "duct" || part.Corners == null || part.Corners.Length == 0)
                    continue;
                double pLo = part.Corners.Min(s), pHi = part.Corners.Max(s);
                lo = Math.Min(lo, pLo);
                hi = Math.Max(hi, pHi);
                if (part.Source.Kind != "diffuser")
                    continue;
                double centre = (pLo + pHi) / 2;
                if (centre < body)
                    back = double.IsNaN(back) ? pLo : Math.Min(back, pLo);
                else
                {
                    front = double.IsNaN(front) ? pHi : Math.Max(front, pHi);
                    if (centre < nearestCentre)
                    {
                        nearestCentre = centre;
                        nearestEdge = pLo;
                    }
                }
            }

            if (!double.IsNaN(back))
                solidBack = Math.Min(solidBack, back);
            if (double.IsNaN(back))
                back = double.IsNaN(nearestEdge) ? lo : nearestEdge;
            if (double.IsNaN(front))
                front = hi;
        }

        private static double[] Shift(double[] values, double by)
        {
            return values.Select(v => v + by).ToArray();
        }

        private static string Mm(double value)
        {
            return value.ToString("0", CultureInfo.InvariantCulture);
        }
    }

    /// <summary>
    /// One entity of the template's model space that can be part of a sample assembly (a ducted unit insert, or an insert / LWPOLYLINE
    /// on an air layer): the light model <see cref="AssemblyExtractor"/> works on, so it runs without AutoCAD.
    /// </summary>
    [DataContract]
    public sealed class SampleEntity
    {
        [DataMember(Name = "handle")] public string Handle;

        /// <summary>Insert: the name of the referenced record (`*U544` for a dynamic block, as a DXF reader sees it).</summary>
        [DataMember(Name = "name")] public string Name;

        /// <summary>Insert: the name of the dynamic block's definition (the name itself otherwise).</summary>
        [DataMember(Name = "true_name")] public string TrueName;
        [DataMember(Name = "layer")] public string Layer;
        [DataMember(Name = "x")] public double X;
        [DataMember(Name = "y")] public double Y;

        /// <summary>Degrees.</summary>
        [DataMember(Name = "rotation")] public double Rotation;
        [DataMember(Name = "scale_x")] public double ScaleX = 1;
        [DataMember(Name = "scale_y")] public double ScaleY = 1;

        /// <summary>minX, minY, maxX, maxY of the extents in world coordinates.</summary>
        [DataMember(Name = "box")] public double[] Box;

        /// <summary>Polyline vertices {x, y, bulge}; null for an insert.</summary>
        [DataMember(Name = "points")] public List<double[]> Points;
        [DataMember(Name = "closed")] public bool Closed;

        /// <summary>Dynamic REC_ duct blocks: the value of the parameter Distance3 (the drawn length of the visible outline); 0 when unknown.</summary>
        [DataMember(Name = "length_mm")] public double LengthMm;

        public bool IsInsert { get { return Points == null; } }
    }

    [DataContract]
    public sealed class SampleEntityFile
    {
        [DataMember(Name = "version")] public int Version;
        [DataMember(Name = "entities")] public List<SampleEntity> Entities;
    }

    /// <summary>
    /// Finds the sample assembly drawn beside each ducted unit of the template (`FCU-&lt;kW&gt;`, `IU-&lt;kW&gt;`, `IDU-&lt;BTUH&gt;`) by
    /// connectivity: a part touching the unit, a flexible duct starting at a box or VCD, a diffuser at the end of a flexible duct.
    /// Port of the former unit_assemblies.py (same rules, same variant ids: the number of supply diffusers, a letter for a second
    /// sample with the same number).
    /// </summary>
    public static class AssemblyExtractor
    {
        public const double FlexEndTol = 120;      // the first / last vertex of a flexible duct is drawn up to ~75 mm from what it serves
        public const double ConnectTol = 10;       // bounding boxes closer than this touch
        public const double MaxDistance = 25000;   // parts farther than this from the unit box are never searched (IDU-200000 samples reach ~20 m)
        public const int FlexMinVertices = 8;      // a zigzag flexible-duct symbol has dozens of vertices; fewer is a plain duct outline / transition

        private static readonly double[] FcuDuctKw = { 2.2, 2.8, 3.6, 4.5, 5.6, 7.1, 9.0, 11.2, 14.0, 16.0, 22.4, 28.0 };
        private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
        private static readonly Regex AirLayer = new Regex(@"(SUPPLY|RETURN|OUTSIDE|EXHAUST|FRESH)\s*AIR", Options);
        private static readonly Regex BoxName = new Regex(@"^(sa|ra|re\s*turn|air|oa|ea)\s*box", Options);
        private static readonly Regex FcuName = new Regex(@"^FCU-(\d+(?:\.\d+)?)\s*kW$", Options);
        private static readonly Regex IuName = new Regex(@"^IU-(\d+(?:\.\d+)?)\s*kW$", Options);
        private static readonly Regex IduName = new Regex(@"^IDU-(\d+)\s*BTUH$", Options);
        private static readonly Regex RecName = new Regex(@"^REC_(\d+(?:\.\d+)?)x", Options);

        private sealed class UnitInfo
        {
            public string Family;
            public string Model;
            public double Kw;
            public int Btuh;
        }

        private sealed class Part
        {
            public SampleEntity Entity;
            public double[] Box;
            public string Kind;
            public bool Named;   // a diffuser recognised by its name (see IsDiffuserName)
            public List<double[]> Points = new List<double[]>();
            public HashSet<string> Links = new HashSet<string>();
        }

        /// <summary>True for an entity the extraction needs (the reader skips every other one without measuring it).</summary>
        public static bool Wanted(bool insert, string name, string layer)
        {
            return (insert && ParseUnit(name) != null) || (layer != null && AirLayer.IsMatch(layer));
        }

        /// <summary>A block on an air layer is a diffuser by name when its true name holds "diffuser", "linear" or "grill" (case-insensitive).</summary>
        internal static bool IsDiffuserName(string name)
        {
            if (string.IsNullOrEmpty(name))
                return false;
            foreach (string word in new[] { "diffuser", "linear", "grill" })
            {
                if (name.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            }

            return false;
        }

        private static UnitInfo ParseUnit(string name)
        {
            if (name == null)
                return null;
            name = name.Trim();
            Match m = FcuName.Match(name);
            if (m.Success)
            {
                double kw = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                return FcuDuctKw.Any(k => Math.Abs(k - kw) < 1e-6) ? new UnitInfo { Family = "FCU-DUCT", Model = name, Kw = kw } : null;
            }

            m = IuName.Match(name);
            if (m.Success)
                return new UnitInfo { Family = "IU-DUCT", Model = name, Kw = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) };
            m = IduName.Match(name);
            if (m.Success)
            {
                double btuh = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                return new UnitInfo { Family = "IDU", Model = name, Kw = Math.Round(btuh / 3412.14, 2), Btuh = (int)btuh };
            }

            return null;
        }

        private static bool Near(double[] a, double[] b, double tol)
        {
            return a[0] - tol <= b[2] && b[0] - tol <= a[2] && a[1] - tol <= b[3] && b[1] - tol <= a[3];
        }

        private static bool Inside(double[] point, double[] box, double tol)
        {
            return box[0] - tol <= point[0] && point[0] <= box[2] + tol && box[1] - tol <= point[1] && point[1] <= box[3] + tol;
        }

        private static double Distance(double[] point, double[] box)
        {
            double dx = Math.Max(Math.Max(box[0] - point[0], 0.0), point[0] - box[2]);
            double dy = Math.Max(Math.Max(box[1] - point[1], 0.0), point[1] - box[3]);
            return Math.Sqrt(dx * dx + dy * dy);
        }

        private static string Role(string layer)
        {
            string upper = layer.ToUpperInvariant();
            foreach (string word in new[] { "SUPPLY", "RETURN", "OUTSIDE", "EXHAUST", "FRESH" })
            {
                if (upper.Contains(word))
                    return word.ToLowerInvariant();
            }

            return "other";
        }

        private static double R1(double value)
        {
            return Math.Round(value, 1, MidpointRounding.ToEven);
        }

        // The local frame of a unit insert: origin at the insert point, X along the rotation, scale (mirror) divided out.
        private sealed class Frame
        {
            public readonly double[] Origin;
            public readonly double Rotation;
            public readonly double[] Scale;
            private readonly double _cos, _sin;

            public Frame(SampleEntity insert)
            {
                Origin = new[] { insert.X, insert.Y };
                Rotation = insert.Rotation;
                Scale = new[] { insert.ScaleX == 0 ? 1.0 : insert.ScaleX, insert.ScaleY == 0 ? 1.0 : insert.ScaleY };
                _cos = Math.Cos(Rotation * Math.PI / 180.0);
                _sin = Math.Sin(Rotation * Math.PI / 180.0);
            }

            public double[] ToLocal(double x, double y)
            {
                double dx = x - Origin[0], dy = y - Origin[1];
                return new[] { R1((dx * _cos + dy * _sin) / Scale[0]), R1((-dx * _sin + dy * _cos) / Scale[1]) };
            }

            public double[] Footprint(double[] box)
            {
                List<double[]> corners = new List<double[]>();
                foreach (double x in new[] { box[0], box[2] })
                {
                    foreach (double y in new[] { box[1], box[3] })
                        corners.Add(ToLocal(x, y));
                }

                return new[] { corners.Min(c => c[0]), corners.Min(c => c[1]), corners.Max(c => c[0]), corners.Max(c => c[1]) };
            }
        }

        /// <summary>Every sample assembly of the entities, as the structure unit_assemblies.json had.</summary>
        public static AssemblyFile Extract(IEnumerable<SampleEntity> entities)
        {
            List<KeyValuePair<SampleEntity, UnitInfo>> units = new List<KeyValuePair<SampleEntity, UnitInfo>>();
            List<Part> parts = new List<Part>();
            foreach (SampleEntity entity in entities)
            {
                if (entity.Box == null || entity.Box.Length != 4)
                    continue;
                string kind;
                bool named = false;
                if (entity.IsInsert)
                {
                    UnitInfo info = ParseUnit(entity.Name);
                    if (info != null)
                    {
                        units.Add(new KeyValuePair<SampleEntity, UnitInfo>(entity, info));
                        continue;
                    }

                    if (entity.Layer == null || !AirLayer.IsMatch(entity.Layer))
                        continue;
                    // by the definition's name (a dynamic block's reference name is an anonymous *U..): a rigid duct block (REC_ / Round D)
                    // is a duct, not a leaf, so the search goes on past it to the reducer, the VCD, the flexible duct and the diffuser
                    string name = string.IsNullOrEmpty(entity.TrueName) ? (entity.Name ?? "") : entity.TrueName;
                    kind = BoxName.IsMatch(name) ? "box"
                        : name.IndexOf("VCD", StringComparison.OrdinalIgnoreCase) >= 0 ? "vcd"
                        : name.StartsWith("REC_", StringComparison.OrdinalIgnoreCase) || name.StartsWith("Round D", StringComparison.OrdinalIgnoreCase) ? "duct"
                        : "diffuser";
                    named = kind == "diffuser" && IsDiffuserName(name);
                }
                else
                {
                    if (entity.Layer == null || !AirLayer.IsMatch(entity.Layer))
                        continue;
                    kind = "flex";
                }

                Part part = new Part { Entity = entity, Box = entity.Box, Kind = kind, Named = named };
                if (!entity.IsInsert)
                {
                    part.Points = entity.Points;
                    if (part.Points.Count < FlexMinVertices)
                        part.Kind = "duct";
                }

                parts.Add(part);
            }

            AssemblyFile file = new AssemblyFile { Version = 1, Assemblies = new List<AssemblySample>(), Warnings = new List<string>() };
            Dictionary<string, List<string>> claimed = new Dictionary<string, List<string>>();
            foreach (KeyValuePair<SampleEntity, UnitInfo> pair in units)
            {
                SampleEntity unit = pair.Key;
                UnitInfo info = pair.Value;
                foreach (Part part in parts)
                    part.Links = new HashSet<string>();
                List<Part> found = FindAssembly(unit.Box, parts);
                Frame frame = new Frame(unit);
                List<Part> ordered = found
                    .OrderBy(p => p.Kind, StringComparer.Ordinal)
                    .ThenBy(p => frame.ToLocal(p.Box[0], p.Box[1])[0])
                    .ThenBy(p => frame.ToLocal(p.Box[0], p.Box[1])[1])
                    .ToList();
                List<AssemblyPart> json = new List<AssemblyPart>();
                for (int i = 0; i < ordered.Count; i++)
                    json.Add(PartJson(ordered[i], frame, "p" + (i + 1).ToString(CultureInfo.InvariantCulture)));
                LinkFlexEnds(json, ordered);
                AssignCarriers(json, ordered);
                foreach (Part p in ordered)
                {
                    List<string> owners;
                    if (!claimed.TryGetValue(p.Entity.Handle, out owners))
                        claimed[p.Entity.Handle] = owners = new List<string>();
                    owners.Add(unit.Handle);
                }

                file.Assemblies.Add(new AssemblySample
                {
                    Family = info.Family,
                    Model = info.Model,
                    Kw = info.Kw,
                    Btuh = info.Btuh,
                    Unit = new AssemblyUnit
                    {
                        Handle = unit.Handle, Block = unit.Name, Layer = unit.Layer,
                        World = new[] { R1(frame.Origin[0]), R1(frame.Origin[1]) }, Rotation = frame.Rotation, Scale = frame.Scale,
                        Footprint = frame.Footprint(unit.Box)
                    },
                    SupplyCount = json.Count(p => p.Kind == "diffuser" && p.Role == "supply"),
                    ReturnCount = json.Count(p => p.Kind == "diffuser" && p.Role == "return"),
                    HasVcd = json.Any(p => p.Kind == "vcd"),
                    HasOutsideAir = json.Any(p => p.Role == "outside"),
                    Parts = json
                });
            }

            foreach (KeyValuePair<string, List<string>> pair in claimed)
            {
                if (pair.Value.Count > 1)
                    file.Warnings.Add("part " + pair.Key + " is reached from several units (" + string.Join(", ", pair.Value) + "): check the template");
            }

            AssignVariants(file.Assemblies);
            return file;
        }

        // Breadth-first over touching bounding boxes. A diffuser is a leaf (it is claimed by a flexible duct whose end lies in it, or
        // by a box / VCD / duct outline touching it, and never searches further, because its long bounding box would reach the next
        // assembly).
        private static List<Part> FindAssembly(double[] unitBox, List<Part> parts)
        {
            List<Part> near = parts.Where(p => Near(p.Box, unitBox, MaxDistance)).ToList();
            List<Part> found = new List<Part>();
            Queue<KeyValuePair<double[], Part>> queue = new Queue<KeyValuePair<double[], Part>>();
            queue.Enqueue(new KeyValuePair<double[], Part>(unitBox, null));
            HashSet<string> seen = new HashSet<string>();
            while (queue.Count > 0)
            {
                KeyValuePair<double[], Part> item = queue.Dequeue();
                double[] box = item.Key;
                Part source = item.Value;
                foreach (Part part in near)
                {
                    string handle = part.Entity.Handle;
                    if (source != null && handle == source.Entity.Handle)
                        continue;
                    if (!Near(box, part.Box, ConnectTol))
                        continue;
                    if (part.Kind == "diffuser")
                    {
                        // a diffuser recognised by name: from any part already found (also the body of a flexible duct), from the unit never;
                        // any other one (louver, FD, silencer, ...): from a flexible duct only when its end lies in it, from the unit never
                        if (part.Named)
                        {
                            if (source == null)
                                continue;
                        }
                        else if (source == null || (source.Kind == "flex" && !EndpointHits(source, part, ConnectTol)))
                            continue;
                    }

                    if (source != null)
                    {
                        part.Links.Add(source.Entity.Handle);
                        source.Links.Add(handle);
                    }

                    if (!seen.Add(handle))
                        continue;
                    found.Add(part);
                    if (part.Kind != "diffuser")
                        queue.Enqueue(new KeyValuePair<double[], Part>(part.Box, part));
                }
            }

            return found;
        }

        private static bool EndpointHits(Part part, Part other, double tol)
        {
            return part.Points.Count > 0 && (Inside(part.Points[0], other.Box, tol) || Inside(part.Points[part.Points.Count - 1], other.Box, tol));
        }

        private static AssemblyPart PartJson(Part part, Frame frame, string id)
        {
            SampleEntity e = part.Entity;
            AssemblyPart item = new AssemblyPart { Id = id, Handle = e.Handle, Kind = part.Kind, Role = Role(e.Layer ?? ""), Layer = e.Layer, Footprint = frame.Footprint(part.Box) };
            if (e.IsInsert)
            {
                item.Block = e.Name;
                item.TrueName = string.IsNullOrEmpty(e.TrueName) ? e.Name : e.TrueName;
                item.Offset = frame.ToLocal(e.X, e.Y);
                double rel = (e.Rotation - frame.Rotation) % 360.0;
                if (rel < 0)
                    rel += 360.0;
                item.Rotation = Math.Round(rel, 3);
                item.Scale = new[] { Math.Round(e.ScaleX / frame.Scale[0], 4), Math.Round(e.ScaleY / frame.Scale[1], 4) };
                Match rec = RecName.Match(item.TrueName ?? "");
                if (rec.Success && e.LengthMm > 0)
                {
                    // a REC_ duct block: the extents hold fixed invisible helper polylines; the drawn duct is W wide and Distance3 long from the base point
                    item.LengthMm = e.LengthMm;
                    double w = double.Parse(rec.Groups[1].Value, CultureInfo.InvariantCulture) / 2;
                    double a = rel * Math.PI / 180.0, c = Math.Cos(a), sn = Math.Sin(a), fx = frame.Scale[0] < 0 ? -1.0 : 1.0;
                    List<double[]> corners = new List<double[]>();
                    foreach (double bx in new[] { 0.0, e.LengthMm })
                    {
                        foreach (double by in new[] { -w, w })
                        {
                            double px = bx * item.Scale[0], py = by * item.Scale[1];
                            corners.Add(new[] { item.Offset[0] + fx * (px * c - py * sn), item.Offset[1] + px * sn + py * c });
                        }
                    }

                    item.Footprint = new[] { R1(corners.Min(q => q[0])), R1(corners.Min(q => q[1])), R1(corners.Max(q => q[0])), R1(corners.Max(q => q[1])) };
                }
            }
            else
            {
                item.Vertices = part.Points.Select(p => frame.ToLocal(p[0], p[1])).ToList();
                item.Closed = e.Closed;
                if (part.Points.Any(p => Math.Abs(p[2]) > 1e-9))
                    item.Bulges = part.Points.Select(p => Math.Round(p[2], 6)).ToArray();
                double[] a = part.Points[0], b = part.Points[part.Points.Count - 1];
                item.ChordMm = Math.Round(Math.Sqrt((a[0] - b[0]) * (a[0] - b[0]) + (a[1] - b[1]) * (a[1] - b[1])), 1);
            }

            return item;
        }

        // Fills `Start` / `End` of each flexible duct: the id of the part around its first / last vertex (a diffuser at the end away
        // from the box / VCD).
        private static void LinkFlexEnds(List<AssemblyPart> json, List<Part> found)
        {
            Dictionary<string, AssemblyPart> byHandle = json.ToDictionary(p => p.Handle);
            Dictionary<string, Part> parts = found.ToDictionary(p => p.Entity.Handle);
            Dictionary<string, int> order = new Dictionary<string, int> { { "diffuser", 0 }, { "vcd", 1 }, { "box", 2 }, { "flex", 3 }, { "duct", 4 } };
            foreach (Part part in found)
            {
                if (part.Kind != "flex")
                    continue;
                AssemblyPart record = byHandle[part.Entity.Handle];
                double[][] ends = { part.Points[0], part.Points[part.Points.Count - 1] };
                List<Part> others = part.Links.Where(h => parts.ContainsKey(h) && parts[h].Kind != "flex").Select(h => parts[h]).ToList();
                List<Part>[] plain = new List<Part>[2];
                List<Part>[] diffs = new List<Part>[2];
                double[] plainDistance = new double[2];
                for (int k = 0; k < 2; k++)
                {
                    double[] pt = ends[k];
                    plain[k] = others.Where(o => o.Kind != "diffuser" && Distance(pt, o.Box) <= FlexEndTol)
                        .OrderBy(o => Distance(pt, o.Box)).ThenBy(o => order[o.Kind]).ThenBy(o => o.Entity.Handle, StringComparer.Ordinal).ToList();
                    diffs[k] = others.Where(o => o.Kind == "diffuser" && Inside(pt, o.Box, ConnectTol))
                        .OrderBy(o => Distance(pt, o.Box)).ThenBy(o => o.Entity.Handle, StringComparer.Ordinal).ToList();
                    plainDistance[k] = plain[k].Count > 0 ? Distance(pt, plain[k][0].Box) : 1e9;
                }

                // the end nearer to a box / VCD is the source side; a diffuser belongs to the other end (its bounding box is large and
                // may also cover the source end)
                int source = plainDistance[1] < plainDistance[0] ? 1 : 0;
                for (int k = 0; k < 2; k++)
                {
                    string id = null;
                    if (k != source && diffs[k].Count > 0)
                        id = byHandle[diffs[k][0].Entity.Handle].Id;
                    else if (plain[k].Count > 0)
                        id = byHandle[plain[k][0].Entity.Handle].Id;
                    else if (diffs[k].Count > 0)
                        id = byHandle[diffs[k][0].Entity.Handle].Id;
                    if (k == 0)
                        record.Start = id;
                    else
                        record.End = id;
                }
            }
        }

        // A diffuser recognised by name that touches a rigid duct (REC_ block footprint or duct outline of its side) and is not the end of a flexible
        // duct is carried by the nearest such duct (`On`).
        private static void AssignCarriers(List<AssemblyPart> json, List<Part> found)
        {
            Dictionary<string, AssemblyPart> byHandle = json.ToDictionary(p => p.Handle);
            HashSet<string> flexEnds = new HashSet<string>(json.Where(p => p.Kind == "flex").SelectMany(p => new[] { p.Start, p.End }).Where(id => id != null));
            foreach (Part part in found.Where(p => p.Kind == "diffuser" && p.Named))
            {
                AssemblyPart diffuser = byHandle[part.Entity.Handle];
                if (flexEnds.Contains(diffuser.Id))
                    continue;
                AssemblyPart carrier = json.Where(d => d.Kind == "duct" && d.Role == diffuser.Role && FootprintsTouch(d.Footprint, diffuser.Footprint, ConnectTol))
                    .OrderBy(d => FootprintGap(d.Footprint, diffuser.Footprint)).ThenBy(d => d.Id, StringComparer.Ordinal).FirstOrDefault();
                if (carrier != null)
                    diffuser.On = carrier.Id;
            }
        }

        private static bool FootprintsTouch(double[] a, double[] b, double tol)
        {
            return Near(a, b, tol);
        }

        private static double FootprintGap(double[] a, double[] b)
        {
            double dx = Math.Max(Math.Max(a[0] - b[2], b[0] - a[2]), 0.0), dy = Math.Max(Math.Max(a[1] - b[3], b[1] - a[3]), 0.0);
            return Math.Sqrt(dx * dx + dy * dy);
        }

        // Variant id = the number of supply diffusers; the second and later sample of one model with the same number get a letter
        // (`2`, `2b`, `2c`), the sample drawn farthest to the right (largest world X) first.
        private static void AssignVariants(List<AssemblySample> assemblies)
        {
            foreach (IGrouping<string, AssemblySample> group in assemblies.GroupBy(a => a.Family + "\n" + a.Model + "\n" + a.SupplyCount.ToString(CultureInfo.InvariantCulture)).ToList())
            {
                List<AssemblySample> items = group.OrderByDescending(a => a.Unit.World[0]).ToList();
                for (int i = 0; i < items.Count; i++)
                    items[i].Variant = items[i].SupplyCount.ToString(CultureInfo.InvariantCulture) + (i == 0 ? "" : ((char)('a' + i)).ToString());
            }

            List<AssemblySample> sorted = assemblies.OrderBy(a => a.Family, StringComparer.Ordinal).ThenBy(a => a.Kw).ThenBy(a => a.Variant, StringComparer.Ordinal).ToList();
            assemblies.Clear();
            assemblies.AddRange(sorted);
        }
    }

    /// <summary>What the user (or the AI) asked for when moving a placed unit with its assembly (unit-families plan U5, tool move_unit).</summary>
    public sealed class UnitMoveRequest
    {
        public const string ModePoint = "point";
        public const string ModeWall = "wall";

        /// <summary>point (the insertion point of the unit goes to X, Y) or wall (the assembly goes against a side of the room).</summary>
        public string Mode = ModePoint;
        public double X;
        public double Y;

        /// <summary>north, south, east or west: a side of the bounding box of the room (Y up).</summary>
        public string Wall;

        /// <summary>wall mode: the distance from that side to the nearest edge of the unit with its parts (mm, not negative).</summary>
        public double OffsetMm;

        /// <summary>The block rotation the unit ends with, in degrees (null: it keeps its rotation).</summary>
        public double? RotationDeg;
    }

    /// <summary>The motion that results: a rotation about the insertion point of the unit, then a translation.</summary>
    public sealed class UnitMovePlan
    {
        public bool Ok;
        public string Error;
        public double Dx;
        public double Dy;
        public double RotateRad;

        /// <summary>The pivot of the rotation (the insertion point of the unit before the move).</summary>
        public double PivotX;
        public double PivotY;

        /// <summary>minX, minY, maxX, maxY of the unit with its parts after the move.</summary>
        public double[] Box;
    }

    /// <summary>One drawn part of the assembly of a unit (a template copy tagged HVACAI_UNITPART): its kind, id and extents or flexible duct vertices.</summary>
    public sealed class DrawnPart
    {
        public string Kind;
        public string Id;
        public string TrueName;

        /// <summary>minX, minY, maxX, maxY.</summary>
        public double[] Box;

        /// <summary>Flexible ducts: the vertices (x, y); the first and last give the length.</summary>
        public double[][] Vertices;
    }

    /// <summary>
    /// Moves a placed or drafted unit together with its assembly (unit-families plan U5). The assembly is moved rigidly, so the sample, the variant
    /// and the flexible duct lengths stay as they were; the checks of <see cref="AssemblyChecks"/> run again on the drawn parts (extents as footprints)
    /// and only what is NEW against the position before is reported, as an overlap the template draws itself is not a problem of the move.
    /// </summary>
    public static class UnitMoveCore
    {
        public static readonly string[] Walls = { "north", "south", "east", "west" };

        public static UnitMovePlan Plan(UnitMoveRequest request, double unitX, double unitY, double unitRotationDeg, double[] box, double[][] room)
        {
            UnitMovePlan plan = new UnitMovePlan { PivotX = unitX, PivotY = unitY };
            if (request.RotationDeg.HasValue)
            {
                double delta = request.RotationDeg.Value - unitRotationDeg;
                delta -= 360.0 * Math.Floor((delta + 180.0) / 360.0);
                plan.RotateRad = delta * Math.PI / 180.0;
            }

            double[] turned = Rotated(box, unitX, unitY, plan.RotateRad);
            if (request.Mode == UnitMoveRequest.ModePoint)
            {
                plan.Dx = request.X - unitX;
                plan.Dy = request.Y - unitY;
            }
            else if (request.Mode == UnitMoveRequest.ModeWall)
            {
                if (room == null || room.Length < 3)
                {
                    plan.Error = "the room outline of the unit was not found, so there is no wall to put it against.";
                    return plan;
                }

                double minX = room.Min(p => p[0]), maxX = room.Max(p => p[0]), minY = room.Min(p => p[1]), maxY = room.Max(p => p[1]);
                string wall = (request.Wall ?? "").ToLowerInvariant();
                if (wall == "north")
                    plan.Dy = maxY - request.OffsetMm - turned[3];
                else if (wall == "south")
                    plan.Dy = minY + request.OffsetMm - turned[1];
                else if (wall == "east")
                    plan.Dx = maxX - request.OffsetMm - turned[2];
                else if (wall == "west")
                    plan.Dx = minX + request.OffsetMm - turned[0];
                else
                {
                    plan.Error = "wall must be north, south, east or west.";
                    return plan;
                }
            }
            else
            {
                plan.Error = "unknown move mode " + request.Mode;
                return plan;
            }

            plan.Box = new[] { turned[0] + plan.Dx, turned[1] + plan.Dy, turned[2] + plan.Dx, turned[3] + plan.Dy };
            plan.Ok = true;
            return plan;
        }

        /// <summary>A box (minX, minY, maxX, maxY) turned about a pivot: the box of its four turned corners (exact for multiples of 90 degrees).</summary>
        public static double[] Rotated(double[] box, double pivotX, double pivotY, double angleRad)
        {
            if (Math.Abs(angleRad) < 1e-12)
                return new[] { box[0], box[1], box[2], box[3] };
            double c = Math.Cos(angleRad), s = Math.Sin(angleRad);
            double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
            foreach (double[] p in new[] { new[] { box[0], box[1] }, new[] { box[2], box[1] }, new[] { box[2], box[3] }, new[] { box[0], box[3] } })
            {
                double[] q = Turn(p, pivotX, pivotY, c, s);
                minX = Math.Min(minX, q[0]); maxX = Math.Max(maxX, q[0]);
                minY = Math.Min(minY, q[1]); maxY = Math.Max(maxY, q[1]);
            }

            return new[] { minX, minY, maxX, maxY };
        }

        private static double[] Turn(double[] p, double pivotX, double pivotY, double c, double s)
        {
            double x = p[0] - pivotX, y = p[1] - pivotY;
            return new[] { pivotX + x * c - y * s, pivotY + x * s + y * c };
        }

        public static double[] Moved(double[] box, UnitMovePlan plan)
        {
            double[] turned = Rotated(box, plan.PivotX, plan.PivotY, plan.RotateRad);
            return new[] { turned[0] + plan.Dx, turned[1] + plan.Dy, turned[2] + plan.Dx, turned[3] + plan.Dy };
        }

        public static DrawnPart Moved(DrawnPart part, UnitMovePlan plan)
        {
            double c = Math.Cos(plan.RotateRad), s = Math.Sin(plan.RotateRad);
            DrawnPart moved = new DrawnPart { Kind = part.Kind, Id = part.Id, TrueName = part.TrueName, Box = Moved(part.Box, plan) };
            if (part.Vertices != null)
            {
                moved.Vertices = part.Vertices.Select(v =>
                {
                    double[] q = Turn(v, plan.PivotX, plan.PivotY, c, s);
                    return new[] { q[0] + plan.Dx, q[1] + plan.Dy };
                }).ToArray();
            }

            return moved;
        }

        /// <summary>The checks of U4b on drawn parts: flexible ducts over the maximum, diffusers outside the room, parts crossing the boundary, overlaps.</summary>
        public static List<string> Checks(IList<DrawnPart> parts, double[] unitBox, double[][] room, double maxFlexMm)
        {
            PlacedAssembly placed = new PlacedAssembly { UnitCorners = Corners(unitBox) };
            foreach (DrawnPart part in parts)
            {
                placed.Parts.Add(new PlacedPart
                {
                    Source = new AssemblyPart { Id = part.Id, Kind = part.Kind, TrueName = part.TrueName },
                    Corners = Corners(part.Box),
                    Vertices = part.Vertices
                });
            }

            return AssemblyChecks.Run(placed, room, maxFlexMm);
        }

        /// <summary>The warnings the move adds: those of the moved parts that the parts as they stand do not already have.</summary>
        public static List<string> NewWarnings(IList<DrawnPart> parts, double[] unitBox, double[][] room, double maxFlexMm, UnitMovePlan plan)
        {
            List<string> before = Checks(parts, unitBox, room, maxFlexMm);
            List<string> after = Checks(parts.Select(p => Moved(p, plan)).ToList(), Moved(unitBox, plan), room, maxFlexMm);
            return after.Where(w => !before.Contains(w)).ToList();
        }

        /// <summary>
        /// keep_diffusers (plan P3): the warnings a move adds when each part moves by its own displacement (<paramref name="shifts"/> by part id,
        /// <see cref="UnitMoveStretch.Shift"/>; a part not listed moves with the unit by dx, dy). No rotation.
        /// </summary>
        public static List<string> NewWarnings(IList<DrawnPart> parts, double[] unitBox, double[][] room, double maxFlexMm, double dx, double dy,
            IDictionary<string, double[]> shifts)
        {
            List<string> before = Checks(parts, unitBox, room, maxFlexMm);
            List<string> after = Checks(parts.Select(p => MovedBy(p, ShiftOf(p, dx, dy, shifts))).ToList(),
                new[] { unitBox[0] + dx, unitBox[1] + dy, unitBox[2] + dx, unitBox[3] + dy }, room, maxFlexMm);
            return after.Where(w => !before.Contains(w)).ToList();
        }

        /// <summary>The displacement of a drawn part under <paramref name="shifts"/> (by part id), else (dx, dy).</summary>
        public static double[] ShiftOf(DrawnPart part, double dx, double dy, IDictionary<string, double[]> shifts)
        {
            double[] shift;
            return shifts != null && part.Id != null && shifts.TryGetValue(part.Id, out shift) ? shift : new[] { dx, dy };
        }

        public static DrawnPart MovedBy(DrawnPart part, double[] shift)
        {
            return new DrawnPart
            {
                Kind = part.Kind, Id = part.Id, TrueName = part.TrueName,
                Box = new[] { part.Box[0] + shift[0], part.Box[1] + shift[1], part.Box[2] + shift[0], part.Box[3] + shift[1] },
                Vertices = part.Vertices == null ? null : part.Vertices.Select(v => new[] { v[0] + shift[0], v[1] + shift[1] }).ToArray()
            };
        }

        private static double[][] Corners(double[] box)
        {
            return new[]
            {
                new[] { box[0], box[1] }, new[] { box[2], box[1] }, new[] { box[2], box[3] }, new[] { box[0], box[3] }
            };
        }
    }

    /// <summary>One REC_ duct block of a drawn assembly lengthened by reconnect_flex (plan P3): its new Distance3 and the parts its far end carries.</summary>
    public sealed class DuctStretch
    {
        public string DuctId;

        /// <summary>The new Distance3 of the block, mm.</summary>
        public double LengthMm;
        public double AddedMm;

        /// <summary>The world displacement of the carried parts (along the duct, away from the unit).</summary>
        public double Dx;
        public double Dy;

        /// <summary>The part ids carried with the far end (VCDs, branch outlines, boxes, ducts beyond it, flexible ducts; not the moved diffusers).</summary>
        public List<string> Carried = new List<string>();
    }

    /// <summary>
    /// move_unit with keep_diffusers (plan P3, user answer 05/12): how each part of a drawn assembly moves when the unit moves by (dx, dy) but its
    /// supply diffusers stay. Parts not in <see cref="Shift"/> move with the unit.
    /// </summary>
    public sealed class UnitMoveStretch
    {
        /// <summary>The displacement {dx, dy} of each drawn part, by part id (the kept diffusers: 0, 0).</summary>
        public Dictionary<string, double[]> Shift = new Dictionary<string, double[]>(StringComparer.OrdinalIgnoreCase);

        /// <summary>The supply diffusers that stay where they are.</summary>
        public List<string> Kept = new List<string>();

        /// <summary>The REC_ duct between the unit and the kept parts (null: the sample has no straight one), its new Distance3 and the change.</summary>
        public string DuctId;
        public double LengthMm;
        public double ChangeMm;

        /// <summary>True when the duct would have been shorter than <see cref="AssemblyFit.MinRigidMm"/>: it stops there and the parts past it move on.</summary>
        public bool AtMinimum;
    }

    /// <summary>
    /// reconnect_flex after the user (or the AI) moved diffusers further from their unit (plan P3 (b) of docs/AI_EDIT_FLEX_PLAN.md, answer 9:
    /// rigid duct first, then the flexible duct). For each straight REC_ duct block of the drawn assembly, nearest the unit first, the flexible
    /// ducts that start beyond it (<see cref="AssemblyFit.Downstream"/>) and end at a diffuser are measured: how far each diffuser now stands,
    /// along the duct, beyond the end of its flexible duct as drawn. The duct is lengthened by the smallest of these gains (all its diffusers
    /// moved at least that far; a diffuser left where it was gives 0 and nothing is lengthened), and what its far end carries moves with it;
    /// the flexible ducts are then drawn again between their ends (<see cref="FlexDuctCore.Reconnect"/>) and take the rest. A diffuser moved
    /// closer changes no rigid duct.
    /// </summary>
    public static class AssemblyStretch
    {
        private const double Tol = AssemblyChecks.Tolerance;

        /// <param name="sample">The assembly the unit was placed with (part ids, which part ends each flexible duct).</param>
        /// <param name="drawn">The world pose of each drawn insert part, by part id.</param>
        /// <param name="ductLengths">The drawn Distance3 of the REC_ duct blocks, by part id.</param>
        /// <param name="polylines">The drawn vertices {x, y} of the polyline parts (flexible ducts, duct outlines), by part id.</param>
        public static List<DuctStretch> ForMovedEnds(AssemblySample sample, IDictionary<string, PartPose> drawn, IDictionary<string, double> ductLengths,
            IDictionary<string, IList<double[]>> polylines)
        {
            List<DuctStretch> result = new List<DuctStretch>();
            if (sample == null || drawn == null || ductLengths == null || polylines == null)
                return result;
            Dictionary<string, PartPose> poses = new Dictionary<string, PartPose>(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, PartPose> pair in drawn)
                poses[pair.Key] = pair.Value;
            Dictionary<string, List<double[]>> vertices = new Dictionary<string, List<double[]>>(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, IList<double[]>> pair in polylines)
            {
                if (pair.Value != null)
                    vertices[pair.Key] = pair.Value.Select(v => new[] { v[0], v[1] }).ToList();
            }

            double length;
            List<AssemblyPart> ducts = sample.Parts
                .Where(p => (p.Role == "supply" || p.Role == "return") && AssemblyFit.IsStraightRec(p, Sign(p)) && poses.ContainsKey(p.Id)
                            && ductLengths.TryGetValue(p.Id, out length) && length > 0)
                .OrderBy(p => AssemblyFit.Lo(p, Sign(p)))
                .ToList();
            foreach (AssemblyPart duct in ducts)
            {
                double s = Sign(duct);
                PartPose pose = poses[duct.Id];
                double angle = pose.Rotation + (pose.ScaleX < 0 ? Math.PI : 0);
                double ux = Math.Cos(angle), uy = Math.Sin(angle);
                List<AssemblyPart> flexes = new List<AssemblyPart>();
                foreach (AssemblyPart flex in sample.Parts.Where(p => p.Kind == "flex" && p.Vertices != null && vertices.ContainsKey(p.Id)))
                {
                    AssemblyPart start = sample.Part(flex.Start), end = sample.Part(flex.End);
                    if (start != null && end != null && end.Kind == "diffuser" && end.IsInsert && poses.ContainsKey(end.Id) && AssemblyFit.Downstream(sample, duct, start, s))
                        flexes.Add(flex);
                }

                if (flexes.Count == 0)
                    continue;
                double gain = double.MaxValue;
                foreach (AssemblyPart flex in flexes)
                {
                    AssemblyPart end = sample.Part(flex.End);
                    FlexEnds own = FlexDuctCore.EndsOf(flex.Vertices), now = FlexDuctCore.EndsOf(vertices[flex.Id]);
                    if (own == null || now == null)
                    {
                        gain = 0;
                        break;
                    }

                    // where the diffuser asks the duct to end now, against where the drawn duct ends
                    FlexEnds wanted = FlexDuctCore.Carry(own, null, null, PartPose.OfSample(end), poses[end.Id]);
                    gain = Math.Min(gain, (wanted.End[0] - now.End[0]) * ux + (wanted.End[1] - now.End[1]) * uy);
                }

                if (!(gain > Tol) || gain == double.MaxValue)
                    continue;
                HashSet<string> moved = new HashSet<string>(flexes.Select(f => f.End), StringComparer.OrdinalIgnoreCase);
                DuctStretch stretch = new DuctStretch
                {
                    DuctId = duct.Id, AddedMm = gain, LengthMm = ductLengths[duct.Id] + gain, Dx = gain * ux, Dy = gain * uy
                };
                foreach (AssemblyPart part in sample.Parts.Where(p => AssemblyFit.Downstream(sample, duct, p, s) && !moved.Contains(p.Id)))
                {
                    PartPose at;
                    List<double[]> points;
                    if (poses.TryGetValue(part.Id, out at))
                        poses[part.Id] = new PartPose(at.X + stretch.Dx, at.Y + stretch.Dy, at.Rotation, at.ScaleX, at.ScaleY);
                    else if (vertices.TryGetValue(part.Id, out points))
                    {
                        foreach (double[] v in points)
                        {
                            v[0] += stretch.Dx;
                            v[1] += stretch.Dy;
                        }
                    }
                    else
                        continue;
                    stretch.Carried.Add(part.Id);
                }

                result.Add(stretch);
            }

            return result;
        }

        /// <summary>
        /// move_unit keep_diffusers (plan P3): the unit moves by (dx, dy) without turning, its supply diffusers stay. The straight REC_ duct of the
        /// supply side nearest the unit takes the move along it: it gets longer when the unit moves away, shorter (not below
        /// <see cref="AssemblyFit.MinRigidMm"/>) when it moves closer; its start moves with the unit, its far end only sideways (and on along it when
        /// the duct stops at its minimum), and the parts past it (<see cref="AssemblyFit.Downstream"/>: VCDs, branch outlines, ducts beyond, other
        /// diffusers' flexes) move with that far end. Without such a duct everything but the supply diffusers moves with the unit. A flexible duct
        /// moves with its start part; the caller then draws the flexes again between their ends (<see cref="FlexDuctCore.Reconnect"/>), so they take
        /// the rest (rigid duct first, answer 9).
        /// </summary>
        /// <param name="drawnIds">The part ids of the drawn assembly (inserts and polylines).</param>
        public static UnitMoveStretch ForUnitMove(AssemblySample sample, IDictionary<string, PartPose> drawn, IDictionary<string, double> ductLengths,
            IEnumerable<string> drawnIds, double dx, double dy)
        {
            UnitMoveStretch result = new UnitMoveStretch();
            if (sample == null || drawnIds == null)
                return result;
            double[] withUnit = { dx, dy };
            double[] endShift = withUnit;
            AssemblyPart duct = null;
            double length = 0;
            if (drawn != null && ductLengths != null)
            {
                duct = sample.Parts
                    .Where(p => p.Role == "supply" && AssemblyFit.IsStraightRec(p, 1) && drawn.ContainsKey(p.Id) && ductLengths.TryGetValue(p.Id, out length) && length > 0)
                    .OrderBy(p => AssemblyFit.Lo(p, 1))
                    .FirstOrDefault();
            }

            if (duct != null)
            {
                length = ductLengths[duct.Id];
                PartPose pose = drawn[duct.Id];
                double angle = pose.Rotation + (pose.ScaleX < 0 ? Math.PI : 0);
                double ux = Math.Cos(angle), uy = Math.Sin(angle);
                double along = dx * ux + dy * uy;            // > 0: the unit moves toward its diffusers
                double wanted = length - along;
                double next = Math.Max(AssemblyFit.MinRigidMm, wanted);
                result.DuctId = duct.Id;
                result.LengthMm = next;
                result.ChangeMm = next - length;
                result.AtMinimum = wanted < AssemblyFit.MinRigidMm;
                endShift = new[] { dx + (next - length) * ux, dy + (next - length) * uy };
            }

            HashSet<string> ids = new HashSet<string>(drawnIds, StringComparer.OrdinalIgnoreCase);
            foreach (AssemblyPart part in sample.Parts.Where(p => ids.Contains(p.Id) && p.Kind != "flex"))
            {
                if (part.Kind == "diffuser" && part.Role == "supply" && part.On == null)
                {
                    result.Kept.Add(part.Id);
                    result.Shift[part.Id] = new[] { 0.0, 0.0 };
                }
                else
                {
                    // a diffuser carried by a rigid duct (AssemblyPart.On) stays on its duct: it follows the duct's far end (which stays along the
                    // duct, only the sideways part of the move reaches it), so it is not detached from the duct
                    double[] shift = (double[])(duct != null && AssemblyFit.Downstream(sample, duct, part, 1) ? endShift : withUnit).Clone();
                    result.Shift[part.Id] = shift;
                    if (part.Kind == "diffuser" && part.Role == "supply" && Math.Abs(shift[0]) < 1e-6 && Math.Abs(shift[1]) < 1e-6)
                        result.Kept.Add(part.Id);
                }
            }

            foreach (AssemblyPart flex in sample.Parts.Where(p => ids.Contains(p.Id) && p.Kind == "flex"))
            {
                double[] start;
                result.Shift[flex.Id] = (double[])(flex.Start != null && result.Shift.TryGetValue(flex.Start, out start) ? start : withUnit).Clone();
            }

            return result;
        }

        private static double Sign(AssemblyPart part)
        {
            return part.Role == "supply" ? 1 : -1;
        }
    }
}
