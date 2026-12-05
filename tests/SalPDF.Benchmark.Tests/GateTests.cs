// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using SalPDF.Benchmark.Gate;
using SalPDF.Benchmark.Scoring;
using Xunit;

namespace SalPDF.Benchmark.Tests;

public sealed class RegressionGateTests
{
    private static readonly Dictionary<string, string> Tools = new() { ["engine"] = "mupdf 1.28.7", ["sdk"] = "10.0.401" };

    internal static ScoreSheet Sheet(params (string Doc, double Text, double Composite)[] docs)
    {
        var sheet = new ScoreSheet { Toolchain = new(Tools, StringComparer.Ordinal) };
        foreach (var (doc, text, composite) in docs)
            sheet.SetScores(doc, "ir", new Dictionary<string, double> { [Metrics.Text] = text, [Metrics.Composite] = composite });
        sheet.RecomputeCategories();
        return sheet;
    }

    private static IReadOnlyList<string> Rules(GateReport report) => [.. report.Violations.Select(v => v.Rule)];

    [Fact]
    public void SameScoresPass()
    {
        var report = RegressionGate.Evaluate(Sheet(("letter/a", 0.9, 0.8)), Sheet(("letter/a", 0.9, 0.8)));
        Assert.True(report.Passed);
        Assert.Equal(ChangeKind.Unchanged, Assert.Single(report.Changes).Kind);
    }

    [Fact]
    public void DeliberatelyLoweredScoreIsRejected()
    {
        // 0.9 × 0.995 = 0.8955: 0.8954 fails, 0.8956 is within tolerance for the document (but lowers the category mean).
        var report = RegressionGate.Evaluate(Sheet(("letter/a", 0.9, 0.9)), Sheet(("letter/a", 0.8954, 0.9)));
        Assert.False(report.Passed);
        var violation = Assert.Single(report.Violations);
        Assert.Equal(("regressed", "letter/a", "ir", Metrics.Text), (violation.Rule, violation.Subject, violation.Format, violation.Metric));

        Assert.True(RegressionGate.Evaluate(Sheet(("letter/a", 0.9, 0.9)), Sheet(("letter/a", 0.8956, 0.9))).Passed);
    }

    [Fact]
    public void PerfectScoreMustStayPerfect()
    {
        var report = RegressionGate.Evaluate(Sheet(("letter/a", 1.0, 0.9)), Sheet(("letter/a", 0.999999, 0.9)));
        Assert.Equal(["perfect-lost"], Rules(report));
    }

    [Fact]
    public void CategoryMeanMayNotDropEvenWithinTheDocumentTolerance()
    {
        var baseline = Sheet(("table/a", 0.9, 0.9), ("table/b", 0.9, 0.9));
        var report = RegressionGate.Evaluate(baseline, Sheet(("table/a", 0.9, 0.898), ("table/b", 0.9, 0.9)));
        Assert.Equal(["category-mean"], Rules(report));
        Assert.Equal(ChangeKind.Regressed, report.Changes.Single(c => c.DocumentId == "table/a").Kind);
    }

    [Fact]
    public void GainsElsewhereDoNotHideALoss()
    {
        var baseline = Sheet(("table/a", 0.9, 0.9), ("table/b", 0.5, 0.5));
        var report = RegressionGate.Evaluate(baseline, Sheet(("table/a", 0.8, 0.8), ("table/b", 0.9, 0.9)));
        Assert.Contains("regressed", Rules(report));
        Assert.DoesNotContain("category-mean", Rules(report));
    }

    [Fact]
    public void FailedOrMissingDocumentsFail()
    {
        var baseline = Sheet(("letter/a", 0.9, 0.9), ("letter/b", 0.9, 0.9));
        var results = Sheet(("letter/a", 0.9, 0.9));
        Assert.Contains("missing", Rules(RegressionGate.Evaluate(baseline, results)));
        results.AddFailure("letter/b", "ir", "PdfEngineException: broken");
        Assert.Contains("failed", Rules(RegressionGate.Evaluate(baseline, results)));
    }

