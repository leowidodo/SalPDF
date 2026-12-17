// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using SalPDF.Conversion.Epub;
using SalPDF.Conversion.Exact.Excel;
using SalPDF.Conversion.Exact.Flow;
using SalPDF.Conversion.Exact.Support;
using Xunit;
using W = DocumentFormat.OpenXml.Wordprocessing;

namespace SalPDF.Conversion.Tests;

/// <summary>Flowing Word over a whole document: headers, page numbers, paragraphs over pages, lists, tables without lines,
/// footnotes, links and cut words as Word's own features.</summary>
public sealed class FlowDocumentTests : IDisposable
{
    private const double PageWidth = 600, PageHeight = 800;
    private readonly string _temp = Directory.CreateTempSubdirectory("salpdf-flowdoc-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_temp, recursive: true); }
        catch (IOException) { }
    }

    private static readonly string[] Prose =
        ("The quick brown fox jumps over the lazy dog while the busy farmer counts his sheep in the green field " +
         "and the river runs slowly to the sea under a pale sky that promises rain before the evening comes again " +
         "so the children hurry home along the narrow road past the old mill and the bakery on the corner").Split(' ');

    /// <param name="baseline">Where the letters stand, in points from the top.</param>
    private static ExcelText Word(string text, double left, double baseline, double size = 10) =>
        new(text, left / PageWidth, (baseline - 0.8 * size) / PageHeight, text.Length * size * 0.5 / PageWidth, size / PageHeight,
            "Arial", size, false, false, "000000") { Baseline = baseline / PageHeight };

    private static List<ExcelText> Line(string text, double left, double baseline, double size = 10)
    {
        var result = new List<ExcelText>();
        foreach (var word in text.Split(' '))
        {
            result.Add(Word(word, left, baseline, size));
            left += (word.Length + 0.56) * size * 0.5;
        }
        return result;
    }

    private static List<ExcelText> Wrapped(IEnumerable<string> words, double left, double right, double baseline, double size = 10, double pitch = 12)
    {
        var result = new List<ExcelText>();
        double x = left, y = baseline;
        foreach (var word in words)
        {
            var width = word.Length * size * 0.5;
            if (x > left && x + width > right) (x, y) = (left, y + pitch);
            result.Add(Word(word, x, y, size));
            x += width + 0.28 * size;
        }
        return result;
    }

    private static LineSegment Horizontal(double y, double x0, double x1) => new(true, y / PageHeight, x0 / PageWidth, x1 / PageWidth);

    private static ExcelPageLayout Page(IEnumerable<ExcelText> words, params LineSegment[] rulings)
    {
        var pixels = new byte[60 * 80 * 4];
        Array.Fill(pixels, (byte)255);
        return new ExcelPageLayout(PageWidth, PageHeight, new RenderedPage(pixels, 60, 80, 240), [.. words], [], []) { Rulings = rulings };
    }

    /// <summary>The Word document of the pages, which must be valid, as its body, styles and parts.</summary>
    private void Convert(Action<MainDocumentPart, W.Body> check, IReadOnlyList<ExcelPageLayout> pages, IReadOnlyList<BookLink>? links = null)
    {
        var path = Path.Combine(_temp, Guid.NewGuid().ToString("N") + ".docx");
        FlowWordWriter.Write(FlowDocument.Finish([.. pages.Select(page => FlowLayout.Build(page, rules: ConversionRules.Default, links: links))], ConversionRules.Default), path);
        using var document = WordprocessingDocument.Open(path, false);
        var errors = new OpenXmlValidator(FileFormatVersions.Office2016).Validate(document, TestContext.Current.CancellationToken).ToList();
        Assert.True(errors.Count == 0, string.Join('\n', errors.Select(error => $"{error.Description} {error.Path?.XPath}")));
        check(document.MainDocumentPart!, document.MainDocumentPart!.Document!.Body!);
    }

    private static List<string> Texts(OpenXmlElement holder) =>
        [.. holder.Descendants<W.Paragraph>().Select(paragraph => paragraph.InnerText).Where(text => text.Length > 0)];

