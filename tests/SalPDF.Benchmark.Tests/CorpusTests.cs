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

    [Fact]
    public void Ebooks_AreTheSameOnEveryRun()
    {
        var first = EbookGenerator.Generate(Path.Combine(_dir, "a"), 2);
        var second = EbookGenerator.Generate(Path.Combine(_dir, "b"), 2);
        Assert.Equal(first.Select(d => Hash(d.SourcePath)), second.Select(d => Hash(d.SourcePath)));
        Assert.All(first, d => Assert.EndsWith("source.epub", d.SourcePath, StringComparison.Ordinal));
        Assert.Empty(CorpusStore.Validate(Path.Combine(_dir, "a")));
        Assert.Equal(first.Select(d => d.Id), CorpusStore.List(Path.Combine(_dir, "a")).Select(d => d.Id));
    }

    [Fact]
    public async Task Ebooks_HaveNestedContentsAndLinks_AndLosingThemCosts()
    {
        if (!MuPdfEngine.IsAvailable)
        {
            const string reason = "Native salpdf_mupdf library not found (build it with native/build-mupdf.*).";
            Assert.False(Environment.GetEnvironmentVariable("SALPDF_REQUIRE_MUPDF") == "1", reason);
            Assert.Skip(reason);
        }
        var ct = TestContext.Current.CancellationToken;
        using var engine = new MuPdfEngine();
        var documents = EbookGenerator.Generate(Path.Combine(_dir, "books"), 2); // EPUB 3 and EPUB 2
        foreach (var document in documents)
        {
            using var book = engine.Open(document.SourcePath, null, EbookPdfConverter.Layout);
            var outline = book.GetOutline();
            Assert.Contains(outline, o => o.Level == 0);
            Assert.Contains(outline, o => o.Level == 1);
            Assert.Equal(2, book.GetLinks(0).Count);
        }

        // PDF conversions skip a book; the book is measured as format pdf only.
        var weights = new MetricWeights(new() { ["ir"] = new() { ["text"] = 1 }, ["pdf"] = new() { ["text"] = 1 } });
        var converter = new EbookPdfConverter(engine);
        var results = new BenchmarkRunner([new ExtractionConverter(engine), converter], weights)
            .Run(documents, Path.Combine(_dir, "out"), new Dictionary<string, string>(), TextWriter.Null, ct);
        Assert.Null(results.Failures);
        foreach (var document in documents)
        {
            var scores = Assert.Single(results.Documents[document.Id]).Value;
            Assert.Equal(1, scores[Metrics.Text]);
            Assert.Equal(1, scores[Metrics.Bookmarks]);
            Assert.Equal(1, scores[Metrics.Links]);
        }

        // A PDF without them scores 0 on both.
        var output = BenchmarkRunner.OutputFolder(Path.Combine(_dir, "out", "outputs"), documents[0].Id, "pdf");
        await Core.Reading.EbookToPdf.ConvertAsync(engine, documents[0].SourcePath, Path.Combine(output, EbookPdfConverter.OutputName),
            EbookPdfConverter.Options with { Bookmarks = false, Links = false }, cancellationToken: ct);
        var measured = converter.Measure(documents[0].SourcePath, output, ct);
        Assert.Equal(0, measured[Metrics.Bookmarks]);
        Assert.Equal(0, measured[Metrics.Links]);
    }

    [Fact]
    public void Scans_ArePicturesOnly_TheSameOnEveryRun_AndMeasuredAsScanPdfOnly()
    {
        if (!MuPdfEngine.IsAvailable)
        {
            const string reason = "Native salpdf_mupdf library not found (build it with native/build-mupdf.*).";
            Assert.False(Environment.GetEnvironmentVariable("SALPDF_REQUIRE_MUPDF") == "1", reason);
            Assert.Skip(reason);
        }
        using var engine = new MuPdfEngine();
        using var measurer = engine.CreateEmpty();
        var generator = new CorpusGenerator(ScanGenerator.Measure(measurer));
        var first = ScanGenerator.Generate(engine, generator, Path.Combine(_dir, "a"), 2);
        var second = ScanGenerator.Generate(engine, generator, Path.Combine(_dir, "b"), 2);
        Assert.Equal(first.Select(d => Hash(d.SourcePath)), second.Select(d => Hash(d.SourcePath)));
        Assert.All(first, d => Assert.EndsWith("source.scan.pdf", d.SourcePath, StringComparison.Ordinal));
        Assert.Empty(CorpusStore.Validate(Path.Combine(_dir, "a")));
        using (var scan = engine.Open(first[0].SourcePath)) Assert.Equal("", scan.ExtractText(0).GetText().Trim());

        Assert.SkipWhen(ScanPdfConverter.TessdataDirectory is null, "SALPDF_TESSDATA is not set.");
        var weights = new MetricWeights(new() { ["ir"] = new() { ["text"] = 1 }, ["scan-pdf"] = new() { ["text"] = 1 } });
        var results = new BenchmarkRunner([new ExtractionConverter(engine), new ScanPdfConverter(engine)], weights)
            .Run(first, Path.Combine(_dir, "out"), new Dictionary<string, string>(), TextWriter.Null, TestContext.Current.CancellationToken);
        Assert.Null(results.Failures);
        foreach (var document in first)
        {
            var (format, scores) = Assert.Single(results.Documents[document.Id]);
            Assert.Equal("scan-pdf", format);
            Assert.InRange(scores[Metrics.Text], 0.7, 1);
        }
    }

    [Fact]
    public void Books_AreTheSameOnEveryRun_AndMeasuredAsEpubOnly()
    {
        if (!MuPdfEngine.IsAvailable)
        {
            const string reason = "Native salpdf_mupdf library not found (build it with native/build-mupdf.*).";
            Assert.False(Environment.GetEnvironmentVariable("SALPDF_REQUIRE_MUPDF") == "1", reason);
            Assert.Skip(reason);
        }
        using var engine = new MuPdfEngine();
        using var measurer = engine.CreateEmpty();
        var first = BookGenerator.Generate(ScanGenerator.Measure(measurer), Path.Combine(_dir, "a"), 4);
        var second = BookGenerator.Generate(ScanGenerator.Measure(measurer), Path.Combine(_dir, "b"), 4);
        Assert.Equal(first.Select(d => Hash(d.SourcePath)), second.Select(d => Hash(d.SourcePath)));
        Assert.All(first, d => Assert.EndsWith("source.book.pdf", d.SourcePath, StringComparison.Ordinal));
        Assert.Empty(CorpusStore.Validate(Path.Combine(_dir, "a")));

        var weights = new MetricWeights(new() { ["ir"] = new() { ["text"] = 1 }, ["epub"] = new() { ["text"] = 0.7, ["table"] = 0.3 } });
        var results = new BenchmarkRunner([new ExtractionConverter(engine), new EpubConverter(engine)], weights)
            .Run(first, Path.Combine(_dir, "out"), new Dictionary<string, string>(), TextWriter.Null, TestContext.Current.CancellationToken);
        Assert.Null(results.Failures);
        foreach (var document in first)
        {
            var (format, scores) = Assert.Single(results.Documents[document.Id]);
            Assert.Equal("epub", format);
            Assert.InRange(scores[Metrics.Text], 0.95, 1);
            Assert.All([Metrics.Bookmarks, Metrics.Links, Metrics.Notes, Metrics.Objects], metric => Assert.InRange(scores[metric], 0.5, 1));
        }
    }

    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
}
