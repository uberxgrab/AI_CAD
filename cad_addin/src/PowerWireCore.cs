using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using HvacAiCadAddin.Ducts;

namespace HvacAiCadAddin.Pipes
{
    // AutoCAD-free core of HVACPOWERWIRE: turns a rough tree of lines (a trunk plus a short branch to each
    // indoor unit) into one series (daisy-chain) power wire. The rough lines are straightened with the
    // HVACREFRIG cleaner (no root, so no refnets), the tree is built from the supply end with
    // DrainNetwork.Build, and every branch junction becomes the hook of the template's legend glyph:
    //
    //   the wire arrives along the trunk at T, runs down the branch to the unit's terminal P (drop leg),
    //   slants 45 degrees to Q = P + s along - s down (s along the trunk, s back toward it), rises from Q
    //   to the trunk at T + s along (rise leg, parallel to the drop leg) and goes on along the trunk.
    //
    // A branch with right-angle bends (docs/POWER_BENT_PLAN.md) gets the same hook along the bends: the drop follows
    // the branch as drawn, the slant is on the last leg at the unit, and the rise runs back parallel to the branch, s
    // off it on the side the trunk goes on, with mitred corners, to T + s along (BentHookPoints). The last unit of a
    // wire gets only the drop leg. Units are numbered in series order (depth first
    // along the trunk, branches in order of distance along it). Straight segments only, plain doubles and
    // Vec2, so tests/PipeCoreTests compiles this file without AutoCAD.
    // See AGENTS.md, "HVACPOWERWIRE: draw the indoor-unit power wire".

    public enum PowerWireLayerKind
    {
        Supply,
        Signal
    }

    /// <summary>The HVACPOWERWIRE dialog values, remembered between runs as key=value lines.</summary>
    public sealed class PowerWireSettings
    {
        public const string SupplyLayerName = "EIA_5 SUPPLY WIRE";
        public const string SignalLayerName = "EIA_5 SIGNAL WIRE";

        /// <summary>The template's cable text style; the command uses the current style when the drawing has none.</summary>
        public const string TextStyleName = "T_unicode";

        /// <summary>The rise leg of a hook must be at least this long, and the legs at least this far from the next bend (mm).</summary>
        public const double HookMargin = 50;

        /// <summary>The cable text starts this share of its height above the end of the leg (the template: 68 of 275).</summary>
        public const double TextLead = 0.25;

        /// <summary>Endpoints closer than this are one joint (mm).</summary>
        public double WeldTolerance = 50;

        public double AngleToleranceDegrees = 10;

        /// <summary>True: the base angle is the UCS X axis. False: <see cref="BaseAngleDegrees"/>, from world X.</summary>
        public bool UseUcsBaseAngle = true;
        public double BaseAngleDegrees = 0;

        /// <summary>The 45 degree slant of a hook: s along the trunk and s across (mm). Its length is s times 1.414.</summary>
        public double HookSize = 300;

        /// <summary>
        /// A trunk end beyond the last branch is an indoor unit only when it is at least this long (mm,
        /// and at least a hook); a shorter one is an overshoot and is trimmed at the last branch.
        /// </summary>
        public double EndUnitTail = 1000;

        public PowerWireLayerKind Layer = PowerWireLayerKind.Supply;

        public bool WriteText = true;
        public string CableText = "2x1.5 MM2";
        public double TextHeight = 275;

        public string LayerName
        {
            get { return Layer == PowerWireLayerKind.Signal ? SignalLayerName : SupplyLayerName; }
        }

        public bool IsValid(out string error)
        {
            error = null;
            if (!Finite(WeldTolerance) || WeldTolerance <= 0 || WeldTolerance > 1000)
                error = "The weld tolerance must be above 0 and at most 1000 mm.";
            else if (!Finite(AngleToleranceDegrees) || AngleToleranceDegrees <= 0 || AngleToleranceDegrees > 22.5)
                error = "The angle tolerance must be above 0 and at most 22.5 degrees.";
            else if (!Finite(BaseAngleDegrees))
                error = "The base angle must be a number.";
            else if (!Finite(HookSize) || HookSize <= 0 || HookSize > 5000)
                error = "The hook size must be above 0 and at most 5000 mm.";
            else if (!Finite(EndUnitTail) || EndUnitTail < 0 || EndUnitTail > 100000)
                error = "The least trunk end for a unit must be 0 or more.";
            else if (!Finite(TextHeight) || TextHeight <= 0 || TextHeight > 10000)
                error = "The text height must be above 0 and at most 10000 mm.";
            else if (WriteText
                && (CableText == null || CableText.Length == 0 || CableText.Length > 100
                    || CableText.IndexOf('\n') >= 0 || CableText.IndexOf('\r') >= 0))
                error = "The cable text must be a single line of 1 to 100 characters.";
            return error == null;
        }

        /// <summary>The cleaner's settings: the wire tolerances, with everything else at its default.</summary>
        public RefrigSettings ToRefrigSettings()
        {
            RefrigSettings settings = new RefrigSettings();
            settings.WeldTolerance = WeldTolerance;
            settings.AngleToleranceDegrees = AngleToleranceDegrees;
            return settings;
        }

        private static bool Finite(double value)
        {
            return !double.IsNaN(value) && !double.IsInfinity(value);
        }

        private static string Num(double value)
        {
            return value.ToString("R", CultureInfo.InvariantCulture);
        }

        private static void Add(StringBuilder text, string key, string value)
        {
            text.Append(key).Append('=').Append(value).Append('\n');
        }

        public string Serialize()
        {
            StringBuilder text = new StringBuilder();
            Add(text, "weld", Num(WeldTolerance));
            Add(text, "angle", Num(AngleToleranceDegrees));
            Add(text, "ucs", UseUcsBaseAngle ? "1" : "0");
            Add(text, "baseAngle", Num(BaseAngleDegrees));
            Add(text, "hook", Num(HookSize));
            Add(text, "endTail", Num(EndUnitTail));
            Add(text, "layer", Layer == PowerWireLayerKind.Signal ? "signal" : "supply");
            Add(text, "text", WriteText ? "1" : "0");
            Add(text, "cableText", CableText ?? "");
            Add(text, "textHeight", Num(TextHeight));
            return text.ToString();
        }

