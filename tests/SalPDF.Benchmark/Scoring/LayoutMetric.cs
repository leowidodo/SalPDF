// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

namespace SalPDF.Benchmark.Scoring;

/// <summary>
/// Layout metric: per page, golden and candidate blocks are paired one-to-one to maximise the summed IoU (Hungarian
/// algorithm; blocks of a different type never pair). Score = Σ IoU / max(golden blocks, candidate blocks), so missing
/// and extra blocks both count against it; pages are weighted by their golden block count. Coordinates are compared as
/// fractions of the page size, so an output with another page unit scores the same.
/// </summary>
public static class LayoutMetric
{
    public static double Score(IReadOnlyList<LayoutPage> golden, IReadOnlyList<LayoutPage> candidate)
    {
        ArgumentNullException.ThrowIfNull(golden);
        ArgumentNullException.ThrowIfNull(candidate);
        double matched = 0;
        double total = 0;
        for (var p = 0; p < Math.Max(golden.Count, candidate.Count); p++)
        {
            var g = p < golden.Count ? Normalised(golden[p]) : [];
            var c = p < candidate.Count ? Normalised(candidate[p]) : [];
            total += Math.Max(g.Length, c.Length);
            matched += BestPairing(g, c);
        }
        return total == 0 ? 1 : Math.Round(matched / total, 6);
    }

    public static double IntersectionOverUnion(LayoutBlock a, LayoutBlock b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        var width = Math.Min(a.X + a.Width, b.X + b.Width) - Math.Max(a.X, b.X);
        var height = Math.Min(a.Y + a.Height, b.Y + b.Height) - Math.Max(a.Y, b.Y);
        if (width <= 0 || height <= 0) return 0;
        var intersection = width * height;
        return intersection / (a.Width * a.Height + b.Width * b.Height - intersection);
    }

    private static LayoutBlock[] Normalised(LayoutPage page) =>
        [.. page.Blocks.Select(b => b with { X = b.X / page.Width, Y = b.Y / page.Height, Width = b.Width / page.Width, Height = b.Height / page.Height })];

    private static double BestPairing(LayoutBlock[] golden, LayoutBlock[] candidate)
    {
        if (golden.Length == 0 || candidate.Length == 0) return 0;
        var n = Math.Max(golden.Length, candidate.Length);
        var gain = new double[n, n];
        for (var i = 0; i < golden.Length; i++)
            for (var j = 0; j < candidate.Length; j++)
                gain[i, j] = golden[i].Type == candidate[j].Type ? IntersectionOverUnion(golden[i], candidate[j]) : 0;
        var assignment = Hungarian.MaximiseAssignment(gain);
        double sum = 0;
        for (var i = 0; i < n; i++) sum += gain[i, assignment[i]];
        return sum;
    }
}

/// <summary>Hungarian (Kuhn-Munkres) assignment on a square matrix, O(n³).</summary>
public static class Hungarian
{
    /// <summary>Returns, for each row, the column that maximises the total gain.</summary>
    public static int[] MaximiseAssignment(double[,] gain)
    {
        ArgumentNullException.ThrowIfNull(gain);
        var n = gain.GetLength(0);
        if (gain.GetLength(1) != n) throw new ArgumentException("The matrix must be square.", nameof(gain));
        double max = 0;
        foreach (var value in gain) max = Math.Max(max, value);

        // Minimise cost = max - gain with the classic potentials formulation (1-based rows/columns, 0 = virtual).
        var u = new double[n + 1];
        var v = new double[n + 1];
        var match = new int[n + 1]; // match[column] = row
        var way = new int[n + 1];
        for (var row = 1; row <= n; row++)
        {
            match[0] = row;
            var column0 = 0;
            var minimum = Enumerable.Repeat(double.PositiveInfinity, n + 1).ToArray();
            var used = new bool[n + 1];
            do
            {
                used[column0] = true;
                var row0 = match[column0];
                var delta = double.PositiveInfinity;
                var column1 = 0;
                for (var column = 1; column <= n; column++)
                {
                    if (used[column]) continue;
                    var cost = max - gain[row0 - 1, column - 1] - u[row0] - v[column];
                    if (cost < minimum[column]) { minimum[column] = cost; way[column] = column0; }
                    if (minimum[column] < delta) { delta = minimum[column]; column1 = column; }
                }
                for (var column = 0; column <= n; column++)
                {
                    if (used[column]) { u[match[column]] += delta; v[column] -= delta; }
                    else minimum[column] -= delta;
                }
                column0 = column1;
            }
            while (match[column0] != 0);
            do
            {
                var column1 = way[column0];
                match[column0] = match[column1];
                column0 = column1;
            }
            while (column0 != 0);
        }
        var result = new int[n];
        for (var column = 1; column <= n; column++) result[match[column] - 1] = column - 1;
        return result;
    }
}
