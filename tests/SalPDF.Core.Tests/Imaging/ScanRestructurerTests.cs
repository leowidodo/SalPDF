// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using SalPDF.Core.Editing;
using SalPDF.Core.Restructuring;
using SalPDF.Engine;
using SalPDF.Engine.MuPdf;
using Xunit;

namespace SalPDF.Core.Tests.Imaging;

/// <summary>
/// "Rebuild scan" with the real engine. The tests that read a scan need SALPDF_TESSDATA (folder with ind/eng.traineddata),
/// which CI provides.
/// </summary>
public sealed class ScanRestructurerTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("salpdf-rebuild-test-").FullName;
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string PathFor(string name) => Path.Combine(_dir, name);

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

    private static OcrOptions Ocr()
    {
        var data = Environment.GetEnvironmentVariable("SALPDF_TESSDATA");
        if (string.IsNullOrEmpty(data) || !File.Exists(Path.Combine(data, "eng.traineddata")))
            Assert.Skip("SALPDF_TESSDATA does not point to Tesseract language files.");
        return new OcrOptions(data);
    }

    /// <summary>A letter with a title, a dark table header, ruled lines and a signature, as only a picture of itself.</summary>
    private void AddScan(MuPdfEngine engine, SyntheticPdf target, string title)
    {
        var typed = new SyntheticPdf();
        var page = typed.AddPage().Text(title, 60, 90, 24, bold: true)
            .Text("The delivery arrived on Monday morning and was complete.", 60, 130, 12)
            .Text("Please send the remaining documents to our office.", 60, 148, 12)
            .Rect(60, 180, 400, 24, new PdfColor(30, 60, 120))
            .Text("Description", 68, 196, 12, bold: true, color: new PdfColor(255, 255, 255))
            .Text("Amount", 380, 196, 12, bold: true, color: new PdfColor(255, 255, 255))
            .Text("Office chair", 68, 222, 12).Text("1250", 380, 222, 12);
        foreach (var y in (double[])[204, 230]) page.Line(60, y, 460, y);
        foreach (var x in (double[])[60, 360, 460]) page.Line(x, 204, x, 230);
        using var document = engine.Open(typed.Save(PathFor($"typed-{Guid.NewGuid():N}.pdf")));
        var bitmap = document.Render(0, 200, Ct);
        target.AddPage().Image(0, 0, 595, 842, bitmap.Width, bitmap.Height, (x, y) =>
        {
            // A pen stroke below the table: letters cannot look like this.
            var (px, py) = (x * 72 / 200.0, y * 72 / 200.0);
            if (px is > 320 and < 440 && Math.Abs(py - (330 + 22 * Math.Sin(px / 9) * Math.Cos(px / 23))) < 1.6) return 25;
            var p = y * bitmap.Stride + x * 4;
            return (byte)((bitmap.Pixels[p] * 29 + bitmap.Pixels[p + 1] * 150 + bitmap.Pixels[p + 2] * 77) >> 8);
        });
    }

    private async Task<IReadOnlyList<PageReference>> PagesAsync(MuPdfEngine engine, SyntheticPdf pdf) =>
        await PdfComposer.ReadPagesAsync(engine, new PdfSource(pdf.Save(PathFor("in.pdf"))), Ct);

    [Fact]
    public void Writer_SetsTextInTheStandardFonts_AsWideAsTheScan()
    {
        using var engine = CreateEngine();
        var atlas = FontAtlas.Get(engine);
        var page = new NativePage(new PdfSize(300, 200),
            [new NativeFill(new PdfRect(10, 10, 100, 20), new PdfColor(200, 30, 30))],
            [new NativePicture(new PdfRect(200, 100, 40, 20), new PdfBitmap(2, 1, 8, [0, 0, 255, 255, 255, 0, 0, 255]))],
            [new NativeRule(10, 80, 290, 80, 1, PdfColor.Black)],
            [
                new NativeText([new NativeWord(20, "Café"), new NativeWord(120, "(50\u00A0€)")], 60, 14, StandardFont.Times, TextStyle.Bold, PdfColor.Black),
                new NativeText([new NativeWord(20, "wider")], 120, 10, StandardFont.Helvetica, TextStyle.Italic, PdfColor.Black, Spacing: 0.5),
            ]);
        var path = PathFor("page.pdf");
        using (var file = File.Create(path)) NativePageWriter.Write([page], atlas, file);

        using var document = engine.Open(path);
        Assert.Equal(1, document.PageCount);
        var lines = document.ExtractText(0);
        var text = lines.GetText();
        Assert.Contains("Café", text, StringComparison.Ordinal);
        Assert.Contains("€)", text, StringComparison.Ordinal);
        var bold = Assert.IsType<TextRun>(TextRuns.At(lines, 30, 56, tolerance: 4));
        Assert.Equal(14, bold.FontSize, 0.05);
        Assert.Equal(20, bold.Bounds.X, 1.0);
        var chars = lines.Blocks.SelectMany(b => b.Lines).SelectMany(l => l.Chars).ToList();
        Assert.Contains(chars, c => c.Text == "(" && Math.Abs(c.Bounds.X - 120) < 1);
        var wide = lines.Blocks.SelectMany(b => b.Lines).Single(l => l.Text.Contains("wider", StringComparison.Ordinal));
        Assert.Equal(document.MeasureText("wider", 10, StandardFont.Helvetica, TextStyle.Italic) + 4 * 0.5, wide.Chars[^1].Bounds.Right - 20, 1.0);
        Assert.Single(document.ExtractImages(0));
        Assert.InRange(Luma(document.Render(0, 72, Ct), 50, 20), 60, 100);
    }

    [Fact]
    public async Task Restructure_MakesTextLinesAreasAndPictures_WhereTheScanHasThem()
    {
        using var engine = CreateEngine();
        var ocr = Ocr();
        var pdf = new SyntheticPdf();
        AddScan(engine, pdf, "Delivery Report");
        pdf.AddPage(842, 595).Text("Typed page", 60, 80, 24);
        AddScan(engine, pdf, "Second Report");
        var pages = await PagesAsync(engine, pdf);
        var destination = PathFor("out.pdf");
        var reports = new List<double>();

        var done = await ScanRestructurer.RestructureAsync(engine, pages, [0, 1], new ScanRestructureOptions(ocr), destination,
            new SyncProgress(reports.Add), Ct);

        Assert.Equal(new ScanRestructureResult(1, 1), done); // the typed page has nothing to rebuild
        using var result = engine.Open(destination);
        Assert.Equal(3, result.PageCount);
        Assert.Equal(595, result.GetPageSize(0).Width, 0.5);
        Assert.Equal(842, result.GetPageSize(0).Height, 0.5);
        var text = result.ExtractText(0);
        foreach (var expected in (string[])["Delivery Report", "The delivery arrived on Monday morning and was complete.", "Description", "Amount", "Office chair", "1250"])
            Assert.Contains(expected, text.GetText(), StringComparison.Ordinal);
        var title = Assert.IsType<TextRun>(TextRuns.At(text, 100, 84, tolerance: 4));
        Assert.Equal(24, title.FontSize, 1.5);
        Assert.Equal(60, title.Bounds.X, 2.0);

        // The signature is a picture of its own; nothing covers the page any more.
        var picture = Assert.Single(result.ExtractImages(0));
        Assert.InRange(picture.Bounds.X, 312, 324);
        Assert.InRange(picture.Bounds.Width, 110, 135);

        // The table keeps its dark header and its lines.
        var shown = result.Render(0, 72, Ct);
        Assert.True(Luma(shown, 300, 192) < 110);
        Assert.True(Darkest(shown, 200, 227, 200, 233) < 140);
        Assert.True(Darkest(shown, 357, 215, 363, 215) < 140);
        Assert.Equal(255, Luma(shown, 300, 600));

        Assert.Contains("Typed page", result.ExtractText(1).GetText(), StringComparison.Ordinal);
        Assert.Equal("", result.ExtractText(2).GetText().Trim()); // not chosen: still a scan
        Assert.Single(result.ExtractImages(2));
        Assert.Equal(1.0, reports[^1]);
        Assert.Equal(reports.Order(), reports);
        Assert.True(new FileInfo(destination).Length > 0);
        Assert.Empty(Directory.GetFiles(_dir, ".*"));
    }

    [Fact]
    public async Task Restructure_CanLeaveOutPictures_AndSaveOnlyTheChosenPages()
    {
        using var engine = CreateEngine();
        var ocr = Ocr();
        var pdf = new SyntheticPdf();
        pdf.AddPage(842, 595).Text("Typed page", 60, 80, 24);
        AddScan(engine, pdf, "Delivery Report");
        var pages = await PagesAsync(engine, pdf);

        var done = await ScanRestructurer.RestructureAsync(engine, pages, [1], new ScanRestructureOptions(ocr, KeepPictures: false, OnlyChosenPages: true),
            PathFor("out.pdf"), null, Ct);

        Assert.Equal(new ScanRestructureResult(1, 0), done);
        using var result = engine.Open(PathFor("out.pdf"));
        Assert.Equal(1, result.PageCount);
        Assert.Contains("Delivery Report", result.ExtractText(0).GetText(), StringComparison.Ordinal);
        Assert.Empty(result.ExtractImages(0));
    }

    [Fact]
    public async Task Preview_ShowsBothPages_AndNothingForAPageThatStays()
    {
        using var engine = CreateEngine();
        var options = new ScanRestructureOptions(Ocr());
        var pdf = new SyntheticPdf();
        AddScan(engine, pdf, "Delivery Report");
        pdf.AddPage().Text("Typed page", 60, 80, 24);
        pdf.AddPage().Image(0, 0, 595, 842, 600, 850, (_, _) => 240); // an empty sheet
        var pages = await PagesAsync(engine, pdf);

        var scan = await ScanRestructurer.PreviewAsync(engine, pages[0], options, 72, Ct);
        Assert.NotNull(scan.After);
        Assert.Equal(scan.Before.Width, scan.After.Width, 1.0);
        Assert.Null((await ScanRestructurer.PreviewAsync(engine, pages[1], options, 72, Ct)).After);
        Assert.Null((await ScanRestructurer.PreviewAsync(engine, pages[2], options, 72, Ct)).After);
    }

    [Fact]
    public async Task Restructure_RejectsBadArguments_AndACancelledRunLeavesNoFile()
    {
        using var engine = CreateEngine();
        var options = new ScanRestructureOptions(new OcrOptions(_dir));
        var pdf = new SyntheticPdf();
        pdf.AddPage().Text("x", 10, 10, 10);
        var pages = await PagesAsync(engine, pdf);
        var destination = PathFor("out.pdf");
        await Assert.ThrowsAsync<ArgumentException>(() => ScanRestructurer.RestructureAsync(engine, pages, [], options, destination, null, Ct));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => ScanRestructurer.RestructureAsync(engine, pages, [1], options, destination, null, Ct));
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ScanRestructurer.RestructureAsync(engine, pages, [0], options, destination, null, cancelled.Token));
        Assert.False(File.Exists(destination));
    }

    [Fact]
    public void IsScan_IsAPageWithoutText_OrCoveredByAPicture()
    {
        using var engine = CreateEngine();
        var pdf = new SyntheticPdf();
        pdf.AddPage().Text("Typed page", 60, 80, 24).Image(60, 120, 200, 150, 80, 60);
        pdf.AddPage().Image(0, 0, 595, 842, 60, 85).Text("hidden text layer", 60, 80, 12);
        pdf.AddPage();
        using var document = engine.Open(pdf.Save(PathFor("in.pdf")));
        Assert.False(ScanRestructurer.IsScan(document, 0));
        Assert.True(ScanRestructurer.IsScan(document, 1));
        Assert.True(ScanRestructurer.IsScan(document, 2));
    }

    private static int Luma(PdfBitmap page, int x, int y)
    {
        var p = y * page.Stride + x * 4;
        return (page.Pixels[p] * 29 + page.Pixels[p + 1] * 150 + page.Pixels[p + 2] * 77) >> 8;
    }

    private static int Darkest(PdfBitmap page, int left, int top, int right, int bottom)
    {
        var darkest = 255;
        for (var y = top; y <= bottom; y++)
            for (var x = left; x <= right; x++)
                darkest = Math.Min(darkest, Luma(page, x, y));
        return darkest;
    }

    private sealed class SyncProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }
}
