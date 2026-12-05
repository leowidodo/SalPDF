// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Text;

namespace SalPDF.Benchmark.Scoring;

/// <summary>
/// Text metric: <c>0.8 × (1 − CER) + 0.2 × reading order</c>. CER is the Levenshtein distance between the normalised
/// texts divided by the golden length; reading order is the share of golden paragraphs found in the right order.
/// </summary>
public static class TextMetric
{
    public const double CharacterWeight = 0.8;
    public const double OrderWeight = 0.2;

    /// <summary>A candidate paragraph counts as a golden one when at least this similar.</summary>
    public const double ParagraphMatchThreshold = 0.8;

    public static double Score(IReadOnlyList<string> golden, IReadOnlyList<string> candidate)
    {
        ArgumentNullException.ThrowIfNull(golden);
        ArgumentNullException.ThrowIfNull(candidate);
        var g = golden.Select(Normalize).Where(p => p.Length > 0).ToArray();
        var c = candidate.Select(Normalize).Where(p => p.Length > 0).ToArray();
        var characters = 1 - ErrorRate(string.Join('\n', g), string.Join('\n', c));
        return Math.Round(CharacterWeight * characters + OrderWeight * ReadingOrder(g, c), 6);
    }

    /// <summary>Unicode NFC, whitespace runs collapsed to one space, trimmed.</summary>
    public static string Normalize(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var builder = new StringBuilder(text.Length);
        var space = false;
        foreach (var ch in text.Normalize(NormalizationForm.FormC))
        {
            if (char.IsWhiteSpace(ch)) { space = builder.Length > 0; continue; }
            if (space) builder.Append(' ');
            space = false;
            builder.Append(ch);
        }
        return builder.ToString();
    }

    /// <summary>Levenshtein distance / golden length, capped at 1. Both empty is a perfect match.</summary>
    public static double ErrorRate(string golden, string candidate)
    {
        ArgumentNullException.ThrowIfNull(golden);
        ArgumentNullException.ThrowIfNull(candidate);
        if (golden.Length == 0) return candidate.Length == 0 ? 0 : 1;
        return Math.Min(1, (double)Levenshtein(golden, candidate) / golden.Length);
    }

    /// <summary>1 − Levenshtein / longer length: 1 for equal strings, 0 for nothing in common.</summary>
    public static double Similarity(string a, string b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        var length = Math.Max(a.Length, b.Length);
        return length == 0 ? 1 : 1 - (double)Levenshtein(a, b) / length;
    }

    /// <summary>
    /// Fraction of golden paragraphs found in the candidate in the same relative order: the longest common subsequence
    /// of the two paragraph lists, where two paragraphs match when at least <see cref="ParagraphMatchThreshold"/>
    /// similar. Each paragraph matches at most once, so repeated paragraphs (table cells with the same value) count right.
    /// </summary>
    public static double ReadingOrder(IReadOnlyList<string> golden, IReadOnlyList<string> candidate)
    {
        ArgumentNullException.ThrowIfNull(golden);
        ArgumentNullException.ThrowIfNull(candidate);
        if (golden.Count == 0) return candidate.Count == 0 ? 1 : 0;
        var previous = new int[candidate.Count + 1];
        var current = new int[candidate.Count + 1];
        for (var i = 1; i <= golden.Count; i++)
        {
            for (var j = 1; j <= candidate.Count; j++)
                current[j] = Matches(golden[i - 1], candidate[j - 1])
                    ? previous[j - 1] + 1
                    : Math.Max(previous[j], current[j - 1]);
            (previous, current) = (current, previous);
        }
        return (double)previous[candidate.Count] / golden.Count;
    }

    private static bool Matches(string a, string b)
    {
        // Similarity ≤ shorter / longer length, so most pairs are rejected without a Levenshtein.
        var longer = Math.Max(a.Length, b.Length);
        if (longer > 0 && (double)Math.Min(a.Length, b.Length) / longer < ParagraphMatchThreshold) return false;
        return Similarity(a, b) >= ParagraphMatchThreshold;
    }

    internal static int Levenshtein(string a, string b)
    {
        if (a.Length < b.Length) (a, b) = (b, a);
        var previous = new int[b.Length + 1];
        var current = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++) previous[j] = j;
        for (var i = 1; i <= a.Length; i++)
        {
            current[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                var substitution = previous[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1);
                current[j] = Math.Min(substitution, Math.Min(previous[j], current[j - 1]) + 1);
            }
            (previous, current) = (current, previous);
        }
        return previous[b.Length];
    }
}