        /// <summary>Never throws: unknown keys and bad numbers keep the defaults, and invalid values give all defaults.</summary>
        public static PowerWireSettings Deserialize(string text)
        {
            PowerWireSettings settings = new PowerWireSettings();
            if (string.IsNullOrEmpty(text))
                return settings;

            foreach (string rawLine in text.Split('\n'))
            {
                string line = rawLine.Trim('\r');
                int equals = line.IndexOf('=');
                if (equals <= 0)
                    continue;

                string key = line.Substring(0, equals).Trim();
                string value = line.Substring(equals + 1);
                double number;
                bool isNumber = double.TryParse(
                    value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out number)
                    && Finite(number);
                switch (key)
                {
                    case "weld": if (isNumber) settings.WeldTolerance = number; break;
                    case "angle": if (isNumber) settings.AngleToleranceDegrees = number; break;
                    case "ucs": settings.UseUcsBaseAngle = value.Trim() != "0"; break;
                    case "baseAngle": if (isNumber) settings.BaseAngleDegrees = number; break;
                    case "hook": if (isNumber) settings.HookSize = number; break;
                    case "endTail": if (isNumber) settings.EndUnitTail = number; break;
                    case "layer":
                        settings.Layer = value.Trim() == "signal" ? PowerWireLayerKind.Signal : PowerWireLayerKind.Supply;
                        break;
                    case "text": settings.WriteText = value.Trim() != "0"; break;
                    case "cableText": settings.CableText = value; break;
                    case "textHeight": if (isNumber) settings.TextHeight = number; break;
                }
            }

            string error;
            if (!settings.IsValid(out error))
                return new PowerWireSettings();
            return settings;
        }
    }

    public enum PowerWireUnitKind
    {
        /// <summary>A unit before the end of the wire: the full hook (drop, slant, rise).</summary>
        Hook,

        /// <summary>The last unit of a wire reached by a branch: the wire runs down the branch and ends at the unit.</summary>
        Drop,

        /// <summary>A unit that could not be hooked: its branch stays a plain drop, a separate line off the wire.</summary>
        Spur,

        /// <summary>A unit at the end of the trunk itself: the wire just ends there.</summary>
        TrunkEnd
    }

    /// <summary>Where the cable text goes: its justification point, rotation and which end of the text sits at the point.</summary>
    public sealed class PowerWireText
    {
        public Vec2 Anchor;

        /// <summary>Radians from world X, in (-90, 90] degrees so the text reads upright (a vertical leg gives 90).</summary>
        public double Rotation;

        /// <summary>True: the text ends at <see cref="Anchor"/> (right justified). False: it starts there (left justified).</summary>
        public bool RightJustified;
    }

    public sealed class PowerWireUnit
    {
        /// <summary>1-based, in series order.</summary>
        public int Number;
        public PowerWireUnitKind Kind;

        /// <summary>The unit's terminal point: the end of its branch, or the end of the trunk.</summary>
        public Vec2 Terminal;

        /// <summary>Where the branch leaves the trunk (the junction T); the terminal itself for a trunk end.</summary>
        public Vec2 Junction;

        /// <summary>For a <see cref="PowerWireUnitKind.Spur"/>: why the hook could not be drawn.</summary>
        public string Problem;

        public PowerWireText Text;

        public string Label
        {
            get { return "U" + Number.ToString(CultureInfo.InvariantCulture); }
        }
    }

    public enum PowerWireRunKind
    {
        /// <summary>The series wire: one polyline per trunk.</summary>
        Wire,

        /// <summary>The plain drop of a unit that could not be hooked.</summary>
        Spur
    }

    /// <summary>One polyline to write.</summary>
    public sealed class PowerWireRun
    {
        public PowerWireRunKind Kind;
        public readonly List<Vec2> Points = new List<Vec2>();
    }

    public sealed class PowerWireResult
    {
        public bool Ok;
        public string Error;
        public readonly List<Vec2> ErrorPoints = new List<Vec2>();

        public readonly List<PowerWireRun> Runs = new List<PowerWireRun>();

        /// <summary>The indoor units in series order.</summary>
        public readonly List<PowerWireUnit> Units = new List<PowerWireUnit>();

        /// <summary>Information: trimmed trunk ends, sub-trunks, other networks left alone.</summary>
        public readonly List<string> Notes = new List<string>();

        /// <summary>Hooks that could not be drawn (a plain drop was kept); each is circled.</summary>
        public readonly List<string> Warnings = new List<string>();
        public readonly List<Vec2> WarningPoints = new List<Vec2>();

        /// <summary>Cleaned paths of other networks, written back unchanged.</summary>
        public readonly List<RefrigPath> Unreached = new List<RefrigPath>();

        /// <summary>The elevation of the new polylines (that of the supply-end pipe).</summary>
        public double Elevation;

        /// <summary>The root of the tree, as found: the wire end nearest the picked point.</summary>
        public Vec2 Root;

        public int Hooks;
        public int Wires;

        /// <summary>The cleaning result; null when only <see cref="PowerWirePlanner.Plan"/> ran.</summary>
        public RefrigResult Clean;
    }

