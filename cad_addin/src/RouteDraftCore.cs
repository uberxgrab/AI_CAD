using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using HvacAiCadAddin.Ducts;

namespace HvacAiCadAddin.Routes
{
    // AutoCAD-free core of HVACROUTEDRAFT: drafts a rough orthogonal pipe/wire tree from one target point
    // (the riser, outdoor unit or supply end) to every indoor-unit point, ready for the HVACREFRIG,
    // HVACDRAIN and HVACPOWERWIRE cleaners. Plain doubles; Vec2 comes from DuctGeometryCore.cs.
    //
    // Two heuristics are tried and the better one is kept (fewest units lying on the route instead of at
    // its end, then the shortest total length):
    //   trunk  A straight trunk on one axis (horizontal or vertical) at a chosen offset; the target is
    //          joined to it by a perpendicular stub and every unit by a perpendicular branch.
    //   mst    A rectilinear Prim tree: starting at the target, the unit nearest to the tree is joined
    //          to the nearest tree point by an L bend that stops at the first contact with the tree.
    // Walls are ignored by those two; the user edits the draft.
    //
    // The line mode takes the trunk from the user (a picked or drawn line, RouteTrunk) and joins the units to it, nearest
    // first; joints that would meet in a four-way junction are set 300 mm or more apart, for refrigerant 2000 mm where
    // there is room for it (PortScene.AlongLine).
    //
    // A unit port with a direction (RouteDraftOptions.UnitOut) is left straight along it for PortLead in every
    // mode; the pipe then goes on or turns aside, never back, and passes beside the unit body when the target
    // lies behind it (PortScene).
    //
    // The corridor mode (the default when HVAC-ROOM polygons are given) routes over a cost grid instead:
    // corridor and lobby rooms are cheap, other rooms and the open area cost more, and every room wall
    // crossed costs extra. The tree grows from the target: the cheapest remaining unit port is joined to
    // the tree by a multi-source Dijkstra (orthogonal moves, a penalty per bend), the cell path is
    // simplified to axis-aligned polylines, and each unit port is reached by a short exact stub.
    // Power wire (AllowUnitCross): a unit facing an already joined one across the tree is joined straight to that unit's
    // joint and the trunk may run on through it, and every mode's finished tree goes through AlignFacingPairs, which
    // joins facing units nearly opposite each other (CrossToleranceMm) at one cross.
    // All coordinates are drawing units (mm).

    /// <summary>HVACROUTEDRAFT values remembered between runs.</summary>
    public sealed class RouteDraftSettings
    {
        public const string RefrigLayer = "HVAC-DRAFT-REFRIG";
        public const string DrainLayer = "HVAC-DRAFT-DRAIN";
        public const string PowerLayer = "HVAC-DRAFT-POWER";
        public const short RefrigColor = 4;
        public const short DrainColor = 5;
        public const short PowerColor = 30;

        /// <summary>Extended-data application name of every draft polyline.</summary>
        public const string XDataApp = "HVACAI_DRAFT";

        public const string ModeCorridor = "corridor";
        public const string ModeBest = "best";
        public const string ModeTrunk = "trunk";
        public const string ModeMst = "mst";
        public const string ModeLine = "line";
        public const string PortsInsertion = "insertion";
        public const string PortsBlock = "port";
        public const string AxisAuto = "auto";
        public const string AxisHorizontal = "horizontal";
        public const string AxisVertical = "vertical";

        public bool DrawRefrig = true;
        public bool DrawDrain = true;
        public bool DrawPower;

        /// <summary>
        /// "corridor" follows corridors using the HVAC-ROOM polygons (and falls back to "best" when there are
        /// none), "best" tries both tree modes and keeps the shorter, "trunk" or "mst" forces one, "line" joins
        /// the units to a trunk the user picks or draws.
        /// </summary>
        public string Mode = ModeCorridor;

        /// <summary>"auto", "horizontal" or "vertical": the trunk direction of the trunk mode.</summary>
        public string TrunkAxis = AxisAuto;

        /// <summary>The shortest stub the target gets when it must not lie on the route (mm).</summary>
        public double MinStub = 1500;

        /// <summary>True: ask for a separate drain target (for example another shaft).</summary>
        public bool SeparateDrainTarget;

        /// <summary>True: ask for a separate power supply point.</summary>
        public bool SeparatePowerTarget;

        /// <summary>"port": end the pipes at the unit's connection port; "insertion": at the block insertion point.</summary>
        public string PortMode = PortsBlock;

        /// <summary>The straight pipe out of a port that has a direction, before the first bend or junction (mm); 0 = ignore the directions.</summary>
        public double PortLead = 500;

        /// <summary>Connection ports in block coordinates per block-name pattern (the longest matching pattern wins).</summary>
        public List<PortRule> PortRules = RoutePorts.DefaultRules();

        /// <summary>Corridor mode: grid cell size (mm); coarsened automatically for large areas.</summary>
        public double CellSize = 200;

        /// <summary>Corridor mode: cost of a cell inside a room that is not a corridor (corridor = 1).</summary>
        public double RoomPenalty = 5;

        /// <summary>Corridor mode: cost of a cell outside every room.</summary>
        public double OutsidePenalty = 3;

        /// <summary>Corridor mode: extra cost of every room boundary crossed.</summary>
        public double BoundaryPenalty = 2;

        /// <summary>Corridor mode: extra cost of every bend (in cells), to favour long straight runs.</summary>
        public double BendPenalty = 2;

        /// <summary>
        /// Power wire: two units facing each other across a straight run of the tree, at most this far apart along it,
        /// share one cross joint at their mean position (mm; 0 = only units exactly opposite each other).
        /// </summary>
        public double CrossToleranceMm = 300;

        public static bool IsMode(string mode)
        {
            return mode == ModeCorridor || mode == ModeBest || mode == ModeTrunk || mode == ModeMst || mode == ModeLine;
        }

        public bool AnyDraft
        {
            get { return DrawRefrig || DrawDrain || DrawPower; }
        }

        public bool IsValid(out string error)
        {
            error = null;
            if (!AnyDraft)
                error = "Tick at least one draft to draw.";
            else if (!IsMode(Mode))
                error = "Unknown tree mode.";
            else if (PortMode != PortsBlock && PortMode != PortsInsertion)
                error = "Unknown port mode.";
            else if (!InRange(CellSize, 20, 5000))
                error = "The cell size must be between 20 and 5000 mm.";
            else if (!InRange(RoomPenalty, 1, 1000) || !InRange(OutsidePenalty, 1, 1000))
                error = "The room and outside costs must be between 1 and 1000.";
            else if (!InRange(BoundaryPenalty, 0, 1000) || !InRange(BendPenalty, 0, 1000))
                error = "The boundary and bend costs must be between 0 and 1000.";
            else if (TrunkAxis != AxisAuto && TrunkAxis != AxisHorizontal && TrunkAxis != AxisVertical)
                error = "Unknown trunk axis.";
            else if (double.IsNaN(MinStub) || double.IsInfinity(MinStub) || MinStub < 0 || MinStub > 100000)
                error = "The shortest stub must be between 0 and 100000 mm.";
            else if (!InRange(PortLead, 0, 5000))
                error = "The straight pipe out of a port must be between 0 and 5000 mm.";
            else if (!InRange(CrossToleranceMm, 0, 1000))
                error = "The power wire cross tolerance must be between 0 and 1000 mm.";
            if (error == null)
            {
                foreach (PortRule rule in PortRules)
                {
                    if (!rule.IsValid(out error))
                        break;
                }
            }

            return error == null;
        }

        private static bool InRange(double value, double lo, double hi)
        {
            return !double.IsNaN(value) && !double.IsInfinity(value) && value >= lo && value <= hi;
        }

        public string Serialize()
        {
            StringBuilder text = new StringBuilder();
            Add(text, "refrig", DrawRefrig ? "1" : "0");
            Add(text, "drain", DrawDrain ? "1" : "0");
            Add(text, "power", DrawPower ? "1" : "0");
            Add(text, "mode", Mode);
            Add(text, "axis", TrunkAxis);
            Add(text, "minstub", MinStub.ToString("R", CultureInfo.InvariantCulture));
            Add(text, "portlead", PortLead.ToString("R", CultureInfo.InvariantCulture));
            Add(text, "draintarget", SeparateDrainTarget ? "1" : "0");
            Add(text, "powertarget", SeparatePowerTarget ? "1" : "0");
            Add(text, "portmode", PortMode);
            Add(text, "cell", CellSize.ToString("R", CultureInfo.InvariantCulture));
            Add(text, "roompenalty", RoomPenalty.ToString("R", CultureInfo.InvariantCulture));
            Add(text, "outsidepenalty", OutsidePenalty.ToString("R", CultureInfo.InvariantCulture));
            Add(text, "boundarypenalty", BoundaryPenalty.ToString("R", CultureInfo.InvariantCulture));
            Add(text, "bendpenalty", BendPenalty.ToString("R", CultureInfo.InvariantCulture));
            Add(text, "cross_tolerance_mm", CrossToleranceMm.ToString("R", CultureInfo.InvariantCulture));
            Add(text, "portrules", PortRules.Count.ToString(CultureInfo.InvariantCulture));
            foreach (PortRule rule in PortRules)
                Add(text, "port", rule.Format());
            return text.ToString();
        }

