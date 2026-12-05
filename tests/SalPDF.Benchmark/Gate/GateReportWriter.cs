// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Globalization;
using System.Text;
using SalPDF.Benchmark.Scoring;

namespace SalPDF.Benchmark.Gate;

/// <summary>
/// Markdown report of a gate run (plan §10.6): verdict, violations, documents that rose / fell / stayed, category means
/// and the toolchain. It holds scores and document IDs only, never document content, so it is also safe for the private
/// corpus (CLAUDE.md §4 rule 10).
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
        var counts = report.Changes.GroupBy(c => c.Kind).ToDictionary(g => g.Key, g => g.Count());
        md.AppendLine(CultureInfo.InvariantCulture, $"Documents × formats: {counts.GetValueOrDefault(ChangeKind.Improved)} improved · " +
            $"{counts.GetValueOrDefault(ChangeKind.Regressed)} regressed · {counts.GetValueOrDefault(ChangeKind.Unchanged)} unchanged · " +
            $"{counts.GetValueOrDefault(ChangeKind.New)} new");
        md.AppendLine();

        if (violations.Count > 0)
        {
            md.AppendLine("### Violations").AppendLine();
            md.AppendLine("| Rule | Subject | Format | Metric | Detail |").AppendLine("|---|---|---|---|---|");
            foreach (var v in violations) md.AppendLine(CultureInfo.InvariantCulture, $"| {v.Rule} | {v.Subject} | {v.Format} | {v.Metric} | {Cell(v.Detail)} |");
            md.AppendLine();
        }

        var changed = report.Changes.Where(c => c.Kind != ChangeKind.Unchanged).OrderBy(c => c.Kind).ThenBy(c => c.DocumentId, StringComparer.Ordinal).ToList();
        if (changed.Count > 0)
        {
            md.AppendLine("### Changed documents (composite)").AppendLine();
            md.AppendLine("| Document | Format | Change | Baseline | Now | Δ |").AppendLine("|---|---|---|---|---|---|");
            foreach (var c in changed)
                md.AppendLine(CultureInfo.InvariantCulture, $"| {c.DocumentId} | {c.Format} | {c.Kind} | {Score(c.Old)} | {Score(c.New)} | {Delta(c.Old, c.New)} |");
            md.AppendLine();
        }

        md.AppendLine("### Category means (composite)").AppendLine();
        md.AppendLine("| Category | Format | Baseline | Now |").AppendLine("|---|---|---|---|");
        foreach (var (category, formats) in results.Categories)
            foreach (var (format, now) in formats)
                md.AppendLine(CultureInfo.InvariantCulture, $"| {category} | {format} | {Score(baseline.Categories.GetValueOrDefault(category)?.GetValueOrDefault(format))} | {Score(now)} |");
        md.AppendLine();

        var legacy = results.Documents
            .SelectMany(d => d.Value.Where(f => f.Value.ContainsKey(Metrics.Legacy))
                .Select(f => (Category: ScoreSheet.CategoryOf(d.Key), Format: f.Key, Legacy: f.Value[Metrics.Legacy],
                    Now: f.Value.TryGetValue(Metrics.Composite, out var c) ? c : (double?)null)))
            .GroupBy(x => (x.Category, x.Format))
            .OrderBy(g => g.Key.Category, StringComparer.Ordinal).ThenBy(g => g.Key.Format, StringComparer.Ordinal)
            .ToList();
        if (legacy.Count > 0)
        {
            md.AppendLine("### SalPDF 0.28 reference (legacy, not gated)").AppendLine();
            md.AppendLine("Target before a format is called equal to 0.28: every document scores at least its legacy score.").AppendLine();
            md.AppendLine("| Category | Format | Legacy mean | Now mean | Documents below legacy |").AppendLine("|---|---|---|---|---|");
            foreach (var g in legacy)
            {
                var now = g.All(x => x.Now is not null) ? Math.Round(g.Average(x => x.Now!.Value), 6) : (double?)null;
                var below = now is null ? "–" : g.Count(x => x.Now < x.Legacy).ToString(CultureInfo.InvariantCulture);
                md.AppendLine(CultureInfo.InvariantCulture, $"| {g.Key.Category} | {g.Key.Format} | {Score(Math.Round(g.Average(x => x.Legacy), 6))} | {Score(now)} | {below} |");
            }
            md.AppendLine();
        }

        md.AppendLine("### Toolchain").AppendLine();
        md.AppendLine("| Key | Value |").AppendLine("|---|---|");
        foreach (var (key, value) in results.Toolchain) md.AppendLine(CultureInfo.InvariantCulture, $"| {key} | `{value}` |");
        return md.ToString().ReplaceLineEndings("\n");
    }

    private static string Score(double? value) => value is { } v ? RegressionGate.F(v) : "–";

    private static string Delta(double? old, double? now) =>
        old is { } o && now is { } n ? (n - o >= 0 ? "+" : "") + RegressionGate.F(Math.Round(n - o, 6)) : "–";

    private static string Cell(string text) => text.Replace("|", "\\|", StringComparison.Ordinal);}