    public static class PowerWirePlanner
    {
        /// <summary>
        /// Cleans the rough lines (weld, orthogonalise, merge; no refnets) and plans the wire.
        /// </summary>
        /// <param name="baseAngle">The base direction in radians from world X.</param>
        /// <param name="root">A point near the supply end of the wire.</param>
        /// <param name="rootTolerance">The supply end must be a wire end this close to the picked point.</param>
        public static PowerWireResult Run(
            IList<PipeCurve> curves, PowerWireSettings settings, double baseAngle, Vec2 root, double rootTolerance)
        {
            PowerWireResult result = new PowerWireResult();
            string settingsError;
            if (!settings.IsValid(out settingsError))
            {
                result.Error = settingsError;
                return result;
            }

            RefrigInput input = new RefrigInput
            {
                Curves = curves,
                Settings = settings.ToRefrigSettings(),
                BaseAngle = baseAngle,
                RootPoint = null
            };
            RefrigResult clean = RefrigCleaner.Run(input);
            if (!clean.Ok)
            {
                result.Error = clean.Error;
                result.ErrorPoints.AddRange(clean.ErrorPoints);
                result.Clean = clean;
                return result;
            }

            PowerWireResult planned = Plan(clean.Paths, settings, root, rootTolerance);
            planned.Clean = clean;
            return planned;
        }

        /// <summary>Plans the wire on paths that are already clean (one polyline per run between junctions).</summary>
        public static PowerWireResult Plan(
            IList<RefrigPath> paths, PowerWireSettings settings, Vec2 root, double rootTolerance)
        {
            PowerWireResult result = new PowerWireResult();
            string settingsError;
            if (!settings.IsValid(out settingsError))
            {
                result.Error = settingsError;
                return result;
            }

            DrainTreeResult built = DrainNetwork.Build(paths, root, rootTolerance);
            if (!built.Ok)
            {
                // The tree builder words its errors for drains.
                string error = built.Error ?? "The wire network could not be built.";
                if (error.StartsWith("No pipe end lies within", StringComparison.Ordinal))
                {
                    error = "No wire end lies within " + DrainNetwork.Num(rootTolerance)
                        + " mm of the picked supply point. Pick the end of the wire where the supply comes in.";
                }
                else if (error.IndexOf("loop", StringComparison.Ordinal) >= 0)
                {
                    error = "The wire network has a loop. HVACPOWERWIRE expects a tree: break the loop first.";
                }
                else if (error.IndexOf("There are no pipes", StringComparison.Ordinal) >= 0)
                {
                    error = "There are no lines to build a wire from.";
                }

                result.Error = error;
                result.ErrorPoints.AddRange(built.ErrorPoints);
                return result;
            }

            new Planner(built.Tree, settings, result).Execute();
            return result;
        }

        /// <summary>
        /// The corner points of a hook, from the junction T: T, the unit's terminal P, the slant's top Q and the
        /// rise leg's top R on the trunk. <paramref name="along"/> is the trunk direction and
        /// <paramref name="toUnit"/> the direction from the trunk down the branch; both are unit vectors.
        /// </summary>
        public static List<Vec2> HookPoints(Vec2 junction, Vec2 along, Vec2 toUnit, double branchLength, double size)
        {
            Vec2 terminal = junction + toUnit * branchLength;
            Vec2 slantTop = terminal + along * size - toUnit * size;
            Vec2 riseTop = junction + along * size;
            return new List<Vec2> { junction, terminal, slantTop, riseTop };
        }

        /// <summary>
        /// The hook along a bent branch (docs/POWER_BENT_PLAN.md): <paramref name="branch"/> runs from the junction T
        /// through its bends B1 ... to the unit's terminal P (collinear points are dropped first). The wire goes down the
        /// branch as drawn, slants 45 degrees on the last leg at the unit (Q = P + s n - s d) and rises back parallel to
        /// the branch, a hook size s off it on the side the trunk goes on (<paramref name="along"/>), with mitred corners,
        /// to R = T + s along. Returns T, B1, ..., P, Q, the rise corners from the unit back to the trunk (O(n-1) ... O1),
        /// R. A branch without a bend gives exactly <see cref="HookPoints"/>. The planner refuses bends that are not
        /// within the angle limit of a right angle before it calls this.
        /// </summary>
        public static List<Vec2> BentHookPoints(IList<Vec2> branch, Vec2 along, double size)
        {
            List<Vec2> path = Simplify(branch);
            int n = path.Count - 1;
            if (n < 1)
                throw new ArgumentException("A branch needs two different points.", "branch");

            Vec2 first = (path[1] - path[0]).Normalized();
            if (n == 1)
                return HookPoints(path[0], along, first, path[0].DistanceTo(path[1]), size);

            // The rise is offset along the trunk direction beside the first leg (as in HookPoints) and on the same
            // side, sigma * left(d), beside every later leg.
            double sigma = first.Left.Dot(along) >= 0 ? 1 : -1;
            Vec2[] d = new Vec2[n + 1];
            Vec2[] offset = new Vec2[n + 1];
            for (int i = 1; i <= n; i++)
            {
                d[i] = (path[i] - path[i - 1]).Normalized();
                offset[i] = i == 1 ? along : d[i].Left * sigma;
            }

            List<Vec2> points = new List<Vec2>(path);
            points.Add(path[n] + offset[n] * size - d[n] * size);
            for (int i = n - 1; i >= 1; i--)
                points.Add(OffsetCorner(path[i], d[i], offset[i], d[i + 1], offset[i + 1], size));
            points.Add(path[0] + along * size);
            return points;
        }

        // The rise corner at a bend: where the line s * offsetIn beside the leg coming in meets the line s * offsetOut
        // beside the leg going out (the miter point; bend + s * nIn + s * nOut at an exact right angle).
        private static Vec2 OffsetCorner(Vec2 bend, Vec2 dIn, Vec2 offsetIn, Vec2 dOut, Vec2 offsetOut, double size)
        {
            double denominator = dIn.Cross(dOut);
            if (Math.Abs(denominator) < 1e-12)
                return bend + offsetIn * size; // parallel legs: refused by the planner before this is called
            Vec2 shift = (offsetOut - offsetIn) * size;
            double t = shift.Cross(dOut) / denominator;
            return bend + offsetIn * size + dIn * t;
        }

