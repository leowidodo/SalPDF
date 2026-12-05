// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using SalPDF.Benchmark.Converters;
using SalPDF.Benchmark.Corpus;
using SalPDF.Benchmark.Gate;
using SalPDF.Benchmark.Report;
using SalPDF.Benchmark.Scoring;
using SalPDF.Engine;
using SalPDF.Engine.MuPdf;
using Xunit;

namespace SalPDF.Benchmark.Tests;

public sealed class ReportTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("salpdf-report-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public void PngRoundTripsThroughZlibAndTheUpFilter()
    {
        var canvas = new Canvas(3, 2);
        var expected = new byte[] { 255, 0, 0, 0, 255, 0, 0, 0, 255, 10, 20, 30, 250, 5, 128, 0, 0, 0 };
        expected.CopyTo(canvas.Pixels, 0);

        var png = PngWriter.Encode(canvas);
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }, png[..8]);
        var chunks = new List<(string Type, byte[] Data)>();
        for (var i = 8; i < png.Length;)
        {
            var length = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(i));
            var type = Encoding.ASCII.GetString(png, i + 4, 4);
            var data = png.AsSpan(i + 8, length).ToArray();
            var crc = BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(i + 8 + length));
            Assert.Equal(crc, PngWriter.Crc(0xFFFFFFFFu, png.AsSpan(i + 4, 4 + length)) ^ 0xFFFFFFFFu);
            chunks.Add((type, data));
            i += 12 + length;
        }
        Assert.Equal(["IHDR", "IDAT", "IEND"], chunks.Select(c => c.Type));
        Assert.Equal(3, BinaryPrimitives.ReadInt32BigEndian(chunks[0].Data));
        Assert.Equal(2, BinaryPrimitives.ReadInt32BigEndian(chunks[0].Data.AsSpan(4)));
        Assert.Equal(new byte[] { 8, 2, 0, 0, 0 }, chunks[0].Data[8..]);

        using var inflated = new MemoryStream();
        using (var zlib = new ZLibStream(new MemoryStream(chunks[1].Data), CompressionMode.Decompress)) zlib.CopyTo(inflated);
        var raw = inflated.ToArray();
        Assert.Equal(2 * (1 + 9), raw.Length);
        var pixels = new byte[18];
        for (var y = 0; y < 2; y++)
            for (var x = 0; x < 9; x++)
            {
                var value = raw[y * 10 + 1 + x];
                pixels[y * 9 + x] = raw[y * 10] switch
                {
                    0 => value,
                    2 => unchecked((byte)(value + pixels[(y - 1) * 9 + x])),
                    var f => throw new InvalidDataException($"filter {f}"),
                };
            }
        Assert.Equal(expected, pixels);
    }

    [Fact]
    public void DiffMarksBlocksOnlyInTheReferenceOnlyNowAndInBoth()
    {
        var source = new Canvas(100, 100);
        var reference = new LayoutPage(100, 100, [new LayoutBlock(BlockType.Paragraph, 0, 0, 50, 100)]);
        var now = new LayoutPage(100, 100, [new LayoutBlock(BlockType.Paragraph, 25, 0, 50, 100)]);

        var diff = ReportRenderer.Diff(source, reference, now);

        var onlyReference = diff[10, 50];
        Assert.True(onlyReference.R > onlyReference.B && onlyReference.R > onlyReference.G, $"{onlyReference}");
        var both = diff[40, 50];
        Assert.True(both.R < 240 && Math.Abs(both.R - both.B) < 10, $"{both}");
        var onlyNow = diff[60, 50];
        Assert.True(onlyNow.B > onlyNow.R, $"{onlyNow}");
        Assert.Equal(((byte)255, (byte)255, (byte)255), diff[90, 50]);
    }

    [Fact]
    public void BoxesScaleFromThePagesOwnSize()
    {
        // A 200 × 200 pt page drawn on a 100 × 100 canvas: the block at (100, 100) lands at pixel (50, 50).
        var boxes = ReportRenderer.Boxes(new Canvas(100, 100), new LayoutPage(200, 200, [new LayoutBlock(BlockType.Image, 100, 100, 40, 40)]));
        Assert.Equal(((byte)0xf0, (byte)0x8c, (byte)0x00), boxes[50, 60]);  // outline, image colour
        Assert.Equal(((byte)255, (byte)255, (byte)255), boxes[40, 40]);      // outside, faded white stays white
    }

    [Fact]
    public void ChangedRowsListOnlyTheMetricsThatMoved()
    {
        var baseline = Sheet(0.9, 0.8, 0.85, legacy: 0.5);
        var results = Sheet(0.95, 0.8, 0.875, legacy: 0.5);
        var report = RegressionGate.Evaluate(baseline, results);

        var row = Assert.Single(GateReportWriter.Changed(report, baseline, results));
        Assert.Equal(ChangeKind.Improved, row.Change.Kind);
        var moved = Assert.Single(row.Metrics);
        Assert.Equal(new MetricDelta(Metrics.Text, 0.9, 0.95), moved);

        var markdown = GateReportWriter.Write(report, baseline, results, []);
        Assert.Contains("| letter/a | ir | Improved | 0.85 | 0.875 | +0.025 | text 0.9 → 0.95 |", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void HtmlReportEscapesTextAndLinksTheRenders()
    {
        var baseline = Sheet(0.9, 0.8, 0.85);
        var results = Sheet(0.8, 0.8, 0.8);
        var report = RegressionGate.Evaluate(baseline, results);
        GateViolation[] audit = [new("audit", "letter/a", "ir", "text", "<script>alert(1)</script>")];
        var renders = new[]
        {
            new RenderSet("letter/a", "ir", "Regressed", [new RenderPage(1, [new RenderPanel("Source", "renders/letter/a/p1-source.png")])], "First 5 of 9 pages."),
        };

        var html = HtmlReportWriter.Write(report, baseline, results, audit, new HtmlReportOptions("corpus-private", true, renders, null));

        Assert.StartsWith("<!DOCTYPE html>", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<script>", html, StringComparison.Ordinal);
        Assert.Contains("&lt;script&gt;", html, StringComparison.Ordinal);
        Assert.Contains("src=\"renders/letter/a/p1-source.png\"", html, StringComparison.Ordinal);
        Assert.Contains($"href=\"#{HtmlReportWriter.Anchor("letter/a", "ir")}\"", html, StringComparison.Ordinal);
        Assert.Contains($"id=\"{HtmlReportWriter.Anchor("letter/a", "ir")}\"", html, StringComparison.Ordinal);
        Assert.Contains("Private corpus", html, StringComparison.Ordinal);
        Assert.Contains("First 5 of 9 pages.", html, StringComparison.Ordinal);
        Assert.DoesNotContain("http", html, StringComparison.Ordinal); // no external resources
    }

    /// <summary>End to end with the real engine: a run saves its candidates and the renderer draws every panel.</summary>
    [Fact]
    public void RendersEveryPanelOfARealRun()
    {
        if (!MuPdfEngine.IsAvailable)
        {
            const string reason = "Native salpdf_mupdf library not found (build it with native/build-mupdf.*).";
            Assert.False(Environment.GetEnvironmentVariable("SALPDF_REQUIRE_MUPDF") == "1", reason);
            Assert.Skip(reason);
        }
        using var engine = new MuPdfEngine();
        var documents = new CorpusGenerator((text, _, size) => text.Length * size * 0.5).Generate(Path.Combine(_dir, "corpus"), 1);
        var weights = new MetricWeights(new() { ["ir"] = new() { ["text"] = 0.5, ["layout"] = 0.3, ["font"] = 0.2 } });
        var outRoot = Path.Combine(_dir, "out");
        new BenchmarkRunner([new ExtractionConverter(engine)], weights)
            .Run(documents, outRoot, new Dictionary<string, string>(), TextWriter.Null, TestContext.Current.CancellationToken);
        var outputs = Path.Combine(outRoot, "outputs");
        var document = documents.First(d => d.Id == "letter/letter-01");
        Assert.True(File.Exists(Path.Combine(BenchmarkRunner.OutputFolder(outputs, document.Id, "ir"), BenchmarkRunner.CandidateFolder, "layout.json")));

        var reportDir = Path.Combine(_dir, "report");
        var sets = new ReportRenderer(engine, reportDir).Render(
            [new RenderSubject(document.Id, "ir", "Improved"), new RenderSubject("letter/gone", "ir", "Regressed")],
            documents, outputs, baseOutputsRoot: outputs, TestContext.Current.CancellationToken);

        Assert.Equal(["letter/gone", "letter/letter-01"], sets.Select(s => s.DocumentId));
        Assert.Empty(sets[0].Pages);
        var page = sets[1].Pages[0];
        Assert.Equal(["Source", "Golden", "Baseline", "Now", "Diff baseline → now"], page.Panels.Select(p => p.Caption));
        foreach (var panel in page.Panels)
        {
            var bytes = File.ReadAllBytes(Path.Combine(reportDir, panel.Path));
            Assert.Equal(0x89, bytes[0]);
            Assert.True(BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(16)) > 500, panel.Path); // A4/Letter width at 72 dpi
        }
    }

    private static ScoreSheet Sheet(double text, double font, double composite, double? legacy = null)
    {
        var sheet = new ScoreSheet { Toolchain = new(StringComparer.Ordinal) { ["engine"] = "mupdf 1.28.7" } };
        var scores = new Dictionary<string, double> { [Metrics.Text] = text, [Metrics.Font] = font, [Metrics.Composite] = composite };
        if (legacy is { } l) scores[Metrics.Legacy] = l;
        sheet.SetScores("letter/a", "ir", scores);
        sheet.RecomputeCategories();
        return sheet;
    }
}