    [Fact]
    public void MetricNoLongerScoredFails()
    {
        var results = new ScoreSheet { Toolchain = new(Tools, StringComparer.Ordinal) };
        results.SetScores("letter/a", "ir", new Dictionary<string, double> { [Metrics.Composite] = 0.9 });
        results.RecomputeCategories();
        var report = RegressionGate.Evaluate(Sheet(("letter/a", 0.9, 0.9)), results);
        Assert.Equal(["missing"], Rules(report));
        Assert.Equal(Metrics.Text, report.Violations[0].Metric);
    }

    [Fact]
    public void UnrecordedToolchainChangeFails()
    {
        var results = Sheet(("letter/a", 0.9, 0.9));
        results.Toolchain["engine"] = "mupdf 1.29.0";
        var violation = Assert.Single(RegressionGate.Evaluate(Sheet(("letter/a", 0.9, 0.9)), results).Violations);
        Assert.Equal(("toolchain", "engine"), (violation.Rule, violation.Subject));
    }

    [Fact]
    public void LegacyReferenceIsNeverGated()
    {
        var baseline = Sheet(("letter/a", 0.9, 0.9));
        baseline.Documents["letter/a"]["ir"][Metrics.Legacy] = 0.95;
        Assert.True(RegressionGate.Evaluate(baseline, Sheet(("letter/a", 0.9, 0.9))).Passed);
    }

    [Fact]
    public void NewDocumentsAreReportedAndPass()
    {
        var report = RegressionGate.Evaluate(Sheet(("letter/a", 0.9, 0.9)), Sheet(("letter/a", 0.9, 0.9), ("letter/b", 0.1, 0.1)));
        Assert.True(report.Passed);
        Assert.Equal(ChangeKind.New, report.Changes.Single(c => c.DocumentId == "letter/b").Kind);
    }

    [Fact]
    public void ReportListsViolationsAndChanges()
    {
        var baseline = Sheet(("letter/a", 0.9, 0.9));
        var results = Sheet(("letter/a", 0.5, 0.5));
        var markdown = GateReportWriter.Write(RegressionGate.Evaluate(baseline, results), baseline, results, []);
        Assert.Contains("❌ Regression gate failed", markdown, StringComparison.Ordinal);
        Assert.Contains("| letter/a | ir | Regressed | 0.9 | 0.5 | -0.4 |", markdown, StringComparison.Ordinal);
    }
}

public sealed class RatchetTests
{
    [Fact]
    public void TakesTheMaximumAndNeverLowers()
    {
        var baseline = RegressionGateTests.Sheet(("letter/a", 0.9, 0.8), ("letter/b", 0.7, 0.7));
        var results = RegressionGateTests.Sheet(("letter/a", 0.95, 0.75), ("letter/c", 0.6, 0.6));
        results.Toolchain["engine"] = "mupdf 1.29.0";
        var merged = Ratchet.Apply(baseline, results);

        Assert.Equal(0.95, merged.Documents["letter/a"]["ir"][Metrics.Text]);
        Assert.Equal(0.8, merged.Documents["letter/a"]["ir"][Metrics.Composite]);
        Assert.Equal(0.7, merged.Documents["letter/b"]["ir"][Metrics.Composite]); // not in the run: kept
        Assert.Equal(0.6, merged.Documents["letter/c"]["ir"][Metrics.Composite]); // new: first score
        Assert.Equal("mupdf 1.29.0", merged.Toolchain["engine"]);
        Assert.Equal(Math.Round((0.8 + 0.7 + 0.6) / 3, 6), merged.Categories["letter"]["ir"]);
        Assert.Empty(BaselineAudit.Decreases(baseline, merged));
    }

    [Fact]
    public void RatchetedBaselinePassesTheGateForTheSameResults()
    {
        var results = RegressionGateTests.Sheet(("letter/a", 0.9, 0.9), ("table/b", 0.5, 0.6));
        Assert.True(RegressionGate.Evaluate(Ratchet.Apply(new ScoreSheet(), results), results).Passed);
    }