        // Drops the vertices that lie on a straight line between their neighbours.
        private static List<Vec2> Simplify(IList<Vec2> source)
        {
            List<Vec2> kept = new List<Vec2>();
            foreach (Vec2 point in source)
            {
                if (kept.Count > 0 && kept[kept.Count - 1].DistanceTo(point) < 1e-6)
                    continue;
                kept.Add(point);
            }

            bool changed = true;
            while (changed)
            {
                changed = false;
                for (int i = 1; i + 1 < kept.Count; i++)
                {
                    Vec2 a = kept[i] - kept[i - 1];
                    Vec2 b = kept[i + 1] - kept[i];
                    double scale = a.Length * b.Length;
                    if (scale > 1e-12 && Math.Abs(a.Cross(b)) <= 1e-9 * scale && a.Dot(b) > 0)
                    {
                        kept.RemoveAt(i);
                        changed = true;
                        break;
                    }
                }
            }

            return kept;
        }

        // ------------------------------------------------------------------------------------------

        private sealed class Station
        {
            /// <summary>The junction's index in the chain's trunk list.</summary>
            public int TrunkIndex;
            public Vec2 Junction;

            /// <summary>The direction the trunk goes on in (toward the next bend or junction).</summary>
            public Vec2 Along;

            /// <summary>The branch from the junction to the unit's terminal, bends included; null for a sub-trunk.</summary>
            public List<Vec2> Branch;

            /// <summary>The wire that starts at the junction when the branch has junctions of its own.</summary>
            public Chain Sub;

            public PowerWireUnit Unit;

            /// <summary>
            /// At a cross of two facing units: the straight branch to the unit reached first (on the right of the trunk)
            /// and that unit. Its reversed hook leaves the trunk one hook size before the junction, slants into the unit
            /// and runs straight back across the junction to <see cref="Unit"/>. Null at a T.
            /// </summary>
            public List<Vec2> PreBranch;
            public PowerWireUnit PreUnit;

            /// <summary>
            /// A T at the end of the trunk with two facing units (user decision 13/12): no through wire, the chain ends at
            /// the junction. <see cref="PreUnit"/> (right of the arrival) gets the reversed hook, <see cref="Unit"/> the drop.
            /// </summary>
            public bool TEnd;
        }

        private sealed class Chain
        {
            /// <summary>The wire's start, then every bend and junction along the through path, then the trunk end.</summary>
            public readonly List<Vec2> Trunk = new List<Vec2>();
            public readonly List<Station> Stations = new List<Station>();
            public PowerWireUnit EndUnit;
        }

        private sealed class Planner
        {
            private readonly DrainTree _tree;
            private readonly PowerWireSettings _settings;
            private readonly PowerWireResult _result;
            private readonly double _rightAngleLimit;
            private bool _failed;

            public Planner(DrainTree tree, PowerWireSettings settings, PowerWireResult result)
            {
                _tree = tree;
                _settings = settings;
                _result = result;
                _rightAngleLimit = Math.Sin(settings.AngleToleranceDegrees * Math.PI / 180.0);
            }

            private static string Num(double value)
            {
                return value.ToString("0.#", CultureInfo.InvariantCulture);
            }

            private static string At(Vec2 point)
            {
                return "(" + Num(point.X) + ", " + Num(point.Y) + ")";
            }

            public void Execute()
            {
                HashSet<string> handledCrosses = new HashSet<string>();
                foreach (DrainNode node in _tree.Nodes)
                {
                    if (node.Kind == DrainNodeKind.Cross && IsUnitCross(node))
                    {
                        handledCrosses.Add("A joint with " + node.Degree + " pipes at " + DrainNetwork.At(node.Point)
                            + " is not handled: it is left as a plain cross.");
                        continue;
                    }

                    if (node.Kind == DrainNodeKind.Cross)
                    {
                        _result.Error = "A joint of " + node.Degree + " wires at " + At(node.Point)
                            + " is not supported: draw each branch as a T off the trunk. Nothing was changed.";
                        _result.ErrorPoints.Add(node.Point);
                        return;
                    }
                }

                DrainSegment first = _tree.Segments[_tree.RootSegment];
                _result.Elevation = first.Elevation;
                _result.Root = _tree.Nodes[_tree.RootNode].Point;
                _result.Unreached.AddRange(_tree.Unreached);
                foreach (string report in _tree.Reports)
                {
                    if (!handledCrosses.Contains(report))
                        _result.Notes.Add(report);
                }

                Chain main = BuildChain(first);
                if (_failed)
                    return;

                Evaluate(main);

                List<PowerWireUnit> units = new List<PowerWireUnit>();
                Collect(main, units);
                for (int i = 0; i < units.Count; i++)
                {
                    units[i].Number = i + 1;
                    _result.Units.Add(units[i]);
                }

                foreach (PowerWireUnit unit in units)
                {
                    if (unit.Kind != PowerWireUnitKind.Spur)
                        continue;
                    _result.Warnings.Add(unit.Label + ": " + unit.Problem + "; its branch is kept as a plain drop.");
                    _result.WarningPoints.Add(unit.Junction);
                }

                foreach (PowerWireRun run in _result.Runs)
                {
                    if (run.Kind == PowerWireRunKind.Wire)
                        _result.Wires++;
                }

                _result.Ok = true;
            }

            // The points of a segment from the node nearer the root to the node farther from it.
            private static List<Vec2> FromRoot(DrainSegment segment)
            {
                List<Vec2> points = new List<Vec2>(segment.Points);
                points.Reverse();
                return points;
            }

            // ------------------------------------------------------------------ the tree as chains

