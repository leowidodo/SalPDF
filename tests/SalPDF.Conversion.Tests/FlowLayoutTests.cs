// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using DocumentFormat.OpenXml.Packaging;
using SalPDF.Conversion.Exact.Excel;
using SalPDF.Conversion.Exact.Flow;
using SalPDF.Conversion.Exact.Support;
using SalPDF.Core;
using SalPDF.Core.Editing;
using SalPDF.Engine.MuPdf;
using Xunit;
using W = DocumentFormat.OpenXml.Wordprocessing;

namespace SalPDF.Conversion.Tests;

/// <summary>Word "flowing" layout (<see cref="WordLayout.Flowing"/>): paragraphs in reading order.</summary>
public sealed class FlowLayoutTests : IDisposable
{
    private const double PageWidth = 600, PageHeight = 800;
    private readonly string _temp = Directory.CreateTempSubdirectory("salpdf-flow-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_temp, recursive: true); }
        catch (IOException) { }
    }

    private static readonly string[] Prose =
        ("The quick brown fox jumps over the lazy dog while the busy farmer counts his sheep in the green field " +
         "and the river runs slowly to the sea under a pale sky that promises rain before the evening comes again " +
         "so the children hurry home along the narrow road past the old mill and the bakery on the corner").Split(' ');

    /// <summary>A word at a page position in points, as the page analysis gives it (fractions of the page).</summary>
    private static ExcelText Word(string text, double left, double top, double size = 10, bool bold = false) =>
        new(text, left / PageWidth, top / PageHeight, text.Length * size * 0.5 / PageWidth, size / PageHeight,
            "Arial", size, bold, false, "000000");

    /// <summary>Words on one line, a normal space apart.</summary>
    private static IEnumerable<ExcelText> Line(string text, double left, double top, double size = 10, bool bold = false)
    {
        var x = left;
        foreach (var word in text.Split(' '))
        {
            yield return Word(word, x, top, size, bold);
            x += (word.Length + 0.56) * size * 0.5;
        }
    }

    /// <summary>Text wrapped between two edges as a word processor does: a line ends when the next word does not fit.</summary>
    private static List<ExcelText> Wrapped(IEnumerable<string> words, double left, double right, double top, double size = 10, double pitch = 12)
    {
        var result = new List<ExcelText>();
        double x = left, y = top;
        foreach (var word in words)
        {
            var width = word.Length * size * 0.5;
            if (x > left && x + width > right)
            {
                x = left;
                y += pitch;
            }
            result.Add(Word(word, x, y, size));
            x += width + 0.28 * size;
        }
        return result;
    }

    private static LineSegment Horizontal(double y, double x0, double x1) => new(true, y / PageHeight, x0 / PageWidth, x1 / PageWidth);
    private static LineSegment Vertical(double x, double y0, double y1) => new(false, x / PageWidth, y0 / PageHeight, y1 / PageHeight);

    private static ExcelPageLayout Page(IEnumerable<ExcelText> words, IReadOnlyList<LineSegment>? rulings = null)
    {
        var pixels = new byte[60 * 80 * 4];
        Array.Fill(pixels, (byte)255);
        return new ExcelPageLayout(PageWidth, PageHeight, new RenderedPage(pixels, 60, 80, 240), [.. words], [], [])
        {
            Rulings = rulings ?? [],
        };
    }

    private static IEnumerable<FlowParagraph> Paragraphs(IEnumerable<FlowBlock> blocks) => blocks.SelectMany(block => block switch
    {
        FlowParagraph paragraph => [paragraph],
        FlowColumns columns => columns.Columns.SelectMany(column => Paragraphs(column.Blocks)),
        _ => [],
    });

    [Fact]
    public void WrappedLines_AreOneParagraph()
    {
        var page = FlowLayout.Build(Page(Wrapped(Prose, 72, 400, 100)));
        var paragraph = Assert.IsType<FlowParagraph>(Assert.Single(page.Blocks));
        Assert.True(paragraph.Lines.Count >= 3, $"{paragraph.Lines.Count} lines");
        Assert.Equal(string.Join(' ', Prose), paragraph.Text);
        Assert.Equal(FlowAlignment.Left, paragraph.Alignment); // ragged right: not justified
    }

    [Fact]
    public void AShortLine_EndsTheParagraph()
    {
        var words = Wrapped(Prose.Take(20), 72, 400, 100);
        var next = words.Max(word => word.Y) * PageHeight + 12;
        words.AddRange(Wrapped(Prose.Skip(20), 72, 400, next));
        var paragraphs = Paragraphs(FlowLayout.Build(Page(words)).Blocks).ToList();
        Assert.Equal(2, paragraphs.Count);
        Assert.Equal(string.Join(' ', Prose.Take(20)), paragraphs[0].Text);
    }