    private static ExcelPageLayout Chapter(int number, IEnumerable<string> text) => Page([.. Line("Annual report", 72, 50, 8),
        .. Wrapped(text, 72, 400, 120), .. Line($"Page {number} of 3", 280, 770, 8)], Horizontal(56, 72, 528));

    [Fact]
    public void WhatReturnsOnEveryPage_IsTheHeaderAndFooter_WithALiveNumber() => Convert((main, body) =>
    {
        Assert.DoesNotContain(Texts(body), text => text.Contains("Annual", StringComparison.Ordinal) || text.Contains("Page", StringComparison.Ordinal));
        var header = Assert.Single(main.HeaderParts);
        Assert.Contains("Annual report", Texts(header.Header!));
        Assert.NotEmpty(header.Header!.Descendants<W.ParagraphBorders>());
        var footer = Assert.Single(main.FooterParts);
        Assert.Equal([" PAGE ", " NUMPAGES "], footer.Footer!.Descendants<W.SimpleField>().Select(field => field.Instruction!.Value));
        Assert.Single(body.Descendants<W.HeaderReference>());
        Assert.Empty(body.Descendants<W.PageNumberType>());
    }, [Chapter(1, Prose.Take(30)), Chapter(2, Prose.Skip(3).Take(30)), Chapter(3, Prose.Skip(9).Take(30))]);

    [Fact]
    public void NumbersThatDoNotStartAtOne_StartWhereThePdfDoes() => Convert((_, body) =>
        Assert.Equal(7, Assert.Single(body.Descendants<W.PageNumberType>()).Start!.Value),
        [Page([.. Wrapped(Prose.Take(30), 72, 400, 120), .. Line("7", 300, 770)]), Page([.. Wrapped(Prose.Skip(5).Take(30), 72, 400, 120), .. Line("8", 300, 770)])]);

    [Fact]
    public void AParagraphCutByTheEndOfThePage_GoesOn()
    {
        var lines = Wrapped(Prose, 72, 400, 120);
        var cut = lines.Select(word => word.Baseline).Distinct().Order().ElementAt(2);
        var rest = lines.Where(word => word.Baseline > cut).Select(word => word.Text).ToList();
        Convert((_, body) =>
        {
            Assert.Equal([string.Join(' ', Prose)], Texts(body));
            Assert.Single(body.Descendants<W.LastRenderedPageBreak>());
            Assert.Single(body.Descendants<W.SectionProperties>());
        }, [Page(lines.Where(word => word.Baseline <= cut)), Page(Wrapped(rest, 72, 400, 120))]);
    }

    [Fact]
    public void AFinishedParagraph_DoesNotGoOn() => Convert((_, body) => Assert.Equal(2, Texts(body).Count),
        [Page(Wrapped([.. Prose, "end."], 72, 400, 120)), Page(Wrapped(Prose, 72, 400, 120))]);

    [Fact]
    public void AFirstPageWithoutTheHeader_IsWordsDifferentFirstPage()
    {
        var lines = Wrapped(Prose, 72, 400, 220);
        var cut = lines.Select(word => word.Baseline).Distinct().Order().ElementAt(2);
        var first = Page([.. Line("Chapter one", 72, 180, 18), .. lines.Where(word => word.Baseline <= cut), .. Line("1", 300, 770)]);
        var second = Page([.. Line("Chapter one", 72, 50, 8), .. Wrapped(lines.Where(word => word.Baseline > cut).Select(word => word.Text), 72, 400, 120), .. Line("2", 300, 770)]);
        var third = Page([.. Line("Chapter one", 72, 50, 8), .. Wrapped(Prose.Take(30), 72, 400, 120), .. Line("3", 300, 770)]);
        Convert((main, body) =>
        {
            Assert.Single(body.Descendants<W.TitlePage>());
            Assert.Contains(body.Descendants<W.HeaderReference>(), reference => reference.Type!.Value == W.HeaderFooterValues.First);
            Assert.Contains(string.Join(' ', Prose), Texts(body));
        }, [first, second, third]);
    }