            // A chain is the wire along one trunk: it starts at the first point of the segment and follows the
            // through branch of every junction to a unit at the end. Each junction is a station; its other branch
            // is either one unit (a hook) or a sub-trunk, which is a chain of its own starting at the junction.
            private Chain BuildChain(DrainSegment start)
            {
                Chain chain = new Chain();
                chain.Trunk.AddRange(FromRoot(start));
                DrainSegment current = start;
                while (true)
                {
                    DrainNode up = _tree.Nodes[current.UpNode];
                    if (up.Kind == DrainNodeKind.Unit)
                        break;

                    Vec2 junction = up.Point;
                    Vec2 arrival = (chain.Trunk[chain.Trunk.Count - 1] - chain.Trunk[chain.Trunk.Count - 2]).Normalized();
                    DrainSegment through;
                    DrainSegment branch;
                    DrainSegment pre = null;
                    if (!SplitJunction(up, arrival, out through, out branch, out pre))
                    {
                        Fail("A joint of " + up.Degree + " wires at " + At(up.Point)
                            + " is not supported. Nothing was changed.", up.Point);
                        return chain;
                    }

                    List<Vec2> throughPoints = through != null ? FromRoot(through) : null;
                    Station station = new Station
                    {
                        TrunkIndex = chain.Trunk.Count - 1,
                        Junction = junction,
                        Along = throughPoints != null ? (throughPoints[1] - junction).Normalized() : arrival,
                        TEnd = through == null
                    };

                    if (pre != null)
                    {
                        List<Vec2> prePath = FromRoot(pre);
                        station.PreBranch = prePath;
                        station.PreUnit = new PowerWireUnit { Terminal = prePath[prePath.Count - 1], Junction = junction };
                    }

                    if (_tree.Nodes[branch.UpNode].Kind == DrainNodeKind.Unit)
                    {
                        List<Vec2> path = FromRoot(branch);
                        station.Branch = path;
                        station.Unit = new PowerWireUnit
                        {
                            Terminal = path[path.Count - 1],
                            Junction = junction
                        };
                    }
                    else
                    {
                        station.Sub = BuildChain(branch);
                        if (_failed)
                            return chain;
                        _result.Notes.Add(
                            "The branch at " + At(junction) + " has junctions of its own: its units get a separate wire "
                            + "that starts at the trunk there.");
                    }

                    chain.Stations.Add(station);
                    if (station.TEnd)
                        break; // the wire ends at the T: both of its branches are units

                    for (int i = 1; i < throughPoints.Count; i++)
                        chain.Trunk.Add(throughPoints[i]);
                    current = through;
                }

                return chain;
            }

            // The first point after the junction of an outgoing segment, as a direction from the junction.
            private static Vec2 Leaving(DrainSegment segment, Vec2 junction)
            {
                return (FromRoot(segment)[1] - junction).Normalized();
            }

            private bool EndsAtUnit(DrainSegment segment)
            {
                return _tree.Nodes[segment.UpNode].Kind == DrainNodeKind.Unit;
            }

            // Two units facing each other across the trunk (user decision 06/12): a joint of four where two of the
            // outgoing wires end at a unit each and leave in opposite directions.
            private bool IsUnitCross(DrainNode node)
            {
                if (node.Degree != 4 || node.UpSegments.Count != 3)
                    return false;
                for (int i = 0; i < 3; i++)
                {
                    for (int j = i + 1; j < 3; j++)
                    {
                        DrainSegment a = _tree.Segments[node.UpSegments[i]];
                        DrainSegment b = _tree.Segments[node.UpSegments[j]];
                        if (EndsAtUnit(a) && EndsAtUnit(b) && Opposite(Leaving(a, node.Point), Leaving(b, node.Point)))
                            return true;
                    }
                }

                return false;
            }

            private bool Opposite(Vec2 a, Vec2 b)
            {
                return a.Dot(b) < 0 && Math.Abs(a.Cross(b)) <= _rightAngleLimit;
            }

            // Two units facing each other at the end of the trunk (user decision 13/12): both outgoing wires of a T end at
            // a unit, leave in opposite directions and each leaves the trunk at a right angle to the arrival.
            private bool IsUnitTEnd(DrainSegment a, DrainSegment b, Vec2 junction, Vec2 arrival)
            {
                if (!EndsAtUnit(a) || !EndsAtUnit(b))
                    return false;
                Vec2 first = Leaving(a, junction);
                Vec2 second = Leaving(b, junction);
                return Opposite(first, second)
                    && Math.Abs(arrival.Dot(first)) <= _rightAngleLimit
                    && Math.Abs(arrival.Dot(second)) <= _rightAngleLimit;
            }

            // True when the wire goes on straight through a junction: <along> within the angle limit of <arrival>.
            private bool StraightOn(Vec2 arrival, Vec2 along)
            {
                return arrival.Dot(along) > 0 && Math.Abs(arrival.Cross(along)) <= _rightAngleLimit;
            }

            // The through wire (the one that goes on straighter) and the branch of a T. At a cross of two facing units
            // the branch on the left of the trunk is the ordinary hook and the one on the right (pre) is reached first,
            // by a reversed hook whose slant comes before the unit. At a T end of two facing units through is null (the
            // wire ends there): pre is the unit on the right of the arrival, branch the one on the left. False for any
            // other joint.
            private bool SplitJunction(DrainNode up, Vec2 arrival, out DrainSegment through, out DrainSegment branch, out DrainSegment pre)
            {
                through = null;
                branch = null;
                pre = null;
                int count = up.UpSegments.Count;
                if (count != 2 && !(count == 3 && IsUnitCross(up)))
                    return false;

                List<DrainSegment> kids = new List<DrainSegment>();
                foreach (int s in up.UpSegments)
                    kids.Add(_tree.Segments[s]);

                if (count == 2 && IsUnitTEnd(kids[0], kids[1], up.Point, arrival))
                {
                    // A T end of two facing units (user decision 13/12): no through wire; the unit on the right of the
                    // arrival is reached first by the reversed hook, the one on the left by the closing drop.
                    bool firstRight = arrival.Cross(Leaving(kids[0], up.Point)) < 0;
                    pre = firstRight ? kids[0] : kids[1];
                    branch = firstRight ? kids[1] : kids[0];
                    return true;
                }

                int best = 0;
                for (int i = 1; i < kids.Count; i++)
                {
                    if (arrival.Dot(Leaving(kids[i], up.Point)) > arrival.Dot(Leaving(kids[best], up.Point)))
                        best = i;
                }

                through = kids[best];
                kids.RemoveAt(best);
                if (count == 2)
                {
                    branch = kids[0];
                    return true;
                }

                Vec2 first = Leaving(kids[0], up.Point);
                Vec2 second = Leaving(kids[1], up.Point);
                if (!EndsAtUnit(kids[0]) || !EndsAtUnit(kids[1]) || !Opposite(first, second))
                    return false;

                Vec2 along = Leaving(through, up.Point);
                bool firstOnRight = along.Cross(first) < 0;
                pre = firstOnRight ? kids[0] : kids[1];
                branch = firstOnRight ? kids[1] : kids[0];
                return true;
            }

