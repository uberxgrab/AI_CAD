using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using HvacAiCadAddin.Ducts;
using HvacAiCadAddin.Pipes;

namespace HvacAiCadAddin.Sizing
{
    // AutoCAD-free core of HVACWATERSIZE (phase B2 of docs/SIZING_REVIEW_PLAN.md, section 3.B): the welded pipe network of
    // PipeNetwork reduced to a tree of "segments" (a segment runs between two nodes where the pipe ends or branches;
    // corners do not split it), the tree sized by WaterSizer (WaterSizingCore.cs), the result mapped back to the edges of
    // the network and to one layer per size, and the saved options. Nothing here touches the drawing.

    /// <summary>One row of the table: a piece of pipe between two nodes (corners passed), sized as a whole.</summary>
    public sealed class WaterSegment
    {
        /// <summary>0-based; S1 is the segment next to the root (the plant), then breadth first.</summary>
        public int Index;
        /// <summary>The node (of the reduced tree) at the far end, away from the root.</summary>
        public int Node;
        public int Parent;
        /// <summary>The PipeNetwork edges of the segment.</summary>
        public readonly List<int> Edges = new List<int>();
        public double Length;
        /// <summary>The centre line from the root end to the far end.</summary>
        public readonly List<Vec2> Points = new List<Vec2>();
    }

    /// <summary>
    /// A pipe network seen as a tree from the root. Nodes of the tree are the network nodes that are the root, a free end
    /// or a joint of three or more pipes; the pipes between them (through corners) are the segments. Terminals are the
    /// leaves. Loops, and parts the root does not reach, are left out and counted.
    /// </summary>
    public sealed class WaterNetwork
    {
        private readonly List<KeyValuePair<int, int>> reducedEdges = new List<KeyValuePair<int, int>>();
        private int rootReduced;
        private int nodeCount;

        public PipeNetwork Net { get; private set; }
        public int RootNetNode { get; private set; }
        /// <summary>The tree without demands (structure only; sizing builds its own with NewTree).</summary>
        public FlowTree Tree { get; private set; }
        public List<WaterSegment> Segments { get; private set; }
        /// <summary>Reduced node ids of the leaves, in tree order (the terminals).</summary>
        public List<int> Terminals { get; private set; }
        /// <summary>The position of each terminal.</summary>
        public List<Vec2> TerminalPoints { get; private set; }
        /// <summary>Segment index per reduced node id (-1 for the root and unreached nodes).</summary>
        public int[] SegmentOfNode { get; private set; }
        /// <summary>Network edges not in any segment: they close a loop or are not connected to the root.</summary>
        public List<int> UnsizedEdges { get; private set; }
        /// <summary>Of those, the edges the root does not reach.</summary>
        public int UnreachedEdges { get; private set; }

        /// <summary>The network node nearest to a point (-1 when the network has no node).</summary>
        public static int NearestNode(PipeNetwork net, Vec2 point)
        {
            int best = -1;
            double bestDistance = double.MaxValue;
            foreach (NetworkNode node in net.Nodes)
            {
                if (node.Degree == 0)
                    continue;
                double distance = node.Point.DistanceTo(point);
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    best = node.Index;
                }
            }

            return best;
        }