    [Fact]
    public void TwoColumnsOfProse_AreReadColumnByColumn()
    {
        var left = Wrapped(Prose.Concat(Prose), 72, 290, 100);
        var right = Wrapped(Prose.Reverse().Concat(Prose.Reverse()), 310, 528, 100);
        var page = FlowLayout.Build(Page(left.Concat(right)));
        var columns = Assert.IsType<FlowColumns>(Assert.Single(page.Blocks));
        Assert.Equal(2, columns.Columns.Count);
        Assert.StartsWith("The quick brown fox", Paragraphs(columns.Columns[0].Blocks).First().Text, StringComparison.Ordinal);
        Assert.StartsWith("corner the on", Paragraphs(columns.Columns[1].Blocks).First().Text, StringComparison.Ordinal);
        // The columns fill the text width.
        Assert.Equal(page.Left, columns.Columns[0].Left);
        Assert.Equal(page.Right, columns.Columns[^1].Right);
    }

    [Fact]
    public void BulletsSetFarFromTheirText_StayWithIt()
    {
        // Three items of a slide: the bullets stand well apart from text that wraps onto more lines.
        var words = new List<ExcelText>();
        var top = 100.0;
        foreach (var item in new[] { Prose[..14], Prose[14..30], Prose[30..44] })
        {
            words.Add(Word("•", 72, top));
            words.AddRange(Wrapped(item, 100, 330, top));
            top = words.Max(word => word.Y) * PageHeight + 16;
        }
        var page = FlowLayout.Build(Page(words), rules: ConversionRules.None with { WordFlowTextFits = true });
        Assert.DoesNotContain(page.Blocks, block => block is FlowTable or FlowColumns);
        var paragraphs = Paragraphs(page.Blocks).ToList();
        Assert.Equal(3, paragraphs.Count);
        Assert.All(paragraphs, paragraph => Assert.StartsWith("•", paragraph.Text, StringComparison.Ordinal));
        Assert.EndsWith(string.Join(' ', Prose[14..30]), paragraphs[1].Text, StringComparison.Ordinal);
    }

    [Fact]
    public void LabelsAndValues_StayOnTheirRow()
    {
        var page = FlowLayout.Build(Page(
            Line("Name", 72, 100).Concat(Line("Budi Santoso", 220, 100))
                .Concat(Line("Date", 72, 114)).Concat(Line("13 Sep 2026", 220, 114))
                .Concat(Line("Total", 72, 128)).Concat(Line("1,250.00", 220, 128))));
        var paragraphs = Paragraphs(page.Blocks).ToList();
        Assert.DoesNotContain(page.Blocks, block => block is FlowColumns);
        Assert.Equal(["Name\tBudi Santoso", "Date\t13 Sep 2026", "Total\t1,250.00"], paragraphs.Select(paragraph => paragraph.Text));
    }

    [Fact]
    public void ARuledGrid_IsATable_WithMergedCells()
    {
        var page = FlowLayout.Build(Page(
            Line("INVOICE", 270, 60, 14)
                .Concat(Line("Header across", 60, 105))
                .Concat(Line("Item", 60, 125)).Concat(Line("Amount", 310, 125))
                .Concat(Line("Engine", 60, 145)).Concat(Line("6.30", 310, 145)),
            [
                Horizontal(100, 50, 550), Horizontal(120, 50, 550), Horizontal(140, 50, 550), Horizontal(160, 50, 550),
                Vertical(50, 100, 160), Vertical(550, 100, 160), Vertical(300, 120, 160),
            ]));
        var table = Assert.Single(page.Blocks.OfType<FlowTable>());
        Assert.Equal(3, table.Columns.Count);
        Assert.Equal(4, table.Rows.Count);
        var header = Assert.Single(table.Cells, cell => cell.Row == 0);
        Assert.Equal(2, header.ColumnSpan);
        Assert.True(header.TopBorder && header.LeftBorder && header.RightBorder);
        Assert.Equal("Header across", Assert.IsType<FlowParagraph>(Assert.Single(header.Content)).Text);
        Assert.Equal(5, table.Cells.Count);
        // The title stays above the table.
        Assert.Equal("INVOICE", Assert.IsType<FlowParagraph>(page.Blocks[0]).Text);
    }

