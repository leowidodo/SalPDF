// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using DocumentFormat.OpenXml.Packaging;
using SalPDF.Core;
using SalPDF.Core.Editing;
using SalPDF.Engine.MuPdf;
using Xunit;
using W = DocumentFormat.OpenXml.Wordprocessing;

namespace SalPDF.Conversion.Tests;

/// <summary>The product conversion on documents of the public corpus (self-made, CC0), with the real engine.</summary>
public sealed class PdfConverterTests : IDisposable
{
    private readonly string _temp = Directory.CreateTempSubdirectory("salpdf-conv-").FullName;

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

    private static string Corpus(string id)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var path = Path.Combine(dir.FullName, "tests", "corpus", id, "source.pdf");
            if (File.Exists(path)) return path;
        }
        throw new FileNotFoundException($"Corpus document {id} not found.");
    }

    private static Task<IReadOnlyList<PageReference>> PagesAsync(MuPdfEngine engine, string id) =>
        PdfComposer.ReadPagesAsync(engine, new PdfSource(Corpus(id)), TestContext.Current.CancellationToken);

    [Fact]
    public async Task Word_HasTextAndTables_AndReportsProgress()
    {
        using var engine = Engine();
        var pages = await PagesAsync(engine, "table/table-01");
        var output = Path.Combine(_temp, "out.docx");
        var reports = new List<double>();
        await PdfConverter.ConvertAsync(engine, pages, OfficeFormat.Word, output, progress: new Collect(reports),
            cancellationToken: TestContext.Current.CancellationToken);

        using (var document = WordprocessingDocument.Open(output, false))
        {
            var body = document.MainDocumentPart!.Document!.Body!;
            Assert.NotEmpty(body.Descendants<W.Table>());
            Assert.False(string.IsNullOrWhiteSpace(body.InnerText));
        }
        Assert.Equal(1, reports[^1]);
        Assert.Equal(reports.Order(), reports); // never goes back
        Assert.Empty(Directory.EnumerateFiles(_temp, "*.tmp"));
    }

    [Fact]
    public async Task PowerPointAndExcel_FollowThePagesOfTheEdit()
    {
        using var engine = Engine();
        var page = (await PagesAsync(engine, "letter/letter-01"))[0];
        IReadOnlyList<PageReference> pages = [page, page.RotateClockwise() with { Id = Guid.NewGuid() }];
        var ct = TestContext.Current.CancellationToken;

        var pptx = Path.Combine(_temp, "out.pptx");
        await PdfConverter.ConvertAsync(engine, pages, OfficeFormat.PowerPoint, pptx, cancellationToken: ct);
        using (var presentation = PresentationDocument.Open(pptx, false))
            Assert.Equal(2, presentation.PresentationPart!.SlideParts.Count());

        var perPage = Path.Combine(_temp, "pages.xlsx");
        await PdfConverter.ConvertAsync(engine, pages, OfficeFormat.Excel, perPage, cancellationToken: ct);
        using (var workbook = SpreadsheetDocument.Open(perPage, false))
            Assert.Equal(2, workbook.WorkbookPart!.WorksheetParts.Count());

        var single = Path.Combine(_temp, "single.xlsx");
        await PdfConverter.ConvertAsync(engine, pages, OfficeFormat.Excel, single, ExcelLayout.SingleWorksheet, cancellationToken: ct);
        using (var workbook = SpreadsheetDocument.Open(single, false))
            Assert.Single(workbook.WorkbookPart!.WorksheetParts);
    }

    [Fact]
    public async Task Images_OnePngPerPage_RotationApplied()
    {
        using var engine = Engine();
        var page = (await PagesAsync(engine, "report/report-01"))[0];
        var files = await PdfConverter.ConvertToImagesAsync(engine, [page, page.RotateClockwise() with { Id = Guid.NewGuid() }], _temp, "report",
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal([Path.Combine(_temp, "report-page-001.png"), Path.Combine(_temp, "report-page-002.png")], files);
        var (w1, h1) = PngSize(files[0]);
        var (w2, h2) = PngSize(files[1]);
        Assert.Equal(3000, w1);
        Assert.True(h1 > w1);
        Assert.True(w2 > h2, "the rotated page is landscape");
    }

    [Fact]
    public async Task Cancelled_LeavesNoOutput()
    {
        using var engine = Engine();
        var pages = await PagesAsync(engine, "invoice/invoice-01");
        var output = Path.Combine(_temp, "cancelled.docx");
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => PdfConverter.ConvertAsync(engine, pages, OfficeFormat.Word, output, cancellationToken: cts.Token));
        Assert.Empty(Directory.EnumerateFileSystemEntries(_temp));
    }

    [Fact]
    public void Toolchain_NamesTheLibraries()
    {
        Assert.StartsWith("exact-0.28; openxml ", PdfConverter.Toolchain, StringComparison.Ordinal);
        Assert.Contains("pdfpig ", PdfConverter.Toolchain, StringComparison.Ordinal);
        Assert.Contains("pdfsharp ", PdfConverter.Toolchain, StringComparison.Ordinal);
        Assert.EndsWith($"; rules {ConversionRules.Version}", PdfConverter.Toolchain, StringComparison.Ordinal);
    }

    private static (int Width, int Height) PngSize(string path)
    {
        var header = File.ReadAllBytes(path).AsSpan(16, 8);
        return (System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(header), System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(header[4..]));
    }

    private sealed class Collect(List<double> values) : IProgress<double>
    {
        public void Report(double value)
        {
            lock (values) values.Add(value);
        }
    }
}
