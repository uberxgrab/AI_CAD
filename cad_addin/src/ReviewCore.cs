using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using HvacAiCadAddin.Load;
using HvacAiCadAddin.Rooms;

namespace HvacAiCadAddin.Review
{
    // AutoCAD-free core of the room review (phase C1 of docs/SIZING_REVIEW_PLAN.md): the draft rooms as the review window
    // sees them, the edits the window can ask for (rename, room/shaft, delete, add an outline, move a vertex), the warning
    // flags of each row, the result of Commit, and the scripted operations of test mode (HVACAI_TEST_REVIEW). The drawing
    // is the real state: the CAD side reads the draft polylines into a ReviewModel (Sync) and applies each ReviewEdit to
    // them; this model never holds an ObjectId. A console test project links this file (tests\RoomsCoreTests).
    // Phase C3 adds the review context kept in the drawing (wall layers, closed openings, the drafts as written), the flag of
    // a shaft without an X mark, the edits that add a room from a boundary or a polyline, and the merge of "Recompute from walls".

    /// <summary>One draft room: a closed outline on the draft layer with its tag.</summary>
    public sealed class DraftRoom
    {
        public const string SourceAuto = "auto";
        public const string SourceUser = "user";

        /// <summary>Opaque identity of the drawing object (its handle); not the user's id.</summary>
        public string Key;

        public string Id;
        public string Kind = "room";
        public string Name = "";
        public string Source = SourceAuto;

        /// <summary>Vertices (open ring) in WCS drawing units; Bulges[i] belongs to the segment from vertex i to the next.</summary>
        public double[][] Polygon = new double[0][];
        public double[] Bulges;

        /// <summary>The label position Python chose, or null (then an interior point is used).</summary>
        public double[] LabelPoint;

        /// <summary>The "DT. x M2" figure of the drawing's own label, or 0 when there is none.</summary>
        public double LabelAreaM2;

        /// <summary>Phase C3: 1 when arch_rooms.py saw an X mark inside the outline, 0 when it did not, -1 when unknown (drawn by the user, older run).</summary>
        public int XMark = -1;

        /// <summary>
        /// Reopen (docs/REVIEW_REOPEN_PLAN.md): true for a committed room moved back to the draft layer in place. Not stored in the draft
        /// tag: RoomsReview.Reload sets it when the review context holds a snapshot of the polyline's handle.
        /// </summary>
        public bool Reopened;

        /// <summary>The floor number the model gave the row at its last Sync / Apply (docs/ROOM_ORDER_PLAN.md); 0 before.</summary>
        public int Floor;

        public bool IsShaft
        {
            get { return string.Equals(Kind, "shaft", StringComparison.Ordinal); }
        }

        /// <summary>Area in m2, from the outline as it is now (arcs included), rounded to 0.01 like arch_rooms.py.</summary>
        public double AreaM2
        {
            get { return Math.Round(ReviewGeometry.AreaMm2(Polygon, Bulges) / 1e6, 2, MidpointRounding.AwayFromZero); }
        }

        public static DraftRoom FromRoom(RoomItem room, string source)
        {
            return new DraftRoom
            {
                Id = room.Id,
                Kind = string.IsNullOrEmpty(room.Kind) ? "room" : room.Kind,
                Name = room.Name ?? "",
                Source = source,
                Polygon = room.Polygon,
                LabelPoint = room.LabelPoint,
                LabelAreaM2 = room.LabelAreaM2.HasValue ? room.LabelAreaM2.Value : 0,
                XMark = room.XMark.HasValue ? (room.XMark.Value ? 1 : 0) : -1
            };
        }

        public DraftRoom Copy()
        {
            return new DraftRoom
            {
                Key = Key, Id = Id, Kind = Kind, Name = Name, Source = Source,
                Polygon = Polygon, Bulges = Bulges, LabelPoint = LabelPoint, LabelAreaM2 = LabelAreaM2, XMark = XMark, Reopened = Reopened, Floor = Floor
            };
        }
    }

    /// <summary>One line of the review list.</summary>
    public sealed class ReviewRow
    {
        public string Id;
        public string Name;
        public string Kind;
        public double AreaM2;

        /// <summary>The warnings joined by "; " (empty when there are none).</summary>
        public string Flags = "";

        public string Source = "";
    }

    /// <summary>Plane geometry of an outline: area with arcs, containment, self-crossing, an interior point.</summary>
    public static class ReviewGeometry
    {
        /// <summary>Absolute area in mm2 of a closed outline whose segments may be arcs (AutoCAD bulges).</summary>
        public static double AreaMm2(double[][] polygon, double[] bulges)
        {
            if (polygon == null || polygon.Length < 3)
                return 0;
            double twice = 0;
            double arcs = 0;
            for (int i = 0; i < polygon.Length; i++)
            {
                double[] a = polygon[i];
                double[] b = polygon[(i + 1) % polygon.Length];
                twice += a[0] * b[1] - b[0] * a[1];
                double bulge = bulges != null && i < bulges.Length ? bulges[i] : 0;
                if (Math.Abs(bulge) > 1e-12)
                {
                    double chord = Math.Sqrt((b[0] - a[0]) * (b[0] - a[0]) + (b[1] - a[1]) * (b[1] - a[1]));
                    double theta = 4 * Math.Atan(bulge);
                    double radius = chord / (2 * Math.Sin(Math.Abs(theta) / 2));
                    arcs += radius * radius / 2 * (theta - Math.Sin(theta));
                }
            }

            return Math.Abs(twice / 2 + arcs);
        }

        /// <summary>
        /// A short fingerprint of an outline as it was written (vertex count, vertices to the millimetre, bulges to 0.001), so
        /// that a later reading can tell whether the user changed it (phase C3: "Recompute from walls" keeps changed outlines).
        /// </summary>
        public static string ShapeKey(double[][] polygon, double[] bulges)
        {
            int n = polygon == null ? 0 : polygon.Length;
            StringBuilder text = new StringBuilder();
            text.Append(n.ToString(CultureInfo.InvariantCulture));
            for (int i = 0; i < n; i++)
            {
                double bulge = bulges != null && i < bulges.Length ? bulges[i] : 0;
                text.Append(';').Append(Mm(polygon[i][0])).Append(',').Append(Mm(polygon[i][1])).Append(',')
                    .Append(Math.Round(bulge, 3, MidpointRounding.AwayFromZero).ToString("0.###", CultureInfo.InvariantCulture));
            }

            // FNV-1a, 64 bit: stable across runs, machines and both CADs (string.GetHashCode is not).
            ulong hash = 14695981039346656037UL;
            foreach (char ch in text.ToString())
            {
                hash ^= ch;
                hash *= 1099511628211UL;
            }

            return n.ToString(CultureInfo.InvariantCulture) + ":" + hash.ToString("x16", CultureInfo.InvariantCulture);
        }

        private static string Mm(double value)
        {
            double mm = Math.Round(value, 0, MidpointRounding.AwayFromZero);
            return (mm == 0 ? 0 : mm).ToString("0", CultureInfo.InvariantCulture);
        }

        /// <summary>Even-odd point in polygon (chords; arcs are ignored).</summary>
        public static bool Contains(double[][] polygon, double x, double y)
        {
            bool inside = false;
            for (int i = 0, j = polygon.Length - 1; i < polygon.Length; j = i++)
            {
                double xi = polygon[i][0], yi = polygon[i][1], xj = polygon[j][0], yj = polygon[j][1];
                if ((yi > y) != (yj > y) && x < (xj - xi) * (y - yi) / (yj - yi) + xi)
                    inside = !inside;
            }

            return inside;
        }

        /// <summary>True when two non-adjacent chords cross (a figure eight, a bow tie).</summary>
        public static bool SelfCrosses(double[][] polygon)
        {
            int n = polygon == null ? 0 : polygon.Length;
            if (n < 4)
                return false;
            for (int i = 0; i < n; i++)
            {
                for (int j = i + 1; j < n; j++)
                {
                    if (j == i + 1 || (i == 0 && j == n - 1))
                        continue;
                    if (SegmentsCross(polygon[i], polygon[(i + 1) % n], polygon[j], polygon[(j + 1) % n]))
                        return true;
                }
            }

            return false;
        }

        private static bool SegmentsCross(double[] p1, double[] p2, double[] p3, double[] p4)
        {
            double d1 = Side(p3, p4, p1), d2 = Side(p3, p4, p2), d3 = Side(p1, p2, p3), d4 = Side(p1, p2, p4);
            return ((d1 > 0 && d2 < 0) || (d1 < 0 && d2 > 0)) && ((d3 > 0 && d4 < 0) || (d3 < 0 && d4 > 0));
        }

        private static double Side(double[] a, double[] b, double[] p)
        {
            return (b[0] - a[0]) * (p[1] - a[1]) - (b[1] - a[1]) * (p[0] - a[0]);
        }

        /// <summary>A point inside the outline: its area centroid, else the middle of the longest inside stretch of a horizontal line through it.</summary>
        public static double[] InteriorPoint(double[][] polygon)
        {
            double twice = 0, cx = 0, cy = 0;
            for (int i = 0; i < polygon.Length; i++)
            {
                double[] a = polygon[i];
                double[] b = polygon[(i + 1) % polygon.Length];
                double cross = a[0] * b[1] - b[0] * a[1];
                twice += cross;
                cx += (a[0] + b[0]) * cross;
                cy += (a[1] + b[1]) * cross;
            }

            if (Math.Abs(twice) < 1e-9)
                return new[] { polygon[0][0], polygon[0][1] };
            cx /= 3 * twice;
            cy /= 3 * twice;
            if (Contains(polygon, cx, cy))
                return new[] { cx, cy };

            List<double> xs = new List<double>();
            for (int i = 0, j = polygon.Length - 1; i < polygon.Length; j = i++)
            {
                double xi = polygon[i][0], yi = polygon[i][1], xj = polygon[j][0], yj = polygon[j][1];
                if ((yi > cy) != (yj > cy))
                    xs.Add((xj - xi) * (cy - yi) / (yj - yi) + xi);
            }

            xs.Sort();
            double best = -1, bx = polygon[0][0];
            for (int k = 0; k + 1 < xs.Count; k += 2)
            {
                if (xs[k + 1] - xs[k] > best)
                {
                    best = xs[k + 1] - xs[k];
                    bx = (xs[k] + xs[k + 1]) / 2;
                }
            }

            return new[] { bx, cy };
        }

        /// <summary>The shortest distance from a point to the outline's sides (chords; arcs are ignored).</summary>
        public static double DistanceToOutline(double[][] polygon, double x, double y)
        {
            double best = double.MaxValue;
            if (polygon == null)
                return best;
            for (int i = 0; i < polygon.Length; i++)
            {
                double[] a = polygon[i];
                double[] b = polygon[(i + 1) % polygon.Length];
                double dx = b[0] - a[0], dy = b[1] - a[1];
                double length2 = dx * dx + dy * dy;
                double t = length2 < 1e-18 ? 0 : Math.Max(0, Math.Min(1, ((x - a[0]) * dx + (y - a[1]) * dy) / length2));
                double px = a[0] + t * dx - x, py = a[1] + t * dy - y;
                best = Math.Min(best, Math.Sqrt(px * px + py * py));
            }

            return best;
        }

        /// <summary>
        /// Phase C3 follow-up: the area in mm2 that two outlines have in common (chords; arcs are ignored). Exact for simple outlines,
        /// concave ones included: the boundary of the common part is the stretch of each outline that lies inside the other, so its area
        /// is the sum of x dy - y dx / 2 over those stretches (both outlines counter-clockwise). A stretch on the other's side counts once
        /// when both go the same way (the two lie on the same side of it) and not at all when they go opposite ways (they only touch).
        /// </summary>
        public static double OverlapMm2(double[][] a, double[][] b)
        {
            if (a == null || b == null || a.Length < 3 || b.Length < 3)
                return 0;
            double[] boxA = Bounds(a), boxB = Bounds(b);
            if (boxA[2] <= boxB[0] || boxB[2] <= boxA[0] || boxA[3] <= boxB[1] || boxB[3] <= boxA[1])
                return 0;

            // Near the origin, so that drawing coordinates in the millions keep their precision.
            double ox = a[0][0], oy = a[0][1];
            double[][] p = CounterClockwise(a, ox, oy), q = CounterClockwise(b, ox, oy);
            return Math.Max(0, InsideStretches(p, q, true) + InsideStretches(q, p, false));
        }

        /// <summary>
        /// True when two outlines overlap by more than <see cref="ReviewThresholds.OverlapMinM2"/> and by more than
        /// <see cref="ReviewThresholds.OverlapMinShare"/> of the smaller one (touching sides and thin slivers along a wall do not count).
        /// </summary>
        public static bool SignificantOverlap(double[][] a, double[][] b, out double overlapM2)
        {
            overlapM2 = OverlapMm2(a, b) / 1e6;
            if (overlapM2 <= ReviewThresholds.OverlapMinM2)
                return false;
            double smaller = Math.Min(AreaMm2(a, null), AreaMm2(b, null)) / 1e6;
            return overlapM2 > ReviewThresholds.OverlapMinShare * smaller;
        }

        private const double OnSideMm = 1e-3;