        public static WaterNetwork Build(PipeNetwork net, int rootNetNode)
        {
            WaterNetwork network = new WaterNetwork { Net = net, RootNetNode = rootNetNode };
            int[] reducedOf = new int[net.Nodes.Count];
            List<int> netOf = new List<int>();
            for (int i = 0; i < reducedOf.Length; i++)
            {
                reducedOf[i] = -1;
                NetworkNode node = net.Nodes[i];
                if (node.Degree > 0 && (i == rootNetNode || node.Degree != 2))
                {
                    reducedOf[i] = netOf.Count;
                    netOf.Add(i);
                }
            }

            network.nodeCount = netOf.Count;
            network.rootReduced = reducedOf[rootNetNode];
            if (network.rootReduced < 0)
                throw new ArgumentException("The root is not a node of the network.");

            List<List<int>> chains = new List<List<int>>();
            List<List<Vec2>> chainPoints = new List<List<Vec2>>();
            bool[] visited = new bool[net.Edges.Count];
            foreach (int start in netOf)
            {
                foreach (int first in net.Nodes[start].Edges)
                {
                    if (visited[first])
                        continue;
                    List<int> chain = new List<int> { first };
                    List<Vec2> points = new List<Vec2> { net.Nodes[start].Point };
                    visited[first] = true;
                    int node = net.Edges[first].OtherNode(start);
                    int via = first;
                    while (reducedOf[node] < 0)
                    {
                        points.Add(net.Nodes[node].Point);
                        NetworkNode corner = net.Nodes[node];
                        int next = corner.Edges[0] == via ? corner.Edges[1] : corner.Edges[0];
                        if (visited[next])
                            break;
                        visited[next] = true;
                        chain.Add(next);
                        via = next;
                        node = net.Edges[next].OtherNode(node);
                    }

                    if (reducedOf[node] < 0)
                        continue;
                    points.Add(net.Nodes[node].Point);
                    network.reducedEdges.Add(new KeyValuePair<int, int>(reducedOf[start], reducedOf[node]));
                    chains.Add(chain);
                    chainPoints.Add(points);
                }
            }

            network.Tree = FlowTree.Build(network.nodeCount, network.reducedEdges, network.rootReduced);
            network.Segments = new List<WaterSegment>();
            network.Terminals = new List<int>();
            network.TerminalPoints = new List<Vec2>();
            network.SegmentOfNode = new int[network.nodeCount];
            for (int i = 0; i < network.SegmentOfNode.Length; i++)
                network.SegmentOfNode[i] = -1;
            bool[] used = new bool[net.Edges.Count];
            foreach (int id in network.Tree.Order)
            {
                if (id == network.rootReduced)
                    continue;
                FlowNode flow = network.Tree[id];
                // The tree edge to the parent is the lowest-numbered one that joins the two (FlowTree.Build takes
                // the first one it meets, in edge order).
                int found = -1;
                for (int e = 0; e < network.reducedEdges.Count; e++)
                {
                    KeyValuePair<int, int> pair = network.reducedEdges[e];
                    if ((pair.Key == flow.Parent && pair.Value == id) || (pair.Key == id && pair.Value == flow.Parent))
                    {
                        found = e;
                        break;
                    }
                }

                WaterSegment segment = new WaterSegment { Index = network.Segments.Count, Node = id, Parent = flow.Parent };
                segment.Edges.AddRange(chains[found]);
                segment.Points.AddRange(chainPoints[found]);
                if (network.reducedEdges[found].Key == id)
                {
                    segment.Edges.Reverse();
                    segment.Points.Reverse();
                }

                foreach (int edge in segment.Edges)
                {
                    segment.Length += net.Edges[edge].Length;
                    used[edge] = true;
                }

                network.SegmentOfNode[id] = segment.Index;
                network.Segments.Add(segment);
                if (flow.IsLeaf)
                {
                    network.Terminals.Add(id);
                    network.TerminalPoints.Add(net.Nodes[netOf[id]].Point);
                }
            }

            network.UnsizedEdges = new List<int>();
            for (int e = 0; e < used.Length; e++)
            {
                if (!used[e])
                    network.UnsizedEdges.Add(e);
            }

            int unreached = 0;
            foreach (int e in network.UnsizedEdges)
            {
                // An edge is unreached when its first node is not in the tree (corner nodes: through their chain end).
                NetworkEdge edge = net.Edges[e];
                int a = reducedOf[edge.NodeA];
                if (a >= 0 && network.Tree[a].Reached)
                    continue;
                if (a < 0 && ChainReaches(network, reducedOf, e))
                    continue;
                unreached++;
            }

            network.UnreachedEdges = unreached;
            return network;
        }

        // Whether the chain that holds a corner edge ends at a node the tree reaches.
        private static bool ChainReaches(WaterNetwork network, int[] reducedOf, int edgeIndex)
        {
            PipeNetwork net = network.Net;
            for (int side = 0; side < 2; side++)
            {
                int node = side == 0 ? net.Edges[edgeIndex].NodeA : net.Edges[edgeIndex].NodeB;
                int via = edgeIndex;
                int guard = 0;
                while (reducedOf[node] < 0 && guard++ < net.Edges.Count)
                {
                    NetworkNode corner = net.Nodes[node];
                    int next = corner.Edges[0] == via ? corner.Edges[1] : corner.Edges[0];
                    via = next;
                    node = net.Edges[next].OtherNode(node);
                }

                if (reducedOf[node] >= 0 && network.Tree[reducedOf[node]].Reached)
                    return true;
            }

            return false;
        }

