// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Text.Json;

namespace SalPDF.Benchmark.Scoring;

public static class Metrics
{
    public const string Text = "text";
    public const string Layout = "layout";
    public const string Table = "table";
    public const string Font = "font";
    public const string Composite = "composite";

    /// <summary>Ruled lines of the source still visible in the output (<see cref="RuleMetric"/>); outside the composite.</summary>
    public const string Rules = "rules";

    /// <summary>Pictures of the golden that are separate objects in the output (<see cref="Scorer"/>); outside the composite.</summary>
    public const string Objects = "objects";

    /// <summary>E-book → PDF: contents entries of the book that are bookmarks of the PDF with the same title, level and
    /// page (<see cref="Converters.EbookPdfConverter"/>); outside the composite.</summary>
    public const string Bookmarks = "bookmarks";

    /// <summary>E-book → PDF: links of the book that are links of the PDF in the same place, to the same page or web
    /// address (<see cref="Converters.EbookPdfConverter"/>); outside the composite.</summary>
    public const string Links = "links";

    /// <summary>PDF → e-book: footnotes of the book that are notes of the e-book (<see cref="Converters.EpubConverter"/>, which
    /// also measures <see cref="Bookmarks"/>, <see cref="Links"/> and <see cref="Objects"/>); outside the composite.</summary>
    public const string Notes = "notes";

    /// <summary>Reference score of SalPDF 0.28 (tools/LegacyBaseline); stored next to the metrics, never gated.</summary>
    public const string Legacy = "legacy";

    public static readonly IReadOnlyList<string> Scored = [Text, Layout, Table, Font];
}

/// <summary>Weights of each metric in the composite, per output format (<c>tests/corpus/weights.json</c>).</summary>
public sealed class MetricWeights
{
    private readonly Dictionary<string, Dictionary<string, double>> _formats;

    public MetricWeights(Dictionary<string, Dictionary<string, double>> formats)
    {
        ArgumentNullException.ThrowIfNull(formats);
        foreach (var (format, weights) in formats)
            foreach (var (metric, weight) in weights)
                if (!Metrics.Scored.Contains(metric) || weight <= 0)
                    throw new FormatException($"weights.json: invalid weight {format}.{metric} = {weight}.");
        _formats = formats;
    }

    public IEnumerable<string> Formats => _formats.Keys;

    public IReadOnlyDictionary<string, double> For(string format) =>
        _formats.TryGetValue(format, out var weights) ? weights
            : throw new KeyNotFoundException($"weights.json has no weights for format '{format}'.");

    public static MetricWeights Load(string path) =>
        new(JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, double>>>(File.ReadAllText(path))
            ?? throw new FormatException($"{path} is empty."));
}

/// <summary>Scores one conversion result against its golden document.</summary>
public static class Scorer
{
    /// <summary>
    /// A metric is scored when the format's weights include it and the golden document has that part (tables only when
    /// the golden has at least one). A candidate without the part scores 0 on it. The composite is the weighted mean of
    /// the scored metrics. <see cref="Metrics.Objects"/> is added outside the composite when the golden has pictures and
    /// the output has a layout: the layout metric restricted to picture blocks, so a logo left in the page background
    /// (not selectable) scores 0. All values are rounded to 6 decimals so that results are stable across machines.
    /// </summary>
    private static LayoutPage[] Pictures(IReadOnlyList<LayoutPage> pages) =>
        [.. pages.Select(p => p with { Blocks = [.. p.Blocks.Where(b => b.Type == BlockType.Image)] })];

    public static Dictionary<string, double> Score(BenchDocument golden, BenchDocument candidate, IReadOnlyDictionary<string, double> weights)
    {
        ArgumentNullException.ThrowIfNull(golden);
        ArgumentNullException.ThrowIfNull(candidate);
        ArgumentNullException.ThrowIfNull(weights);
        var scores = new Dictionary<string, double>(StringComparer.Ordinal);
        if (weights.ContainsKey(Metrics.Text))
            scores[Metrics.Text] = TextMetric.Score(golden.Paragraphs, candidate.Paragraphs);
        if (weights.ContainsKey(Metrics.Layout) && golden.Layout is { } layout)
            scores[Metrics.Layout] = candidate.Layout is { } l ? LayoutMetric.Score(layout, l) : 0;
        if (weights.ContainsKey(Metrics.Table) && golden.Tables is { Count: > 0 } tables)
            scores[Metrics.Table] = candidate.Tables is { } t ? TableMetric.Score(tables, t) : 0;
        if (weights.ContainsKey(Metrics.Font) && golden.Spans is { Count: > 0 } spans)
            scores[Metrics.Font] = candidate.Spans is { } s ? FontMetric.Score(spans, s) : 0;

        var totalWeight = scores.Keys.Sum(k => weights[k]);
        scores[Metrics.Composite] = totalWeight == 0 ? 0 : Math.Round(scores.Sum(kv => weights[kv.Key] * kv.Value) / totalWeight, 6);
        if (golden.Layout is { } goldenPages && goldenPages.Any(p => p.Blocks.Any(b => b.Type == BlockType.Image)) && candidate.Layout is { } candidatePages)
            scores[Metrics.Objects] = LayoutMetric.Score(Pictures(goldenPages), Pictures(candidatePages));
        return scores;
    }
}
