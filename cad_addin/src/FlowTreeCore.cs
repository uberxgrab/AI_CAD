using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

namespace HvacAiCadAddin.Sizing
{
    // AutoCAD-free flow tree shared by the duct sizing (phase A1) and the planned water sizing (phase B):
    // a tree grown from a root (fan / AHU, plant) over undirected edges, flow demands at nodes (terminals),
    // flow accumulated toward the root, and a role per segment. Flows are in any one unit the caller picks.
    // The "segment" of a node is the edge between it and its parent; the root has none.

    public enum FlowReadingKind
    {
        /// <summary>A volume flow (CMH, m3/h, L/s, LPM); Value is in m3/h.</summary>
        Volume,
        /// <summary>A thermal capacity; Value is in kW.</summary>
        Kw
    }

    /// <summary>One number with a flow unit found in a text.</summary>
    public sealed class FlowReading
    {
        public FlowReadingKind Kind;
        /// <summary>m3/h for Volume, kW for Kw.</summary>
        public double Value;
        /// <summary>The unit as written, upper case: CMH, M3/H, L/S, LPM, KW.</summary>
        public string Unit;
        /// <summary>True for an air unit (CMH, m3/h, L/s); LPM is a water unit.</summary>
        public bool IsAir;
        /// <summary>The number and the unit exactly as written, and where the number starts in the cleaned text (FindAll only; HVACSUMTEXT).</summary>
        public string Written;
        public string WrittenUnit;
        public int Index;
    }

