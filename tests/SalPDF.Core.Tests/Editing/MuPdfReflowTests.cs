// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using SalPDF.Core.Editing;
using SalPDF.Core.Reading;
using SalPDF.Core.Viewing;
using SalPDF.Engine;
using SalPDF.Engine.MuPdf;
using Xunit;

namespace SalPDF.Core.Tests.Editing;

/// <summary>EPUB through MuPDF: layout, places that survive another layout, the table of contents, saving as PDF.</summary>
public sealed class MuPdfReflowTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("salpdf-epub-").FullName;
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static MuPdfEngine CreateEngine()
    {
        if (!MuPdfEngine.IsAvailable)
        {
            const string reason = "Native salpdf_mupdf library not found (build it with native/build-mupdf.*).";
            Assert.False(Environment.GetEnvironmentVariable("SALPDF_REQUIRE_MUPDF") == "1", reason);
            Assert.Skip(reason);
        }
        return new MuPdfEngine();
    }

    private static int PageWith(IPdfDocument document, string word) =>
        Enumerable.Range(0, document.PageCount).First(i => document.ExtractText(i).GetText().Contains(word, StringComparison.Ordinal));

    [Fact]
    public void Epub_IsReflowable_AndLaysOutToTheGivenPageSize()
    {
        using var engine = CreateEngine();
        using var document = engine.Open(SyntheticEpub.Write(_dir), null, new ReflowLayout(300, 400, 11));

        Assert.True(document.IsReflowable);
        Assert.Equal(new PdfSize(300, 400), document.GetPageSize(0));
        var small = document.PageCount;
        Assert.True(small > 3, $"{small} pages");

        document.Layout(new ReflowLayout(300, 400, 22));
        Assert.True(document.PageCount > small, "bigger letters need more pages");
        Assert.Contains("Marker1", document.ExtractText(0).GetText(), StringComparison.Ordinal);
    }

    [Fact]
    public void Pdf_IsNotReflowable_AndItsBookmarksArePageIndices()
    {
        using var engine = CreateEngine();
        var pdf = new SyntheticPdf();
        pdf.AddPage().Text("One", 40, 60);
        pdf.AddPage().Text("Two", 40, 60);
        using var document = engine.Open(pdf.Save(Path.Combine(_dir, "a.pdf")), null, new ReflowLayout(300, 400, 30));

        Assert.False(document.IsReflowable);
        Assert.Equal(new PdfSize(595, 842), document.GetPageSize(0)); // the layout does not touch fixed pages
        Assert.Equal(1, document.LookupBookmark(document.MakeBookmark(1)));
        Assert.Empty(document.GetOutline());
    }

    [Fact]
    public void Bookmark_KeepsThePlaceThroughAnotherLayout()
    {
        using var engine = CreateEngine();
        using var document = engine.Open(SyntheticEpub.Write(_dir), null, new ReflowLayout(300, 400, 11));
        var before = PageWith(document, "Marker3");
        var mark = document.MakeBookmark(before);

        document.Layout(new ReflowLayout(300, 400, 20));
        var after = document.LookupBookmark(mark);

        Assert.True(after > before, $"{before} -> {after}");
        Assert.Equal(PageWith(document, "Marker3"), after);
    }

    [Fact]
    public void Outline_ListsTheChaptersAtTheirPages()
    {
        using var engine = CreateEngine();
        using var document = engine.Open(SyntheticEpub.Write(_dir), null, new ReflowLayout(300, 400, 11));

        var outline = document.GetOutline();

        Assert.Equal(["Chapter 1", "Chapter 2", "Chapter 3"], outline.Select(o => o.Title));
        Assert.All(outline, o => Assert.Equal(0, o.Level));
        Assert.Equal(0, outline[0].PageIndex);
        Assert.Equal(PageWith(document, "Marker2"), outline[1].PageIndex);
        Assert.Equal(PageWith(document, "Marker3"), outline[2].PageIndex);
    }

    [Fact]
    public async Task Session_OpensAnEpubWithItsLayout_AndSavesItAsPdf()
    {
        using var engine = CreateEngine();
        var path = SyntheticEpub.Write(_dir);
        var session = await EditSession.OpenAsync(engine, path, null, new ReflowLayout(300, 400, 11), Ct);
        Assert.True(session.IsReflowable);
        var pages = session.Pages.Count;

        // Never over the EPUB itself.
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.SaveAsync(path, cancellationToken: Ct));

        var pdf = Path.Combine(_dir, "book.pdf");
        await session.SaveAsync(pdf, cancellationToken: Ct);

        Assert.False(session.IsReflowable); // it goes on as the saved PDF
        using var saved = engine.Open(pdf);
        Assert.False(saved.IsReflowable);
        Assert.Equal(pages, saved.PageCount);
        Assert.Equal(new PdfSize(300, 400), saved.GetPageSize(0));
        Assert.Contains("Marker1", saved.ExtractText(0).GetText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Relayout_GivesNewPages_AndABookmarkFindsTheSameTextInTheNewLayout()
    {
        using var engine = CreateEngine();
        var session = await EditSession.OpenAsync(engine, SyntheticEpub.Write(_dir), null, new ReflowLayout(300, 400, 11), Ct);
        await using var renderer = new PageRenderService(engine);
        var middle = session.Pages[session.Pages.Count / 2];
        var mark = await renderer.MakeBookmarkAsync(middle, Ct);
        var start = Squash((await renderer.GetTextAsync(middle, Ct)).GetText())[..24];
        var pages = session.Pages.Count;

        await session.RelayoutAsync(new ReflowLayout(300, 400, 18), Ct);
        var found = await renderer.LookupBookmarkAsync(session.Pages[0].Source, mark, Ct);

        Assert.True(session.Pages.Count > pages);
        Assert.Equal(18, session.Layout!.FontSize);
        Assert.InRange(found, 0, session.Pages.Count - 1);
        // The old page's first words are on the page found (or run on to the next one).
        var here = Squash((await renderer.GetTextAsync(session.Pages[found], Ct)).GetText()
            + (found + 1 < session.Pages.Count ? (await renderer.GetTextAsync(session.Pages[found + 1], Ct)).GetText() : ""));
        Assert.Contains(start, here, StringComparison.Ordinal);
        Assert.Equal(3, (await renderer.GetOutlineAsync(session.Pages[0].Source, Ct)).Count);
    }

    [Fact]
    public void Bookmark_SurvivesReopeningTheBookWithAnotherLayout()
    {
        using var engine = CreateEngine();
        var path = SyntheticEpub.Write(_dir);
        long mark;
        using (var first = engine.Open(path, null, new ReflowLayout(300, 400, 11))) mark = first.MakeBookmark(PageWith(first, "Marker2"));

        using var second = engine.Open(path, null, new ReflowLayout(400, 300, 16, "body{color:#333}"));

        Assert.Equal(PageWith(second, "Marker2"), second.LookupBookmark(mark));
    }

    private static string Squash(string text) => string.Concat(text.Where(c => !char.IsWhiteSpace(c)));

    [Theory]
    [InlineData(ReaderTheme.Light, 255, 255, 255)]
    [InlineData(ReaderTheme.Sepia, 0xf4, 0xec, 0xd8)]
    [InlineData(ReaderTheme.Dark, 0x1e, 0x1f, 0x22)]
    public void Theme_ColoursThePage(ReaderTheme theme, int r, int g, int b)
    {
        using var engine = CreateEngine();
        using var document = engine.Open(SyntheticEpub.Write(_dir), null, ReadingLayout.Create(12, theme));

        var page = document.Render(0, 36, Ct);

        Assert.Equal((b, g, r), ((int)page.Pixels[0], (int)page.Pixels[1], (int)page.Pixels[2])); // BGRA, a corner of the page
        Assert.Equal(ReadingLayout.PageWidth / 2, page.Width, 1.0);
    }

    [Fact]
    public void TextSizes_StepWithinTheirRange()
    {
        Assert.Equal(13, ReadingLayout.Step(12, +1));
        Assert.Equal(11, ReadingLayout.Step(12, -1));
        Assert.Equal(32, ReadingLayout.Step(32, +1));
        Assert.Equal(8, ReadingLayout.Step(8, -1));
        Assert.Equal(16, ReadingLayout.Step(15.5, +1));
        Assert.Equal(32, ReadingLayout.Create(99, ReaderTheme.Light).FontSize);
        Assert.Null(ReadingLayout.StyleSheet(ReaderTheme.Light));
    }

    [Fact]
    public void Drm_IsRecognised_ButFontObfuscationIsNot()
    {
        Assert.False(EpubFile.IsDrmProtected(SyntheticEpub.Write(_dir, "plain.epub")));
        Assert.True(EpubFile.IsDrmProtected(SyntheticEpub.Write(_dir, "locked.epub", drm: true)));
        Assert.True(EpubFile.IsBook("x/Book.EPUB"));
        Assert.False(EpubFile.IsBook("x/book.pdf"));
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); }
        catch (IOException) { }
    }
}
