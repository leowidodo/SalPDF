// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using SalPDF.Core.Editing;
using SalPDF.Core.Viewing;
using SalPDF.Engine;
using SalPDF.Engine.MuPdf;
using Xunit;

namespace SalPDF.Core.Tests.Editing;

/// <summary>
/// Phase 6 with the real engine: images to PDF, native and scan text edits, OCR. Skipped when the native library is not
/// built (SALPDF_REQUIRE_MUPDF=1 makes that a failure); the OCR test also needs SALPDF_TESSDATA (folder with
/// ind/eng.traineddata), which CI provides.
/// </summary>
public sealed class MuPdfTextEditTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("salpdf-mupdf-text-").FullName;
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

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

    /// <summary>An uncompressed 24-bit BMP: white with a dark bar, at <paramref name="dpi"/>.</summary>
    private string Bmp(string name, int width, int height, int dpi)
    {
        var row = (width * 3 + 3) & ~3;
        var data = new byte[54 + row * height];
        void I32(int at, int v) => BitConverter.TryWriteBytes(data.AsSpan(at, 4), v);
        void I16(int at, short v) => BitConverter.TryWriteBytes(data.AsSpan(at, 2), v);
        data[0] = (byte)'B';
        data[1] = (byte)'M';
        I32(2, data.Length);
        I32(10, 54);
        I32(14, 40);
        I32(18, width);
        I32(22, height);
        I16(26, 1);
        I16(28, 24);
        I32(34, row * height);
        I32(38, (int)Math.Round(dpi / 0.0254));
        I32(42, (int)Math.Round(dpi / 0.0254));
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            var dark = y > height / 3 && y < height / 2;
            data.AsSpan(54 + y * row + x * 3, 3).Fill(dark ? (byte)30 : (byte)255);
        }
        File.WriteAllBytes(PathFor(name), data);
        return PathFor(name);
    }

    private static string[] Lines(IPdfDocument document, int page) =>
        [.. document.ExtractText(page).Blocks.SelectMany(b => b.Lines).Select(l => l.Text.Trim())];

    [Fact]
    public async Task Images_BecomeOnePagePerImage_SizedByTheirResolution()
    {
        using var engine = CreateEngine();
        var sources = new[] { new PdfSource(Bmp("a.bmp", 300, 150, 150)), new PdfSource(Bmp("b.bmp", 200, 400, 100)) };

        await PdfComposer.MergeAsync(engine, sources, PathFor("images.pdf"), cancellationToken: Ct);

        using var document = engine.Open(PathFor("images.pdf"));
        Assert.Equal(2, document.PageCount);
        // 300 px at 150 DPI = 2 in; MuPDF rounds the resolution stored in the file, so allow a few percent.
        Assert.InRange(document.GetPageSize(0).Width, 140, 148);
        Assert.InRange(document.GetPageSize(0).Height, 70, 74);
        Assert.InRange(document.GetPageSize(1).Width, 140, 148);
        Assert.InRange(document.GetPageSize(1).Height, 280, 296);
        Assert.Equal(300, Assert.Single(document.ExtractImages(0)).PixelWidth);
    }

    [Fact]
    public async Task LegacyEditMetadata_IsReadButNotWrittenAgain()
    {
        using var engine = CreateEngine();
        // A page as SalPDF 0.28 saved it: the edit is already in the content, its record in /SalPDFTextEdits (Q12).
        const string json = "[{\\\"OriginalText\\\":\\\"Old\\\",\\\"ReplacementText\\\":\\\"New\\\"}]";
        File.WriteAllText(PathFor("legacy.pdf"), $$"""
            %PDF-1.7
            1 0 obj << /Type /Catalog /Pages 2 0 R >> endobj
            2 0 obj << /Type /Pages /Kids [3 0 R] /Count 1 >> endobj
            3 0 obj << /Type /Page /Parent 2 0 R /MediaBox [0 0 300 200] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >>
              /SalPDFTextEdits ({{json}}) >> endobj
            4 0 obj << /Length 44 >> stream
            BT /F1 14 Tf 40 120 Td (New text) Tj ET
            endstream endobj
            5 0 obj << /Type /Font /Subtype /Type1 /BaseFont /Helvetica >> endobj
            trailer << /Root 1 0 R /Size 6 >>
            %%EOF
            """);
        using (var legacy = engine.Open(PathFor("legacy.pdf")))
            Assert.Contains("ReplacementText", legacy.GetPageDictionaryString(0, "SalPDFTextEdits"), StringComparison.Ordinal);

        var session = await EditSession.OpenAsync(engine, PathFor("legacy.pdf"), cancellationToken: Ct);
        StructuredTextPage text;
        using (var original = engine.Open(PathFor("legacy.pdf"))) text = original.ExtractText(0);
        var run = Assert.IsType<TextRun>(TextRuns.At(text, 50, 75));
        session.ApplyTextEdit(0, run.ToEdit() with { Text = "Newer text" });
        await session.SaveAsync(PathFor("saved.pdf"), cancellationToken: Ct);

        using var saved = engine.Open(PathFor("saved.pdf"));
        Assert.Null(saved.GetPageDictionaryString(0, "SalPDFTextEdits"));
        Assert.Contains("Newer text", saved.ExtractText(0).GetText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task NativeEdit_ReplacesTheRunAndKeepsTheLinesAround()
    {
        using var engine = CreateEngine();
        var pdf = new SyntheticPdf();
        pdf.AddPage(400, 300).Text("First line above", 40, 60, 14).Text("Invoice 2025-001", 40, 76, 14).Text("Line below stays", 40, 92, 14);
        var session = await EditSession.OpenAsync(engine, pdf.Save(PathFor("in.pdf")), cancellationToken: Ct);
        StructuredTextPage text;
        using (var original = engine.Open(PathFor("in.pdf"))) text = original.ExtractText(0);

        var run = Assert.IsType<TextRun>(TextRuns.At(text, 60, 72));
        Assert.Equal("Invoice 2025-001", run.Text);
        Assert.Equal(14, run.FontSize, 0.5);
        Assert.Equal(76, run.Baseline, 0.5);
        session.ApplyTextEdit(0, run.ToEdit() with { Text = "Invoice 2026-042" });
        Assert.True(session.HasTextEdits);

        await using (var renderer = new PageRenderService(engine))
        {
            var preview = await renderer.GetTextAsync(session.Pages[0], Ct);
            Assert.Contains("Invoice 2026-042", preview.GetText(), StringComparison.Ordinal);
            Assert.DoesNotContain("2025-001", preview.GetText(), StringComparison.Ordinal);
        }

        await session.SaveAsync(PathFor("out.pdf"), cancellationToken: Ct);

        using var saved = engine.Open(PathFor("out.pdf"));
        var lines = Lines(saved, 0);
        Assert.Contains("First line above", lines);
        Assert.Contains("Line below stays", lines);
        Assert.Contains("Invoice 2026-042", lines);
        Assert.DoesNotContain(lines, l => l.Contains("2025-001", StringComparison.Ordinal));
        var edited = saved.ExtractText(0).Blocks.SelectMany(b => b.Lines).Single(l => l.Text.Contains("2026", StringComparison.Ordinal));
        Assert.Equal(76, edited.Chars[0].Baseline, 0.5);
        Assert.Equal(40, edited.Chars[0].Bounds.X, 1);
    }

    [Fact]
    public async Task NativeEdit_CanBeUndoneAndChangedAgain()
    {
        using var engine = CreateEngine();
        var pdf = new SyntheticPdf();
        pdf.AddPage(300, 200).Text("Hello", 40, 60, 12);
        var session = await EditSession.OpenAsync(engine, pdf.Save(PathFor("in.pdf")), cancellationToken: Ct);
        TextRun run;
        using (var original = engine.Open(PathFor("in.pdf"))) run = TextRuns.At(original.ExtractText(0), 45, 56)!;

        session.ApplyTextEdit(0, run.ToEdit() with { Text = "Hi" });
        session.ApplyTextEdit(0, session.Pages[0].TextEdits[0] with { Text = "Hey there", Style = TextStyle.Bold, Font = StandardFont.Times }, replace: 0);
        Assert.Single(session.Pages[0].TextEdits);
        Assert.True(session.Undo());
        Assert.Equal("Hi", session.Pages[0].TextEdits[0].Text);
        Assert.True(session.Redo());

        await session.SaveAsync(PathFor("out.pdf"), cancellationToken: Ct);

        using var saved = engine.Open(PathFor("out.pdf"));
        var c = saved.ExtractText(0).Blocks.SelectMany(b => b.Lines).Single().Chars[0];
        Assert.Equal("Hey there", Lines(saved, 0).Single());
        Assert.Contains("Times", c.FontName, StringComparison.Ordinal);
        Assert.True(c.Style.HasFlag(TextStyle.Bold));
    }

    [Fact]
    public async Task TextEdit_OnAPageTurnedInTheEdit_IsRefused()
    {
        using var engine = CreateEngine();
        var pdf = new SyntheticPdf();
        pdf.AddPage(300, 200).Text("Hello", 40, 60, 12);
        var session = await EditSession.OpenAsync(engine, pdf.Save(PathFor("in.pdf")), cancellationToken: Ct);
        session.Rotate(0, clockwise: true);
        var edit = new TextEdit { Area = new PdfRect(40, 50, 30, 12), OriginalText = "Hello", Text = "Bye", Baseline = 60 };
        Assert.Throws<InvalidOperationException>(() => session.ApplyTextEdit(0, edit));
    }

    [Fact]
    public async Task ScanEdit_IsBakedIntoANewImage()
    {
        using var engine = CreateEngine();
        await PdfComposer.MergeAsync(engine, [new PdfSource(Bmp("scan.bmp", 600, 300, 150))], PathFor("scan.pdf"), cancellationToken: Ct);
        var session = await EditSession.OpenAsync(engine, PathFor("scan.pdf"), cancellationToken: Ct);
        await using (var renderer = new PageRenderService(engine))
            Assert.True(await renderer.IsScannedAsync(session.Pages[0], Ct));
        var edit = new TextEdit
        {
            Area = new PdfRect(20, 50, 150, 25), OriginalText = "(bar)", Text = "Replaced", Baseline = 68, FontSize = 16,
            IsScan = true, Background = new PdfColor(255, 255, 255),
        };
        session.ApplyTextEdit(0, edit);

        await session.SaveAsync(PathFor("out.pdf"), cancellationToken: Ct);

        using var saved = engine.Open(PathFor("out.pdf"));
        Assert.Empty(saved.ExtractText(0).GetText().Trim()); // only pixels: the scan stays a scan
        var image = Assert.Single(saved.ExtractImages(0));
        Assert.True(image.PixelWidth >= 1200);
        Assert.InRange(saved.GetPageSize(0).Width, 280, 296); // 600 px at 150 DPI
    }

    [Fact]
    public void StyledText_UsesTheStandardFaces()
    {
        using var engine = CreateEngine();
        using var document = engine.CreateEmpty();
        Assert.Equal(22.78, document.MeasureText("Hello", 10, StandardFont.Helvetica, TextStyle.None), 1);
        Assert.Equal(22.22, document.MeasureText("Hello", 10, StandardFont.Times, TextStyle.None), 1); // H .722 e .444 l .278 l .278 o .5
        Assert.Equal(30, document.MeasureText("Hello", 10, StandardFont.Courier, TextStyle.Bold), 1);   // 5 × .6
    }

    [Fact]
    public async Task Ocr_ReadsTheWordsOfAScan()
    {
        var data = Environment.GetEnvironmentVariable("SALPDF_TESSDATA");
        if (string.IsNullOrEmpty(data) || !File.Exists(Path.Combine(data, "eng.traineddata")))
            Assert.Skip("SALPDF_TESSDATA does not point to Tesseract language files.");
        using var engine = CreateEngine();
        // Text rendered to an image-only page (flattened), then read back.
        var pdf = new SyntheticPdf();
        pdf.AddPage(400, 200).Text("Surat Keterangan Kerja", 30, 80, 24);
        var session = await EditSession.OpenAsync(engine, pdf.Save(PathFor("text.pdf")), cancellationToken: Ct);
        session.ApplyWatermark([0], new TextWatermark(".") { Opacity = 0.01 });
        await session.SaveAsync(PathFor("scan.pdf"), cancellationToken: Ct);

        using var scan = engine.Open(PathFor("scan.pdf"));
        Assert.Empty(scan.ExtractText(0).GetText().Trim());
        var text = scan.RecognizeText(0, new OcrOptions(data), Ct);

        Assert.Contains("Keterangan", text.GetText(), StringComparison.Ordinal);
        var run = Assert.IsType<TextRun>(TextRuns.At(text, 150, 72, tolerance: 6));
        Assert.Contains("Keterangan", run.Text, StringComparison.Ordinal);
        Assert.InRange(run.Bounds.Y, 45, 75); // baseline 80, 24 pt
        Assert.InRange(run.FontSize, 14, 34);
    }

    [Fact]
    public void Ocr_CanBeCancelled()
    {
        using var engine = CreateEngine();
        var pdf = new SyntheticPdf();
        pdf.AddPage(300, 200).Text("Hello", 40, 60, 12);
        using var document = engine.Open(pdf.Save(PathFor("in.pdf")));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => document.RecognizeText(0, new OcrOptions(_dir), cancelled.Token));
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); }
        catch (IOException) { }
    }
}