    /// <summary>
    /// Reads flows out of the text of a block name, a block's text, a label or typed input (shared by the duct
    /// sizing and the planned water sizing): "1200CMH", "540M3/H", "4500 m3/h", "250 L/s", "6.32 LPM", "15 kw".
    /// A number without a unit is not a reading. A comma followed by exactly three digits is a thousands
    /// separator ("1,200 CMH"), any other comma is a decimal point; a dot is always a decimal point.
    /// </summary>
    public static class FlowText
    {
        private static readonly Regex Reading = new Regex(
            @"(?<![\d.,])(\d{1,3}(?:,\d{3})+(?:\.\d+)?|\d+(?:[.,]\d+)?)\s*(cmh|m3/hr|m3/h|m³/h|m3h|l/sec|l/s|lps|lpm|l/min|kw)(?![a-z0-9])",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>Drops MTEXT format codes (font and height changes, paragraph breaks) and braces.</summary>
        public static string Clean(string text)
        {
            if (string.IsNullOrEmpty(text))
                return "";
            string clean = Regex.Replace(text, @"\\[fFcCHhQqWwTtAa][^;]*;", " ");
            clean = clean.Replace("\\P", " ").Replace("\\p", " ").Replace("\\~", " ").Replace("%%U", "").Replace("%%u", "");
            clean = clean.Replace("{", " ").Replace("}", " ");
            return clean;
        }

        /// <summary>Every reading in the text, in order.</summary>
        public static List<FlowReading> FindAll(string text)
        {
            List<FlowReading> found = new List<FlowReading>();
            foreach (Match match in Reading.Matches(Clean(text)))
            {
                double number;
                if (!TryNumber(match.Groups[1].Value, out number))
                    continue;
                string unit = match.Groups[2].Value.ToUpperInvariant().Replace("³", "3");
                FlowReading reading = new FlowReading
                {
                    Unit = unit, Written = match.Groups[1].Value, WrittenUnit = match.Groups[2].Value, Index = match.Index
                };
                switch (unit)
                {
                    case "CMH":
                    case "M3/H":
                    case "M3/HR":
                    case "M3H":
                        reading.Kind = FlowReadingKind.Volume;
                        reading.Value = number;
                        reading.IsAir = true;
                        break;
                    case "L/S":
                    case "L/SEC":
                    case "LPS":
                        reading.Kind = FlowReadingKind.Volume;
                        reading.Value = number * 3.6;
                        reading.IsAir = true;
                        break;
                    case "LPM":
                    case "L/MIN":
                        reading.Kind = FlowReadingKind.Volume;
                        reading.Value = number * 0.06;
                        reading.IsAir = false;
                        break;
                    default:
                        reading.Kind = FlowReadingKind.Kw;
                        reading.Value = number;
                        break;
                }

                found.Add(reading);
            }

            return found;
        }

        /// <summary>The first airflow (CMH, m3/h, L/s) in the text, in m3/h.</summary>
        public static bool TryAirflow(string text, out double cmh)
        {
            foreach (FlowReading reading in FindAll(text))
            {
                if (reading.Kind == FlowReadingKind.Volume && reading.IsAir)
                {
                    cmh = reading.Value;
                    return true;
                }
            }

            cmh = 0;
            return false;
        }

        /// <summary>
        /// Typed airflow: "800" (CMH when no unit is given), "800 CMH", "250 L/s", "1,200". A negative or non-numeric
        /// input is refused.
        /// </summary>
        public static bool TryTypedAirflow(string text, out double cmh)
        {
            cmh = 0;
            string trimmed = (text ?? "").Trim();
            if (trimmed.Length == 0)
                return false;
            if (TryAirflow(trimmed, out cmh))
                return true;
            double number;
            if (!TryNumber(trimmed, out number) || number < 0)
                return false;
            cmh = number;
            return true;
        }

        /// <summary>
        /// The first water reading in the text (water sizing): a thermal capacity (kW), else a water volume (LPM, L/min).
        /// A volume in m3/h or L/s is an air unit here (the FCU block that says 390 m3/h means its fan), so it is not read.
        /// </summary>
        public static bool TryWater(string text, out FlowReading reading)
        {
            List<FlowReading> all = FindAll(text);
            foreach (FlowReading item in all)
            {
                if (item.Kind == FlowReadingKind.Kw)
                {
                    reading = item;
                    return true;
                }
            }

            foreach (FlowReading item in all)
            {
                if (item.Kind == FlowReadingKind.Volume && !item.IsAir)
                {
                    reading = item;
                    return true;
                }
            }

            reading = null;
            return false;
        }

        /// <summary>
        /// Typed water demand: "2.2" (kW when no unit is given), "2.2 kW", "6.3 LPM", "1.5 m3/h" (water when typed). A
        /// negative or non-numeric input is refused.
        /// </summary>
        public static bool TryTypedWater(string text, out FlowReading reading)
        {
            reading = null;
            string trimmed = (text ?? "").Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith("-", StringComparison.Ordinal))
                return false;
            List<FlowReading> all = FindAll(trimmed);
            if (all.Count > 0)
            {
                reading = all[0];
                return true;
            }

            double number;
            if (!TryNumber(trimmed, out number) || number < 0)
                return false;
            reading = new FlowReading { Kind = FlowReadingKind.Kw, Value = number, Unit = "KW" };
            return true;
        }

        internal static bool TryNumber(string text, out double value)
        {
            string t = text.Trim();
            if (Regex.IsMatch(t, @"^\d{1,3}(,\d{3})+(\.\d+)?$"))
                t = t.Replace(",", "");
            else
                t = t.Replace(',', '.');
            return double.TryParse(t, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value);
        }
    }

    /// <summary>
    /// What one typed text did to the rows of a sizing table (the multi-row edit of HVACDUCTLINE, HVACWATERSIZE and HVACMEPRISER,
    /// docs/SIZING_TABLE_EDIT_PLAN.md): the same value goes to the same column of every selected row; a text that is not valid
    /// changes nothing; a row that cannot take the value is skipped.
    /// </summary>
    public sealed class TableEditResult
    {
        /// <summary>False: the text is not valid for the column and nothing changed.</summary>
        public bool Valid = true;
        /// <summary>The rows set (or cleared back to the calculated value), in the order given.</summary>
        public readonly List<int> Edited = new List<int>();
        /// <summary>The rows that cannot take the value (an inline diffuser has no flexible duct, a bare number on a rectangular duct).</summary>
        public readonly List<int> Skipped = new List<int>();

