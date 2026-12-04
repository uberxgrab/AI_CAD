using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace HvacAiCadAddin.Units
{
    // AutoCAD-free core of the flexible duct symbol (docs/AI_EDIT_FLEX_PLAN.md, step P2), used by HVACFLEXDUCT, by the assembly placement
    // (AssemblyPlacer) and by the op reconnect_flex of HVACLOADUNITS. The symbol is the zigzag of the template samples (CAD/MEP_DWT_3.dwg,
    // measured on the 144 sample flexes that end at a diffuser, fixture tests/UnitCoreTests/template_entities.json): one open LWPOLYLINE
    // of rungs across the duct, D wide (D = the diameter), along its centre line:
    //   - a cap behind the start: A0, B0, B0 - p t, A0 - p t (straight);
    //   - per cell k = 1..n: A(k-1) 0.5, A(k) 0.15, B(k) 0.5, B(k-1) -0.15, A(k-1) 0.5 (the bulge of the segment that starts there);
    //   - the end: A(n) 1.0, B(n) -0.4, A(n) 0;
    //   so 5 n + 7 vertices. A(k) / B(k) are the two ends of rung k; A lies on the right of the flow (a mirrored copy has A on the
    //   left and every bulge negated). The pitch p is the centre-line length / n, with n = floor(length / (D / 4)) (at least 1).
    // The length that counts (HVACQTO, the 300-3000 mm limits) is the chord: the distance between the first and the last vertex (A0, A(n)).
    // Coordinates are mm; vertices are {x, y, bulge}.

    /// <summary>The two ends of a flexible duct: the centres of its first and last rung and the flow direction there.</summary>
    public sealed class FlexEnds
    {
        public double[] Start;

        /// <summary>Unit vector: the direction the duct leaves the start (null: toward the bend point or the end).</summary>
        public double[] StartDir;
        public double[] End;

        /// <summary>Unit vector: the direction the duct arrives at the end (null: from the bend point or the start).</summary>
        public double[] EndDir;
        public double Diameter;

        /// <summary>A mirrored symbol: the A side of the rungs on the left of the flow, every bulge negated.</summary>
        public bool LeftHanded;

        public FlexEnds Copy()
        {
            return new FlexEnds
            {
                Start = Clone(Start), StartDir = Clone(StartDir), End = Clone(End), EndDir = Clone(EndDir), Diameter = Diameter, LeftHanded = LeftHanded
            };
        }

        private static double[] Clone(double[] value)
        {
            return value == null ? null : (double[])value.Clone();
        }
    }

    /// <summary>A flexible duct drawn by <see cref="FlexDuctCore"/>.</summary>
    public sealed class FlexDuct
    {
        /// <summary>{x, y, bulge}: the bulge of the segment that starts at the vertex.</summary>
        public List<double[]> Vertices = new List<double[]>();
        public double Diameter;

        /// <summary>The length of the centre line, mm.</summary>
        public double PathMm;

        /// <summary>The distance between the first and the last vertex, mm: the length HVACQTO counts and the limits check.</summary>
        public double ChordMm;
        public int Cells;
        public double Pitch;

        /// <summary>Vietnamese: longer than 3000 mm, shorter than 300 mm.</summary>
        public List<string> Warnings = new List<string>();
    }

    /// <summary>The insertion point, rotation (radians) and scale of an insert: a sample part in the unit's frame or a drawn one in the world.</summary>
    public struct PartPose
    {
        public double X;
        public double Y;
        public double Rotation;
        public double ScaleX;
        public double ScaleY;

        public PartPose(double x, double y, double rotation, double scaleX, double scaleY)
        {
            X = x;
            Y = y;
            Rotation = rotation;
            ScaleX = scaleX == 0 ? 1 : scaleX;
            ScaleY = scaleY == 0 ? 1 : scaleY;
        }

        /// <summary>True when the pose mirrors (one negative scale).</summary>
        public bool Mirrors { get { return ScaleX * ScaleY < 0; } }

        /// <summary>The pose of a sample part in the frame of its unit (offset, rotation in degrees, scale).</summary>
        public static PartPose OfSample(AssemblyPart part)
        {
            return new PartPose(part.Offset[0], part.Offset[1], part.Rotation * Math.PI / 180.0,
                part.Scale != null ? part.Scale[0] : 1, part.Scale != null ? part.Scale[1] : 1);
        }

        /// <summary>A point of the block's own frame in the frame of the pose.</summary>
        public double[] Out(double[] local)
        {
            double x = local[0] * ScaleX, y = local[1] * ScaleY;
            double c = Math.Cos(Rotation), s = Math.Sin(Rotation);
            return new[] { X + x * c - y * s, Y + x * s + y * c };
        }

        /// <summary>The inverse of <see cref="Out"/>.</summary>
        public double[] In(double[] point)
        {
            double x = point[0] - X, y = point[1] - Y;
            double c = Math.Cos(Rotation), s = Math.Sin(Rotation);
            return new[] { (x * c + y * s) / ScaleX, (-x * s + y * c) / ScaleY };
        }
    }

    /// <summary>
    /// The test-mode input of HVACFLEXDUCT (HVACAI_TEST_SETTINGS\HVACFLEXDUCT.settings), so a scripted test needs no pick, one `key=value` per line:
    /// start=x,y  end=x,y  bend=x,y (optional)  diameter=mm (optional: Enter at the prompt)  role=supply|return (optional: when the layer of the
    /// picked objects does not tell it).
    /// </summary>
    public sealed class FlexDuctInput
    {
        public double[] Start;
        public double[] End;
        public double[] Bend;
        public double Diameter;
        public string Role;

        public static FlexDuctInput Parse(string text)
        {
            FlexDuctInput input = new FlexDuctInput();
            foreach (string raw in (text ?? "").Split('\n'))
            {
                string line = raw.Trim();
                int equals = line.IndexOf('=');
                if (equals <= 0 || line.StartsWith(";", StringComparison.Ordinal))
                    continue;
                string key = line.Substring(0, equals).Trim().ToLowerInvariant();
                string value = line.Substring(equals + 1).Trim();
                double number;
                if (key == "start")
                    input.Start = Point(value);
                else if (key == "end")
                    input.End = Point(value);
                else if (key == "bend")
                    input.Bend = Point(value);
                else if (key == "diameter" && double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out number) && number > 0)
                    input.Diameter = number;
                else if (key == "role")
                    input.Role = value.ToLowerInvariant();
            }

            return input;
        }

        private static double[] Point(string text)
        {
            string[] parts = text.Split(',');
            double x, y;
            return parts.Length >= 2 && double.TryParse(parts[0].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out x)
                && double.TryParse(parts[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out y) ? new[] { x, y } : null;
        }
    }

    public static class FlexDuctCore
    {
        /// <summary>The pitch is at least D / 4 (the template samples: 0.250 to 0.276 D).</summary>
        public const double PitchPerDiameter = 0.25;

        /// <summary>The diameter of HVACFLEXDUCT when nothing picked tells it (no VCD D... and no flexible duct at the ends).</summary>
        public const double DefaultDiameter = 250;

        /// <summary>The centre-line radius of the bend at a bend point, in diameters (shorter when the legs are short).</summary>
        public const double BendRadiusPerDiameter = 1.0;

        /// <summary>The fewest vertices of the symbol (one cell).</summary>
        public const int MinVertices = 12;

        private const double Eps = 1e-9;

        private static readonly Regex DiameterName = new Regex(@"(?:^|[\s_\-])D\s?(\d{2,4}(?:\.\d+)?)(?![\d.x])",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>A straight duct from <paramref name="start"/> to <paramref name="end"/> (centre points), or with one bend at <paramref name="bend"/>.</summary>
        public static FlexDuct Build(double[] start, double[] end, double diameter, double[] bend = null)
        {
            return Build(new FlexEnds { Start = start, End = end, Diameter = diameter }, bend);
        }

        /// <summary>
        /// The symbol between the ends. With a bend point: straight legs start - bend - end joined by an arc (radius D, less on short legs), the
        /// end directions are those of the legs. Without one: a straight duct, or, when an end direction is given (an assembly: the duct leaves its
        /// box / VCD and enters its diffuser as the sample does), a smooth curve with those end directions. Throws on a diameter of 0 or ends that coincide.
        /// </summary>
        public static FlexDuct Build(FlexEnds ends, double[] bend = null)
        {
            if (ends == null || ends.Start == null || ends.End == null)
                throw new ArgumentException("A flexible duct needs a start and an end.");
            double d = ends.Diameter;
            if (!(d > 0) || double.IsInfinity(d))
                throw new ArgumentException("The diameter of a flexible duct must be above 0.");

            Path path;
            if (bend != null && Distance(ends.Start, bend) > Eps && Distance(bend, ends.End) > Eps)
                path = Path.Fillet(ends.Start, bend, ends.End, d * BendRadiusPerDiameter);
            else
                path = Path.Curve(ends.Start, ends.StartDir, ends.End, ends.EndDir);
            if (path == null || path.Length < 1e-6)
                throw new ArgumentException("The start and the end of the flexible duct are the same point.");

            double length = path.Length;
            int n = Math.Max(1, (int)Math.Floor(length / (d * PitchPerDiameter) + 1e-9));
            double pitch = length / n;
            double[][] a = new double[n + 1][], b = new double[n + 1][];
            double[] t0 = null;
            for (int k = 0; k <= n; k++)
            {
                double[] c, t;
                path.At(k == n ? length : k * pitch, out c, out t);
                if (k == 0)
                    t0 = t;
                double[] side = Side(t, ends.LeftHanded);
                a[k] = new[] { c[0] + side[0] * d / 2, c[1] + side[1] * d / 2 };
                b[k] = new[] { c[0] - side[0] * d / 2, c[1] - side[1] * d / 2 };
            }

            FlexDuct flex = new FlexDuct { Diameter = d, PathMm = length, Cells = n, Pitch = pitch };
            double sign = ends.LeftHanded ? -1 : 1;
            double bx = -t0[0] * pitch, by = -t0[1] * pitch;
            Add(flex, a[0], 0);
            Add(flex, b[0], 0);
            Add(flex, new[] { b[0][0] + bx, b[0][1] + by }, 0);
            Add(flex, new[] { a[0][0] + bx, a[0][1] + by }, 0);
            for (int k = 1; k <= n; k++)
            {
                Add(flex, a[k - 1], sign * 0.5);
                Add(flex, a[k], sign * 0.15);
                Add(flex, b[k], sign * 0.5);
                Add(flex, b[k - 1], -sign * 0.15);
                Add(flex, a[k - 1], sign * 0.5);
            }

            Add(flex, a[n], sign * 1.0);
            Add(flex, b[n], -sign * 0.4);
            Add(flex, a[n], 0);
            flex.ChordMm = Distance(a[0], a[n]);
            flex.Warnings.AddRange(Limits(flex.ChordMm));
            return flex;
        }

        /// <summary>The warnings of a length (the chord): above <see cref="AssemblyLibrary.MaxFlexMm"/>, below <see cref="AssemblyLibrary.MinFlexMm"/>.</summary>
        public static List<string> Limits(double chordMm, double maxFlexMm = AssemblyLibrary.MaxFlexMm)
        {
            List<string> warnings = new List<string>();
            if (chordMm > maxFlexMm + 0.5)
                warnings.Add("Ống mềm dài " + Mm(chordMm) + " mm, vượt giới hạn " + Mm(maxFlexMm) + " mm.");
            else if (chordMm < AssemblyLibrary.MinFlexMm - 0.5)
                warnings.Add("Ống mềm dài " + Mm(chordMm) + " mm, ngắn hơn " + Mm(AssemblyLibrary.MinFlexMm) + " mm.");
            return warnings;
        }

        /// <summary>
        /// The ends of a drawn symbol (a sample or a duct drawn by <see cref="Build(FlexEnds, double[])"/>): first rung A0 B0 and the cap behind it,
        /// last rung A(n) B(n). Null when the vertices are not the symbol (fewer than 12, not 5 n + 7, no cap).
        /// </summary>
        public static FlexEnds EndsOf(IList<double[]> vertices)
        {
            if (vertices == null || vertices.Count < MinVertices || (vertices.Count - 7) % 5 != 0)
                return null;
            double[] v0 = vertices[0], v1 = vertices[1], v2 = vertices[2];
            int m = vertices.Count;
            double[] an = vertices[m - 1], bn = vertices[m - 2];
            double d = Distance(v0, v1), dn = Distance(an, bn);
            if (d < 1e-6 || dn < 1e-6 || Math.Abs(d - dn) > 1e-3 * d + 1e-6)
                return null;
            double[] r = { (v0[0] - v1[0]) / d, (v0[1] - v1[1]) / d };
            double[] right = { -r[1], r[0] };          // the flow direction when A is on the right
            double[] back = { v2[0] - v1[0], v2[1] - v1[1] };
            double along = back[0] * right[0] + back[1] * right[1];
            double across = back[0] * r[0] + back[1] * r[1];
            if (Math.Abs(along) < 1e-6 || Math.Abs(across) > 0.1 * Math.Abs(along) + 1e-6)
                return null;
            bool left = along > 0;
            double[] rn = { (an[0] - bn[0]) / dn, (an[1] - bn[1]) / dn };
            // the centres from the A ends and the width of the first rung, so a duct drawn again between these ends has exactly the same
            // first and last vertex (the last rung of a drawing may be a little wider or narrower than the first)
            return new FlexEnds
            {
                Diameter = d,
                LeftHanded = left,
                Start = new[] { (v0[0] + v1[0]) / 2, (v0[1] + v1[1]) / 2 },
                StartDir = left ? new[] { r[1], -r[0] } : right,
                End = new[] { an[0] - rn[0] * d / 2, an[1] - rn[1] * d / 2 },
                EndDir = left ? new[] { rn[1], -rn[0] } : new[] { -rn[1], rn[0] }
            };
        }

        /// <summary>The distance between the first and the last vertex.</summary>
        public static double Chord(IList<double[]> vertices)
        {
            return vertices == null || vertices.Count < 2 ? 0 : Distance(vertices[0], vertices[vertices.Count - 1]);
        }

        /// <summary>The diameter a block name gives (`VCD D250`, `Round D200`: 250, 200), 0 when it gives none (a diffuser, a box, `VCD 500x300`).</summary>
        public static double DiameterOfName(string name)
        {
            if (string.IsNullOrEmpty(name))
                return 0;
            Match match = DiameterName.Match(name);
            double value;
            return match.Success && double.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out value) ? value : 0;
        }

        /// <summary>supply, return, outside, exhaust or fresh from an air layer (`EIA_1 SUPPLY AIR`), null for any other layer.</summary>
        public static string RoleOfLayer(string layer)
        {
            Match match = AirLayer.Match(layer ?? "");
            return match.Success ? match.Groups[1].Value.ToLowerInvariant() : null;
        }

        /// <summary>The template layer of a role typed or chosen in HVACFLEXDUCT (supply or return).</summary>
        public static string LayerOfRole(string role)
        {
            return string.Equals(role, "return", StringComparison.OrdinalIgnoreCase) ? ReturnLayer : SupplyLayer;
        }

        public const string SupplyLayer = "EIA_1 SUPPLY AIR";
        public const string ReturnLayer = "EIA_1 RETURN AIR";

        /// <summary>The part id of a flexible duct HVACFLEXDUCT adds to a unit's assembly (or to no unit): x1, x2, ... after the ids already there.</summary>
        public static string NextPartId(IEnumerable<string> ids)
        {
            int last = 0;
            foreach (string id in ids ?? Enumerable.Empty<string>())
            {
                int n;
                if (id != null && id.Length > 1 && (id[0] == 'x' || id[0] == 'X')
                    && int.TryParse(id.Substring(1), NumberStyles.None, CultureInfo.InvariantCulture, out n))
                    last = Math.Max(last, n);
            }

            return "x" + (last + 1).ToString(CultureInfo.InvariantCulture);
        }

        private static readonly Regex AirLayer = new Regex(@"(SUPPLY|RETURN|OUTSIDE|EXHAUST|FRESH)\s*AIR", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>
        /// The ends carried along with their end parts: a point and a direction fixed to a part (its pose <paramref name="from"/>) go where the
        /// part stands now (<paramref name="to"/>); an end without poses stays. A mirrored move of the start part (else the end part) mirrors the symbol.
        /// </summary>
        public static FlexEnds Carry(FlexEnds ends, PartPose? startFrom, PartPose? startTo, PartPose? endFrom, PartPose? endTo)
        {
            FlexEnds moved = ends.Copy();
            bool? flip = null;
            if (startFrom.HasValue && startTo.HasValue)
            {
                Map(startFrom.Value, startTo.Value, ends.Start, ends.StartDir, out moved.Start, out moved.StartDir);
                flip = startFrom.Value.Mirrors != startTo.Value.Mirrors;
            }

            if (endFrom.HasValue && endTo.HasValue)
            {
                Map(endFrom.Value, endTo.Value, ends.End, ends.EndDir, out moved.End, out moved.EndDir);
                if (!flip.HasValue)
                    flip = endFrom.Value.Mirrors != endTo.Value.Mirrors;
            }

            if (flip == true)
                moved.LeftHanded = !moved.LeftHanded;
            return moved;
        }

        /// <summary>
        /// reconnect_flex: the flexible duct <paramref name="flexId"/> of <paramref name="sample"/> drawn again between its end parts where they are drawn
        /// now (<paramref name="drawn"/>: the world pose of each drawn insert part by part id). An end whose part is not an insert or not drawn keeps the
        /// end of the duct as drawn (<paramref name="drawnVertices"/>). Null when the sample part is not a flexible duct symbol or an end cannot be found.
        /// </summary>
        public static FlexDuct Reconnect(AssemblySample sample, string flexId, IDictionary<string, PartPose> drawn, IList<double[]> drawnVertices,
            double maxFlexMm = AssemblyLibrary.MaxFlexMm)
        {
            AssemblyPart flex = sample == null ? null : sample.Part(flexId);
            if (flex == null || flex.Kind != "flex" || flex.Vertices == null)
                return null;
            FlexEnds own = EndsOf(flex.Vertices);
            FlexEnds now = EndsOf(drawnVertices);
            if (own == null)
                return null;

            PartPose? startFrom = null, startTo = null, endFrom = null, endTo = null;
            PartPose pose;
            AssemblyPart start = sample.Part(flex.Start), end = sample.Part(flex.End);
            if (start != null && start.IsInsert && drawn != null && drawn.TryGetValue(start.Id, out pose))
            {
                startFrom = PartPose.OfSample(start);
                startTo = pose;
            }

            if (end != null && end.IsInsert && drawn != null && drawn.TryGetValue(end.Id, out pose))
            {
                endFrom = PartPose.OfSample(end);
                endTo = pose;
            }

            if ((!startTo.HasValue || !endTo.HasValue) && now == null)
                return null;
            FlexEnds ends = Carry(own, startFrom, startTo, endFrom, endTo);
            if (!startTo.HasValue)
            {
                ends.Start = now.Start;
                ends.StartDir = now.StartDir;
                ends.LeftHanded = now.LeftHanded;
            }

            if (!endTo.HasValue)
            {
                ends.End = now.End;
                ends.EndDir = now.EndDir;
            }

            if (now != null)
                ends.Diameter = now.Diameter;
            FlexDuct result = Build(ends);
            if (maxFlexMm != AssemblyLibrary.MaxFlexMm)
            {
                result.Warnings.Clear();
                result.Warnings.AddRange(Limits(result.ChordMm, maxFlexMm));
            }

            return result;
        }

        // ---- geometry

        private static void Map(PartPose from, PartPose to, double[] point, double[] dir, out double[] movedPoint, out double[] movedDir)
        {
            double[] local = from.In(point);
            movedPoint = to.Out(local);
            movedDir = null;
            if (dir == null)
                return;
            double[] tip = to.Out(from.In(new[] { point[0] + dir[0], point[1] + dir[1] }));
            movedDir = Unit(new[] { tip[0] - movedPoint[0], tip[1] - movedPoint[1] });
        }

        // The A side of a rung for the flow direction t: on the right (or the left for a mirrored symbol).
        private static double[] Side(double[] t, bool leftHanded)
        {
            return leftHanded ? new[] { -t[1], t[0] } : new[] { t[1], -t[0] };
        }

        private static void Add(FlexDuct flex, double[] p, double bulge)
        {
            flex.Vertices.Add(new[] { p[0], p[1], bulge });
        }

        internal static double Distance(double[] a, double[] b)
        {
            double dx = a[0] - b[0], dy = a[1] - b[1];
            return Math.Sqrt(dx * dx + dy * dy);
        }

        private static double[] Unit(double[] v)
        {
            double length = Math.Sqrt(v[0] * v[0] + v[1] * v[1]);
            return length < 1e-12 ? null : new[] { v[0] / length, v[1] / length };
        }

        private static string Mm(double value)
        {
            return value.ToString("0", CultureInfo.InvariantCulture);
        }

        // The centre line as dense points with their unit tangents and arc lengths.
        private sealed class Path
        {
            private readonly List<double[]> _points = new List<double[]>();
            private readonly List<double[]> _tangents = new List<double[]>();
            private readonly List<double> _s = new List<double>();

            public double Length { get { return _s.Count == 0 ? 0 : _s[_s.Count - 1]; } }

            private void Add(double[] point, double[] tangent)
            {
                if (_points.Count > 0)
                {
                    double step = Distance(_points[_points.Count - 1], point);
                    if (step < 1e-9)
                    {
                        _tangents[_tangents.Count - 1] = tangent;
                        return;
                    }

                    _s.Add(_s[_s.Count - 1] + step);
                }
                else
                {
                    _s.Add(0);
                }

                _points.Add(point);
                _tangents.Add(tangent);
            }

            internal static Path Line(double[] a, double[] b)
            {
                double[] t = Unit(new[] { b[0] - a[0], b[1] - a[1] });
                if (t == null)
                    return null;
                Path path = new Path();
                path.Add(a, t);
                path.Add(b, t);
                return path;
            }

            // A cubic Bezier with the given end directions (a straight line when they are along the chord or missing).
            internal static Path Curve(double[] a, double[] da, double[] b, double[] db)
            {
                double[] chord = Unit(new[] { b[0] - a[0], b[1] - a[1] });
                if (chord == null)
                    return null;
                double[] d0 = da != null ? Unit(da) ?? chord : chord;
                double[] d1 = db != null ? Unit(db) ?? chord : chord;
                if (Dot(d0, chord) > 1 - 1e-12 && Dot(d1, chord) > 1 - 1e-12)
                    return Line(a, b);
                double k = Distance(a, b) / 3;
                double[] p1 = { a[0] + d0[0] * k, a[1] + d0[1] * k };
                double[] p2 = { b[0] - d1[0] * k, b[1] - d1[1] * k };
                Path path = new Path();
                const int steps = 96;
                for (int i = 0; i <= steps; i++)
                {
                    double t = (double)i / steps, u = 1 - t;
                    double[] p = i == 0 ? a : i == steps ? b : new[]
                    {
                        u * u * u * a[0] + 3 * u * u * t * p1[0] + 3 * u * t * t * p2[0] + t * t * t * b[0],
                        u * u * u * a[1] + 3 * u * u * t * p1[1] + 3 * u * t * t * p2[1] + t * t * t * b[1]
                    };
                    double[] tangent = i == 0 ? d0 : i == steps ? d1 : Unit(new[]
                    {
                        3 * u * u * (p1[0] - a[0]) + 6 * u * t * (p2[0] - p1[0]) + 3 * t * t * (b[0] - p2[0]),
                        3 * u * u * (p1[1] - a[1]) + 6 * u * t * (p2[1] - p1[1]) + 3 * t * t * (b[1] - p2[1])
                    }) ?? chord;
                    path.Add(p, tangent);
                }

                return path;
            }

            // Straight legs a - corner - b with a tangent arc of `radius` at the corner (smaller when a leg is short).
            internal static Path Fillet(double[] a, double[] corner, double[] b, double radius)
            {
                double[] d1 = Unit(new[] { corner[0] - a[0], corner[1] - a[1] });
                double[] d2 = Unit(new[] { b[0] - corner[0], b[1] - corner[1] });
                double l1 = Distance(a, corner), l2 = Distance(corner, b);
                double turn = Math.Acos(Math.Max(-1, Math.Min(1, Dot(d1, d2))));
                if (turn < Math.PI / 180)
                    return Line(a, b);
                double cross = d1[0] * d2[1] - d1[1] * d2[0];
                double tangentLength = radius * Math.Tan(turn / 2);
                double room = 0.95 * Math.Min(l1, l2);
                if (double.IsNaN(tangentLength) || tangentLength > room)
                {
                    tangentLength = room;
                    radius = tangentLength / Math.Tan(turn / 2);
                }

                Path path = new Path();
                path.Add(a, d1);
                double[] t1 = { corner[0] - d1[0] * tangentLength, corner[1] - d1[1] * tangentLength };
                double[] t2 = { corner[0] + d2[0] * tangentLength, corner[1] + d2[1] * tangentLength };
                if (radius < 1e-6 || double.IsNaN(radius))
                {
                    path.Add(corner, d1);
                    path.Add(corner, d2);
                }
                else
                {
                    double side = cross > 0 ? 1 : -1;   // +1: a left turn, the centre on the left of d1
                    double[] n1 = { -d1[1] * side, d1[0] * side };
                    double[] centre = { t1[0] + n1[0] * radius, t1[1] + n1[1] * radius };
                    double start = Math.Atan2(t1[1] - centre[1], t1[0] - centre[0]);
                    path.Add(t1, d1);
                    const int steps = 24;
                    for (int i = 1; i < steps; i++)
                    {
                        double angle = start + side * turn * i / steps;
                        double[] p = { centre[0] + radius * Math.Cos(angle), centre[1] + radius * Math.Sin(angle) };
                        double[] tangent = side > 0 ? new[] { -Math.Sin(angle), Math.Cos(angle) } : new[] { Math.Sin(angle), -Math.Cos(angle) };
                        path.Add(p, tangent);
                    }

                    path.Add(t2, d2);
                }

                path.Add(b, d2);
                return path;
            }

            /// <summary>The point and the unit tangent at the arc length s (clamped to the path).</summary>
            internal void At(double s, out double[] point, out double[] tangent)
            {
                int last = _points.Count - 1;
                if (s <= 0)
                {
                    point = _points[0];
                    tangent = _tangents[0];
                    return;
                }

                if (s >= _s[last])
                {
                    point = _points[last];
                    tangent = _tangents[last];
                    return;
                }

                int lo = 0, hi = last;
                while (hi - lo > 1)
                {
                    int mid = (lo + hi) / 2;
                    if (_s[mid] <= s)
                        lo = mid;
                    else
                        hi = mid;
                }

                double f = (s - _s[lo]) / (_s[hi] - _s[lo]);
                double[] p = _points[lo], q = _points[hi], tp = _tangents[lo], tq = _tangents[hi];
                point = new[] { p[0] + (q[0] - p[0]) * f, p[1] + (q[1] - p[1]) * f };
                tangent = Unit(new[] { tp[0] + (tq[0] - tp[0]) * f, tp[1] + (tq[1] - tp[1]) * f }) ?? tp;
            }

            private static double Dot(double[] a, double[] b)
            {
                return a[0] * b[0] + a[1] * b[1];
            }
        }
    }
}
