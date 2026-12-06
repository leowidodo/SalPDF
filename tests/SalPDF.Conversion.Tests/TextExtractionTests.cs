// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Text;
using System.Text.Json;
using SalPDF.Conversion.Text;
using SalPDF.Core;
using SalPDF.Core.Editing;
using SalPDF.Engine;
using SalPDF.Engine.MuPdf;
using Xunit;

namespace SalPDF.Conversion.Tests;

/// <summary>
/// "Extract text" for AI and automation: values read exactly as printed and normalised (numbers, dates), labels and
/// values found, tables as cells, and the JSON / Markdown / text files (public corpus invoice, real engine).
/// </summary>
public sealed class TextExtractionTests : IDisposable
{
    private readonly string _temp = Directory.CreateTempSubdirectory("salpdf-text-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_temp, recursive: true); }
        catch (IOException) { }
    }

    [Theory]
    [InlineData("Rp 1.250.000", "1250000", "IDR")]
    [InlineData("Rp 50.000,-", "50000", "IDR")]
    [InlineData("1.234.567,50", "1234567.50", null)]
    [InlineData("1,234,567.50", "1234567.50", null)]
    [InlineData("USD 1,250.75", "1250.75", "USD")]
    [InlineData("(250.000)", "-250000", null)]
    [InlineData("-12,5", "-12.5", null)]
    [InlineData("12.500", "12500", null)] // Indonesian thousands
    [InlineData("11%", null, null)]
    [InlineData("INV-2026001-797", null, null)]
    [InlineData("000123", null, null)] // an identifier keeps its zeros
    [InlineData("0812345678901234567", null, null)]
    [InlineData("1.23.4", null, null)]
    public void Numbers_AreReadAsPrinted(string printed, string? expected, string? currency)
    {
        var ok = ValueNormalizer.TryNumber(printed, out var number, out var foundCurrency);
        Assert.Equal(expected is not null, ok);
        if (expected is null) return;
        Assert.Equal(decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), number);
        Assert.Equal(currency, foundCurrency);
    }

    [Theory]
    [InlineData("6 Oktober 2026", "2026-10-06")]
    [InlineData("15 Maret 2026", "2026-03-15")]
    [InlineData("March 15, 2026", "2026-03-15")]
    [InlineData("15/03/2026", "2026-03-15")]
    [InlineData("03/15/2026", "2026-03-15")] // only month first is possible
    [InlineData("05-04-2026", "2026-04-05")] // day first (Indonesian)
    [InlineData("2026-03-15", "2026-03-15")]
    [InlineData("31/02/2026", null)]
    [InlineData("Q1 2026", null)]
    public void Dates_BecomeIso(string printed, string? expected)
    {
        var ok = ValueNormalizer.TryDate(printed, out var date);
        Assert.Equal(expected is not null, ok);
        if (expected is not null) Assert.Equal(expected, date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public void CleanText_SplitsLigaturesAndDropsInvisibleCharacters() =>
        Assert.Equal("office total 1 000", ValueNormalizer.CleanText("oﬃce to­tal​ 1 000"));

    [Fact]
    public void KeyValues_FromColons_WideGaps_AndTwoCellRows()
    {
        var page = new StructuredTextPage(new PdfSize(600, 800),
        [
            Block(Line(50, 100, "Nomor: INV-2026001-797")),
            Block(Line(50, 120, "Tanggal: 6 Oktober 2026"), Line(350, 120, "Jatuh tempo: 20/10/2026")),
            Block(Line(50, 140, "Total"), Line(400, 140, "Rp 16.749.900")),
            Block(Line(50, 160, "Jam 10:30 WIB")),
            Block(Line(50, 180, "https://contoh.example/faktur")),
        ]);
        var result = PageTextAnalyzer.Analyze(1, page, TextSource.Text, [], []);
        var pairs = result.KeyValues.ToDictionary(p => p.Key);
        Assert.Equal("INV-2026001-797", pairs["Nomor"].Value);
        Assert.Equal(ValueKind.Text, pairs["Nomor"].Kind);
        Assert.Equal("2026-10-06", pairs["Tanggal"].Normalized);
        Assert.Equal("2026-10-20", pairs["Jatuh tempo"].Normalized);
        Assert.Equal(("16749900", "IDR"), (pairs["Total"].Normalized, pairs["Total"].Currency));
        Assert.Equal(4, pairs.Count); // not the time, not the address
    }

    [Fact]
    public void WordsInsideAGrid_BecomeCells_NotParagraphs()
    {
        var page = new StructuredTextPage(new PdfSize(600, 800),
        [
            Block(Line(50, 50, "Faktur")),
            Block(Line(105, 205, "Uraian"), Line(305, 205, "Jumlah")),
            Block(Line(105, 225, "Kertas"), Line(305, 225, "Rp 50.000")),
            Block(Line(50, 300, "Terima kasih")),
        ]);
        var grid = new TableGrid([100, 300, 500], [200, 220, 240]);
        var result = PageTextAnalyzer.Analyze(1, page, TextSource.Text, [grid], []);
        Assert.Collection(result.Blocks,
            b => Assert.Equal("Faktur", Assert.IsType<ParagraphBlock>(b).Paragraph.Text),
            b => Assert.Equal([["Uraian", "Jumlah"], ["Kertas", "Rp 50.000"]], Assert.IsType<TableBlock>(b).Table.Grid()),
            b => Assert.Equal("Terima kasih", Assert.IsType<ParagraphBlock>(b).Paragraph.Text));
        Assert.Equal("Rp 50.000", Assert.Single(result.KeyValues).Value); // a two-cell row is a label and its value
        Assert.Equal("Faktur\n\nUraian\tJumlah\nKertas\tRp 50.000\n\nTerima kasih", result.Text);
    }

    [Fact]
    public void Writers_JsonMarkdownAndText()
    {
        var page = PageTextAnalyzer.Analyze(1, new StructuredTextPage(new PdfSize(600, 800),
        [
            Block(Line(50, 50, "# Not a heading")),
            Block(Line(105, 205, "A|B"), Line(305, 205, "Rp 1.000")),
            Block(Line(105, 225, "x"), Line(305, 225, "y")),
        ]), TextSource.Ocr, [new TableGrid([100, 300, 500], [200, 220, 240])], []);
        var second = page with { Number = 2 };

        var json = JsonDocument.Parse(Write(TextExtractFormat.Json, page, second)).RootElement;
        Assert.Equal(TextExtractWriter.JsonSchemaId, json.GetProperty("schema").GetString());
        Assert.Equal("faktur.pdf", json.GetProperty("source").GetProperty("fileName").GetString());
        var first = json.GetProperty("pages")[0];
        Assert.Equal("ocr", first.GetProperty("source").GetString());
        Assert.Equal("paragraph", first.GetProperty("blocks")[0].GetProperty("type").GetString());
        Assert.Equal(4, first.GetProperty("blocks")[0].GetProperty("box").GetArrayLength());
        Assert.Equal("table", first.GetProperty("blocks")[1].GetProperty("type").GetString());
        Assert.Equal(2, json.GetProperty("keyValues").GetArrayLength()); // one per page
        Assert.Equal("1000", json.GetProperty("keyValues")[0].GetProperty("normalized").GetString());

        var markdown = Write(TextExtractFormat.Markdown, page, second);
        Assert.Contains("<!-- page 1 -->\n\n\\# Not a heading\n\n| A\\|B | Rp 1.000 |\n| --- | --- |\n", markdown, StringComparison.Ordinal);
        Assert.Contains("<!-- page 2 -->", markdown, StringComparison.Ordinal);

        var text = Write(TextExtractFormat.PlainText, page, second);
        Assert.Equal("# Not a heading\n\nA|B\tRp 1.000\nx\ty\n\f# Not a heading\n\nA|B\tRp 1.000\nx\ty\n", text);
    }

    [Fact]
    public async Task Invoice_AllFormats_WithTheRealEngine()
    {
        using var engine = Engine();
        var ct = TestContext.Current.CancellationToken;
        var source = Corpus("invoice/invoice-01");
        var pages = await PdfComposer.ReadPagesAsync(engine, new PdfSource(source), ct);
        var info = new TextExtractSource("invoice-01.pdf", pages.Count, await PdfConverter.Sha256Async(source, ct));
        var json = Path.Combine(_temp, "out.json");
        var reports = new List<double>();
        var summary = await PdfConverter.ExtractTextAsync(engine, pages, json, TextExtractFormat.Json, new TextExtractOptions(), info,
            new Progress<double>(reports.Add), ct);

        Assert.Equal(pages.Count, summary.Pages);
        Assert.Equal(0, summary.OcrPages);
        using var document = JsonDocument.Parse(await File.ReadAllTextAsync(json, ct));
        var root = document.RootElement;
        Assert.Equal(64, root.GetProperty("source").GetProperty("sha256").GetString()!.Length);
        var pairs = root.GetProperty("keyValues").EnumerateArray().ToDictionary(p => p.GetProperty("key").GetString()!, p => p);
        Assert.Equal("INV-2026001-797", pairs["Nomor"].GetProperty("value").GetString());
        Assert.Equal("2026-10-06", pairs["Tanggal"].GetProperty("normalized").GetString());
        Assert.Equal("16749900", pairs["Total"].GetProperty("normalized").GetString());
        Assert.Equal("IDR", pairs["Total"].GetProperty("currency").GetString());
        var table = root.GetProperty("pages")[0].GetProperty("blocks").EnumerateArray().First(b => b.GetProperty("type").GetString() == "table");
        Assert.Equal(4, table.GetProperty("columns").GetInt32());
        Assert.Contains(table.GetProperty("cells").EnumerateArray(), c => c.GetProperty("text").GetString() == "Rp 6.570.000");
        Assert.Empty(Directory.EnumerateFiles(_temp, "*.tmp"));

        var markdown = Path.Combine(_temp, "out.md");
        await PdfConverter.ExtractTextAsync(engine, pages, markdown, TextExtractFormat.Markdown, new TextExtractOptions(), info, null, ct);
        var md = await File.ReadAllTextAsync(markdown, ct);
        Assert.Contains("| Uraian | Jml | Harga | Jumlah |", md, StringComparison.Ordinal);
        Assert.Contains("Nomor: INV-2026001-797", md, StringComparison.Ordinal);
        Assert.False(File.ReadAllBytes(markdown).AsSpan().StartsWith(Encoding.UTF8.Preamble), "no byte order mark");
    }

    [Fact]
    public void Command_WrongArguments_ExplainAndExitWith2()
    {
        var error = new StringWriter();
        Assert.Equal(2, ExtractTextCommand.Run([], new StringWriter(), error, Stream.Null, () => throw new InvalidOperationException(), () => null));
        Assert.Contains("No PDF file given", error.ToString(), StringComparison.Ordinal);
        Assert.Equal(2, ExtractTextCommand.Run(["a.pdf", "--format", "docx"], new StringWriter(), new StringWriter(), Stream.Null,
            () => throw new InvalidOperationException(), () => null));
        var help = new StringWriter();
        Assert.Equal(0, ExtractTextCommand.Run(["--help"], help, new StringWriter(), Stream.Null, () => throw new InvalidOperationException(), () => null));
        Assert.Contains("extract-text", help.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Command_WritesToStandardOutputOrAFile_WithTheRealEngine()
    {
        using var engine = Engine();
        var source = Corpus("invoice/invoice-01");
        using var stdout = new MemoryStream();
        var code = ExtractTextCommand.Run([source, "--format", "md", "--pages", "1"], new StringWriter(), new StringWriter(), stdout,
            () => new MuPdfEngine(), () => null);
        Assert.Equal(0, code);
        Assert.Contains("<!-- page 1 -->", Encoding.UTF8.GetString(stdout.ToArray()), StringComparison.Ordinal);

        var file = Path.Combine(_temp, "cli.json");
        var output = new StringWriter();
        Assert.Equal(0, ExtractTextCommand.Run([source, "-o", file], output, new StringWriter(), Stream.Null, () => new MuPdfEngine(), () => null));
        Assert.Contains("key-value pair(s)", output.ToString(), StringComparison.Ordinal);
        Assert.Equal("salpdf-text/1", JsonDocument.Parse(File.ReadAllText(file)).RootElement.GetProperty("schema").GetString());

        // A page outside the document is a wrong argument, explained.
        var outside = new StringWriter();
        Assert.Equal(2, ExtractTextCommand.Run([source, "--pages", "9"], new StringWriter(), outside, Stream.Null, () => new MuPdfEngine(), () => null));
        Assert.Contains("outside", outside.ToString(), StringComparison.Ordinal);
    }

    private static string Write(TextExtractFormat format, params ExtractedPage[] pages)
    {
        using var stream = new MemoryStream();
        using (var writer = TextExtractWriter.Create(format, stream, "SalPDF test"))
        {
            writer.Begin(new TextExtractSource("faktur.pdf", pages.Length));
            foreach (var page in pages) writer.WritePage(page);
            writer.End();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static TextBlock Block(params TextLine[] lines) =>
        new(new PdfRect(lines.Min(l => l.Bounds.X), lines.Min(l => l.Bounds.Y), 400, 14), lines);

    /// <summary>A line of 6-point-wide characters starting at (x, y), 10 points high.</summary>
    private static TextLine Line(double x, double y, string text)
    {
        var chars = text.Select((c, i) => new TextChar(c.ToString(), new PdfRect(x + i * 6, y, 6, 10), "Helvetica", 10, TextStyle.None, new PdfColor(0, 0, 0))).ToList();
        return new TextLine(new PdfRect(x, y, text.Length * 6, 10), chars);
    }

    private static MuPdfEngine Engine()
    {
        if (!MuPdfEngine.IsAvailable)
        {
            Assert.False(Environment.GetEnvironmentVariable("SALPDF_REQUIRE_MUPDF") == "1", "salpdf_mupdf missing");
            Assert.Skip("Native salpdf_mupdf library not found.");
        }
        return new MuPdfEngine();
    }

    private static string Corpus(string id)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var path = Path.Combine(dir.FullName, "tests", "corpus", id, "source.pdf");
            if (File.Exists(path)) return path;
        }
        throw new FileNotFoundException($"Corpus document {id} not found.");
    }
}