        public static TableEditResult Invalid()
        {
            return new TableEditResult { Valid = false };
        }

        /// <summary>"Edited 3 rows, skipped 1." (extraSkipped: cells the table skipped before, such as cells of another column).</summary>
        public string Status(int extraSkipped = 0)
        {
            if (!Valid)
                return "Not a valid value for this column: nothing changed.";
            return string.Format(CultureInfo.InvariantCulture, "Edited {0} rows, skipped {1}.", Edited.Count, Skipped.Count + extraSkipped);
        }
    }

    public enum FlowRole
    {
        /// <summary>Flow at least the main share of the root flow.</summary>
        Main,
        /// <summary>Everything else.</summary>
        Branch,
        /// <summary>A leaf segment (connects a terminal) that is not main.</summary>
        End
    }

    public sealed class FlowNode
    {
        public FlowNode(int id)
        {
            Id = id;
            Parent = -1;
            Children = new List<int>();
        }

        public int Id { get; private set; }
        public int Parent { get; internal set; }
        public List<int> Children { get; private set; }
        public int Depth { get; internal set; }
        public bool Reached { get; internal set; }

        /// <summary>Flow drawn at this node (terminal); meaningful when HasDemand.</summary>
        public double Demand { get; internal set; }
        public bool HasDemand { get; internal set; }

        /// <summary>Own demand plus every demand below it (after Accumulate).</summary>
        public double Flow { get; internal set; }
        public FlowRole Role { get; internal set; }
        public bool IsLeaf { get { return Children.Count == 0; } }
    }

    public sealed class FlowTree
    {
        private readonly FlowNode[] nodes;
        private readonly List<int> order = new List<int>();

        private FlowTree(int count, int root)
        {
            nodes = new FlowNode[count];
            for (int i = 0; i < count; i++)
                nodes[i] = new FlowNode(i);
            Root = root;
            Loops = new List<int>();
            Unreached = new List<int>();
            MissingLeaves = new List<int>();
        }

        public int Root { get; private set; }
        public int Count { get { return nodes.Length; } }
        public FlowNode this[int id] { get { return nodes[id]; } }

        /// <summary>Reached nodes, parents before children (breadth first from the root).</summary>
        public IList<int> Order { get { return order; } }

        /// <summary>Indices of the edges left out because they close a loop (or join a node to itself).</summary>
        public List<int> Loops { get; private set; }

        /// <summary>Nodes the root does not reach (separate parts of the network).</summary>
        public List<int> Unreached { get; private set; }

        /// <summary>Reached leaves that have no demand (no flow data).</summary>
        public List<int> MissingLeaves { get; private set; }

        /// <summary>Flow at the root after Accumulate.</summary>
        public double RootFlow { get { return nodes[Root].Flow; } }

        /// <summary>Sum of the demands of the reached nodes after Accumulate (equals RootFlow).</summary>
        public double TerminalTotal { get; private set; }

        /// <summary>Grows the tree from root over undirected edges (pairs of node ids, edge index = list position).</summary>
        public static FlowTree Build(int nodeCount, IList<KeyValuePair<int, int>> edges, int root)
        {
            if (root < 0 || root >= nodeCount)
                throw new ArgumentOutOfRangeException("root");

            FlowTree tree = new FlowTree(nodeCount, root);
            List<int>[] adjacent = new List<int>[nodeCount];
            for (int i = 0; i < nodeCount; i++)
                adjacent[i] = new List<int>();
            for (int e = 0; e < edges.Count; e++)
            {
                int a = edges[e].Key;
                int b = edges[e].Value;
                if (a < 0 || a >= nodeCount || b < 0 || b >= nodeCount)
                    throw new ArgumentOutOfRangeException("edges");
                adjacent[a].Add(e);
                if (b != a)
                    adjacent[b].Add(e);
            }

            bool[] treeEdge = new bool[edges.Count];
            tree.nodes[root].Reached = true;
            tree.order.Add(root);
            for (int head = 0; head < tree.order.Count; head++)
            {
                FlowNode node = tree.nodes[tree.order[head]];
                foreach (int e in adjacent[node.Id])
                {
                    int other = edges[e].Key == node.Id ? edges[e].Value : edges[e].Key;
                    FlowNode next = tree.nodes[other];
                    if (next.Reached || other == node.Id)
                        continue;
                    next.Reached = true;
                    next.Parent = node.Id;
                    next.Depth = node.Depth + 1;
                    node.Children.Add(other);
                    treeEdge[e] = true;
                    tree.order.Add(other);
                }
            }

            for (int e = 0; e < edges.Count; e++)
            {
                if (!treeEdge[e] && tree.nodes[edges[e].Key].Reached && tree.nodes[edges[e].Value].Reached)
                    tree.Loops.Add(e);
            }

            for (int i = 0; i < nodeCount; i++)
            {
                if (!tree.nodes[i].Reached)
                    tree.Unreached.Add(i);
            }

            return tree;
        }