        private static double[] Bounds(double[][] polygon)
        {
            double[] box = { double.MaxValue, double.MaxValue, double.MinValue, double.MinValue };
            foreach (double[] v in polygon)
            {
                box[0] = Math.Min(box[0], v[0]);
                box[1] = Math.Min(box[1], v[1]);
                box[2] = Math.Max(box[2], v[0]);
                box[3] = Math.Max(box[3], v[1]);
            }

            return box;
        }

        private static double[][] CounterClockwise(double[][] polygon, double ox, double oy)
        {
            int n = polygon.Length;
            double[][] moved = new double[n][];
            double twice = 0;
            for (int i = 0; i < n; i++)
                moved[i] = new[] { polygon[i][0] - ox, polygon[i][1] - oy };
            for (int i = 0; i < n; i++)
                twice += moved[i][0] * moved[(i + 1) % n][1] - moved[(i + 1) % n][0] * moved[i][1];
            if (twice < 0)
                Array.Reverse(moved);
            return moved;
        }

        // Sum of x dy - y dx / 2 over the pieces of p's sides that lie inside q (and, when sharedCounts, on q's side going the same way).
        private static double InsideStretches(double[][] p, double[][] q, bool sharedCounts)
        {
            double sum = 0;
            for (int i = 0; i < p.Length; i++)
            {
                double[] a = p[i];
                double[] b = p[(i + 1) % p.Length];
                double dx = b[0] - a[0], dy = b[1] - a[1];
                double length = Math.Sqrt(dx * dx + dy * dy);
                if (length < OnSideMm)
                    continue;

                // Cut the side where q's sides cross it and where q's corners lie on it.
                List<double> cuts = new List<double> { 0, 1 };
                for (int j = 0; j < q.Length; j++)
                {
                    double[] c = q[j];
                    double[] e = q[(j + 1) % q.Length];
                    double ex = e[0] - c[0], ey = e[1] - c[1];
                    double denominator = dx * ey - dy * ex;
                    if (Math.Abs(denominator) > 1e-12 * length * Math.Sqrt(ex * ex + ey * ey))
                    {
                        double t = ((c[0] - a[0]) * ey - (c[1] - a[1]) * ex) / denominator;
                        double u = ((c[0] - a[0]) * dy - (c[1] - a[1]) * dx) / denominator;
                        if (t > 0 && t < 1 && u >= 0 && u <= 1)
                            cuts.Add(t);
                    }

                    double along = ((c[0] - a[0]) * dx + (c[1] - a[1]) * dy) / (length * length);
                    double off = Math.Abs((c[0] - a[0]) * dy - (c[1] - a[1]) * dx) / length;
                    if (off < OnSideMm && along > 0 && along < 1)
                        cuts.Add(along);
                }

                cuts.Sort();
                for (int k = 0; k + 1 < cuts.Count; k++)
                {
                    double t0 = cuts[k], t1 = cuts[k + 1];
                    if ((t1 - t0) * length < OnSideMm)
                        continue;
                    double mx = a[0] + dx * (t0 + t1) / 2, my = a[1] + dy * (t0 + t1) / 2;
                    int side = OnSide(q, mx, my, dx / length, dy / length);
                    bool inside = side == 0 ? Contains(q, mx, my) : side > 0 && sharedCounts;
                    if (!inside)
                        continue;
                    double x0 = a[0] + dx * t0, y0 = a[1] + dy * t0, x1 = a[0] + dx * t1, y1 = a[1] + dy * t1;
                    sum += (x0 * y1 - x1 * y0) / 2;
                }
            }

            return sum;
        }

        // 1 when the point lies on a side of q that runs the same way as (ux, uy), -1 the opposite way, 0 when it is on no side along it.
        private static int OnSide(double[][] q, double x, double y, double ux, double uy)
        {
            for (int j = 0; j < q.Length; j++)
            {
                double[] c = q[j];
                double[] e = q[(j + 1) % q.Length];
                double ex = e[0] - c[0], ey = e[1] - c[1];
                double length = Math.Sqrt(ex * ex + ey * ey);
                if (length < OnSideMm)
                    continue;
                ex /= length;
                ey /= length;
                if (Math.Abs(ux * ey - uy * ex) > 1e-6)
                    continue;
                double along = (x - c[0]) * ex + (y - c[1]) * ey;
                double off = Math.Abs((x - c[0]) * ey - (y - c[1]) * ex);
                if (off < OnSideMm && along > -OnSideMm && along < length + OnSideMm)
                    return ux * ex + uy * ey > 0 ? 1 : -1;
            }

            return 0;
        }
    }

    /// <summary>Limits behind the warning flags (assumptions, shown in the window's tooltip text).</summary>
    public static class ReviewThresholds
    {
        /// <summary>A "DT. x M2" label that differs from the outline's area by more than this share is flagged.</summary>
        public const double LabelAreaTolerance = 0.15;

        /// <summary>A room at least this large may be two rooms joined through a bridged opening.</summary>
        public const double LargeRoomM2 = 150;

        /// <summary>A room smaller than this is flagged (a closet, or a wall cavity that got through).</summary>
        public const double SmallRoomM2 = 2.0;

        /// <summary>Shafts above this size are unusual (arch_rooms.py: shaft_max_area_m2).</summary>
        public const double LargeShaftM2 = 6.0;

        /// <summary>An outline under this area is not written.</summary>
        public const double MinWritableM2 = 0.01;

        /// <summary>
        /// Two rows that have more than this area in common (and more than <see cref="OverlapMinShare"/> of the smaller) are both
        /// flagged "overlaps room ..." (decision 30/11). Touching sides give 0; a 40 mm sliver along a 10 m wall gives 0.4.
        /// </summary>
        public const double OverlapMinM2 = 0.5;

        /// <summary>The overlap must also exceed this share of the smaller row's area (so slivers along long walls of big rooms do not count).</summary>
        public const double OverlapMinShare = 0.02;

        /// <summary>
        /// "Recompute from walls" carries a renamed row's name to the room found again only when the row's inner point lies at least this
        /// far from every outline found again (closer, it is on or next to a new wall or split line, so which side it belongs to is a guess).
        /// </summary>
        public const double CarryNameEdgeMm = 100;
    }

    /// <summary>Warning texts of the rows that other code looks for.</summary>
    public static class ReviewFlags
    {
        /// <summary>Phase C3: a shaft that arch_rooms.py found by its text (HKT, gen, shaft) or size, with no X mark inside.</summary>
        public const string ShaftWithoutX = "hộp kỹ thuật không có dấu X: cần kiểm tra";

        /// <summary>Decision 30/11: a row that was only renamed, whose name "Recompute from walls" could not carry to a room found again.</summary>
        public const string NameNotCarried = "tên chưa chuyển sang phòng tìm lại: cần kiểm tra";

        /// <summary>Decision 30/11: followed by the ids of the other rows ("overlaps room R3, U1").</summary>
        public const string OverlapsPrefix = "chồng lên phòng ";
    }

    // ---- docs/ROOM_ORDER_PLAN.md: floors, the order of the review lists and the room ids "<floor><seq>"

    /// <summary>A floor frame the user drew on layer HVAC-FLOOR: a closed outline and the text inside it that names the floor (or null).</summary>
    public sealed class FloorFrame
    {
        public double[][] Polygon;
        public string Text;
    }

    /// <summary>The floors of a set of outlines and their order (see <see cref="RoomOrder.Layout"/>).</summary>
    public sealed class FloorLayout
    {
        /// <summary>The input indexes in list order: floors left to right then top to bottom, rows top to bottom, left to right.</summary>
        public int[] Order = new int[0];

        /// <summary>Per input index: the floor number (the one printed in the ids).</summary>
        public int[] Floor = new int[0];

        /// <summary>Per input index: the 0-based place of its floor in the floor order.</summary>
        public int[] FloorIndex = new int[0];

        /// <summary>Per floor (in floor order): its number, and true when the number came from a frame's text.</summary>
        public int[] FloorNumbers = new int[0];
        public bool[] FloorFramed = new bool[0];

        /// <summary>Per floor (in floor order): true when the number came from the ids of the committed rooms on it (O5).</summary>
        public bool[] FloorFromIds = new bool[0];

        /// <summary>Per committed room given to the layout (aligned with that list): the 0-based place of its floor, -1 without an outline.</summary>
        public int[] CommittedFloorIndex = new int[0];

        public readonly List<string> Warnings = new List<string>();
    }

    /// <summary>
    /// A committed room of the drawing that stays (docs/ROOM_ORDER_PLAN.md, O5): its id is taken, and its outline (when it has one; a
    /// label alone gives only the id) takes part in the floor layout as context: it chains floors and names a floor by its ids, but it
    /// is not listed and gets no new id.
    /// </summary>
    public sealed class CommittedRoom
    {
        public string Id;
        public double[][] Polygon;
        public double[] Point;
    }

    /// <summary>A reopened room renumbered at Commit: old and new id, its outline when reopened (snapshot) and as committed now (O5).</summary>
    public sealed class RoomIdChange
    {
        public string OldId;
        public string NewId;
        public double[][] OldPolygon;
        public double[][] NewPolygon;
    }

    /// <summary>
    /// Floors, list order and room ids of the room review (docs/ROOM_ORDER_PLAN.md). One rule for the rooms the python run found, the
    /// rooms the user draws, the review list, Commit and HVACLOADUNITS. No CAD API: the CAD side reads the frames and passes outlines.
    /// </summary>
    public static class RoomOrder
    {
        /// <summary>Two rooms whose boxes are closer than this (mm) are on one floor when no frame says otherwise.</summary>
        public const double DefaultGapMm = 4000;

        public const double MinGapMm = 100;
        public const double MaxGapMm = 100000;

        /// <summary>The first integer (1 to 999) in the text of a frame ("T3", "TẦNG 3", "3F" give 3), or -1.</summary>
        public static int FirstInteger(string text)
        {
            if (string.IsNullOrEmpty(text))
                return -1;
            int start = -1;
            for (int i = 0; i <= text.Length; i++)
            {
                bool digit = i < text.Length && text[i] >= '0' && text[i] <= '9';
                if (digit && start < 0)
                    start = i;
                if (!digit && start >= 0)
                {
                    string number = text.Substring(start, i - start);
                    int value;
                    if (number.Length <= 3 && int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out value) && value >= 1)
                        return value;
                    return -1;
                }
            }

            return -1;
        }

        /// <summary>MText contents without formatting codes (\P, \f...;, \H...;, braces).</summary>
        public static string PlainMText(string contents)
        {
            if (string.IsNullOrEmpty(contents))
                return "";
            StringBuilder text = new StringBuilder();
            for (int i = 0; i < contents.Length; i++)
            {
                char ch = contents[i];
                if (ch == '{' || ch == '}')
                    continue;
                if (ch != '\\' || i + 1 >= contents.Length)
                {
                    text.Append(ch);
                    continue;
                }

                char code = contents[i + 1];
                if (code == '\\' || code == '{' || code == '}')
                {
                    text.Append(code);
                    i++;
                }
                else if (code == 'P' || code == 'p' || code == 'N' || code == '~')
                {
                    text.Append(' ');
                    i++;
                }
                else
                {
                    int end = contents.IndexOf(';', i + 2);
                    if (char.IsLetter(code) && end > 0)
                        i = end;
                    else
                        i++;
                }
            }

            return text.ToString();
        }