            private void Fail(string message, Vec2 point)
            {
                _failed = true;
                _result.Ok = false;
                _result.Error = message;
                _result.ErrorPoints.Add(point);
            }

            // ------------------------------------------------------------------ the wire of one chain

            private static double Length(IList<Vec2> points, int from, int to)
            {
                double total = 0;
                for (int i = from; i < to; i++)
                    total += points[i].DistanceTo(points[i + 1]);
                return total;
            }

            private void Evaluate(Chain chain)
            {
                List<Vec2> trunk = chain.Trunk;
                int count = trunk.Count;
                Station last = chain.Stations.Count > 0 ? chain.Stations[chain.Stations.Count - 1] : null;

                // The trunk end is a unit unless it is a short overshoot past the last junction. At a T end of two
                // facing units the chain ends at the junction itself: there is no trunk end.
                bool endUnit = true;
                PowerWireRun tailSpur = null;
                if (last != null && last.TEnd)
                {
                    endUnit = false;
                }
                else if (last != null)
                {
                    double tail = Length(trunk, last.TrunkIndex, count - 1);
                    double least = Math.Max(_settings.EndUnitTail, _settings.HookSize + PowerWireSettings.HookMargin);
                    endUnit = tail >= least - 1e-9;
                    Vec2 arrival = (trunk[last.TrunkIndex] - trunk[last.TrunkIndex - 1]).Normalized();
                    if (!endUnit && StraightOn(arrival, last.Along))
                    {
                        _result.Notes.Add(
                            "The trunk end " + Num(tail) + " mm beyond the junction at " + At(last.Junction)
                            + " is shorter than " + Num(least) + " mm: it is taken as an overshoot and trimmed there.");
                    }
                    else if (!endUnit)
                    {
                        // A short end that turns at the junction is a unit's branch, not an overshoot: keep the unit
                        // wired by a plain drop (a spur, warned) rather than trimming it away.
                        List<Vec2> path = trunk.GetRange(last.TrunkIndex, count - last.TrunkIndex);
                        Station view = new Station { Junction = last.Junction, Along = arrival, Branch = path };
                        chain.EndUnit = new PowerWireUnit
                        {
                            Kind = PowerWireUnitKind.Spur,
                            Terminal = trunk[count - 1],
                            Junction = last.Junction,
                            Problem = "its branch turns off the end of the trunk and is " + Num(tail)
                                + " mm, shorter than a trunk end (" + Num(least) + " mm)",
                            Text = DropText(view)
                        };
                        tailSpur = new PowerWireRun { Kind = PowerWireRunKind.Spur };
                        tailSpur.Points.AddRange(path);
                    }
                }

                if (endUnit)
                {
                    Vec2 end = trunk[count - 1];
                    Vec2 back = (trunk[count - 2] - end).Normalized();
                    chain.EndUnit = new PowerWireUnit
                    {
                        Kind = PowerWireUnitKind.TrunkEnd,
                        Terminal = end,
                        Junction = end,
                        Text = PlaceText(end, back, back.Left)
                    };
                }

                int lastVertex = endUnit ? count - 1 : last.TrunkIndex;
                Dictionary<int, Station> byIndex = new Dictionary<int, Station>();
                foreach (Station station in chain.Stations)
                    byIndex[station.TrunkIndex] = station;

                List<Vec2> wire = new List<Vec2>();
                List<PowerWireRun> spurs = new List<PowerWireRun>();
                if (tailSpur != null)
                    spurs.Add(tailSpur);
                for (int k = 0; k <= lastVertex; k++)
                {
                    wire.Add(trunk[k]);
                    Station st;
                    if (!byIndex.TryGetValue(k, out st) || st.Sub != null)
                        continue;

                    if (st.PreUnit != null)
                        AddReversedHook(trunk, byIndex, st, k, wire, spurs);

                    if (k == lastVertex)
                    {
                        // The last unit of the wire: down the branch and stop.
                        for (int i = 1; i < st.Branch.Count; i++)
                            wire.Add(st.Branch[i]);
                        st.Unit.Kind = PowerWireUnitKind.Drop;
                        st.Unit.Text = DropText(st);
                        continue;
                    }

                    List<Vec2> bent;
                    string problem = HookProblem(trunk, st, k, wire, out bent);
                    if (problem != null)
                    {
                        st.Unit.Kind = PowerWireUnitKind.Spur;
                        st.Unit.Problem = problem;
                        st.Unit.Text = DropText(st);
                        PowerWireRun spur = new PowerWireRun { Kind = PowerWireRunKind.Spur };
                        spur.Points.AddRange(st.Branch);
                        spurs.Add(spur);
                        continue;
                    }

                    if (bent != null)
                    {
                        // A bent branch (docs/POWER_BENT_PLAN.md): down the branch as drawn, the slant at the unit, the
                        // rise parallel to the branch back to the trunk. The text goes beside the rise leg that meets the
                        // trunk (O1 -> R), outside the hook (user decision 14/12).
                        for (int i = 1; i < bent.Count; i++)
                            wire.Add(bent[i]);
                        Vec2 firstLeg = (bent[1] - bent[0]).Normalized();
                        st.Unit.Kind = PowerWireUnitKind.Hook;
                        st.Unit.Text = PlaceText(bent[bent.Count - 2], -firstLeg, st.Along);
                        _result.Hooks++;
                        continue;
                    }

                    Vec2 toUnit = (st.Branch[1] - st.Junction).Normalized();
                    double length = st.Junction.DistanceTo(st.Branch[1]);
                    List<Vec2> hook = HookPoints(st.Junction, st.Along, toUnit, length, _settings.HookSize);
                    wire.Add(hook[1]);
                    wire.Add(hook[2]);
                    wire.Add(hook[3]);
                    st.Unit.Kind = PowerWireUnitKind.Hook;
                    st.Unit.Text = PlaceText(hook[2], -toUnit, st.Along);
                    _result.Hooks++;
                }

                PowerWireRun run = new PowerWireRun { Kind = PowerWireRunKind.Wire };
                run.Points.AddRange(Simplify(wire));
                _result.Runs.Add(run);
                _result.Runs.AddRange(spurs);

                foreach (Station station in chain.Stations)
                {
                    if (station.Sub != null)
                        Evaluate(station.Sub);
                }
            }

