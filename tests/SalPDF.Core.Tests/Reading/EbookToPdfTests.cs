// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using SalPDF.Core.Editing;
using SalPDF.Core.Reading;
using SalPDF.Engine;
using SalPDF.Engine.MuPdf;
using Xunit;

namespace SalPDF.Core.Tests.Reading;

/// <summary>E-book → PDF: the chosen paper, text kept as text, contents as bookmarks, links and the book's title.</summary>
public sealed class EbookToPdfTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("salpdf-ebook-").FullName;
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

    private string Out(string name) => Path.Combine(_dir, name);

    [Fact]
    public async Task ABook_BecomesAPdf_WithItsContentsLinksAndTitle()
    {
        using var engine = CreateEngine();
        var book = SyntheticEpub.Write(_dir, links: true);
        var reports = new List<double>();
        await EbookToPdf.ConvertAsync(engine, book, Out("book.pdf"), new EbookPdfOptions(), new SyncProgress(reports.Add), Ct);

        using var pdf = engine.Open(Out("book.pdf"), null);
        Assert.False(pdf.IsReflowable);
        var size = pdf.GetPageSize(0);
        Assert.Equal(419.5, size.Width, 0); // A5
        Assert.Equal(595.3, size.Height, 0);
        Assert.True(PageWith(pdf, "Marker1") < PageWith(pdf, "Marker2") && PageWith(pdf, "Marker2") < PageWith(pdf, "Marker3"));

        // The contents, as bookmarks that lead to the chapters.
        var outline = pdf.GetOutline();
        Assert.Equal(["Chapter 1", "Chapter 2", "Chapter 3"], outline.Select(o => o.Title));
        for (var c = 1; c <= 3; c++) Assert.Equal(PageWith(pdf, $"Marker{c}"), outline[c - 1].PageIndex);

        // The links: one to the last chapter, one to the web.
        var links = pdf.GetLinks(PageWith(pdf, "the last chapter"));
        Assert.Equal(2, links.Count);
        Assert.Contains(links, l => !l.IsExternal && l.PageIndex == PageWith(pdf, "Marker3"));
        Assert.Contains(links, l => l.IsExternal && l.Uri == "https://example.org/salpdf");

        Assert.Equal("SalPDF Test Book", pdf.GetMetadata("Title"));
        Assert.Equal("SalPDF Tests", pdf.GetMetadata("Author"));
        Assert.Equal(1, reports[^1], 3);
        Assert.Equal(reports.Order(), reports);
        Assert.Empty(Directory.GetFiles(_dir, "*.tmp")); // the temporary file is gone
    }

    [Fact]
    public async Task Paper_TextSize_AndMargins_ShapeThePages()
    {
        using var engine = CreateEngine();
        var book = SyntheticEpub.Write(_dir);
        await EbookToPdf.ConvertAsync(engine, book, Out("a4.pdf"), new EbookPdfOptions { PageSize = EbookPageSize.A4, Margin = EbookMargin.Wide }, cancellationToken: Ct);
        await EbookToPdf.ConvertAsync(engine, book, Out("big.pdf"), new EbookPdfOptions { FontSize = 20, Margin = EbookMargin.Narrow }, cancellationToken: Ct);
        await EbookToPdf.ConvertAsync(engine, book, Out("small.pdf"), new EbookPdfOptions { FontSize = 10, Margin = EbookMargin.Narrow }, cancellationToken: Ct);

        using var a4 = engine.Open(Out("a4.pdf"), null);
        using var big = engine.Open(Out("big.pdf"), null);
        using var small = engine.Open(Out("small.pdf"), null);
        Assert.Equal(new PdfSize(595.28, 841.89), a4.GetPageSize(0), (a, b) => Math.Abs(a.Width - b.Width) < 1 && Math.Abs(a.Height - b.Height) < 1);
        Assert.True(big.PageCount > small.PageCount, $"{big.PageCount} pages of 20 pt, {small.PageCount} of 10 pt");

        var wide = a4.ExtractText(0).Blocks.Min(b => b.Bounds.X);
        var narrow = small.ExtractText(0).Blocks.Min(b => b.Bounds.X);
        Assert.InRange(wide, 70, 80);   // 2.5 cm
        Assert.InRange(narrow, 27, 36); // 1 cm
    }

    [Fact]
    public async Task WithoutBookmarksOrLinks_NeitherIsWritten()
    {
        using var engine = CreateEngine();
        var book = SyntheticEpub.Write(_dir, links: true);
        await EbookToPdf.ConvertAsync(engine, book, Out("plain.pdf"), new EbookPdfOptions { Bookmarks = false, Links = false }, cancellationToken: Ct);

        using var pdf = engine.Open(Out("plain.pdf"), null);
        Assert.Empty(pdf.GetOutline());
        Assert.Empty(pdf.GetLinks(PageWith(pdf, "the last chapter")));
        Assert.Equal("SalPDF Test Book", pdf.GetMetadata("Title"));
    }

    [Fact]
    public async Task Cancelling_LeavesTheFileThatWasThere()
    {
        using var engine = CreateEngine();
        var book = SyntheticEpub.Write(_dir, chapters: 6);
        File.WriteAllText(Out("old.pdf"), "the old file");
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var progress = new SyncProgress(_ => cancel.Cancel());

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            EbookToPdf.ConvertAsync(engine, book, Out("old.pdf"), new EbookPdfOptions(), progress, cancel.Token));
        Assert.Equal("the old file", File.ReadAllText(Out("old.pdf")));
        Assert.Empty(Directory.GetFiles(_dir, "*.tmp"));
    }

    [Fact]
    public async Task ABookLockedWithDrm_IsRefused()
    {
        using var engine = CreateEngine();
        var book = SyntheticEpub.Write(_dir, drm: true);
        await Assert.ThrowsAsync<NotSupportedException>(() => EbookToPdf.ConvertAsync(engine, book, Out("drm.pdf"), new EbookPdfOptions(), cancellationToken: Ct));
        Assert.False(File.Exists(Out("drm.pdf")));
    }

    [Fact]
    public async Task SavingAnOpenBook_KeepsItsContentsAndLinks_AsLaidOut()
    {
        using var engine = CreateEngine();
        var session = await EditSession.OpenAsync(engine, SyntheticEpub.Write(_dir, links: true), null, new ReflowLayout(300, 400, 11), Ct);
        await session.SaveAsync(Out("saved.pdf"), cancellationToken: Ct);

        using var pdf = engine.Open(Out("saved.pdf"), null);
        Assert.Equal(new PdfSize(300, 400), pdf.GetPageSize(0));
        Assert.Equal(3, pdf.GetOutline().Count);
        Assert.Equal(2, pdf.GetLinks(PageWith(pdf, "the last chapter")).Count);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); }
        catch (IOException) { }
    }

    /// <summary>Reports on the calling thread (Progress&lt;T&gt; posts to the thread pool, too late for the asserts).</summary>
    private sealed class SyncProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }
}
