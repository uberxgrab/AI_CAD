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
        /// REC_ duct blocks only: the drawn length of the visible duct outline (the dynamic parameter Distance3 along the block's X axis;
        /// 0 when it was not read). The footprint of such a part is that outline, not the block's extents with its invisible helpers.
        /// </summary>
        [DataMember(Name = "length_mm")] public double LengthMm;

        /// <summary>How much <see cref="AssemblyFit"/> shortened the length of a REC_ duct block (the writer sets Distance3 to <see cref="LengthMm"/> when above 0).</summary>
        public double CutMm;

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
    }

    [DataContract]
    public sealed class ProfileFile
    {
        [DataMember(Name = "version")] public int Version;
        [DataMember(Name = "max_flex_mm")] public double MaxFlexMm;
        [DataMember(Name = "profiles")] public Dictionary<string, RoomAssemblyProfile> Profiles;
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

        public double MaxFlex
        {
            get { return Profiles.MaxFlexMm > 0 ? Math.Min(Profiles.MaxFlexMm, MaxFlexMm) : MaxFlexMm; }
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
                double target = want;
                if (target > maxFlexMm)
                {
                    if (warned.Add(want))
                        warnings.Add("Ống mềm " + Mm(want) + " mm vượt giới hạn " + Mm(maxFlexMm) + " mm: dùng " + Mm(maxFlexMm) + " mm.");
                    target = maxFlexMm;
                }
                else if (target < AssemblyLibrary.MinFlexMm)
                {
                    if (warned.Add(want))
                        warnings.Add("Ống mềm " + Mm(want) + " mm quá ngắn: dùng " + Mm(AssemblyLibrary.MinFlexMm) + " mm.");
                    target = AssemblyLibrary.MinFlexMm;
                }

                List<double[]> v = vertices[flex.Id];
                double[] first = v[0], last = v[v.Count - 1];
                double cx = last[0] - first[0], cy = last[1] - first[1];
                double length = Math.Sqrt(cx * cx + cy * cy);
                if (length < 1e-6)
                    continue;
                double ux = cx / length, uy = cy / length;
                double delta = target - length;
                FlexEnds ends = FlexDuctCore.EndsOf(v);
                if (ends != null)
                {
                    // the zigzag symbol drawn again from its first rung to its last rung moved with the diffuser: the chord is the target
                    ends.End = new[] { ends.End[0] + delta * ux, ends.End[1] + delta * uy };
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
                        p[0] += delta * t * ux;
                        p[1] += delta * t * uy;
                    }
                }

                // grow the footprint of the flexible duct over its stretch
                double minX = v.Min(p => p[0]), maxX = v.Max(p => p[0]), minY = v.Min(p => p[1]), maxY = v.Max(p => p[1]);
                double[] old = flex.Footprint;
                footprints[flex.Id] = Rectangle(new[] { Math.Min(old[0], minX), Math.Min(old[1], minY), Math.Max(old[2], maxX), Math.Max(old[3], maxY) });

                if (moved.Add(end.Id))
                {
                    offsets[end.Id][0] += delta * ux;
                    offsets[end.Id][1] += delta * uy;
                    foreach (double[] c in footprints[end.Id])
                    {
                        c[0] += delta * ux;
                        c[1] += delta * uy;
                    }
                }
            }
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
    /// <see cref="MinRigidMm"/> each; everything beyond a cut moves toward the unit), 2) when that side has a reducer (a tapered duct
    /// outline between the unit and the duct) the box is dropped and the reducer joins the unit, 3) only last the flexible ducts of that
    /// side are shortened (down to <see cref="AssemblyLibrary.MinFlexMm"/>, never above the profile length). Supply first, then return.
    /// What still does not fit stays as the shortest arrangement, with a warning in Vietnamese (the checks of <see cref="AssemblyChecks"/>
    /// report the parts left outside).
    /// </summary>
    public static class AssemblyFit
    {
        /// <summary>The shortest a rigid duct part is made, mm.</summary>
        public const double MinRigidMm = 200;

        private const double Tol = AssemblyChecks.Tolerance;

        public static PlacedAssembly Place(AssemblySample sample, double x, double y, double rotation, bool mirror, double flexMm,
            double maxFlexMm, double[][] room)
        {
            Dictionary<string, double> flexBy = null;
            PlacedAssembly placed = AssemblyPlacer.Place(sample, x, y, rotation, mirror, flexMm, maxFlexMm);
            if (room == null || room.Length < 3)
                return placed;
            AssemblySample work = sample;
            List<string> notes = new List<string>();
            foreach (string role in new[] { "supply", "return" })
            {
                double excess = Excess(placed, room, role, rotation);
                if (excess <= Tol)
                    continue;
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
                    last = Math.Max(AssemblyLibrary.MinFlexMm, current - excess);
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

            placed.Warnings.AddRange(notes);
            return placed;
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

        private static double Lo(AssemblyPart p, double s)
        {
            return s > 0 ? p.Footprint[1] : -p.Footprint[3];
        }

        private static double Hi(AssemblyPart p, double s)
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
        private static double RigidCapacity(AssemblyPart p, double s)
        {
            if (p.IsInsert)
            {
                if (p.LengthMm <= 0 || p.TrueName == null || !p.TrueName.StartsWith("REC_", StringComparison.OrdinalIgnoreCase))
                    return 0;
                // the duct grows along the block's X axis: it must point along the flow
                double rel = p.Rotation * Math.PI / 180.0;
                double along = Math.Sin(rel) * s;
                if (along < 0.99)
                    return 0;
                return Math.Max(0, p.LengthMm - MinRigidMm);
            }

            if (p.Kind != "duct" || !p.Closed || p.Vertices.Count < 4 || IsTaper(p, s))
                return 0;
            return Math.Max(0, Hi(p, s) - Lo(p, s) - MinRigidMm);
        }

        private static double TrimRigid(AssemblySample work, string role, double need)
        {
            double s = role == "supply" ? 1 : -1;
            double total = 0;
            for (int guard = 0; guard < 8 && need - total > Tol; guard++)
            {
                AssemblyPart part = work.Parts.Where(p => p.Role == role && RigidCapacity(p, s) > 0).OrderByDescending(p => Hi(p, s)).FirstOrDefault();
                if (part == null)
                    break;
                double c = Math.Min(RigidCapacity(part, s), need - total);
                double far = Hi(part, s), mid = (Lo(part, s) + far) / 2;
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
                foreach (AssemblyPart other in work.Parts.Where(p => !ReferenceEquals(p, part) && p.Role == role && Lo(p, s) >= far - Tol))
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
        /// shallow shortens the assembly (<see cref="AssemblyFit"/>).
        /// </summary>
        public static List<DuctedPlacement> Place(WallChoice wall, UnitFamily family, UnitModel model, AssemblySample sample, int count,
            double offsetMm, double flexMm, double maxFlexMm = AssemblyLibrary.MaxFlexMm, double[][] room = null)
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
                    item.Assembly = AssemblyFit.Place(sample, ox, oy, theta, false, flexMm, maxFlexMm, room);
                result.Add(item);
            }

            return result;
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
            public List<double[]> Points = new List<double[]>();
            public HashSet<string> Links = new HashSet<string>();
        }

        /// <summary>True for an entity the extraction needs (the reader skips every other one without measuring it).</summary>
        public static bool Wanted(bool insert, string name, string layer)
        {
            return (insert && ParseUnit(name) != null) || (layer != null && AirLayer.IsMatch(layer));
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
                }
                else
                {
                    if (entity.Layer == null || !AirLayer.IsMatch(entity.Layer))
                        continue;
                    kind = "flex";
                }

                Part part = new Part { Entity = entity, Box = entity.Box, Kind = kind };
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
                        // from a flexible duct only when its end lies in the diffuser; from the unit never
                        if (source == null || (source.Kind == "flex" && !EndpointHits(source, part, ConnectTol)))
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

        private static double[][] Corners(double[] box)
        {
            return new[]
            {
                new[] { box[0], box[1] }, new[] { box[2], box[1] }, new[] { box[2], box[3] }, new[] { box[0], box[3] }
            };
        }
    }
}