            // The unit reached first at a cross of two facing units (user decision 06/12). The wire, which has just
            // reached the junction X, instead leaves the trunk one hook size s before X, runs parallel to the branch to
            // s short of the unit, slants 45 degrees into the unit's terminal and goes straight back to X, from where
            // the other unit's hook (or drop) follows on the same straight line. When the reversed hook does not fit,
            // the unit keeps a plain drop (a spur) and the wire stays on the trunk.
            private void AddReversedHook(
                List<Vec2> trunk, Dictionary<int, Station> byIndex, Station st, int k, List<Vec2> wire, List<PowerWireRun> spurs)
            {
                double size = _settings.HookSize;
                double least = size + PowerWireSettings.HookMargin;
                List<Vec2> path = st.PreBranch;
                string problem = null;
                Vec2 toUnit = path.Count >= 2 ? (path[1] - st.Junction).Normalized() : new Vec2(0, 0);
                double length = path.Count >= 2 ? st.Junction.DistanceTo(path[1]) : 0;
                if (path.Count != 2)
                {
                    problem = "its branch has a bend";
                }
                else if (length < least)
                {
                    problem = "its branch is " + Num(length) + " mm, shorter than the hook needs (" + Num(least) + " mm)";
                }
                else if (Math.Abs(st.Along.Dot(toUnit)) > _rightAngleLimit)
                {
                    problem = "its branch does not leave the trunk at a right angle";
                }
                else
                {
                    // Room on the trunk before the junction: the hook size, plus the previous unit's hook when the
                    // previous vertex is a junction with one.
                    Station previous;
                    bool previousHook = byIndex.TryGetValue(k - 1, out previous) && previous.Sub == null;
                    double needed = least + (previousHook ? size : 0);
                    double before = k > 0 ? trunk[k - 1].DistanceTo(trunk[k]) : 0;
                    if (before < needed - 1e-9)
                    {
                        problem = "the previous bend or junction is " + Num(before) + " mm back along the trunk, closer than the hook needs ("
                            + Num(needed) + " mm)";
                    }
                }

                if (problem != null)
                {
                    st.PreUnit.Kind = PowerWireUnitKind.Spur;
                    st.PreUnit.Problem = problem;
                    Station view = new Station { Junction = st.Junction, Along = st.Along, Branch = path };
                    st.PreUnit.Text = DropText(view);
                    PowerWireRun spur = new PowerWireRun { Kind = PowerWireRunKind.Spur };
                    spur.Points.AddRange(path);
                    spurs.Add(spur);
                    return;
                }

                Vec2 leave = st.Junction - st.Along * size;
                Vec2 slantStart = leave + toUnit * (length - size);
                Vec2 terminal = path[1];
                wire.RemoveAt(wire.Count - 1); // the junction: the wire comes back to it from the unit
                wire.Add(leave);
                wire.Add(slantStart);
                wire.Add(terminal);
                wire.Add(st.Junction);
                st.PreUnit.Kind = PowerWireUnitKind.Hook;
                st.PreUnit.Text = PlaceText(slantStart, -toUnit, -st.Along);
                _result.Hooks++;
            }

            // Why the hook cannot be drawn at a junction, or null when it can. For a branch with bends, <bent> gets the
            // hook's points (BentHookPoints) when it can be drawn; a straight branch leaves it null.
            private string HookProblem(List<Vec2> trunk, Station st, int index, List<Vec2> wire, out List<Vec2> bent)
            {
                bent = null;
                double least = _settings.HookSize + PowerWireSettings.HookMargin;
                if (st.Branch.Count != 2)
                    return BentHookProblem(trunk, st, index, wire, out bent);

                double length = st.Junction.DistanceTo(st.Branch[1]);
                if (length < least)
                {
                    return "its branch is " + Num(length) + " mm, shorter than the hook needs (" + Num(least) + " mm)";
                }

                Vec2 toUnit = (st.Branch[1] - st.Junction).Normalized();
                if (Math.Abs(st.Along.Dot(toUnit)) > _rightAngleLimit)
                    return "its branch does not leave the trunk at a right angle";

                return NextJunctionProblem(trunk, index);
            }

            private string NextJunctionProblem(List<Vec2> trunk, int index)
            {
                double least = _settings.HookSize + PowerWireSettings.HookMargin;
                double next = trunk[index].DistanceTo(trunk[index + 1]);
                if (next < least)
                {
                    return "the next bend or junction is " + Num(next) + " mm along the trunk, closer than the hook needs ("
                        + Num(least) + " mm)";
                }

                return null;
            }

