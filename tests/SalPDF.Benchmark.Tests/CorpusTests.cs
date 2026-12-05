// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Security.Cryptography;
using SalPDF.Benchmark.Converters;
using SalPDF.Benchmark.Corpus;
using SalPDF.Benchmark.Gate;
using SalPDF.Benchmark.Scoring;
using SalPDF.Engine;
using SalPDF.Engine.MuPdf;
using Xunit;

namespace SalPDF.Benchmark.Tests;

public sealed class CorpusTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("salpdf-corpus-").FullName;

    /// <summary>Half an em per character: enough to test wrapping without the native engine.</summary>
    private static double FakeMeasure(string text, CorpusFont font, double size) => text.Length * size * 0.5;

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public void TypesetterWrapsAndRecordsTheGolden()
    {
        var t = new Typesetter(FakeMeasure);
        t.NewPage();
        // 10 pt → 5 pt per character; 100 pt fits 20 characters per line.
        var bottom = t.Paragraph([new Run("aaaa bbbb cccc"), new Run("dddd eeee", CorpusFont.HelveticaBold)], 50, 100, 100, 10);
        var golden = t.Golden();

        Assert.Equal(["aaaa bbbb cccc dddd eeee"], golden.Paragraphs);
        // "aaaa bbbb cccc dddd" is 19 characters; "eeee" wraps. Box: 7.5 above the first baseline, 2.5 below the second.
        Assert.Equal(100 + 7.5 + 13 + 2.5, bottom, 9);
        var block = Assert.Single(Assert.Single(golden.Layout!).Blocks);
        Assert.Equal(new LayoutBlock(BlockType.Paragraph, 50, 100, 95, 23), block);
        Assert.Equal(["aaaa bbbb cccc", "dddd", "eeee"], golden.Spans!.Select(s => s.Text));
        Assert.Equal([false, true, true], golden.Spans!.Select(s => s.Bold));
    }

    [Fact]
    public void TypesetterRecordsTablesAsOneBlockWithCellParagraphs()
    {
        var t = new Typesetter(FakeMeasure);
        t.NewPage();
        t.Table([[new CellSpec("Head", 2, CorpusFont.HelveticaBold)], [new CellSpec("a"), new CellSpec("b")]], 0, 0, [100, 100], 10);
        var golden = t.Golden();
        Assert.Equal(["Head", "a", "b"], golden.Paragraphs);
        Assert.Equal(BlockType.Table, Assert.Single(golden.Layout![0].Blocks).Type);
        var table = Assert.Single(golden.Tables!);
        Assert.Equal(2, table.Rows[0][0].ColSpan);
        Assert.Equal(["a", "b"], table.Rows[1].Select(c => c.Text));
    }

    [Fact]
    public void WriterRejectsTextOutsideWinAnsi()
    {
        var page = new CorpusPdfWriter().AddPage(100, 100);
        Assert.Throws<ArgumentException>(() => page.Text("€ 5", 0, 10, CorpusFont.Helvetica, 10, PdfColor.Black));
        Assert.True(CorpusPdfWriter.CanEncode("café déjà vu"));
    }

    [Fact]
    public void GeneratorIsDeterministic()
    {
        var first = new CorpusGenerator(FakeMeasure).Generate(Path.Combine(_dir, "one"), 2);
        var second = new CorpusGenerator(FakeMeasure).Generate(Path.Combine(_dir, "two"), 2);
        Assert.Equal(CorpusGenerator.Categories.Count * 2, first.Count);
        foreach (var (a, b) in first.Zip(second))
            foreach (var file in Directory.EnumerateFiles(a.Directory, "*", SearchOption.AllDirectories))
                Assert.Equal(Hash(file), Hash(Path.Combine(b.Directory, Path.GetRelativePath(a.Directory, file))));
    }

    [Fact]
    public void GeneratedCorpusIsValidAndGoldensRoundTrip()
    {
        var root = Path.Combine(_dir, "corpus");
        var written = new CorpusGenerator(FakeMeasure).Generate(root, 1);
        Assert.Empty(CorpusStore.Validate(root));
        Assert.Equal(written.Select(d => d.Id), CorpusStore.List(root).Select(d => d.Id));

        var invoice = CorpusStore.List(root).Single(d => d.Category == "invoice");
        var golden = CorpusStore.ReadGolden(invoice);
        CorpusStore.WriteGolden(Path.Combine(_dir, "copy", "golden"), golden);
        var copy = CorpusStore.ReadGolden(new CorpusDocument(invoice.Id, Path.Combine(_dir, "copy")));

        Assert.NotEmpty(golden.Tables!);
        Assert.Equal(golden.Paragraphs, copy.Paragraphs);
        foreach (var file in new[] { "text.txt", "layout.json", "tables.json", "fonts.json" })
            Assert.Equal(File.ReadAllText(Path.Combine(invoice.GoldenDirectory, file)), File.ReadAllText(Path.Combine(_dir, "copy", "golden", file)));
        var all = new Dictionary<string, double> { ["text"] = 1, ["layout"] = 1, ["table"] = 1, ["font"] = 1 };
        Assert.All(Scorer.Score(golden, copy, all).Values, score => Assert.Equal(1, score));
    }

    [Fact]
    public void ValidateReportsBadProvenance()
    {
        var root = Path.Combine(_dir, "bad");
        var doc = Directory.CreateDirectory(Path.Combine(root, "letter", "x")).FullName;
        File.WriteAllBytes(Path.Combine(doc, "source.pdf"), [0x25]);
        Assert.Contains(CorpusStore.Validate(root), p => p.Contains("meta.json is missing", StringComparison.Ordinal));

        CorpusStore.WriteMeta(doc, new CorpusMeta("letter/x", "letter", "id", "scanned from a customer", "Proprietary", true));
        var problems = CorpusStore.Validate(root);
        Assert.Contains(problems, p => p.Contains("allowlist", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("personal data", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("golden/text.txt", StringComparison.Ordinal));
    }

    [Fact]
    public void PrivateCorpus_AllowsRealDocumentsWithPermission()
    {
        var root = Path.Combine(_dir, "private");
        var doc = Directory.CreateDirectory(Path.Combine(root, "lab", "x")).FullName;
        File.WriteAllBytes(Path.Combine(doc, "source.pdf"), [0x25]);
        Directory.CreateDirectory(Path.Combine(doc, "golden"));
        File.WriteAllText(Path.Combine(doc, "golden", "text.txt"), "x");
        CorpusStore.WriteMeta(doc, new CorpusMeta("lab/x", "lab", "id", "shared by its owner", "LicenseRef-Private-Permission", true));
        Assert.Empty(CorpusStore.Validate(root, privateCorpus: true));
        Assert.Contains(CorpusStore.Validate(root), p => p.Contains("personal data", StringComparison.Ordinal));
        CorpusStore.WriteMeta(doc, new CorpusMeta("lab/x", "lab", "id", "shared by its owner", "", true));
        Assert.Contains(CorpusStore.Validate(root, privateCorpus: true), p => p.Contains("permission", StringComparison.Ordinal));
    }

    [Fact]
    public void QuarantineIsNotACategory()
    {
        var root = Path.Combine(_dir, "q");
        var doc = Directory.CreateDirectory(Path.Combine(root, "_quarantine", "x")).FullName;
        File.WriteAllBytes(Path.Combine(doc, "source.pdf"), [0x25]);
        Assert.Empty(CorpusStore.List(root));
    }

    /// <summary>End to end with the real engine: generated PDFs extract back to their goldens.</summary>
    [Fact]
    public void ExtractionOfTheSyntheticCorpusMatchesItsGolden()
    {
        if (!MuPdfEngine.IsAvailable)
        {
            const string reason = "Native salpdf_mupdf library not found (build it with native/build-mupdf.*).";
            Assert.False(Environment.GetEnvironmentVariable("SALPDF_REQUIRE_MUPDF") == "1", reason);
            Assert.Skip(reason);
        }
        using var engine = new MuPdfEngine();
        using var measurer = engine.CreateEmpty();
        var root = Path.Combine(_dir, "real");
        var documents = new CorpusGenerator((text, font, size) => font == CorpusFont.Courier ? 0.6 * size * text.Length
            : measurer.MeasureText(text, size, font switch
            {
                CorpusFont.HelveticaBold => TextStyle.Bold,
                CorpusFont.HelveticaOblique => TextStyle.Italic,
                CorpusFont.HelveticaBoldOblique => TextStyle.Bold | TextStyle.Italic,
                _ => TextStyle.None,
            })).Generate(root, 1);

        var weights = new MetricWeights(new() { ["ir"] = new() { ["text"] = 0.5, ["layout"] = 0.3, ["font"] = 0.2 } });
        var results = new BenchmarkRunner([new ExtractionConverter(engine)], weights)
            .Run(documents, Path.Combine(_dir, "out"), new Dictionary<string, string>(), TextWriter.Null, TestContext.Current.CancellationToken);

        Assert.Null(results.Failures);
        foreach (var document in documents)
        {
            var scores = results.Documents[document.Id]["ir"];
            Assert.Equal(1, scores[Metrics.Font]);
            Assert.InRange(scores[Metrics.Text], 0.7, 1);
        }
        Assert.Equal(1, results.Documents["letter/letter-01"]["ir"][Metrics.Text]);
        Assert.Equal(1, results.Documents["report/report-01"]["ir"][Metrics.Text]);
        Assert.True(RegressionGate.Evaluate(Ratchet.Apply(new ScoreSheet(), results), results).Passed);
    }

    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
}