        /// <summary>Sets the flow drawn at a node (a terminal).</summary>
        public void SetDemand(int id, double flow)
        {
            nodes[id].Demand = flow;
            nodes[id].HasDemand = true;
        }

        /// <summary>
        /// Adds the demands toward the root, lists the leaves without data and gives each segment a role:
        /// Main when its flow is at least mainShare of the root flow, else End for a leaf, else Branch.
        /// A missing demand counts as 0.
        /// </summary>
        public void Accumulate(double mainShare)
        {
            MissingLeaves.Clear();
            TerminalTotal = 0;
            for (int i = order.Count - 1; i >= 0; i--)
            {
                FlowNode node = nodes[order[i]];
                double flow = node.HasDemand ? node.Demand : 0;
                foreach (int child in node.Children)
                    flow += nodes[child].Flow;
                node.Flow = flow;
                if (node.HasDemand)
                    TerminalTotal += node.Demand;
                else if (node.IsLeaf && node.Id != Root)
                    MissingLeaves.Add(node.Id);
            }

            MissingLeaves.Reverse();
            double rootFlow = nodes[Root].Flow;
            foreach (int id in order)
            {
                FlowNode node = nodes[id];
                if (id == Root)
                    continue;
                if (rootFlow > 0 && node.Flow >= mainShare * rootFlow - 1e-12)
                    node.Role = FlowRole.Main;
                else
                    node.Role = node.IsLeaf ? FlowRole.End : FlowRole.Branch;
            }
        }
    }

    /// <summary>Matches values given by position (an AI's airflow or load for a terminal) to the terminals of a network.</summary>
    public static class TerminalMatch
    {
        /// <summary>
        /// For each given point (x, y) the index of the terminal it names, or -1: the nearest terminal within the tolerance, a terminal
        /// taking at most one given point (the closest pairs first). The given points left at -1 are the unmatched ones.
        /// </summary>
        public static int[] Assign(IList<double[]> terminals, IList<double[]> given, double tolerance)
        {
            int[] result = new int[given.Count];
            for (int i = 0; i < result.Length; i++)
                result[i] = -1;

            List<double[]> pairs = new List<double[]>();
            for (int g = 0; g < given.Count; g++)
            {
                for (int t = 0; t < terminals.Count; t++)
                {
                    double dx = given[g][0] - terminals[t][0];
                    double dy = given[g][1] - terminals[t][1];
                    double distance = Math.Sqrt(dx * dx + dy * dy);
                    if (distance <= tolerance)
                        pairs.Add(new[] { distance, g, t });
                }
            }

            pairs.Sort((a, b) => a[0] != b[0] ? a[0].CompareTo(b[0]) : (a[1] != b[1] ? a[1].CompareTo(b[1]) : a[2].CompareTo(b[2])));
            bool[] taken = new bool[terminals.Count];
            foreach (double[] pair in pairs)
            {
                int g = (int)pair[1];
                int t = (int)pair[2];
                if (result[g] >= 0 || taken[t])
                    continue;
                result[g] = t;
                taken[t] = true;
            }

            return result;
        }
    }
}
