// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Globalization;
using System.Text;
using SalPDF.Benchmark.Scoring;

namespace SalPDF.Benchmark.Gate;

/// <summary>A metric of a changed document × format whose value moved.</summary>
public sealed record MetricDelta(string Metric, double? Old, double? New);

/// <summary>A document × format whose composite moved, with every metric that moved.</summary>
public sealed record ChangedRow(DocumentChange Change, IReadOnlyList<MetricDelta> Metrics);

/// <summary>Category × format summary of the SalPDF 0.28 reference.</summary>
public sealed record LegacyRow(string Category, string Format, double LegacyMean, double? NowMean, int? BelowLegacy);

/// <summary>
/// Markdown report of a gate run (plan §10.6): verdict, violations, documents that rose / fell / stayed with the delta
/// per metric, category means, the SalPDF 0.28 reference and the toolchain. It holds scores and document IDs only, never
/// document content, so it is also safe for the private corpus (CLAUDE.md §4 rule 10). The renders go to the HTML report.
/// </summary>
public static class GateReportWriter
{
    public static string Write(GateReport report, ScoreSheet baseline, ScoreSheet results, IReadOnlyList<GateViolation> auditViolations)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(baseline);
        ArgumentNullException.ThrowIfNull(results);
        ArgumentNullException.ThrowIfNull(auditViolations);
        var violations = report.Violations.Concat(auditViolations).ToList();
        var md = new StringBuilder();
        md.AppendLine(violations.Count == 0 ? "## ✅ Regression gate passed" : $"## ❌ Regression gate failed ({violations.Count} violation(s))");
        md.AppendLine();
        md.AppendLine(Summary(report)).AppendLine();

        if (violations.Count > 0)
        {
            md.AppendLine("### Violations").AppendLine();
            md.AppendLine("| Rule | Subject | Format | Metric | Detail |").AppendLine("|---|---|---|---|---|");
            foreach (var v in violations) md.AppendLine(CultureInfo.InvariantCulture, $"| {v.Rule} | {v.Subject} | {v.Format} | {v.Metric} | {Cell(v.Detail)} |");
            md.AppendLine();
        }

        var changed = Changed(report, baseline, results);
        if (changed.Count > 0)
        {
            md.AppendLine("### Changed documents").AppendLine();
            md.AppendLine("| Document | Format | Change | Baseline | Now | Δ | Metrics that moved |").AppendLine("|---|---|---|---|---|---|---|");
            foreach (var (c, metrics) in changed)
                md.AppendLine(CultureInfo.InvariantCulture,
                    $"| {c.DocumentId} | {c.Format} | {c.Kind} | {Score(c.Old)} | {Score(c.New)} | {Delta(c.Old, c.New)} | {string.Join("; ", metrics.Select(MetricText))} |");
            md.AppendLine();
        }

        md.AppendLine("### Category means (composite)").AppendLine();
        md.AppendLine("| Category | Format | Baseline | Now |").AppendLine("|---|---|---|---|");
        foreach (var (category, format, old, now) in CategoryRows(baseline, results))
            md.AppendLine(CultureInfo.InvariantCulture, $"| {category} | {format} | {Score(old)} | {Score(now)} |");
        md.AppendLine();

        var legacy = Legacy(results);
        if (legacy.Count > 0)
        {
            md.AppendLine("### SalPDF 0.28 reference (legacy, not gated)").AppendLine();
            md.AppendLine(LegacyExplanation).AppendLine();
            md.AppendLine("| Category | Format | Legacy mean | Now mean | Documents below legacy |").AppendLine("|---|---|---|---|---|");
            foreach (var row in legacy)
                md.AppendLine(CultureInfo.InvariantCulture,
                    $"| {row.Category} | {row.Format} | {Score(row.LegacyMean)} | {Score(row.NowMean)} | {row.BelowLegacy?.ToString(CultureInfo.InvariantCulture) ?? "–"} |");
            md.AppendLine();
        }