        /// <summary>"101": the floor number and a sequence number of <paramref name="digits"/> digits at least.</summary>
        public static string FormatId(int floor, int seq, int digits)
        {
            return floor.ToString(CultureInfo.InvariantCulture) + seq.ToString("D" + digits.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
        }

        /// <summary>The digits of the sequence on a floor holding this many rooms: 2, or 3 above 99 rooms.</summary>
        public static int DigitsFor(int roomsOnFloor)
        {
            return roomsOnFloor > 99 ? 3 : 2;
        }

        /// <summary>The first id of a floor that is not taken (the sequence starts at 1).</summary>
        public static string NextFreeId(int floor, int roomsOnFloor, ICollection<string> taken)
        {
            int digits = DigitsFor(roomsOnFloor);
            for (int seq = 1; ; seq++)
            {
                string id = FormatId(floor, seq, digits);
                if (taken == null || !taken.Contains(id))
                    return id;
            }
        }

        /// <summary>
        /// Ids for items already in list order: per floor 1, 2, 3... skipping the taken ids (and the ones given out here). The result
        /// is aligned with <paramref name="floors"/> (the floor number of each item).
        /// </summary>
        public static string[] AssignIds(IList<int> floors, ICollection<string> taken)
        {
            Dictionary<int, int> count = new Dictionary<int, int>();
            foreach (int floor in floors)
            {
                int c;
                count.TryGetValue(floor, out c);
                count[floor] = c + 1;
            }

            HashSet<string> used = new HashSet<string>(taken ?? new string[0], StringComparer.Ordinal);
            Dictionary<int, int> next = new Dictionary<int, int>();
            string[] ids = new string[floors.Count];
            for (int i = 0; i < floors.Count; i++)
            {
                int floor = floors[i];
                int seq;
                next.TryGetValue(floor, out seq);
                int digits = DigitsFor(count[floor]);
                string id;
                do
                {
                    seq++;
                    id = FormatId(floor, seq, digits);
                }
                while (used.Contains(id));
                next[floor] = seq;
                used.Add(id);
                ids[i] = id;
            }

            return ids;
        }

        /// <summary>
        /// Gives the rooms their ids: the list is put in list order (<see cref="Layout"/>) and every room gets "&lt;floor&gt;&lt;seq&gt;".
        /// The rooms' own ids (python's R1...) are replaced. Returns the layout (aligned with the list as it was before).
        /// </summary>
        public static FloorLayout AssignRoomIds(List<RoomItem> rooms, IList<FloorFrame> frames, double gapMm)
        {
            return AssignRoomIds(rooms, frames, gapMm, null);
        }

        /// <summary>
        /// As above with the committed rooms that stay in the drawing (O5): they place and number the floors (<see cref="Layout(IList{double[][]}, IList{double[]}, IList{FloorFrame}, double, IList{CommittedRoom}, IList{string})"/>)
        /// and their ids are skipped.
        /// </summary>
        public static FloorLayout AssignRoomIds(List<RoomItem> rooms, IList<FloorFrame> frames, double gapMm, IList<CommittedRoom> committed)
        {
            List<double[][]> polygons = new List<double[][]>();
            List<double[]> points = new List<double[]>();
            foreach (RoomItem room in rooms)
            {
                polygons.Add(room.Polygon);
                bool ok = room.Polygon != null && room.Polygon.Length >= 3;
                double[] label = room.LabelPoint;
                points.Add(!ok ? null
                    : label != null && label.Length >= 2 && ReviewGeometry.Contains(room.Polygon, label[0], label[1]) ? label
                    : ReviewGeometry.InteriorPoint(room.Polygon));
            }

            FloorLayout layout = Layout(polygons, points, frames, gapMm, committed, null);
            List<RoomItem> sorted = new List<RoomItem>();
            List<int> floors = new List<int>();
            foreach (int index in layout.Order)
            {
                sorted.Add(rooms[index]);
                floors.Add(layout.Floor[index]);
            }

            string[] ids = AssignIds(floors, TakenIds(committed));
            for (int i = 0; i < sorted.Count; i++)
                sorted[i].Id = ids[i];
            rooms.Clear();
            rooms.AddRange(sorted);
            return layout;
        }

        /// <summary>The ids of the committed rooms (labels without an outline too), the ones no new room may take.</summary>
        public static HashSet<string> TakenIds(IEnumerable<CommittedRoom> committed)
        {
            HashSet<string> ids = new HashSet<string>(StringComparer.Ordinal);
            if (committed != null)
            {
                foreach (CommittedRoom room in committed)
                {
                    if (room != null && !string.IsNullOrEmpty(room.Id))
                        ids.Add(room.Id);
                }
            }

            return ids;
        }

        /// <summary>
        /// The floor number that the ids of a floor's committed rooms show (O5): an id "&lt;floor&gt;&lt;2 or 3 digits&gt;" (101, 1001) votes for
        /// its floor; "1001" can be floor 10 (2 digits) or floor 1 (3 digits) and votes for both, a tie goes to 2 digits unless the floor
        /// holds more than 99 ids. The winner needs more than half of the ids (legacy R&lt;n&gt; ids vote for nothing). Returns -1 when none.
        /// </summary>
        public static int FloorFromIds(IList<string> ids)
        {
            if (ids == null || ids.Count == 0)
                return -1;
            Dictionary<int, int> two = new Dictionary<int, int>();
            Dictionary<int, int> three = new Dictionary<int, int>();
            int total = 0;
            foreach (string raw in ids)
            {
                if (string.IsNullOrEmpty(raw))
                    continue;
                total++;
                string id = raw.Trim();
                if (id.Length < 3 || !AllDigits(id))
                    continue;
                Vote(two, id.Substring(0, id.Length - 2));
                if (id.Length >= 4)
                    Vote(three, id.Substring(0, id.Length - 3));
            }

            bool preferThree = total > 99;
            int best = -1, bestVotes = 0, bestPreferred = 0;
            HashSet<int> numbers = new HashSet<int>(two.Keys);
            numbers.UnionWith(three.Keys);
            List<int> sorted = new List<int>(numbers);
            sorted.Sort();
            foreach (int number in sorted)
            {
                int a, b;
                two.TryGetValue(number, out a);
                three.TryGetValue(number, out b);
                int votes = a + b;
                int preferred = preferThree ? b : a;
                if (votes > bestVotes || (votes == bestVotes && preferred > bestPreferred))
                {
                    best = number;
                    bestVotes = votes;
                    bestPreferred = preferred;
                }
            }

            return best > 0 && bestVotes * 2 > total ? best : -1;
        }

        private static bool AllDigits(string text)
        {
            foreach (char ch in text)
            {
                if (ch < '0' || ch > '9')
                    return false;
            }

            return true;
        }

        private static void Vote(Dictionary<int, int> votes, string prefix)
        {
            int number;
            if (prefix.Length == 0 || prefix.Length > 3 || prefix[0] == '0'
                || !int.TryParse(prefix, NumberStyles.None, CultureInfo.InvariantCulture, out number) || number < 1)
                return;
            int n;
            votes.TryGetValue(number, out n);
            votes[number] = n + 1;
        }

        private sealed class Group
        {
            internal readonly List<int> Items = new List<int>();
            internal int Frame = -1;
            internal bool Invalid;
            internal double MinX = double.MaxValue, MinY = double.MaxValue, MaxX = double.MinValue, MaxY = double.MinValue;
            internal int Number;
            internal bool Framed;
            internal bool FromIds;
            internal readonly List<string> Ids = new List<string>();        // of the committed rooms (context)
            internal readonly List<string> ItemIds = new List<string>();    // of the outlines laid out (reopened rooms, HVACLOADUNITS rows)
        }

        /// <summary>
        /// The floors of the outlines and the list order. A point (the label point, else an interior point: <paramref name="points"/>
        /// may be null or hold nulls) inside a frame puts the outline on that floor (the smallest frame wins); the others are chained into
        /// floors when their boxes are less than <paramref name="gapMm"/> apart. Floors go left to right (floors whose X ranges overlap
        /// by more than half of the narrower one form a column, top first), inside a floor rows go top to bottom (a row is half the median
        /// height thick) and left to right. An outline with fewer than 3 vertices has no place: it is last, on a floor of its own.
        /// </summary>
        public static FloorLayout Layout(IList<double[][]> polygons, IList<double[]> points, IList<FloorFrame> frames, double gapMm)
        {
            return Layout(polygons, points, frames, gapMm, null, null);
        }

        /// <summary>
        /// As above with context (O5). <paramref name="committed"/>: the committed rooms that stay in the drawing; their outlines join the
        /// frame assignment, the gap chaining and the floor order, but they are not in <see cref="FloorLayout.Order"/>. A floor without a
        /// frame number whose ids show a floor number (<see cref="FloorFromIds"/>: the committed rooms' ids and <paramref name="itemIds"/>,
        /// the ids of the outlines themselves when they are committed rooms too, or null) keeps that number; frame numbers win. The other
        /// floors get the free numbers 1, 2, ... in floor order.
        /// </summary>
        public static FloorLayout Layout(IList<double[][]> itemPolygons, IList<double[]> itemPoints, IList<FloorFrame> frames, double gapMm,
            IList<CommittedRoom> committed, IList<string> itemIds)
        {
            int n = itemPolygons.Count;
            List<double[][]> polygons = new List<double[][]>(itemPolygons);
            List<double[]> points = new List<double[]>();
            List<string> voteIds = new List<string>();
            for (int i = 0; i < n; i++)
            {
                points.Add(itemPoints != null && i < itemPoints.Count ? itemPoints[i] : null);
                voteIds.Add(itemIds != null && i < itemIds.Count ? itemIds[i] : null);
            }

            int[] committedAt = new int[committed == null ? 0 : committed.Count];
            for (int c = 0; c < committedAt.Length; c++)
            {
                CommittedRoom room = committed[c];
                committedAt[c] = -1;
                if (room == null || room.Polygon == null || room.Polygon.Length < 3)
                    continue;
                committedAt[c] = polygons.Count;
                polygons.Add(room.Polygon);
                points.Add(room.Point);
                voteIds.Add(room.Id);
            }

            int m = polygons.Count;
            double gap = gapMm >= MinGapMm && gapMm <= MaxGapMm ? gapMm : DefaultGapMm;
            FloorLayout result = new FloorLayout { Order = new int[n], Floor = new int[n], FloorIndex = new int[n] };
            double[][] box = new double[m][];
            for (int i = 0; i < m; i++)
            {
                double[][] polygon = polygons[i];
                if (polygon == null || polygon.Length < 3)
                    continue;
                double[] b = { double.MaxValue, double.MaxValue, double.MinValue, double.MinValue };
                foreach (double[] p in polygon)
                {
                    b[0] = Math.Min(b[0], p[0]);
                    b[1] = Math.Min(b[1], p[1]);
                    b[2] = Math.Max(b[2], p[0]);
                    b[3] = Math.Max(b[3], p[1]);
                }

                box[i] = b;
            }

            // Frames, smallest first.
            List<int> frameOrder = new List<int>();
            if (frames != null)
            {
                for (int f = 0; f < frames.Count; f++)
                {
                    if (frames[f] != null && frames[f].Polygon != null && frames[f].Polygon.Length >= 3)
                        frameOrder.Add(f);
                }

                frameOrder.Sort((a, b) =>
                {
                    int byArea = ReviewGeometry.AreaMm2(frames[a].Polygon, null).CompareTo(ReviewGeometry.AreaMm2(frames[b].Polygon, null));
                    return byArea != 0 ? byArea : a.CompareTo(b);
                });
            }

            int[] frameOf = new int[m];
            for (int i = 0; i < m; i++)
            {
                frameOf[i] = -1;
                if (box[i] == null || frameOrder.Count == 0)
                    continue;
                double[] p = points != null && i < points.Count ? points[i] : null;
                if (p == null || p.Length < 2)
                    p = ReviewGeometry.InteriorPoint(polygons[i]);
                foreach (int f in frameOrder)
                {
                    if (ReviewGeometry.Contains(frames[f].Polygon, p[0], p[1]))
                    {
                        frameOf[i] = f;
                        break;
                    }
                }
            }

            // Chain the rest by the distance of their boxes.
            int[] parent = new int[m];
            for (int i = 0; i < m; i++)
                parent[i] = i;
            for (int i = 0; i < m; i++)
            {
                if (box[i] == null || frameOf[i] >= 0)
                    continue;
                for (int j = i + 1; j < m; j++)
                {
                    if (box[j] == null || frameOf[j] >= 0)
                        continue;
                    double dx = Math.Max(0, Math.Max(box[i][0], box[j][0]) - Math.Min(box[i][2], box[j][2]));
                    double dy = Math.Max(0, Math.Max(box[i][1], box[j][1]) - Math.Min(box[i][3], box[j][3]));
                    if (dx < gap && dy < gap && Math.Sqrt(dx * dx + dy * dy) < gap)
                    {
                        int a = Find(parent, i), b = Find(parent, j);
                        if (a != b)
                            parent[Math.Max(a, b)] = Math.Min(a, b);
                    }
                }
            }

            List<Group> groups = new List<Group>();
            Dictionary<int, Group> byFrame = new Dictionary<int, Group>();
            Dictionary<int, Group> byRoot = new Dictionary<int, Group>();
            Group invalid = null;
            for (int i = 0; i < m; i++)
            {
                Group group;
                if (box[i] == null)
                {
                    if (invalid == null)
                    {
                        invalid = new Group { Invalid = true };
                        groups.Add(invalid);
                    }

                    group = invalid;
                }
                else if (frameOf[i] >= 0)
                {
                    if (!byFrame.TryGetValue(frameOf[i], out group))
                    {
                        byFrame[frameOf[i]] = group = new Group { Frame = frameOf[i] };
                        groups.Add(group);
                    }
                }
                else
                {
                    int root = Find(parent, i);
                    if (!byRoot.TryGetValue(root, out group))
                    {
                        byRoot[root] = group = new Group();
                        groups.Add(group);
                    }
                }

                group.Items.Add(i);
                if (voteIds[i] != null)
                    (i < n ? group.ItemIds : group.Ids).Add(voteIds[i]);
                if (box[i] != null)
                {
                    group.MinX = Math.Min(group.MinX, box[i][0]);
                    group.MinY = Math.Min(group.MinY, box[i][1]);
                    group.MaxX = Math.Max(group.MaxX, box[i][2]);
                    group.MaxY = Math.Max(group.MaxY, box[i][3]);
                }
            }

            List<Group> floors = OrderFloors(groups);
            NumberFloors(floors, frames, result.Warnings);

            List<int> order = new List<int>();
            int[] floorIndexAll = new int[m];
            result.FloorNumbers = new int[floors.Count];
            result.FloorFramed = new bool[floors.Count];
            result.FloorFromIds = new bool[floors.Count];
            for (int fi = 0; fi < floors.Count; fi++)
            {
                Group floor = floors[fi];
                result.FloorNumbers[fi] = floor.Number;
                result.FloorFramed[fi] = floor.Framed;
                result.FloorFromIds[fi] = floor.FromIds;
                foreach (int item in OrderRooms(floor, box))
                {
                    floorIndexAll[item] = fi;
                    if (item >= n)
                        continue;       // a committed room: context only
                    order.Add(item);
                    result.Floor[item] = floor.Number;
                    result.FloorIndex[item] = fi;
                }
            }

            result.Order = order.ToArray();
            result.CommittedFloorIndex = new int[committedAt.Length];
            for (int c = 0; c < committedAt.Length; c++)
                result.CommittedFloorIndex[c] = committedAt[c] < 0 ? -1 : floorIndexAll[committedAt[c]];
            return result;
        }

        private static int Find(int[] parent, int i)
        {
            while (parent[i] != i)
            {
                parent[i] = parent[parent[i]];
                i = parent[i];
            }

            return i;
        }

        // Columns of floors that overlap in X (top first inside a column), the columns left to right, the floor of invalid outlines last.
        private static List<Group> OrderFloors(List<Group> groups)
        {
            List<Group> valid = new List<Group>();
            Group invalid = null;
            foreach (Group group in groups)
            {
                if (group.Invalid)
                    invalid = group;
                else
                    valid.Add(group);
            }

            int[] parent = new int[valid.Count];
            for (int i = 0; i < parent.Length; i++)
                parent[i] = i;
            for (int i = 0; i < valid.Count; i++)
            {
                for (int j = i + 1; j < valid.Count; j++)
                {
                    double overlap = Math.Min(valid[i].MaxX, valid[j].MaxX) - Math.Max(valid[i].MinX, valid[j].MinX);
                    double narrow = Math.Min(valid[i].MaxX - valid[i].MinX, valid[j].MaxX - valid[j].MinX);
                    if (overlap >= 0 && overlap > 0.5 * narrow)
                    {
                        int a = Find(parent, i), b = Find(parent, j);
                        if (a != b)
                            parent[Math.Max(a, b)] = Math.Min(a, b);
                    }
                }
            }

            Dictionary<int, List<Group>> columns = new Dictionary<int, List<Group>>();
            List<int> roots = new List<int>();
            for (int i = 0; i < valid.Count; i++)
            {
                int root = Find(parent, i);
                List<Group> column;
                if (!columns.TryGetValue(root, out column))
                {
                    columns[root] = column = new List<Group>();
                    roots.Add(root);
                }

                column.Add(valid[i]);
            }

            roots.Sort((a, b) =>
            {
                int byX = ColumnMinX(columns[a]).CompareTo(ColumnMinX(columns[b]));
                return byX != 0 ? byX : a.CompareTo(b);
            });
            List<Group> floors = new List<Group>();
            foreach (int root in roots)
            {
                List<Group> column = columns[root];
                column.Sort((a, b) =>
                {
                    int byY = b.MaxY.CompareTo(a.MaxY);
                    return byY != 0 ? byY : a.MinX.CompareTo(b.MinX);
                });
                floors.AddRange(column);
            }

            if (invalid != null)
                floors.Add(invalid);
            return floors;
        }

        private static double ColumnMinX(List<Group> column)
        {
            double min = double.MaxValue;
            foreach (Group group in column)
                min = Math.Min(min, group.MinX);
            return min;
        }

        // The frame's number when its text has one (a duplicate warns), then 1, 2, ... in floor order for the others.
        private static void NumberFloors(List<Group> floors, IList<FloorFrame> frames, List<string> warnings)
        {
            HashSet<int> used = new HashSet<int>();
            foreach (Group floor in floors)
            {
                if (floor.Frame < 0)
                    continue;
                string text = frames[floor.Frame].Text;
                int number = FirstInteger(text);
                if (number < 0)
                {
                    if (!string.IsNullOrWhiteSpace(text))
                        warnings.Add("floor frame text \"" + text.Trim() + "\" has no number from 1 to 999: the floor is numbered by its place");
                    continue;
                }

                if (used.Contains(number))
                {
                    warnings.Add("two floor frames are numbered " + number.ToString(CultureInfo.InvariantCulture) + ": the later one is numbered by its place");
                    continue;
                }

                used.Add(number);
                floor.Number = number;
                floor.Framed = true;
            }

            // O5: a floor of committed rooms keeps the number their ids show (101... is floor 1); frame numbers win. First the ids of the
            // committed rooms that stay (context), then, for the floors still without a number, the ids of the outlines themselves.
            for (int pass = 0; pass < 2; pass++)
            {
                foreach (Group floor in floors)
                {
                    List<string> ids = pass == 0 ? floor.Ids : floor.ItemIds;
                    if (floor.Number > 0 || floor.Invalid || ids.Count == 0)
                        continue;
                    int number = FloorFromIds(ids);
                    if (number < 1 || number > 999)
                        continue;
                    if (used.Contains(number))
                    {
                        if (pass == 0)
                            warnings.Add("the committed rooms of a floor have ids of floor " + number.ToString(CultureInfo.InvariantCulture)
                                + ", which another floor already has: that floor is numbered by its place");
                        continue;
                    }

                    used.Add(number);
                    floor.Number = number;
                    floor.FromIds = true;
                }
            }

            int next = 1;
            foreach (Group floor in floors)
            {
                if (floor.Number > 0)
                    continue;
                while (used.Contains(next))
                    next++;
                floor.Number = next;
                used.Add(next);
            }
        }

        // Rows top to bottom (a row is half the median box height thick), left to right inside a row.
        private static List<int> OrderRooms(Group floor, double[][] box)
        {
            List<int> items = new List<int>(floor.Items);
            if (floor.Invalid)
                return items;
            List<double> heights = new List<double>();
            foreach (int item in items)
                heights.Add(box[item][3] - box[item][1]);
            heights.Sort();
            double median = heights.Count == 0 ? 0 : heights[heights.Count / 2];
            double tolerance = Math.Max(median / 2, 1.0);
            items.Sort((a, b) =>
            {
                int byY = ((box[b][1] + box[b][3]) / 2).CompareTo((box[a][1] + box[a][3]) / 2);
                return byY != 0 ? byY : a.CompareTo(b);
            });
            List<int> ordered = new List<int>();
            for (int start = 0; start < items.Count;)
            {
                double top = (box[items[start]][1] + box[items[start]][3]) / 2;
                int end = start;
                while (end < items.Count && top - (box[items[end]][1] + box[items[end]][3]) / 2 <= tolerance)
                    end++;
                List<int> row = items.GetRange(start, end - start);
                row.Sort((a, b) =>
                {
                    int byX = ((box[a][0] + box[a][2]) / 2).CompareTo((box[b][0] + box[b][2]) / 2);
                    return byX != 0 ? byX : a.CompareTo(b);
                });
                ordered.AddRange(row);
                start = end;
            }

            return ordered;
        }
    }

