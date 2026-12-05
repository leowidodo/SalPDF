// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Globalization;
using System.Text;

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

        md.AppendLine("### Toolchain").AppendLine();
        md.AppendLine("| Key | Value |").AppendLine("|---|---|");
        foreach (var (key, value) in results.Toolchain) md.AppendLine(CultureInfo.InvariantCulture, $"| {key} | `{value}` |");
        return md.ToString().ReplaceLineEndings("\n");
    }

    private static string Score(double? value) => value is { } v ? RegressionGate.F(v) : "–";

    private static string Delta(double? old, double? now) =>
        old is { } o && now is { } n ? (n - o >= 0 ? "+" : "") + RegressionGate.F(Math.Round(n - o, 6)) : "–";

    private static string Cell(string text) => text.Replace("|", "\\|", StringComparison.Ordinal);}
