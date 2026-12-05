// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using SalPDF.Benchmark.Scoring;

namespace SalPDF.Benchmark.Gate;

/// <summary>
/// Raises the baseline after a merge (docs/MIGRATION_PLAN.md §10.4): every entry becomes max(baseline, result), new
/// documents enter with their first scores, and the toolchain becomes the one of the run. Nothing is ever lowered and
/// documents missing from the run keep their entries. Only the post-merge workflow runs this.
/// </summary>
public static class Ratchet
{
    public static ScoreSheet Apply(ScoreSheet baseline, ScoreSheet results)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        ArgumentNullException.ThrowIfNull(results);
        var merged = new ScoreSheet { Schema = baseline.Schema, Toolchain = new(results.Toolchain, StringComparer.Ordinal) };
        foreach (var (documentId, formats) in baseline.Documents)
            foreach (var (format, metrics) in formats)
                merged.SetScores(documentId, format, metrics);

        foreach (var (documentId, formats) in results.Documents)
            foreach (var (format, metrics) in formats)
            {
                var old = merged.Documents.GetValueOrDefault(documentId)?.GetValueOrDefault(format);
                var next = new Dictionary<string, double>(old ?? [], StringComparer.Ordinal);
                foreach (var (metric, score) in metrics)
                    next[metric] = old is not null && old.TryGetValue(metric, out var previous) && metric != Metrics.Legacy
                        ? Math.Max(previous, score)
                        : score;
                merged.SetScores(documentId, format, next);
            }

        // Over the same documents the mean can only rise (each composite is a max); new documents may move it either
        // way, which is why the gate always recomputes it over exactly the documents recorded here.
        merged.RecomputeCategories();
        return merged;
    }
}

/// <param name="Old">Score in the base branch; <c>null</c> when the PR removed the entry.</param>
public sealed record ScoreDecrease(string DocumentId, string Format, string Metric, double Old, double? New);

/// <summary>
/// Checks a PR's <c>baseline.json</c> against the base branch (docs/MIGRATION_PLAN.md §10.5): every lowered or removed
/// entry must have a matching line in <c>tests/corpus/CHANGELOG.md</c>, and the PR must carry the
/// <c>approved-score-decrease</c> label (checked by the workflow, passed in as <c>labelApproved</c>).
/// </summary>
public static class BaselineAudit
{
    public const string ApprovalLabel = "approved-score-decrease";

    public static IReadOnlyList<ScoreDecrease> Decreases(ScoreSheet before, ScoreSheet after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        var decreases = new List<ScoreDecrease>();
        foreach (var (documentId, formats) in before.Documents)
            foreach (var (format, metrics) in formats)
                foreach (var (metric, old) in metrics)
                {
                    if (metric == Metrics.Legacy) continue;
                    var now = after.Documents.GetValueOrDefault(documentId)?.GetValueOrDefault(format)?.TryGetValue(metric, out var value) == true
                        ? value : (double?)null;
                    if (now is null || now < old) decreases.Add(new(documentId, format, metric, old, now));
                }
        return decreases;
    }

    public static IReadOnlyList<GateViolation> Check(ScoreSheet before, ScoreSheet after, string changelogMarkdown, bool labelApproved)
    {
        ArgumentNullException.ThrowIfNull(changelogMarkdown);
        var entries = ChangelogEntry.Parse(changelogMarkdown);
        var violations = new List<GateViolation>();
        var decreases = Decreases(before, after);
        if (decreases.Count > 0 && !labelApproved)
            violations.Add(new("decrease-unapproved", "baseline.json", "*", "*",
                $"{decreases.Count} score(s) lowered or removed; the PR needs the '{ApprovalLabel}' label and owner approval"));
        foreach (var d in decreases)
            if (!entries.Any(e => e.Covers(d)))
                violations.Add(new("decrease-undocumented", d.DocumentId, d.Format, d.Metric,
                    $"{RegressionGate.F(d.Old)} → {(d.New is { } n ? RegressionGate.F(n) : "removed")} has no tests/corpus/CHANGELOG.md entry"));
        return violations;
    }
}

/// <summary>
/// A row of the table in <c>tests/corpus/CHANGELOG.md</c>:
/// <c>| date | category/doc-id | format | metric | old → new | reason | PR |</c>. A metric of <c>*</c> covers all metrics
/// of that document × format (for a removed document). Rows inside fenced code blocks are examples and are ignored.
/// </summary>
public sealed record ChangelogEntry(string DocumentId, string Format, string Metric, string Reason)
{
    public bool Covers(ScoreDecrease decrease)
    {
        ArgumentNullException.ThrowIfNull(decrease);
        return DocumentId == decrease.DocumentId && Format == decrease.Format && (Metric == "*" || Metric == decrease.Metric);
    }

    public static IReadOnlyList<ChangelogEntry> Parse(string markdown)
    {
        ArgumentNullException.ThrowIfNull(markdown);
        var entries = new List<ChangelogEntry>();
        var fenced = false;
        foreach (var line in markdown.Split('\n'))
        {
            if (line.TrimStart().StartsWith("```", StringComparison.Ordinal)) fenced = !fenced;
            if (fenced) continue; // examples in code blocks are not entries
            var cells = line.Trim().Trim('|').Split('|').Select(c => c.Trim()).ToArray();
            if (!line.TrimStart().StartsWith('|') || cells.Length < 7 || !cells[1].Contains('/', StringComparison.Ordinal)) continue;
            if (cells[5].Length == 0) continue; // a reason is mandatory
            entries.Add(new(cells[1], cells[2], cells[3], cells[5]));
        }
        return entries;
    }
}
