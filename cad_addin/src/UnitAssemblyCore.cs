using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using HvacAiCadAddin.Load;

namespace HvacAiCadAddin.Units
{
    // AutoCAD-free core of the unit assemblies (docs/UNIT_FAMILIES_PLAN.md, step U2). unit_assemblies.json (written by
    // unit_assemblies.py from the template) holds, per ducted unit model and variant, the boxes, diffusers, VCDs and flexible ducts
    // drawn around the sample unit, in the local frame of the unit insert; unit_profiles.json maps a room type to family, variant,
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

        public bool IsInsert { get { return Vertices == null; } }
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
        public const string AssembliesName = "unit_assemblies.json";
        public const string ProfilesName = "unit_profiles.json";

        /// <summary>The longest flexible duct a drawing may hold (plan section 1, answer 4).</summary>
        public const double MaxFlexMm = 3000;

        public const double MinFlexMm = 300;

        public AssemblyFile Assemblies;
        public ProfileFile Profiles;

        public static AssemblyLibrary Parse(string assembliesJson, string profilesJson)
        {
            AssemblyLibrary library = new AssemblyLibrary();
            library.Assemblies = LoadCore.Read<AssemblyFile>(assembliesJson, AssembliesName);
            if (library.Assemblies.Assemblies == null || library.Assemblies.Assemblies.Count == 0)
                throw new FormatException(AssembliesName + " has no assemblies.");
            foreach (AssemblySample sample in library.Assemblies.Assemblies)
            {
                if (sample.Parts == null)
                    sample.Parts = new List<AssemblyPart>();
                if (sample.Unit == null || sample.Unit.Footprint == null || sample.Unit.Footprint.Length != 4)
                    throw new FormatException(AssembliesName + ": the assembly " + sample.Model + " " + sample.Variant + " has no unit footprint.");
            }

            library.Profiles = LoadCore.Read<ProfileFile>(profilesJson, ProfilesName);
            if (library.Profiles.Profiles == null || !library.Profiles.Profiles.ContainsKey(RoomProfilesOther))
                throw new FormatException(ProfilesName + " needs a profile named \"" + RoomProfilesOther + "\".");
            return library;
        }

        private const string RoomProfilesOther = "other";

        /// <summary>Both files from <paramref name="startDir"/> or one of its parents (the add-in folder, the repository).</summary>
        public static AssemblyLibrary LoadFolder(string startDir)
        {
            string assemblies = LoadCore.FindFile(startDir, AssembliesName);
            string profiles = LoadCore.FindFile(startDir, ProfilesName);
            if (assemblies == null || profiles == null)
                throw new FileNotFoundException((assemblies == null ? AssembliesName : ProfilesName) + " was not found next to the add-in or above it.");
            return Parse(File.ReadAllText(assemblies), File.ReadAllText(profiles));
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
        /// <paramref name="mirror"/> (X scale -1). The flexible ducts are stretched to <paramref name="flexMm"/> (the distance between
        /// their ends; 0 keeps the drawn length): the polyline is stretched along its chord and the diffuser at its end moves with it.
        /// A length above the maximum (or below the minimum) is clamped with a warning.
        /// </summary>
        public static PlacedAssembly Place(AssemblySample sample, double x, double y, double rotation, bool mirror, double flexMm, double maxFlexMm = AssemblyLibrary.MaxFlexMm)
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

            if (flexMm > 0)
                StretchFlex(sample, flexMm, maxFlexMm, offsets, footprints, vertices, placed.Warnings);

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

        private static void StretchFlex(AssemblySample sample, double flexMm, double maxFlexMm, Dictionary<string, double[]> offsets,
            Dictionary<string, double[][]> footprints, Dictionary<string, List<double[]>> vertices, List<string> warnings)
        {
            double target = flexMm;
            if (target > maxFlexMm)
            {
                warnings.Add("Ống mềm " + Mm(flexMm) + " mm vượt giới hạn " + Mm(maxFlexMm) + " mm: dùng " + Mm(maxFlexMm) + " mm.");
                target = maxFlexMm;
            }
            else if (target < AssemblyLibrary.MinFlexMm)
            {
                warnings.Add("Ống mềm " + Mm(flexMm) + " mm quá ngắn: dùng " + Mm(AssemblyLibrary.MinFlexMm) + " mm.");
                target = AssemblyLibrary.MinFlexMm;
            }

            HashSet<string> moved = new HashSet<string>();
            foreach (AssemblyPart flex in sample.Parts.Where(p => p.Kind == "flex" && p.Vertices.Count >= 2))
            {
                AssemblyPart end = sample.Part(flex.End);
                if (end == null || end.Kind != "diffuser")
                    continue;
                List<double[]> v = vertices[flex.Id];
                double[] first = v[0], last = v[v.Count - 1];
                double cx = last[0] - first[0], cy = last[1] - first[1];
                double length = Math.Sqrt(cx * cx + cy * cy);
                if (length < 1e-6)
                    continue;
                double ux = cx / length, uy = cy / length;
                double delta = target - length;
                foreach (double[] p in v)
                {
                    double t = ((p[0] - first[0]) * ux + (p[1] - first[1]) * uy) / length;
                    p[0] += delta * t * ux;
                    p[1] += delta * t * uy;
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
        /// edge, each with the assembly of <paramref name="sample"/> at <paramref name="flexMm"/>.
        /// </summary>
        public static List<DuctedPlacement> Place(WallChoice wall, UnitFamily family, UnitModel model, AssemblySample sample, int count,
            double offsetMm, double flexMm, double maxFlexMm = AssemblyLibrary.MaxFlexMm)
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
                    item.Assembly = AssemblyPlacer.Place(sample, ox, oy, theta, false, flexMm, maxFlexMm);
                result.Add(item);
            }

            return result;
        }
    }
}