            // The rules of a hook along a bent branch (docs/POWER_BENT_PLAN.md section 2): the first leg at a right angle
            // to the trunk, every bend within the angle limit of a right angle, every rise leg at least the margin long,
            // room on the trunk, and the rise clear of every other wire.
            private string BentHookProblem(List<Vec2> trunk, Station st, int index, List<Vec2> wire, out List<Vec2> bent)
            {
                bent = null;
                double size = _settings.HookSize;
                double margin = PowerWireSettings.HookMargin;
                List<Vec2> branch = Simplify(st.Branch);
                int n = branch.Count - 1;
                if (n < 1)
                    return "its branch has no length";

                Vec2 first = (branch[1] - branch[0]).Normalized();
                if (Math.Abs(st.Along.Dot(first)) > _rightAngleLimit)
                    return "its branch does not leave the trunk at a right angle";

                for (int i = 1; i < n; i++)
                {
                    Vec2 dIn = (branch[i] - branch[i - 1]).Normalized();
                    Vec2 dOut = (branch[i + 1] - branch[i]).Normalized();
                    double dot = dIn.Dot(dOut);
                    if (Math.Abs(dot) > _rightAngleLimit)
                    {
                        double turn = Math.Acos(Math.Max(-1.0, Math.Min(1.0, dot))) * 180.0 / Math.PI;
                        return "its branch bends by " + Num(turn) + " degrees at " + At(branch[i])
                            + "; a hook needs right-angle bends";
                    }
                }

                // The rise corners from the unit back to the trunk: X(n) = Q, X(n-1) ... X(1) = O(n-1) ... O1, X(0) = R;
                // in the hook's points X(j) is at 2n + 1 - j. Rise leg k runs from X(k) to X(k-1), beside leg k.
                List<Vec2> hook = BentHookPoints(branch, st.Along, size);
                for (int k = 1; k <= n; k++)
                {
                    Vec2 d = (branch[k] - branch[k - 1]).Normalized();
                    double legLength = branch[k - 1].DistanceTo(branch[k]);
                    double rise = (hook[2 * n + 1 - k] - hook[2 * n + 2 - k]).Dot(d);
                    if (rise >= margin - 1e-9)
                        continue;
                    if (n == 1)
                    {
                        return "its branch is " + Num(legLength) + " mm, shorter than the hook needs ("
                            + Num(size + margin) + " mm)";
                    }

                    return "leg " + k.ToString(CultureInfo.InvariantCulture) + " of its branch is " + Num(legLength)
                        + " mm, too short for the hook beside it (" + Num(legLength - rise + margin) + " mm)";
                }

                string next = NextJunctionProblem(trunk, index);
                if (next != null)
                    return next;

                // Clearance: no rise leg within the margin of another wire. The last rise leg ends on the trunk at R, so
                // it is tested short of R by the margin.
                for (int k = n; k >= 1; k--)
                {
                    Vec2 from = hook[2 * n + 1 - k];
                    Vec2 to = hook[2 * n + 2 - k];
                    if (k == 1)
                        to = to + (from - to).Normalized() * margin;
                    Vec2 at;
                    if (Touches(from, to, wire, margin, out at))
                        return "the hook beside its bent branch would cross or touch another wire at " + At(at);
                }

                bent = hook;
                return null;
            }

            // True when the segment comes closer than <limit> to any path of the tree or to the wire built so far.
            private bool Touches(Vec2 from, Vec2 to, List<Vec2> wire, double limit, out Vec2 at)
            {
                at = from;
                foreach (DrainSegment segment in _tree.Segments)
                {
                    for (int i = 0; i + 1 < segment.Points.Count; i++)
                    {
                        if (RefrigCleaner.SegmentDistance(from, to, segment.Points[i], segment.Points[i + 1], out at) < limit - 1e-6)
                            return true;
                    }
                }

                for (int i = 0; i + 1 < wire.Count; i++)
                {
                    if (RefrigCleaner.SegmentDistance(from, to, wire[i], wire[i + 1], out at) < limit - 1e-6)
                        return true;
                }

                at = from;
                return false;
            }

            // The text beside a unit's last leg: <base> is the end of the leg, <toward> the unit vector along the leg
            // toward the trunk, <side> the side of the leg the text goes on.
            private PowerWireText PlaceText(Vec2 baseAt, Vec2 toward, Vec2 side)
            {
                double height = _settings.TextHeight;
                Vec2 reading = toward;
                double angle = reading.Angle;
                bool flipped = angle > Math.PI / 2 + 1e-9 || angle <= -Math.PI / 2 + 1e-9;
                if (flipped)
                    reading = -reading;

                // The text body spans one text height from its baseline toward the reading direction's left; it is
                // one height away from the leg, on the chosen side.
                double across = height + (reading.Left.Dot(side) > 0 ? 0 : height);
                Vec2 anchor = baseAt + toward * (height * PowerWireSettings.TextLead) + side * across;
                double rotation = reading.Angle;
                if (rotation < 0)
                    rotation += 2 * Math.PI;
                return new PowerWireText { Anchor = anchor, Rotation = rotation, RightJustified = flipped };
            }

            // The text of a unit that has no rise leg: beside the last leg of its branch, on the side the wire goes on.
            private PowerWireText DropText(Station st)
            {
                Vec2 terminal = st.Branch[st.Branch.Count - 1];
                Vec2 toward = (st.Branch[st.Branch.Count - 2] - terminal).Normalized();
                Vec2 side = Math.Abs(toward.Dot(st.Along)) < 0.5 ? st.Along : toward.Left;
                return PlaceText(terminal, toward, side);
            }

            // The units of a chain in series order: down the trunk, a branch's unit at its junction, a sub-trunk's
            // units where it starts, and the trunk end last.
            private static void Collect(Chain chain, List<PowerWireUnit> units)
            {
                foreach (Station station in chain.Stations)
                {
                    if (station.Sub != null)
                    {
                        Collect(station.Sub, units);
                        continue;
                    }

                    if (station.PreUnit != null)
                        units.Add(station.PreUnit);
                    units.Add(station.Unit);
                }

                if (chain.EndUnit != null)
                    units.Add(chain.EndUnit);
            }
        }
    }
}