    [Fact]
    public void LargerShortLines_AreHeadings()
    {
        var words = Line("Annual Report", 72, 80, 18).Concat(Line("Results", 72, 112, 14)).ToList();
        words.AddRange(Wrapped(Prose, 72, 400, 140));
        var pages = new[] { FlowLayout.Build(Page(words)) };
        FlowLayout.MarkHeadings(pages);
        var paragraphs = Paragraphs(pages[0].Blocks).ToList();
        Assert.Equal([1, 2, 0], paragraphs.Select(paragraph => paragraph.HeadingLevel));
    }

    [Fact]
    public void Document_HasAFlowNotTextBoxes()
    {
        var words = Line("Annual Report", 72, 60, 18).ToList();
        words.AddRange(Wrapped(Prose.Concat(Prose), 72, 290, 100));
        words.AddRange(Wrapped(Prose.Concat(Prose), 310, 528, 100));
        var table = Page(Line("Item", 60, 405).Concat(Line("Amount", 310, 405)),
            [Horizontal(400, 50, 550), Horizontal(420, 50, 550), Vertical(50, 400, 420), Vertical(300, 400, 420), Vertical(550, 400, 420)]);
        var pages = new[] { FlowLayout.Build(Page(words)), FlowLayout.Build(table) };
        FlowLayout.MarkHeadings(pages);
        var path = Path.Combine(_temp, "flow.docx");
        FlowWordWriter.Write(pages, path);

        using var document = WordprocessingDocument.Open(path, false);
        var body = document.MainDocumentPart!.Document!.Body!;
        Assert.Empty(body.Descendants<W.TextBoxContent>());
        Assert.Empty(body.Descendants<W.FrameProperties>());
        // A section per page, the columns in a continuous section of their own.
        var sections = body.Descendants<W.SectionProperties>().ToList();
        Assert.Equal(2, sections.Count(section => section.GetFirstChild<W.SectionType>()?.Val?.Value != W.SectionMarkValues.Continuous));
        Assert.Contains(sections, section => section.GetFirstChild<W.Columns>()?.ColumnCount?.Value == 2);
        Assert.Contains(body.Descendants<W.Paragraph>(), paragraph =>
            paragraph.ParagraphProperties?.ParagraphStyleId?.Val?.Value == "Heading1" && paragraph.InnerText == "Annual Report");
        Assert.Contains(body.Descendants<W.Paragraph>(), paragraph => paragraph.InnerText.StartsWith("The quick brown fox jumps over", StringComparison.Ordinal));
        var cells = Assert.Single(body.Descendants<W.Table>()).Descendants<W.TableCell>().ToList();
        Assert.Equal(["Item", "Amount"], cells.Select(cell => cell.InnerText));
        Assert.NotNull(document.MainDocumentPart.StyleDefinitionsPart);
    }

    [Fact]
    public async Task Conversion_Flowing_WritesParagraphs()
    {
        if (!MuPdfEngine.IsAvailable)
        {
            Assert.False(Environment.GetEnvironmentVariable("SALPDF_REQUIRE_MUPDF") == "1", "salpdf_mupdf missing");
            Assert.Skip("Native salpdf_mupdf library not found.");
        }
        using var engine = new MuPdfEngine();
        string? source = null;
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null && source is null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "tests", "corpus", "report", "report-01", "source.pdf")))
                source = Path.Combine(dir.FullName, "tests", "corpus", "report", "report-01", "source.pdf");
        Assert.NotNull(source);
        var ct = TestContext.Current.CancellationToken;
        var pages = await PdfComposer.ReadPagesAsync(engine, new PdfSource(source), ct);
        var output = Path.Combine(_temp, "report.docx");
        await PdfConverter.ConvertAsync(engine, pages, OfficeFormat.Word, output, wordLayout: WordLayout.Flowing, cancellationToken: ct);

        using var document = WordprocessingDocument.Open(output, false);
        var body = document.MainDocumentPart!.Document!.Body!;
        Assert.Empty(body.Descendants<W.TextBoxContent>());
        Assert.Empty(body.Descendants<W.FrameProperties>());
        Assert.Contains(body.Descendants<W.Paragraph>(), paragraph => paragraph.InnerText.Length > 40);
        Assert.Equal(pages.Count, body.Descendants<W.SectionProperties>()
            .Count(section => section.GetFirstChild<W.SectionType>()?.Val?.Value != W.SectionMarkValues.Continuous));
        Assert.Empty(Directory.EnumerateFiles(_temp, "*.tmp"));
    }
}
