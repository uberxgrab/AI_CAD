using System;
using System.Collections.Generic;

namespace HvacAiCadAddin.Sizing
{
    // AutoCAD-free flow tree shared by the duct sizing (phase A1) and the planned water sizing (phase B):
    // a tree grown from a root (fan / AHU, plant) over undirected edges, flow demands at nodes (terminals),
    // flow accumulated toward the root, and a role per segment. Flows are in any one unit the caller picks.
    // The "segment" of a node is the edge between it and its parent; the root has none.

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
}
