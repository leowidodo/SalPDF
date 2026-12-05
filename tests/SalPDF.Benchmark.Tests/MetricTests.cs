// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using SalPDF.Benchmark.Scoring;
using Xunit;

namespace SalPDF.Benchmark.Tests;

public sealed class TextMetricTests
{
    [Fact]
    public void IdenticalTextScoresOne() =>
        Assert.Equal(1, TextMetric.Score(["Alpha beta.", "Gamma."], ["Alpha beta.", "Gamma."]));

    [Fact]
    public void WhitespaceAndUnicodeFormAreNormalised() =>
        Assert.Equal(1, TextMetric.Score(["Café  au\tlait"], ["Café au lait "]));

    [Fact]
    public void ErrorRateIsLevenshteinOverGoldenLength()
    {
        Assert.Equal(3, TextMetric.Levenshtein("kitten", "sitting"));
        Assert.Equal(3.0 / 6, TextMetric.ErrorRate("kitten", "sitting"), 9);
        Assert.Equal(1, TextMetric.ErrorRate("abc", "a much longer candidate text"));
        Assert.Equal(0, TextMetric.ErrorRate("", ""));
    }

    [Fact]
    public void SwappedParagraphsLoseReadingOrderOnly()
    {
        string[] golden = ["The first paragraph of the page.", "The second paragraph, set below it."];
        Assert.Equal(0.5, TextMetric.ReadingOrder(golden, [golden[1], golden[0]]));
        var score = TextMetric.Score(golden, [golden[1], golden[0]]);
        Assert.InRange(score, 0.2, 0.95);
    }

    [Fact]
    public void RepeatedParagraphsEachCountOnce()
    {
        string[] golden = ["Qty", "2", "2", "Total"];
        Assert.Equal(1, TextMetric.ReadingOrder(golden, golden));
        Assert.Equal(0.75, TextMetric.ReadingOrder(golden, ["Qty", "2", "Total"]));
    }

    [Fact]
    public void MissingParagraphLowersTheScore()
    {
        string[] golden = ["One paragraph here.", "Another paragraph there."];
        Assert.True(TextMetric.Score(golden, [golden[0]]) < TextMetric.Score(golden, golden));
        Assert.Equal(0.5, TextMetric.ReadingOrder(golden, [golden[0]]));
    }
}

public sealed class LayoutMetricTests
{
    private static LayoutPage Page(params LayoutBlock[] blocks) => new(100, 100, blocks);

    [Fact]
    public void IdenticalLayoutScoresOne()
    {
        var page = Page(new(BlockType.Paragraph, 10, 10, 50, 20), new(BlockType.Image, 10, 50, 30, 30));
        Assert.Equal(1, LayoutMetric.Score([page], [page]));
    }

    [Fact]
    public void HalfShiftedBlockHasIouOneThird()
    {
        var a = new LayoutBlock(BlockType.Paragraph, 0, 0, 10, 10);
        Assert.Equal(1.0 / 3, LayoutMetric.IntersectionOverUnion(a, a with { X = 5 }), 9);
        Assert.Equal(0, LayoutMetric.IntersectionOverUnion(a, a with { X = 10 }));
    }

    [Fact]
    public void BlocksOfAnotherTypeNeverPair()
    {
        var g = Page(new LayoutBlock(BlockType.Table, 10, 10, 50, 20));
        Assert.Equal(0, LayoutMetric.Score([g], [Page(new LayoutBlock(BlockType.Paragraph, 10, 10, 50, 20))]));
    }

    [Fact]
    public void ExtraAndMissingBlocksCountAgainst()
    {
        var block = new LayoutBlock(BlockType.Paragraph, 10, 10, 50, 20);
        Assert.Equal(0.5, LayoutMetric.Score([Page(block)], [Page(block, block with { Y = 60 })]));
        Assert.Equal(0.5, LayoutMetric.Score([Page(block, block with { Y = 60 })], [Page(block)]));
    }

    [Fact]
    public void CoordinatesAreComparedRelativeToThePage()
    {
        var golden = new LayoutPage(100, 200, [new(BlockType.Paragraph, 10, 20, 30, 40)]);
        var candidate = new LayoutPage(1000, 2000, [new(BlockType.Paragraph, 100, 200, 300, 400)]);
        Assert.Equal(1, LayoutMetric.Score([golden], [candidate]));
    }

    [Fact]
    public void HungarianFindsTheOptimumNotTheGreedyPairing()
    {
        // Greedy (take 0.9 first) gives 0.9 + 0.1 = 1.0; the optimum is 0.8 + 0.8 = 1.6.
        var gain = new double[,] { { 0.9, 0.8 }, { 0.8, 0.1 } };
        var assignment = Hungarian.MaximiseAssignment(gain);
        Assert.Equal([1, 0], assignment);
    }