    [Fact]
    public void NumbersThatCount_AreAWordList() => Convert((main, body) =>
    {
        Assert.Equal(["First thing to do", "Second thing to do", "Third thing to do"], Texts(body));
        Assert.Single(body.Descendants<W.NumberingId>().Select(id => id.Val!.Value).Distinct());
        var level = Assert.Single(main.NumberingDefinitionsPart!.Numbering!.Descendants<W.Level>());
        Assert.Equal(("%1.", 4), (level.LevelText!.Val!.Value, level.StartNumberingValue!.Val!.Value));
    }, [Page([.. Item("4.", "First thing to do", 120), .. Item("5.", "Second thing to do", 134), .. Item("6.", "Third thing to do", 148)])]);

    private static List<ExcelText> Item(string marker, string text, double baseline) => [Word(marker, 72, baseline), .. Line(text, 92, baseline)];

    [Fact]
    public void Bullets_AreAWordList() => Convert((main, body) =>
    {
        Assert.Equal(["Apples and pears", "Plums and figs"], Texts(body));
        Assert.Equal(W.NumberFormatValues.Bullet, Assert.Single(main.NumberingDefinitionsPart!.Numbering!.Descendants<W.NumberingFormat>()).Val!.Value);
    }, [Page([.. Item("•", "Apples and pears", 120), .. Item("•", "Plums and figs", 134)])]);

    [Fact]
    public void ANumberOnItsOwn_StaysText() => Convert((main, body) =>
    {
        Assert.Null(main.NumberingDefinitionsPart);
        Assert.StartsWith("3.", Assert.Single(Texts(body)), StringComparison.Ordinal);
    }, [Page(Item("3.", "Findings of the year", 120))]);

    private static readonly (string, string, string)[] Rows = [("Item", "Unit", "Price"), ("Paper", "box", "12.50"), ("Ink", "bottle", "8.00"), ("Staples", "pack", "120.75")];

    private static List<ExcelText> Row((string A, string B, string C) row, double baseline) =>
        [Word(row.A, 72, baseline), Word(row.B, 220, baseline), Word(row.C, 420 - row.C.Length * 5, baseline)];

    [Fact]
    public void RowsThatLineUp_AreATable_WithTheLinesBetweenThem() => Convert((_, body) =>
    {
        var table = Assert.Single(body.Descendants<W.Table>());
        Assert.Equal(Rows.SelectMany(row => new[] { row.Item1, row.Item2, row.Item3 }), table.Descendants<W.TableCell>().Select(cell => cell.InnerText));
        Assert.Equal(W.JustificationValues.Right, table.Descendants<W.TableCell>().ElementAt(5).Descendants<W.Justification>().Single().Val!.Value);
        Assert.All(table.Elements<W.TableRow>().First().Descendants<W.TableCellBorders>(), borders =>
            Assert.Equal(W.BorderValues.Single, borders.BottomBorder!.Val!.Value));
    }, [Page(Rows.SelectMany((row, index) => Row(row, 120 + 14 * index)), Horizontal(124, 72, 420))]);

    [Fact]
    public void ATableOfContents_KeepsItsTabs() => Convert((_, body) =>
    {
        Assert.Empty(body.Descendants<W.Table>());
        Assert.Equal(4, body.Descendants<W.TabStop>().Count());
    }, [Page(new[] { ("Introduction", "1"), ("Method", "4"), ("Results", "9"), ("Closing", "15") }
        .SelectMany((row, index) => new[] { Word(row.Item1, 72, 120 + 14 * index), Word(row.Item2, 420 - row.Item2.Length * 5, 120 + 14 * index) }))]);

    private static ExcelPageLayout Noted(string mark) => Page([.. Line("The tower was built in the last century", 72, 120), Word(mark, 273, 116, 6),
        .. Wrapped(Prose, 72, 400, 140), Word(mark, 72, 696, 5), .. Line("According to the town archive", 78, 700, 8)], Horizontal(688, 72, 160));