    public enum ReviewEditKind
    {
        Rename,
        SetKind,
        Delete,
        Add,
        MoveVertex,

        /// <summary>Phase C3: a new row from the closed boundary around a point (the CAD's -BOUNDARY), the user's "Add room".</summary>
        AddBoundary,

        /// <summary>Phase C3: a new row copied from a closed polyline of the drawing (any layer but the draft layer).</summary>
        AddFromPolyline,

        /// <summary>Phase C3: "Recompute from walls": arch_rooms.py runs again on the same area; the rows the user changed stay.</summary>
        Recompute,

        /// <summary>Test mode only: a line on HVAC-ROOM-SPLIT, as the user draws one before "Recompute from walls".</summary>
        DrawSplit
    }

    /// <summary>One change to a draft that the CAD side makes in the drawing (inside the hidden command).</summary>
    public sealed class ReviewEdit
    {
        public ReviewEditKind Kind;
        public string Id;
        public string Name;
        public string RoomKind;
        public double[][] Points;
        public int Index;
        public double X;
        public double Y;

        /// <summary>The id given to a new outline (Add).</summary>
        public string NewId;

        public string Describe()
        {
            switch (Kind)
            {
                case ReviewEditKind.Rename:
                    return "rename " + Id;
                case ReviewEditKind.SetKind:
                    return "set " + Id + " to " + RoomKind;
                case ReviewEditKind.Delete:
                    return "delete " + Id;
                case ReviewEditKind.Add:
                    return "add " + NewId;
                case ReviewEditKind.AddBoundary:
                    return "add a room around a point";
                case ReviewEditKind.AddFromPolyline:
                    return "add a room from a polyline";
                case ReviewEditKind.Recompute:
                    return "recompute from walls";
                case ReviewEditKind.DrawSplit:
                    return "draw a split line";
                default:
                    return "move vertex " + Index + " of " + Id;
            }
        }
    }

    /// <summary>What Commit would write: the rooms with their final data, and the drafts that cannot be written.</summary>
    public sealed class ReviewCommit
    {
        public readonly List<DraftRoom> Drafts = new List<DraftRoom>();
        public readonly List<RoomItem> Rooms = new List<RoomItem>();
        public readonly List<DraftRoom> Skipped = new List<DraftRoom>();

        /// <summary>Old row id to the id Commit writes (every row of <see cref="Rooms"/> that was renumbered; docs/ROOM_ORDER_PLAN.md).</summary>
        public readonly Dictionary<string, string> IdMap = new Dictionary<string, string>(StringComparer.Ordinal);
    }

    /// <summary>The review state: the drafts read from the drawing, their flags, and the planning of edits.</summary>
    public sealed class ReviewModel
    {
        private readonly List<DraftRoom> _rooms = new List<DraftRoom>();
        private readonly Dictionary<string, string> _assigned = new Dictionary<string, string>(StringComparer.Ordinal);

        /// <summary>Text height of the labels, from the HVACROOMS dialog (stored in each draft's tag).</summary>
        public double TextHeight = 250;

        /// <summary>The area the HVACROOMS run searched (four corners), or null; earlier rooms inside it are replaced at Commit.</summary>
        public double[][] Region;

        public IList<DraftRoom> Rooms
        {
            get { return _rooms; }
        }

        public DraftRoom Find(string id)
        {
            if (id == null)
                return null;
            foreach (DraftRoom room in _rooms)
            {
                if (string.Equals(room.Id, id, StringComparison.Ordinal))
                    return room;
            }

            return null;
        }

        public int RoomCount
        {
            get
            {
                int n = 0;
                foreach (DraftRoom room in _rooms)
                    n += room.IsShaft ? 0 : 1;
                return n;
            }
        }

        public int ShaftCount
        {
            get { return _rooms.Count - RoomCount; }
        }

        public double TotalAreaM2
        {
            get
            {
                double total = 0;
                foreach (DraftRoom room in _rooms)
                    total += room.AreaM2;
                return total;
            }
        }

        /// <summary>"24 rooms, 3 shafts, 612.4 m2".</summary>
        public string Summary()
        {
            return string.Format(CultureInfo.InvariantCulture, "{0} rooms, {1} shafts, {2:0.0} m2", RoomCount, ShaftCount, TotalAreaM2);
        }

        /// <summary>
        /// Replaces the rooms with what the drawing holds now. A draft without an id (an outline the user drew on the draft
        /// layer) or with an id another draft already has (a copy) gets a user id, remembered for its Key as long as this
        /// model lives, so the row keeps its name in the list while the drawing changes.
        /// </summary>
        public void Sync(IList<DraftRoom> fromDrawing)
        {
            _overlaps = null;
            _rooms.Clear();
            HashSet<string> taken = new HashSet<string>(StringComparer.Ordinal);
            List<DraftRoom> needId = new List<DraftRoom>();
            foreach (DraftRoom read in fromDrawing)
            {
                DraftRoom room = read.Copy();
                string mapped;
                if (room.Key != null && _assigned.TryGetValue(room.Key, out mapped))
                    room.Id = mapped;
                if (string.IsNullOrWhiteSpace(room.Id) || taken.Contains(room.Id))
                {
                    room.Id = null;
                    needId.Add(room);
                }
                else
                {
                    taken.Add(room.Id);
                }

                _rooms.Add(room);
            }

            // Floors and list order first (they only need the outlines), then the ids of the rows that have none: the next free number
            // of the floor that holds the row (docs/ROOM_ORDER_PLAN.md; it used to be U<n>).
            Relayout();
            foreach (DraftRoom room in _rooms)
            {
                if (!needId.Contains(room))
                    continue;
                room.Id = NextFreeIdOnFloor(room.Floor, taken, null, 0);
                taken.Add(room.Id);
                if (room.Key != null)
                    _assigned[room.Key] = room.Id;
                if (string.IsNullOrEmpty(room.Source))
                    room.Source = DraftRoom.SourceUser;
            }
        }

        /// <summary>The floor frames the CAD side read from layer HVAC-FLOOR (the list order and the ids use them).</summary>
        public IList<FloorFrame> Frames = new List<FloorFrame>();

        /// <summary>Rooms closer than this (mm) are on one floor when no frame says otherwise.</summary>
        public double FloorGapMm = RoomOrder.DefaultGapMm;

        /// <summary>What the last floor layout said (duplicate frame numbers, frame text without a number).</summary>
        public readonly List<string> FloorWarnings = new List<string>();

