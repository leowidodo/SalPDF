// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using SalPDF.Benchmark.Converters;
using SalPDF.Benchmark.Corpus;
using SalPDF.Benchmark.Readers;
using SalPDF.Conversion.Epub;
using SalPDF.Core.Editing;
using SalPDF.Engine;
using SalPDF.Engine.MuPdf;
using Xunit;

namespace SalPDF.Conversion.Tests;

/// <summary>PDF → EPUB on books set for the test, whose text, chapters, links and notes are known. Opening the result
/// with <see cref="EpubReader"/> also checks that the file is a proper EPUB.</summary>
public sealed class EpubConversionTests : IDisposable
{
    private const string Long = "The travelling library keeps several thousand volumes in wooden cabinets, and every cabinet carries a painted number " +
        "that matches the catalogue. Visitors borrow books for a fortnight; afterwards the librarian repairs whatever was damaged " +
        "and returns everything to its proper shelf. Nobody remembers who painted those numbers, although the colours are still bright.";

    private static readonly string[] Rooms = ["The first room", "The second room", "The last room"];
    private static readonly string[] NumberedRooms = ["Room one", "Room two", "Room three"];

    private readonly string _temp = Directory.CreateTempSubdirectory("salpdf-epub-test-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_temp, recursive: true); }
        catch (IOException) { }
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

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private sealed record Made(EpubReader Book, EpubSummary Summary, BookGolden Golden, IReadOnlyList<string> Text, string Path);

    /// <summary>Sets a book, converts it and reads the EPUB back.</summary>
    private async Task<Made> MakeAsync(MuPdfEngine engine, BookStyle style, Action<BookTypesetter> set, EpubOptions? options = null,
        Func<IReadOnlyList<PageReference>, IReadOnlyList<PageReference>>? arrange = null)
    {
        using var measurer = engine.CreateEmpty();
        var setter = new BookTypesetter(ScanGenerator.Measure(measurer), style);
        set(setter);
        var (pdf, document, golden) = setter.Build();
        var source = Path.Combine(_temp, "book.pdf");
        await File.WriteAllBytesAsync(source, pdf, Token);
        var pages = await PdfComposer.ReadPagesAsync(engine, new PdfSource(source), Token);
        var output = Path.Combine(_temp, "book.epub");
        var summary = await PdfConverter.ConvertToEpubAsync(engine, arrange?.Invoke(pages) ?? pages, output,
            options ?? new EpubOptions { Title = "Test book", Author = "A. Writer" }, cancellationToken: Token);
        if (Environment.GetEnvironmentVariable("SALPDF_TEST_EPUB") is { Length: > 0 } keep)
        {
            var name = TestContext.Current.TestMethod!.MethodName;
            File.Copy(source, Path.Combine(keep, name + ".pdf"), true);
            File.Copy(output, Path.Combine(keep, name + ".epub"), true);
        }
        return new Made(EpubReader.Open(output), summary, golden, document.Paragraphs, output);
    }

    [Fact]
    public async Task Book_IsOneRunningText_WithoutHeadersPageNumbersAndCutWords()
    {
        using var engine = Engine();
        var made = await MakeAsync(engine, new BookStyle { Header = "The Painted Numbers", ChapterInHeader = true }, t =>
        {
            for (var c = 1; c <= 3; c++)
            {
                t.Heading($"Cabinet {(char)('A' + c - 1)} opens");
                for (var p = 0; p < 8; p++) t.Paragraph(Long);
            }
        });
        Assert.Equal(made.Text, made.Book.Paragraphs);
        Assert.Equal(made.Golden.Contents, made.Book.Contents);
        Assert.Equal(made.Book.Contents.Select(entry => entry.Title), made.Book.ContentsTargets);
        Assert.Equal(3, made.Book.Spine.Count);
        Assert.Equal(("Test book", "A. Writer", "en"), (made.Book.Title, made.Book.Author, made.Book.Language));
        Assert.NotNull(made.Book.CoverFile);
        Assert.Equal((3, 0, 0), (made.Summary.Chapters, made.Summary.OcrPages, made.Summary.Notes));
        Assert.Empty(Directory.EnumerateFiles(_temp, "*.tmp"));
    }

    [Fact]
    public async Task Book_OpensInTheReader_WithItsContents()
    {
        using var engine = Engine();
        var made = await MakeAsync(engine, new BookStyle(), t =>
        {
            t.Heading("First cabinet");
            t.Paragraph(Long);
            t.Picture(120, 80, 3, "Figure 1. A cabinet");
            t.Heading("Second cabinet");
            t.Paragraph(Long);
        });
        using var book = engine.Open(made.Path, null, new ReflowLayout(400, 600, 11));
        Assert.Equal(["First cabinet", "Second cabinet"], book.GetOutline().Select(item => item.Title));
        var text = string.Join('\n', Enumerable.Range(0, book.PageCount).Select(page => book.ExtractText(page).GetText()));
        Assert.Contains("Figure 1. A cabinet", text, StringComparison.Ordinal);
        Assert.Contains("painted number", text.ReplaceLineEndings(" "), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Headings_AreFoundWithoutBookmarks_AndLabelAndTitleAreOne()
    {
        using var engine = Engine();
        var made = await MakeAsync(engine, new BookStyle { Bookmarks = false, ChapterOnNewPage = false, Indent = false }, t =>
        {
            for (var c = 1; c <= 3; c++)
            {
                t.Heading($"About cabinet {c}", 0, $"Chapter {c}");
                t.Paragraph(Long);
                t.Heading($"Where part {c} begins", 1);
                t.Paragraph(Long);
            }
        });
        Assert.Equal(made.Golden.Contents, made.Book.Contents);
        Assert.Equal(made.Text, made.Book.Paragraphs);
        Assert.Equal(3, made.Book.Spine.Count);
    }

    [Fact]
    public async Task Notes_AndLinks_LeadWhereTheyShould()
    {
        using var engine = Engine();
        var made = await MakeAsync(engine, new BookStyle(), t =>
        {
            t.Heading("The catalogue");
            t.Paragraph([new("The catalogue was", Note: "It is kept in the second cabinet, behind the door."), new("printed long ago. See"),
                new("the painted shelves", Target: "The shelves"), new("or visit"), new("the library online", Uri: "https://example.org/library?a=1&b=2"), new("for more.")]);
            t.Paragraph([new(Long, Note: "Another remark about the colours.")]);
            for (var p = 0; p < 5; p++) t.Paragraph(Long);
            t.Heading("The shelves");
            t.Paragraph([new("Shelves are oak.", Note: "Some are pine."), new("They are old.")]);
        });
        Assert.Equal(made.Golden.Links, made.Book.Links);
        Assert.Equal(3, made.Book.Notes);
        Assert.Equal(3, made.Summary.Notes);
        Assert.Equal(made.Text, made.Book.Paragraphs);
    }

    [Fact]
    public async Task Lists_Tables_AndPictures_StayWhatTheyAre()
    {
        using var engine = Engine();
        string[] items = ["A lamp with a green shade", "Two brass keys, one of which opens nothing at all and is kept only because it has always been there", "Paper"];
        var made = await MakeAsync(engine, new BookStyle { Indent = false }, t =>
        {
            t.Heading("Things in the room");
            t.Paragraph(Long);
            t.List(items);
            t.Paragraph("They are counted in this order every year:");
            t.List(items, 1);
            t.Picture(180, 120, 5, "Figure 1. The room from the door");
            t.Table([["Thing", "Number", "Year"], ["Lamp", "12", "1901"], ["Key", "2", "1899"]]);
            t.Paragraph("The same numbers without lines:");
            t.Table([["Thing", "Number", "Year"], ["Paper", "900", "1911"], ["Chair", "4", "1920"], ["Table", "1", "1920"]], ruled: false);
            t.Paragraph(Long);
        });
        var source = made.Book.Source(made.Book.Spine[0]);
        Assert.Contains("<ul>", source, StringComparison.Ordinal);
        Assert.Contains("<ol>", source, StringComparison.Ordinal);
        Assert.Contains("<figcaption>", source, StringComparison.Ordinal);
        Assert.Equal(made.Text, made.Book.Paragraphs);
        Assert.Equal((1, 2), (made.Book.Pictures, made.Book.Tables.Count));
        Assert.Equal([3, 4], made.Book.Tables.Select(table => table.Rows.Count));
    }

    [Fact]
    public async Task TwoColumns_AreReadDownTheFirstAndThenTheSecond()
    {
        using var engine = Engine();
        var made = await MakeAsync(engine, new BookStyle { Columns = 2, Width = 595, Height = 842, Header = "Journal of Shelves", Size = 9.5 }, t =>
        {
            t.Heading("On the order of cabinets");
            for (var p = 1; p <= 14; p++) t.Paragraph($"Remark {p}. {Long}");
            t.Heading("Conclusion", 1);
            t.Paragraph(Long);
        });
        Assert.Equal(made.Text, made.Book.Paragraphs);
    }

    /// <summary>The last page of a paper: the second column ends early, and a heading stands low in the first.</summary>
    [Fact]
    public async Task LongerFirstColumn_IsReadToItsEnd_BeforeTheSecond()
    {
        using var engine = Engine();
        var pdf = new CorpusPdfWriter();
        var page = pdf.AddPage(595, 842);
        Column("the first column tells of oak cabinets and numbers", 54, 90, 30);
        page.Text("What the colours mean", 54, 520, CorpusFont.TimesBold, 15, Black);
        Column("every colour means one shelf in every old cabinet", 54, 550, 8);
        Column("beside it the second column tells of paint and dust", 306, 90, 20);
        var book = await ConvertAsync(engine, pdf);
        Assert.Equal(["the first column", "What the colours", "every colour mea", "beside it the se"], book.Paragraphs.Select(text => text[..16]));

        void Column(string text, double x, double y, int lines)
        {
            for (var line = 0; line < lines; line++) page.Text(line == lines - 1 ? "and that is all." : text, x, y + line * 13, CorpusFont.TimesRoman, 10.5, Black);
        }
    }

    [Fact]
    public async Task PrintedContents_LoseTheirDots_AndLeadToTheChapters()
    {
        using var engine = Engine();
        var made = await MakeAsync(engine, new BookStyle { Bookmarks = false }, t =>
        {
            t.Heading("Contents");
            t.PrintedContents([("The first room", 2), ("The second room", 4), ("The last room", 6)], linked: false);
            foreach (var room in Rooms)
            {
                t.Heading(room);
                for (var p = 0; p < 6; p++) t.Paragraph(Long);
            }
        });
        Assert.Equal(made.Golden.Links, made.Book.Links);
        Assert.Equal(made.Text, made.Book.Paragraphs);
    }

    [Fact]
    public async Task Options_AndChosenPages_AreFollowed()
    {
        using var engine = Engine();
        var made = await MakeAsync(engine, new BookStyle(), t =>
        {
            foreach (var room in NumberedRooms)
            {
                t.Heading(room);
                t.Paragraph(Long);
                t.Picture(120, 80, 4);
            }
        }, new EpubOptions { Title = "  Rooms <2> & \"more\" ", Language = "id", Cover = false, Pictures = false }, pages => [pages[2], pages[0]]);
        Assert.Equal(["Room three", "Room one"], made.Book.Contents.Select(entry => entry.Title));
        Assert.Equal(("Rooms <2> & \"more\"", "id"), (made.Book.Title, made.Book.Language));
        Assert.Null(made.Book.CoverFile);
        Assert.Null(made.Book.Author);
        Assert.Equal((2, 0), (made.Summary.Pages, made.Book.Pictures));
    }

    /// <summary>Converts pages drawn by hand.</summary>
    private async Task<EpubReader> ConvertAsync(MuPdfEngine engine, CorpusPdfWriter pdf, OcrOptions? ocr = null)
    {
        var source = Path.Combine(_temp, "drawn.pdf");
        await File.WriteAllBytesAsync(source, pdf.Build(), Token);
        var output = Path.Combine(_temp, "drawn.epub");
        await PdfConverter.ConvertToEpubAsync(engine, await PdfComposer.ReadPagesAsync(engine, new PdfSource(source), Token), output,
            new EpubOptions { Title = "Drawn" }, ocr, cancellationToken: Token);
        return EpubReader.Open(output);
    }

    private static readonly PdfColor Black = new(0, 0, 0);

    private static void Body(CorpusPdfWriter.Page page, double y, int lines)
    {
        for (var line = 0; line < lines; line++)
            page.Text("the cabinets are oak and the painted numbers on them are", 72, y + line * 13, CorpusFont.TimesRoman, 10.5, Black);
    }

    [Fact]
    public async Task TitlePage_NamesAreNoChapters_AndSpacedContentsDotsGo()
    {
        using var engine = Engine();
        var pdf = new CorpusPdfWriter();
        var first = pdf.AddPage(420, 595);
        first.Text("All that is known about", 110, 100, CorpusFont.TimesRoman, 18, Black);
        first.Text("painted cabinets", 140, 122, CorpusFont.TimesRoman, 18, Black);
        first.Text("Ann Writer and Bob Painter", 135, 160, CorpusFont.TimesRoman, 12.5, Black);
        first.Text("Contents", 72, 220, CorpusFont.TimesBold, 14, Black);
        string[] titles = ["1 Wood", "2 Paint", "3 Numbers"];
        for (var i = 0; i < titles.Length; i++)
        {
            first.Text(titles[i], 72, 245 + i * 14, CorpusFont.TimesRoman, 10.5, Black);
            for (var x = 140; x < 320; x += 6) first.Text(".", x, 245 + i * 14, CorpusFont.TimesRoman, 10.5, Black);
            first.Text($"{i + 2}", 340, 245 + i * 14, CorpusFont.TimesRoman, 10.5, Black);
            var page = pdf.AddPage(420, 595);
            page.Text(titles[i], 72, 80, CorpusFont.TimesBold, 14, Black);
            Body(page, 110, 20);
        }
        var book = await ConvertAsync(engine, pdf);
        Assert.Equal(["All that is known about painted cabinets", "Contents", .. titles], book.Contents.Select(entry => entry.Title));
        Assert.Contains("Ann Writer and Bob Painter", book.Paragraphs);
        Assert.Equal(2, book.Paragraphs.Count(text => text == "1 Wood"));
        Assert.DoesNotContain(book.Paragraphs, text => text.Contains(". .", StringComparison.Ordinal) || text is "2" or "3" or "4");
        Assert.Equal(titles, book.Links.Select(link => link.Text));
        Assert.True(book.Spine.Count >= 4);
    }

    [Fact]
    public async Task ListMarkers_StandWithTheirText_EvenWhenItemsHaveManyLines()
    {
        using var engine = Engine();
        var pdf = new CorpusPdfWriter();
        var page = pdf.AddPage(420, 595);
        Body(page, 72, 5);
        for (var i = 0; i < 4; i++)
        {
            page.Text($"{i + 1}.", 80, 160 + i * 40, CorpusFont.TimesRoman, 10.5, Black);
            for (var line = 0; line < 3; line++)
                page.Text(line == 0 ? $"Item {i + 1} of the cabinets that are oak and have painted numbers" : "and the numbers on them are bright still after all those years",
                    98, 160 + i * 40 + line * 13, CorpusFont.TimesRoman, 10.5, Black);
        }
        var book = await ConvertAsync(engine, pdf);
        Assert.Equal(4, book.Paragraphs.Count(text => text.StartsWith("Item ", StringComparison.Ordinal)));
        Assert.DoesNotContain(book.Paragraphs, text => text is "1." or "2." or "3." or "4.");
        Assert.Contains("<ol>", book.Source(book.Spine[0]), StringComparison.Ordinal);
    }

    /// <summary>A form on a fine grid keeps its writing as text; a grid with a few labels is a drawing.</summary>
    [Fact]
    public async Task IntricateGrid_StaysText_UnlessItIsADrawing()
    {
        using var engine = Engine();
        var pdf = new CorpusPdfWriter();
        var page = pdf.AddPage(595, 842);
        Grid(48, 100, 14, 10);
        string[] words = ["oak", "shelf", "paint"];
        for (var row = 0; row < 10; row++)
            for (var i = 0; i < 3; i++) page.Text($"{words[i]}{row}", 51 + (1 + i * 4) * 35, 115 + row * 22, CorpusFont.Helvetica, 8, Black);
        Grid(48, 500, 8, 8);
        page.Text("north", 51, 515, CorpusFont.Helvetica, 8, Black);
        page.Text("south", 51, 515 + 7 * 22, CorpusFont.Helvetica, 8, Black);
        var book = await ConvertAsync(engine, pdf);
        var table = Assert.Single(book.Tables);
        Assert.Equal(Enumerable.Range(0, 10).Select(row => $"oak{row} shelf{row} paint{row}"), table.Rows.Select(row => string.Join(' ', row.Select(cell => cell.Text))));
        Assert.Equal(1, book.Pictures);
        Assert.Contains("north south", book.Source(book.Spine[0]), StringComparison.Ordinal);

        void Grid(double x, double y, int columns, int rows)
        {
            for (var c = 0; c <= columns; c++) page.Line(x + c * 35, y, x + c * 35, y + rows * 22);
            for (var r = 0; r <= rows; r++) page.Line(x, y + r * 22, x + columns * 35, y + r * 22);
        }
    }

    [Fact]
    public async Task TurnedPage_IsKeptAsAPicture()
    {
        using var engine = Engine();
        var made = await MakeAsync(engine, new BookStyle(), t =>
        {
            t.Heading("First cabinet");
            t.Paragraph(Long);
            t.Heading("Second cabinet");
            t.Paragraph(Long);
        }, arrange: pages => [pages[0], pages[1] with { Rotation = 90 }]);
        Assert.Equal(1, made.Book.Pictures);
        Assert.Contains("painted number", string.Concat(made.Book.Spine.Select(made.Book.Source)).Split("alt=")[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task ScannedBook_IsReadWithOcr_OrKeptAsPictures()
    {
        Assert.SkipWhen(ScanPdfConverter.TessdataDirectory is null, "SALPDF_TESSDATA is not set.");
        using var engine = Engine();
        var pdf = new CorpusPdfWriter();
        for (var p = 0; p < 2; p++) Body(pdf.AddPage(420, 595), 90, 12);
        var source = Path.Combine(_temp, "text.pdf");
        await File.WriteAllBytesAsync(source, pdf.Build(), Token);
        List<PdfSource> scans = [];
        using (var document = engine.Open(source))
            for (var p = 0; p < 2; p++)
            {
                var path = Path.Combine(_temp, $"scan{p}.png");
                var scan = SalPDF.Core.Imaging.PngWriter.EncodeRgba(document.Render(p, 200, cancellationToken: Token));
                await File.WriteAllBytesAsync(path, scan, Token);
                scans.Add(new PdfSource(path));
            }
        List<PageReference> pages = [];
        foreach (var scan in scans) pages.AddRange(await PdfComposer.ReadPagesAsync(engine, scan, Token));
        var output = Path.Combine(_temp, "scan.epub");
        var options = new EpubOptions { Title = "Scan", Cover = false };
        var summary = await PdfConverter.ConvertToEpubAsync(engine, pages, output, options, new OcrOptions(ScanPdfConverter.TessdataDirectory!), cancellationToken: Token);
        Assert.Equal(2, summary.OcrPages);
        Assert.Contains("painted numbers on them", string.Join(' ', EpubReader.Open(output).Paragraphs), StringComparison.Ordinal);

        summary = await PdfConverter.ConvertToEpubAsync(engine, pages, output, options, cancellationToken: Token);
        Assert.Equal((0, 2), (summary.OcrPages, EpubReader.Open(output).Pictures));
    }

    [Fact]
    public async Task Cancelled_LeavesNothingBehind()
    {
        using var engine = Engine();
        using var source = new CancellationTokenSource();
        var path = Path.Combine(_temp, "cancelled.epub");
        using var measurer = engine.CreateEmpty();
        var setter = new BookTypesetter(ScanGenerator.Measure(measurer), new BookStyle());
        setter.Heading("One");
        for (var p = 0; p < 20; p++) setter.Paragraph(Long);
        var pdf = Path.Combine(_temp, "cancelled.pdf");
        await File.WriteAllBytesAsync(pdf, setter.Build().Pdf, Token);
        var pages = await PdfComposer.ReadPagesAsync(engine, new PdfSource(pdf), Token);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => PdfConverter.ConvertToEpubAsync(engine, pages, path,
            new EpubOptions { Title = "x" }, progress: new Cancel(source), cancellationToken: source.Token));
        Assert.Equal([pdf], Directory.EnumerateFiles(_temp));
    }

    private sealed class Cancel(CancellationTokenSource source) : IProgress<double>
    {
        public void Report(double value) => source.Cancel();
    }
}