    [Fact]
    public void HungarianSolvesAThreeByThree()
    {
        var gain = new double[,] { { 1, 2, 3 }, { 2, 4, 6 }, { 3, 6, 9 } };
        var assignment = Hungarian.MaximiseAssignment(gain);
        var total = Enumerable.Range(0, 3).Sum(i => gain[i, assignment[i]]);
        Assert.Equal(14, total); // gain = (i+1)(j+1): the identity, 1 + 4 + 9, is optimal (rearrangement inequality)
        var best = Permutations([0, 1, 2]).Max(p => Enumerable.Range(0, 3).Sum(i => gain[i, p[i]]));
        Assert.Equal(best, total);
    }

    private static IEnumerable<int[]> Permutations(int[] items) =>
        items.Length <= 1 ? [items] : items.SelectMany(x => Permutations([.. items.Where(y => y != x)]).Select(rest => (int[])[x, .. rest]));
}

public sealed class TableMetricTests
{
    private static BenchTable Table(params string[][] rows) => new(0, [.. rows.Select(r => (IReadOnlyList<BenchCell>)[.. r.Select(c => new BenchCell(c))])]);

    [Fact]
    public void IdenticalTablesScoreOne()
    {
        var t = Table(["a", "b"], ["c", "d"]);
        Assert.Equal(1, TableMetric.Teds(t, t));
        Assert.Equal(1, TableMetric.Score([t], [t]));
    }

    [Fact]
    public void ChangedCellTextCostsPartOfOneNode()
    {
        var golden = Table(["alpha", "beta"], ["gamma", "delta"]);
        var teds = TableMetric.Teds(golden, Table(["alpha", "beta"], ["gamma", "delts"]));
        // 7 nodes (table, 2 rows, 4 cells); renaming "delta" → "delts" costs 1 − 4/5 = 0.2.
        Assert.Equal(1 - 0.2 / 7, teds, 6);
    }

    [Fact]
    public void MissingRowAndSpanDifferencesLowerTheScore()
    {
        var golden = Table(["a", "b"], ["c", "d"], ["e", "f"]);
        Assert.True(TableMetric.Teds(golden, Table(["a", "b"], ["c", "d"])) < 1);
        var merged = new BenchTable(0, [[new BenchCell("a b", 1, 2)], [new BenchCell("c"), new BenchCell("d")]]);
        Assert.True(TableMetric.Teds(Table(["a b", ""], ["c", "d"]), merged) < 1);
    }

    [Fact]
    public void MissingTableScoresZero() =>
        Assert.Equal(0, TableMetric.Score([Table(["a"])], []));
}

public sealed class FontMetricTests
{
    private static TextSpan Span(string text, string family = "Helvetica", double size = 10, bool bold = false, bool italic = false, string color = "#000000") =>
        new(text, family, size, bold, italic, color);

    [Fact]
    public void IdenticalSpansScoreOne() =>
        Assert.Equal(1, FontMetric.Score([Span("Hello world")], [Span("Hello world")]));

    [Theory]
    [InlineData("ABCDEF+Arial-BoldMT", "helvetica")]
    [InlineData("Helvetica-Oblique", "helvetica")]
    [InlineData("NimbusSans-Regular", "helvetica")]
    [InlineData("Times New Roman,Bold", "timesnewroman")]
    [InlineData("NimbusMonoPS-Regular", "couriernew")]
    [InlineData("Calibri", "calibri")]
    public void FamiliesAreNormalised(string name, string expected) => Assert.Equal(expected, FontMetric.NormalizeFamily(name));

    [Fact]
    public void SpanBoundariesAndSpacesDoNotMatter() =>
        Assert.Equal(1, FontMetric.Score([Span("Hello world")], [Span("Hel"), Span("lo"), Span(" world ")]));

    [Fact]
    public void SizeWithinHalfAPointMatches() =>
        Assert.Equal(1, FontMetric.Score([Span("abc", size: 10)], [Span("abc", "ArialMT", size: 10.4)]));

    [Fact]
    public void WrongStyleLowersTheScore()
    {
        var score = FontMetric.Score([Span("abcd")], [Span("ab"), Span("cd", bold: true)]);
        Assert.InRange(score, 0.5, 0.99);
    }

    [Fact]
    public void MissingCharactersCountAgainst() =>
        Assert.True(FontMetric.Score([Span("abcdef")], [Span("abc")]) <= 0.5);
}

public sealed class ScorerTests
{
    private static readonly Dictionary<string, double> Weights = new() { ["text"] = 0.5, ["layout"] = 0.3, ["font"] = 0.2 };

    [Fact]
    public void CompositeIsTheWeightedMeanOfScoredMetrics()
    {
        var golden = new BenchDocument
        {
            Paragraphs = ["Hello"],
            Layout = [new LayoutPage(100, 100, [new(BlockType.Paragraph, 0, 0, 10, 10)])],
            Spans = [new TextSpan("Hello", "Helvetica", 10, false, false, "#000000")],
        };
        var candidate = golden with { Layout = [new LayoutPage(100, 100, [])] };
        var scores = Scorer.Score(golden, candidate, Weights);
        Assert.Equal(1, scores[Metrics.Text]);
        Assert.Equal(0, scores[Metrics.Layout]);
        Assert.Equal(1, scores[Metrics.Font]);
        Assert.Equal(0.7, scores[Metrics.Composite], 9);
        Assert.False(scores.ContainsKey(Metrics.Table));
    }

