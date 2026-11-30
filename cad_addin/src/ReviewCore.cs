using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using HvacAiCadAddin.Rooms;

namespace HvacAiCadAddin.Review
{
    // AutoCAD-free core of the room review (phase C1 of docs/SIZING_REVIEW_PLAN.md): the draft rooms as the review window
    // sees them, the edits the window can ask for (rename, room/shaft, delete, add an outline, move a vertex), the warning
    // flags of each row, the result of Commit, and the scripted operations of test mode (HVACAI_TEST_REVIEW). The drawing
    // is the real state: the CAD side reads the draft polylines into a ReviewModel (Sync) and applies each ReviewEdit to
    // them; this model never holds an ObjectId. A console test project links this file (tests\RoomsCoreTests).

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
                LabelAreaM2 = room.LabelAreaM2.HasValue ? room.LabelAreaM2.Value : 0
            };
        }

        public DraftRoom Copy()
        {
            return new DraftRoom
            {
                Key = Key, Id = Id, Kind = Kind, Name = Name, Source = Source,
                Polygon = Polygon, Bulges = Bulges, LabelPoint = LabelPoint, LabelAreaM2 = LabelAreaM2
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
    }

    public enum ReviewEditKind
    {
        Rename,
        SetKind,
        Delete,
        Add,
        MoveVertex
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

            foreach (DraftRoom room in needId)
            {
                room.Id = NextUserId(taken);
                taken.Add(room.Id);
                if (room.Key != null)
                    _assigned[room.Key] = room.Id;
                if (string.IsNullOrEmpty(room.Source))
                    room.Source = DraftRoom.SourceUser;
            }
        }

        /// <summary>The next free "U<n>".</summary>
        public string NextUserId()
        {
            HashSet<string> taken = new HashSet<string>(StringComparer.Ordinal);
            foreach (DraftRoom room in _rooms)
                taken.Add(room.Id);
            return NextUserId(taken);
        }

        private string NextUserId(HashSet<string> taken)
        {
            HashSet<string> mapped = new HashSet<string>(_assigned.Values, StringComparer.Ordinal);
            for (int n = 1; ; n++)
            {
                string id = "U" + n.ToString(CultureInfo.InvariantCulture);
                if (!taken.Contains(id) && !mapped.Contains(id))
                    return id;
            }
        }

        /// <summary>The warnings of one row (empty when it looks right).</summary>
        public static List<string> Flags(DraftRoom room)
        {
            List<string> flags = new List<string>();
            double area = room.AreaM2;
            if (room.Polygon == null || room.Polygon.Length < 3)
            {
                flags.Add("invalid outline: not written");
                return flags;
            }

            if (ReviewGeometry.SelfCrosses(room.Polygon))
                flags.Add("outline crosses itself");
            if (area < ReviewThresholds.MinWritableM2)
            {
                flags.Add("invalid outline: not written");
                return flags;
            }

            if (!room.IsShaft && string.IsNullOrWhiteSpace(room.Name))
                flags.Add("no name");
            if (room.LabelAreaM2 > 0 && Math.Abs(area - room.LabelAreaM2) / room.LabelAreaM2 > ReviewThresholds.LabelAreaTolerance)
                flags.Add(string.Format(CultureInfo.InvariantCulture, "area differs from the drawing's label DT {0:0.##} m2", room.LabelAreaM2));
            if (!room.IsShaft && area >= ReviewThresholds.LargeRoomM2)
                flags.Add("large: may be two rooms joined");
            if (!room.IsShaft && area < ReviewThresholds.SmallRoomM2)
                flags.Add("very small");
            if (room.IsShaft && area > ReviewThresholds.LargeShaftM2)
                flags.Add("large for a shaft");
            return flags;
        }

        public static string FlagText(DraftRoom room)
        {
            return string.Join("; ", Flags(room));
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

                return new ReviewEdit { Kind = ReviewEditKind.Add, Points = op.Points, Name = op.Name ?? "", NewId = NextUserId(), RoomKind = NormalKind(op.Kind) ?? "room" };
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
                default:
                    double[][] moved = new double[room.Polygon.Length][];
                    for (int i = 0; i < moved.Length; i++)
                        moved[i] = i == edit.Index ? new[] { edit.X, edit.Y } : room.Polygon[i];
                    room.Polygon = moved;
                    break;
            }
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

            return commit;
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