        /// <summary>
        /// O5: the committed rooms of the drawing that stay at Commit (outside the replace box, not reopened), read by the CAD side. They
        /// place and number the floors (a floor of committed rooms 101... stays floor 1) and their ids are never given to a row. Set it
        /// before <see cref="Sync"/>, or with <see cref="UseCommitted"/>.
        /// </summary>
        public IList<CommittedRoom> Committed = new List<CommittedRoom>();

        /// <summary>Replaces the committed context and lays the rows out again (floors and order; ids are not changed).</summary>
        public void UseCommitted(IList<CommittedRoom> committed)
        {
            Committed = committed ?? new List<CommittedRoom>();
            _overlaps = null;
            Relayout();
        }

        // Floors and order of the rows: sets each row's Floor and puts the list in list order.
        private void Relayout()
        {
            FloorLayout layout = LayoutOf(null);
            List<DraftRoom> sorted = new List<DraftRoom>();
            foreach (int index in layout.Order)
            {
                _rooms[index].Floor = layout.Floor[index];
                sorted.Add(_rooms[index]);
            }

            _rooms.Clear();
            _rooms.AddRange(sorted);
            FloorWarnings.Clear();
            FloorWarnings.AddRange(layout.Warnings);
        }

        // The layout of the rows plus (optionally) one more outline at the end.
        private FloorLayout LayoutOf(double[][] extra)
        {
            List<double[][]> polygons = new List<double[][]>();
            List<double[]> points = new List<double[]>();
            List<string> ids = new List<string>();
            foreach (DraftRoom room in _rooms)
            {
                polygons.Add(room.Polygon);
                points.Add(room.Polygon != null && room.Polygon.Length >= 3 ? LabelPointOf(room) : null);
                ids.Add(room.Reopened ? room.Id : null);      // a reopened room's committed id names its floor when nothing else does
            }

            if (extra != null)
            {
                polygons.Add(extra);
                points.Add(null);
                ids.Add(null);
            }

            return RoomOrder.Layout(polygons, points, Frames, FloorGapMm, Committed, ids);
        }

        // The next free id of a floor; ids that rows had before (and are gone now) are not given again while this model lives, and the
        // ids of the committed rooms that stay (O5) are never given.
        private string NextFreeIdOnFloor(int floor, ICollection<string> taken, ICollection<string> extraTaken, int newRooms)
        {
            HashSet<string> all = new HashSet<string>(_assigned.Values, StringComparer.Ordinal);
            all.UnionWith(RoomOrder.TakenIds(Committed));
            foreach (DraftRoom room in _rooms)
            {
                if (room.Id != null)
                    all.Add(room.Id);
            }

            if (taken != null)
                all.UnionWith(taken);
            if (extraTaken != null)
                all.UnionWith(extraTaken);
            int onFloor = newRooms;
            foreach (DraftRoom room in _rooms)
                onFloor += room.Floor == floor ? 1 : 0;
            return RoomOrder.NextFreeId(floor, onFloor, all);
        }

        /// <summary>
        /// The id a new outline gets: the next free number of the floor that would hold it (the floor of the rows it chains to, the frame
        /// it lies in, else a floor of its own). <paramref name="extraTaken"/> are ids to avoid besides the rows' own.
        /// </summary>
        public string NextIdFor(double[][] polygon, ICollection<string> extraTaken = null)
        {
            FloorLayout layout = LayoutOf(polygon);
            int last = _rooms.Count;
            int floor = -1;
            for (int i = 0; i < _rooms.Count && floor < 0; i++)
            {
                if (layout.FloorIndex[i] == layout.FloorIndex[last])
                    floor = _rooms[i].Floor;
            }

            if (floor < 0)
            {
                // O5: a floor of committed rooms only (no row on it) keeps its number as a framed floor does.
                int index = layout.FloorIndex[last];
                bool committedFloor = Array.IndexOf(layout.CommittedFloorIndex, index) >= 0;
                if (layout.FloorFramed[index] || layout.FloorFromIds[index] || committedFloor)
                {
                    floor = layout.Floor[last];
                }
                else
                {
                    floor = 0;
                    foreach (DraftRoom room in _rooms)
                        floor = Math.Max(floor, room.Floor);
                    for (int fi = 0; fi < layout.FloorNumbers.Length; fi++)
                    {
                        if (fi != index)
                            floor = Math.Max(floor, layout.FloorNumbers[fi]);
                    }

                    floor++;
                }
            }

            return NextFreeIdOnFloor(floor, null, extraTaken, 1);
        }

        /// <summary>The id of a new outline known only by a point inside it (add_boundary, the Add room button).</summary>
        public string NextIdAt(double x, double y)
        {
            return NextIdFor(new[] { new[] { x - 1, y - 1 }, new[] { x + 1, y - 1 }, new[] { x + 1, y + 1 }, new[] { x - 1, y + 1 } });
        }

        /// <summary>The warnings of one row (empty when it looks right).</summary>
        public static List<string> Flags(DraftRoom room)
        {
            List<string> flags = new List<string>();
            double area = room.AreaM2;
            if (room.Polygon == null || room.Polygon.Length < 3)
            {
                flags.Add("đường bao không hợp lệ: không được ghi");
                return flags;
            }

            if (ReviewGeometry.SelfCrosses(room.Polygon))
                flags.Add("đường bao tự cắt nhau");
            if (area < ReviewThresholds.MinWritableM2)
            {
                flags.Add("đường bao không hợp lệ: không được ghi");
                return flags;
            }

            if (!room.IsShaft && string.IsNullOrWhiteSpace(room.Name))
                flags.Add("chưa có tên");
            if (room.LabelAreaM2 > 0 && Math.Abs(area - room.LabelAreaM2) / room.LabelAreaM2 > ReviewThresholds.LabelAreaTolerance)
                flags.Add(string.Format(CultureInfo.InvariantCulture, "diện tích khác nhãn DT. {0:0.##} m2 của bản vẽ", room.LabelAreaM2));
            if (!room.IsShaft && area >= ReviewThresholds.LargeRoomM2)
                flags.Add("lớn: có thể là hai phòng bị nối");
            if (!room.IsShaft && area < ReviewThresholds.SmallRoomM2)
                flags.Add("rất nhỏ");
            if (room.IsShaft && area > ReviewThresholds.LargeShaftM2)
                flags.Add("lớn so với một hộp kỹ thuật");
            if (room.IsShaft && room.XMark == 0)
                flags.Add(ReviewFlags.ShaftWithoutX);
            return flags;
        }

        public static string FlagText(DraftRoom room)
        {
            return string.Join("; ", Flags(room));
        }

        /// <summary>
        /// Decision 30/11: the rows (by Key, the draft's handle) whose name the last "Recompute from walls" could not carry to a room found
        /// again, with the shape key of the outline then. The flag shows while the outline is still that one. Set from the review context.
        /// </summary>
        public IDictionary<string, string> NameNotCarried = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        private Dictionary<string, List<string>> _overlaps;

        /// <summary>
        /// The warnings of one row of this model: those of <see cref="Flags(DraftRoom)"/>, then the ones that need the other rows or the
        /// review context (decision 30/11): "name not carried ..." and "overlaps room ..." (another row has more than
        /// <see cref="ReviewThresholds.OverlapMinM2"/> and <see cref="ReviewThresholds.OverlapMinShare"/> of the smaller in common with it).
        /// </summary>
        public List<string> FlagsOf(DraftRoom room)
        {
            List<string> flags = Flags(room);
            string shape;
            if (room.Key != null && NameNotCarried != null && NameNotCarried.TryGetValue(room.Key, out shape)
                && string.Equals(shape, ReviewGeometry.ShapeKey(room.Polygon, room.Bulges), StringComparison.Ordinal))
                flags.Add(ReviewFlags.NameNotCarried);
            List<string> others;
            if (room.Id != null && Overlaps().TryGetValue(room.Id, out others))
                flags.Add(ReviewFlags.OverlapsPrefix + string.Join(", ", others));
            return flags;
        }

        public string FlagTextOf(DraftRoom room)
        {
            return string.Join("; ", FlagsOf(room));
        }

        // Every pair of rows once, after a change (Sync, Apply); a bounding-box test skips most pairs.
        private Dictionary<string, List<string>> Overlaps()
        {
            if (_overlaps != null)
                return _overlaps;
            _overlaps = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            for (int i = 0; i < _rooms.Count; i++)
            {
                for (int j = i + 1; j < _rooms.Count; j++)
                {
                    DraftRoom a = _rooms[i], b = _rooms[j];
                    if (a.Id == null || b.Id == null || a.Polygon == null || b.Polygon == null || a.Polygon.Length < 3 || b.Polygon.Length < 3)
                        continue;
                    double overlap;
                    if (!ReviewGeometry.SignificantOverlap(a.Polygon, b.Polygon, out overlap))
                        continue;
                    AddOverlap(a.Id, b.Id);
                    AddOverlap(b.Id, a.Id);
                }
            }

            return _overlaps;
        }

        private void AddOverlap(string id, string other)
        {
            List<string> list;
            if (!_overlaps.TryGetValue(id, out list))
                _overlaps[id] = list = new List<string>();
            list.Add(other);
        }

        // ---- planning edits
        /// <summary>Checks an operation against the rooms and turns it into the change to make, or returns null and says why.</summary>
        public ReviewEdit Plan(ReviewOp op, out string error)
        {
            error = null;
            if (op == null || string.IsNullOrEmpty(op.Op))
            {
                error = "empty operation";
                return null;
            }

            string name = op.Op.Trim().ToLowerInvariant();
            if (name == "add_polyline")
            {
                if (!ValidPolygon(op.Points))
                {
                    error = "add_polyline needs at least three finite points";
                    return null;
                }

                return new ReviewEdit { Kind = ReviewEditKind.Add, Points = op.Points, Name = op.Name ?? "", NewId = NextIdFor(op.Points), RoomKind = NormalKind(op.Kind) ?? "room" };
            }

            if (name == "add_boundary" || name == "add_from_polyline")
            {
                if (!Finite(op.X) || !Finite(op.Y))
                {
                    error = name + " needs a finite point x, y";
                    return null;
                }

                return new ReviewEdit
                {
                    Kind = name == "add_boundary" ? ReviewEditKind.AddBoundary : ReviewEditKind.AddFromPolyline,
                    X = op.X, Y = op.Y, Name = op.Name ?? "", NewId = NextIdAt(op.X, op.Y), RoomKind = NormalKind(op.Kind) ?? "room"
                };
            }

            if (name == "recompute")
                return new ReviewEdit { Kind = ReviewEditKind.Recompute };
            if (name == "draw_split")
            {
                if (op.Points == null || op.Points.Length < 2 || !ValidPolygon(new[] { op.Points[0], op.Points[1], op.Points[0] }))
                {
                    error = "draw_split needs two finite points";
                    return null;
                }

                return new ReviewEdit { Kind = ReviewEditKind.DrawSplit, Points = op.Points };
            }

            DraftRoom room = Find(op.Id);
            if (room == null)
            {
                error = "no row " + (op.Id ?? "(none)");
                return null;
            }

            switch (name)
            {
                case "rename":
                    return new ReviewEdit { Kind = ReviewEditKind.Rename, Id = room.Id, Name = (op.Name ?? "").Trim() };
                case "shaft":
                    return new ReviewEdit { Kind = ReviewEditKind.SetKind, Id = room.Id, RoomKind = room.IsShaft ? "room" : "shaft" };
                case "set_type":
                    string kind = NormalKind(op.Kind);
                    if (kind == null)
                    {
                        error = "set_type needs kind room or shaft";
                        return null;
                    }

                    return new ReviewEdit { Kind = ReviewEditKind.SetKind, Id = room.Id, RoomKind = kind };
                case "delete":
                    return new ReviewEdit { Kind = ReviewEditKind.Delete, Id = room.Id };
                case "move_vertex":
                    if (op.Index < 0 || op.Index >= room.Polygon.Length || double.IsNaN(op.X) || double.IsNaN(op.Y)
                        || double.IsInfinity(op.X) || double.IsInfinity(op.Y))
                    {
                        error = "move_vertex: bad vertex index or point for " + room.Id;
                        return null;
                    }

                    return new ReviewEdit { Kind = ReviewEditKind.MoveVertex, Id = room.Id, Index = op.Index, X = op.X, Y = op.Y };
                default:
                    error = "unknown operation " + op.Op;
                    return null;
            }
        }

        private static bool Finite(double value)
        {
            return !double.IsNaN(value) && !double.IsInfinity(value);
        }

        private static string NormalKind(string kind)
        {
            string text = (kind ?? "").Trim().ToLowerInvariant();
            return text == "room" || text == "shaft" ? text : null;
        }

        private static bool ValidPolygon(double[][] points)
        {
            if (points == null || points.Length < 3)
                return false;
            foreach (double[] p in points)
            {
                if (p == null || p.Length < 2 || double.IsNaN(p[0]) || double.IsNaN(p[1]) || double.IsInfinity(p[0]) || double.IsInfinity(p[1]))
                    return false;
            }

            return true;
        }

