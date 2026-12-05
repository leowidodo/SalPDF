// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

namespace SalPDF.Benchmark.Scoring;

/// <summary>
/// Font metric: every golden character carries the style of its span (family, size ±0.5 pt, bold, italic, colour). The
/// golden and candidate texts are aligned character by character (edit-distance alignment), and each aligned golden
/// character scores the fraction of the five attributes that match; unaligned golden characters score 0.
/// Font names are compared after <see cref="NormalizeFamily"/> (subset prefixes and style suffixes removed).
/// Texts longer than <see cref="MaxAlignedLength"/> are aligned in consecutive blocks of the golden text, each against
/// the stretch of the candidate that follows the previous block's last match, so real documents of any length can be
/// scored; texts up to that length are aligned in one piece exactly as before.
/// </summary>
public static class FontMetric
{
    public const double SizeTolerance = 0.5;

    /// <summary>Largest text (characters) aligned in one piece by the quadratic alignment (~36 MB).</summary>
    public const int MaxAlignedLength = 3_000;

    /// <summary>Golden characters per block when a text is longer than <see cref="MaxAlignedLength"/>.</summary>
    public const int BlockLength = 1_500;

    public static double Score(IReadOnlyList<TextSpan> golden, IReadOnlyList<TextSpan> candidate)
    {
        ArgumentNullException.ThrowIfNull(golden);
        ArgumentNullException.ThrowIfNull(candidate);
        var g = Characters(golden);
        var c = Characters(candidate);
        if (g.Length == 0) return c.Length == 0 ? 1 : 0;
        var pairs = g.Length <= MaxAlignedLength && c.Length <= MaxAlignedLength ? Align(g, c) : AlignInBlocks(g, c);
        double sum = 0;
        foreach (var (gi, ci) in pairs) sum += Compare(g[gi].Style, c[ci].Style);
        return Math.Round(sum / g.Length, 6);
    }

    /// <summary>Metric-compatible families that renderers substitute for each other count as the same family.</summary>
    private static readonly Dictionary<string, string> Aliases = new(StringComparer.Ordinal)
    {
        ["arial"] = "helvetica", ["nimbussans"] = "helvetica", ["liberationsans"] = "helvetica",
        ["times"] = "timesnewroman", ["timesroman"] = "timesnewroman", ["nimbusroman"] = "timesnewroman", ["liberationserif"] = "timesnewroman",
        ["courier"] = "couriernew", ["nimbusmono"] = "couriernew", ["nimbusmonops"] = "couriernew", ["liberationmono"] = "couriernew",
    };

    /// <summary>"ABCDEF+Arial-BoldMT" → "helvetica"; "Helvetica-Oblique" → "helvetica"; "Calibri" → "calibri".</summary>
    public static string NormalizeFamily(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var plus = name.IndexOf('+', StringComparison.Ordinal);
        if (plus == 6) name = name[(plus + 1)..];
        var dash = name.IndexOfAny(['-', ',']);
        if (dash > 0) name = name[..dash];
        if (name.EndsWith("MT", StringComparison.Ordinal) || name.EndsWith("PS", StringComparison.Ordinal)) name = name[..^2];
        name = name.Replace(" ", "", StringComparison.Ordinal).ToLowerInvariant();
        return Aliases.GetValueOrDefault(name, name);
    }

    private static double Compare(TextSpan a, TextSpan b)
    {
        var matches = 0;
        if (NormalizeFamily(a.Family) == NormalizeFamily(b.Family)) matches++;
        if (Math.Abs(a.Size - b.Size) <= SizeTolerance) matches++;
        if (a.Bold == b.Bold) matches++;
        if (a.Italic == b.Italic) matches++;
        if (string.Equals(a.Color, b.Color, StringComparison.OrdinalIgnoreCase)) matches++;
        return matches / 5.0;
    }

    /// <summary>Non-whitespace characters with their span's style (the style of a space is invisible, and span
    /// boundaries around spaces differ between producers).</summary>
    private static (char Char, TextSpan Style)[] Characters(IReadOnlyList<TextSpan> spans) =>
        [.. spans.SelectMany(s => TextMetric.Normalize(s.Text).Where(ch => ch != ' ').Select(ch => (ch, s)))];

    private static List<(int, int)> AlignInBlocks((char Char, TextSpan Style)[] g, (char Char, TextSpan Style)[] c)
    {
        var pairs = new List<(int, int)>();
        var next = 0;
        for (var start = 0; start < g.Length; start += BlockLength)
        {
            var block = g[start..Math.Min(g.Length, start + BlockLength)];
            var expected = (int)Math.Ceiling(block.Length * (double)c.Length / g.Length);
            var window = Math.Min(c.Length - next, Math.Min(MaxAlignedLength, expected * 3 / 2 + 200));
            var local = window > 0 ? Align(block, c[next..(next + window)], freeCandidateEnd: true) : [];
            foreach (var (gi, ci) in local) pairs.Add((start + gi, next + ci));
            next = local.Count > 0 ? next + local.Max(p => p.Item2) + 1 : Math.Min(c.Length, next + expected);
        }
        return pairs;
    }

    /// <summary>Pairs of (golden index, candidate index) for characters that the edit-distance alignment matches.</summary>
    /// <param name="freeCandidateEnd">The candidate may continue past the golden text at no cost (a block of a longer
    /// text is matched against a window that reaches beyond it).</param>
    private static List<(int, int)> Align((char Char, TextSpan Style)[] g, (char Char, TextSpan Style)[] c, bool freeCandidateEnd = false)
    {
        var cost = new int[g.Length + 1, c.Length + 1];
        for (var i = 0; i <= g.Length; i++) cost[i, 0] = i;
        for (var j = 0; j <= c.Length; j++) cost[0, j] = j;
        for (var i = 1; i <= g.Length; i++)
            for (var j = 1; j <= c.Length; j++)
                cost[i, j] = Math.Min(cost[i - 1, j - 1] + (g[i - 1].Char == c[j - 1].Char ? 0 : 1),
                    Math.Min(cost[i - 1, j], cost[i, j - 1]) + 1);

        var end = c.Length;
        if (freeCandidateEnd)
            for (var j = 0; j <= c.Length; j++)
                if (cost[g.Length, j] < cost[g.Length, end]) end = j;
        var pairs = new List<(int, int)>();
        for (int i = g.Length, j = end; i > 0 && j > 0;)
        {
            if (g[i - 1].Char == c[j - 1].Char && cost[i, j] == cost[i - 1, j - 1]) { pairs.Add((i - 1, j - 1)); i--; j--; }
            else if (cost[i, j] == cost[i - 1, j - 1] + 1) { i--; j--; }
            else if (cost[i, j] == cost[i - 1, j] + 1) i--;
            else j--;
        }
        return pairs;
    }
}
