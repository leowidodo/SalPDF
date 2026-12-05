// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Globalization;
using SalPDF.Benchmark.Scoring;

namespace SalPDF.Benchmark.Gate;

public enum ChangeKind { Improved, Regressed, Unchanged, New }

/// <param name="Format">Output format, or <c>*</c> for toolchain entries.</param>
public sealed record GateViolation(string Rule, string Subject, string Format, string Metric, string Detail)
{
    public override string ToString() => $"[{Rule}] {Subject} {Format} {Metric}: {Detail}";
}

public sealed record DocumentChange(string DocumentId, string Format, ChangeKind Kind, double? Old, double? New);

public sealed record GateReport(IReadOnlyList<GateViolation> Violations, IReadOnlyList<DocumentChange> Changes)
{
    public bool Passed => Violations.Count == 0;
}

/// <summary>
/// The regression gate (CLAUDE.md §4, docs/MIGRATION_PLAN.md §10.3). A run fails when any of these holds:
/// <list type="number">
/// <item>a document × format × metric (composite included) scores below 0.995 × its baseline;</item>
/// <item>a score that was exactly 1.0 is no longer exactly 1.0;</item>
/// <item>the mean composite of a category × format drops (over the documents in the baseline; 1e-9 tolerance);</item>
/// <item>a baseline document × format failed to convert or is missing from the results;</item>
/// <item>the toolchain differs from the one recorded in the baseline.</item>
/// </list>
/// The <see cref="Metrics.Legacy"/> reference is never gated.
/// </summary>
public static class RegressionGate
{
    public const double RelativeTolerance = 0.995;
    public const double CategoryTolerance = 1e-9;

    public static GateReport Evaluate(ScoreSheet baseline, ScoreSheet results)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        ArgumentNullException.ThrowIfNull(results);
        var violations = new List<GateViolation>();
        var changes = new List<DocumentChange>();

        foreach (var (documentId, formats) in baseline.Documents)
            foreach (var (format, metrics) in formats)
            {
                if (results.Failures?.GetValueOrDefault(documentId)?.GetValueOrDefault(format) is { } error)
                {
                    violations.Add(new("failed", documentId, format, "*", error));
                    continue;
                }
                if (results.Documents.GetValueOrDefault(documentId)?.GetValueOrDefault(format) is not { } current)
                {
                    violations.Add(new("missing", documentId, format, "*", "in the baseline but not in the results"));
                    continue;
                }
                foreach (var (metric, old) in metrics)
                {
                    if (metric == Metrics.Legacy) continue;
                    if (!current.TryGetValue(metric, out var now))
                        violations.Add(new("missing", documentId, format, metric, "metric no longer scored"));
                    else if (old == 1.0 && now != 1.0)
                        violations.Add(new("perfect-lost", documentId, format, metric, $"{F(old)} → {F(now)}"));
                    else if (now < old * RelativeTolerance)
                        violations.Add(new("regressed", documentId, format, metric, $"{F(old)} → {F(now)} (limit {F(old * RelativeTolerance)})"));
                }
                if (!metrics.ContainsKey(Metrics.Composite)) continue; // legacy reference only
                var before = metrics.GetValueOrDefault(Metrics.Composite);
                var after = current.GetValueOrDefault(Metrics.Composite);
                changes.Add(new(documentId, format, after > before ? ChangeKind.Improved : after < before ? ChangeKind.Regressed : ChangeKind.Unchanged, before, after));
            }

        foreach (var (documentId, formats) in results.Documents)
            foreach (var (format, metrics) in formats)
                if (metrics.ContainsKey(Metrics.Composite) && baseline.Documents.GetValueOrDefault(documentId)?.GetValueOrDefault(format)?.ContainsKey(Metrics.Composite) != true)
                    changes.Add(new(documentId, format, ChangeKind.New, null, metrics.GetValueOrDefault(Metrics.Composite)));

        foreach (var (category, formats) in baseline.Categories)
            foreach (var (format, old) in formats)
            {
                var scores = baseline.Documents
                    .Where(d => ScoreSheet.CategoryOf(d.Key) == category && d.Value.ContainsKey(format))
                    .Select(d => results.Documents.GetValueOrDefault(d.Key)?.GetValueOrDefault(format)?.GetValueOrDefault(Metrics.Composite) ?? 0)
                    .ToArray();
                var now = scores.Length == 0 ? 0 : Math.Round(scores.Average(), 6);
                if (now < old - CategoryTolerance)
                    violations.Add(new("category-mean", category, format, Metrics.Composite, $"{F(old)} → {F(now)}"));
            }

        foreach (var key in baseline.Toolchain.Keys.Union(results.Toolchain.Keys).Order(StringComparer.Ordinal))
        {
            var old = baseline.Toolchain.GetValueOrDefault(key);
            var now = results.Toolchain.GetValueOrDefault(key);
            if (old != now)
                violations.Add(new("toolchain", key, "*", "*", $"'{old ?? "(none)"}' → '{now ?? "(none)"}'; record the new toolchain in baseline.json in the same PR"));
        }

        return new GateReport(violations, changes);
    }

    internal static string F(double value) => value.ToString("0.######", CultureInfo.InvariantCulture);
}
