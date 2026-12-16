using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace HvacAiCadAddin.Ducts
{
    // AutoCAD-free core of HVACDUCTLINE: turns a single-line duct network (centrelines, as other offices
    // draw them) into duct runs that RouteSolver turns into straights, elbows, transitions and taps.
    //
    // 1. Each curve becomes straight segments: an arc between two straight legs is a bend (the corner,
    //    where the legs meet, replaces it) unless the legs are collinear, when it is a hop over another
    //    duct (its chord replaces it); arcs at a polyline end, lone arcs and splines become their chord.
    // 2. Ends closer than the weld tolerance are one node; an end on another segment's interior splits it
    //    (a tee). Only segments of the same group (system, or layer when untagged) are joined.
    // 3. The tree is grown from the node nearest the picked root (the fan / AHU end). A loop edge is left
    //    out and reported; segments not reached are left alone and reported. Straight parts drawn as several
    //    lines slightly off each other are then put on one centre line (AlignStraights).
    // 4. Runs: from the root, a run goes straight through tees (the collinear child), turns when the
    //    node has one child, ends just past a square tee (both branches tapped), and at any other node with
    //    two children and no straight one (a bullhead) follows the larger. Every other child starts a branch
    //    run: on a tee at right angles (within 15 degrees) it starts with a tap on the side wall of the
    //    incoming duct; an angled branch that is all flexible duct leaves a square tap and curves to its
    //    end; any other starts free (reported).
    // 5. Each run is solved with RouteSolver; a run that does not fit (segments too short for its
    //    fittings) is reported and not drawn.

    public sealed class DuctLineCurve
    {
        public int Id;
        /// <summary>Vertices with the bulge of the segment that follows each (AutoCAD convention).</summary>
        public List<OutlineVertex> Vertices = new List<OutlineVertex>();
        /// <summary>True for a spline (only its ends are used).</summary>
        public bool IsSpline;
        /// <summary>The size from the HVACNORM tag; null when untagged.</summary>
        public DuctSize Size;
        public string System = "";
        public string Layer = "";
        public double Elevation;

        /// <summary>The joining group: the tagged system, else the layer.</summary>
        public string Group
        {
            get { return string.IsNullOrEmpty(System) ? "layer:" + Layer : System.ToUpperInvariant(); }
        }
    }

    public sealed class DuctLineSettings
    {
        public double WeldTolerance = 100;
        /// <summary>Size of untagged curves.</summary>
        public DuctSize DefaultSize = DuctSize.Rect(300, 300);
        public FittingSettings Fittings = new FittingSettings();
        /// <summary>A branch within this many degrees of a right angle gets a tap.</summary>
        public double TapAngleDegrees = 15;
        public double StraightAngleDegrees = 10;
        /// <summary>The root must be a node this close to the picked point (mm).</summary>
        public double RootTolerance = 2000;
        /// <summary>A diffuser this close to a segment is an inline terminal (mm; TerminalReader.BlockRadius).</summary>
        public double InlineDiffuserDistance = 400;
        /// <summary>Half the footprint along the duct of a diffuser without extents (mm).</summary>
        public double InlineDiffuserHalfLength = 300;
        /// <summary>Consecutive lines within this many degrees of each other are one straight duct (S3 of docs/DUCTLINE_SHOE_PLAN.md).</summary>
        public double AlignAngleDegrees = 2;
        /// <summary>A main that ends in a tee goes on this far past the taps of its two branches (mm).</summary>
        public double TeeEndClearance = 100;
        /// <summary>Gap between a tap / inline diffuser and the start of the reducer after it (mm).</summary>
        public double ReducerClearance = 50;
        /// <summary>L5 of docs/DUCTLINE_FIX_PLAN.md: every leaf end gets a straight flexible duct (off by default).</summary>
        public bool FlexToTerminals;
        /// <summary>Length of the flexible duct at a leaf end (mm; the rigid duct stops this far before the end).</summary>
        public double FlexMm = 1500;
        /// <summary>Diameter of the flexible ducts when the terminal has no calculated one (mm; FlexDuctCore.DefaultDiameter).</summary>
        public double FlexDiameter = 250;
        /// <summary>The network continues an existing duct whose open end is near its start (N3 of docs/DUCTLINE_OFFSET_PLAN.md).</summary>
        public bool ContinueExisting = true;
        /// <summary>The longest gap (or overlap) along the existing duct that is closed (mm).</summary>
        public double ContinueGap = 500;
        /// <summary>The shortest flexible duct (mm; AssemblyLibrary.MinFlexMm): a shorter straight end stays rigid.</summary>
        public double FlexMinMm = 300;
        /// <summary>The flexible ducts have two straight edges on the ends of their line, instead of a round far end (user requests 11/12, 16/12).</summary>
        public bool FlexFlatEnd;
        /// <summary>A volume damper (VCD) at every branch, right after its tap (user request 11/12).</summary>
        public bool BranchDampers;
        /// <summary>
        /// Calculate mode with flexible ducts: the whole branch before each flexible duct is round, from where it leaves the main, its diameter
        /// from the sizing table (R1 of docs/DUCTLINE_ROUND_PLAN.md); what does not fit round keeps a rectangular size, reported.
        /// </summary>
        public bool RoundLast;
    }

    /// <summary>
    /// The volume damper of a branch: one `VCD D250` / `VCD 500x300` block between the mouth of the tap and the branch's duct (rigid or
    /// flexible), which starts after it, as in the user's template drawing.
    /// </summary>
    public sealed class DuctLineDamper
    {
        /// <summary>Length along the duct of a rectangular damper (mm; the template's VCD WxH blocks). A round one is as long as its diameter.</summary>
        public const double RectLength = 150;

        /// <summary>The centre of the face at the tap's mouth.</summary>
        public Vec2 Start;
        /// <summary>Unit vector along the branch, away from the main.</summary>
        public Vec2 Direction;
        public DuctSize Size;
        public double Length { get { return LengthOf(Size); } }
        public Vec2 Centre { get { return Start + Direction * (Length / 2); } }

        public static double LengthOf(DuctSize size)
        {
            return size.IsRound ? size.Width : RectLength;
        }

        /// <summary>The template's block name: `VCD D250`, `VCD 500x300`.</summary>
        public static string BlockName(DuctSize size)
        {
            return "VCD " + size.Label;
        }

        /// <summary>The symbol for the preview: the body and the blade.</summary>
        public Outline[] Shapes()
        {
            double half = Size.Width / 2;
            Vec2 side = Direction.Left, end = Start + Direction * Length;
            Outline body = new Outline { Closed = true }, blade = new Outline { Closed = false };
            body.Add(Start + side * half);
            body.Add(end + side * half);
            body.Add(end - side * half);
            body.Add(Start - side * half);
            blade.Add(Centre + (Size.IsRound ? side * (0.3 * Length) - Direction * (0.3 * Length) : side * (half + 50)));
            blade.Add(Centre - (Size.IsRound ? side * (0.3 * Length) - Direction * (0.3 * Length) : side * (half + 50)));
            return new[] { body, blade };
        }
    }

    /// <summary>The straight flexible duct at the leaf end of a run (L5): from the end of the rigid duct to the leaf point.</summary>
    public sealed class DuctLineFlex
    {
        /// <summary>The centre of the rigid duct's end (no fitting at the joint).</summary>
        public Vec2 Start;
        /// <summary>The leaf point (the diffuser end of the line as drawn).</summary>
        public Vec2 End;
        /// <summary>The direction the duct leaves Start when that is not straight at End (off the axis, or from a square tap); else null.</summary>
        public Vec2? StartDir;
        public double Diameter;
        /// <summary>The far end is drawn flat (DuctLineSettings.FlexFlatEnd).</summary>
        public bool FlatEnd;
        /// <summary>Index in DuctLineNetwork.Terminals of the leaf.</summary>
        public int Terminal;

        public double Length { get { return Start.DistanceTo(End); } }
    }

    /// <summary>A diffuser block found in the drawing (read in CAD): its insertion point and plan extents.</summary>
    public sealed class DuctLineDiffuser
    {
        public Vec2 Point;
        public bool HasExtents;
        public Vec2 Min;
        public Vec2 Max;
        public string Name = "";
    }

    /// <summary>A duct block already in the drawing (read in CAD).</summary>
    public sealed class DuctLineExisting
    {
        public DuctSize Size;
        public DuctGeometry Geometry;
        public double Elevation;
    }

    /// <summary>An open end of an existing duct: what a new network can continue (N3 of docs/DUCTLINE_OFFSET_PLAN.md).</summary>
    public sealed class DuctLineOpenEnd
    {
        public DuctSize Size;
        /// <summary>The centre of the end face.</summary>
        public Vec2 Face;
        /// <summary>Unit vector along the duct, out of it.</summary>
        public Vec2 Outward;
        /// <summary>The length of the existing duct.</summary>
        public double Length;
        public double Elevation;
    }

    public sealed class DuctLineRun
    {
        public readonly List<Vec2> Points = new List<Vec2>();
        public readonly List<DuctSize> Sizes = new List<DuctSize>();
        /// <summary>The calculated flow of each segment, parallel to Sizes (null when not calculated).</summary>
        public readonly List<DuctFlowData> Flows = new List<DuctFlowData>();
        /// <summary>The rectangular size of each round piece of an end branch (RoundLast), parallel to Sizes until the run is laid out; else null.</summary>
        internal readonly List<DuctSize> Fallbacks = new List<DuctSize>();
        public readonly HashSet<int> Curves = new HashSet<int>();
        public string Group;
        public double Elevation;
        /// <summary>True when the run starts with a tap on the main's side wall.</summary>
        public bool StartsWithTap;
        public Vec2 TapWallPoint;
        /// <summary>The main's direction (away from the root) at the tap.</summary>
        public Vec2 TapMainAxis;
        public Vec2 TapOutward;
        /// <summary>True when the main is a round duct: a round branch then gets the conical tap, not the shoe.</summary>
        public bool TapMainRound;
        /// <summary>The branch is one flexible duct from the tap on: Sizes[0] is its round size and this the size of the line.</summary>
        internal DuctSize FlexOnlySize;
        /// <summary>The flexible duct leaves the square tap and curves to a line drawn at an angle (S1 of docs/DUCTLINE_SHOE_PLAN.md).</summary>
        internal bool AngledFlex;
        /// <summary>Straight duct the solver must leave at the leaf end for the flexible duct (mm; 0 = none asked).</summary>
        internal double FlexReserveMm;
        /// <summary>What the damper of the branch takes between the tap and the duct (mm; 0 = none).</summary>
        internal double DamperMm;
        /// <summary>The volume damper after the tap (BranchDampers, when the branch is long enough), else null.</summary>
        public DuctLineDamper Damper;
        public RouteResult Result;
        public string Error;
        /// <summary>Pieces in the size of the duct before them, so a reducer starts clear of taps / inline diffusers (indices in Sizes; no
        /// airflow label).</summary>
        public readonly HashSet<int> ExtraPieces = new HashSet<int>();
        /// <summary>The existing duct this run continues (the reducer to another size is at the first point), else null.</summary>
        public DuctLineOpenEnd Previous;
        /// <summary>The flexible duct at the run's leaf end (FlexToTerminals), else null.</summary>
        public DuctLineFlex Flex;

        public bool Ok
        {
            get { return Result != null && Result.Ok; }
        }
    }

    public sealed class DuctLinePlan
    {
        public bool Ok;
        public string Error;
        public Vec2 Root;
        public readonly List<DuctLineRun> Runs = new List<DuctLineRun>();
        public readonly List<string> Reports = new List<string>();
        public readonly List<Vec2> ReportPoints = new List<Vec2>();
        /// <summary>Curves that are part of the drawn network (their runs all solved).</summary>
        public readonly HashSet<int> DoneCurves = new HashSet<int>();
        public int Segments;
        public int Tees;
        public int UntaggedCurves;
    }

    /// <summary>The calculated flow of a duct segment (the HVACAI_FLOW tag and the label): CMH, Pa/m, m/s.</summary>
    public sealed class DuctFlowData
    {
        public double CmH;
        public double PaPerM;
        public double Velocity;
    }

    /// <summary>One tree segment of a network: the duct between a node and its parent (toward the root).</summary>
    public sealed class DuctLineSegment
    {
        public int Index;
        /// <summary>The node toward the root.</summary>
        public int FromNode;
        /// <summary>The node away from the root.</summary>
        public int ToNode;
        public Vec2 Start;
        public Vec2 End;
        public double Length;
        public string Group = "";
        public int Curve;
        /// <summary>The HVACNORM size of the curve; null when untagged.</summary>
        public DuctSize TaggedSize;
    }

    /// <summary>A leaf of the tree (where a diffuser, grille or other terminal is expected), or an inline diffuser.</summary>
    public sealed class DuctLineTerminal
    {
        public int Node;
        /// <summary>A leaf: the end of the line as drawn (its duct may have moved onto the centre line of the part before it).</summary>
        public Vec2 Point;
        /// <summary>Index in DuctLineNetwork.Segments of the segment that ends here.</summary>
        public int Segment;
        /// <summary>True for a diffuser under a run that goes on (an inner node), false for a leaf.</summary>
        public bool Inline;
    }

    /// <summary>
    /// The welded network and its tree (DuctLinePlanner.BuildNetwork), before the runs are laid out. The calculate
    /// mode sizes its segments from the flow that reaches each terminal and sets them with SetSize.
    /// </summary>
    public sealed class DuctLineNetwork
    {
        private readonly List<DuctLinePlanner.Edge> segmentEdges = new List<DuctLinePlanner.Edge>();
        private readonly List<DuctLineSegment> segments = new List<DuctLineSegment>();
        private readonly List<DuctLineTerminal> terminals = new List<DuctLineTerminal>();
        private readonly Dictionary<int, double> flexDiameters = new Dictionary<int, double>();
        /// <summary>Node -> the segment that ends there.</summary>
        private readonly Dictionary<int, int> segmentTo = new Dictionary<int, int>();

        internal DuctLineNetwork(DuctLinePlan failed)
        {
            Base = failed;
            InlineNodes = new Dictionary<int, double>();
        }

        internal DuctLineNetwork(DuctLinePlan plan, List<Vec2> nodes, Dictionary<int, List<DuctLinePlanner.Edge>> children,
            Dictionary<int, DuctLinePlanner.Edge> parentEdge, List<int> order, int root, Dictionary<int, double> inline,
            Dictionary<int, Vec2> drawnEnds)
        {
            Base = plan;
            Nodes = nodes;
            Children = children;
            ParentEdge = parentEdge;
            RootNode = root;
            InlineNodes = inline ?? new Dictionary<int, double>();
            foreach (int node in order)
            {
                DuctLinePlanner.Edge edge = parentEdge[node];
                int from = edge.Other(node);
                DuctLineSegment segment = new DuctLineSegment
                {
                    Index = segments.Count,
                    FromNode = from,
                    ToNode = node,
                    Start = nodes[from],
                    End = nodes[node],
                    Length = nodes[from].DistanceTo(nodes[node]),
                    Group = edge.Group,
                    Curve = edge.Curve,
                    TaggedSize = edge.Size
                };
                segments.Add(segment);
                segmentEdges.Add(edge);
                segmentTo[node] = segment.Index;
                if (!children.ContainsKey(node) || children[node].Count == 0)
                    terminals.Add(new DuctLineTerminal { Node = node, Point = drawnEnds[node], Segment = segment.Index });
            }

            // Inline diffusers after the leaves, so the leaves keep their numbers (T1...).
            for (int i = 0; i < order.Count; i++)
            {
                int node = order[i];
                if (InlineNodes.ContainsKey(node) && children.ContainsKey(node) && children[node].Count > 0)
                    terminals.Add(new DuctLineTerminal { Node = node, Point = nodes[node], Segment = i, Inline = true });
            }
        }

        /// <summary>The plan that BuildNetwork filled (reports, root, counts) or its error.</summary>
        public DuctLinePlan Base { get; private set; }
        public bool Ok { get { return Base.Error == null && Nodes != null; } }
        public string Error { get { return Base.Error; } }
        internal List<Vec2> Nodes { get; private set; }
        internal Dictionary<int, List<DuctLinePlanner.Edge>> Children { get; private set; }
        internal Dictionary<int, DuctLinePlanner.Edge> ParentEdge { get; private set; }
        /// <summary>Nodes with an inline diffuser: half its footprint along the duct (0 = unknown).</summary>
        internal Dictionary<int, double> InlineNodes { get; private set; }
        public int RootNode { get; private set; }
        /// <summary>The existing duct the network continues from its root, else null.</summary>
        public DuctLineOpenEnd Continued { get; internal set; }
        public int NodeCount { get { return Nodes == null ? 0 : Nodes.Count; } }
        public Vec2 RootPoint { get { return Nodes[RootNode]; } }
        /// <summary>The tree segments, parents before children.</summary>
        public IList<DuctLineSegment> Segments { get { return segments; } }
        /// <summary>The leaves of the tree.</summary>
        public IList<DuctLineTerminal> Terminals { get { return terminals; } }

        /// <summary>Sets the size (and flow data) of a segment; Layout then draws it with this size.</summary>
        public void SetSize(int segment, DuctSize size, DuctFlowData flow, DuctSize fallback = null)
        {
            segmentEdges[segment].Size = size;
            segmentEdges[segment].Flow = flow;
            segmentEdges[segment].Fallback = fallback;
        }

        /// <summary>
        /// The segments of the branch that ends at a leaf segment, from the last one toward the root: past bends and joints up to the node where
        /// the duct leaves another one, or up to an inline diffuser. A line from the root with neither is no branch: only the leaf segment.
        /// </summary>
        internal List<int> EndBranch(int leafSegment)
        {
            List<int> branch = new List<int> { leafSegment };
            while (true)
            {
                int from = segments[branch[branch.Count - 1]].FromNode;
                if (from == RootNode)
                    return new List<int> { leafSegment };
                if (Children[from].Count != 1 || InlineNodes.ContainsKey(from))
                    return branch;
                branch.Add(segmentTo[from]);
            }
        }

        /// <summary>Sets the diameter of the flexible duct at a terminal (calculate mode); a value of 0 or less clears it.</summary>
        public void SetFlexDiameter(int terminal, double diameter)
        {
            if (diameter > 0)
                flexDiameters[terminal] = diameter;
            else
                flexDiameters.Remove(terminal);
        }

        /// <summary>The diameter set for the flexible duct at a terminal, or null (Layout then uses DuctLineSettings.FlexDiameter).</summary>
        public double? FlexDiameterOf(int terminal)
        {
            double value;
            return flexDiameters.TryGetValue(terminal, out value) ? (double?)value : null;
        }
    }

    public static class DuctLinePlanner
    {
        internal sealed class Edge
        {
            public int A;
            public int B;
            public DuctSize Size;
            /// <summary>The calculated flow of the segment (calculate mode), else null.</summary>
            public DuctFlowData Flow;
            /// <summary>The rectangular size of a round segment of an end branch (RoundLast), used when the round one does not fit; else null.</summary>
            public DuctSize Fallback;
            public int Curve;
            public string Group;
            public double Elevation;
            public bool Removed;
            /// <summary>The line the edge was drawn on (a point and a unit direction), before its ends were welded.</summary>
            public Vec2 LinePoint;
            public Vec2 LineDir;

            public int Other(int node)
            {
                return node == A ? B : A;
            }
        }

        private sealed class Seg
        {
            public Vec2 P;
            public Vec2 Q;
            public DuctLineCurve Curve;
        }

        // ------------------------------------------------------------------------------ step 1

        /// <summary>The straight centreline of a curve: bends become corners, hops and other arcs chords.</summary>
        public static List<Vec2> Straighten(IList<OutlineVertex> vertices, bool isSpline, out int bends, out int hops)
        {
            bends = 0;
            hops = 0;
            List<Vec2> points = vertices.Select(v => new Vec2(v.X, v.Y)).ToList();
            if (isSpline && points.Count >= 2)
                return new List<Vec2> { points[0], points[points.Count - 1] };
            int n = points.Count;
            if (n < 2)
                return points;

            bool[] arc = new bool[n - 1];
            for (int i = 0; i < n - 1; i++)
                arc[i] = Math.Abs(vertices[i].Bulge) > 1e-9;

            // Point i may be replaced (by a corner); points are kept unless an arc between two straight
            // legs that turn is folded into their intersection.
            Vec2?[] replace = new Vec2?[n];
            bool[] drop = new bool[n];
            for (int i = 0; i < n - 1; i++)
            {
                if (!arc[i])
                    continue;
                bool hasIn = i >= 1 && !arc[i - 1];
                bool hasOut = i + 2 <= n - 1 && !arc[i + 1];
                if (!hasIn || !hasOut)
                    continue; // chord
                Vec2 inDir = (points[i] - points[i - 1]).Normalized();
                Vec2 outDir = (points[i + 2] - points[i + 1]).Normalized();
                double cross = inDir.Cross(outDir);
                if (Math.Abs(cross) < Math.Sin(5 * Math.PI / 180))
                {
                    hops++;
                    continue; // collinear legs: a hop, the chord continues the line
                }

                // Corner: intersection of the incoming and outgoing legs.
                double t = (points[i + 1] - points[i]).Cross(outDir) / cross;
                Vec2 corner = points[i] + inDir * t;
                if (t < -1e-6 || corner.DistanceTo(points[i]) > 20 * Math.Max(1.0, points[i].DistanceTo(points[i + 1])))
                    continue;
                replace[i] = corner;
                drop[i + 1] = true;
                bends++;
            }

            List<Vec2> result = new List<Vec2>();
            for (int i = 0; i < n; i++)
            {
                if (drop[i])
                    continue;
                Vec2 p = replace[i] ?? points[i];
                if (result.Count == 0 || result[result.Count - 1].DistanceTo(p) > 1e-6)
                    result.Add(p);
            }

            return result;
        }

        // ------------------------------------------------------------------------------ steps 2-5

        public static DuctLinePlan Plan(IList<DuctLineCurve> curves, Vec2 rootPick, DuctLineSettings settings,
            IList<DuctLineDiffuser> diffusers = null, IList<DuctLineOpenEnd> openEnds = null)
        {
            return Layout(BuildNetwork(curves, rootPick, settings, diffusers, openEnds), settings);
        }

        /// <summary>
        /// Steps 1-3: the welded and split network and its tree from the root. The sizes of the segments can then
        /// be set (SetSize: the calculate-from-airflow mode) before Layout turns the tree into runs. Diffusers under a
        /// segment (not at a leaf end) become inline terminals; null = none. openEnds = the open ends of the ducts already drawn near the
        /// root (OpenEnds); the network is moved onto the one it continues.
        /// </summary>
        public static DuctLineNetwork BuildNetwork(IList<DuctLineCurve> curves, Vec2 rootPick, DuctLineSettings settings,
            IList<DuctLineDiffuser> diffusers = null, IList<DuctLineOpenEnd> openEnds = null)
        {
            DuctLinePlan plan = new DuctLinePlan();
            List<Seg> segs = new List<Seg>();
            int bends = 0, hops = 0;
            foreach (DuctLineCurve curve in curves)
            {
                if (curve.Size == null)
                    plan.UntaggedCurves++;
                int b, h;
                List<Vec2> points = Straighten(curve.Vertices, curve.IsSpline, out b, out h);
                bends += b;
                hops += h;
                for (int i = 0; i + 1 < points.Count; i++)
                {
                    if (points[i].DistanceTo(points[i + 1]) > 1e-6)
                        segs.Add(new Seg { P = points[i], Q = points[i + 1], Curve = curve });
                }
            }

            if (segs.Count == 0)
            {
                plan.Error = "No line segments were selected.";
                return new DuctLineNetwork(plan);
            }

            if (hops > 0)
                plan.Reports.Add(hops.ToString(CultureInfo.InvariantCulture) + " hop arcs (crossings) were straightened.");

            // Nodes: weld ends, then split segments at tees.
            double tol = settings.WeldTolerance;
            List<Vec2> nodes = new List<Vec2>();
            List<string> nodeGroup = new List<string>();
            // A branch end that meets a main running on past it keeps its own line (N1 of docs/DUCTLINE_OFFSET_PLAN.md): welding it to
            // a node beside it on the main would tilt the branch. The node moves along the main when only the main ends there;
            // when another branch holds it, the end gets a node of its own (apart), however near.
            HashSet<int> apart = new HashSet<int>();
            Dictionary<int, List<Vec2>> nodeDirs = new Dictionary<int, List<Vec2>>();
            Func<Vec2, Seg, int> endNode = (p, s) =>
            {
                Vec2 along = (s.Q - s.P).Normalized();
                int own = -1;
                for (int k = 0; k < nodes.Count && own < 0; k++)
                {
                    if (nodeGroup[k] == s.Curve.Group && nodes[k].DistanceTo(p) <= (apart.Contains(k) ? Math.Min(tol, OwnLine) : tol))
                        own = k;
                }

                Vec2 main;
                if (own >= 0 && ThroughMain(segs, s, p, tol, out main) && Math.Abs((p - nodes[own]).Dot(main)) > OwnLine)
                {
                    if (nodeDirs[own].All(d => Math.Abs(d.Cross(main)) < TeeSine))
                    {
                        nodes[own] = nodes[own] + main * (p - nodes[own]).Dot(main);
                    }
                    else
                    {
                        own = -1;
                        apart.Add(nodes.Count);
                    }
                }

                if (own < 0)
                {
                    nodes.Add(p);
                    nodeGroup.Add(s.Curve.Group);
                    own = nodes.Count - 1;
                    nodeDirs[own] = new List<Vec2>();
                }

                nodeDirs[own].Add(along);
                return own;
            };

            List<int[]> ends = new List<int[]>();
            foreach (Seg s in segs)
                ends.Add(new[] { endNode(s.P, s), endNode(s.Q, s) });

            List<Edge> edges = new List<Edge>();
            for (int i = 0; i < segs.Count; i++)
            {
                Seg s = segs[i];
                Vec2 a = nodes[ends[i][0]];
                Vec2 b = nodes[ends[i][1]];
                Vec2 axis = b - a;
                double length = axis.Length;
                if (length < 1e-6)
                    continue;
                Vec2 dir = axis / length;
                List<KeyValuePair<double, int>> cuts = new List<KeyValuePair<double, int>>();
                for (int k = 0; k < nodes.Count; k++)
                {
                    if (k == ends[i][0] || k == ends[i][1] || nodeGroup[k] != s.Curve.Group)
                        continue;
                    double along = (nodes[k] - a).Dot(dir);
                    double end = apart.Contains(k) ? Math.Min(tol, OwnLine / 2) : tol;
                    if (along <= end || along >= length - end)
                        continue;
                    double across = Math.Abs((nodes[k] - a).Cross(dir));
                    if (across <= tol)
                        cuts.Add(new KeyValuePair<double, int>(along, k));
                }

                cuts.Sort((x, y) => x.Key.CompareTo(y.Key));
                int from = ends[i][0];
                foreach (KeyValuePair<double, int> cut in cuts)
                {
                    nodes[cut.Value] = a + dir * cut.Key; // the tee node sits on the main's centreline
                    edges.Add(NewEdge(from, cut.Value, s));
                    from = cut.Value;
                    plan.Tees++;
                }

                edges.Add(NewEdge(from, ends[i][1], s));
            }

            Dictionary<int, double> inline = new Dictionary<int, double>();
            if (diffusers != null && diffusers.Count > 0)
            {
                edges = AttachDiffusers(diffusers, nodes, nodeGroup, edges, inline, settings);
                if (inline.Count > 0)
                    plan.Reports.Add(inline.Count.ToString(CultureInfo.InvariantCulture)
                        + " diffusers under the ducts are inline terminals (the duct goes on past them).");
            }

            plan.Segments = edges.Count;
            Dictionary<int, List<Edge>> adjacency = new Dictionary<int, List<Edge>>();
            foreach (Edge e in edges)
            {
                if (e.A == e.B)
                    continue;
                Adj(adjacency, e.A).Add(e);
                Adj(adjacency, e.B).Add(e);
            }

            // Root: the node nearest the pick.
            int root = -1;
            double best = double.MaxValue;
            foreach (int k in adjacency.Keys)
            {
                double d = nodes[k].DistanceTo(rootPick);
                if (d < best)
                {
                    best = d;
                    root = k;
                }
            }

            if (root < 0 || best > settings.RootTolerance)
            {
                plan.Error = "Pick the start point near the fan / AHU end of a selected line.";
                return new DuctLineNetwork(plan);
            }

            plan.Root = nodes[root];
            if (Adj(adjacency, root).Count > 1)
            {
                plan.Reports.Add("The start point is not a line end: every line leaving it starts its own run.");
                plan.ReportPoints.Add(nodes[root]);
            }

            // Tree by breadth-first search from the root.
            Dictionary<int, Edge> parentEdge = new Dictionary<int, Edge>();
            Dictionary<int, List<Edge>> children = new Dictionary<int, List<Edge>>();
            HashSet<int> seen = new HashSet<int> { root };
            List<int> order = new List<int>();
            Queue<int> queue = new Queue<int>();
            queue.Enqueue(root);
            HashSet<Edge> used = new HashSet<Edge>();
            while (queue.Count > 0)
            {
                int n = queue.Dequeue();
                children[n] = new List<Edge>();
                foreach (Edge e in Adj(adjacency, n))
                {
                    if (used.Contains(e))
                        continue;
                    used.Add(e);
                    int m = e.Other(n);
                    if (seen.Contains(m))
                    {
                        e.Removed = true;
                        plan.Reports.Add("A loop: one segment is left out.");
                        plan.ReportPoints.Add((nodes[n] + nodes[m]) * 0.5);
                        continue;
                    }

                    seen.Add(m);
                    order.Add(m);
                    parentEdge[m] = e;
                    children[n].Add(e);
                    queue.Enqueue(m);
                }
            }

            int unreached = edges.Count(e => !used.Contains(e) && e.A != e.B);
            if (unreached > 0)
            {
                plan.Reports.Add(unreached.ToString(CultureInfo.InvariantCulture)
                    + " segments are not connected to the start point (another system, or a gap wider than the weld tolerance) and were left alone.");
                foreach (Edge e in edges.Where(x => !used.Contains(x) && x.A != x.B).Take(5))
                    plan.ReportPoints.Add((nodes[e.A] + nodes[e.B]) * 0.5);
            }

            Dictionary<int, Vec2> drawnEnds = order.Where(n => children[n].Count == 0).ToDictionary(n => n, n => nodes[n]);
            AlignStraights(nodes, children, root, settings, plan);
            plan.Root = nodes[root];
            DuctLineOpenEnd continued = settings.ContinueExisting && openEnds != null && openEnds.Count > 0
                ? ContinueExisting(openEnds, nodes, children, root, settings, plan) : null;
            return new DuctLineNetwork(plan, nodes, children, parentEdge, order, root, inline, drawnEnds) { Continued = continued };
        }

        /// <summary>
        /// S3 of docs/DUCTLINE_SHOE_PLAN.md: a straight part drawn as several lines up to the weld tolerance off each other would be drawn
        /// slightly tilted, because their ends are welded. Such a part (lines within AlignAngleDegrees, small side steps included) goes onto one
        /// centre line, from its end toward the root in the direction of its first line (of a later one only when that is much longer). A node with a branch or a turn moves
        /// to where that line as drawn meets the centre line, so branches keep their own line. Lines further off stay as drawn (reported).
        /// </summary>
        private static void AlignStraights(List<Vec2> nodes, Dictionary<int, List<Edge>> children, int root, DuctLineSettings settings,
            DuctLinePlan plan)
        {
            const double Moved = 1;
            const double MuchLonger = 3;
            double tol = settings.WeldTolerance + 1;
            double alignCos = Math.Cos(settings.AlignAngleDegrees * Math.PI / 180);
            int parts = 0;
            double furthest = 0;
            Queue<KeyValuePair<int, Edge>> starts = new Queue<KeyValuePair<int, Edge>>(children[root].Select(e => new KeyValuePair<int, Edge>(root, e)));
            while (starts.Count > 0)
            {
                KeyValuePair<int, Edge> first = starts.Dequeue();
                List<int> chain = new List<int> { first.Key, first.Value.Other(first.Key) };
                List<Edge> edges = new List<Edge> { first.Value };
                Vec2 origin = nodes[first.Key];
                Func<Edge, int, Vec2> along = (e, from) =>
                {
                    Vec2 chord = nodes[e.Other(from)] - nodes[from];
                    return e.LineDir.Dot(chord) < 0 ? -e.LineDir : e.LineDir;
                };
                Vec2 dir = along(first.Value, first.Key);
                double length = nodes[chain[0]].DistanceTo(nodes[chain[1]]);
                Func<Vec2, int, bool> near = (d, node) => Math.Abs((nodes[node] - origin).Cross(d)) <= tol;

                while (true)
                {
                    int at = chain[chain.Count - 1];
                    Edge next = null, step = null;
                    double best = alignCos;
                    foreach (Edge child in children[at])
                    {
                        double dot = along(child, at).Dot(dir);
                        if (dot >= best)
                        {
                            best = dot;
                            next = child;
                            step = null;
                        }
                        else if (next == null && dot > 0.1 && children[at].Count == 1)
                        {
                            // A side step: a short line across to the next parallel one.
                            int over = child.Other(at);
                            Edge after = children[over].FirstOrDefault(e => along(e, over).Dot(dir) >= alignCos);
                            if (after != null && near(dir, over) && near(dir, after.Other(over)))
                            {
                                next = child;
                                step = after;
                            }
                        }
                    }

                    if (next == null)
                        break;
                    int to = next.Other(at);
                    double own = nodes[at].DistanceTo(nodes[to]);
                    bool turn = step == null && own > MuchLonger * length;
                    Vec2 trial = turn ? along(next, at) : dir;
                    double off = Math.Max(Math.Abs((nodes[to] - origin).Cross(trial)), chain.Max(n => Math.Abs((nodes[n] - origin).Cross(trial))));
                    if (off > tol)
                    {
                        plan.Reports.Add("The ducts at " + Format(nodes[at]) + " were not put on one centre line: their lines are "
                            + off.ToString("0", CultureInfo.InvariantCulture) + " mm off each other.");
                        plan.ReportPoints.Add(nodes[at]);
                        break;
                    }

                    dir = trial;
                    if (turn)
                        length = own;
                    chain.Add(to);
                    edges.Add(next);
                }

                // The new place of each node after the first, in order along the centre line.
                List<Vec2> places = new List<Vec2> { origin };
                double last = 0;
                for (int i = 1; i < chain.Count && places != null; i++)
                {
                    Vec2 from = nodes[chain[i]] - origin;
                    double at = from.Dot(dir);
                    foreach (Edge side in children[chain[i]])
                    {
                        if (i < edges.Count && side == edges[i])
                            continue;
                        double cross = dir.Cross(side.LineDir);
                        double meets = Math.Abs(cross) < 0.1 ? at : (side.LinePoint - origin).Cross(side.LineDir) / cross;
                        if (Math.Abs(meets - at) <= 1.5 * settings.WeldTolerance)
                        {
                            at = meets;
                            break;
                        }
                    }

                    if (at <= last + 1 || Math.Abs(from.Cross(dir)) > tol)
                        places = null; // out of order, or a first line far off its own start: left as it is
                    else
                        places.Add(origin + dir * at);
                    last = at;
                }

                if (places != null)
                {
                    double shift = 0;
                    for (int i = 1; i < chain.Count; i++)
                    {
                        shift = Math.Max(shift, Math.Abs((nodes[chain[i]] - origin).Cross(dir)));
                        nodes[chain[i]] = places[i];
                    }

                    if (shift > Moved)
                    {
                        parts++;
                        furthest = Math.Max(furthest, shift);
                    }
                }

                for (int i = 1; i < chain.Count; i++)
                {
                    foreach (Edge side in children[chain[i]])
                    {
                        if (i >= edges.Count || side != edges[i])
                            starts.Enqueue(new KeyValuePair<int, Edge>(chain[i], side));
                    }
                }
            }

            if (parts > 0)
            {
                plan.Reports.Add(parts.ToString(CultureInfo.InvariantCulture) + " straight parts were put on one centre line (moved up to "
                    + furthest.ToString("0", CultureInfo.InvariantCulture) + " mm).");
            }
        }

        /// <summary>
        /// The open ends of existing ducts: an end is joined, not open, when the end of another duct lies on it or a fitting outline has
        /// both corners of its face. fittingVertices = the vertices of the HVACAI_FITTING outlines.
        /// </summary>
        public static List<DuctLineOpenEnd> OpenEnds(IList<DuctLineExisting> ducts, IList<Vec2> fittingVertices)
        {
            const double Joined = 10;
            List<DuctLineOpenEnd> ends = new List<DuctLineOpenEnd>();
            List<int> owner = new List<int>();
            for (int i = 0; i < ducts.Count; i++)
            {
                DuctGeometry g = ducts[i].Geometry;
                foreach (bool atEnd in new[] { false, true })
                {
                    ends.Add(new DuctLineOpenEnd
                    {
                        Size = ducts[i].Size,
                        Face = atEnd ? g.End : g.Start,
                        Outward = atEnd ? g.Axis : -g.Axis,
                        Length = g.Length,
                        Elevation = ducts[i].Elevation
                    });
                    owner.Add(i);
                }
            }

            List<DuctLineOpenEnd> open = new List<DuctLineOpenEnd>();
            for (int i = 0; i < ends.Count; i++)
            {
                DuctLineOpenEnd end = ends[i];
                bool joined = false;
                for (int j = 0; j < ends.Count && !joined; j++)
                    joined = owner[j] != owner[i] && ends[j].Face.DistanceTo(end.Face) <= Joined && ends[j].Outward.Dot(end.Outward) < 0;
                Vec2 half = end.Outward.Left * (end.Size.Width / 2);
                if (!joined && fittingVertices != null)
                {
                    joined = fittingVertices.Any(v => v.DistanceTo(end.Face + half) <= Joined)
                        && fittingVertices.Any(v => v.DistanceTo(end.Face - half) <= Joined);
                }

                if (!joined)
                    open.Add(end);
            }

            return open;
        }

        /// <summary>
        /// N3: when the line from the root leaves an open end of an existing duct (parallel, gap up to ContinueGap, offset up to half its
        /// width, same elevation), the nodes of its straight part move onto that duct's centre line and the root to its face. Branches
        /// and the line after a turn keep their own line: their node slides along it. Returns the end, or null.
        /// </summary>
        private static DuctLineOpenEnd ContinueExisting(IList<DuctLineOpenEnd> openEnds, List<Vec2> nodes, Dictionary<int, List<Edge>> children,
            int root, DuctLineSettings settings, DuctLinePlan plan)
        {
            if (children[root].Count != 1)
                return null;
            Edge first = children[root][0];
            int second = first.Other(root);
            Vec2 dir = (nodes[second] - nodes[root]).Normalized();
            DuctLineOpenEnd end = null;
            double best = double.MaxValue;
            foreach (DuctLineOpenEnd candidate in openEnds)
            {
                Vec2 from = nodes[root] - candidate.Face;
                double along = from.Dot(candidate.Outward);
                double across = Math.Abs(from.Dot(candidate.Outward.Left));
                if (dir.Dot(candidate.Outward) < Math.Cos(10 * Math.PI / 180) || Math.Abs(along) > settings.ContinueGap
                    || across > candidate.Size.Width / 2 + 1e-6 || from.Length >= best)
                    continue;
                best = from.Length;
                end = candidate;
            }

            if (end == null)
                return null;
            string name = "the existing " + end.Size.Label + " duct at " + Format(end.Face);
            Action<string> refuse = why =>
            {
                plan.Reports.Add("The network was not joined to " + name + ": " + why);
                plan.ReportPoints.Add(end.Face);
            };
            if (Math.Abs(end.Elevation - first.Elevation) > 1)
            {
                refuse("it is at another elevation (" + end.Elevation.ToString("0", CultureInfo.InvariantCulture) + " mm, the line at "
                    + first.Elevation.ToString("0", CultureInfo.InvariantCulture) + " mm).");
                return null;
            }

            double angle = Math.Abs(Math.Asin(Math.Max(-1, Math.Min(1, dir.Cross(end.Outward)))));
            if (angle > DuctFittings.CollinearAngle)
            {
                refuse("the line is not parallel to it (" + (angle * 180 / Math.PI).ToString("0.0", CultureInfo.InvariantCulture) + " degrees).");
                return null;
            }

            // The straight part from the root: new position of each node on the centre line.
            double offset = (nodes[root] - end.Face).Dot(end.Outward.Left);
            Dictionary<int, Vec2> moved = new Dictionary<int, Vec2> { { root, end.Face } };
            int at = second;
            double last = 0;
            while (at >= 0)
            {
                int straight = -1;
                Edge turns = null;
                foreach (Edge child in children[at])
                {
                    Vec2 axis = (nodes[child.Other(at)] - nodes[at]).Normalized();
                    if (axis.Dot(dir) > 0 && Math.Abs(axis.Cross(dir)) <= Math.Sin(DuctFittings.CollinearAngle))
                        straight = child.Other(at);
                    else if (turns == null)
                        turns = child;
                }

                double along = (nodes[at] - end.Face).Dot(end.Outward);
                if (turns != null)
                {
                    // Where the line of the branch (or of the part after the turn) meets the centre line.
                    Vec2 axis = (nodes[turns.Other(at)] - nodes[at]).Normalized();
                    double cross = end.Outward.Cross(axis);
                    if (Math.Abs(cross) > 0.1)
                        along = (nodes[at] - end.Face).Cross(axis) / cross;
                }

                if (along <= last + 1)
                {
                    refuse("the line turns or branches before its end.");
                    return null;
                }

                moved[at] = end.Face + end.Outward * along;
                last = along;
                at = straight;
            }

            foreach (KeyValuePair<int, Vec2> pair in moved)
                nodes[pair.Key] = pair.Value;
            plan.Root = end.Face;
            plan.Reports.Add("The network continues " + name + ": its line moved "
                + Math.Abs(offset).ToString("0", CultureInfo.InvariantCulture) + " mm onto the centre line of that duct.");
            return end;
        }

        /// <summary>A branch end this far off its own line by welding (mm) is no longer the line as drawn.</summary>
        private const double OwnLine = 5;
        /// <summary>The sine of the angle (30 degrees) from which a line meeting another is a branch of it, not its continuation.</summary>
        private const double TeeSine = 0.5;

        /// <summary>
        /// Whether a main (one segment, or collinear ones end to end) passes the end p of s at an angle and runs on more than the
        /// weld tolerance on both sides; a corner with a small overshoot is not a tee. main = its direction.
        /// </summary>
        private static bool ThroughMain(List<Seg> segs, Seg s, Vec2 p, double tol, out Vec2 main)
        {
            main = new Vec2(1, 0);
            Vec2 own = (s.Q - s.P).Normalized();
            foreach (Seg t in segs)
            {
                if (t == s || t.Curve.Group != s.Curve.Group || !Beside(t, p, tol))
                    continue;
                Vec2 dir = (t.Q - t.P).Normalized();
                if (Math.Abs(dir.Cross(own)) < TeeSine)
                    continue;
                bool[] runsOn = new bool[2];
                for (int side = 0; side < 2; side++)
                {
                    Vec2 beyond = p + dir * ((side == 0 ? 1 : -1) * (tol + 1));
                    runsOn[side] = segs.Any(u => u != s && u.Curve.Group == s.Curve.Group
                        && Math.Abs((u.Q - u.P).Normalized().Cross(dir)) < 0.05 && Beside(u, beyond, tol));
                }

                if (runsOn[0] && runsOn[1])
                {
                    main = dir;
                    return true;
                }
            }

            return false;
        }

        /// <summary>Whether a point lies within the tolerance beside a segment (not past its ends).</summary>
        private static bool Beside(Seg s, Vec2 p, double tol)
        {
            Vec2 axis = s.Q - s.P;
            double length = axis.Length;
            Vec2 dir = axis / length;
            double along = (p - s.P).Dot(dir);
            return along >= -1e-6 && along <= length + 1e-6 && Math.Abs((p - s.P).Cross(dir)) <= tol;
        }

        /// <summary>
        /// Inline diffusers (L1 of docs/DUCTLINE_FIX_PLAN.md): each diffuser attaches to the nearest segment within
        /// InlineDiffuserDistance whose interior its projection falls on. Near an inner node (weld tolerance) that node is
        /// marked; otherwise the segment is split there. A diffuser near a line end (a leaf, or the root) is left to the
        /// terminal reading of that end. inline gets node -> half the footprint along the duct (0 = unknown).
        /// </summary>
        private static List<Edge> AttachDiffusers(IList<DuctLineDiffuser> diffusers, List<Vec2> nodes, List<string> nodeGroup,
            List<Edge> edges, Dictionary<int, double> inline, DuctLineSettings settings)
        {
            double tol = settings.WeldTolerance;
            double reach = settings.InlineDiffuserDistance;
            Dictionary<int, int> degree = new Dictionary<int, int>();
            foreach (Edge e in edges)
            {
                if (e.A == e.B)
                    continue;
                int count;
                degree.TryGetValue(e.A, out count);
                degree[e.A] = count + 1;
                degree.TryGetValue(e.B, out count);
                degree[e.B] = count + 1;
            }

            List<int> ends = degree.Where(p => p.Value == 1).Select(p => p.Key).ToList();
            Action<int, double> mark = (node, half) =>
            {
                double old;
                inline[node] = inline.TryGetValue(node, out old) ? Math.Max(old, half) : half;
            };

            Dictionary<Edge, List<KeyValuePair<double, double>>> cuts = new Dictionary<Edge, List<KeyValuePair<double, double>>>();
            foreach (DuctLineDiffuser diffuser in diffusers)
            {
                if (diffuser == null || ends.Any(k => nodes[k].DistanceTo(diffuser.Point) <= reach))
                    continue;
                Edge best = null;
                double bestAcross = double.MaxValue, bestAlong = 0, bestLength = 0;
                Vec2 bestDir = new Vec2(1, 0);
                foreach (Edge e in edges)
                {
                    if (e.A == e.B)
                        continue;
                    Vec2 a = nodes[e.A];
                    Vec2 axis = nodes[e.B] - a;
                    double length = axis.Length;
                    if (length < 1e-6)
                        continue;
                    Vec2 dir = axis / length;
                    double along = (diffuser.Point - a).Dot(dir);
                    if (along < 0 || along > length)
                        continue;
                    double across = Math.Abs((diffuser.Point - a).Cross(dir));
                    if (across <= reach && across < bestAcross)
                    {
                        best = e;
                        bestAcross = across;
                        bestAlong = along;
                        bestLength = length;
                        bestDir = dir;
                    }
                }

                if (best == null)
                    continue;
                double half = HalfAlong(diffuser, bestDir);
                if (bestAlong <= tol || bestAlong >= bestLength - tol)
                {
                    int node = bestAlong <= tol ? best.A : best.B;
                    int count;
                    if (degree.TryGetValue(node, out count) && count >= 2)
                        mark(node, half);
                    continue;
                }

                List<KeyValuePair<double, double>> list;
                if (!cuts.TryGetValue(best, out list))
                {
                    list = new List<KeyValuePair<double, double>>();
                    cuts[best] = list;
                }

                list.Add(new KeyValuePair<double, double>(bestAlong, half));
            }

            if (cuts.Count == 0)
                return edges;

            List<Edge> result = new List<Edge>();
            foreach (Edge e in edges)
            {
                List<KeyValuePair<double, double>> list;
                if (!cuts.TryGetValue(e, out list))
                {
                    result.Add(e);
                    continue;
                }

                list.Sort((x, y) => x.Key.CompareTo(y.Key));
                Vec2 a = nodes[e.A];
                Vec2 dir = (nodes[e.B] - a).Normalized();
                int from = e.A;
                int last = -1;
                double lastAlong = 0;
                foreach (KeyValuePair<double, double> cut in list)
                {
                    if (last >= 0 && cut.Key - lastAlong <= tol)
                    {
                        mark(last, cut.Value); // two diffusers closer than the weld tolerance: one node
                        continue;
                    }

                    nodes.Add(a + dir * cut.Key);
                    nodeGroup.Add(e.Group);
                    int node = nodes.Count - 1;
                    result.Add(CopyEdge(e, from, node));
                    mark(node, cut.Value);
                    from = node;
                    last = node;
                    lastAlong = cut.Key;
                }

                result.Add(CopyEdge(e, from, e.B));
            }

            return result;
        }

        /// <summary>Half the diffuser's plan extents measured along the duct direction; 0 without extents.</summary>
        private static double HalfAlong(DuctLineDiffuser diffuser, Vec2 dir)
        {
            if (!diffuser.HasExtents)
                return 0;
            double lo = double.MaxValue, hi = double.MinValue;
            foreach (Vec2 corner in new[]
            {
                diffuser.Min, diffuser.Max, new Vec2(diffuser.Min.X, diffuser.Max.Y), new Vec2(diffuser.Max.X, diffuser.Min.Y)
            })
            {
                double t = corner.Dot(dir);
                lo = Math.Min(lo, t);
                hi = Math.Max(hi, t);
            }

            return Math.Max(0, (hi - lo) / 2);
        }

        private static Edge CopyEdge(Edge e, int a, int b)
        {
            return new Edge
            {
                A = a, B = b, Size = e.Size, Curve = e.Curve, Group = e.Group, Elevation = e.Elevation,
                LinePoint = e.LinePoint, LineDir = e.LineDir
            };
        }

        /// <summary>
        /// Steps 4-5: the runs of a network, with the sizes of its segments (SetSize, else the HVACNORM tag, else the
        /// default size), each solved with the RouteSolver. BuildNetwork followed by Layout is Plan.
        /// </summary>
        public static DuctLinePlan Layout(DuctLineNetwork network, DuctLineSettings settings)
        {
            if (!network.Ok)
                return network.Base;
            DuctLinePlan plan = new DuctLinePlan
            {
                Root = network.Base.Root,
                Segments = network.Base.Segments,
                Tees = network.Base.Tees,
                UntaggedCurves = network.Base.UntaggedCurves
            };
            plan.Reports.AddRange(network.Base.Reports);
            plan.ReportPoints.AddRange(network.Base.ReportPoints);
            List<Vec2> nodes = network.Nodes;
            Dictionary<int, List<Edge>> children = network.Children;
            Dictionary<int, Edge> parentEdge = network.ParentEdge;
            Dictionary<int, double> inline = network.InlineNodes;
            int root = network.RootNode;
            Dictionary<int, int> leafTerminal = new Dictionary<int, int>();
            for (int i = 0; i < network.Terminals.Count; i++)
            {
                if (!network.Terminals[i].Inline)
                    leafTerminal[network.Terminals[i].Node] = i;
            }

            // Runs.
            double straightCos = Math.Cos(settings.StraightAngleDegrees * Math.PI / 180);
            double tapSin = Math.Sin(settings.TapAngleDegrees * Math.PI / 180);
            Stack<DuctLineRun> pending = new Stack<DuctLineRun>();
            Stack<Edge> pendingEdge = new Stack<Edge>();
            foreach (Edge first in children[root])
            {
                DuctLineRun run = new DuctLineRun { Group = first.Group, Elevation = first.Elevation, Previous = network.Continued };
                run.Points.Add(nodes[root]);
                pending.Push(run);
                pendingEdge.Push(first);
            }

            while (pending.Count > 0)
            {
                DuctLineRun run = pending.Pop();
                Edge edge = pendingEdge.Pop();
                if (run.AngledFlex)
                {
                    AddAngledFlex(run, edge, network, leafTerminal, settings);
                    plan.Runs.Add(run);
                    continue;
                }

                int from = parentEdge.ContainsKey(edge.A) && parentEdge[edge.A] == edge ? edge.B : edge.A;
                List<RunNode> passed = new List<RunNode>();
                if (run.Previous != null)
                    passed.Add(new RunNode { Node = run.Points[0] }); // the joint: its reducer may go after the first branches too
                List<KeyValuePair<Vec2, DuctSize>> taps = new List<KeyValuePair<Vec2, DuctSize>>();
                bool merge = false;
                bool turned = false;
                double firstBlock = double.MaxValue; // from the run's start to the first tap / inline diffuser on its first straight
                int lastNode = -1;
                while (edge != null)
                {
                    int to = edge.Other(from);
                    lastNode = to;
                    DuctSize size = run.FlexOnlySize != null ? run.Sizes.FirstOrDefault() ?? Flexible(network, leafTerminal, to, settings)
                        : edge.Size ?? settings.DefaultSize;
                    if (merge)
                    {
                        // The previous node was an inline diffuser with the same size on both sides: one duct.
                        run.Points[run.Points.Count - 1] = nodes[to];
                    }
                    else
                    {
                        run.Points.Add(nodes[to]);
                        run.Sizes.Add(size);
                        run.Flows.Add(edge.Flow);
                        run.Fallbacks.Add(settings.RoundLast && size.IsRound ? edge.Fallback : null);
                    }

                    run.Curves.Add(edge.Curve);
                    Vec2 dir = (nodes[to] - nodes[from]).Normalized();

                    List<Edge> next = children.ContainsKey(to) ? children[to] : new List<Edge>();
                    Edge straight = null;
                    foreach (Edge c in next)
                    {
                        if ((nodes[c.Other(to)] - nodes[to]).Normalized().Dot(dir) >= straightCos)
                            straight = c;
                    }

                    Edge go = straight;
                    if (go == null && next.Count == 1)
                        go = next[0];
                    bool tee = go == null && next.Count == 2 && next.All(c =>
                        Math.Abs((nodes[c.Other(to)] - nodes[to]).Normalized().Dot(dir)) <= tapSin)
                        && (nodes[next[0].Other(to)] - nodes[to]).Normalized().Dot((nodes[next[1].Other(to)] - nodes[to]).Normalized()) < 0;
                    if (go == null && next.Count > 1 && !tee)
                    {
                        go = next.OrderByDescending(c => Area(c.Size ?? settings.DefaultSize)).First();
                        plan.Reports.Add("A bullhead tee: the run follows the larger branch; the other starts without a tap.");
                        plan.ReportPoints.Add(nodes[to]);
                    }

                    RunNode here = new RunNode { Node = nodes[to] };
                    double pastTee = 0;
                    foreach (Edge side in next)
                    {
                        if (side == go)
                            continue;
                        DuctLineRun branch = new DuctLineRun { Group = side.Group, Elevation = side.Elevation };
                        Vec2 outward = (nodes[side.Other(to)] - nodes[to]).Normalized();
                        bool square = Math.Abs(outward.Dot(dir)) <= tapSin && (straight != null || tee);
                        DuctSize flexible = Flexible(network, leafTerminal, side.Other(to), settings);
                        if (!square && straight != null && flexible != null)
                        {
                            // All flexible duct: a square tap on that side, and the duct curves from it to the end of the line.
                            Vec2 across = dir.Cross(outward) >= 0 ? dir.Left : -dir.Left;
                            Vec2 mouth = nodes[to] + across * (size.Width / 2 + DuctFittings.TapLead(flexible, settings.Fittings, size.IsRound));
                            Vec2 end = network.Terminals[leafTerminal[side.Other(to)]].Point;
                            double damper = settings.BranchDampers ? DuctLineDamper.LengthOf(flexible) : 0;
                            if (damper > 0 && AngledFits(end - mouth - across * damper, across, settings))
                            {
                                branch.AngledFlex = true;
                                branch.DamperMm = damper;
                            }
                            else
                            {
                                branch.AngledFlex = AngledFits(end - mouth, across, settings);
                                if (branch.AngledFlex && damper > 0)
                                    ReportNoDamper(plan, nodes[to]);
                            }

                            if (branch.AngledFlex)
                                outward = across;
                        }

                        if (square || branch.AngledFlex)
                        {
                            branch.StartsWithTap = true;
                            branch.TapMainAxis = dir;
                            branch.TapMainRound = size.IsRound;
                            branch.TapOutward = outward;
                            branch.TapWallPoint = nodes[to] + outward * (size.Width / 2);
                            branch.Points.Add(branch.TapWallPoint);
                            DuctSize branchSize = side.Size ?? settings.DefaultSize;
                            if (square && flexible != null)
                            {
                                double rest = nodes[to].DistanceTo(nodes[side.Other(to)]) - size.Width / 2
                                    - DuctFittings.TapLead(flexible, settings.Fittings, size.IsRound);
                                double damper = settings.BranchDampers ? DuctLineDamper.LengthOf(flexible) : 0;
                                if (rest - damper >= settings.FlexMinMm && rest - damper <= settings.FlexMm + 1
                                    || rest >= settings.FlexMinMm && rest <= settings.FlexMm + 1)
                                    branch.FlexOnlySize = branchSize;
                            }

                            if (branch.AngledFlex || branch.FlexOnlySize != null)
                                branchSize = flexible;
                            double upstream, downstream;
                            DuctFittings.TapFits(double.MaxValue, 0, branchSize, settings.Fittings, out upstream, out downstream, size.IsRound);
                            pastTee = Math.Max(pastTee, downstream + settings.TeeEndClearance);
                            here.Clear = Math.Max(here.Clear, downstream + settings.ReducerClearance);
                            here.Upstream = Math.Max(here.Upstream, upstream);
                            here.Taps.Add(branch);
                            taps.Add(new KeyValuePair<Vec2, DuctSize>(nodes[to], branchSize));
                        }
                        else
                        {
                            branch.Points.Add(nodes[to]);
                            if (straight != null)
                            {
                                plan.Reports.Add("A branch leaves at an angle: it starts without a tap.");
                                plan.ReportPoints.Add(nodes[to]);
                            }
                        }

                        pending.Push(branch);
                        pendingEdge.Push(side);
                    }

                    if (tee)
                    {
                        // The main ends here: its last duct goes on past the two taps.
                        run.Points[run.Points.Count - 1] = nodes[to] + dir * pastTee;
                        here.Segment = run.Sizes.Count;
                        passed.Add(here);
                    }

                    merge = false;
                    if (go != null && go == straight)
                    {
                        DuctSize outSize = go.Size ?? settings.DefaultSize;
                        double half;
                        bool isInline = inline.TryGetValue(to, out half);
                        if (isInline)
                        {
                            if (half <= 0)
                                half = settings.InlineDiffuserHalfLength;
                            here.Clear = Math.Max(here.Clear, half + settings.ReducerClearance);
                            here.Upstream = Math.Max(here.Upstream, half);
                        }

                        if (outSize.Equals(size) && isInline && next.Count == 1 && edge.Flow == null && go.Flow == null)
                        {
                            merge = true;
                        }
                        else
                        {
                            here.Segment = run.Sizes.Count;
                            passed.Add(here);
                        }
                    }

                    if (!turned && here.Upstream > 0)
                        firstBlock = Math.Min(firstBlock, run.Points[0].DistanceTo(nodes[to]) - here.Upstream);
                    turned = turned || straight == null || go != straight;
                    from = to;
                    edge = go;
                }

                // A flexible-only branch whose main grew (CarrySizes moved its tap): the rest may now be too short for it.
                if (run.FlexOnlySize != null && run.Points[0].DistanceTo(run.Points[1])
                    - DuctFittings.TapLead(run.Sizes[0], settings.Fittings, run.TapMainRound) < settings.FlexMinMm)
                    run.Sizes[0] = run.FlexOnlySize;
                FitRun(run, passed, firstBlock, leafTerminal.ContainsKey(lastNode), settings, plan);
                if (!run.Ok && run.Previous != null)
                {
                    DuctLineOpenEnd previous = run.Previous;
                    string why = run.Error;
                    run.Previous = null;
                    run.Error = null;
                    Solve(run, settings);
                    if (run.Ok)
                    {
                        plan.Reports.Add("No reducer from the existing " + previous.Size.Label + " duct at " + Format(previous.Face) + ": " + why);
                        plan.ReportPoints.Add(previous.Face);
                    }
                }

                plan.Runs.Add(run);
                if (!run.Ok)
                {
                    int bad = run.Result == null ? -1 : run.Result.FailedSegment;
                    bool located = bad >= 0 && bad + 1 < run.Points.Count;
                    plan.Reports.Add("A run could not be drawn: " + run.Error
                        + (located ? " It is the segment from " + Format(run.Points[bad]) + " to " + Format(run.Points[bad + 1]) + "." : ""));
                    plan.ReportPoints.Add(run.Points[located ? bad : 0]);
                }
                else
                {
                    CheckTaps(run, taps, settings, plan);
                    PlaceDamper(run, settings);
                    int terminal;
                    if (settings.FlexToTerminals && leafTerminal.TryGetValue(lastNode, out terminal))
                        AddFlex(run, terminal, network.Terminals[terminal].Point, network.FlexDiameterOf(terminal) ?? settings.FlexDiameter, settings, plan);
                    JoinStraights(run.Result);
                }
            }

            foreach (DuctLineRun run in plan.Runs.Where(r => r.Ok))
                plan.DoneCurves.UnionWith(run.Curves);
            foreach (DuctLineRun run in plan.Runs.Where(r => !r.Ok))
                plan.DoneCurves.ExceptWith(run.Curves);
            plan.Ok = plan.Runs.Any(r => r.Ok);
            if (!plan.Ok && plan.Error == null)
                plan.Error = "No run could be drawn.";
            return plan;
        }

        /// <summary>
        /// Solves a run. R1 of docs/DUCTLINE_ROUND_PLAN.md: when it does not solve with its whole end branch round, the branch is round from its
        /// second piece on, then from the third ... the last one, then rectangular, whichever fits first, with a report; the pieces before are in their
        /// own rectangular size, else in the size of the duct before the branch. When nothing fits the round branch stays (a failed run).
        /// A branch with bends fits when it leaves room for its flexible duct too: its round elbows take more than the rectangular ones, so the
        /// solver may draw them with R = D / 2. When no size leaves that room, it is laid out without asking for it (no flexible duct, reported).
        /// </summary>
        private static void FitRun(DuctLineRun run, List<RunNode> passed, double firstBlock, bool endsAtLeaf, DuctLineSettings settings, DuctLinePlan plan)
        {
            int from = run.FlexOnlySize == null && endsAtLeaf ? run.Fallbacks.FindIndex(f => f != null) : -1;
            if (from < 0)
            {
                FitSizes(run, passed, firstBlock, endsAtLeaf, settings, plan);
                return;
            }

            // What a try changes, to start the next one from the same run.
            List<Vec2> points = new List<Vec2>(run.Points);
            List<DuctSize> sizes = new List<DuctSize>(run.Sizes);
            List<DuctFlowData> flows = new List<DuctFlowData>(run.Flows);
            List<double> clear = passed.Select(n => n.Clear).ToList();
            List<Vec2> walls = passed.SelectMany(n => n.Taps).Select(t => t.TapWallPoint).ToList();
            int reports = plan.Reports.Count, reportPoints = plan.ReportPoints.Count;
            Action<List<DuctSize>> fit = wanted =>
            {
                run.Points.Clear();
                run.Points.AddRange(points);
                run.Sizes.Clear();
                run.Sizes.AddRange(wanted);
                run.Flows.Clear();
                run.Flows.AddRange(flows.Select((f, i) => wanted[i].Equals(sizes[i]) ? f : ShiftFlow(f, wanted[i], sizes[i])));
                run.ExtraPieces.Clear();
                run.DamperMm = 0;
                run.Error = null;
                for (int i = 0; i < passed.Count; i++)
                    passed[i].Clear = clear[i];
                int tap = 0;
                foreach (DuctLineRun branch in passed.SelectMany(n => n.Taps))
                {
                    branch.TapWallPoint = walls[tap++];
                    branch.Points[0] = branch.TapWallPoint;
                }

                plan.Reports.RemoveRange(reports, plan.Reports.Count - reports);
                plan.ReportPoints.RemoveRange(reportPoints, plan.ReportPoints.Count - reportPoints);
                FitSizes(run, passed, firstBlock, endsAtLeaf, settings, plan);
            };

            int last = run.Fallbacks.FindLastIndex(f => f != null); // a size typed by hand may leave a rectangular piece after it
            DuctSize before = from > 0 && !sizes[from - 1].IsRound ? sizes[from - 1] : null;
            string end = Format(points[sizes.Count]);
            string diameter = sizes[from].Label;
            foreach (double reserve in settings.FlexToTerminals && from < last ? new[] { settings.FlexMinMm, 0 } : new[] { 0.0 })
            {
                run.FlexReserveMm = reserve;
                fit(sizes);
                if (run.Ok)
                    return;

                // round = the first piece that stays round (none: last + 1); the pieces before it in their own rectangular size, else in the
                // size of the duct before the branch (no transition).
                foreach (int round in Enumerable.Range(from + 1, last + 1 - from))
                foreach (bool own in new[] { true, false })
                {
                    if (!own && before == null || round <= last && run.Fallbacks[round - 1] == null)
                        continue; // no such size, or the same as the try before it
                    List<DuctSize> wanted = sizes.Select((s, i) => i >= round || run.Fallbacks[i] == null ? s : own ? run.Fallbacks[i] : before).ToList();
                    fit(wanted);
                    if (!run.Ok)
                        continue;
                    if (round <= last)
                    {
                        plan.Reports.Add("The branch to the flexible duct at " + end + " does not fit with " + diameter + " from its start: it is "
                            + wanted[round - 1].Label + " up to " + Format(points[round]) + " and round from there.");
                    }
                    else
                    {
                        plan.Reports.Add((from == last ? "The last duct before the flexible duct at " + end + " is too short for the transition to "
                            : "The branch to the flexible duct at " + end + " is too short for ") + diameter + ": it stays " + wanted[last].Label + ".");
                    }

                    plan.ReportPoints.Add(points[sizes.Count]);
                    return;
                }
            }

            fit(sizes);
        }

        // The run in its sizes: the damper, the places of the reducers, then the solver.
        private static void FitSizes(DuctLineRun run, List<RunNode> passed, double firstBlock, bool endsAtLeaf, DuctLineSettings settings,
            DuctLinePlan plan)
        {
            if (settings.BranchDampers && run.StartsWithTap)
                run.DamperMm = DuctLineDamper.LengthOf(run.Sizes[0]);
            CarrySizes(run, passed, settings, plan);
            if (run.DamperMm > 0 && !DamperFits(run, firstBlock, endsAtLeaf, settings))
            {
                run.DamperMm = 0;
                ReportNoDamper(plan, run.TapWallPoint);
            }

            List<ReducerShift> shifts = new List<ReducerShift>();
            foreach (RunNode node in passed)
            {
                if (node.Segment > 0 && node.Segment < run.Sizes.Count && node.Clear > 0 && !run.Sizes[node.Segment].Equals(run.Sizes[node.Segment - 1]))
                    shifts.Add(new ReducerShift { Segment = node.Segment, Distance = node.Clear, Node = node.Node });
            }

            ApplyShifts(run, shifts, settings, plan);
            Solve(run, settings);
            if (!run.Ok && run.DamperMm > 0)
            {
                double damper = run.DamperMm;
                run.DamperMm = 0;
                run.Error = null;
                Solve(run, settings);
                if (run.Ok)
                    ReportNoDamper(plan, run.TapWallPoint);
                else
                    run.DamperMm = damper;
            }
        }

        /// <summary>
        /// Plan item 2 of docs/DUCTLINE_ROUND_PLAN.md: pieces of one size that follow each other on one centre line with no fitting between
        /// them (at a tap, an inline diffuser or a joint of two lines) become one duct block, as HVACDUCTALIGN joins coaxial ducts. The joined
        /// piece keeps the first piece's segment (its flow tag is the upstream one). Pieces of no length are dropped.
        /// </summary>
        internal static void JoinStraights(RouteResult result)
        {
            if (result == null)
                return;
            List<RouteStraight> list = result.Straights;
            list.RemoveAll(s => s.Length <= 1e-6);
            for (int i = list.Count - 1; i > 0; i--)
            {
                RouteStraight a = list[i - 1];
                RouteStraight b = list[i];
                if (!a.Size.Equals(b.Size) || a.Direction.Dot(b.Direction) <= 0 || Math.Abs(a.Direction.Cross(b.Direction)) > 1e-6)
                    continue;
                if ((a.Start + a.Direction * a.Length).DistanceTo(b.Start) > 0.01)
                    continue;
                a.Length += b.Length;
                a.CentreLength += b.CentreLength;
                list.RemoveAt(i);
            }
        }

        /// <summary>An angled flexible branch: the rest from the mouth to the end goes away from the main and is as long as a flexible duct.</summary>
        private static bool AngledFits(Vec2 rest, Vec2 across, DuctLineSettings settings)
        {
            return rest.Dot(across) > 0 && rest.Length >= settings.FlexMinMm && rest.Length <= settings.FlexMm + 1;
        }

        /// <summary>
        /// Whether the branch is long enough for its damper: the run solves with it (or does not solve without it either), it ends before the
        /// first tap / inline diffuser of the branch, and a straight branch to a diffuser still has its flexible duct.
        /// </summary>
        private static bool DamperFits(DuctLineRun run, double firstBlock, bool endsAtLeaf, DuctLineSettings settings)
        {
            if (run.Points.Count < 2 || run.Sizes.Count != run.Points.Count - 1)
                return true;
            double taken = DuctFittings.TapLead(run.Sizes[0], settings.Fittings, run.TapMainRound) + run.DamperMm;
            if (firstBlock - taken < -1e-6)
                return false;
            if (settings.FlexToTerminals && endsAtLeaf && run.Sizes.Count == 1)
            {
                double rest = run.Points[0].DistanceTo(run.Points[1]) - taken;
                if (rest < settings.FlexMinMm - 1e-6 && rest + run.DamperMm >= settings.FlexMinMm - 1e-6)
                    return false;
            }

            if (SolveLists(run, run.Points, run.Sizes, settings).Ok)
                return true;
            double damper = run.DamperMm;
            run.DamperMm = 0;
            bool without = SolveLists(run, run.Points, run.Sizes, settings).Ok;
            run.DamperMm = damper;
            return !without;
        }

        private static void PlaceDamper(DuctLineRun run, DuctLineSettings settings)
        {
            if (!(run.DamperMm > 0))
                return;
            run.Damper = new DuctLineDamper
            {
                Start = run.TapWallPoint + run.TapOutward * DuctFittings.TapLead(run.Sizes[0], settings.Fittings, run.TapMainRound),
                Direction = run.TapOutward, Size = run.Sizes[0]
            };
        }

        private static void ReportNoDamper(DuctLinePlan plan, Vec2 at)
        {
            plan.Reports.Add("The branch at " + Format(at) + " is too short for a volume damper: it is drawn without one.");
            plan.ReportPoints.Add(at);
        }

        private static void Solve(DuctLineRun run, DuctLineSettings settings)
        {
            if (run.Points.Count < 2 || run.Sizes.Count != run.Points.Count - 1)
            {
                run.Error = "the run has no segment.";
                return;
            }

            run.Result = SolveLists(run, run.Points, run.Sizes, settings);
            if (!run.Result.Ok)
                run.Error = run.Result.Error;
        }

        private static RouteResult SolveLists(DuctLineRun run, List<Vec2> points, List<DuctSize> sizes, DuctLineSettings settings)
        {
            RouteInput input = new RouteInput { Settings = settings.Fittings };
            input.Points.AddRange(points);
            input.Sizes.AddRange(sizes);
            if (run.StartsWithTap)
                input.StartLead = DuctFittings.TapLead(sizes[0], settings.Fittings, run.TapMainRound) + run.DamperMm;
            if (run.Previous != null)
            {
                input.PreviousSize = run.Previous.Size;
                input.PreviousDirection = run.Previous.Outward;
                input.PreviousLength = run.Previous.Length;
            }

            input.EndLead = run.FlexReserveMm;
            RouteResult result = RouteSolver.Solve(input);
            if (result.Ok)
                result.Straights[result.Straights.Count - 1].Length += run.FlexReserveMm;
            return result;
        }

        /// <summary>A node a run goes straight through: what stands there and the taps to move when the main's size changes.</summary>
        private sealed class RunNode
        {
            /// <summary>The piece after the node (index in Sizes).</summary>
            public int Segment;
            public Vec2 Node;
            /// <summary>How far after the node a reducer must start (0 = no tap / diffuser).</summary>
            public double Clear;
            /// <summary>How much straight duct the tap / diffuser needs before the node.</summary>
            public double Upstream;
            public readonly List<DuctLineRun> Taps = new List<DuctLineRun>();
        }

        /// <summary>
        /// N1 of docs/DUCTLINE_OFFSET_PLAN.md: when the piece between two nodes is too short for the reducer of the first (clear of the
        /// tap / diffuser at both ends), the piece keeps the larger incoming size and the reducer goes after the second node; several
        /// nodes close together chain. The taps of the second node move to the wall of the larger duct. Taken back, last first,
        /// when the run then fails but solved before.
        /// </summary>
        private static void CarrySizes(DuctLineRun run, List<RunNode> passed, DuctLineSettings settings, DuctLinePlan plan)
        {
            if (run.Points.Count < 2 || run.Sizes.Count != run.Points.Count - 1)
                return;
            List<DuctSize> wanted = new List<DuctSize>(run.Sizes);
            List<double> clear = passed.Select(n => n.Clear).ToList();
            List<int> carried = new List<int>(); // indices in passed of the node before the piece
            for (int i = 0; i + 1 < passed.Count; i++)
            {
                int k = passed[i].Segment;
                if (passed[i + 1].Segment != k + 1)
                    continue; // the run turns at the end of this piece
                DuctSize larger = k == 0 ? run.Previous.Size : run.Sizes[k - 1];
                if (FlowArea(larger) <= FlowArea(run.Sizes[k]) + 1e-6)
                    continue;
                double length = run.Points[k].DistanceTo(passed[i + 1].Node); // not its end: a main goes on past a tee at its end
                double need = passed[i].Clear + DuctFittings.ConcentricLength(larger, run.Sizes[k], settings.Fittings) + passed[i + 1].Upstream;
                if (length >= need - 1e-6)
                    continue;
                run.Sizes[k] = larger;
                passed[i + 1].Clear = Math.Max(passed[i + 1].Clear, passed[i].Clear - length);
                carried.Add(i);
            }

            if (carried.Count > 0 && !SolveLists(run, run.Points, run.Sizes, settings).Ok && SolveLists(run, run.Points, wanted, settings).Ok)
            {
                do
                {
                    int i = carried[carried.Count - 1];
                    carried.RemoveAt(carried.Count - 1);
                    run.Sizes[passed[i].Segment] = wanted[passed[i].Segment];
                    passed[i + 1].Clear = clear[i + 1];
                }
                while (carried.Count > 0 && !SolveLists(run, run.Points, run.Sizes, settings).Ok);
            }

            foreach (int i in carried)
            {
                int k = passed[i].Segment;
                run.ExtraPieces.Add(k);
                run.Flows[k] = ShiftFlow(run.Flows[k], run.Sizes[k], wanted[k]);
                foreach (DuctLineRun branch in passed[i + 1].Taps)
                {
                    branch.TapWallPoint = passed[i + 1].Node + branch.TapOutward * (run.Sizes[k].Width / 2);
                    branch.Points[0] = branch.TapWallPoint;
                }

                plan.Reports.Add("The duct from " + Format(run.Points[k]) + " to " + Format(run.Points[k + 1]) + " keeps "
                    + run.Sizes[k].Label + " instead of " + wanted[k].Label + ": "
                    + run.Points[k].DistanceTo(run.Points[k + 1]).ToString("0", CultureInfo.InvariantCulture)
                    + " mm between the branches is too short for the reducer, which goes after them.");
                plan.ReportPoints.Add(run.Points[k]);
            }
        }

        /// <summary>A reducer that should start Distance after the node (a tap or inline diffuser) at Points[Segment].</summary>
        private sealed class ReducerShift
        {
            public int Segment;
            public double Distance;
            public Vec2 Node;
        }

        /// <summary>
        /// L2 of docs/DUCTLINE_FIX_PLAN.md: a vertex Distance along the piece after the node, the part before it in the incoming
        /// size, so the RouteSolver's transition starts clear of the tap / diffuser. A shift that makes the run fail is dropped
        /// (today's reducer at the node) with a report naming the point.
        /// </summary>
        private static void ApplyShifts(DuctLineRun run, List<ReducerShift> shifts, DuctLineSettings settings, DuctLinePlan plan)
        {
            if (shifts.Count == 0 || run.Points.Count < 2 || run.Sizes.Count != run.Points.Count - 1)
                return;
            List<int> extra = new List<int>(run.ExtraPieces);
            foreach (ReducerShift shift in shifts.OrderByDescending(s => s.Segment))
            {
                int k = shift.Segment;
                if (k < 1 || k >= run.Sizes.Count)
                    continue;
                Vec2 a = run.Points[k];
                Vec2 b = run.Points[k + 1];
                double length = a.DistanceTo(b);
                bool done = false;
                if (shift.Distance < length - 1e-6)
                {
                    List<Vec2> points = new List<Vec2>(run.Points);
                    List<DuctSize> sizes = new List<DuctSize>(run.Sizes);
                    points.Insert(k + 1, a + (b - a) * (shift.Distance / length));
                    sizes.Insert(k, run.Sizes[k - 1]);
                    if (SolveLists(run, points, sizes, settings).Ok)
                    {
                        DuctFlowData outFlow = run.Flows[k];
                        run.Points.Clear();
                        run.Points.AddRange(points);
                        run.Sizes.Clear();
                        run.Sizes.AddRange(sizes);
                        run.Flows.Insert(k, ShiftFlow(outFlow, sizes[k], sizes[k + 1]));
                        for (int i = 0; i < extra.Count; i++)
                        {
                            if (extra[i] >= k)
                                extra[i]++;
                        }

                        extra.Add(k);
                        done = true;
                    }
                }

                if (!done && SolveLists(run, run.Points, run.Sizes, settings).Ok)
                {
                    plan.Reports.Add("The reducer after the tap / diffuser at " + Format(shift.Node)
                        + " stays at the node (the duct after it is too short to move it): the tap / diffuser overlaps the reducer.");
                    plan.ReportPoints.Add(shift.Node);
                }
            }

            run.ExtraPieces.Clear();
            run.ExtraPieces.UnionWith(extra);
        }

        /// <summary>The flow data of an inserted piece: the outgoing flow in the incoming (larger) size.</summary>
        private static DuctFlowData ShiftFlow(DuctFlowData outFlow, DuctSize inSize, DuctSize outSize)
        {
            if (outFlow == null)
                return null;
            double areaIn = FlowArea(inSize);
            double areaOut = FlowArea(outSize);
            double ratio = areaIn > 0 ? areaOut / areaIn : 1; // v_in / v_out
            double dhIn = HydraulicDiameter(inSize);
            double dhOut = HydraulicDiameter(outSize);
            return new DuctFlowData
            {
                CmH = outFlow.CmH,
                Velocity = outFlow.Velocity * ratio,
                // Darcy-Weisbach with the same friction factor: Pa/m ~ v^2 / Dh (approximate; HVACDUCTCHECK recomputes from CMH).
                PaPerM = dhIn > 0 ? outFlow.PaPerM * ratio * ratio * dhOut / dhIn : outFlow.PaPerM
            };
        }

        private static double FlowArea(DuctSize size)
        {
            return size.IsRound ? Math.PI * size.Width * size.Width / 4 : size.Width * size.Height;
        }

        private static double HydraulicDiameter(DuctSize size)
        {
            return size.IsRound ? size.Width : 2 * size.Width * size.Height / Math.Max(1e-9, size.Width + size.Height);
        }

        /// <summary>
        /// The labels of a run: piece (index in Sizes) -> text. With the airflow: "500x400 / 3600 CMH" for each piece that has one,
        /// except the ExtraPieces. Size only (N2 of docs/DUCTLINE_OFFSET_PLAN.md): "500x400" once per straight stretch of one size, on
        /// its longest piece, because the branches do not change it.
        /// </summary>
        public static List<KeyValuePair<int, string>> Labels(DuctLineRun run, bool withFlow)
        {
            List<KeyValuePair<int, string>> labels = new List<KeyValuePair<int, string>>();
            if (withFlow)
            {
                for (int k = 0; k < run.Sizes.Count && k < run.Flows.Count; k++)
                {
                    if (run.Flows[k] != null && !run.ExtraPieces.Contains(k))
                        labels.Add(new KeyValuePair<int, string>(k,
                            run.Sizes[k].Label + " / " + run.Flows[k].CmH.ToString("0", CultureInfo.InvariantCulture) + " CMH"));
                }

                return labels;
            }

            Func<int, Vec2> axis = k => run.Points[k + 1] - run.Points[k];
            int first = 0;
            while (first < run.Sizes.Count)
            {
                int longest = first;
                int next = first + 1;
                while (next < run.Sizes.Count && run.Sizes[next].Equals(run.Sizes[first])
                    && axis(next).Normalized().Dot(axis(next - 1).Normalized()) > 0.999)
                {
                    if (axis(next).Length > axis(longest).Length + 1e-6)
                        longest = next;
                    next++;
                }

                if (axis(longest).Length > 1e-6)
                    labels.Add(new KeyValuePair<int, string>(longest, run.Sizes[longest].Label));
                first = next;
            }

            return labels;
        }

        /// <summary>
        /// L2: each square tap against the straight main before it (DuctFittings.TapFits, as HVACDUCT): a tap whose lead-in
        /// reaches the fittings upstream (or the run's start) is reported; the geometry is not changed.
        /// </summary>
        private static void CheckTaps(DuctLineRun run, List<KeyValuePair<Vec2, DuctSize>> taps, DuctLineSettings settings, DuctLinePlan plan)
        {
            if (taps.Count == 0 || run.Result == null || !run.Result.Ok)
                return;
            List<RouteStraight> straights = run.Result.Straights;
            HashSet<Vec2> checkedNodes = new HashSet<Vec2>();
            foreach (KeyValuePair<Vec2, DuctSize> tap in taps)
            {
                int k = -1;
                for (int i = 1; i < run.Points.Count && k < 0; i++)
                {
                    // The piece the node ends, or lies in (a main goes on past a tee at its end).
                    Vec2 axis = run.Points[i] - run.Points[i - 1];
                    double at = (tap.Key - run.Points[i - 1]).Dot(axis.Normalized());
                    if (at > 1e-6 && at <= axis.Length + 1e-6 && Math.Abs((tap.Key - run.Points[i - 1]).Cross(axis.Normalized())) < 1e-6)
                        k = i;
                }

                if (k < 1 || k - 1 >= straights.Count)
                    continue;

                // Straight duct before the tap: the piece ending at the node, and the pieces before it as long as no
                // fitting separates them (a straight that starts exactly at its segment's start point).
                RouteStraight last = straights[k - 1];
                double along = (tap.Key - last.Start).Dot(last.Direction);
                for (int j = k - 1; j >= 1; j--)
                {
                    if (straights[j].Start.DistanceTo(run.Points[j]) > 1e-6)
                        break;
                    along += straights[j - 1].Length;
                }

                double upstream, downstream;
                if (!DuctFittings.TapFits(along + 1e9, along, tap.Value, settings.Fittings, out upstream, out downstream, run.Sizes[0].IsRound))
                {
                    plan.Reports.Add("The tap at " + Format(tap.Key) + " does not fit on the main before it ("
                        + upstream.ToString("0", CultureInfo.InvariantCulture) + " mm needed, "
                        + Math.Max(0, along).ToString("0", CultureInfo.InvariantCulture)
                        + " mm of straight duct): it overlaps the fitting or the start upstream.");
                    if (checkedNodes.Add(tap.Key))
                        plan.ReportPoints.Add(tap.Key);
                }
            }
        }

        /// <summary>
        /// L5 of docs/DUCTLINE_FIX_PLAN.md: the straight duct after the last fitting of a solved run (its last straight, which ends at the
        /// leaf) is cut FlexMm before the leaf, or replaced whole when shorter; the rest becomes run.Flex. Under FlexMinMm it stays rigid
        /// with a report. The last point of the run moves to the rigid end, so the label sits on the rigid duct.
        /// </summary>
        private static void AddFlex(DuctLineRun run, int terminal, Vec2 drawnEnd, double diameter, DuctLineSettings settings, DuctLinePlan plan)
        {
            int lastSegment = run.Sizes.Count - 1;
            Vec2 leaf = run.Points[run.Points.Count - 1];
            RouteStraight last = null;
            foreach (RouteStraight straight in run.Result.Straights)
            {
                if (straight.Segment == lastSegment)
                    last = straight;
            }

            double available = last == null ? 0 : last.Length;
            if (last != null && (last.Start + last.Direction * last.Length).DistanceTo(leaf) > 1)
                available = 0; // the straight does not reach the leaf (an end lead): no flexible duct
            if (!(diameter > 0) || available < settings.FlexMinMm - 1e-6)
            {
                plan.Reports.Add("The straight duct at the end " + Format(leaf) + " is "
                    + Math.Max(0, available).ToString("0", CultureInfo.InvariantCulture) + " mm, shorter than the "
                    + settings.FlexMinMm.ToString("0", CultureInfo.InvariantCulture)
                    + " mm of a flexible duct: it stays rigid, with no flexible duct.");
                plan.ReportPoints.Add(leaf);
                return;
            }

            double rigid = Math.Max(0, available - settings.FlexMm);
            if (rigid < 1)
                rigid = 0; // a sliver of rigid duct is not drawn: all of the straight is flexible
            Vec2 start = last.Start + last.Direction * rigid;
            last.Length = rigid;
            run.Points[run.Points.Count - 1] = start;
            // The duct may have moved onto the centre line of the part before it; the flexible duct still goes to the end as drawn (a flat end
            // exactly, user request 16/12).
            bool off = drawnEnd.DistanceTo(leaf) > (settings.FlexFlatEnd ? 1e-6 : 1);
            run.Flex = new DuctLineFlex
            {
                Start = start, End = off ? drawnEnd : leaf, StartDir = off ? last.Direction : (Vec2?)null, Diameter = diameter,
                FlatEnd = settings.FlexFlatEnd, Terminal = terminal
            };
        }

        /// <summary>The round size of the flexible duct of a leaf node when FlexToTerminals is on, else null.</summary>
        private static DuctSize Flexible(DuctLineNetwork network, Dictionary<int, int> leafTerminal, int node, DuctLineSettings settings)
        {
            int terminal;
            if (!settings.FlexToTerminals || !leafTerminal.TryGetValue(node, out terminal))
                return null;
            double diameter = network.FlexDiameterOf(terminal) ?? settings.FlexDiameter;
            return diameter > 0 ? DuctSize.Round(diameter) : null;
        }

        /// <summary>S1: a branch line at an angle that is all flexible duct: no rigid duct, the flexible one curves from the tap's mouth to the end.</summary>
        private static void AddAngledFlex(DuctLineRun run, Edge edge, DuctLineNetwork network, Dictionary<int, int> leafTerminal,
            DuctLineSettings settings)
        {
            int leaf = leafTerminal.ContainsKey(edge.A) ? edge.A : edge.B;
            DuctSize size = Flexible(network, leafTerminal, leaf, settings);
            Vec2 mouth = run.TapWallPoint
                + run.TapOutward * (DuctFittings.TapLead(size, settings.Fittings, run.TapMainRound) + run.DamperMm);
            run.Points.Add(mouth);
            run.Sizes.Add(size);
            PlaceDamper(run, settings);
            run.Flows.Add(edge.Flow);
            run.Curves.Add(edge.Curve);
            run.Result = new RouteResult { Ok = true };
            run.Flex = new DuctLineFlex
            {
                Start = mouth, StartDir = run.TapOutward, End = network.Terminals[leafTerminal[leaf]].Point,
                Diameter = size.Width, FlatEnd = settings.FlexFlatEnd, Terminal = leafTerminal[leaf]
            };
        }

        private static string Format(Vec2 point)
        {
            return "(" + point.X.ToString("0", CultureInfo.InvariantCulture) + ", "
                + point.Y.ToString("0", CultureInfo.InvariantCulture) + ")";
        }

        private static double Area(DuctSize size)
        {
            return size.Width * size.Height;
        }

        private static Edge NewEdge(int a, int b, Seg s)
        {
            return new Edge
            {
                A = a, B = b, Size = s.Curve.Size, Curve = s.Curve.Id, Group = s.Curve.Group, Elevation = s.Curve.Elevation,
                LinePoint = s.P, LineDir = (s.Q - s.P).Normalized()
            };
        }

        private static List<Edge> Adj(Dictionary<int, List<Edge>> adjacency, int node)
        {
            List<Edge> list;
            if (!adjacency.TryGetValue(node, out list))
            {
                list = new List<Edge>();
                adjacency[node] = list;
            }

            return list;
        }

        /// <summary>The template layer of a duct system code (mirrors mep_normalize.SYSTEMS), or null.</summary>
        public static string LayerForSystem(string system)
        {
            switch ((system ?? "").Trim().ToUpperInvariant())
            {
                case "SA": return "EIA_1 SUPPLY AIR";
                case "RA": return "EIA_1 RETURN AIR";
                case "OA": return "EIA_1 OUTSIDE AIR";
                case "EA": return "EIA_1 EXHAUST AIR";
                case "TA": return "EIA_1 TOILET AIR";
                case "KE": return "EIA_3 KITCHEN EXHAUST AIR";
                case "SE": return "EIA_2 EXHAUST SMOKE";
                case "PA": return "EIA_2 STAIR PRESSURISATION";
                case "MA": return "EIA_2 MAKUP AIR";
                default: return null;
            }
        }
    }

    /// <summary>Where HVACDUCTLINE takes the duct sizes from.</summary>
    public enum DuctLineSizeMode
    {
        /// <summary>The HVACNORM size tags; lines without one use the dialog size.</summary>
        Tags,
        /// <summary>The dialog size for every line (tags ignored).</summary>
        Fixed,
        /// <summary>Calculated from the airflow of the terminals (DuctSizingSettings, phase A2).</summary>
        Calculate
    }

    /// <summary>HVACDUCTLINE values remembered between runs (%APPDATA%\HvacAiCadAddin\HVACDUCTLINE.settings).</summary>
    public sealed class DuctLineOptions
    {
        /// <summary>Size of lines without an HVACNORM tag: 600x300, D250, Ø250.</summary>
        public string SizeText = "300x300";
        /// <summary>Layer of runs whose system is unknown; empty = the first duct layer offered.</summary>
        public string Layer = "";
        public double WeldTolerance = 100;
        public bool EraseLines;
        /// <summary>Where the sizes come from: the HVACNORM tags (default), one fixed size, or the airflow.</summary>
        public DuctLineSizeMode SizeMode = DuctLineSizeMode.Tags;
        /// <summary>A straight flexible duct at every leaf end (L5-L6 of docs/DUCTLINE_FIX_PLAN.md), off by default.</summary>
        public bool FlexToTerminals;
        /// <summary>Its length, 300-3000 mm.</summary>
        public double FlexMm = 1500;
        /// <summary>Its diameter in the tags / fixed modes, and for a terminal without airflow in the calculate mode (mm).</summary>
        public double FlexDiameter = 250;
        /// <summary>Tags / fixed modes: label the ducts with their size (the calculate mode has its own choice in its dialog).</summary>
        public bool SizeLabels;
        public double LabelHeight = 150;
        /// <summary>Continue an existing duct whose open end is near the start (N3 of docs/DUCTLINE_OFFSET_PLAN.md).</summary>
        public bool ContinueExisting = true;
        /// <summary>The far end of the flexible ducts is flat like their start (off: round).</summary>
        public bool FlexFlatEnd;
        /// <summary>A volume damper (VCD) at every branch (off by default).</summary>
        public bool BranchDampers;
        /// <summary>Calculate mode with flexible ducts: the whole branch before each flexible duct is round (off by default).</summary>
        public bool RoundLast;

        public const double MinFlexMm = 300;
        public const double MaxFlexMm = 3000;
        public const double MinFlexDiameter = 50;
        public const double MaxFlexDiameter = 1250;

        public bool TryGetSize(out DuctSize size)
        {
            return DuctSize.TryParseAny(SizeText, false, out size);
        }

        public bool IsValid(out string error)
        {
            DuctSize size;
            error = null;
            if (!TryGetSize(out size))
                error = "The default size must look like 600x300 or D250.";
            else if (!(WeldTolerance >= 1 && WeldTolerance <= 1000))
                error = "The weld tolerance must be between 1 and 1000 mm.";
            else if (!(FlexMm >= MinFlexMm && FlexMm <= MaxFlexMm))
                error = "The flexible duct length must be between 300 and 3000 mm.";
            else if (!(FlexDiameter >= MinFlexDiameter && FlexDiameter <= MaxFlexDiameter))
                error = "The flexible duct diameter must be between 50 and 1250 mm.";
            else if (!(LabelHeight >= 10 && LabelHeight <= 2000))
                error = "The label height must be between 10 and 2000 mm.";
            return error == null;
        }

        public string Serialize()
        {
            return "size=" + OneLine(SizeText) + "\nlayer=" + OneLine(Layer)
                + "\nweld=" + WeldTolerance.ToString("R", CultureInfo.InvariantCulture)
                + "\nerase=" + (EraseLines ? "1" : "0")
                + "\nmode=" + SizeMode.ToString().ToLowerInvariant()
                + "\nflex_to_terminals=" + (FlexToTerminals ? "1" : "0")
                + "\nflex_mm=" + FlexMm.ToString("R", CultureInfo.InvariantCulture)
                + "\nflex_diameter=" + FlexDiameter.ToString("R", CultureInfo.InvariantCulture)
                + "\nsize_labels=" + (SizeLabels ? "1" : "0")
                + "\nlabel_height=" + LabelHeight.ToString("R", CultureInfo.InvariantCulture)
                + "\ncontinue=" + (ContinueExisting ? "1" : "0")
                + "\nflex_flat_end=" + (FlexFlatEnd ? "1" : "0")
                + "\nbranch_dampers=" + (BranchDampers ? "1" : "0")
                + "\nround_last=" + (RoundLast ? "1" : "0") + "\n";
        }

        private static string OneLine(string value)
        {
            return (value ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim();
        }

        /// <summary>Never throws: unknown keys and bad values keep the defaults.</summary>
        public static DuctLineOptions Deserialize(string text)
        {
            DuctLineOptions options = new DuctLineOptions();
            foreach (string raw in (text ?? "").Split('\n'))
            {
                string line = raw.TrimEnd('\r');
                int equals = line.IndexOf('=');
                if (equals <= 0)
                    continue;
                string key = line.Substring(0, equals).Trim();
                string value = line.Substring(equals + 1).Trim();
                double number;
                switch (key)
                {
                    case "size":
                        DuctSize size;
                        if (DuctSize.TryParseAny(value, false, out size))
                            options.SizeText = value;
                        break;
                    case "layer":
                        options.Layer = value;
                        break;
                    case "weld":
                        if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out number)
                            && number >= 1 && number <= 1000)
                            options.WeldTolerance = number;
                        break;
                    case "erase":
                        options.EraseLines = value == "1";
                        break;
                    case "mode":
                        DuctLineSizeMode mode;
                        if (Enum.TryParse(value, true, out mode) && Enum.IsDefined(typeof(DuctLineSizeMode), mode))
                            options.SizeMode = mode;
                        break;
                    case "flex_to_terminals":
                        options.FlexToTerminals = value == "1" || string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
                        break;
                    case "flex_mm":
                        if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out number)
                            && number >= MinFlexMm && number <= MaxFlexMm)
                            options.FlexMm = number;
                        break;
                    case "flex_diameter":
                        if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out number)
                            && number >= MinFlexDiameter && number <= MaxFlexDiameter)
                            options.FlexDiameter = number;
                        break;
                    case "size_labels":
                        options.SizeLabels = value == "1";
                        break;
                    case "continue":
                        options.ContinueExisting = value != "0";
                        break;
                    case "flex_flat_end":
                        options.FlexFlatEnd = value == "1";
                        break;
                    case "branch_dampers":
                        options.BranchDampers = value == "1";
                        break;
                    case "round_last":
                        options.RoundLast = value == "1";
                        break;
                    case "label_height":
                        if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out number)
                            && number >= 10 && number <= 2000)
                            options.LabelHeight = number;
                        break;
                }
            }

            return options;
        }
    }
}