    [Fact]
    public void ANumberRaisedInTheText_WithItsNoteBelow_IsAFootnote() => Convert((main, body) =>
    {
        Assert.Single(body.Descendants<W.FootnoteReference>());
        Assert.DoesNotContain(Texts(body), text => text.Contains("archive", StringComparison.Ordinal));
        var note = main.FootnotesPart!.Footnotes!.Elements<W.Footnote>().Single(note => note.Type is null);
        Assert.Contains("According to the town archive", note.InnerText, StringComparison.Ordinal);
        Assert.Single(note.Descendants<W.FootnoteReferenceMark>());
    }, [Noted("1")]);

    [Fact]
    public void ANoteThatDoesNotCountFromOne_KeepsItsOwnNumber() => Convert((_, body) =>
    {
        Assert.True(Assert.Single(body.Descendants<W.FootnoteReference>()).CustomMarkFollows!.Value);
        Assert.Contains(Texts(body), text => text.EndsWith("century12", StringComparison.Ordinal));
    }, [Noted("12")]);

    [Fact]
    public void SmallTextWithoutItsNumberInTheText_StaysText() => Convert((main, body) =>
    {
        Assert.Null(main.FootnotesPart);
        Assert.Contains(Texts(body), text => text.Contains("archive", StringComparison.Ordinal));
    }, [Page([.. Wrapped(Prose, 72, 400, 140), Word("1", 72, 696, 5), .. Line("According to the town archive", 78, 700, 8)])]);

    [Fact]
    public void Links_StayLinks() => Convert((main, body) =>
    {
        var links = body.Descendants<W.Hyperlink>().ToList();
        Assert.Equal(["our site", "below"], links.Select(link => link.InnerText));
        Assert.Equal("https://example.org/", main.HyperlinkRelationships.Single(relation => relation.Id == links[0].Id).Uri.AbsoluteUri);
        var place = body.Descendants<W.BookmarkStart>().Single(start => start.Name == links[1].Anchor!.Value);
        Assert.Equal("Second part", place.Ancestors<W.Paragraph>().First().InnerText);
    }, [Page([.. Line("See our site or look below for more", 72, 120), .. Line("Second part", 72, 300, 16)])],
        [new BookLink(92.0 / PageWidth, 108.0 / PageHeight, 41.0 / PageWidth, 14.0 / PageHeight, "https://example.org/", null),
            new BookLink(171.0 / PageWidth, 108.0 / PageHeight, 24.0 / PageWidth, 14.0 / PageHeight, null, new BookPlace(0, 280))]);

    [Fact]
    public void AWordCutAtTheEndOfALine_GetsASoftHyphen_AndADoubledWordKeepsItsOwn() => Convert((_, body) =>
    {
        var text = Assert.Single(body.Descendants<W.Paragraph>());
        Assert.Single(text.Descendants<W.SoftHyphen>());
        Assert.Contains("information", text.InnerText.Replace("\u00AD", "", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Contains("buku-buku", text.InnerText, StringComparison.Ordinal);
    }, [Page([.. Line("the quick brown fox jumps over the lazy dog with infor-", 72, 120), .. Line("mation about the farmer and the field and these buku-", 72, 132),
        .. Line("buku on the shelf", 72, 144)])]);

    [Fact]
    public void ALineUnderWords_IsAnUnderline() => Convert((_, body) =>
    {
        var run = Assert.Single(body.Descendants<W.Run>(), run => run.RunProperties?.Underline is not null);
        Assert.Equal("very important", run.InnerText);
        Assert.Empty(body.Descendants<W.ParagraphBorders>());
    }, [Page(Line("This is very important text", 72, 120), Horizontal(121.5, 107.6, 175.4))]);

    [Fact]
    public void WithoutTheRules_PagesStayAsTheyAre()
    {
        var pages = new[] { Chapter(1, Prose.Take(30)), Chapter(2, Prose.Skip(3).Take(30)) }.Select(page => FlowLayout.Build(page)).ToList();
        Assert.Equal(pages, FlowDocument.Finish(pages, ConversionRules.None));
    }
}