        /// <summary>Never throws: unknown keys and bad values keep the defaults.</summary>
        public static RouteDraftSettings Deserialize(string text)
        {
            RouteDraftSettings settings = new RouteDraftSettings();
            if (string.IsNullOrEmpty(text))
                return settings;

            List<PortRule> rules = new List<PortRule>();
            bool rulesSaved = false;

            foreach (string rawLine in text.Split('\n'))
            {
                string line = rawLine.TrimEnd('\r');
                int equals = line.IndexOf('=');
                if (equals <= 0)
                    continue;
                string key = line.Substring(0, equals).Trim();
                string value = line.Substring(equals + 1).Trim();
                double number;
                switch (key)
                {
                    case "refrig":
                        settings.DrawRefrig = value == "1";
                        break;
                    case "drain":
                        settings.DrawDrain = value == "1";
                        break;
                    case "power":
                        settings.DrawPower = value == "1";
                        break;
                    case "mode":
                        if (IsMode(value))
                            settings.Mode = value;
                        break;
                    case "axis":
                        if (value == AxisAuto || value == AxisHorizontal || value == AxisVertical)
                            settings.TrunkAxis = value;
                        break;
                    case "minstub":
                        if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out number)
                            && !double.IsNaN(number) && !double.IsInfinity(number) && number >= 0 && number <= 100000)
                            settings.MinStub = number;
                        break;
                    case "portlead":
                        if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out number)
                            && InRange(number, 0, 5000))
                            settings.PortLead = number;
                        break;
                    case "portmode":
                        if (value == PortsBlock || value == PortsInsertion)
                            settings.PortMode = value;
                        break;
                    case "cell":
                        if (ParseIn(value, 20, 5000, out number))
                            settings.CellSize = number;
                        break;
                    case "roompenalty":
                        if (ParseIn(value, 1, 1000, out number))
                            settings.RoomPenalty = number;
                        break;
                    case "outsidepenalty":
                        if (ParseIn(value, 1, 1000, out number))
                            settings.OutsidePenalty = number;
                        break;
                    case "boundarypenalty":
                        if (ParseIn(value, 0, 1000, out number))
                            settings.BoundaryPenalty = number;
                        break;
                    case "bendpenalty":
                        if (ParseIn(value, 0, 1000, out number))
                            settings.BendPenalty = number;
                        break;
                    case "cross_tolerance_mm":
                        if (ParseIn(value, 0, 1000, out number))
                            settings.CrossToleranceMm = number;
                        break;
                    case "portrules":
                        rulesSaved = true; // an explicit (possibly empty) list replaces the defaults
                        break;
                    case "port":
                        PortRule rule = PortRule.Parse(value);
                        if (rule != null)
                            rules.Add(rule);
                        break;
                    case "draintarget":
                        settings.SeparateDrainTarget = value == "1";
                        break;
                    case "powertarget":
                        settings.SeparatePowerTarget = value == "1";
                        break;
                }
            }

            if (rulesSaved)
                settings.PortRules = rules;
            return settings;
        }

        private static bool ParseIn(string value, double lo, double hi, out double number)
        {
            return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out number)
                && InRange(number, lo, hi);
        }

        private static void Add(StringBuilder text, string key, string value)
        {
            text.Append(key).Append('=').Append(value).Append('\n');
        }
    }

    public sealed class RouteDraftOptions
    {
        public string Mode = RouteDraftSettings.ModeBest;
        public string TrunkAxis = RouteDraftSettings.AxisAuto;
        public double MinStub = 1500;

        /// <summary>The trunk of the line mode, made orthogonal by <see cref="RouteTrunk.Prepare"/>; it starts at the target.</summary>
        public IList<Vec2> Trunk;

        /// <summary>Rooms for the corridor mode (null or empty: that mode falls back to "best").</summary>
        public IList<RouteRoom> Rooms;

        /// <summary>
        /// Direction (unit vector, zero = none) in which each input unit's pipe leaves its port, parallel to
        /// the unit list. Null: no directions.
        /// </summary>
        public IList<Vec2> UnitOut;

        /// <summary>
        /// The body of each input unit (world box, null = unknown), parallel to the unit list: routes pass beside
        /// it. Only used when some unit has a direction, and in the line mode.
        /// </summary>
        public IList<RouteBox> UnitBodies;

        public double CellSize = 200;
        public double RoomPenalty = 5;
        public double OutsidePenalty = 3;
        public double BoundaryPenalty = 2;
        public double BendPenalty = 2;

        /// <summary>Cap on the grid cell count; the cell size grows until the grid fits.</summary>
        public int MaxCells = 120000;

        /// <summary>The grid extends this far beyond the units and the target (mm).</summary>
        public double Margin = 3000;

        /// <summary>Corridor mode: extra cost of a cell next to an existing pipe (pipes closer than the cleaner's tolerance merge).</summary>
        public double NearPenalty = 3;

        /// <summary>Corridor mode: extra cost of starting a branch closer to a junction than <see cref="JunctionSpacing"/>.</summary>
        public double SpacingPenalty = 60;

        /// <summary>
        /// Length of the straight lead from a unit port along its direction (mm); the corridor mode rounds it up to
        /// the grid. Shorter only where another unit stands too close in front (warned about).
        /// </summary>
        public double PortLead = 500;

        /// <summary>
        /// The least distance between a lead and a pipe that turns back beside it (mm): above the 200 mm align and
        /// jog tolerances of HVACREFRIG, which would merge the two.
        /// </summary>
        public double LeadClearance = 300;

        /// <summary>The distance kept beside a unit body by a pipe that goes round it (mm).</summary>
        public double BodyClearance = 200;

        /// <summary>Corridor mode: extra cost of a cell inside a unit body or beside another port's lead.</summary>
        public double BodyPenalty = 40;

        /// <summary>
        /// The least distance between two junctions of the corridor tree (mm): the HVACREFRIG cleaner needs the
        /// refnet spacing R1 (1000) plus a refnet body (750 x 1.24 = 930) between two T nodes. Branches are not
        /// started closer to a junction than this when another place exists; a closer pair is only warned about.
        /// </summary>
        public double JunctionSpacing = 2000;

        /// <summary>
        /// Line mode, refrigerant: joints are kept <see cref="JunctionSpacing"/> apart and <see cref="RefnetRun"/> after a corner of
        /// the trunk where that costs less than a detour of 4 m, so that HVACREFRIG has room for a refnet at each. The other
        /// kinds only keep <see cref="LeadClearance"/>.
        /// </summary>
        public bool RefnetJoints = true;

        /// <summary>The straight pipe HVACREFRIG needs before a joint (mm): a refnet body (930) and its set-back (500), rounded up.</summary>
        public double RefnetRun = 1500;

        /// <summary>
        /// True for the power wire (user decision 06/12): a junction of four where two opposite pipes end straight at
        /// a unit each (two units facing each other across the trunk) is not counted as a crossing, so the trunk
        /// can run between them; HVACPOWERWIRE hooks both. The pipe cleaners accept T junctions only.
        /// </summary>
        public bool AllowUnitCross;

        /// <summary>
        /// With <see cref="AllowUnitCross"/>: two units on opposite sides of a straight run of the finished tree whose
        /// coordinates along it differ by at most this (mm) are joined at one cross (user decision 13-14/12), see
        /// RouteDraftCore.AlignFacingPairs. 0 = only units exactly opposite each other; negative = never.
        /// </summary>
        public double CrossToleranceMm = 300;

        public static RouteDraftOptions From(RouteDraftSettings settings)
        {
            return new RouteDraftOptions
            {
                Mode = settings.Mode,
                TrunkAxis = settings.TrunkAxis,
                MinStub = settings.MinStub,
                PortLead = settings.PortLead,
                CellSize = settings.CellSize,
                RoomPenalty = settings.RoomPenalty,
                OutsidePenalty = settings.OutsidePenalty,
                BoundaryPenalty = settings.BoundaryPenalty,
                BendPenalty = settings.BendPenalty,
                CrossToleranceMm = settings.CrossToleranceMm
            };
        }
    }

    public sealed class RouteDraftResult
    {
        /// <summary>The tree as polylines: each runs between two nodes (target, unit or junction).</summary>
        public readonly List<List<Vec2>> Polylines = new List<List<Vec2>>();

        public Vec2 Root;

        /// <summary>Sum of all polyline lengths (mm).</summary>
        public double TotalLength;

        /// <summary>Pipe length from the target to each input unit, in input order (mm).</summary>
        public double[] UnitPathLengths = new double[0];

        /// <summary>
        /// Where the pipe of each input unit ends, in input order: the input point, except for the units of a facing pair
        /// joined at a cross (power wire), whose wire ends on the perpendicular from the joint, inside the block.
        /// </summary>
        public Vec2[] UnitEnds = new Vec2[0];

        /// <summary>Pairs of facing units joined at a cross by <see cref="RouteDraftOptions.CrossToleranceMm"/> (power wire).</summary>
        public int FacingCrosses;

        /// <summary>The heuristic that won, for example "trunk horizontal" or "mst".</summary>
        public string ModeUsed = "";

        /// <summary>False when the target lies on the route instead of at its end.</summary>
        public bool RootIsLeaf = true;

        /// <summary>Units that lie on the route (degree 2 or more) instead of at a pipe end.</summary>
        public int NonLeafUnits;

        /// <summary>Junctions where four pipes meet (the cleaners accept T junctions only).</summary>
        public int CrossJunctions;

        /// <summary>
        /// Cost of the tree in the corridor cost model (corridor 1 per cell, rooms and outside dearer, boundary
        /// crossings, bends); 0 when no rooms were given. Comparable between the modes.
        /// </summary>
        public double RouteCost;

        /// <summary>True when the units were joined to the trunk line of the line mode.</summary>
        public bool AlongTrunk;

        /// <summary>Corridor mode: the grid cell size used (mm; larger than asked for when the area is large).</summary>
        public double CellSizeUsed;

        /// <summary>Ports whose pipe does not leave in the chosen direction.</summary>
        public readonly List<Vec2> WrongPorts = new List<Vec2>();

        /// <summary>Ports left in the chosen direction, but with less straight pipe than asked for.</summary>
        public readonly List<Vec2> ShortPorts = new List<Vec2>();

        /// <summary>Unit bodies that a pipe runs through.</summary>
        public int BodiesCrossed;

        public readonly List<string> Warnings = new List<string>();
    }

    /// <summary>An axis-aligned box (mm).</summary>
    public sealed class RouteBox
    {
        public double MinX, MinY, MaxX, MaxY;

        public RouteBox(double minX, double minY, double maxX, double maxY)
        {
            MinX = minX;
            MinY = minY;
            MaxX = maxX;
            MaxY = maxY;
        }

        /// <summary>True when the point lies inside, not on the edge.</summary>
        public bool Inside(Vec2 p)
        {
            return p.X > MinX + 1e-6 && p.X < MaxX - 1e-6 && p.Y > MinY + 1e-6 && p.Y < MaxY - 1e-6;
        }

        /// <summary>True when an axis-aligned segment runs through the inside (touching the edge does not count).</summary>
        public bool Crosses(Vec2 a, Vec2 b)
        {
            return Math.Max(a.X, b.X) > MinX + 1e-6 && Math.Min(a.X, b.X) < MaxX - 1e-6
                && Math.Max(a.Y, b.Y) > MinY + 1e-6 && Math.Min(a.Y, b.Y) < MaxY - 1e-6;
        }
    }

    /// <summary>
    /// The trunk of the line mode: the vertices of a picked or drawn line made exactly horizontal and vertical. The
    /// first vertex (the target) stays where it is.
    /// </summary>
    public static class RouteTrunk
    {
        /// <summary>A segment may be this far off horizontal or vertical (degrees); it is straightened.</summary>
        public const double MaxOffAxis = 10;

        private const double Shortest = 1;

        /// <summary>The orthogonal trunk, or null and the reason. <paramref name="moved"/>: the farthest a vertex was moved (mm).</summary>
        public static List<Vec2> Prepare(IList<Vec2> vertices, out double moved, out string error)
        {
            moved = 0;
            error = null;
            List<Vec2> points = new List<Vec2>();
            foreach (Vec2 v in vertices)
            {
                if (points.Count == 0 || points[points.Count - 1].DistanceTo(v) >= Shortest)
                    points.Add(v);
            }

            if (points.Count < 2)
            {
                error = "The trunk has no length.";
                return null;
            }

            // Runs of segments in the same direction: runs[k] goes from points[starts[k]] to points[starts[k + 1]].
            List<int> starts = new List<int>();
            List<Vec2> ways = new List<Vec2>();
            double limit = Math.Tan(MaxOffAxis * Math.PI / 180) + 1e-9;
            for (int i = 0; i + 1 < points.Count; i++)
            {
                Vec2 step = points[i + 1] - points[i];
                double longSide = Math.Max(Math.Abs(step.X), Math.Abs(step.Y)), shortSide = Math.Min(Math.Abs(step.X), Math.Abs(step.Y));
                if (shortSide > longSide * limit)
                {
                    error = string.Format(CultureInfo.InvariantCulture,
                        "Segment {0} of the trunk slants; only horizontal and vertical segments can be used (up to {1:0} degrees off is straightened).",
                        i + 1, MaxOffAxis);
                    return null;
                }

                Vec2 way = RoutePorts.SnapAxis(step);
                if (ways.Count > 0 && way.Dot(ways[ways.Count - 1]) > 0.5)
                    continue;
                if (ways.Count > 0 && way.Dot(ways[ways.Count - 1]) < -0.5)
                {
                    error = "The trunk folds back on itself at segment " + (i + 1).ToString(CultureInfo.InvariantCulture) + ".";
                    return null;
                }

                starts.Add(i);
                ways.Add(way);
            }

            starts.Add(points.Count - 1);

            // The line each run lies on: the first one through the target, the others through the middle of their ends.
            double[] lines = new double[ways.Count];
            for (int k = 0; k < ways.Count; k++)
            {
                Vec2 a = points[starts[k]], b = k == 0 ? a : points[starts[k + 1]];
                double pa = ways[k].X != 0 ? a.Y : a.X, pb = ways[k].X != 0 ? b.Y : b.X;
                lines[k] = pa == pb ? pa : (pa + pb) / 2;
            }

            List<Vec2> trunk = new List<Vec2> { points[0] };
            for (int k = 0; k < ways.Count; k++)
            {
                Vec2 end = points[starts[k + 1]];
                double along = k + 1 < ways.Count ? lines[k + 1] : ways[k].X != 0 ? end.X : end.Y;
                Vec2 at = ways[k].X != 0 ? new Vec2(along, lines[k]) : new Vec2(lines[k], along);
                if ((at - trunk[trunk.Count - 1]).Dot(ways[k]) < Shortest)
                {
                    error = "A part of the trunk is too short to straighten; draw it again with the Draw option.";
                    return null;
                }

                trunk.Add(at);
                moved = Math.Max(moved, at.DistanceTo(end));
            }

            for (int i = 0; i + 1 < trunk.Count; i++)
            {
                for (int j = i + 2; j + 1 < trunk.Count; j++)
                {
                    if (Meet(trunk[i], trunk[i + 1], trunk[j], trunk[j + 1]))
                    {
                        error = "The trunk crosses or touches itself; it must be an open line.";
                        return null;
                    }
                }
            }

            return trunk;
        }

        // Two axis-aligned segments share a point when their boxes do.
        private static bool Meet(Vec2 a, Vec2 b, Vec2 c, Vec2 d)
        {
            return Math.Max(a.X, b.X) >= Math.Min(c.X, d.X) - 1e-6 && Math.Min(a.X, b.X) <= Math.Max(c.X, d.X) + 1e-6
                && Math.Max(a.Y, b.Y) >= Math.Min(c.Y, d.Y) - 1e-6 && Math.Min(a.Y, b.Y) <= Math.Max(c.Y, d.Y) + 1e-6;
        }

        /// <summary>The vertices in the order that starts at the end nearest to where the line was picked.</summary>
        public static List<Vec2> FromEndNear(IList<Vec2> vertices, Vec2 picked)
        {
            List<Vec2> points = new List<Vec2>(vertices);
            if (points.Count > 1 && points[points.Count - 1].DistanceTo(picked) < points[0].DistanceTo(picked))
                points.Reverse();
            return points;
        }

        /// <summary>The point moved onto the horizontal or the vertical through the last one, whichever it is nearer to.</summary>
        public static Vec2 Straight(Vec2 last, Vec2 next)
        {
            return Math.Abs(next.X - last.X) >= Math.Abs(next.Y - last.Y) ? new Vec2(next.X, last.Y) : new Vec2(last.X, next.Y);
        }
    }

    public static class RouteDraftCore
    {
        private const double SamePoint = 1e-6;

        /// <summary>Largest unit count for which the slower search variants are tried.</summary>
        private const int RichSearchLimit = 60;
        private const int RichSceneLimit = 40;
        private const int MstLimit = 150;

        // ------------------------------------------------------------------ public API

        public static RouteDraftResult Build(Vec2 target, IList<Vec2> units, RouteDraftOptions options)
        {
            if (units == null)
                throw new ArgumentNullException("units");
            if (options == null)
                options = new RouteDraftOptions();

            IList<Vec2> line = options.Mode == RouteDraftSettings.ModeLine && options.Trunk != null && options.Trunk.Count > 1 ? options.Trunk : null;
            if (line != null)
                target = line[0];

            RouteDraftResult result = new RouteDraftResult { Root = target };
            result.UnitPathLengths = new double[units.Count];

            // Unique unit points; a unit on the target needs no pipe.
            List<Vec2> unique = new List<Vec2>();
            List<Vec2> uniqueOut = new List<Vec2>();
            List<RouteBox> uniqueBody = new List<RouteBox>();
            int[] map = new int[units.Count];
            int atTarget = 0;
            for (int i = 0; i < units.Count; i++)
            {
                Vec2 u = line == null ? units[i] : OntoLine(units[i], line);
                if (Same(u, target))
                {
                    map[i] = -1;
                    atTarget++;
                    continue;
                }

                int found = -1;
                for (int k = 0; k < unique.Count; k++)
                {
                    if (Same(unique[k], u))
                    {
                        found = k;
                        break;
                    }
                }

                if (found < 0)
                {
                    found = unique.Count;
                    unique.Add(u);
                    uniqueOut.Add(options.UnitOut != null && i < options.UnitOut.Count ? options.UnitOut[i] : new Vec2(0, 0));
                    uniqueBody.Add(options.UnitBodies != null && i < options.UnitBodies.Count ? options.UnitBodies[i] : null);
                }

                map[i] = found;
            }

            if (atTarget > 0)
                result.Warnings.Add(atTarget + " unit(s) lie on the target point and get no pipe.");
            if (unique.Count == 0)
            {
                result.ModeUsed = "none";
                return result;
            }

            double stub = Math.Max(0, options.MinStub);
            PortScene scene = PortScene.Create(unique, uniqueOut, uniqueBody, options, line != null); // null: no port has a direction
            List<Candidate> candidates = new List<Candidate>();
            bool haveRooms = options.Rooms != null && options.Rooms.Count > 0;
            if (options.Mode == RouteDraftSettings.ModeCorridor && haveRooms)
            {
                Candidate corridor = CorridorRouter.Run(target, unique, scene, options);
                if (corridor != null)
                    candidates.Add(corridor);
            }

            if (line != null)
            {
                Consider(candidates, "along the trunk line", scene.AlongLine(line, unique, options), target, unique);
                result.AlongTrunk = candidates.Count > 0;
                if (!result.AlongTrunk)
                    result.Warnings.Add("The units could not be joined to the trunk line; the route was chosen without it.");
            }

            bool wantTrunk = options.Mode != RouteDraftSettings.ModeMst;
            bool wantMst = options.Mode != RouteDraftSettings.ModeTrunk && unique.Count <= MstLimit;
            if (candidates.Count > 0)
            {
                wantTrunk = false;
                wantMst = false;
            }

            if (wantTrunk)
            {
                if (options.TrunkAxis != RouteDraftSettings.AxisVertical)
                    AddTrunkCandidates(candidates, target, unique, scene, true, stub);
                if (options.TrunkAxis != RouteDraftSettings.AxisHorizontal)
                    AddTrunkCandidates(candidates, target, unique, scene, false, stub);
            }

            if (wantMst || candidates.Count == 0)
                AddMstCandidates(candidates, target, unique, scene, stub);

            Candidate best = null;
            foreach (Candidate candidate in candidates)
            {
                if (options.AllowUnitCross)
                    candidate.CrossJunctions -= candidate.Graph.CountUnitCrosses(unique);
                if (scene != null)
                    scene.Judge(candidate);
                if (candidate.IsBetterThan(best))
                    best = candidate;
            }

            if (best == null)
                throw new InvalidOperationException("No route could be built.");

            // The power wire: facing units nearly opposite each other across a run share one cross (any mode).
            List<Vec2> ends = new List<Vec2>(unique);
            if (options.AllowUnitCross)
                result.FacingCrosses = AlignFacingPairs(best, target, ends, uniqueOut, uniqueBody, options);

            result.ModeUsed = best.Name;
            result.CellSizeUsed = best.CellSize;
            result.Warnings.AddRange(best.Notes);
            result.TotalLength = best.Graph.TotalLength;
            result.RootIsLeaf = best.RootDegree == 1;
            result.NonLeafUnits = best.NonLeafUnits;
            result.CrossJunctions = best.CrossJunctions;
            result.Polylines.AddRange(best.Graph.ToPolylines(target, ends));

            double[] distance = best.Graph.DistancesFrom(target);
            result.UnitEnds = new Vec2[units.Count];
            for (int i = 0; i < units.Count; i++)
            {
                result.UnitPathLengths[i] = map[i] < 0 ? 0 : best.Graph.DistanceTo(distance, ends[map[i]]);
                result.UnitEnds[i] = map[i] < 0 || Same(ends[map[i]], unique[map[i]]) ? units[i] : ends[map[i]];
            }

            if (!result.RootIsLeaf)
                result.Warnings.Add("The target lies on the route instead of at its end; pick a pipe end as the root of the cleaner.");
            if (result.CrossJunctions > 0)
                result.Warnings.Add(result.CrossJunctions + " crossing(s) of four pipes; the cleaners accept T junctions only, so move a unit or the trunk.");
            if (result.NonLeafUnits > 0)
                result.Warnings.Add(result.NonLeafUnits + " unit(s) lie on the route instead of at a pipe end; move them or the trunk.");
            if (scene != null)
            {
                result.WrongPorts.AddRange(best.WrongPorts);
                result.ShortPorts.AddRange(best.ShortPorts);
                result.BodiesCrossed = best.BodiesCrossed;
                if (best.WrongPorts.Count > 0)
                    result.Warnings.Add(best.WrongPorts.Count + " pipe(s) do not leave the unit in the chosen direction; move the unit or the target.");
                if (best.ShortPorts.Count > 0)
                    result.Warnings.Add(string.Format(CultureInfo.InvariantCulture,
                        "{0} pipe(s) leave the unit in the chosen direction with less than {1:0} mm of straight pipe (no room in front of the port).",
                        best.ShortPorts.Count, options.PortLead));
                if (best.BodiesCrossed > 0)
                    result.Warnings.Add(best.BodiesCrossed + " unit(s) have a pipe running through the body; edit the draft there.");
            }

            if (haveRooms)
            {
                RouteCostModel model = new RouteCostModel(options.Rooms, options.CellSize, options.RoomPenalty,
                    options.OutsidePenalty, options.BoundaryPenalty, options.BendPenalty);
                result.RouteCost = model.CostOf(result.Polylines);
            }

            return result;
        }

        // A port a rounding error away from the trunk line lies on it.
        private static Vec2 OntoLine(Vec2 u, IList<Vec2> line)
        {
            const double near = 0.01;
            for (int i = 0; i + 1 < line.Count; i++)
            {
                Vec2 a = line[i], b = line[i + 1];
                if (u.X < Math.Min(a.X, b.X) - near || u.X > Math.Max(a.X, b.X) + near
                    || u.Y < Math.Min(a.Y, b.Y) - near || u.Y > Math.Max(a.Y, b.Y) + near)
                    continue;
                return new Vec2(
                    Math.Min(Math.Max(u.X, Math.Min(a.X, b.X)), Math.Max(a.X, b.X)),
                    Math.Min(Math.Max(u.Y, Math.Min(a.Y, b.Y)), Math.Max(a.Y, b.Y)));
            }

            return u;
        }

        /// <summary>Area-weighted centre of a polygon (the bounding-box centre when it is degenerate).</summary>
        public static Vec2 PolygonCentre(IList<Vec2> polygon)
        {
            if (polygon == null || polygon.Count == 0)
                throw new ArgumentException("The polygon has no vertices.");

            double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
            foreach (Vec2 p in polygon)
            {
                minX = Math.Min(minX, p.X);
                maxX = Math.Max(maxX, p.X);
                minY = Math.Min(minY, p.Y);
                maxY = Math.Max(maxY, p.Y);
            }

            Vec2 box = new Vec2((minX + maxX) / 2, (minY + maxY) / 2);

            // Work relative to the box centre: the coordinates may be around 4e6.
            double twiceArea = 0, cx = 0, cy = 0;
            for (int i = 0; i < polygon.Count; i++)
            {
                Vec2 a = polygon[i] - box;
                Vec2 b = polygon[(i + 1) % polygon.Count] - box;
                double cross = a.X * b.Y - b.X * a.Y;
                twiceArea += cross;
                cx += (a.X + b.X) * cross;
                cy += (a.Y + b.Y) * cross;
            }

            if (Math.Abs(twiceArea) < 1e-9)
                return box;
            return new Vec2(box.X + cx / (3 * twiceArea), box.Y + cy / (3 * twiceArea));
        }

        /// <summary>Index of the centre nearest to the point, or -1 for an empty list.</summary>
        public static int NearestIndex(Vec2 point, IList<Vec2> centres)
        {
            int best = -1;
            double bestDistance = double.MaxValue;
            for (int i = 0; i < centres.Count; i++)
            {
                double d = point.DistanceTo(centres[i]);
                if (d < bestDistance)
                {
                    bestDistance = d;
                    best = i;
                }
            }

            return best;
        }

        public static Vec2 Centroid(IList<Vec2> points)
        {
            double x = 0, y = 0;
            if (points.Count == 0)
                return new Vec2(0, 0);
            Vec2 origin = points[0];
            foreach (Vec2 p in points)
            {
                x += p.X - origin.X;
                y += p.Y - origin.Y;
            }

            return new Vec2(origin.X + x / points.Count, origin.Y + y / points.Count);
        }

        // ------------------------------------------------------------------ candidates

        private sealed class Candidate
        {
            public string Name;
            public Graph Graph;
            public int RootDegree;
            public int NonLeafUnits;
            public int CrossJunctions;
            public double CellSize;
            public readonly List<string> Notes = new List<string>();

            // Filled by PortScene.Judge when some port has a direction.
            public readonly List<Vec2> WrongPorts = new List<Vec2>();
            public readonly List<Vec2> ShortPorts = new List<Vec2>();
            public int BodiesCrossed;
            public int LeadsCrossed;

            private int RootPenalty
            {
                get { return RootDegree == 1 ? 0 : 1; }
            }

            public bool IsBetterThan(Candidate other)
            {
                if (other == null)
                    return true;
                if (WrongPorts.Count != other.WrongPorts.Count)
                    return WrongPorts.Count < other.WrongPorts.Count;
                if (RootPenalty != other.RootPenalty)
                    return RootPenalty < other.RootPenalty;
                if (CrossJunctions != other.CrossJunctions)
                    return CrossJunctions < other.CrossJunctions;
                if (NonLeafUnits != other.NonLeafUnits)
                    return NonLeafUnits < other.NonLeafUnits;
                if (BodiesCrossed + LeadsCrossed != other.BodiesCrossed + other.LeadsCrossed)
                    return BodiesCrossed + LeadsCrossed < other.BodiesCrossed + other.LeadsCrossed;
                if (ShortPorts.Count != other.ShortPorts.Count)
                    return ShortPorts.Count < other.ShortPorts.Count;
                return Graph.TotalLength < other.Graph.TotalLength - 1e-6;
            }
        }

        private static void Consider(List<Candidate> candidates, string name, List<Seg> segments, Vec2 target, IList<Vec2> units)
        {
            Candidate candidate = MakeCandidate(name, segments, target, units);
            if (candidate != null)
                candidates.Add(candidate);
        }

        private static Candidate MakeCandidate(string name, List<Seg> segments, Vec2 target, IList<Vec2> units)
        {
            Graph graph = Graph.Build(segments);
            if (graph == null || !graph.IsTree)
                return null;
            Candidate candidate = new Candidate { Name = name, Graph = graph };
            candidate.RootDegree = graph.DegreeOf(target);
            candidate.CrossJunctions = graph.CountJunctionsOver(3);
            foreach (Vec2 u in units)
            {
                if (graph.DegreeOf(u) != 1)
                    candidate.NonLeafUnits++;
            }

            return candidate;
        }

        // ---- trunk

        private static void AddTrunkCandidates(List<Candidate> candidates, Vec2 target, IList<Vec2> units, PortScene scene,
            bool horizontal, double stub)
        {
            double tc = Across(target, horizontal);
            List<double> offsets = new List<double> { tc, tc + stub, tc - stub };

            List<double> across = new List<double>();
            for (int i = 0; i < units.Count; i++)
                across.Add(Across(scene == null ? units[i] : scene.Ports[i].Q, horizontal));
            across.Sort();
            offsets.Add(across[(across.Count - 1) / 2]);
            offsets.Add(across[across.Count / 2]);

            if (units.Count <= (scene == null ? RichSearchLimit : RichSceneLimit))
            {
                foreach (double c in across)
                {
                    offsets.Add(c);
                    offsets.Add(c + stub);
                    offsets.Add(c - stub);
                }
            }

            List<double> done = new List<double>();
            foreach (double c in offsets)
            {
                if (done.Contains(c))
                    continue;
                done.Add(c);
                Consider(candidates, horizontal ? "trunk horizontal" : "trunk vertical",
                    scene == null ? TrunkSegments(target, units, horizontal, c) : scene.Trunk(target, units, horizontal, c),
                    target, units);
            }
        }

        private static double Along(Vec2 p, bool horizontal)
        {
            return horizontal ? p.X : p.Y;
        }

        private static double Across(Vec2 p, bool horizontal)
        {
            return horizontal ? p.Y : p.X;
        }

        private static Vec2 Make(double along, double across, bool horizontal)
        {
            return horizontal ? new Vec2(along, across) : new Vec2(across, along);
        }

        private static List<Seg> TrunkSegments(Vec2 target, IList<Vec2> units, bool horizontal, double c)
        {
            double ts = Along(target, horizontal);
            double lo = ts, hi = ts;
            foreach (Vec2 u in units)
            {
                lo = Math.Min(lo, Along(u, horizontal));
                hi = Math.Max(hi, Along(u, horizontal));
            }

            List<Seg> segments = new List<Seg>();
            segments.Add(new Seg(target, Make(ts, c, horizontal)));
            segments.Add(new Seg(Make(lo, c, horizontal), Make(hi, c, horizontal)));
            foreach (Vec2 u in units)
                segments.Add(new Seg(Make(Along(u, horizontal), c, horizontal), u));
            return segments;
        }

        // ---- rectilinear Prim

        private static void AddMstCandidates(List<Candidate> candidates, Vec2 target, IList<Vec2> units, PortScene scene, double stub)
        {
            // The target must end up at a pipe end: either it is a leaf of the Prim tree itself, or it is
            // joined by a stub to a root one stub away.
            Consider(candidates, "mst", scene == null ? Prim(target, units) : scene.Tree(target, new List<Seg>()), target, units);
            if (stub <= 0)
                return;

            Vec2[] directions = { new Vec2(1, 0), new Vec2(-1, 0), new Vec2(0, 1), new Vec2(0, -1) };
            foreach (Vec2 d in directions)
            {
                Vec2 root = target + d * stub;
                List<Seg> segments;
                if (scene == null)
                {
                    segments = Prim(root, units);
                    segments.Add(new Seg(target, root));
                }
                else
                {
                    segments = scene.Tree(root, new List<Seg> { new Seg(target, root) });
                }

                Consider(candidates, "mst", segments, target, units);
            }
        }

        private static List<Seg> Prim(Vec2 root, IList<Vec2> units)
        {
            List<Seg> tree = new List<Seg>();
            List<Vec2> remaining = new List<Vec2>(units);
            while (remaining.Count > 0)
            {
                int pick = 0;
                double pickDistance = double.MaxValue;
                Vec2 pickPoint = root;
                for (int i = 0; i < remaining.Count; i++)
                {
                    Vec2 p;
                    double d = NearestOnTree(remaining[i], root, tree, out p);
                    if (d < pickDistance)
                    {
                        pickDistance = d;
                        pick = i;
                        pickPoint = p;
                    }
                }

                Vec2 unit = remaining[pick];
                remaining.RemoveAt(pick);
                if (pickDistance <= 0)
                    continue;

                List<Vec2> first = TruncatedPath(unit, new Vec2(pickPoint.X, unit.Y), pickPoint, tree);
                List<Vec2> second = TruncatedPath(unit, new Vec2(unit.X, pickPoint.Y), pickPoint, tree);
                List<Vec2> chosen = PathLength(second) < PathLength(first) - 1e-9 ? second : first;
                for (int i = 0; i + 1 < chosen.Count; i++)
                    tree.Add(new Seg(chosen[i], chosen[i + 1]));
            }

            return tree;
        }

        private static double NearestOnTree(Vec2 u, Vec2 root, List<Seg> tree, out Vec2 at)
        {
            at = root;
            double best = Math.Abs(u.X - root.X) + Math.Abs(u.Y - root.Y);
            foreach (Seg s in tree)
            {
                double x = Math.Min(Math.Max(u.X, Math.Min(s.A.X, s.B.X)), Math.Max(s.A.X, s.B.X));
                double y = Math.Min(Math.Max(u.Y, Math.Min(s.A.Y, s.B.Y)), Math.Max(s.A.Y, s.B.Y));
                double d = Math.Abs(u.X - x) + Math.Abs(u.Y - y);
                if (d < best)
                {
                    best = d;
                    at = new Vec2(x, y);
                }
            }

            return best;
        }

        // The L path unit -> corner -> end, cut at its first contact with the tree so that no loop forms.
        private static List<Vec2> TruncatedPath(Vec2 start, Vec2 corner, Vec2 end, List<Seg> tree)
        {
            List<Vec2> points = new List<Vec2> { start };
            if (!Same(corner, start) && !Same(corner, end))
                points.Add(corner);
            if (!Same(end, points[points.Count - 1]))
                points.Add(end);

            List<Vec2> result = new List<Vec2> { points[0] };
            for (int i = 0; i + 1 < points.Count; i++)
            {
                Vec2 a = points[i];
                Vec2 b = points[i + 1];
                double contact = double.MaxValue;
                foreach (Seg s in tree)
                {
                    double d = FirstContact(a, b, s);
                    if (d < contact)
                        contact = d;
                }

                double length = a.DistanceTo(b);
                if (contact < length)
                {
                    Vec2 direction = (b - a) / length;
                    Vec2 hit = contact <= 0 ? a : a + direction * contact;
                    // Snap the hit onto the axis it travels along so no rounding creeps into coordinates.
                    hit = a.Y == b.Y ? new Vec2(hit.X, a.Y) : new Vec2(a.X, hit.Y);
                    if (!Same(hit, result[result.Count - 1]))
                        result.Add(hit);
                    return result;
                }

                result.Add(b);
            }

            return result;
        }

        private static double PathLength(List<Vec2> points)
        {
            double length = 0;
            for (int i = 0; i + 1 < points.Count; i++)
                length += points[i].DistanceTo(points[i + 1]);
            return length;
        }

        // Distance along a -> b (axis aligned) to the first point lying on the segment; MaxValue when none.
        // Contacts at distance 0 (the start itself) are ignored.
        private static double FirstContact(Vec2 a, Vec2 b, Seg s)
        {
            double eps = 1e-9;
            bool abHorizontal = a.Y == b.Y;
            double result = double.MaxValue;
            if (abHorizontal)
            {
                double lo = Math.Min(a.X, b.X), hi = Math.Max(a.X, b.X);
                bool forward = b.X >= a.X;
                if (s.A.X == s.B.X)
                {
                    double y1 = Math.Min(s.A.Y, s.B.Y), y2 = Math.Max(s.A.Y, s.B.Y);
                    if (s.A.X >= lo && s.A.X <= hi && a.Y >= y1 && a.Y <= y2)
                        result = Math.Abs(s.A.X - a.X);
                }
                else if (s.A.Y == a.Y)
                {
                    double t1 = Math.Min(s.A.X, s.B.X), t2 = Math.Max(s.A.X, s.B.X);
                    double ol = Math.Max(lo, t1), oh = Math.Min(hi, t2);
                    if (ol <= oh)
                        result = Math.Abs((forward ? ol : oh) - a.X);
                }
            }
            else
            {
                double lo = Math.Min(a.Y, b.Y), hi = Math.Max(a.Y, b.Y);
                bool forward = b.Y >= a.Y;
                if (s.A.Y == s.B.Y)
                {
                    double x1 = Math.Min(s.A.X, s.B.X), x2 = Math.Max(s.A.X, s.B.X);
                    if (s.A.Y >= lo && s.A.Y <= hi && a.X >= x1 && a.X <= x2)
                        result = Math.Abs(s.A.Y - a.Y);
                }
                else if (s.A.X == a.X)
                {
                    double t1 = Math.Min(s.A.Y, s.B.Y), t2 = Math.Max(s.A.Y, s.B.Y);
                    double ol = Math.Max(lo, t1), oh = Math.Min(hi, t2);
                    if (ol <= oh)
                        result = Math.Abs((forward ? ol : oh) - a.Y);
                }
            }

            return result <= eps ? double.MaxValue : result;
        }

        private static bool Same(Vec2 a, Vec2 b)
        {
            return Math.Abs(a.X - b.X) <= SamePoint && Math.Abs(a.Y - b.Y) <= SamePoint;
        }

        // ------------------------------------------------------------------ facing units (power wire)

        // A straight run of a tree: its pieces on one line (y = C when horizontal, x = C when vertical) that touch end to end.
        private sealed class TreeRun
        {
            public bool Horizontal;
            public double C, Lo, Hi;
        }

        private sealed class FacingPair
        {
            public int A, B;
            public TreeRun Run;
            public double Apart;

            /// <summary>True when both already end straight at one joint: nothing to change.</summary>
            public bool Crossed;

            /// <summary>
            /// True when both branches already arrive across the run at one joint (the corridor router joins facing units so):
            /// only their jogs are taken out, so the room-wall and joint-spacing checks are skipped.
            /// </summary>
            public bool SameJoint;
        }

        /// <summary>
        /// The power wire (user decision 13-14/12), after any mode has built its tree: two units on opposite sides of one
        /// straight run whose coordinates along it differ by d &lt;= <see cref="RouteDraftOptions.CrossToleranceMm"/> are
        /// joined at one cross. The joint moves to their mean coordinate m on the run; each unit gets one straight wire
        /// perpendicular to the run, from the joint to P + (m - s) * axis (inside the block, d / 2 from the unit point, no
        /// jog). The branch a unit had is removed up to the junction where it met the tree, so only a branch no other unit
        /// uses is replaced. Pairs are taken greedily by the smallest d, one partner per unit. A cross that would touch
        /// another wire, run through another unit's body, cross more room walls than the branches it replaces, come closer
        /// than <see cref="RouteDraftOptions.LeadClearance"/> to another joint or leave a unit off a wire end is refused
        /// with a note (the two branches stay); the wall and spacing checks are skipped for a pair already meeting at one
        /// joint (the corridor router's FacingJoin), whose jogs are only taken out. Moves the wire ends in
        /// <paramref name="ends"/>; returns the pairs joined.
        /// </summary>
        private static int AlignFacingPairs(Candidate best, Vec2 target, List<Vec2> ends, IList<Vec2> outs, IList<RouteBox> bodies,
            RouteDraftOptions options)
        {
            double tolerance = options.CrossToleranceMm;
            if (double.IsNaN(tolerance) || double.IsInfinity(tolerance) || tolerance < 0 || ends.Count < 2)
                return 0;
            RouteCostModel rooms = options.Rooms != null && options.Rooms.Count > 0
                ? new RouteCostModel(options.Rooms, options.CellSize, options.RoomPenalty, options.OutsidePenalty,
                    options.BoundaryPenalty, options.BendPenalty)
                : null;

            bool[] paired = new bool[ends.Count];
            HashSet<Tuple<int, int>> refused = new HashSet<Tuple<int, int>>();
            List<Tuple<int, int, string>> notes = new List<Tuple<int, int, string>>();
            int joined = 0;
            while (true)
            {
                FacingPair pair = NextFacingPair(best.Graph, ends, outs, paired, refused, tolerance, tolerance + best.CellSize);
                if (pair == null)
                    break;
                if (pair.Crossed)
                {
                    paired[pair.A] = true;
                    paired[pair.B] = true;
                    continue;
                }

                Vec2 ea, eb;
                string why;
                Graph graph = CrossPair(best.Graph, target, ends, bodies, rooms, options, pair, out ea, out eb, out why);
                if (graph == null)
                {
                    refused.Add(Tuple.Create(pair.A, pair.B));
                    if (why != null)
                        notes.Add(Tuple.Create(pair.A, pair.B, string.Format(CultureInfo.InvariantCulture,
                            "The power wire units at {0:0},{1:0} and {2:0},{3:0} face each other {4:0} mm apart along the trunk but keep two joints: one cross {5}.",
                            ends[pair.A].X, ends[pair.A].Y, ends[pair.B].X, ends[pair.B].Y, pair.Apart, why)));
                    continue;
                }

                best.Graph = graph;
                ends[pair.A] = ea;
                ends[pair.B] = eb;
                paired[pair.A] = true;
                paired[pair.B] = true;
                joined++;
            }

            // A refused pair is only reported when neither unit found another partner.
            foreach (Tuple<int, int, string> note in notes)
            {
                if (!paired[note.Item1] && !paired[note.Item2] && !best.Notes.Contains(note.Item3))
                    best.Notes.Add(note.Item3);
            }

            if (joined > 0)
            {
                best.RootDegree = best.Graph.DegreeOf(target);
                best.CrossJunctions = best.Graph.CountJunctionsOver(3) - best.Graph.CountUnitCrosses(ends);
                best.NonLeafUnits = CountNonLeaf(best.Graph, ends);
            }

            return joined;
        }

        // The facing pair with the smallest offset along its run (then the lowest unit numbers), or null. A unit may stand
        // up to beyond past an end of the run (a T end; the corridor grid's jog next to a unit): the run is lengthened.
        private static FacingPair NextFacingPair(Graph graph, List<Vec2> ends, IList<Vec2> outs, bool[] paired,
            HashSet<Tuple<int, int>> refused, double tolerance, double beyond)
        {
            // A unit may move when its wire ends there and its port has no direction: where its own branch meets the tree.
            Vec2?[] joins = new Vec2?[ends.Count];
            Vec2[] before = new Vec2[ends.Count]; // the node before the join: where the branch arrives from
            bool[] straight = new bool[ends.Count];
            for (int k = 0; k < ends.Count; k++)
            {
                bool directed = outs != null && k < outs.Count && (outs[k].X != 0 || outs[k].Y != 0);
                if (paired[k] || directed)
                    continue;
                List<Vec2> path;
                graph.Branch(ends[k], out path);
                if (path.Count < 2)
                    continue;
                joins[k] = path[path.Count - 1];
                before[k] = path[path.Count - 2];
                straight[k] = path.Count == 2;
            }

            FacingPair best = null;
            foreach (TreeRun run in Runs(graph))
            {
                bool h = run.Horizontal;
                List<int> near = new List<int>();
                for (int k = 0; k < ends.Count; k++)
                {
                    if (!joins[k].HasValue || !OnRun(joins[k].Value, run) || Math.Abs(Across(ends[k], h) - run.C) <= SamePoint)
                        continue;
                    double s = Along(ends[k], h);
                    if (s >= run.Lo - beyond - SamePoint && s <= run.Hi + beyond + SamePoint)
                        near.Add(k);
                }

                for (int i = 0; i < near.Count; i++)
                {
                    for (int j = i + 1; j < near.Count; j++)
                    {
                        int a = near[i], b = near[j];
                        if ((Across(ends[a], h) - run.C) * (Across(ends[b], h) - run.C) >= 0)
                            continue;
                        double apart = Math.Abs(Along(ends[a], h) - Along(ends[b], h));
                        if (apart > tolerance + SamePoint || refused.Contains(Tuple.Create(a, b)))
                            continue;
                        if (best != null && (apart > best.Apart || apart == best.Apart
                                && (a > best.A || a == best.A && b >= best.B)))
                            continue;
                        best = new FacingPair
                        {
                            A = a,
                            B = b,
                            Run = run,
                            Apart = apart,
                            Crossed = straight[a] && straight[b] && Same(joins[a].Value, joins[b].Value),
                            SameJoint = Same(joins[a].Value, joins[b].Value) && Math.Abs(Across(before[a], h) - run.C) > SamePoint
                                && Math.Abs(Across(before[b], h) - run.C) > SamePoint
                        };
                    }
                }
            }

            return best;
        }

        // The straight runs of a tree.
        private static List<TreeRun> Runs(Graph graph)
        {
            Dictionary<Tuple<bool, double>, List<double[]>> lines = new Dictionary<Tuple<bool, double>, List<double[]>>();
            foreach (Seg s in graph.Pieces())
            {
                bool h = s.A.Y == s.B.Y;
                Tuple<bool, double> key = Tuple.Create(h, Across(s.A, h) + 0.0);
                List<double[]> pieces;
                if (!lines.TryGetValue(key, out pieces))
                {
                    pieces = new List<double[]>();
                    lines[key] = pieces;
                }

                pieces.Add(new[] { Math.Min(Along(s.A, h), Along(s.B, h)), Math.Max(Along(s.A, h), Along(s.B, h)) });
            }

            List<TreeRun> runs = new List<TreeRun>();
            foreach (KeyValuePair<Tuple<bool, double>, List<double[]>> line in lines)
            {
                line.Value.Sort((p, q) => p[0].CompareTo(q[0]));
                TreeRun run = null;
                foreach (double[] piece in line.Value)
                {
                    if (run != null && piece[0] <= run.Hi + SamePoint)
                    {
                        run.Hi = Math.Max(run.Hi, piece[1]);
                        continue;
                    }

                    run = new TreeRun { Horizontal = line.Key.Item1, C = line.Key.Item2, Lo = piece[0], Hi = piece[1] };
                    runs.Add(run);
                }
            }

            return runs;
        }

        private static bool OnRun(Vec2 p, TreeRun run)
        {
            double s = Along(p, run.Horizontal);
            return Math.Abs(Across(p, run.Horizontal) - run.C) <= SamePoint && s >= run.Lo - SamePoint && s <= run.Hi + SamePoint;
        }

        private static bool OnRun(Seg s, TreeRun run)
        {
            return (s.A.Y == s.B.Y) == run.Horizontal && OnRun(s.A, run) && OnRun(s.B, run);
        }

        // The tree with the pair joined at one cross, or null (with the reason in why, or none when the run is no trunk).
        private static Graph CrossPair(Graph graph, Vec2 target, List<Vec2> ends, IList<RouteBox> bodies, RouteCostModel rooms,
            RouteDraftOptions options, FacingPair pair, out Vec2 ea, out Vec2 eb, out string why)
        {
            why = null;
            TreeRun run = pair.Run;
            bool h = run.Horizontal;
            List<Vec2> pathA, pathB;
            HashSet<int> gone = graph.Branch(ends[pair.A], out pathA);
            gone.UnionWith(graph.Branch(ends[pair.B], out pathB));
            List<Seg> kept = new List<Seg>();
            List<Seg> trunk = new List<Seg>();
            int index = 0;
            foreach (Seg s in graph.Pieces())
            {
                if (!gone.Contains(index))
                {
                    kept.Add(s);
                    if (OnRun(s, run))
                        trunk.Add(s);
                }

                index++;
            }

            // The joint: the mean coordinate along the run (an end of what is left of the run when it is that close).
            double sa = Along(ends[pair.A], h), sb = Along(ends[pair.B], h);
            double m = sa == sb ? sa : (sa + sb) / 2;
            foreach (Seg s in trunk)
            {
                foreach (double end in new[] { Along(s.A, h), Along(s.B, h) })
                {
                    if (Math.Abs(end - m) <= SamePoint)
                        m = end;
                }
            }

            Vec2 joint = Make(m, run.C, h);
            ea = Make(m, Across(ends[pair.A], h), h);
            eb = Make(m, Across(ends[pair.B], h), h);
            if (trunk.Count == 0)
                return null; // the run held only the two branches: no trunk between the units

            // The joint lies on what is left of the run, or the run is lengthened to it from its nearer end.
            bool covered = false;
            Vec2 from = joint;
            double gap = double.MaxValue;
            foreach (Seg s in trunk)
            {
                double lo = Math.Min(Along(s.A, h), Along(s.B, h)), hi = Math.Max(Along(s.A, h), Along(s.B, h));
                if (m >= lo && m <= hi)
                {
                    covered = true;
                    break;
                }

                if (Math.Abs(lo - m) < gap)
                {
                    gap = Math.Abs(lo - m);
                    from = Make(lo, run.C, h);
                }

                if (Math.Abs(hi - m) < gap)
                {
                    gap = Math.Abs(hi - m);
                    from = Make(hi, run.C, h);
                }
            }

            List<Seg> added = new List<Seg> { new Seg(joint, ea), new Seg(joint, eb) };
            List<Vec2> allowed = new List<Vec2> { joint, joint };
            if (!covered)
            {
                added.Add(new Seg(from, joint));
                allowed.Add(from);
            }

            for (int i = 0; i < added.Count; i++)
            {
                foreach (Seg s in kept)
                {
                    if (TouchesBesides(added[i], s, allowed[i]))
                    {
                        why = "would touch another wire";
                        return null;
                    }
                }
            }

            if (bodies != null)
            {
                for (int k = 0; k < bodies.Count && k < ends.Count; k++)
                {
                    if (k == pair.A || k == pair.B || bodies[k] == null)
                        continue;
                    foreach (Seg s in added)
                    {
                        if (bodies[k].Crosses(s.A, s.B))
                        {
                            why = "would run through another unit";
                            return null;
                        }
                    }
                }
            }

            if (rooms != null && !pair.SameJoint && (rooms.BoundaryCrossings(new[] { ea, joint }) > rooms.BoundaryCrossings(pathA)
                || rooms.BoundaryCrossings(new[] { eb, joint }) > rooms.BoundaryCrossings(pathB)))
            {
                why = "would cross more room walls than the branches it replaces";
                return null;
            }

            List<Vec2> moved = new List<Vec2>(ends);
            moved[pair.A] = ea;
            moved[pair.B] = eb;
            kept.AddRange(added);
            Graph result = Graph.Build(kept);
            if (result != null && result.IsTree)
                result = Graph.Build(result.WithoutLooseEnds(target, moved));
            if (result == null || !result.IsTree || result.DegreeOf(target) != graph.DegreeOf(target)
                || CountNonLeaf(result, moved) > CountNonLeaf(graph, ends)
                || result.CountJunctionsOver(3) - result.CountUnitCrosses(moved) > graph.CountJunctionsOver(3) - graph.CountUnitCrosses(ends)
                || result.DegreeOf(ea) != 1 || result.DegreeOf(eb) != 1 || result.DegreeOf(joint) < 3 || result.DegreeOf(joint) > 4)
            {
                why = "would not leave a tree with every unit at a wire end";
                return null;
            }

            foreach (Vec2 other in result.NodesOver(2))
            {
                if (!pair.SameJoint && !Same(other, joint) && other.DistanceTo(joint) < options.LeadClearance - SamePoint)
                {
                    why = string.Format(CultureInfo.InvariantCulture, "would come closer than {0:0} mm to another joint", options.LeadClearance);
                    return null;
                }
            }

            return result;
        }

        // Whether two axis-aligned segments share any point other than the allowed one.
        private static bool TouchesBesides(Seg n, Seg s, Vec2 allowed)
        {
            double xlo = Math.Max(Math.Min(n.A.X, n.B.X), Math.Min(s.A.X, s.B.X));
            double xhi = Math.Min(Math.Max(n.A.X, n.B.X), Math.Max(s.A.X, s.B.X));
            double ylo = Math.Max(Math.Min(n.A.Y, n.B.Y), Math.Min(s.A.Y, s.B.Y));
            double yhi = Math.Min(Math.Max(n.A.Y, n.B.Y), Math.Max(s.A.Y, s.B.Y));
            if (xlo > xhi + SamePoint || ylo > yhi + SamePoint)
                return false;
            bool point = xhi - xlo <= SamePoint && yhi - ylo <= SamePoint;
            return !(point && Math.Abs(xlo - allowed.X) <= SamePoint && Math.Abs(ylo - allowed.Y) <= SamePoint);
        }

        private static int CountNonLeaf(Graph graph, IList<Vec2> ends)
        {
            int count = 0;
            foreach (Vec2 e in ends)
            {
                if (graph.DegreeOf(e) != 1)
                    count++;
            }

            return count;
        }

        // ------------------------------------------------------------------ ports with a direction

        /// <summary>One unit point: where the pipe ends (P), the way it leaves (D, zero = any) and the end of its straight lead (Q).</summary>
        private sealed class PortExit
        {
            public Vec2 P;
            public Vec2 D;
            public Vec2 Q;
            public bool Directed;

            /// <summary>The lead asked for, or less when another unit stands too close in front.</summary>
            public double Lead;

            /// <summary>The unit body, cut off in front of the port (null = unknown or wholly in front).</summary>
            public RouteBox Body;

            /// <summary>True when the pipe may leave any way from inside the block, so its own branch runs through the body.</summary>
            public bool StartsInside
            {
                get { return !Directed && Body != null && Body.Inside(P); }
            }

            /// <summary>The strip beside the lead that other pipes keep out of (null without a direction).</summary>
            public RouteBox LeadBox;

            /// <summary>How far aside (left and right of D) a pipe goes before it may turn back.</summary>
            public double LeftAside, RightAside;
        }

        /// <summary>
        /// The ports of a run in which some unit has a direction. Every pipe leaves its port straight along the direction
        /// for the lead, then runs on or turns aside; when the rest of the tree lies behind the unit it goes round
        /// the body. Null from <see cref="Create"/> when no port has a direction (the plain trees are used then), except in
        /// the line mode, which always needs it.
        /// </summary>
        private sealed class PortScene
        {
            public readonly List<PortExit> Ports = new List<PortExit>();
            private const int GoalLimit = 12;
            private const int LineGoalLimit = 60;
            private double _wanted;

            // The line mode: the target end of the trunk (no unit may join there) and whether two units may face each other across it.
            private Vec2? _lineRoot;
            private List<Seg> _line;
            private readonly List<Vec2> _joints = new List<Vec2>();
            private RouteDraftOptions _options;
            private bool _unitCross;

            public static PortScene Create(IList<Vec2> units, IList<Vec2> outs, IList<RouteBox> bodies, RouteDraftOptions options, bool always)
            {
                PortScene scene = new PortScene { _wanted = options.PortLead };
                bool any = always;
                for (int i = 0; i < units.Count; i++)
                {
                    PortExit port = new PortExit { P = units[i], Q = units[i], D = RoutePorts.SnapAxis(outs[i]), Body = bodies[i] };
                    port.Directed = options.PortLead > 0 && (port.D.X != 0 || port.D.Y != 0);
                    if (port.Directed)
                    {
                        any = true;
                        port.Body = CutInFront(port.Body, port.P, port.D);
                    }
                    else
                    {
                        port.D = new Vec2(0, 0);
                    }

                    scene.Ports.Add(port);
                }

                if (!any)
                    return null;
                foreach (PortExit port in scene.Ports)
                {
                    if (port.Directed)
                        scene.Measure(port, options);
                }

                return scene;
            }

            // The part of the body behind the port: the port may lie on a stub inside the block's outline.
            private static RouteBox CutInFront(RouteBox body, Vec2 p, Vec2 d)
            {
                if (body == null)
                    return null;
                RouteBox cut = new RouteBox(body.MinX, body.MinY, body.MaxX, body.MaxY);
                if (d.X > 0)
                    cut.MaxX = Math.Min(cut.MaxX, p.X);
                else if (d.X < 0)
                    cut.MinX = Math.Max(cut.MinX, p.X);
                else if (d.Y > 0)
                    cut.MaxY = Math.Min(cut.MaxY, p.Y);
                else
                    cut.MinY = Math.Max(cut.MinY, p.Y);
                return cut.MaxX - cut.MinX > 1e-6 && cut.MaxY - cut.MinY > 1e-6 ? cut : null;
            }

            private void Measure(PortExit port, RouteDraftOptions options)
            {
                // The room in front: up to the nearest other body, shared when that unit's pipe comes the other way.
                double lead = options.PortLead;
                foreach (PortExit other in Ports)
                {
                    if (other == port || other.Body == null)
                        continue;
                    double near, far;
                    Vec2 ahead = port.P + port.D * options.PortLead * 2;
                    if (!other.Body.Crosses(port.P, ahead) || other.Body.Inside(port.P))
                        continue;
                    AlongRange(other.Body, port.P, port.D, out near, out far);
                    double room = other.Directed && other.D.Dot(port.D) < -0.5 ? near / 2 : near - 100;
                    lead = Math.Min(lead, Math.Max(50, room));
                }

                port.Lead = lead;
                port.Q = Move(port.P, port.D, lead);

                Vec2 left = port.D.Left;
                port.LeftAside = options.LeadClearance;
                port.RightAside = options.LeadClearance;
                if (port.Body != null)
                {
                    double lo, hi;
                    AlongRange(port.Body, port.P, left, out lo, out hi);
                    port.LeftAside = Math.Max(port.LeftAside, hi + options.BodyClearance);
                    port.RightAside = Math.Max(port.RightAside, -lo + options.BodyClearance);
                }

                Vec2 a = port.P + left * options.LeadClearance, b = port.Q - left * options.LeadClearance;
                port.LeadBox = new RouteBox(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X), Math.Max(a.Y, b.Y));
            }

            private static void AlongRange(RouteBox box, Vec2 p, Vec2 d, out double lo, out double hi)
            {
                double a = (new Vec2(box.MinX, box.MinY) - p).Dot(d), b = (new Vec2(box.MaxX, box.MaxY) - p).Dot(d);
                lo = Math.Min(a, b);
                hi = Math.Max(a, b);
            }

            // A step along an axis that leaves the other coordinate exactly as it is.
            private static Vec2 Move(Vec2 p, Vec2 d, double distance)
            {
                return d.X != 0 ? new Vec2(p.X + d.X * distance, p.Y) : new Vec2(p.X, p.Y + d.Y * distance);
            }

            public IEnumerable<RouteBox> Boxes()
            {
                foreach (PortExit port in Ports)
                {
                    if (port.Body != null)
                        yield return port.Body;
                    if (port.LeadBox != null)
                        yield return port.LeadBox;
                }
            }

            // ---- trees

            /// <summary>The trunk tree: the target's stub and the trunk, then every unit joined to the trunk, nearest first.</summary>
            public List<Seg> Trunk(Vec2 target, IList<Vec2> units, bool horizontal, double c)
            {
                double ts = Along(target, horizontal);
                double lo = ts, hi = ts;
                foreach (PortExit port in Ports)
                {
                    lo = Math.Min(lo, Along(port.Q, horizontal));
                    hi = Math.Max(hi, Along(port.Q, horizontal));
                }

                List<Seg> tree = new List<Seg>();
                tree.Add(new Seg(target, Make(ts, c, horizontal)));
                Seg trunk = new Seg(Make(lo, c, horizontal), Make(hi, c, horizontal));
                tree.Add(trunk);

                List<int> order = new List<int>();
                for (int i = 0; i < Ports.Count; i++)
                    order.Add(i);
                order.Sort((i, j) =>
                {
                    int by = Math.Abs(Across(Ports[i].Q, horizontal) - c).CompareTo(Math.Abs(Across(Ports[j].Q, horizontal) - c));
                    return by != 0 ? by : i.CompareTo(j);
                });
                List<Seg> goal = new List<Seg> { trunk };
                foreach (int i in order)
                    Append(tree, BestPath(i, trunk.A, goal, tree));

                // A unit that went round its body may leave an end of the trunk unused.
                Graph graph = Graph.Build(tree);
                return graph == null ? tree : graph.WithoutLooseEnds(target, units);
            }

            /// <summary>
            /// The line mode: the given trunk (its first point is the target), then every unit joined to it, nearest first; the
            /// trunk ends after the last unit.
            /// </summary>
            public List<Seg> AlongLine(IList<Vec2> line, IList<Vec2> units, RouteDraftOptions options)
            {
                _lineRoot = line[0];
                _unitCross = options.AllowUnitCross;
                _options = options;
                List<Seg> trunk = new List<Seg>();
                for (int i = 0; i + 1 < line.Count; i++)
                    trunk.Add(new Seg(line[i], line[i + 1]));
                _line = trunk;

                // The joint nearest to the target that leaves it a pipe of its own.
                double first = line[0].DistanceTo(line[1]);
                Vec2 nearRoot = Move(line[0], RoutePorts.SnapAxis(line[1] - line[0]), Math.Min(Math.Max(options.MinStub, options.LeadClearance), first / 2));

                List<double> distance = new List<double>();
                List<int> order = new List<int>();
                for (int i = 0; i < Ports.Count; i++)
                {
                    Vec2 at;
                    distance.Add(NearestOnTree(Ports[i].Q, line[0], trunk, out at));
                    order.Add(i);
                }

                order.Sort((i, j) => distance[i] != distance[j] ? distance[i].CompareTo(distance[j]) : i.CompareTo(j));
                List<Seg> tree = new List<Seg>(trunk);
                foreach (int i in order)
                {
                    List<Vec2> path = BestPath(i, line[0], trunk, tree, from => LineGoals(from, nearRoot));
                    Append(tree, path);
                    _joints.Add(path[path.Count - 1]);
                }

                Graph graph = Graph.Build(tree);
                return graph == null ? tree : graph.WithoutLooseEnds(line[0], units);
            }

            // The nearest point of each trunk segment and places beside it, beside the joints there are and after the corners,
            // so that units facing each other or standing behind each other do not meet in one joint.
            private List<Vec2> LineGoals(Vec2 from, Vec2 nearRoot)
            {
                double step = _options.LeadClearance;
                List<Vec2> goals = new List<Vec2> { nearRoot };
                foreach (Seg s in _line)
                {
                    Vec2 at = Goals(from, s.A, new List<Seg> { s })[0];
                    Vec2 way = RoutePorts.SnapAxis(s.B - s.A);
                    List<Vec2> places = new List<Vec2> { at, s.B, Move(s.A, way, step), Move(s.B, way, -step) };
                    for (int k = 1; k <= 3; k++)
                    {
                        places.Add(Move(at, way, k * step));
                        places.Add(Move(at, way, -k * step));
                    }

                    if (_options.RefnetJoints)
                        places.Add(Move(s.A, way, _options.RefnetRun));
                    foreach (Vec2 joint in _joints)
                    {
                        if (!OnSeg(joint, s))
                            continue;
                        places.Add(Move(joint, way, step));
                        places.Add(Move(joint, way, -step));
                        if (_options.RefnetJoints)
                        {
                            places.Add(Move(joint, way, _options.JunctionSpacing));
                            places.Add(Move(joint, way, -_options.JunctionSpacing));
                        }
                    }

                    foreach (Vec2 p in places)
                    {
                        if (OnSeg(p, s) && !goals.Exists(g => Same(g, p)))
                            goals.Add(p);
                    }
                }

                goals.Sort((a, b) => (Math.Abs(from.X - a.X) + Math.Abs(from.Y - a.Y)).CompareTo(Math.Abs(from.X - b.X) + Math.Abs(from.Y - b.Y)));
                return goals.GetRange(0, Math.Min(LineGoalLimit, goals.Count));
            }

            /// <summary>The rectilinear Prim tree from the root: the unit whose lead ends nearest to the tree is joined next.</summary>
            public List<Seg> Tree(Vec2 root, List<Seg> tree)
            {
                List<int> remaining = new List<int>();
                for (int i = 0; i < Ports.Count; i++)
                    remaining.Add(i);
                while (remaining.Count > 0)
                {
                    int pick = 0;
                    double pickDistance = double.MaxValue;
                    for (int k = 0; k < remaining.Count; k++)
                    {
                        Vec2 at;
                        double d = NearestOnTree(Ports[remaining[k]].Q, root, tree, out at);
                        if (d < pickDistance)
                        {
                            pickDistance = d;
                            pick = k;
                        }
                    }

                    int unit = remaining[pick];
                    remaining.RemoveAt(pick);
                    Append(tree, BestPath(unit, root, tree, tree));
                }

                return tree;
            }

            private static void Append(List<Seg> tree, List<Vec2> path)
            {
                for (int i = 0; i + 1 < path.Count; i++)
                    tree.Add(new Seg(path[i], path[i + 1]));
            }

            // ---- one unit

            /// <summary>
            /// The best pipe from a unit to the goal (the point <paramref name="root"/> or any of the goal segments), cut at
            /// its first contact with the tree: straight on from the lead, or aside first. Fewest four-way joints and other ports run over,
            /// then fewest bodies and leads crossed, then the full lead, then the shortest (a bend counts 200 mm).
            /// One point when the port already lies on the tree.
            /// </summary>
            public List<Vec2> BestPath(int index, Vec2 root, List<Seg> goal, List<Seg> tree, Func<Vec2, List<Vec2>> goals = null)
            {
                PortExit port = Ports[index];
                Vec2 touch;
                if (NearestOnTree(port.P, root, tree, out touch) <= 0)
                    return new List<Vec2> { port.P };

                List<List<Vec2>> starts = new List<List<Vec2>>();
                if (port.Directed)
                {
                    Vec2 left = port.D.Left;
                    starts.Add(new List<Vec2> { port.P, port.Q });
                    starts.Add(new List<Vec2> { port.P, port.Q, Move(port.Q, left, port.LeftAside) });
                    starts.Add(new List<Vec2> { port.P, port.Q, Move(port.Q, -left, port.RightAside) });
                }

                List<Vec2> best = null;
                double[] bestScore = null;
                for (int round = 0; round < 2 && best == null; round++)
                {
                    // Without a direction, and as a last resort: straight from the port.
                    if (round == 1 || !port.Directed)
                        starts = new List<List<Vec2>> { new List<Vec2> { port.P } };
                    foreach (List<Vec2> start in starts)
                    {
                        Vec2 e = start[start.Count - 1];
                        foreach (Vec2 at in goals == null ? Goals(e, root, goal) : goals(e))
                        {
                            foreach (Vec2 corner in new[] { new Vec2(at.X, e.Y), new Vec2(e.X, at.Y) })
                            {
                                List<Vec2> path = Path(start, corner, at);
                                if (path == null)
                                    continue;
                                path = CutAtTree(path, tree);
                                double[] score = Score(index, path, tree);
                                if (bestScore == null || Less(score, bestScore))
                                {
                                    best = path;
                                    bestScore = score;
                                }
                            }
                        }
                    }
                }

                return best ?? new List<Vec2> { port.P };
            }

            // The points to aim for: the nearest point of each of the nearest goal segments (the very nearest may only be
            // reached through a body), or the root while there are none.
            private static List<Vec2> Goals(Vec2 from, Vec2 root, List<Seg> goal)
            {
                if (goal.Count == 0)
                    return new List<Vec2> { root };
                List<KeyValuePair<double, Vec2>> found = new List<KeyValuePair<double, Vec2>>();
                foreach (Seg s in goal)
                {
                    Vec2 at = new Vec2(
                        Math.Min(Math.Max(from.X, Math.Min(s.A.X, s.B.X)), Math.Max(s.A.X, s.B.X)),
                        Math.Min(Math.Max(from.Y, Math.Min(s.A.Y, s.B.Y)), Math.Max(s.A.Y, s.B.Y)));
                    if (!found.Exists(f => Same(f.Value, at)))
                        found.Add(new KeyValuePair<double, Vec2>(Math.Abs(from.X - at.X) + Math.Abs(from.Y - at.Y), at));
                }

                found.Sort((a, b) => a.Key.CompareTo(b.Key));
                return found.GetRange(0, Math.Min(GoalLimit, found.Count)).ConvertAll(f => f.Value);
            }

            // The start pieces, the corner and the end without repeated points; null when the pipe would run back
            // over itself or cross itself.
            private static List<Vec2> Path(List<Vec2> start, Vec2 corner, Vec2 end)
            {
                List<Vec2> points = new List<Vec2>(start);
                foreach (Vec2 p in new[] { corner, end })
                {
                    if (p.X != points[points.Count - 1].X || p.Y != points[points.Count - 1].Y)
                        points.Add(p);
                }

                for (int i = 0; i + 2 < points.Count; i++)
                {
                    if ((points[i + 1] - points[i]).Dot(points[i + 2] - points[i + 1]) < 0)
                        return null;
                }

                for (int i = 0; i + 1 < points.Count; i++)
                {
                    for (int j = i + 2; j + 1 < points.Count; j++)
                    {
                        if (FirstContact(points[i], points[i + 1], new Seg(points[j], points[j + 1])) != double.MaxValue
                            || OnSeg(points[i], new Seg(points[j], points[j + 1])))
                            return null;
                    }
                }

                return points;
            }

            private static List<Vec2> CutAtTree(List<Vec2> points, List<Seg> tree)
            {
                List<Vec2> result = new List<Vec2> { points[0] };
                for (int i = 0; i + 1 < points.Count; i++)
                {
                    Vec2 a = points[i], b = points[i + 1];
                    double contact = double.MaxValue;
                    Vec2 hit = b;
                    foreach (Seg s in tree)
                    {
                        double d = FirstContact(a, b, s);
                        if (d >= contact)
                            continue;
                        contact = d;

                        // The exact coordinate of the piece that is hit, so that the joint lies on it.
                        if (a.Y == b.Y)
                            hit = new Vec2(s.A.X == s.B.X ? s.A.X : NearestEnd(a.X, b.X, s.A.X, s.B.X), a.Y);
                        else
                            hit = new Vec2(a.X, s.A.Y == s.B.Y ? s.A.Y : NearestEnd(a.Y, b.Y, s.A.Y, s.B.Y));
                    }

                    if (contact != double.MaxValue)
                    {
                        result.Add(hit);
                        return result;
                    }

                    result.Add(b);
                }

                return result;
            }

            // Where a walk from a to b first meets the range s1-s2 on the same line.
            private static double NearestEnd(double a, double b, double s1, double s2)
            {
                double lo = Math.Min(s1, s2), hi = Math.Max(s1, s2);
                return b >= a ? Math.Max(a, lo) : Math.Min(a, hi);
            }

            private double[] Score(int index, List<Vec2> path, List<Seg> tree)
            {
                PortExit port = Ports[index];
                int hits = 0;
                Vec2 end = path[path.Count - 1];
                bool facing = FacesUnit(index, path, tree);
                int joints = Directions(end, tree) >= 3 && !facing ? 1 : 0;
                if (_lineRoot.HasValue && Same(end, _lineRoot.Value))
                    joints++; // the target would no longer be a pipe end
                bool onLine = _line == null || _line.Exists(s => OnSeg(end, s));
                if (_line != null && !_unitCross && IsBullHead(path, tree))
                    joints++;
                for (int k = 0; k < Ports.Count; k++)
                {
                    for (int i = 0; k != index && i + 1 < path.Count; i++)
                    {
                        if (OnSeg(Ports[k].P, new Seg(path[i], path[i + 1])))
                            joints++; // that unit would no longer be a pipe end
                    }

                    if (!(k == index && Ports[k].StartsInside) && Crosses(Ports[k].Body, path))
                        hits++;
                    if (k != index && Crosses(Ports[k].LeadBox, path))
                        hits++;
                }

                double length = PathLength(path) + (_line == null || facing ? 0 : JointCost(end))
                    + (_line != null && RunsBeside(path, tree) ? Merges : 0);
                bool isShort = port.Directed && (path.Count < 2 || path[0].DistanceTo(path[1]) < port.Lead - 1e-6);
                return new[]
                {
                    joints, hits, onLine ? 0.0 : 1.0, isShort ? 1.0 : 0.0,
                    length + 200 * Math.Max(0, path.Count - 2)
                };
            }

            private const double Merges = 20000;

            // True when a piece of the path runs along another pipe so close that the cleaners would merge the two.
            private bool RunsBeside(List<Vec2> path, List<Seg> tree)
            {
                double clear = _options.LeadClearance - 1e-6;
                for (int i = 0; i + 1 < path.Count; i++)
                {
                    Vec2 a = path[i], b = path[i + 1];
                    bool horizontal = a.Y == b.Y;
                    double lo = Math.Min(Along(a, horizontal), Along(b, horizontal)), hi = Math.Max(Along(a, horizontal), Along(b, horizontal));
                    foreach (Seg s in tree)
                    {
                        double apart = Math.Abs(Across(s.A, horizontal) - Across(a, horizontal));
                        if (apart > SamePoint && apart < clear && Across(s.A, horizontal) == Across(s.B, horizontal)
                            && Math.Min(hi, Math.Max(Along(s.A, horizontal), Along(s.B, horizontal)))
                                - Math.Max(lo, Math.Min(Along(s.A, horizontal), Along(s.B, horizontal))) > 1)
                            return true;
                    }
                }

                return false;
            }

            // What a joint on the trunk costs (mm of pipe): so close to another joint or to a corner that the cleaners would
            // merge the two, or without the room HVACREFRIG needs for a refnet.
            private double JointCost(Vec2 end)
            {
                const double noRefnet = 4000;
                int at = _line.FindIndex(s => OnSeg(end, s));
                if (at < 0)
                    return 0;
                double cost = 0, position = Position(end), slack = 1e-6;
                foreach (Vec2 joint in _joints)
                {
                    if (!_line.Exists(s => OnSeg(joint, s)))
                        continue;
                    double apart = Math.Abs(Position(joint) - position);
                    cost = Math.Max(cost, apart < _options.LeadClearance - slack ? Merges
                        : _options.RefnetJoints && apart < _options.JunctionSpacing - slack ? noRefnet : 0);
                }

                double before = end.DistanceTo(_line[at].A), after = end.DistanceTo(_line[at].B);
                if (after <= slack || Ports.Count == 1)
                    return cost;
                if (before < _options.LeadClearance - slack || after < _options.LeadClearance - slack && at + 1 < _line.Count)
                    return Math.Max(cost, Merges);
                return _options.RefnetJoints && before < _options.RefnetRun - slack ? Math.Max(cost, noRefnet) : cost;
            }

            // The distance along the trunk from the target to a point on it.
            private double Position(Vec2 p)
            {
                double position = 0;
                foreach (Seg s in _line)
                {
                    if (OnSeg(p, s))
                        return position + s.A.DistanceTo(p);
                    position += s.A.DistanceTo(s.B);
                }

                return position;
            }

            // A tee whose two branches both turn off square from the trunk's pipe from the target (at a corner or the end of the
            // trunk): HVACREFRIG places no refnet there.
            private bool IsBullHead(List<Vec2> path, List<Seg> tree)
            {
                if (path.Count < 2)
                    return false;
                Vec2 end = path[path.Count - 1];
                int at = _line.FindIndex(s => Same(s.B, end));
                if (at < 0)
                    return false;
                Vec2 branch = RoutePorts.SnapAxis(path[path.Count - 2] - end);
                if (Math.Abs(branch.Dot(_line[at].B - _line[at].A)) > SamePoint)
                    return false;
                Vec2 opposite = Move(end, -branch, 1);
                return tree.Exists(s => OnSeg(end, s) && OnSeg(opposite, s));
            }

            // The power wire's four-way joint: both pipes run straight to a unit, on either side of the trunk.
            private bool FacesUnit(int index, List<Vec2> path, List<Seg> tree)
            {
                if (!_unitCross || path.Count != 2 || Directions(path[1], tree) != 3)
                    return false;
                Vec2 way = RoutePorts.SnapAxis(path[1] - path[0]);
                return tree.Exists(s => Same(s.B, path[1]) && (s.A - s.B).Normalized().Dot(way) > 0.999
                    && Ports.Exists(p => p != Ports[index] && Same(p.P, s.A)));
            }

            private static bool Less(double[] a, double[] b)
            {
                for (int i = 0; i < a.Length; i++)
                {
                    if (Math.Abs(a[i] - b[i]) > 1e-6)
                        return a[i] < b[i];
                }

                return false;
            }

            private static bool Crosses(RouteBox box, List<Vec2> path)
            {
                for (int i = 0; box != null && i + 1 < path.Count; i++)
                {
                    if (box.Crosses(path[i], path[i + 1]))
                        return true;
                }

                return false;
            }

            private static bool OnSeg(Vec2 p, Seg s)
            {
                return p.X >= Math.Min(s.A.X, s.B.X) && p.X <= Math.Max(s.A.X, s.B.X)
                    && p.Y >= Math.Min(s.A.Y, s.B.Y) && p.Y <= Math.Max(s.A.Y, s.B.Y);
            }

            // In how many of the four directions pipes of the tree leave the point.
            private static int Directions(Vec2 p, List<Seg> tree)
            {
                int mask = 0;
                foreach (Seg s in tree)
                {
                    if (!OnSeg(p, s))
                        continue;
                    if (Math.Max(s.A.X, s.B.X) > p.X)
                        mask |= 1;
                    if (Math.Min(s.A.X, s.B.X) < p.X)
                        mask |= 2;
                    if (Math.Max(s.A.Y, s.B.Y) > p.Y)
                        mask |= 4;
                    if (Math.Min(s.A.Y, s.B.Y) < p.Y)
                        mask |= 8;
                }

                return (mask & 1) + ((mask >> 1) & 1) + ((mask >> 2) & 1) + ((mask >> 3) & 1);
            }

            // ---- the finished tree

            /// <summary>Counts what the ranking and the warnings need: wrong directions, short leads, bodies and leads crossed.</summary>
            public void Judge(Candidate candidate)
            {
                List<Seg> pieces = new List<Seg>(candidate.Graph.Pieces());
                foreach (PortExit port in Ports)
                {
                    if (port.Directed)
                    {
                        double straight = candidate.Graph.StraightFrom(port.P, port.D);
                        if (straight < 0)
                            candidate.WrongPorts.Add(port.P);
                        else if (straight < _wanted - 1e-6)
                            candidate.ShortPorts.Add(port.P);
                    }

                    bool body = false, lead = false;
                    HashSet<int> own = port.StartsInside ? candidate.Graph.Branch(port.P) : null;
                    for (int i = 0; i < pieces.Count; i++)
                    {
                        Seg s = pieces[i];
                        body = body || (own == null || !own.Contains(i)) && port.Body != null && port.Body.Crosses(s.A, s.B);
                        lead = lead || port.LeadBox != null && port.LeadBox.Crosses(s.A, s.B) && !OnLead(port, s);
                    }

                    if (body)
                        candidate.BodiesCrossed++;
                    if (lead)
                        candidate.LeadsCrossed++;
                }
            }

            private static bool OnLead(PortExit port, Seg s)
            {
                return port.D.X != 0 ? s.A.Y == port.P.Y && s.B.Y == port.P.Y : s.A.X == port.P.X && s.B.X == port.P.X;
            }
        }

        // ------------------------------------------------------------------ corridor mode

        private static class CorridorRouter
        {
            /// <summary>Builds the corridor tree, or returns null when it could not (the caller falls back).</summary>
            public static Candidate Run(Vec2 target, List<Vec2> units, PortScene scene, RouteDraftOptions options)
            {
                try
                {
                    return new Router(target, units, scene, options).Run();
                }
                catch (InvalidOperationException)
                {
                    return null;
                }
            }
        }

        private sealed class Router
        {
            private static readonly int[] Dx = { 1, 0, -1, 0 };
            private static readonly int[] Dy = { 0, 1, 0, -1 };
            private const double Eps = 1e-6;

            private readonly Vec2 _target;
            private readonly List<Vec2> _units;
            private readonly RouteDraftOptions _options;
            private readonly Vec2[] _out;
            private readonly Vec2[] _anchor;
            private readonly PortScene _scene; // null: no port has a direction

            // grid
            private double _ox, _oy, _cs;
            private int _nx, _ny;
            private int _ti, _tj; // the cell whose centre is exactly the target
            private double[] _cost;
            private int[] _room;
            private double _boundary, _bend;

            // tree
            private readonly List<Seg> _tree = new List<Seg>();
            private bool[] _isTree;
            private byte[] _deg;
            private bool[] _locked;
            private bool[] _spaced; // closer to a junction than JunctionSpacing: starting a branch here costs SpacingPenalty
            private bool[] _near; // next to a tree cell: running here costs NearPenalty
            private readonly List<int> _treeCells = new List<int>();
            private readonly Dictionary<int, List<int>> _anchorUnits = new Dictionary<int, List<int>>();

            // The power wire (AllowUnitCross): each joined unit's own straight drop (the cell where it meets the rest of
            // its pipe, the direction from there toward the unit, its length in cells), the units already paired with a
            // facing unit, and the T cells of two facing drops, from which the trunk may go on straight to make a cross.
            private int[] _dropJoint;
            private int[] _dropDir;
            private int[] _dropCells;
            private bool[] _paired;
            private bool[] _crossOk;

            // search
            private double[] _dist;
            private int[] _parent;
            private double[] _hk;
            private int[] _hv;
            private int _hn;

            public Router(Vec2 target, List<Vec2> units, PortScene scene, RouteDraftOptions options)
            {
                _target = target;
                _units = units;
                _options = options;
                _scene = scene;
                _out = new Vec2[units.Count];
                _anchor = new Vec2[units.Count];
                for (int i = 0; i < units.Count; i++)
                {
                    _out[i] = scene == null ? new Vec2(0, 0) : scene.Ports[i].D;
                    _anchor[i] = scene == null ? units[i] : scene.Ports[i].Q;
                }
            }

            // The anchor of a port with a direction is the first cell centre at least the lead away from it, so the
            // straight pipe is never shorter than asked for. A lead already shortened by a unit in front is rounded
            // to the nearest cell instead.
            private void SettleAnchors()
            {
                if (_scene == null)
                    return;
                for (int i = 0; i < _units.Count; i++)
                {
                    PortExit port = _scene.Ports[i];
                    if (!port.Directed)
                        continue;
                    double least = port.Lead < _options.PortLead - Eps ? port.Lead - _cs / 2 : port.Lead;
                    for (int k = 0; k < 2 && (CentreOf(CellAt(_anchor[i])) - port.P).Dot(port.D) < least - Eps; k++)
                        _anchor[i] = _anchor[i] + port.D * _cs;
                    _cost[CellAt(port.P)] += _options.BodyPenalty; // no other pipe over the port itself
                }

                foreach (RouteBox box in _scene.Boxes())
                {
                    int ilo = Math.Max(0, (int)Math.Floor((box.MinX - _ox) / _cs) - 1), ihi = Math.Min(_nx - 1, (int)Math.Ceiling((box.MaxX - _ox) / _cs));
                    int jlo = Math.Max(0, (int)Math.Floor((box.MinY - _oy) / _cs) - 1), jhi = Math.Min(_ny - 1, (int)Math.Ceiling((box.MaxY - _oy) / _cs));
                    for (int j = jlo; j <= jhi; j++)
                    {
                        for (int i = ilo; i <= ihi; i++)
                        {
                            if (box.Inside(Centre(i, j)))
                                _cost[j * _nx + i] += _options.BodyPenalty;
                        }
                    }
                }
            }

            // The pipe may not run straight back over its lead: the search walks from the tree to the unit,
            // so it must not arrive at the anchor in the port's own direction.
            // Returns the first unit of the cell that may be reached this way, or -1.
            private int FirstEnding(List<int> units, int dir)
            {
                foreach (int unit in units)
                {
                    if (_out[unit].X * Dx[dir] + _out[unit].Y * Dy[dir] < 0.5)
                        return unit;
                }

                return -1;
            }

            // Centres are anchored on the target so that the target's own cell centre is exactly the target.
            private Vec2 Centre(int i, int j)
            {
                return new Vec2(_target.X + (i - _ti) * _cs, _target.Y + (j - _tj) * _cs);
            }

            private int CellAt(Vec2 p)
            {
                int i = (int)Math.Floor((p.X - _ox) / _cs);
                int j = (int)Math.Floor((p.Y - _oy) / _cs);
                i = Math.Max(0, Math.Min(_nx - 1, i));
                j = Math.Max(0, Math.Min(_ny - 1, j));
                return j * _nx + i;
            }

            private Vec2 CentreOf(int cell)
            {
                return Centre(cell % _nx, cell / _nx);
            }

            // ---- grid

            private void BuildGrid()
            {
                double stub = Math.Max(0, _options.MinStub);
                double loX = _target.X - stub, hiX = _target.X + stub, loY = _target.Y - stub, hiY = _target.Y + stub;
                foreach (Vec2 p in _units)
                {
                    loX = Math.Min(loX, p.X);
                    hiX = Math.Max(hiX, p.X);
                    loY = Math.Min(loY, p.Y);
                    hiY = Math.Max(hiY, p.Y);
                }

                foreach (Vec2 p in _anchor)
                {
                    loX = Math.Min(loX, p.X);
                    hiX = Math.Max(hiX, p.X);
                    loY = Math.Min(loY, p.Y);
                    hiY = Math.Max(hiY, p.Y);
                }

                double margin = Math.Max(0, _options.Margin);
                double cs = Math.Max(20, _options.CellSize);
                double w = hiX - loX + 2 * margin, h = hiY - loY + 2 * margin;
                int maxCells = Math.Max(1000, _options.MaxCells);
                while (Math.Ceiling(w / cs) * Math.Ceiling(h / cs) > maxCells)
                    cs *= 1.25;

                _cs = cs;
                double rawX = loX - margin, rawY = loY - margin;
                _ti = (int)Math.Ceiling((_target.X - rawX) / cs);
                _tj = (int)Math.Ceiling((_target.Y - rawY) / cs);
                _ox = _target.X - (_ti + 0.5) * cs;
                _oy = _target.Y - (_tj + 0.5) * cs;
                _nx = (int)Math.Ceiling((hiX + margin - _ox) / cs) + 1;
                _ny = (int)Math.Ceiling((hiY + margin - _oy) / cs) + 1;
                int cells = _nx * _ny;
                _boundary = _options.BoundaryPenalty;
                _bend = _options.BendPenalty;

                _cost = new double[cells];
                _room = new int[cells];
                for (int c = 0; c < cells; c++)
                {
                    _cost[c] = _options.OutsidePenalty;
                    _room[c] = -1;
                }

                // Normal rooms first, then shafts, then corridors: later ones win where rooms overlap.
                IList<RouteRoom> rooms = _options.Rooms;
                for (int pass = 0; pass < 3; pass++)
                {
                    for (int k = 0; k < rooms.Count; k++)
                    {
                        RouteRoom room = rooms[k];
                        int kind = room.Corridor ? 2 : (room.Shaft ? 1 : 0);
                        if (kind != pass)
                            continue;
                        Rasterize(room, k, kind == 0 ? _options.RoomPenalty : 1.0);
                    }
                }

                _isTree = new bool[cells];
                _deg = new byte[cells];
                _locked = new bool[cells];
                _spaced = new bool[cells];
                _near = new bool[cells];
                if (_options.AllowUnitCross)
                {
                    _crossOk = new bool[cells];
                    _dropJoint = new int[_units.Count];
                    _dropDir = new int[_units.Count];
                    _dropCells = new int[_units.Count];
                    _paired = new bool[_units.Count];
                    for (int u = 0; u < _units.Count; u++)
                        _dropJoint[u] = -1;
                }

                _dist = new double[cells * 4];
                _parent = new int[cells * 4];
                _hk = new double[1024];
                _hv = new int[1024];
            }

            private void Rasterize(RouteRoom room, int index, double cost)
            {
                List<Vec2> ring = room.Ring;
                int n = ring.Count;
                if (n < 3)
                    return;
                double minY = double.MaxValue, maxY = double.MinValue, minX = double.MaxValue, maxX = double.MinValue;
                foreach (Vec2 p in ring)
                {
                    minY = Math.Min(minY, p.Y);
                    maxY = Math.Max(maxY, p.Y);
                    minX = Math.Min(minX, p.X);
                    maxX = Math.Max(maxX, p.X);
                }

                int jlo = Math.Max(0, (int)Math.Ceiling((minY - _oy) / _cs - 0.5));
                int jhi = Math.Min(_ny - 1, (int)Math.Floor((maxY - _oy) / _cs - 0.5));
                if (maxX < _ox || minX > _ox + _nx * _cs)
                    return;
                List<double> xs = new List<double>();
                for (int j = jlo; j <= jhi; j++)
                {
                    double y = _oy + (j + 0.5) * _cs;
                    xs.Clear();
                    for (int e = 0; e < n; e++)
                    {
                        Vec2 a = ring[e], b = ring[(e + 1) % n];
                        if ((a.Y <= y) != (b.Y <= y))
                            xs.Add(a.X + (y - a.Y) * (b.X - a.X) / (b.Y - a.Y));
                    }

                    xs.Sort();
                    for (int k = 0; k + 1 < xs.Count; k += 2)
                    {
                        int ilo = Math.Max(0, (int)Math.Ceiling((xs[k] - _ox) / _cs - 0.5));
                        int ihi = Math.Min(_nx - 1, (int)Math.Floor((xs[k + 1] - _ox) / _cs - 0.5));
                        for (int i = ilo; i <= ihi; i++)
                        {
                            _cost[j * _nx + i] = cost;
                            _room[j * _nx + i] = index;
                        }
                    }
                }
            }

            // ---- main

            public Candidate Run()
            {
                BuildGrid();
                SettleAnchors();
                double stub = Math.Max(0, _options.MinStub);

                // The root: a straight stub from the target, then the tree's first cell.
                // Its length is rounded up to whole cells so that its end is a cell centre (stub >= MinStub).
                List<Vec2> root = new List<Vec2> { _target };
                double rootLength = 0;
                if (stub > 0)
                {
                    int cellsLong = (int)Math.Ceiling(stub / _cs - 1e-9);
                    Vec2 rootDir = ChooseRootDirection(cellsLong * _cs);
                    root.Add(Centre(_ti + (int)rootDir.X * cellsLong, _tj + (int)rootDir.Y * cellsLong));
                    rootLength = cellsLong * _cs;
                }

                AddToTree(root, rootLength);

                List<int> remaining = new List<int>();
                for (int i = 0; i < _units.Count; i++)
                {
                    remaining.Add(i);
                    int cell = CellAt(_anchor[i]);
                    List<int> list;
                    if (!_anchorUnits.TryGetValue(cell, out list))
                    {
                        list = new List<int>();
                        _anchorUnits[cell] = list;
                    }

                    list.Add(i);
                }

                while (remaining.Count > 0)
                {
                    // Units whose anchor cell already belongs to the tree join it directly.
                    int direct = -1;
                    foreach (int u in remaining)
                    {
                        int anchorCell = CellAt(_anchor[u]);
                        if (_isTree[anchorCell] && _deg[anchorCell] < (_scene != null && _scene.Ports[u].Directed ? 3 : 250))
                        {
                            direct = u;
                            break;
                        }
                    }

                    int unit;
                    List<Vec2> cells;
                    int partner = -1;
                    if (direct >= 0)
                    {
                        unit = direct;
                        cells = new List<Vec2> { CentreOf(CellAt(_anchor[unit])) };
                    }
                    else if (_crossOk != null && FacingJoin(remaining, out unit, out partner, out cells))
                    {
                    }
                    else if (!Search(out unit, out cells))
                    {
                        _fallbacks++;
                        FallbackAttach(remaining);
                        continue;
                    }

                    Attach(unit, cells);
                    remaining.Remove(unit);
                    RemoveAnchor(unit);
                    if (partner >= 0)
                        SettlePair(partner, unit);
                }

                List<Seg> segments = new List<Seg>(_tree);
                segments.Add(new Seg(_target, _target));
                foreach (Vec2 u in _units)
                    segments.Add(new Seg(u, u));

                Candidate candidate = MakeCandidate("corridor", segments, _target, _units);
                if (candidate == null)
                    return null;
                if (_scene != null)
                    candidate = StraightenLeads(candidate);
                candidate.CellSize = _cs;
                if (_fallbacks > 0)
                    candidate.Notes.Add(_fallbacks + " unit(s) could not be reached over the grid and were joined by a plain L-shaped pipe.");
                AddNotes(candidate, stub);
                return candidate;
            }

            private void RemoveAnchor(int unit)
            {
                int cell = CellAt(_anchor[unit]);
                List<int> list;
                if (_anchorUnits.TryGetValue(cell, out list))
                {
                    list.Remove(unit);
                    if (list.Count == 0)
                        _anchorUnits.Remove(cell);
                }
            }

            private Vec2 ChooseRootDirection(double stub)
            {
                Vec2[] dirs = { new Vec2(1, 0), new Vec2(0, 1), new Vec2(-1, 0), new Vec2(0, -1) };
                Vec2 centroid = _units.Count > 0 ? RouteDraftCore.Centroid(_units) : _target;
                int home = CellAt(_target);
                Vec2 best = dirs[0];
                double bestScore = double.MaxValue;
                foreach (Vec2 d in dirs)
                {
                    Vec2 r = _target + d * stub;
                    int cell = CellAt(r);
                    if (r.X < _ox || r.Y < _oy || r.X > _ox + _nx * _cs || r.Y > _oy + _ny * _cs)
                        continue;
                    double score = _cost[cell] + (_room[cell] != _room[home] ? _boundary : 0)
                        + (Math.Abs(r.X - centroid.X) + Math.Abs(r.Y - centroid.Y)) / _cs * 0.01;
                    if (score < bestScore - 1e-9)
                    {
                        bestScore = score;
                        best = d;
                    }
                }

                return best;
            }

            // ---- polylines

            // P, the lead point Q = P + dir * lead, then an L to the cell centre C.
            private static List<Vec2> BuildLead(Vec2 p, Vec2 dir, double lead, Vec2 c, bool horizontalFirst)
            {
                List<Vec2> pts = new List<Vec2> { p };
                Vec2 q = p;
                if ((dir.X != 0 || dir.Y != 0) && lead > 0)
                {
                    // The lead ends on the cell centre's row (or column) when that keeps at least half of it,
                    // so that no small jog is needed to reach the cell.
                    double along = (c - p).Dot(dir);
                    q = p + dir * (along >= 0.5 * lead ? along : lead);
                    if (along >= 0.5 * lead)
                        q = dir.X != 0 ? new Vec2(c.X, p.Y) : new Vec2(p.X, c.Y);
                    pts.Add(q);
                }

                Vec2 k = horizontalFirst ? new Vec2(c.X, q.Y) : new Vec2(q.X, c.Y);
                pts.Add(k);
                pts.Add(c);
                return Normalize(pts);
            }

            // Removes the short jogs (a short piece between two parallel runs) that the snap to cell centres
            // leaves, by sliding the run next to it onto the other's line. The first and the last point stay.
            private List<Vec2> RemoveJogs(List<Vec2> pts)
            {
                double limit = 0.55 * _cs;
                List<Vec2> r = new List<Vec2>(pts);
                for (int round = 0; round < 40; round++)
                {
                    bool changed = false;
                    for (int i = 0; i + 3 < r.Count; i++)
                    {
                        Vec2 a = r[i], b = r[i + 1], c = r[i + 2], d = r[i + 3];
                        double bc = b.DistanceTo(c);
                        if (bc > limit)
                            continue;
                        Vec2 shift = c - b;
                        if (i > 0)
                            r[i] = a + shift;
                        else if (i + 3 < r.Count - 1)
                            r[i + 3] = d - shift;
                        else
                            continue;
                        r = Normalize(r);
                        changed = true;
                        break;
                    }

                    if (!changed)
                        break;
                }

                return r;
            }

            private static bool SelfTouch(List<Vec2> pts)
            {
                for (int i = 0; i + 1 < pts.Count; i++)
                {
                    for (int j = i + 2; j + 1 < pts.Count; j++)
                    {
                        if (Math.Max(Math.Min(pts[i].X, pts[i + 1].X), Math.Min(pts[j].X, pts[j + 1].X))
                            <= Math.Min(Math.Max(pts[i].X, pts[i + 1].X), Math.Max(pts[j].X, pts[j + 1].X))
                            && Math.Max(Math.Min(pts[i].Y, pts[i + 1].Y), Math.Min(pts[j].Y, pts[j + 1].Y))
                            <= Math.Min(Math.Max(pts[i].Y, pts[i + 1].Y), Math.Max(pts[j].Y, pts[j + 1].Y)))
                            return true;
                    }
                }

                return false;
            }

            // Drops repeated points and collinear vertices, and folds back-and-forth runs.
            private static List<Vec2> Normalize(List<Vec2> pts)
            {
                List<Vec2> r = new List<Vec2>(pts);
                bool changed = true;
                while (changed)
                {
                    changed = false;
                    for (int i = 1; i < r.Count; i++)
                    {
                        if (r[i].X == r[i - 1].X && r[i].Y == r[i - 1].Y)
                        {
                            r.RemoveAt(i);
                            changed = true;
                            break;
                        }
                    }

                    if (changed)
                        continue;
                    for (int i = 1; i + 1 < r.Count; i++)
                    {
                        Vec2 a = r[i - 1], b = r[i], c = r[i + 1];
                        if ((a.X == b.X && b.X == c.X) || (a.Y == b.Y && b.Y == c.Y))
                        {
                            r.RemoveAt(i);
                            changed = true;
                            break;
                        }
                    }
                }

                return r;
            }

            // ---- attaching a unit

            private void Attach(int unit, List<Vec2> cells)
            {
                Vec2 p = _units[unit];
                Vec2 dir = _out[unit];
                double lead = _scene == null ? 0 : _scene.Ports[unit].Lead;
                Vec2 c = cells[0];

                List<Vec2> pts = null;
                for (int option = 0; option < 2 && pts == null; option++)
                {
                    List<Vec2> candidate = BuildLead(p, dir, lead, c, option == 0);
                    for (int k = 1; k < cells.Count; k++)
                        candidate.Add(cells[k]);
                    candidate = Normalize(candidate);
                    List<Vec2> smooth = RemoveJogs(candidate);
                    if (!SelfTouch(smooth))
                        candidate = smooth;
                    if (!SelfTouch(candidate) || option == 1)
                        pts = candidate;
                }

                List<Vec2> path = Truncate(pts);
                AddToTree(path, 0);
                if (_dropJoint != null)
                    RecordDrop(unit, path);
            }

            // ---- facing units of the power wire (user decision 13-14/12)

            // The unit's own straight drop: the first piece of its pipe that ends on a cell centre and is at least two cells
            // long (one is enough for the last piece), past the stub and jog the snap to the grid makes next to the unit.
            private void RecordDrop(int unit, List<Vec2> path)
            {
                for (int i = 0; i + 1 < path.Count; i++)
                {
                    int joint = ExactCell(path[i + 1]);
                    int dir = DirectionOf(path[i] - path[i + 1]);
                    int cellsLong = (int)Math.Floor(path[i].DistanceTo(path[i + 1]) / _cs + Eps);
                    if (joint < 0 || dir < 0 || cellsLong < 1 || cellsLong < 2 && i + 2 < path.Count)
                        continue;
                    _dropJoint[unit] = joint;
                    _dropDir[unit] = dir;
                    _dropCells[unit] = cellsLong;
                    return;
                }
            }

            private static int DirectionOf(Vec2 v)
            {
                if (v.Y == 0 && v.X != 0)
                    return v.X > 0 ? 0 : 2;
                if (v.X == 0 && v.Y != 0)
                    return v.Y > 0 ? 1 : 3;
                return -1;
            }

            // The cells of a joined unit's drop past its joint, or null when another pipe has joined it since.
            private List<int> OwnDrop(int unit)
            {
                int joint = _dropJoint[unit], dir = _dropDir[unit];
                List<int> cells = new List<int>();
                int i = joint % _nx, j = joint / _nx;
                for (int k = 1; k <= _dropCells[unit]; k++)
                {
                    int ni = i + Dx[dir] * k, nj = j + Dy[dir] * k;
                    if (ni < 0 || nj < 0 || ni >= _nx || nj >= _ny)
                        return null;
                    int cell = nj * _nx + ni;
                    if (!_isTree[cell] || _deg[cell] > 2)
                        return null;
                    cells.Add(cell);
                }

                return cells;
            }

            /// <summary>
            /// A remaining unit that faces a joined one across the tree (opposite side of its drop's joint, at most
            /// CrossToleranceMm apart along the trunk) is joined straight to that joint: the trunk then runs on through it
            /// (<see cref="_crossOk"/>) and the two drops make a cross that RouteDraftCore.AlignFacingPairs straightens.
            /// The closest pair wins; none when every such path meets the tree or the drop is shared.
            /// </summary>
            private bool FacingJoin(List<int> remaining, out int unit, out int partner, out List<Vec2> cells)
            {
                unit = -1;
                partner = -1;
                cells = null;
                double tolerance = _options.CrossToleranceMm;
                if (double.IsNaN(tolerance) || tolerance < 0)
                    return false;
                double bestApart = double.MaxValue;
                foreach (int u in remaining)
                {
                    if (_out[u].X != 0 || _out[u].Y != 0)
                        continue;
                    int anchor = CellAt(_anchor[u]);
                    if (_isTree[anchor])
                        continue;
                    int ui = anchor % _nx, uj = anchor / _nx;
                    for (int a = 0; a < _units.Count; a++)
                    {
                        int joint = a == u || _paired[a] ? -1 : _dropJoint[a];
                        if (joint < 0 || _locked[joint] || _deg[joint] > 3)
                            continue;
                        int d = _dropDir[a];
                        bool acrossX = Dx[d] == 0; // a vertical drop: the trunk runs along x
                        double apart = Math.Abs(acrossX ? _units[u].X - _units[a].X : _units[u].Y - _units[a].Y);
                        if (apart > tolerance + Eps || apart >= bestApart)
                            continue;
                        int ji = joint % _nx, jj = joint / _nx;
                        int depth = -(ui - ji) * Dx[d] - (uj - jj) * Dy[d];
                        int lateral = acrossX ? ui - ji : uj - jj;
                        if (depth < 1 || Math.Abs(lateral) * _cs > tolerance + _cs + Eps || OwnDrop(a) == null)
                            continue;

                        // Straight on from the joint away from the drop, then aside onto the unit's cell.
                        List<Vec2> path = new List<Vec2>();
                        bool free = true;
                        int ci = ji, cj = jj;
                        for (int k = 0; k < depth + Math.Abs(lateral) && free; k++)
                        {
                            if (k < depth)
                            {
                                ci -= Dx[d];
                                cj -= Dy[d];
                            }
                            else if (acrossX)
                            {
                                ci += Math.Sign(lateral);
                            }
                            else
                            {
                                cj += Math.Sign(lateral);
                            }

                            free = ci >= 0 && cj >= 0 && ci < _nx && cj < _ny && !_isTree[cj * _nx + ci];
                            path.Add(Centre(ci, cj));
                        }

                        if (!free)
                            continue;
                        path.Reverse();
                        path.Add(CentreOf(joint));
                        bestApart = apart;
                        unit = u;
                        partner = a;
                        cells = path;
                    }
                }

                return unit >= 0;
            }

            // After the facing unit joined: both drops take no other pipe, and a T of the two lets the trunk run on through it.
            private void SettlePair(int a, int b)
            {
                _paired[a] = true;
                _paired[b] = true;
                int joint = _dropJoint[a];
                if (_deg[joint] == 3)
                    _crossOk[joint] = true;
                foreach (int unit in new[] { a, b })
                {
                    List<int> drop = _dropJoint[unit] == joint ? OwnDrop(unit) : null;
                    if (drop == null)
                        continue;
                    foreach (int cell in drop)
                        _locked[cell] = true;
                }
            }

            // Takes out the kinks (at most half a cell) where a pipe that runs straight on from its port steps onto the
            // grid, by moving the run after the kink onto the port's line. Done on the finished tree, because a run off
            // the grid takes no branches; a move that would touch another pipe is left out.
            private Candidate StraightenLeads(Candidate candidate)
            {
                foreach (PortExit port in _scene.Ports)
                {
                    if (!port.Directed)
                        continue;
                    List<List<Vec2>> lines = candidate.Graph.ToPolylines(_target, _units);
                    foreach (List<Vec2> line in lines)
                    {
                        if (line[line.Count - 1].X == port.P.X && line[line.Count - 1].Y == port.P.Y)
                            line.Reverse();
                        if (line[0].X != port.P.X || line[0].Y != port.P.Y)
                            continue;
                        if (line.Count < 5 || line[1].DistanceTo(line[2]) > 0.55 * _cs || (line[1] - line[0]).Dot(port.D) <= 0
                            || (line[3] - line[2]).Dot(port.D) <= 0)
                            break;
                        line[3] = port.D.X != 0 ? new Vec2(line[3].X, port.P.Y) : new Vec2(port.P.X, line[3].Y);
                        line.RemoveRange(1, 2);

                        List<Seg> moved = new List<Seg>();
                        foreach (List<Vec2> l in lines)
                        {
                            for (int i = 0; i + 1 < l.Count; i++)
                                moved.Add(new Seg(l[i], l[i + 1]));
                        }

                        Candidate straight = MakeCandidate(candidate.Name, moved, _target, _units);
                        if (straight != null && straight.RootDegree == candidate.RootDegree && straight.NonLeafUnits == candidate.NonLeafUnits
                            && straight.CrossJunctions == candidate.CrossJunctions
                            && straight.Graph.ToPolylines(_target, _units).Count == lines.Count)
                            candidate = straight;
                        break;
                    }
                }

                return candidate;
            }

            private void AddToTree(List<Vec2> pts, double skipRadius)
            {
                if (pts.Count == 1 && _treeCells.Count == 0)
                {
                    AddTreeCell(CellAt(pts[0]), 0); // a root without a stub: the target cell itself
                    return;
                }

                if (pts.Count < 2)
                    return;
                for (int i = 0; i + 1 < pts.Count; i++)
                    _tree.Add(new Seg(pts[i], pts[i + 1]));
                Mark(pts, skipRadius);
                for (int i = 0; i + 1 < pts.Count; i++)
                    BlockSegment(pts[i], pts[i + 1]);

                // A new T junction: keep further junctions the refnet spacing away along the pipes.
                int end = ExactCell(pts[pts.Count - 1]);
                if (end >= 0 && _isTree[end] && _deg[end] == 3)
                    SpaceOut(end);
            }

            // Cuts the polyline at its first contact with the tree, walking from its first point.
            private List<Vec2> Truncate(List<Vec2> pts)
            {
                List<Vec2> result = new List<Vec2> { pts[0] };
                for (int i = 0; i + 1 < pts.Count; i++)
                {
                    Vec2 a = pts[i], b = pts[i + 1];
                    bool horizontal = a.Y == b.Y;
                    double a0 = horizontal ? a.X : a.Y;
                    double best = double.MaxValue;
                    bool hit = false;
                    foreach (Seg s in _tree)
                    {
                        double coord;
                        if (!ContactCoord(a, b, s, out coord))
                            continue;
                        double d = Math.Abs(coord - a0);
                        if (d < best)
                        {
                            best = d;
                            hit = true;
                            _hitCoord = coord;
                        }
                    }

                    if (hit)
                    {
                        Vec2 h = horizontal ? new Vec2(_hitCoord, a.Y) : new Vec2(a.X, _hitCoord);
                        if (h.X != result[result.Count - 1].X || h.Y != result[result.Count - 1].Y)
                            result.Add(h);
                        return result;
                    }

                    result.Add(b);
                }

                return result;
            }

            private double _hitCoord;
            private int _fallbacks;

            // The coordinate (along a -> b) of the contact of segment a-b with s nearest to a, excluding a itself.
            private static bool ContactCoord(Vec2 a, Vec2 b, Seg s, out double coord)
            {
                coord = 0;
                bool horizontal = a.Y == b.Y;
                double a0 = horizontal ? a.X : a.Y;
                double b0 = horizontal ? b.X : b.Y;
                double lo = Math.Min(a0, b0), hi = Math.Max(a0, b0);
                bool forward = b0 >= a0;
                double perp = horizontal ? a.Y : a.X;
                bool sHorizontal = s.A.Y == s.B.Y;
                if (sHorizontal == horizontal)
                {
                    double sp = horizontal ? s.A.Y : s.A.X;
                    if (sp != perp)
                        return false;
                    double t1 = horizontal ? Math.Min(s.A.X, s.B.X) : Math.Min(s.A.Y, s.B.Y);
                    double t2 = horizontal ? Math.Max(s.A.X, s.B.X) : Math.Max(s.A.Y, s.B.Y);
                    double ol = Math.Max(lo, t1), oh = Math.Min(hi, t2);
                    if (ol > oh)
                        return false;
                    coord = forward ? ol : oh;
                }
                else
                {
                    double along = horizontal ? s.A.X : s.A.Y;
                    double sLo = horizontal ? Math.Min(s.A.Y, s.B.Y) : Math.Min(s.A.X, s.B.X);
                    double sHi = horizontal ? Math.Max(s.A.Y, s.B.Y) : Math.Max(s.A.X, s.B.X);
                    if (along < lo || along > hi || perp < sLo || perp > sHi)
                        return false;
                    coord = along;
                }

                return coord != a0;
            }

            // ---- tree cells

            private int ExactCell(Vec2 p)
            {
                int i = (int)Math.Round((p.X - _ox) / _cs - 0.5);
                int j = (int)Math.Round((p.Y - _oy) / _cs - 0.5);
                if (i < 0 || j < 0 || i >= _nx || j >= _ny)
                    return -1;
                Vec2 c = Centre(i, j);
                return Math.Abs(c.X - p.X) <= Eps && Math.Abs(c.Y - p.Y) <= Eps ? j * _nx + i : -1;
            }

            private void SpaceOut(int junction)
            {
                double spacing = _options.JunctionSpacing;
                if (spacing <= _cs)
                    return;
                int ci = junction % _nx, cj = junction / _nx;
                int r = (int)Math.Ceiling(spacing / _cs);
                for (int dj = -r; dj <= r; dj++)
                {
                    for (int di = -r; di <= r; di++)
                    {
                        int i = ci + di, j = cj + dj;
                        if (i < 0 || j < 0 || i >= _nx || j >= _ny)
                            continue;
                        if ((Math.Abs(di) + Math.Abs(dj)) * _cs >= spacing - Eps)
                            continue;
                        int n = j * _nx + i;
                        if (_isTree[n] && _deg[n] < 250 && n != junction)
                            _spaced[n] = true;
                    }
                }
            }

            // A cell the tree passes through without a pipe node on its centre line: nothing may cross or join it.
            private void BlockCell(int cell)
            {
                if (_isTree[cell])
                    return;
                _isTree[cell] = true;
                _treeCells.Add(cell);
                _deg[cell] = 250;
                MarkNear(cell);
            }

            private void MarkNear(int cell)
            {
                int i = cell % _nx, j = cell / _nx;
                for (int d = 0; d < 4; d++)
                {
                    int ni = i + Dx[d], nj = j + Dy[d];
                    if (ni >= 0 && nj >= 0 && ni < _nx && nj < _ny)
                        _near[nj * _nx + ni] = true;
                }
            }

            private void BlockSegment(Vec2 a, Vec2 b)
            {
                bool horizontal = a.Y == b.Y;
                if (!horizontal && a.X != b.X)
                    return;
                double fixedCoord = horizontal ? a.Y : a.X;
                double fixedOrigin = horizontal ? _oy : _ox;
                int fixedLimit = horizontal ? _ny : _nx;
                double lo = horizontal ? Math.Min(a.X, b.X) : Math.Min(a.Y, b.Y);
                double hi = horizontal ? Math.Max(a.X, b.X) : Math.Max(a.Y, b.Y);
                double origin = horizontal ? _ox : _oy;
                int limit = horizontal ? _nx : _ny;
                int f0 = (int)Math.Floor((fixedCoord - fixedOrigin) / _cs - 1e-9);
                int f1 = (int)Math.Floor((fixedCoord - fixedOrigin) / _cs + 1e-9);
                int t0 = (int)Math.Floor((lo - origin) / _cs + 1e-9);
                int t1 = (int)Math.Floor((hi - origin) / _cs - 1e-9);
                if (t1 < t0)
                    t1 = t0;
                for (int f = f0; f <= f1; f++)
                {
                    if (f < 0 || f >= fixedLimit)
                        continue;
                    for (int t = Math.Max(0, t0); t <= Math.Min(limit - 1, t1); t++)
                        BlockCell(horizontal ? f * _nx + t : t * _nx + f);
                }
            }

            private void AddTreeCell(int cell, int amount)
            {
                if (!_isTree[cell])
                {
                    _isTree[cell] = true;
                    _treeCells.Add(cell);
                    MarkNear(cell);
                }

                _deg[cell] = (byte)Math.Min(250, _deg[cell] + amount);
            }

            // Registers the grid cells whose centres lie on the polyline, with their number of pipes.
            private void Mark(List<Vec2> pts, double skipRadius)
            {
                Vec2 start = pts[0];
                int lockCell = ExactCell(start);
                if (lockCell >= 0)
                    _locked[lockCell] = true;

                for (int k = 0; k + 1 < pts.Count; k++)
                {
                    Vec2 a = pts[k], b = pts[k + 1];
                    bool horizontal = a.Y == b.Y;
                    if (!horizontal && a.X != b.X)
                        continue;
                    double fixedCoord = horizontal ? a.Y : a.X;
                    double fixedOrigin = horizontal ? _oy : _ox;
                    double f = (fixedCoord - fixedOrigin) / _cs - 0.5;
                    int fixedIndex = (int)Math.Round(f);
                    if (Math.Abs(f - fixedIndex) * _cs > Eps)
                        continue;
                    int fixedLimit = horizontal ? _ny : _nx;
                    if (fixedIndex < 0 || fixedIndex >= fixedLimit)
                        continue;

                    double lo = horizontal ? Math.Min(a.X, b.X) : Math.Min(a.Y, b.Y);
                    double hi = horizontal ? Math.Max(a.X, b.X) : Math.Max(a.Y, b.Y);
                    double origin = horizontal ? _ox : _oy;
                    int limit = horizontal ? _nx : _ny;
                    int from = Math.Max(0, (int)Math.Ceiling((lo - origin) / _cs - 0.5 - Eps / _cs));
                    int to = Math.Min(limit - 1, (int)Math.Floor((hi - origin) / _cs - 0.5 + Eps / _cs));
                    for (int t = from; t <= to; t++)
                    {
                        int i = horizontal ? t : fixedIndex;
                        int j = horizontal ? fixedIndex : t;
                        Vec2 centre = Centre(i, j);
                        if (skipRadius > 0 && k == 0 && centre.DistanceTo(start) < skipRadius - Eps
                            && centre.DistanceTo(pts[pts.Count - 1]) > Eps)
                        {
                            BlockCell(j * _nx + i); // inside the straight stub: no branch may start here
                            continue;
                        }

                        double along = horizontal ? centre.X : centre.Y;
                        double a0 = horizontal ? a.X : a.Y;
                        double b0 = horizontal ? b.X : b.Y;
                        bool atEnd = Math.Abs(along - a0) <= Eps || Math.Abs(along - b0) <= Eps;
                        AddTreeCell(j * _nx + i, atEnd ? 1 : 2);
                    }
                }
            }

            // ---- search

            private void HeapPush(double key, int value)
            {
                if (_hn == _hk.Length)
                {
                    Array.Resize(ref _hk, _hn * 2);
                    Array.Resize(ref _hv, _hn * 2);
                }

                int i = _hn++;
                while (i > 0)
                {
                    int parent = (i - 1) / 2;
                    if (_hk[parent] <= key)
                        break;
                    _hk[i] = _hk[parent];
                    _hv[i] = _hv[parent];
                    i = parent;
                }

                _hk[i] = key;
                _hv[i] = value;
            }

            private bool HeapPop(out double key, out int value)
            {
                key = 0;
                value = 0;
                if (_hn == 0)
                    return false;
                key = _hk[0];
                value = _hv[0];
                _hn--;
                if (_hn > 0)
                {
                    double lastKey = _hk[_hn];
                    int lastValue = _hv[_hn];
                    int i = 0;
                    while (true)
                    {
                        int child = 2 * i + 1;
                        if (child >= _hn)
                            break;
                        if (child + 1 < _hn && _hk[child + 1] < _hk[child])
                            child++;
                        if (_hk[child] >= lastKey)
                            break;
                        _hk[i] = _hk[child];
                        _hv[i] = _hv[child];
                        i = child;
                    }

                    _hk[i] = lastKey;
                    _hv[i] = lastValue;
                }

                return true;
            }

            // Multi-source Dijkstra from the tree to the cheapest remaining unit anchor cell.
            private bool Search(out int unit, out List<Vec2> cells)
            {
                unit = -1;
                cells = null;
                for (int s = 0; s < _dist.Length; s++)
                    _dist[s] = double.MaxValue;
                _hn = 0;

                int sources = 0;
                foreach (int cell in _treeCells)
                {
                    bool crossOk = _crossOk != null && _crossOk[cell] && _deg[cell] == 3; // the trunk runs on between two facing units
                    if (_locked[cell] || _deg[cell] > 2 && !crossOk)
                        continue;
                    sources++;
                    double start = _spaced[cell] && !crossOk ? _options.SpacingPenalty : 0;
                    for (int d = 0; d < 4; d++)
                    {
                        int state = cell * 4 + d;
                        _dist[state] = start;
                        _parent[state] = -1;
                        HeapPush(start, state);
                    }
                }

                if (sources == 0)
                    return false;

                double key;
                int popped;
                while (HeapPop(out key, out popped))
                {
                    if (key > _dist[popped])
                        continue;
                    int cell = popped >> 2;
                    int dir = popped & 3;
                    List<int> here;
                    int found = !_isTree[cell] && _anchorUnits.TryGetValue(cell, out here) ? FirstEnding(here, dir) : -1;
                    if (found >= 0)
                    {
                        unit = found;
                        cells = new List<Vec2>();
                        int s = popped;
                        int previous = -1;
                        while (s >= 0)
                        {
                            int c = s >> 2;
                            if (c != previous)
                                cells.Add(CentreOf(c));
                            previous = c;
                            s = _parent[s];
                        }

                        return true;
                    }

                    int ci = cell % _nx, cj = cell / _nx;
                    for (int nd = 0; nd < 4; nd++)
                    {
                        if (nd == (dir ^ 2))
                            continue;
                        int ni = ci + Dx[nd], nj = cj + Dy[nd];
                        if (ni < 0 || nj < 0 || ni >= _nx || nj >= _ny)
                            continue;
                        int next = nj * _nx + ni;
                        if (_isTree[next])
                            continue;
                        double step = _cost[next] + (_room[next] != _room[cell] ? _boundary : 0) + (nd != dir ? _bend : 0)
                            + (_near[next] ? _options.NearPenalty : 0);
                        double total = key + step;
                        int nstate = next * 4 + nd;
                        if (total < _dist[nstate])
                        {
                            _dist[nstate] = total;
                            _parent[nstate] = popped;
                            HeapPush(total, nstate);
                        }
                    }
                }

                return false;
            }

            // Last resort when the grid search finds nothing: the rectilinear Prim step to the nearest unit.
            private void FallbackAttach(List<int> remaining)
            {
                int pick = remaining[0];
                double pickDistance = double.MaxValue;
                Vec2 pickPoint = _target;
                foreach (int u in remaining)
                {
                    Vec2 at;
                    double d = NearestOnTree(_units[u], _target, _tree, out at);
                    if (d < pickDistance)
                    {
                        pickDistance = d;
                        pick = u;
                        pickPoint = at;
                    }
                }

                Vec2 unit = _units[pick];
                remaining.Remove(pick);
                RemoveAnchor(pick);
                if (pickDistance <= 0)
                    return;
                if (_scene != null)
                {
                    AddToTree(_scene.BestPath(pick, _target, _tree, _tree), 0);
                    return;
                }

                List<Vec2> first = TruncatedPath(unit, new Vec2(pickPoint.X, unit.Y), pickPoint, _tree);
                List<Vec2> second = TruncatedPath(unit, new Vec2(unit.X, pickPoint.Y), pickPoint, _tree);
                List<Vec2> chosen = PathLength(second) < PathLength(first) - 1e-9 ? second : first;
                AddToTree(chosen, 0);
            }

            // ---- notes

            private void AddNotes(Candidate candidate, double stub)
            {
                List<List<Vec2>> lines = candidate.Graph.ToPolylines(_target, _units);
                Dictionary<Tuple<double, double>, int> count = new Dictionary<Tuple<double, double>, int>();
                foreach (List<Vec2> line in lines)
                {
                    Bump(count, line[0]);
                    Bump(count, line[line.Count - 1]);
                }

                int tight = 0;
                foreach (List<Vec2> line in lines)
                {
                    Vec2 a = line[0], b = line[line.Count - 1];
                    double length = PathLength(line);
                    bool aJunction = count[Key(a)] >= 3, bJunction = count[Key(b)] >= 3;
                    if (aJunction && bJunction && length < _options.JunctionSpacing - 1e-6)
                        tight++;
                    bool atTarget = Same(a, _target) || Same(b, _target);
                    if (atTarget && stub > 0 && (aJunction || bJunction) && length < stub - 1e-6)
                        candidate.Notes.Add(string.Format(CultureInfo.InvariantCulture,
                            "Only {0:0} mm of straight pipe at the target before the first branch (wanted {1:0} mm).", length, stub));
                }

                if (tight > 0)
                    candidate.Notes.Add(tight + " pipe piece(s) between two junctions are shorter than "
                        + _options.JunctionSpacing.ToString("0", CultureInfo.InvariantCulture)
                        + " mm; the cleaner's refnet spacing may need them moved.");
            }

            private static void Bump(Dictionary<Tuple<double, double>, int> count, Vec2 p)
            {
                int n;
                count.TryGetValue(Key(p), out n);
                count[Key(p)] = n + 1;
            }
        }

        // ------------------------------------------------------------------ graph

        private struct Seg
        {
            public readonly Vec2 A;
            public readonly Vec2 B;

            public Seg(Vec2 a, Vec2 b)
            {
                A = a;
                B = b;
            }
        }

        private static Tuple<double, double> Key(Vec2 p)
        {
            return Tuple.Create(p.X + 0.0, p.Y + 0.0);
        }

        // A tree of axis-aligned edges: overlapping and duplicate pieces merged, split at every endpoint.
        private sealed class Graph
        {
            private readonly Dictionary<Tuple<double, double>, int> _index = new Dictionary<Tuple<double, double>, int>();
            private readonly List<Vec2> _nodes = new List<Vec2>();
            private readonly List<int[]> _edges = new List<int[]>();
            private readonly List<List<int>> _adjacent = new List<List<int>>();

            public double TotalLength;
            public bool IsTree;

            public static Graph Build(List<Seg> segments)
            {
                // Distinct endpoints.
                List<Vec2> points = new List<Vec2>();
                HashSet<Tuple<double, double>> seen = new HashSet<Tuple<double, double>>();
                foreach (Seg s in segments)
                {
                    if (seen.Add(Key(s.A)))
                        points.Add(s.A);
                    if (seen.Add(Key(s.B)))
                        points.Add(s.B);
                }

                Graph graph = new Graph();
                HashSet<Tuple<int, int>> edgeSet = new HashSet<Tuple<int, int>>();
                foreach (Vec2 p in points)
                    graph.NodeOf(p);

                foreach (Seg s in segments)
                {
                    bool horizontal = s.A.Y == s.B.Y;
                    bool vertical = s.A.X == s.B.X;
                    if (horizontal && vertical)
                        continue; // zero length
                    if (!horizontal && !vertical)
                        return null;

                    double lo = horizontal ? Math.Min(s.A.X, s.B.X) : Math.Min(s.A.Y, s.B.Y);
                    double hi = horizontal ? Math.Max(s.A.X, s.B.X) : Math.Max(s.A.Y, s.B.Y);
                    List<Vec2> on = new List<Vec2>();
                    foreach (Vec2 p in points)
                    {
                        if (horizontal)
                        {
                            if (p.Y == s.A.Y && p.X >= lo && p.X <= hi)
                                on.Add(p);
                        }
                        else if (p.X == s.A.X && p.Y >= lo && p.Y <= hi)
                            on.Add(p);
                    }

                    if (horizontal)
                        on.Sort((p, q) => p.X.CompareTo(q.X));
                    else
                        on.Sort((p, q) => p.Y.CompareTo(q.Y));

                    for (int i = 0; i + 1 < on.Count; i++)
                    {
                        int a = graph.NodeOf(on[i]);
                        int b = graph.NodeOf(on[i + 1]);
                        if (a == b)
                            continue;
                        Tuple<int, int> edge = a < b ? Tuple.Create(a, b) : Tuple.Create(b, a);
                        if (edgeSet.Add(edge))
                            graph.AddEdge(edge.Item1, edge.Item2);
                    }
                }

                graph.Finish();
                return graph;
            }

            private int NodeOf(Vec2 p)
            {
                int index;
                if (_index.TryGetValue(Key(p), out index))
                    return index;
                index = _nodes.Count;
                _index[Key(p)] = index;
                _nodes.Add(p);
                _adjacent.Add(new List<int>());
                return index;
            }

            private void AddEdge(int a, int b)
            {
                int edge = _edges.Count;
                _edges.Add(new[] { a, b });
                _adjacent[a].Add(edge);
                _adjacent[b].Add(edge);
                TotalLength += _nodes[a].DistanceTo(_nodes[b]);
            }

            private void Finish()
            {
                // Only nodes that carry an edge count (a lone endpoint of a zero-length piece does not).
                int used = 0;
                int start = -1;
                for (int i = 0; i < _nodes.Count; i++)
                {
                    if (_adjacent[i].Count > 0)
                    {
                        used++;
                        if (start < 0)
                            start = i;
                    }
                }

                if (used == 0 || _edges.Count != used - 1)
                {
                    IsTree = false;
                    return;
                }

                bool[] visited = new bool[_nodes.Count];
                Stack<int> stack = new Stack<int>();
                stack.Push(start);
                visited[start] = true;
                int reached = 1;
                while (stack.Count > 0)
                {
                    int n = stack.Pop();
                    foreach (int e in _adjacent[n])
                    {
                        int other = _edges[e][0] == n ? _edges[e][1] : _edges[e][0];
                        if (!visited[other])
                        {
                            visited[other] = true;
                            reached++;
                            stack.Push(other);
                        }
                    }
                }

                IsTree = reached == used;
            }

            /// <summary>The pieces without the loose ends: ends that are neither the target nor a unit are cut back.</summary>
            public List<Seg> WithoutLooseEnds(Vec2 target, IList<Vec2> units)
            {
                HashSet<int> keep = new HashSet<int>();
                int index;
                if (_index.TryGetValue(Key(target), out index))
                    keep.Add(index);
                foreach (Vec2 u in units)
                {
                    if (_index.TryGetValue(Key(u), out index))
                        keep.Add(index);
                }

                int[] degree = new int[_nodes.Count];
                Stack<int> loose = new Stack<int>();
                for (int n = 0; n < _nodes.Count; n++)
                {
                    degree[n] = _adjacent[n].Count;
                    if (degree[n] == 1 && !keep.Contains(n))
                        loose.Push(n);
                }

                bool[] gone = new bool[_edges.Count];
                while (loose.Count > 0)
                {
                    int n = loose.Pop();
                    foreach (int e in _adjacent[n])
                    {
                        if (gone[e])
                            continue;
                        gone[e] = true;
                        int other = _edges[e][0] == n ? _edges[e][1] : _edges[e][0];
                        degree[n]--;
                        if (--degree[other] == 1 && !keep.Contains(other))
                            loose.Push(other);
                    }
                }

                List<Seg> left = new List<Seg>();
                for (int e = 0; e < _edges.Count; e++)
                {
                    if (!gone[e])
                        left.Add(new Seg(_nodes[_edges[e][0]], _nodes[_edges[e][1]]));
                }

                return left;
            }

            public IEnumerable<Seg> Pieces()
            {
                foreach (int[] e in _edges)
                    yield return new Seg(_nodes[e[0]], _nodes[e[1]]);
            }

            /// <summary>The pieces (numbers in the order of <see cref="Pieces"/>) from a pipe end to the first junction or end.</summary>
            public HashSet<int> Branch(Vec2 p)
            {
                List<Vec2> path;
                return Branch(p, out path);
            }

            /// <summary>
            /// As <see cref="Branch(Vec2)"/>, with the nodes passed from the pipe end to the junction or end where the branch
            /// stops (empty when the point is not a pipe end).
            /// </summary>
            public HashSet<int> Branch(Vec2 p, out List<Vec2> path)
            {
                HashSet<int> branch = new HashSet<int>();
                path = new List<Vec2>();
                int node;
                if (!_index.TryGetValue(Key(p), out node) || _adjacent[node].Count != 1)
                    return branch;
                path.Add(_nodes[node]);
                int e = _adjacent[node][0];
                while (branch.Add(e))
                {
                    node = _edges[e][0] == node ? _edges[e][1] : _edges[e][0];
                    path.Add(_nodes[node]);
                    if (_adjacent[node].Count != 2)
                        break;
                    e = _adjacent[node][0] == e ? _adjacent[node][1] : _adjacent[node][0];
                }

                return branch;
            }

            /// <summary>The nodes where more than <paramref name="degree"/> pipes meet.</summary>
            public IEnumerable<Vec2> NodesOver(int degree)
            {
                for (int n = 0; n < _nodes.Count; n++)
                {
                    if (_adjacent[n].Count > degree)
                        yield return _nodes[n];
                }
            }

            /// <summary>
            /// The straight pipe from a node along a direction up to the first bend, junction or end (mm); -1 when
            /// a pipe leaves the node any other way.
            /// </summary>
            public double StraightFrom(Vec2 p, Vec2 direction)
            {
                int node;
                if (!_index.TryGetValue(Key(p), out node) || _adjacent[node].Count != 1)
                    return -1;
                double length = 0;
                int came = -1;
                while (came < 0 || _adjacent[node].Count == 2)
                {
                    int e = _adjacent[node][0] == came ? _adjacent[node][1] : _adjacent[node][0];
                    int other = _edges[e][0] == node ? _edges[e][1] : _edges[e][0];
                    Vec2 step = _nodes[other] - _nodes[node];
                    if (step.Normalized().Dot(direction) < 0.999)
                        return came < 0 ? -1 : length;
                    length += step.Length;
                    came = e;
                    node = other;
                }

                return length;
            }

            public int CountJunctionsOver(int degree)
            {
                int count = 0;
                foreach (List<int> edges in _adjacent)
                {
                    if (edges.Count > degree)
                        count++;
                }

                return count;
            }

            /// <summary>
            /// Junctions of exactly four pipes where two opposite pipes run straight to a unit that ends there (two
            /// units facing each other across the trunk): HVACPOWERWIRE takes them, the pipe cleaners do not.
            /// </summary>
            public int CountUnitCrosses(IList<Vec2> units)
            {
                HashSet<int> unitNodes = new HashSet<int>();
                foreach (Vec2 u in units)
                {
                    int index;
                    if (_index.TryGetValue(Key(u), out index))
                        unitNodes.Add(index);
                }

                int count = 0;
                for (int n = 0; n < _nodes.Count; n++)
                {
                    if (_adjacent[n].Count != 4)
                        continue;
                    List<Vec2> toUnits = new List<Vec2>();
                    foreach (int e in _adjacent[n])
                    {
                        int other = _edges[e][0] == n ? _edges[e][1] : _edges[e][0];
                        if (unitNodes.Contains(other) && _adjacent[other].Count == 1)
                            toUnits.Add((_nodes[other] - _nodes[n]).Normalized());
                    }

                    bool opposite = false;
                    for (int i = 0; i < toUnits.Count && !opposite; i++)
                    {
                        for (int j = i + 1; j < toUnits.Count; j++)
                        {
                            if (toUnits[i].Dot(toUnits[j]) < -0.999)
                            {
                                opposite = true;
                                break;
                            }
                        }
                    }

                    if (opposite)
                        count++;
                }

                return count;
            }

            public int DegreeOf(Vec2 p)
            {
                int index;
                return _index.TryGetValue(Key(p), out index) ? _adjacent[index].Count : 0;
            }

            /// <summary>Pipe distance from the start point to every node (NaN when unreachable).</summary>
            public double[] DistancesFrom(Vec2 start)
            {
                double[] distance = new double[_nodes.Count];
                for (int i = 0; i < distance.Length; i++)
                    distance[i] = double.NaN;
                int s;
                if (!_index.TryGetValue(Key(start), out s))
                    return distance;
                distance[s] = 0;
                Stack<int> stack = new Stack<int>();
                stack.Push(s);
                while (stack.Count > 0)
                {
                    int n = stack.Pop();
                    foreach (int e in _adjacent[n])
                    {
                        int other = _edges[e][0] == n ? _edges[e][1] : _edges[e][0];
                        if (double.IsNaN(distance[other]))
                        {
                            distance[other] = distance[n] + _nodes[n].DistanceTo(_nodes[other]);
                            stack.Push(other);
                        }
                    }
                }

                return distance;
            }

            public double DistanceTo(double[] distances, Vec2 p)
            {
                int index;
                if (!_index.TryGetValue(Key(p), out index) || double.IsNaN(distances[index]))
                    return double.NaN;
                return distances[index];
            }

            /// <summary>
            /// Polylines between nodes that are the target, a unit or a junction or end of the tree; collinear
            /// vertices in between are dropped.
            /// </summary>
            public List<List<Vec2>> ToPolylines(Vec2 target, IList<Vec2> units)
            {
                HashSet<int> special = new HashSet<int>();
                int t;
                if (_index.TryGetValue(Key(target), out t))
                    special.Add(t);
                foreach (Vec2 u in units)
                {
                    int ui;
                    if (_index.TryGetValue(Key(u), out ui))
                        special.Add(ui);
                }

                for (int i = 0; i < _nodes.Count; i++)
                {
                    if (_adjacent[i].Count != 2 && _adjacent[i].Count > 0)
                        special.Add(i);
                }

                List<List<Vec2>> polylines = new List<List<Vec2>>();
                bool[] edgeUsed = new bool[_edges.Count];
                List<int> order = new List<int>(special);
                order.Sort();
                foreach (int startNode in order)
                {
                    foreach (int firstEdge in _adjacent[startNode])
                    {
                        if (edgeUsed[firstEdge])
                            continue;
                        List<Vec2> line = new List<Vec2> { _nodes[startNode] };
                        int node = startNode;
                        int edge = firstEdge;
                        while (true)
                        {
                            edgeUsed[edge] = true;
                            int next = _edges[edge][0] == node ? _edges[edge][1] : _edges[edge][0];
                            line.Add(_nodes[next]);
                            node = next;
                            if (special.Contains(node))
                                break;
                            int following = -1;
                            foreach (int e in _adjacent[node])
                            {
                                if (!edgeUsed[e])
                                    following = e;
                            }

                            if (following < 0)
                                break;
                            edge = following;
                        }

                        polylines.Add(DropCollinear(line));
                    }
                }

                return polylines;
            }

            private static List<Vec2> DropCollinear(List<Vec2> line)
            {
                List<Vec2> kept = new List<Vec2>();
                for (int i = 0; i < line.Count; i++)
                {
                    if (i > 0 && i < line.Count - 1)
                    {
                        Vec2 a = line[i - 1], b = line[i], c = line[i + 1];
                        bool sameX = a.X == b.X && b.X == c.X;
                        bool sameY = a.Y == b.Y && b.Y == c.Y;
                        if (sameX || sameY)
                            continue;
                    }

                    kept.Add(line[i]);
                }

                return kept;
            }
        }
    }

    /// <summary>A room outline for the corridor mode: a closed ring of vertices and what kind of room it is.</summary>
    public sealed class RouteRoom
    {
        private static readonly Regex CorridorName = new Regex(
            @"\b(hanh lang|sanh|corridor|lobby|hall|hallway|passage|loi di)\b",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

        public string Name = "";

        /// <summary>The outline (closed implicitly: the last vertex joins the first).</summary>
        public List<Vec2> Ring = new List<Vec2>();

        /// <summary>A corridor or lobby: cheap to route through.</summary>
        public bool Corridor;

        /// <summary>A shaft: cheap inside, so that a route can reach a target at its centre.</summary>
        public bool Shaft;

        /// <summary>
        /// True when the HVACAI_LOAD room type is "lobby" (lobby and corridor in heat_load_table.json) or the
        /// name holds a corridor keyword (hành lang, sảnh, corridor, lobby, hall; accents are ignored).
        /// </summary>
        public static bool IsCorridor(string name, string roomType)
        {
            if (string.Equals((roomType ?? "").Trim(), "lobby", StringComparison.OrdinalIgnoreCase))
                return true;
            return CorridorName.IsMatch(RemoveAccents(name ?? ""));
        }

        public static string RemoveAccents(string text)
        {
            string decomposed = (text ?? "").Replace('đ', 'd').Replace('Đ', 'D').Normalize(NormalizationForm.FormD);
            StringBuilder plain = new StringBuilder(decomposed.Length);
            foreach (char ch in decomposed)
            {
                if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark)
                    plain.Append(ch);
            }

            return plain.ToString().Normalize(NormalizationForm.FormC);
        }

        /// <summary>Even-odd point in polygon.</summary>
        public bool Contains(Vec2 p)
        {
            bool inside = false;
            int n = Ring.Count;
            for (int i = 0, j = n - 1; i < n; j = i++)
            {
                Vec2 a = Ring[i], b = Ring[j];
                if ((a.Y > p.Y) != (b.Y > p.Y) && p.X < (b.X - a.X) * (p.Y - a.Y) / (b.Y - a.Y) + a.X)
                    inside = !inside;
            }

            return inside;
        }
    }

    /// <summary>
    /// The corridor cost model: corridor (and shaft) cells 1, other rooms RoomPenalty, outside OutsidePenalty,
    /// BoundaryPenalty for every room boundary crossed and BendPenalty for every bend, all per cell length.
    /// It prices any polyline set, so the corridor tree and the straight modes can be compared.
    /// </summary>
    public sealed class RouteCostModel
    {
        private readonly IList<RouteRoom> _rooms;
        private readonly double _cell;
        private readonly double _roomPenalty, _outsidePenalty, _boundary, _bend;

        public RouteCostModel(IList<RouteRoom> rooms, double cellSize, double roomPenalty, double outsidePenalty,
            double boundaryPenalty, double bendPenalty)
        {
            _rooms = rooms ?? new List<RouteRoom>();
            _cell = Math.Max(1, cellSize);
            _roomPenalty = roomPenalty;
            _outsidePenalty = outsidePenalty;
            _boundary = boundaryPenalty;
            _bend = bendPenalty;
        }

        /// <summary>Room index at the point (corridor over shaft over room), or -1 outside every room.</summary>
        public int RoomAt(Vec2 p)
        {
            int best = -1, bestKind = -1;
            for (int k = 0; k < _rooms.Count; k++)
            {
                RouteRoom room = _rooms[k];
                int kind = room.Corridor ? 2 : (room.Shaft ? 1 : 0);
                if (kind > bestKind && room.Contains(p))
                {
                    best = k;
                    bestKind = kind;
                }
            }

            return best;
        }

        public double CellCost(int room)
        {
            if (room < 0)
                return _outsidePenalty;
            RouteRoom r = _rooms[room];
            return r.Corridor || r.Shaft ? 1.0 : _roomPenalty;
        }

        /// <summary>How many times the line passes from one room (or the outside) into another.</summary>
        public int BoundaryCrossings(IList<Vec2> line)
        {
            int crossings = 0;
            int previousRoom = int.MinValue;
            for (int i = 0; i + 1 < line.Count; i++)
            {
                Vec2 a = line[i], b = line[i + 1];
                double length = a.DistanceTo(b);
                if (length <= 0)
                    continue;
                int steps = Math.Max(1, (int)Math.Ceiling(length / (_cell / 2)));
                for (int s = 0; s < steps; s++)
                {
                    int room = RoomAt(a + (b - a) * ((s + 0.5) / steps));
                    if (previousRoom != int.MinValue && room != previousRoom)
                        crossings++;
                    previousRoom = room;
                }
            }

            return crossings;
        }

        public double CostOf(IEnumerable<List<Vec2>> polylines)
        {
            double total = 0;
            foreach (List<Vec2> line in polylines)
            {
                int previousRoom = int.MinValue;
                for (int i = 0; i + 1 < line.Count; i++)
                {
                    Vec2 a = line[i], b = line[i + 1];
                    double length = a.DistanceTo(b);
                    if (length <= 0)
                        continue;
                    int steps = Math.Max(1, (int)Math.Ceiling(length / (_cell / 2)));
                    double stepLength = length / steps;
                    for (int s = 0; s < steps; s++)
                    {
                        Vec2 mid = a + (b - a) * ((s + 0.5) / steps);
                        int room = RoomAt(mid);
                        total += stepLength / _cell * CellCost(room);
                        if (previousRoom != int.MinValue && room != previousRoom)
                            total += _boundary;
                        previousRoom = room;
                    }

                    if (i + 2 < line.Count)
                    {
                        Vec2 c = line[i + 2];
                        bool straight = (a.X == b.X && b.X == c.X) || (a.Y == b.Y && b.Y == c.Y);
                        if (!straight)
                            total += _bend;
                    }
                }
            }

            return total;
        }
    }

    /// <summary>
    /// The connection ports of one indoor-unit block family, in block coordinates (the block's own units,
    /// before scale and rotation). The direction is the way a pipe leaves the port: "+X", "-X", "+Y", "-Y" or
    /// empty. The pattern is matched as a case-insensitive part of the block name.
    /// </summary>
    public sealed class PortRule
    {
        public string Pattern = "";
        public double RefrigX, RefrigY;
        public string RefrigDir = "+X";
        public double DrainX, DrainY;
        public string DrainDir = "+X";

        public bool Matches(string blockName)
        {
            return Pattern.Length > 0 && blockName != null
                && blockName.IndexOf(Pattern, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        public bool IsValid(out string error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(Pattern))
                error = "A port rule needs a block name pattern.";
            else if (Pattern.Contains("|") || Pattern.Contains("\n"))
                error = "A block name pattern cannot contain '|'.";
            else if (!RoutePorts.IsDirection(RefrigDir) || !RoutePorts.IsDirection(DrainDir))
                error = "A port direction must be +X, -X, +Y, -Y or empty.";
            else if (!Finite(RefrigX) || !Finite(RefrigY) || !Finite(DrainX) || !Finite(DrainY))
                error = "A port offset must be a number.";
            return error == null;
        }

        private static bool Finite(double v)
        {
            return !double.IsNaN(v) && !double.IsInfinity(v) && Math.Abs(v) < 1e7;
        }

        /// <summary>pattern|refrigX|refrigY|refrigDir|drainX|drainY|drainDir</summary>
        public string Format()
        {
            return Pattern + "|" + Num(RefrigX) + "|" + Num(RefrigY) + "|" + RefrigDir + "|"
                + Num(DrainX) + "|" + Num(DrainY) + "|" + DrainDir;
        }

        private static string Num(double v)
        {
            return v.ToString("R", CultureInfo.InvariantCulture);
        }

        /// <summary>Null when the text is not a rule.</summary>
        public static PortRule Parse(string text)
        {
            string[] parts = (text ?? "").Split('|');
            if (parts.Length != 7)
                return null;
            PortRule rule = new PortRule { Pattern = parts[0].Trim() };
            if (!Number(parts[1], out rule.RefrigX) || !Number(parts[2], out rule.RefrigY)
                || !Number(parts[4], out rule.DrainX) || !Number(parts[5], out rule.DrainY))
                return null;
            rule.RefrigDir = parts[3].Trim();
            rule.DrainDir = parts[6].Trim();
            string error;
            return rule.IsValid(out error) ? rule : null;
        }

        private static bool Number(string text, out double value)
        {
            return double.TryParse((text ?? "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        }

        public PortRule Clone()
        {
            return (PortRule)MemberwiseClone();
        }
    }

    /// <summary>Connection port positions of indoor-unit blocks.</summary>
    public static class RoutePorts
    {
        /// <summary>
        /// Default ports of the user's template cassettes (blocks changed by the user 06/12, plan F0). FCU-CAS-n kW (and IU-CAS)
        /// have a 950 x 950 body, x = 0..950 and y = -475..475 in block coordinates; the base point (0, 0), the middle of the body's
        /// -X edge, is the pipe connection (user answer 06/12; a pipe stub is drawn toward -X). So both the refrigerant and the drain
        /// port are at the insertion point, pipes leaving along -X. Change them in the dialog.
        /// FCU-CES-n kW (VRV ceiling-suspended, added 12/12): refrigerant and drain at the insertion point, the middle of the back edge
        /// (an ASSUMPTION, user decision 12/12: the real FXHQ connections are not drawn in the block). The back edge is on the wall, so no
        /// leaving direction is given (out of the back is into the wall, out of the front through the body); like the wall units, which
        /// have no rule, the pipe simply ends at the insertion point.
        /// </summary>
        public static List<PortRule> DefaultRules()
        {
            return new List<PortRule>
            {
                new PortRule { Pattern = "FCU-CAS", RefrigX = 0, RefrigY = 0, RefrigDir = "-X", DrainX = 0, DrainY = 0, DrainDir = "-X" },
                new PortRule { Pattern = "IU-CAS", RefrigX = 0, RefrigY = 0, RefrigDir = "-X", DrainX = 0, DrainY = 0, DrainDir = "-X" },
                new PortRule { Pattern = "FCU-CES", RefrigX = 0, RefrigY = 0, RefrigDir = "", DrainX = 0, DrainY = 0, DrainDir = "" }
            };
        }

        /// <summary>The longest matching pattern, or null.</summary>
        public static PortRule Find(IList<PortRule> rules, string blockName)
        {
            PortRule best = null;
            if (rules == null)
                return null;
            foreach (PortRule rule in rules)
            {
                if (rule.Matches(blockName) && (best == null || rule.Pattern.Length > best.Pattern.Length))
                    best = rule;
            }

            return best;
        }

        public static bool IsDirection(string dir)
        {
            return dir == "" || dir == "+X" || dir == "-X" || dir == "+Y" || dir == "-Y";
        }

        public static Vec2 DirectionVector(string dir)
        {
            switch (dir)
            {
                case "+X":
                    return new Vec2(1, 0);
                case "-X":
                    return new Vec2(-1, 0);
                case "+Y":
                    return new Vec2(0, 1);
                case "-Y":
                    return new Vec2(0, -1);
                default:
                    return new Vec2(0, 0);
            }
        }

        /// <summary>The nearest axis direction (unit vector); zero stays zero.</summary>
        public static Vec2 SnapAxis(Vec2 d)
        {
            if (Math.Abs(d.X) < 1e-9 && Math.Abs(d.Y) < 1e-9)
                return new Vec2(0, 0);
            if (Math.Abs(d.X) >= Math.Abs(d.Y))
                return new Vec2(d.X > 0 ? 1 : -1, 0);
            return new Vec2(0, d.Y > 0 ? 1 : -1);
        }

        /// <summary>
        /// World position of a block-coordinate offset: insertion + R(rotation) * S(scale, negative = mirrored)
        /// * offset. The outward direction gets the same mirroring and rotation, snapped to an axis.
        /// </summary>
        public static void Resolve(Vec2 insertion, double rotation, double scaleX, double scaleY,
            double offsetX, double offsetY, string dir, out Vec2 point, out Vec2 outward)
        {
            double c = Math.Cos(rotation), s = Math.Sin(rotation);
            double lx = offsetX * scaleX, ly = offsetY * scaleY;
            point = new Vec2(insertion.X + c * lx - s * ly, insertion.Y + s * lx + c * ly);

            Vec2 d = DirectionVector(dir ?? "");
            double dx = d.X * (scaleX < 0 ? -1 : 1), dy = d.Y * (scaleY < 0 ? -1 : 1);
            outward = SnapAxis(new Vec2(c * dx - s * dy, s * dx + c * dy));
        }

        /// <summary>
        /// The inverse of the point part of <see cref="Resolve"/>: the block-coordinate offset of a world point,
        /// S^-1 * R(-rotation) * (world - insertion). A zero scale gives 0 on that axis.
        /// </summary>
        public static Vec2 ToBlock(Vec2 insertion, double rotation, double scaleX, double scaleY, Vec2 world)
        {
            double c = Math.Cos(rotation), s = Math.Sin(rotation);
            double wx = world.X - insertion.X, wy = world.Y - insertion.Y;
            double lx = c * wx + s * wy, ly = -s * wx + c * wy;
            return new Vec2(scaleX == 0 ? 0 : lx / scaleX, scaleY == 0 ? 0 : ly / scaleY);
        }

        /// <summary>
        /// The inverse of the direction part of <see cref="Resolve"/>: a world vector (the way the pipe leaves the
        /// port) turned back by the rotation, mirrored like the block, snapped to "+X", "-X", "+Y" or "-Y" of the
        /// block; a zero vector gives "" (no direction).
        /// </summary>
        public static string ToBlockDirection(double rotation, double scaleX, double scaleY, Vec2 worldVector)
        {
            double c = Math.Cos(rotation), s = Math.Sin(rotation);
            double lx = c * worldVector.X + s * worldVector.Y, ly = -s * worldVector.X + c * worldVector.Y;
            return DirectionName(SnapAxis(new Vec2(lx * (scaleX < 0 ? -1 : 1), ly * (scaleY < 0 ? -1 : 1))));
        }

        /// <summary>"+X", "-X", "+Y", "-Y" of an axis vector (as <see cref="SnapAxis"/> gives), "" for zero.</summary>
        public static string DirectionName(Vec2 axis)
        {
            if (axis.X > 0.5)
                return "+X";
            if (axis.X < -0.5)
                return "-X";
            if (axis.Y > 0.5)
                return "+Y";
            if (axis.Y < -0.5)
                return "-Y";
            return "";
        }

        /// <summary>
        /// The port rule of one block model from picked world points: pattern = the exact block name, offsets and
        /// directions in block coordinates (<see cref="ToBlock"/>, <see cref="ToBlockDirection"/>). A zero direction
        /// vector means no direction.
        /// </summary>
        public static PortRule FromWorld(string blockName, Vec2 insertion, double rotation, double scaleX, double scaleY,
            Vec2 refrigPoint, Vec2 refrigDirection, Vec2 drainPoint, Vec2 drainDirection)
        {
            Vec2 refrig = ToBlock(insertion, rotation, scaleX, scaleY, refrigPoint);
            Vec2 drain = ToBlock(insertion, rotation, scaleX, scaleY, drainPoint);
            return new PortRule
            {
                Pattern = (blockName ?? "").Trim(),
                RefrigX = refrig.X,
                RefrigY = refrig.Y,
                RefrigDir = ToBlockDirection(rotation, scaleX, scaleY, refrigDirection),
                DrainX = drain.X,
                DrainY = drain.Y,
                DrainDir = ToBlockDirection(rotation, scaleX, scaleY, drainDirection)
            };
        }

        /// <summary>
        /// Replaces the first rule whose pattern equals the new rule's (case-insensitive) and returns true, or appends
        /// the rule and returns false. Later rules with the same pattern are removed.
        /// </summary>
        public static bool Upsert(IList<PortRule> rules, PortRule rule)
        {
            int found = -1;
            for (int i = rules.Count - 1; i >= 0; i--)
            {
                if (!string.Equals(rules[i].Pattern, rule.Pattern, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (found >= 0)
                    rules.RemoveAt(found);
                found = i;
            }

            if (found >= 0)
            {
                rules[found] = rule;
                return true;
            }

            rules.Add(rule);
            return false;
        }
    }

    /// <summary>
    /// The HVACAI_DRAFT xdata of one draft piece after its kind: the handles of every unit of the run that wrote it
    /// (after the marker <see cref="UnitsMarker"/>) and of the units at its two ends (after <see cref="EndsMarker"/>).
    /// Drafts of older versions carry the kind only (<see cref="Units"/> null).
    /// </summary>
    public sealed class DraftTag
    {
        public const string UnitsMarker = "units";
        public const string EndsMarker = "ends";

        /// <summary>The most unit handles kept in one piece's xdata (it holds 16 KB); a larger run stores none.</summary>
        public const int MaxRunUnits = 1000;

        public string Kind = "";

        /// <summary>The run's unit handles, or null (an older draft, or a run of more than <see cref="MaxRunUnits"/> units).</summary>
        public List<string> Units;

        public List<string> Ends = new List<string>();

        /// <summary>The xdata strings after the application name: kind, then the two marked handle lists.</summary>
        public List<string> ToStrings()
        {
            List<string> values = new List<string> { Kind ?? "" };
            if (Units != null)
            {
                values.Add(UnitsMarker);
                values.AddRange(Units);
            }

            values.Add(EndsMarker);
            values.AddRange(Ends);
            return values;
        }

        /// <summary>The tag of the xdata strings after the application name; null when there is no kind.</summary>
        public static DraftTag Parse(IList<string> values)
        {
            if (values == null || values.Count == 0 || string.IsNullOrEmpty(values[0]))
                return null;
            DraftTag tag = new DraftTag { Kind = values[0] };
            List<string> current = null;
            for (int i = 1; i < values.Count; i++)
            {
                string v = values[i] ?? "";
                if (v == UnitsMarker)
                {
                    tag.Units = new List<string>();
                    current = tag.Units;
                }
                else if (v == EndsMarker)
                {
                    current = tag.Ends;
                }
                else if (current != null && v.Length > 0)
                {
                    current.Add(v);
                }
            }

            return tag;
        }
    }

    /// <summary>Which pieces of earlier HVACROUTEDRAFT runs a new run replaces.</summary>
    public static class DraftReplace
    {
        /// <summary>
        /// The handles of the units whose pipe point is an end (first or last vertex) of the piece, within
        /// <paramref name="tolerance"/>. <paramref name="points"/> and <paramref name="handles"/> are in unit order.
        /// </summary>
        public static List<string> EndUnits(IList<Vec2> line, IList<Vec2> points, IList<string> handles, double tolerance)
        {
            List<string> ends = new List<string>();
            if (line == null || line.Count == 0 || points == null || handles == null)
                return ends;
            Vec2 a = line[0], b = line[line.Count - 1];
            for (int i = 0; i < points.Count && i < handles.Count; i++)
            {
                if (string.IsNullOrEmpty(handles[i]) || ends.Contains(handles[i]))
                    continue;
                if (Near(points[i], a, tolerance) || Near(points[i], b, tolerance))
                    ends.Add(handles[i]);
            }

            return ends;
        }

        /// <summary>
        /// Whether an earlier piece of a kind being written is replaced: it touches a unit point (the rule of the older
        /// drafts), or it ends at one of the selected units (its pipe point may have moved: a new port), or every unit of
        /// its run is selected again (the whole earlier tree, trunk pieces included).
        /// </summary>
        public static bool ShouldErase(DraftTag tag, bool touchesUnitPoint, ICollection<string> selected)
        {
            if (touchesUnitPoint)
                return true;
            if (tag == null || selected == null || selected.Count == 0)
                return false;
            foreach (string end in tag.Ends)
            {
                if (selected.Contains(end))
                    return true;
            }

            if (tag.Units == null || tag.Units.Count == 0)
                return false;
            foreach (string unit in tag.Units)
            {
                if (!selected.Contains(unit))
                    return false;
            }

            return true;
        }

        private static bool Near(Vec2 p, Vec2 q, double tolerance)
        {
            return Math.Abs(p.X - q.X) <= tolerance && Math.Abs(p.Y - q.Y) <= tolerance;
        }
    }
}
