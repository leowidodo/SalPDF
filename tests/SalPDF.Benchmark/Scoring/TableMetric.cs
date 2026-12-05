// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

namespace SalPDF.Benchmark.Scoring;

/// <summary>
/// Table metric: TEDS (tree-edit-distance similarity, Zhong et al. 2020) between golden and candidate tables, seen as
/// trees <c>table → tr → td</c>. Inserting or deleting a node costs 1; renaming a cell into a cell costs 1 when the
/// spans differ, otherwise the text difference (1 − similarity), so cell content counts too.
/// TEDS = 1 − distance / larger tree size. Tables are paired one-to-one for the best total (Hungarian);
/// score = Σ TEDS / max(golden tables, candidate tables).
/// </summary>
public static class TableMetric
{
    public static double Score(IReadOnlyList<BenchTable> golden, IReadOnlyList<BenchTable> candidate)
    {
        ArgumentNullException.ThrowIfNull(golden);
        ArgumentNullException.ThrowIfNull(candidate);
        if (golden.Count == 0 && candidate.Count == 0) return 1;
        if (golden.Count == 0 || candidate.Count == 0) return 0;
        var n = Math.Max(golden.Count, candidate.Count);
        var gain = new double[n, n];
        for (var i = 0; i < golden.Count; i++)
            for (var j = 0; j < candidate.Count; j++)
                gain[i, j] = Teds(golden[i], candidate[j]);
        var assignment = Hungarian.MaximiseAssignment(gain);
        double sum = 0;
        for (var i = 0; i < n; i++) sum += gain[i, assignment[i]];
        return Math.Round(sum / n, 6);
    }

    public static double Teds(BenchTable golden, BenchTable candidate)
    {
        ArgumentNullException.ThrowIfNull(golden);
        ArgumentNullException.ThrowIfNull(candidate);
        var a = Tree.From(golden);
        var b = Tree.From(candidate);
        return 1 - TreeEditDistance(a, b) / Math.Max(a.Count, b.Count);
    }

    private static double RenameCost(Node a, Node b)
    {
        if (a.Kind != b.Kind) return 1;
        if (a.Kind != NodeKind.Cell) return 0;
        if (a.Cell!.RowSpan != b.Cell!.RowSpan || a.Cell.ColSpan != b.Cell.ColSpan) return 1;
        return 1 - TextMetric.Similarity(TextMetric.Normalize(a.Cell.Text), TextMetric.Normalize(b.Cell.Text));
    }

    /// <summary>Zhang-Shasha tree edit distance on postorder-numbered trees.</summary>
    private static double TreeEditDistance(Tree a, Tree b)
    {
        var distance = new double[a.Count + 1, b.Count + 1];
        var forest = new double[a.Count + 1, b.Count + 1];
        foreach (var i in a.KeyRoots)
            foreach (var j in b.KeyRoots)
            {
                var li = a.LeftMost[i];
                var lj = b.LeftMost[j];
                forest[li - 1, lj - 1] = 0;
                for (var x = li; x <= i; x++) forest[x, lj - 1] = forest[x - 1, lj - 1] + 1;
                for (var y = lj; y <= j; y++) forest[li - 1, y] = forest[li - 1, y - 1] + 1;
                for (var x = li; x <= i; x++)
                    for (var y = lj; y <= j; y++)
                    {
                        var delete = forest[x - 1, y] + 1;
                        var insert = forest[x, y - 1] + 1;
                        if (a.LeftMost[x] == li && b.LeftMost[y] == lj)
                        {
                            forest[x, y] = Math.Min(Math.Min(delete, insert), forest[x - 1, y - 1] + RenameCost(a.Nodes[x], b.Nodes[y]));
                            distance[x, y] = forest[x, y];
                        }
                        else
                        {
                            forest[x, y] = Math.Min(Math.Min(delete, insert),
                                forest[a.LeftMost[x] - 1, b.LeftMost[y] - 1] + distance[x, y]);
                        }
                    }
            }
        return distance[a.Count, b.Count];
    }

    private enum NodeKind { Table, Row, Cell }

    private sealed record Node(NodeKind Kind, BenchCell? Cell);

    /// <summary>Nodes numbered 1..Count in postorder, with the leftmost leaf of each subtree and the key roots.</summary>
    private sealed class Tree
    {
        public List<Node> Nodes { get; } = [null!];
        public List<int> LeftMost { get; } = [0];
        public List<int> KeyRoots { get; } = [];
        public int Count => Nodes.Count - 1;

        public static Tree From(BenchTable table)
        {
            var tree = new Tree();
            var firstRowLeaf = 0;
            foreach (var row in table.Rows)
            {
                var firstCell = 0;
                foreach (var cell in row)
                {
                    var index = tree.Add(new Node(NodeKind.Cell, cell), 0);
                    if (firstCell == 0) firstCell = index;
                }
                var rowIndex = tree.Add(new Node(NodeKind.Row, null), firstCell);
                if (firstRowLeaf == 0) firstRowLeaf = tree.LeftMost[rowIndex];
            }
            tree.Add(new Node(NodeKind.Table, null), firstRowLeaf);

            // Key roots: the highest node for each distinct leftmost leaf.
            var seen = new HashSet<int>();
            for (var i = tree.Count; i >= 1; i--)
                if (seen.Add(tree.LeftMost[i])) tree.KeyRoots.Add(i);
            tree.KeyRoots.Reverse();
            return tree;
        }

        /// <param name="leftMostChild">Leftmost leaf of the first child, or 0 for a leaf (then it is its own).</param>
        private int Add(Node node, int leftMostChild)
        {
            Nodes.Add(node);
            var index = Nodes.Count - 1;
            LeftMost.Add(leftMostChild == 0 ? index : leftMostChild);
            return index;
        }
    }
}