    [Fact]
    public void PartsTheGoldenLacksAreNotScored()
    {
        var scores = Scorer.Score(new BenchDocument { Paragraphs = ["x"] }, new BenchDocument { Paragraphs = ["x"] }, Weights);
        Assert.Equal([Metrics.Composite, Metrics.Text], scores.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(1, scores[Metrics.Composite]);
    }

    [Fact]
    public void Objects_ArePictureBlocksOnly_AndStayOutOfTheComposite()
    {
        var picture = new LayoutBlock(BlockType.Image, 10, 10, 30, 30);
        var text = new LayoutBlock(BlockType.Paragraph, 10, 50, 80, 10);
        var golden = new BenchDocument { Paragraphs = ["x"], Layout = [new LayoutPage(100, 100, [picture, text])] };
        var inBackground = Scorer.Score(golden, golden with { Layout = [new LayoutPage(100, 100, [text])] }, Weights);
        var separate = Scorer.Score(golden, golden, Weights);
        Assert.Equal(0, inBackground[Metrics.Objects]);
        Assert.Equal(1, separate[Metrics.Objects]);
        Assert.Equal(1, separate[Metrics.Composite]);
        Assert.False(Scorer.Score(golden with { Layout = [new LayoutPage(100, 100, [text])] }, golden, Weights).ContainsKey(Metrics.Objects));
    }

    [Fact]
    public void RuleLines_AreLongThinRunsOnly()
    {
        const int width = 200, height = 100;
        var ink = new bool[width * height];
        void Box(int x, int y, int w, int h)
        {
            for (var j = y; j < y + h; j++)
                for (var i = x; i < x + w; i++) ink[j * width + i] = true;
        }
        Box(10, 10, 150, 2);   // table border: 100 pt long, 1.3 pt thick
        Box(10, 30, 150, 20);  // filled panel
        Box(10, 70, 20, 2);    // short dash (13 pt)
        Box(180, 20, 2, 60);   // vertical border (40 pt)
        var lines = RuleMetric.Lines(ink, width, height);
        Assert.True(lines[11 * width + 80]);
        Assert.False(lines[40 * width + 80]);
        Assert.False(lines[70 * width + 15]);
        Assert.True(lines[50 * width + 180]);
    }

    [Theory]
    [InlineData("/media/image.png", "media/image.png")]
    [InlineData("media/image1.png", "word/media/image1.png")]
    [InlineData("../media/a.png", "media/a.png")]
    public void DocxPictures_ResolveRelationshipTargets(string target, string entry) =>
        Assert.Equal(entry, SalPDF.Benchmark.Readers.DocxComposite.PartName(target));

    [Fact]
    public void FontMetric_ScoresLongDocumentsInBlocks()
    {
        var words = Enumerable.Range(0, 3000).Select(i => $"w{i % 97}").ToArray();
        var golden = words.Select((w, i) => new TextSpan(w + " ", "Helvetica", 10, i % 5 == 0, false, "#000000")).ToList();
        Assert.True(golden.Sum(s => s.Text.Length) > 2 * FontMetric.MaxAlignedLength);
        Assert.Equal(1, FontMetric.Score(golden, golden));
        var wrongSize = golden.Select((s, i) => i % 2 == 0 ? s with { Size = 12 } : s).ToList();
        Assert.InRange(FontMetric.Score(golden, wrongSize), 0.85, 0.95);
    }

    [Fact]
    public void Png_DecodesEveryRowFilter()
    {
        // 2 × 2 RGB: rows with filter 1 (sub) and 2 (up).
        byte[] raw = [1, 10, 20, 30, 5, 5, 5, 2, 1, 1, 1, 0, 0, 0];
        using var compressed = new MemoryStream();
        using (var z = new System.IO.Compression.ZLibStream(compressed, System.IO.Compression.CompressionLevel.Optimal, true)) z.Write(raw);
        using var png = new MemoryStream();
        png.Write([137, 80, 78, 71, 13, 10, 26, 10]);
        void Chunk(string type, byte[] data)
        {
            png.Write(System.Buffers.Binary.BinaryPrimitives.ReverseEndianness(data.Length) is var n ? BitConverter.GetBytes(n) : []);
            png.Write(System.Text.Encoding.ASCII.GetBytes(type));
            png.Write(data);
            png.Write(new byte[4]); // CRC is not checked
        }
        Chunk("IHDR", [0, 0, 0, 2, 0, 0, 0, 2, 8, 2, 0, 0, 0]);
        Chunk("IDAT", compressed.ToArray());
        Chunk("IEND", []);
        var image = SalPDF.Benchmark.Readers.Png.Decode(png.ToArray());
        Assert.Equal([10, 20, 30, 255, 15, 25, 35, 255, 11, 21, 31, 255, 15, 25, 35, 255], image.Rgba);
    }

    [Fact]
    public void WeightsRejectUnknownMetrics() =>
        Assert.Throws<FormatException>(() => new MetricWeights(new() { ["ir"] = new() { ["colour"] = 1 } }));
}