        md.AppendLine("### Toolchain").AppendLine();
        md.AppendLine("| Key | Value |").AppendLine("|---|---|");
        foreach (var (key, value) in results.Toolchain) md.AppendLine(CultureInfo.InvariantCulture, $"| {key} | `{value}` |");
        return md.ToString().ReplaceLineEndings("\n");
    }

    internal const string LegacyExplanation = "Target before a format is called equal to 0.28: every document scores at least its legacy score.";

    internal static string Summary(GateReport report)
    {
        var counts = report.Changes.GroupBy(c => c.Kind).ToDictionary(g => g.Key, g => g.Count());
        return string.Create(CultureInfo.InvariantCulture, $"Documents × formats: {counts.GetValueOrDefault(ChangeKind.Improved)} improved · " +
            $"{counts.GetValueOrDefault(ChangeKind.Regressed)} regressed · {counts.GetValueOrDefault(ChangeKind.Unchanged)} unchanged · " +
            $"{counts.GetValueOrDefault(ChangeKind.New)} new");
    }

    /// <summary>Changed documents (regressed first), each with the metrics that moved; the legacy reference is left out.</summary>
    internal static IReadOnlyList<ChangedRow> Changed(GateReport report, ScoreSheet baseline, ScoreSheet results) =>
    [
        .. report.Changes.Where(c => c.Kind != ChangeKind.Unchanged)
            .OrderBy(c => c.Kind switch { ChangeKind.Regressed => 0, ChangeKind.Improved => 1, _ => 2 })
            .ThenBy(c => c.DocumentId, StringComparer.Ordinal).ThenBy(c => c.Format, StringComparer.Ordinal)
            .Select(c =>
            {
                var old = baseline.Documents.GetValueOrDefault(c.DocumentId)?.GetValueOrDefault(c.Format);
                var now = results.Documents.GetValueOrDefault(c.DocumentId)?.GetValueOrDefault(c.Format);
                var metrics = (old?.Keys ?? Enumerable.Empty<string>()).Union(now?.Keys ?? Enumerable.Empty<string>(), StringComparer.Ordinal)
                    .Where(m => m is not (Metrics.Composite or Metrics.Legacy))
                    .Order(StringComparer.Ordinal)
                    .Select(m => new MetricDelta(m, old?.TryGetValue(m, out var o) == true ? o : null, now?.TryGetValue(m, out var n) == true ? n : null))
                    .Where(d => d.Old is null || d.New is null || Math.Abs(d.Old.Value - d.New.Value) > 1e-9)
                    .ToList();
                return new ChangedRow(c, metrics);
            }),
    ];

    internal static IEnumerable<(string Category, string Format, double? Baseline, double Now)> CategoryRows(ScoreSheet baseline, ScoreSheet results) =>
        results.Categories.SelectMany(c => c.Value.Select(f => (c.Key, f.Key, baseline.Categories.GetValueOrDefault(c.Key)?.GetValueOrDefault(f.Key), f.Value)));

    internal static IReadOnlyList<LegacyRow> Legacy(ScoreSheet results) =>
    [
        .. results.Documents
            .SelectMany(d => d.Value.Where(f => f.Value.ContainsKey(Metrics.Legacy))
                .Select(f => (Category: ScoreSheet.CategoryOf(d.Key), Format: f.Key, Legacy: f.Value[Metrics.Legacy],
                    Now: f.Value.TryGetValue(Metrics.Composite, out var c) ? c : (double?)null)))
            .GroupBy(x => (x.Category, x.Format))
            .OrderBy(g => g.Key.Category, StringComparer.Ordinal).ThenBy(g => g.Key.Format, StringComparer.Ordinal)
            .Select(g =>
            {
                var complete = g.All(x => x.Now is not null);
                return new LegacyRow(g.Key.Category, g.Key.Format, Math.Round(g.Average(x => x.Legacy), 6),
                    complete ? Math.Round(g.Average(x => x.Now!.Value), 6) : null, complete ? g.Count(x => x.Now < x.Legacy) : null);
            }),
    ];

    internal static string MetricText(MetricDelta d) => $"{d.Metric} {Score(d.Old)} → {Score(d.New)}";

    internal static string Score(double? value) => value is { } v ? RegressionGate.F(v) : "–";

    internal static string Delta(double? old, double? now) =>
        old is { } o && now is { } n ? (n - o >= 0 ? "+" : "") + RegressionGate.F(Math.Round(n - o, 6)) : "–";

    private static string Cell(string text) => text.Replace("|", "\\|", StringComparison.Ordinal);
}