    [Fact]
    public void SaveAndLoadRoundTrip()
    {
        var path = Path.Combine(Directory.CreateTempSubdirectory("salpdf-bench-").FullName, "baseline.json");
        var sheet = RegressionGateTests.Sheet(("letter/a", 0.123456, 0.654321));
        sheet.Save(path);
        var loaded = ScoreSheet.Load(path);
        Assert.Equal(0.654321, loaded.Documents["letter/a"]["ir"][Metrics.Composite]);
        Assert.Equal(sheet.Categories["letter"]["ir"], loaded.Categories["letter"]["ir"]);
        Assert.DoesNotContain("\r", File.ReadAllText(path), StringComparison.Ordinal);
        Assert.DoesNotContain("failures", File.ReadAllText(path), StringComparison.Ordinal);
    }
}

public sealed class BaselineAuditTests
{
    private const string Header = "| Tanggal | Dokumen | Format | Metrik | Skor | Alasan | PR |\n|---|---|---|---|---|---|---|\n";

    private static readonly ScoreSheet Before = RegressionGateTests.Sheet(("letter/a", 0.9, 0.9));
    private static readonly ScoreSheet After = RegressionGateTests.Sheet(("letter/a", 0.8, 0.9));

    [Fact]
    public void UnchangedOrRaisedBaselineNeedsNothing() =>
        Assert.Empty(BaselineAudit.Check(Before, RegressionGateTests.Sheet(("letter/a", 0.95, 0.9)), "", labelApproved: false));

    [Fact]
    public void DecreaseWithoutLabelOrEntryIsRejected()
    {
        var violations = BaselineAudit.Check(Before, After, Header, labelApproved: false);
        Assert.Equal(["decrease-unapproved", "decrease-undocumented"], violations.Select(v => v.Rule));
    }

    [Fact]
    public void DecreaseNeedsBothLabelAndEntry()
    {
        const string entry = Header + "| 2026-12-05 | letter/a | ir | text | 0.9 → 0.8 | golden text was wrong | #9 |\n";
        Assert.Equal(["decrease-unapproved"], BaselineAudit.Check(Before, After, entry, labelApproved: false).Select(v => v.Rule));
        Assert.Equal(["decrease-undocumented"], BaselineAudit.Check(Before, After, Header, labelApproved: true).Select(v => v.Rule));
        Assert.Empty(BaselineAudit.Check(Before, After, entry, labelApproved: true));
    }

    [Fact]
    public void EntryWithoutReasonOrInsideACodeBlockDoesNotCount()
    {
        Assert.Empty(ChangelogEntry.Parse(Header + "| 2026-12-05 | letter/a | ir | text | 0.9 → 0.8 |  | #9 |\n"));
        Assert.Empty(ChangelogEntry.Parse("```text\n| 2026-12-05 | letter/a | ir | text | 0.9 → 0.8 | example | #9 |\n```\n"));
    }

    [Fact]
    public void WildcardCoversARemovedDocument()
    {
        var removed = new ScoreSheet { Toolchain = Before.Toolchain };
        var decreases = BaselineAudit.Decreases(Before, removed);
        Assert.Equal(2, decreases.Count);
        Assert.All(decreases, d => Assert.Null(d.New));
        const string entry = Header + "| 2026-12-05 | letter/a | ir | * | removed | duplicate of letter/b | #9 |\n";
        Assert.Empty(BaselineAudit.Check(Before, removed, entry, labelApproved: true));
    }

    [Fact]
    public void TheRepositoryChangelogParses()
    {
        var path = Path.Combine(Benchmark.Toolchain.FindRepositoryRoot(AppContext.BaseDirectory), "tests", "corpus", "CHANGELOG.md");
        Assert.DoesNotContain(ChangelogEntry.Parse(File.ReadAllText(path)), e => e.Reason.Length == 0);
    }
}