        /// <summary>Makes the change in this model (what the drawing shows after the CAD side applied it and the model was synced again).</summary>
        public void Apply(ReviewEdit edit)
        {
            _overlaps = null;
            DraftRoom room = edit.Kind == ReviewEditKind.Add ? null : Find(edit.Id);
            switch (edit.Kind)
            {
                case ReviewEditKind.Rename:
                    room.Name = edit.Name;
                    break;
                case ReviewEditKind.SetKind:
                    room.Kind = edit.RoomKind;
                    break;
                case ReviewEditKind.Delete:
                    _rooms.Remove(room);
                    break;
                case ReviewEditKind.Add:
                    _rooms.Add(new DraftRoom
                    {
                        Id = edit.NewId, Kind = edit.RoomKind ?? "room", Name = edit.Name ?? "", Source = DraftRoom.SourceUser,
                        Polygon = edit.Points
                    });
                    break;
                case ReviewEditKind.AddBoundary:
                case ReviewEditKind.AddFromPolyline:
                case ReviewEditKind.Recompute:
                case ReviewEditKind.DrawSplit:
                    // The outline comes from the drawing (a boundary, a polyline, a Python run): the model learns it by Sync.
                    break;
                default:
                    double[][] moved = new double[room.Polygon.Length][];
                    for (int i = 0; i < moved.Length; i++)
                        moved[i] = i == edit.Index ? new[] { edit.X, edit.Y } : room.Polygon[i];
                    room.Polygon = moved;
                    break;
            }

            Relayout();
        }

        /// <summary>The label position: the one Python chose while it is still inside the outline, else an interior point.</summary>
        public static double[] LabelPointOf(DraftRoom room)
        {
            double[] label = room.LabelPoint;
            if (label == null || label.Length < 2 || !ReviewGeometry.Contains(room.Polygon, label[0], label[1]))
                label = ReviewGeometry.InteriorPoint(room.Polygon);
            return label;
        }

        // ---- commit
        /// <summary>
        /// The rooms Commit writes: area from the outline as it is now, label position kept when it still lies inside, else an
        /// interior point. Outlines that cannot be written (under 3 vertices, no area) are listed as skipped and stay drafts.
        /// </summary>
        public ReviewCommit BuildCommit()
        {
            return BuildCommit(RoomOrder.TakenIds(Committed));
        }

        /// <summary>
        /// As above, and (docs/ROOM_ORDER_PLAN.md) the rooms written are renumbered per floor in list order, skipping
        /// <paramref name="taken"/> (the ids committed rooms outside this review keep) and the ids of the drafts left unwritten;
        /// <see cref="ReviewCommit.IdMap"/> says old id to new id.
        /// </summary>
        public ReviewCommit BuildCommit(ICollection<string> taken)
        {
            ReviewCommit commit = new ReviewCommit();
            foreach (DraftRoom draft in _rooms)
            {
                if (draft.Polygon == null || draft.Polygon.Length < 3 || draft.AreaM2 < ReviewThresholds.MinWritableM2)
                {
                    commit.Skipped.Add(draft);
                    continue;
                }

                double[] label = LabelPointOf(draft);
                commit.Drafts.Add(draft);
                commit.Rooms.Add(new RoomItem
                {
                    Id = draft.Id,
                    Kind = draft.Kind,
                    Name = draft.Name ?? "",
                    AreaM2 = draft.AreaM2,
                    LabelAreaM2 = draft.LabelAreaM2 > 0 ? (double?)draft.LabelAreaM2 : null,
                    Texts = new string[0],
                    LabelPoint = label,
                    Polygon = draft.Polygon
                });
            }

            HashSet<string> keep = new HashSet<string>(taken ?? new string[0], StringComparer.Ordinal);
            foreach (DraftRoom skipped in commit.Skipped)
            {
                if (skipped.Id != null)
                    keep.Add(skipped.Id);
            }

            List<int> floors = new List<int>();
            foreach (DraftRoom draft in commit.Drafts)
                floors.Add(draft.Floor);
            string[] ids = RoomOrder.AssignIds(floors, keep);
            for (int i = 0; i < ids.Length; i++)
            {
                DraftRoom draft = commit.Drafts[i];
                commit.Rooms[i].Id = ids[i];
                if (draft.Id != null && !string.Equals(draft.Id, ids[i], StringComparison.Ordinal))
                    commit.IdMap[draft.Id] = ids[i];
            }

            return commit;
        }
    }

    // ---- phase C3: what a review remembers beyond its drafts, and "Recompute from walls"

    /// <summary>One draft as HVACROOMS wrote it, so that a later "Recompute from walls" can tell whether the user changed it.</summary>
    public sealed class ReviewOriginal
    {
        /// <summary>The handle of the draft polyline (the Key of its <see cref="DraftRoom"/>).</summary>
        public string Handle;

        public string Id;
        public string Kind = "room";
        public string Name = "";

        /// <summary><see cref="ReviewGeometry.ShapeKey"/> of the outline as written.</summary>
        public string Shape;

        /// <summary>As <see cref="DraftRoom.XMark"/>: 1 an X mark inside, 0 none, -1 unknown.</summary>
        public int XMark = -1;
    }

    /// <summary>A committed room as it was when reopened: Cancel puts layer, vertices and bulges back, the shape key says whether Commit recomputes the load.</summary>
    public sealed class ReviewSnapshot
    {
        public string Handle;
        public string Layer = "";
        public double[][] Polygon = new double[0][];
        public double[] Bulges = new double[0];

        /// <summary><see cref="ReviewGeometry.ShapeKey"/> of the outline as it was.</summary>
        public string Shape = "";

        public static ReviewSnapshot Of(string handle, string layer, double[][] polygon, double[] bulges)
        {
            int n = polygon == null ? 0 : polygon.Length;
            double[] b = new double[n];
            for (int i = 0; i < n && bulges != null && i < bulges.Length; i++)
                b[i] = bulges[i];
            return new ReviewSnapshot
            {
                Handle = handle, Layer = layer ?? "", Polygon = polygon ?? new double[0][], Bulges = b,
                Shape = ReviewGeometry.ShapeKey(polygon, b)
            };
        }
    }

    /// <summary>CAD-free helpers of the reopen of committed rooms (docs/REVIEW_REOPEN_PLAN.md, V1).</summary>
    public static class ReviewReopen
    {
        /// <summary>How far (mm) outside a reopened room's outline a unit object still belongs to it (<see cref="UnitRoomTarget"/>).</summary>
        public const double UnitOutlineToleranceMm = 5;

        /// <summary>
        /// The new room id of a unit object (HVACAI_PLACED / UNITPART / their drafts) at Commit (docs/ROOM_ORDER_PLAN.md, O5), or null when
        /// it keeps its id. A unit whose id no reopened room had keeps it. When the old id is unique among the committed rooms of the drawing
        /// (not in <paramref name="duplicated"/>) the id alone decides, as before; when two rooms carry it (old drawings: R1 from two
        /// HVACROOMS runs) the unit's point (insertion point, first vertex) must lie in, or within <see cref="UnitOutlineToleranceMm"/> of,
        /// the reopened room's old or new outline. Applied once per object, so swapped ids are safe.
        /// </summary>
        public static string UnitRoomTarget(string unitRoomId, double[] point, IList<RoomIdChange> changes, ICollection<string> duplicated)
        {
            if (string.IsNullOrEmpty(unitRoomId) || changes == null)
                return null;
            bool unique = duplicated == null || !duplicated.Contains(unitRoomId);
            foreach (RoomIdChange change in changes)
            {
                if (change == null || !string.Equals(change.OldId, unitRoomId, StringComparison.Ordinal))
                    continue;
                if (unique)
                    return change.NewId;
                if (point == null || point.Length < 2)
                    continue;
                if (Near(change.OldPolygon, point) || Near(change.NewPolygon, point))
                    return change.NewId;
            }

            return null;
        }

        private static bool Near(double[][] polygon, double[] point)
        {
            if (polygon == null || polygon.Length < 3)
                return false;
            return ReviewGeometry.Contains(polygon, point[0], point[1])
                || ReviewGeometry.DistanceToOutline(polygon, point[0], point[1]) <= UnitOutlineToleranceMm;
        }

        /// <summary>
        /// The HVACAI_ROOM xdata values (app name, id, kind, name, area m2 as written by RoomsWriter.CommitDrafts) as a draft: id, kind, name,
        /// source "user", Reopened. Null when the values are too short. The outline is read from the polyline by the caller.
        /// </summary>
        public static DraftRoom DraftFromRoomXData(string handle, IList<object> values)
        {
            if (values == null || values.Count < 4)
                return null;
            string kind = Convert.ToString(values[2], CultureInfo.InvariantCulture);
            DraftRoom room = new DraftRoom
            {
                Key = handle,
                Id = Convert.ToString(values[1], CultureInfo.InvariantCulture) ?? "",
                Kind = kind == "shaft" ? "shaft" : "room",
                Name = Convert.ToString(values[3], CultureInfo.InvariantCulture) ?? "",
                Source = DraftRoom.SourceUser,
                Reopened = true
            };
            if (values.Count >= 5)
                room.LabelAreaM2 = Convert.ToDouble(values[4], CultureInfo.InvariantCulture);
            return room;
        }

        /// <summary>
        /// V3: the entities Commit may erase as "earlier run" objects. Every entity with HVACAI_ROOM xdata is a candidate, and that now
        /// includes the reopened polylines themselves (they keep HVACAI_ROOM on the draft layer): they are never erased by the replace box.
        /// </summary>
        public static List<T> WithoutReopened<T>(IEnumerable<T> candidates, Func<T, string> handleOf, ICollection<string> reopened)
        {
            List<T> kept = new List<T>();
            if (candidates == null)
                return kept;
            foreach (T item in candidates)
            {
                string handle = handleOf(item);
                if (reopened != null && handle != null && reopened.Contains(handle))
                    continue;
                kept.Add(item);
            }

            return kept;
        }

        /// <summary>
        /// V3: the index of the label point (x, y) nearest to the centre of the polygon's bounding box, among the points inside that box
        /// grown by a quarter of its larger side; -1 when there is none (ids repeat across runs: a far label of the same id belongs to
        /// another room and is never taken).
        /// </summary>
        public static int NearestLabelIndex(IList<double[]> labelPoints, double[][] polygon)
        {
            if (labelPoints == null || labelPoints.Count == 0 || polygon == null || polygon.Length == 0)
                return -1;
            double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
            foreach (double[] p in polygon)
            {
                minX = Math.Min(minX, p[0]);
                maxX = Math.Max(maxX, p[0]);
                minY = Math.Min(minY, p[1]);
                maxY = Math.Max(maxY, p[1]);
            }

            double cx = (minX + maxX) / 2, cy = (minY + maxY) / 2;
            double margin = Math.Max(maxX - minX, maxY - minY) / 4;
            int best = -1;
            double bestDistance = double.MaxValue;
            for (int i = 0; i < labelPoints.Count; i++)
            {
                double[] p = labelPoints[i];
                if (p == null || p.Length < 2 || p[0] < minX - margin || p[0] > maxX + margin || p[1] < minY - margin || p[1] > maxY + margin)
                    continue;
                double dx = p[0] - cx, dy = p[1] - cy;
                double distance = dx * dx + dy * dy;
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    best = i;
                }
            }

            return best;
        }

        /// <summary>V3: the Commit note when the load of a reopened room changed (null when it did not); units are not changed.</summary>
        public static string LoadChangeMessage(string name, string id, double oldKw, double newKw)
        {
            if (Math.Abs(oldKw - newKw) < 0.0005)
                return null;
            string who = string.IsNullOrEmpty(name) ? id : name;
            return string.Format(CultureInfo.InvariantCulture, "Room {0}: load changed {1:0.###} -> {2:0.###} kW; check its indoor units.", who, oldKw, newKw);
        }