        /// <summary>A fresh tree of the same shape with no demands.</summary>
        public FlowTree NewTree()
        {
            return FlowTree.Build(nodeCount, reducedEdges, rootReduced);
        }
    }

    /// <summary>One row of the table after sizing.</summary>
    public sealed class WaterSegmentSizing
    {
        public WaterSegment Segment;
        /// <summary>The load carried (kW), before the condenser factor and the diversity.</summary>
        public double Kw;
        public WaterSizeResult Result;
        public bool Manual { get { return (Result.Flags & WaterFlags.Manual) != 0; } }
        /// <summary>Why the size is what it is, for the table; empty when nothing is worth saying.</summary>
        public string Note = "";
    }

    /// <summary>What the sizing of a whole network gave.</summary>
    public sealed class WaterNetworkSizing
    {
        public readonly List<WaterSegmentSizing> Segments = new List<WaterSegmentSizing>();
        public readonly List<string> Warnings = new List<string>();
        /// <summary>The terminal loads added (kW).</summary>
        public double TerminalTotalKw;
        /// <summary>The flow at the root (m3/h).</summary>
        public double RootM3h;
        /// <summary>True when the network has at least one load: only then is there anything to write.</summary>
        public bool CanApply;

        /// <summary>
        /// Sizes the network. terminalKw is parallel to network.Terminals (null = no reading); manualDn maps a segment
        /// index to a DN typed by the user.
        /// </summary>
        public static WaterNetworkSizing Compute(WaterNetwork network, IList<double?> terminalKw, WaterSizingSettings settings,
            IDictionary<int, int> manualDn)
        {
            FlowTree tree = network.NewTree();
            List<int> noReading = new List<int>();
            for (int i = 0; i < network.Terminals.Count; i++)
            {
                if (terminalKw[i].HasValue)
                    tree.SetDemand(network.Terminals[i], terminalKw[i].Value);
                else
                    noReading.Add(i);
            }

            Dictionary<int, int> byNode = new Dictionary<int, int>();
            if (manualDn != null)
            {
                foreach (KeyValuePair<int, int> pair in manualDn)
                {
                    if (pair.Key >= 0 && pair.Key < network.Segments.Count)
                        byNode[network.Segments[pair.Key].Node] = pair.Value;
                }
            }

            WaterSizeResult[] results = WaterSizer.SizeTree(tree, settings, byNode);
            WaterNetworkSizing sizing = new WaterNetworkSizing();
            sizing.TerminalTotalKw = tree.TerminalTotal;
            sizing.RootM3h = WaterSizer.FlowM3hFromKw(tree.RootFlow, settings);
            sizing.CanApply = network.Segments.Count > 0 && tree.TerminalTotal > 0;
            foreach (WaterSegment segment in network.Segments)
            {
                WaterSegmentSizing row = new WaterSegmentSizing
                {
                    Segment = segment,
                    Kw = tree[segment.Node].Flow,
                    Result = results[segment.Node]
                };
                row.Note = NoteOf(row.Result, settings);
                sizing.Segments.Add(row);
            }

            if (network.Segments.Count == 0)
                sizing.Warnings.Add("The root has no pipe: pick the end of the network that reaches the plant.");
            else if (tree.TerminalTotal <= 0)
                sizing.Warnings.Add("No terminal has a load yet: type kW (or L/min) in the table or use the bulk fill.");
            if (noReading.Count > 0)
            {
                StringBuilder names = new StringBuilder();
                for (int i = 0; i < noReading.Count && i < 8; i++)
                    names.Append(i > 0 ? ", " : "").Append("T").Append((noReading[i] + 1).ToString(CultureInfo.InvariantCulture));
                if (noReading.Count > 8)
                    names.Append(", ...");
                sizing.Warnings.Add(noReading.Count.ToString(CultureInfo.InvariantCulture) + " terminal(s) have no load (" + names
                    + "): their pipe gets DN" + settings.MinDn.ToString(CultureInfo.InvariantCulture) + ".");
            }

            int loops = network.UnsizedEdges.Count - network.UnreachedEdges;
            if (loops > 0)
                sizing.Warnings.Add(loops.ToString(CultureInfo.InvariantCulture) + " pipe piece(s) close a loop and are left as they are.");
            if (network.UnreachedEdges > 0)
                sizing.Warnings.Add(network.UnreachedEdges.ToString(CultureInfo.InvariantCulture)
                    + " pipe piece(s) are not connected to the root and are left as they are.");
            return sizing;
        }

        private static string NoteOf(WaterSizeResult result, WaterSizingSettings settings)
        {
            List<string> notes = new List<string>();
            WaterFlags f = result.Flags;
            if ((f & WaterFlags.NoFlow) != 0)
                notes.Add("no load at this terminal");
            if ((f & WaterFlags.NoFit) != 0)
                notes.Add("above DN600: the largest size is used");
            if ((f & WaterFlags.Minimum) != 0)
                notes.Add("smallest size DN" + settings.MinDn.ToString(CultureInfo.InvariantCulture));
            if ((f & WaterFlags.RaisedForBranch) != 0)
                notes.Add("not smaller than a branch below");
            if ((f & WaterFlags.SmallerThanBranch) != 0)
                notes.Add("smaller than a branch below");
            if ((f & WaterFlags.VelocityOver) != 0)
                notes.Add("velocity over the limit");
            if ((f & WaterFlags.FrictionOver) != 0)
                notes.Add("friction over the limit");
            if ((f & WaterFlags.VelocityLow) != 0)
                notes.Add("velocity under " + settings.LowVelocity.ToString("0.#", CultureInfo.InvariantCulture) + " m/s");
            return string.Join("; ", notes);
        }

        /// <summary>The kW a reading stands for: kW as read, a water volume through the ΔT (m3/h / (m3/h per kW)).</summary>
        public static double KwOfReading(FlowReading reading, WaterSizingSettings settings)
        {
            return reading.Kind == FlowReadingKind.Kw ? reading.Value : reading.Value / WaterSizer.M3hPerKw(settings);
        }

        /// <summary>A load typed in the table ("15", "15 kW", "6.3 LPM", "1.5 m3/h") in kW; null when the text is not a load.</summary>
        public static double? ParseLoad(string text, WaterSizingSettings settings)
        {
            FlowReading reading;
            if (!FlowText.TryTypedWater(text, out reading))
                return null;
            return KwOfReading(reading, settings);
        }

        /// <summary>Gives every empty terminal the same load.</summary>
        public static double?[] BulkFill(IList<double?> kw, double fill)
        {
            double?[] result = new double?[kw.Count];
            for (int i = 0; i < result.Length; i++)
                result[i] = kw[i].HasValue ? kw[i] : (double?)fill;
            return result;
        }

        /// <summary>DN of every network edge that has one (the edges of the segments).</summary>
        public Dictionary<int, int> DnByEdge()
        {
            Dictionary<int, int> map = new Dictionary<int, int>();
            foreach (WaterSegmentSizing row in Segments)
            {
                foreach (int edge in row.Segment.Edges)
                    map[edge] = row.Result.Dn;
            }

            return map;
        }

        /// <summary>
        /// The cuts for moving every sized edge to the layer of its size: one group per layer (layerOfDn), each planned
        /// with PipeRunFinder.PlanSplits, then merged per curve.
        /// </summary>
        public List<MultiLayerSplit> PlanLayers(PipeNetwork net, Func<int, string> layerOfDn)
        {
            SortedDictionary<int, List<int>> byDn = new SortedDictionary<int, List<int>>();
            foreach (KeyValuePair<int, int> pair in DnByEdge())
            {
                List<int> list;
                if (!byDn.TryGetValue(pair.Value, out list))
                {
                    list = new List<int>();
                    byDn[pair.Value] = list;
                }

                list.Add(pair.Key);
            }

            List<KeyValuePair<string, IList<CurveSplitPlan>>> groups = new List<KeyValuePair<string, IList<CurveSplitPlan>>>();
            foreach (KeyValuePair<int, List<int>> pair in byDn)
            {
                PipeRun run = new PipeRun();
                pair.Value.Sort();
                run.Edges.AddRange(pair.Value);
                groups.Add(new KeyValuePair<string, IList<CurveSplitPlan>>(
                    layerOfDn(pair.Key), PipeRunFinder.PlanSplits(net, run)));
            }

            return MultiLayerSplit.Merge(groups);
        }
    }

    /// <summary>
    /// The edits of the HVACWATERSIZE table (docs/SIZING_TABLE_EDIT_PLAN.md): one typed text goes to the same column of every selected
    /// row (one row when only one is selected), then the table recalculates once. A text that is not valid changes nothing.
    /// </summary>
    public static class WaterTableEdit
    {
        /// <summary>Load: the same kW on every terminal row (parseLoad: WaterNetworkSizing.ParseLoad); empty clears them; other text changes nothing.</summary>
        public static TableEditResult ApplyLoad(string text, IList<int> rows, IList<double?> loads, Func<string, double?> parseLoad)
        {
            string t = (text ?? "").Trim();
            double? kw = null;
            if (t.Length > 0)
            {
                kw = parseLoad(t);
                if (!kw.HasValue)
                    return TableEditResult.Invalid();
            }

            TableEditResult result = new TableEditResult();
            foreach (int row in rows)
            {
                if (row < 0 || row >= loads.Count)
                {
                    result.Skipped.Add(row);
                    continue;
                }

                loads[row] = kw;
                result.Edited.Add(row);
            }

            return result;
        }

        /// <summary>Size: "50" or "DN50" (a DN of WaterPipeTable) on every segment row; empty = back to the calculated size; other text changes nothing.</summary>
        public static TableEditResult ApplySize(string text, IList<int> rows, int segmentCount, IDictionary<int, int> manual)
        {
            string t = (text ?? "").Trim();
            if (t.StartsWith("DN", StringComparison.OrdinalIgnoreCase))
                t = t.Substring(2).Trim();
            int dn = 0;
            if (t.Length > 0
                && !(int.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out dn) && WaterPipeTable.Find(dn) != null))
                return TableEditResult.Invalid();
            TableEditResult result = new TableEditResult();
            foreach (int row in rows)
            {
                if (row < 0 || row >= segmentCount)
                {
                    result.Skipped.Add(row);
                    continue;
                }

                if (t.Length == 0)
                    manual.Remove(row);
                else
                    manual[row] = dn;
                result.Edited.Add(row);
            }

            return result;
        }
    }

    /// <summary>
    /// What HVACWATERSIZE remembers and what its settings dialog edits: the pipe type (layer family), the design numbers of
    /// WaterSizingSettings and the label choices. Saved as key=value lines (HVACWATERSIZE.settings); "fill" is read but
    /// never written (a bulk fill is for one run).
    /// </summary>
    public sealed class WaterSizeOptions
    {
        public PipeKind Kind = PipeKind.Chws;
        public double DeltaT = 5.0;
        public double Cop = 5.0;
        public double Diversity = 1.0;
        public int MinDn = 20;
        public double SmallMaxVelocity = 1.2;
        public double LargeMaxPaPerM = 400.0;
        public double LargeMaxVelocity = 3.0;
        public bool WriteLabels;
        public double LabelHeight = 150.0;
        /// <summary>kW for every terminal that has no reading (null = type it in the table).</summary>
        public double? FillKw;

        public static readonly PipeKind[] Kinds =
            { PipeKind.Chws, PipeKind.Chwr, PipeKind.Cws, PipeKind.Cwr, PipeKind.Hws, PipeKind.Hwr };

        public bool IsCondenser { get { return Kind == PipeKind.Cws || Kind == PipeKind.Cwr; } }

        public WaterSizingSettings ToSettings()
        {
            return new WaterSizingSettings
            {
                Service = IsCondenser ? WaterService.Condenser : WaterService.Chilled,
                DeltaT = DeltaT,
                Cop = Cop,
                Diversity = Diversity,
                MinDn = MinDn,
                SmallMaxVelocity = SmallMaxVelocity,
                LargeMaxPaPerM = LargeMaxPaPerM,
                LargeMaxVelocity = LargeMaxVelocity
            };
        }

        public bool IsValid(out string error)
        {
            error = null;
            if (Array.IndexOf(Kinds, Kind) < 0)
                error = "Pick one of CHWS, CHWR, CWS, CWR, HWS, HWR.";
            else if (!(DeltaT >= 1 && DeltaT <= 20))
                error = "The temperature difference must be between 1 and 20 K.";
            else if (!(Cop >= 1 && Cop <= 15))
                error = "The COP must be between 1 and 15.";
            else if (!(Diversity > 0 && Diversity <= 1))
                error = "The diversity factor must be above 0 and at most 1.";
            else if (WaterPipeTable.Find(MinDn) == null)
                error = "The smallest size DN" + MinDn.ToString(CultureInfo.InvariantCulture) + " is not in the size table.";
            else if (!(SmallMaxVelocity > 0 && SmallMaxVelocity <= 5))
                error = "The velocity limit of the small pipes must be a positive number of m/s (at most 5).";
            else if (!(LargeMaxPaPerM > 0 && LargeMaxPaPerM <= 5000))
                error = "The friction limit of the large pipes must be a positive number of Pa/m.";
            else if (!(LargeMaxVelocity > 0 && LargeMaxVelocity <= 6))
                error = "The velocity limit of the large pipes must be a positive number of m/s (at most 6).";
            else if (!(LabelHeight > 0 && LabelHeight <= 5000))
                error = "The label height must be a positive number of mm.";
            else if (FillKw.HasValue && !(FillKw.Value >= 0))
                error = "The load for terminals with no reading cannot be negative.";
            return error == null;
        }

        private static string Number(double value)
        {
            return value.ToString("0.###", CultureInfo.InvariantCulture);
        }

        public string Serialize()
        {
            return "kind=" + PipeCatalog.Label(Kind).ToLowerInvariant()
                + "\ndeltat=" + Number(DeltaT)
                + "\ncop=" + Number(Cop)
                + "\ndiversity=" + Number(Diversity)
                + "\nmindn=" + MinDn.ToString(CultureInfo.InvariantCulture)
                + "\nsmallv=" + Number(SmallMaxVelocity)
                + "\nlargepa=" + Number(LargeMaxPaPerM)
                + "\nlargev=" + Number(LargeMaxVelocity)
                + "\nlabels=" + (WriteLabels ? "1" : "0")
                + "\nlabelheight=" + Number(LabelHeight) + "\n";
        }

        /// <summary>Never throws: unknown keys and bad values keep the defaults.</summary>
        public static WaterSizeOptions Deserialize(string text)
        {
            WaterSizeOptions options = new WaterSizeOptions();
            foreach (string raw in (text ?? "").Split('\n'))
            {
                string line = raw.TrimEnd('\r');
                int equals = line.IndexOf('=');
                if (equals <= 0)
                    continue;
                string key = line.Substring(0, equals).Trim();
                string value = line.Substring(equals + 1).Trim();
                double number;
                bool isNumber = double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out number);
                switch (key)
                {
                    case "kind":
                        foreach (PipeKind kind in Kinds)
                        {
                            if (string.Equals(PipeCatalog.Label(kind), value, StringComparison.OrdinalIgnoreCase))
                                options.Kind = kind;
                        }

                        break;
                    case "deltat":
                        if (isNumber && number >= 1 && number <= 20)
                            options.DeltaT = number;
                        break;
                    case "cop":
                        if (isNumber && number >= 1 && number <= 15)
                            options.Cop = number;
                        break;
                    case "diversity":
                        if (isNumber && number > 0 && number <= 1)
                            options.Diversity = number;
                        break;
                    case "mindn":
                        if (isNumber && WaterPipeTable.Find((int)number) != null)
                            options.MinDn = (int)number;
                        break;
                    case "smallv":
                        if (isNumber && number > 0 && number <= 5)
                            options.SmallMaxVelocity = number;
                        break;
                    case "largepa":
                        if (isNumber && number > 0 && number <= 5000)
                            options.LargeMaxPaPerM = number;
                        break;
                    case "largev":
                        if (isNumber && number > 0 && number <= 6)
                            options.LargeMaxVelocity = number;
                        break;
                    case "labels":
                        options.WriteLabels = value == "1";
                        break;
                    case "labelheight":
                        if (isNumber && number > 0 && number <= 5000)
                            options.LabelHeight = number;
                        break;
                    case "fill":
                        options.FillKw = isNumber && number >= 0 ? (double?)number : null;
                        break;
                }
            }

            return options;
        }

        /// <summary>The label text of a segment: "DN80 / 18.4 m3/h".</summary>
        public static string LabelText(int dn, double m3h)
        {
            return "DN" + dn.ToString(CultureInfo.InvariantCulture) + " / "
                + m3h.ToString("0.0", CultureInfo.InvariantCulture) + " m3/h";
        }
    }
}