        /// <summary>
        /// The kW of a reopened room at Commit: the old kW when the outline is the same, else <see cref="LoadCore.Compute"/> from the new area.
        /// HVACAI_LOAD stores type, W/m2, kW and safety but not the cooled flag; callers derive it as W/m2 greater than 0 (a room not cooled
        /// has W/m2 0 and kW 0, so the result is 0 either way).
        /// </summary>
        public static double RecomputeLoadKw(string oldShapeKey, string newShapeKey, double newAreaM2, double wPerM2, bool cooled, double safety, double oldKw)
        {
            if (string.Equals(oldShapeKey, newShapeKey, StringComparison.Ordinal))
                return oldKw;
            return LoadCore.Compute(newAreaM2, wPerM2, cooled, safety);
        }
    }

    /// <summary>
    /// What a room review needs beyond the drafts themselves (phase C3 of docs/SIZING_REVIEW_PLAN.md): the wall layers and the
    /// thresholds of the run (to run arch_rooms.py again on the same area), the openings Python closed (the window draws them), and
    /// every draft as it was written (handle, id, kind, name, shape key, X mark). The CAD side keeps it in one xrecord of the
    /// drawing, written in the same undo group as the drafts, so U, save and reopen keep the two together. Encoded here as DXF
    /// group code / value pairs (70 version, 90 counts, 1 texts, 40 numbers) so that this file stays CAD-free.
    /// </summary>
    public sealed class ReviewContext
    {
        public const short Version = 2;

        /// <summary>Version 1 (no snapshots) is still read.</summary>
        public const short VersionNoSnapshots = 1;

        /// <summary>At most this many closed openings are kept and drawn (arch_rooms.py lists no more either).</summary>
        public const int MaxBridges = 500;

        public readonly List<string> WallLayers = new List<string>();
        public double MaxOpening = 1800;
        public double MinRoomAreaM2 = 1.0;
        public double MinRoomWidth = 400;

        /// <summary>The closed openings, [x1, y1, x2, y2] each.</summary>
        public readonly List<double[]> Bridges = new List<double[]>();

        public readonly List<ReviewOriginal> Originals = new List<ReviewOriginal>();

        /// <summary>Version 2: the committed rooms reopened in place, as they were (Cancel restores them).</summary>
        public readonly List<ReviewSnapshot> Snapshots = new List<ReviewSnapshot>();

        /// <summary>
        /// docs/ROOM_ORDER_PLAN.md: the floor gap (mm) this review was made with (0 = not recorded: the remembered setting counts). Encoded
        /// after the snapshots only when set, so an older reader ignores it.
        /// </summary>
        public double FloorGapMm;

        /// <summary>False for a context made by a reopen alone: "Recompute from walls" is unavailable.</summary>
        public bool HasWallLayers
        {
            get { return WallLayers.Count > 0; }
        }

        public ReviewSnapshot Snapshot(string handle)
        {
            foreach (ReviewSnapshot snapshot in Snapshots)
            {
                if (string.Equals(snapshot.Handle, handle, StringComparison.OrdinalIgnoreCase))
                    return snapshot;
            }

            return null;
        }

        /// <summary>
        /// Decision 30/11: the rows the last "Recompute from walls" kept because their name could not be carried to a room found again:
        /// handle -> shape key of the outline then (see <see cref="ReviewModel.NameNotCarried"/>). Encoded after the originals only when
        /// there is one, so a context without it is exactly what C3 wrote and an older reader ignores it.
        /// </summary>
        public readonly Dictionary<string, string> NameNotCarried = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public static ReviewContext From(RoomsSettings settings, IEnumerable<double[]> bridges)
        {
            ReviewContext context = new ReviewContext();
            if (settings != null)
            {
                foreach (string layer in settings.WallLayers)
                {
                    if (!string.IsNullOrWhiteSpace(layer))
                        context.WallLayers.Add(layer.Trim());
                }

                context.MaxOpening = settings.MaxOpening;
                context.MinRoomAreaM2 = settings.MinRoomAreaM2;
                context.MinRoomWidth = settings.MinRoomWidth;
                context.FloorGapMm = settings.FloorGapMm;
            }

            context.SetBridges(bridges);
            return context;
        }

        /// <summary>Keeps the finite segments, at most <see cref="MaxBridges"/>.</summary>
        public void SetBridges(IEnumerable<double[]> bridges)
        {
            Bridges.Clear();
            if (bridges == null)
                return;
            foreach (double[] b in bridges)
            {
                if (Bridges.Count >= MaxBridges)
                    break;
                if (b == null || b.Length < 4)
                    continue;
                bool finite = true;
                for (int i = 0; i < 4; i++)
                    finite &= !double.IsNaN(b[i]) && !double.IsInfinity(b[i]);
                if (finite)
                    Bridges.Add(new[] { b[0], b[1], b[2], b[3] });
            }
        }

        /// <summary>The settings of a new arch_rooms.py run on the same area (python and script paths are resolved by the caller).</summary>
        public RoomsSettings ToSettings(double textHeight)
        {
            return new RoomsSettings
            {
                WallLayers = new List<string>(WallLayers),
                MaxOpening = MaxOpening,
                MinRoomAreaM2 = MinRoomAreaM2,
                MinRoomWidth = MinRoomWidth,
                TextHeight = textHeight > 0 ? textHeight : 250
            };
        }

        public ReviewOriginal Original(string handle)
        {
            if (handle == null)
                return null;
            foreach (ReviewOriginal original in Originals)
            {
                if (string.Equals(original.Handle, handle, StringComparison.OrdinalIgnoreCase))
                    return original;
            }

            return null;
        }

        /// <summary>Remembers a draft just written from a room of arch_rooms.py (its outline has no arcs).</summary>
        public void AddOriginal(string handle, RoomItem room)
        {
            AddOriginal(handle, room, null);
        }

        /// <summary>
        /// The same with the name arch_rooms.py gave (<paramref name="foundName"/>) when the draft carries the user's name instead (a
        /// renamed row carried by "Recompute from walls"), so the row still counts as renamed: null = the room's own name.
        /// </summary>
        public void AddOriginal(string handle, RoomItem room, string foundName)
        {
            Originals.Add(new ReviewOriginal
            {
                Handle = handle,
                Id = room.Id ?? "",
                Kind = room.IsShaft ? "shaft" : "room",
                Name = foundName ?? room.Name ?? "",
                Shape = ReviewGeometry.ShapeKey(room.Polygon, null),
                XMark = room.XMark.HasValue ? (room.XMark.Value ? 1 : 0) : -1
            });
        }

        /// <summary>True when the draft is not the one HVACROOMS wrote: no record of it (a copy, a user outline), or its outline, name or kind changed.</summary>
        public static bool Changed(DraftRoom draft, ReviewOriginal original)
        {
            if (original == null)
                return true;
            return !string.Equals(ReviewGeometry.ShapeKey(draft.Polygon, draft.Bulges), original.Shape, StringComparison.Ordinal)
                || !string.Equals(draft.Name ?? "", original.Name ?? "", StringComparison.Ordinal)
                || !string.Equals(draft.IsShaft ? "shaft" : "room", original.Kind, StringComparison.Ordinal);
        }

        /// <summary>
        /// Decision 30/11: true when only the name changed (outline and kind as written; room / shaft, also set by set_type, is the kind).
        /// "Recompute from walls" then tries to carry the name to the room found again.
        /// </summary>
        public static bool RenamedOnly(DraftRoom draft, ReviewOriginal original)
        {
            return original != null
                && string.Equals(ReviewGeometry.ShapeKey(draft.Polygon, draft.Bulges), original.Shape, StringComparison.Ordinal)
                && string.Equals(draft.IsShaft ? "shaft" : "room", original.Kind, StringComparison.Ordinal)
                && !string.Equals(draft.Name ?? "", original.Name ?? "", StringComparison.Ordinal);
        }

        /// <summary>
        /// The xrecord data: [70 version][90 n][1 layer]*n [40 opening][40 area][40 width] [90 n][40 x1][40 y1][40 x2][40 y2]*n
        /// [90 n]{[1 handle][1 id][1 kind][1 name][1 shape][70 x]}*n, then only when there is one: [90 n]{[1 handle][1 shape]}*n (names not carried).
        /// Version 2 (always, version 1 above stays readable): [90 n] names not carried (n may be 0) then [90 n]{[1 handle][1 layer][1 shape][90 v]{[40 x][40 y][40 bulge]}*v}*n snapshots.
        /// </summary>
        public List<KeyValuePair<int, object>> Encode()
        {
            List<KeyValuePair<int, object>> values = new List<KeyValuePair<int, object>>();
            values.Add(Pair(70, Version));
            values.Add(Pair(90, WallLayers.Count));
            foreach (string layer in WallLayers)
                values.Add(Pair(1, layer));
            values.Add(Pair(40, MaxOpening));
            values.Add(Pair(40, MinRoomAreaM2));
            values.Add(Pair(40, MinRoomWidth));
            values.Add(Pair(90, Bridges.Count));
            foreach (double[] b in Bridges)
            {
                for (int i = 0; i < 4; i++)
                    values.Add(Pair(40, b[i]));
            }

            values.Add(Pair(90, Originals.Count));
            foreach (ReviewOriginal original in Originals)
            {
                values.Add(Pair(1, original.Handle ?? ""));
                values.Add(Pair(1, original.Id ?? ""));
                values.Add(Pair(1, original.Kind ?? "room"));
                values.Add(Pair(1, original.Name ?? ""));
                values.Add(Pair(1, original.Shape ?? ""));
                values.Add(Pair(70, (short)original.XMark));
            }

            // Version 2: the count of the names not carried is always written (0 = none), then the snapshots.
            values.Add(Pair(90, NameNotCarried.Count));
            foreach (KeyValuePair<string, string> pair in NameNotCarried)
            {
                values.Add(Pair(1, pair.Key ?? ""));
                values.Add(Pair(1, pair.Value ?? ""));
            }

            values.Add(Pair(90, Snapshots.Count));
            foreach (ReviewSnapshot snapshot in Snapshots)
            {
                values.Add(Pair(1, snapshot.Handle ?? ""));
                values.Add(Pair(1, snapshot.Layer ?? ""));
                values.Add(Pair(1, snapshot.Shape ?? ""));
                int n = snapshot.Polygon == null ? 0 : snapshot.Polygon.Length;
                values.Add(Pair(90, n));
                for (int i = 0; i < n; i++)
                {
                    values.Add(Pair(40, snapshot.Polygon[i][0]));
                    values.Add(Pair(40, snapshot.Polygon[i][1]));
                    values.Add(Pair(40, snapshot.Bulges != null && i < snapshot.Bulges.Length ? snapshot.Bulges[i] : 0.0));
                }
            }

            if (FloorGapMm > 0)
                values.Add(Pair(40, FloorGapMm));
            return values;
        }

        private static KeyValuePair<int, object> Pair(int code, object value)
        {
            return new KeyValuePair<int, object>(code, value);
        }

        /// <summary>Reads <see cref="Encode"/>'s data back; null when it is missing, of another version or cut short.</summary>
        public static ReviewContext Decode(IList<KeyValuePair<int, object>> values)
        {
            if (values == null || values.Count == 0)
                return null;
            try
            {
                Reader read = new Reader(values);
                int version = read.Int(70);
                if (version != Version && version != VersionNoSnapshots)
                    return null;
                ReviewContext context = new ReviewContext();
                int layers = read.Int(90);
                for (int i = 0; i < layers; i++)
                    context.WallLayers.Add(read.Text());
                context.MaxOpening = read.Real();
                context.MinRoomAreaM2 = read.Real();
                context.MinRoomWidth = read.Real();
                int bridges = read.Int(90);
                for (int i = 0; i < bridges; i++)
                    context.Bridges.Add(new[] { read.Real(), read.Real(), read.Real(), read.Real() });
                int originals = read.Int(90);
                for (int i = 0; i < originals; i++)
                {
                    context.Originals.Add(new ReviewOriginal
                    {
                        Handle = read.Text(), Id = read.Text(), Kind = read.Text(), Name = read.Text(), Shape = read.Text(), XMark = read.Int(70)
                    });
                }

                if (read.More || version >= Version)
                {
                    int notCarried = read.Int(90);
                    for (int i = 0; i < notCarried; i++)
                    {
                        string handle = read.Text();
                        context.NameNotCarried[handle] = read.Text();
                    }
                }

                if (version >= Version)
                {
                    int snapshots = read.Int(90);
                    for (int i = 0; i < snapshots; i++)
                    {
                        ReviewSnapshot snapshot = new ReviewSnapshot { Handle = read.Text(), Layer = read.Text(), Shape = read.Text() };
                        int n = read.Int(90);
                        snapshot.Polygon = new double[n][];
                        snapshot.Bulges = new double[n];
                        for (int j = 0; j < n; j++)
                        {
                            snapshot.Polygon[j] = new[] { read.Real(), read.Real() };
                            snapshot.Bulges[j] = read.Real();
                        }

                        context.Snapshots.Add(snapshot);
                    }

                    if (read.More)
                        context.FloorGapMm = read.Real();
                }

                return context;
            }
            catch (FormatException)
            {
                return null;
            }
        }

        private sealed class Reader
        {
            private readonly IList<KeyValuePair<int, object>> _values;
            private int _next;

            internal Reader(IList<KeyValuePair<int, object>> values)
            {
                _values = values;
            }

            internal bool More
            {
                get { return _next < _values.Count; }
            }

            private object Take(int code)
            {
                if (_next >= _values.Count || _values[_next].Key != code)
                    throw new FormatException("review context: group code " + code + " expected at " + _next);
                return _values[_next++].Value;
            }

            internal int Int(int code)
            {
                return Convert.ToInt32(Take(code), CultureInfo.InvariantCulture);
            }

            internal double Real()
            {
                return Convert.ToDouble(Take(40), CultureInfo.InvariantCulture);
            }

            internal string Text()
            {
                return Convert.ToString(Take(1), CultureInfo.InvariantCulture) ?? "";
            }
        }
    }

    /// <summary>A renamed row whose name "Recompute from walls" carries to the one room found again around its inner point.</summary>
    public sealed class ReviewCarry
    {
        /// <summary>The row as it was (erased: the room found again takes its place).</summary>
        public DraftRoom Row;

        /// <summary>What is written: the outline, kind, label point and X mark found again, with the row's id and the user's name.</summary>
        public RoomItem Room;

        /// <summary>The name arch_rooms.py gave the room found again (recorded as written, so the row still counts as renamed).</summary>
        public string FoundName;
    }

    /// <summary>What "Recompute from walls" does with the rows and with what arch_rooms.py found again.</summary>
    public sealed class RecomputePlan
    {
        /// <summary>Rows the user added or changed (outline or kind), and renamed rows whose name could not be carried: they stay as they are.</summary>
        public readonly List<DraftRoom> Kept = new List<DraftRoom>();

        /// <summary>Rows exactly as HVACROOMS wrote them: erased, the new result takes their place.</summary>
        public readonly List<DraftRoom> Replaced = new List<DraftRoom>();

        /// <summary>Decision 30/11: rows that were only renamed and whose name goes to the one room found again around their inner point.</summary>
        public readonly List<ReviewCarry> Carried = new List<ReviewCarry>();

        /// <summary>Decision 30/11: rows that were only renamed whose name could not be carried (also in <see cref="Kept"/>; flagged).</summary>
        public readonly List<DraftRoom> NotCarried = new List<DraftRoom>();

        /// <summary>The rooms found again that become new drafts (ids that a kept row has are renumbered).</summary>
        public readonly List<RoomItem> Added = new List<RoomItem>();

        /// <summary>The rooms found again that lie on a kept row (left out).</summary>
        public readonly List<RoomItem> Overlapping = new List<RoomItem>();

        /// <summary>Decision 30/11: [added id, kept id] of the rooms added that partly overlap a kept row (both rows are flagged in the window).</summary>
        public readonly List<string[]> PartlyOverlapping = new List<string[]>();

        /// <summary>The rooms to write as drafts (the added ones, then the carried ones) and, for each, the name to record as written (null = its own).</summary>
        public List<RoomItem> ToWrite(out List<string> foundNames)
        {
            List<RoomItem> rooms = new List<RoomItem>(Added);
            foundNames = new List<string>();
            foreach (RoomItem room in Added)
                foundNames.Add(null);
            foreach (ReviewCarry carry in Carried)
            {
                rooms.Add(carry.Room);
                foundNames.Add(carry.FoundName ?? "");
            }

            return rooms;
        }

        public string Summary()
        {
            StringBuilder text = new StringBuilder(string.Format(CultureInfo.InvariantCulture,
                "kept {0} rows you added or changed, replaced {1} rows with {2} found again{3}",
                Kept.Count, Replaced.Count, Added.Count,
                Overlapping.Count > 0 ? string.Format(CultureInfo.InvariantCulture, " ({0} found again lie on a kept row and were left out)", Overlapping.Count) : ""));
            if (Carried.Count > 0)
                text.AppendFormat(CultureInfo.InvariantCulture, ", carried {0} names to rooms found again", Carried.Count);
            if (NotCarried.Count > 0)
                text.AppendFormat(CultureInfo.InvariantCulture, ", {0} names could not be carried (rows kept, flagged)", NotCarried.Count);
            if (PartlyOverlapping.Count > 0)
                text.AppendFormat(CultureInfo.InvariantCulture, ", {0} found again partly overlap a kept row (flagged)", PartlyOverlapping.Count);
            return text.ToString();
        }
    }

    public static class ReviewMerge
    {
        /// <summary>
        /// "Recompute from walls" (section 3.C of docs/SIZING_REVIEW_PLAN.md and the decisions of 30/11): the rows the user added (source
        /// user, or no record of how HVACROOMS wrote them) or changed (outline, kind) are kept; a row that was only renamed takes the one
        /// room found again whose outline holds its inner point (<see cref="CarryTarget"/>) with its id and name, or is kept (and flagged)
        /// when there is no such single room; the other rows are replaced by the rooms found again, except those that lie on a kept row (a
        /// point inside one is inside the other). Rooms found again that only partly overlap a kept row are added; the window flags both.
        /// </summary>
        public static RecomputePlan Plan(IList<DraftRoom> drafts, ReviewContext context, IList<RoomItem> found,
            Func<RoomItem, ICollection<string>, string> freeId = null)
        {
            RecomputePlan plan = new RecomputePlan();
            List<RoomItem> usable = new List<RoomItem>();
            foreach (RoomItem room in found ?? new List<RoomItem>())
            {
                if (room != null && room.Polygon != null && room.Polygon.Length >= 3)
                    usable.Add(room);
            }

            List<DraftRoom> changed = new List<DraftRoom>();
            List<DraftRoom> renamed = new List<DraftRoom>();
            foreach (DraftRoom draft in drafts)
            {
                ReviewOriginal original = context == null ? null : context.Original(draft.Key);
                bool user = string.Equals(draft.Source, DraftRoom.SourceUser, StringComparison.Ordinal);
                if (!user && ReviewContext.RenamedOnly(draft, original))
                    renamed.Add(draft);
                else if (user || ReviewContext.Changed(draft, original))
                    changed.Add(draft);
                else
                    plan.Replaced.Add(draft);
            }

            // Each renamed row's single room found again; a room two rows point at, or one that lies on a row that stays, carries no name.
            Dictionary<DraftRoom, RoomItem> carry = new Dictionary<DraftRoom, RoomItem>();
            foreach (DraftRoom row in renamed)
            {
                RoomItem target = CarryTarget(row, usable);
                if (target != null)
                    carry[row] = target;
            }

            List<DraftRoom> shared = new List<DraftRoom>();
            foreach (DraftRoom row in renamed)
            {
                foreach (DraftRoom other in renamed)
                {
                    if (other != row && carry.ContainsKey(row) && carry.ContainsKey(other) && carry[row] == carry[other])
                        shared.Add(row);
                }
            }

            foreach (DraftRoom row in shared)
                carry.Remove(row);

            for (bool again = true; again;)
            {
                again = false;
                List<DraftRoom> staying = new List<DraftRoom>(changed);
                foreach (DraftRoom row in renamed)
                {
                    if (!carry.ContainsKey(row))
                        staying.Add(row);
                }

                foreach (DraftRoom row in renamed)
                {
                    if (carry.ContainsKey(row) && Overlaps(carry[row], staying))
                    {
                        carry.Remove(row);
                        again = true;
                        break;
                    }
                }
            }

            HashSet<string> taken = new HashSet<string>(StringComparer.Ordinal);
            HashSet<RoomItem> consumed = new HashSet<RoomItem>();
            foreach (DraftRoom draft in drafts)
            {
                RoomItem target;
                if (changed.Contains(draft))
                {
                    plan.Kept.Add(draft);
                }
                else if (renamed.Contains(draft) && carry.TryGetValue(draft, out target))
                {
                    consumed.Add(target);
                    plan.Carried.Add(new ReviewCarry
                    {
                        Row = draft,
                        FoundName = target.Name ?? "",
                        Room = new RoomItem
                        {
                            Id = draft.Id, Kind = target.Kind, Name = draft.Name ?? "", AreaM2 = target.AreaM2, LabelAreaM2 = target.LabelAreaM2,
                            Texts = target.Texts, LabelPoint = target.LabelPoint, Polygon = target.Polygon, XMark = target.XMark
                        }
                    });
                }
                else if (renamed.Contains(draft))
                {
                    plan.Kept.Add(draft);
                    plan.NotCarried.Add(draft);
                }
                else
                {
                    continue;
                }

                if (draft.Id != null)
                    taken.Add(draft.Id);
            }

            List<RoomItem> adding = new List<RoomItem>();
            foreach (RoomItem room in usable)
            {
                if (consumed.Contains(room))
                    continue;
                if (Overlaps(room, plan.Kept))
                    plan.Overlapping.Add(room);
                else
                    adding.Add(room);
            }

            // Python's own ids stay where no kept or carried row has them; the others get a free id afterwards (<paramref name="freeId"/>, else the first free R<n>).
            string[] ids = new string[adding.Count];
            for (int i = 0; i < adding.Count; i++)
            {
                string id = adding[i].Id;
                if (!string.IsNullOrWhiteSpace(id) && !taken.Contains(id))
                {
                    ids[i] = id;
                    taken.Add(id);
                }
            }

            for (int i = 0; i < adding.Count; i++)
            {
                if (ids[i] == null)
                {
                    ids[i] = freeId != null ? freeId(adding[i], taken) : NextFree(taken);
                    taken.Add(ids[i]);
                }

                RoomItem room = adding[i];
                string id = ids[i];
                plan.Added.Add(new RoomItem
                {
                    Id = id, Kind = room.Kind, Name = room.Name, AreaM2 = room.AreaM2, LabelAreaM2 = room.LabelAreaM2,
                    Texts = room.Texts, LabelPoint = room.LabelPoint, Polygon = room.Polygon, XMark = room.XMark
                });

                foreach (DraftRoom kept in plan.Kept)
                {
                    double overlap;
                    if (kept.Polygon != null && kept.Polygon.Length >= 3 && ReviewGeometry.SignificantOverlap(room.Polygon, kept.Polygon, out overlap))
                        plan.PartlyOverlapping.Add(new[] { id, kept.Id });
                }
            }

            return plan;
        }

        /// <summary>
        /// Decision 30/11: the room found again that takes a renamed row's name, or null. The row's inner point is
        /// <see cref="ReviewModel.LabelPointOf"/> (its label point while that lies inside the outline, else an interior point). A room
        /// found again "contains" it when the point is inside its outline (even-odd, chords) and at least
        /// <see cref="ReviewThresholds.CarryNameEdgeMm"/> from every outline found again; exactly one such room is needed. A point inside
        /// none, or closer than that to an outline found again (on or next to a new wall or split line), gives null.
        /// </summary>
        public static RoomItem CarryTarget(DraftRoom row, IList<RoomItem> found)
        {
            if (row == null || row.Polygon == null || row.Polygon.Length < 3 || found == null)
                return null;
            double[] inner = ReviewModel.LabelPointOf(row);
            RoomItem only = null;
            int count = 0;
            foreach (RoomItem room in found)
            {
                if (room == null || room.Polygon == null || room.Polygon.Length < 3)
                    continue;
                if (ReviewGeometry.DistanceToOutline(room.Polygon, inner[0], inner[1]) < ReviewThresholds.CarryNameEdgeMm)
                    return null;
                if (ReviewGeometry.Contains(room.Polygon, inner[0], inner[1]))
                {
                    only = room;
                    count++;
                }
            }

            return count == 1 ? only : null;
        }

        private static bool Overlaps(RoomItem room, IList<DraftRoom> kept)
        {
            double[] inside = room.LabelPoint != null && room.LabelPoint.Length >= 2 && ReviewGeometry.Contains(room.Polygon, room.LabelPoint[0], room.LabelPoint[1])
                ? room.LabelPoint
                : ReviewGeometry.InteriorPoint(room.Polygon);
            foreach (DraftRoom draft in kept)
            {
                if (draft.Polygon == null || draft.Polygon.Length < 3)
                    continue;
                if (ReviewGeometry.Contains(draft.Polygon, inside[0], inside[1]))
                    return true;
                double[] other = ReviewModel.LabelPointOf(draft);
                if (ReviewGeometry.Contains(room.Polygon, other[0], other[1]))
                    return true;
            }

            return false;
        }

        private static string NextFree(HashSet<string> taken)
        {
            for (int n = 1; ; n++)
            {
                string id = "R" + n.ToString(CultureInfo.InvariantCulture);
                if (!taken.Contains(id))
                    return id;
            }
        }
    }


    // ---- test mode: the scripted operations of HVACAI_TEST_REVIEW

    [DataContract]
    public sealed class ReviewOp
    {
        [DataMember(Name = "op")] public string Op;
        [DataMember(Name = "id")] public string Id;
        [DataMember(Name = "name")] public string Name;
        [DataMember(Name = "kind")] public string Kind;
        [DataMember(Name = "points")] public double[][] Points;
        [DataMember(Name = "index")] public int Index;
        [DataMember(Name = "x")] public double X;
        [DataMember(Name = "y")] public double Y;

        /// <summary>commit and cancel end the review; every other operation is an edit.</summary>
        public bool IsEnd
        {
            get { return IsOp("commit") || IsOp("cancel"); }
        }

        public bool IsOp(string name)
        {
            return string.Equals(Op, name, StringComparison.OrdinalIgnoreCase);
        }
    }

    [DataContract]
    public sealed class ReviewScript
    {
        [DataMember(Name = "ops")] public ReviewOp[] Ops;

        /// <summary>
        /// {"ops": [{"op":"rename","id":"R3","name":"Văn phòng"}, {"op":"shaft","id":"R2"}, {"op":"delete","id":"R5"},
        /// {"op":"add_polyline","points":[[x,y],...]}, {"op":"move_vertex","id":"R1","index":0,"x":1,"y":2},
        /// {"op":"set_type","id":"R2","kind":"shaft"}, {"op":"commit"}]}. Without a final commit or cancel the review stays open.
        /// Phase C3: {"op":"add_boundary","x":1,"y":2} (the "Add room" button with a point picked inside a room), {"op":"add_from_polyline",
        /// "x":1,"y":2} (its Polyline option: the smallest closed polyline around the point), {"op":"draw_split","points":[[x,y],[x,y]]}
        /// (a line on HVAC-ROOM-SPLIT, as the user draws one) and {"op":"recompute"} ("Recompute from walls").
        /// </summary>
        public static ReviewScript Parse(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
                throw new FormatException("The review script is empty.");
            DataContractJsonSerializer serializer = new DataContractJsonSerializer(typeof(ReviewScript));
            try
            {
                using (MemoryStream stream = new MemoryStream(Encoding.UTF8.GetBytes(json.TrimStart('﻿'))))
                {
                    ReviewScript script = (ReviewScript)serializer.ReadObject(stream);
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
}
