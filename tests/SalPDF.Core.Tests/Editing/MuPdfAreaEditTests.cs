// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using SalPDF.Core.Editing;
using SalPDF.Core.Viewing;
using SalPDF.Engine;
using SalPDF.Engine.MuPdf;
using Xunit;

namespace SalPDF.Core.Tests.Editing;

/// <summary>
/// Area edits with the real engine: erasing a piece of a page, pasting a copy of it elsewhere, and what stays around.
/// Skipped when the native library is not built (SALPDF_REQUIRE_MUPDF=1 makes that a failure).
/// </summary>
public sealed class MuPdfAreaEditTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("salpdf-mupdf-area-").FullName;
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

    /// <summary>The colour at (<paramref name="x"/>, <paramref name="y"/>) points of a render at 72 DPI.</summary>
    private static PdfColor At(PdfBitmap bitmap, double x, double y)
    {
        var at = (int)y * bitmap.Stride + (int)x * 4;
        return new PdfColor(bitmap.Pixels[at + 2], bitmap.Pixels[at + 1], bitmap.Pixels[at]);
    }

    private static void Near(PdfColor expected, PdfColor actual, int tolerance = 24)
    {
        Assert.True(Math.Abs(expected.R - actual.R) <= tolerance && Math.Abs(expected.G - actual.G) <= tolerance &&
            Math.Abs(expected.B - actual.B) <= tolerance, $"Expected about {expected}, found {actual}.");
    }

    /// <summary>How many pixels in the rectangle (points, 72 DPI render) are dark like text.</summary>
    private static int Dark(PdfBitmap bitmap, int x0, int y0, int x1, int y1)
    {
        var count = 0;
        for (var y = y0; y < y1; y++)
        for (var x = x0; x < x1; x++)
            if (At(bitmap, x, y).G < 100) count++;
        return count;
    }

    private static string[] Lines(IPdfDocument document, int page) =>
        [.. document.ExtractText(page).Blocks.SelectMany(b => b.Lines).Select(l => l.Text.Trim())];

    [Fact]
    public async Task MovingASignature_ErasesItThereAndPastesItHere_InOneStep()
    {
        using var engine = CreateEngine();
        var red = new PdfColor(200, 30, 30);
        var pdf = new SyntheticPdf();
        pdf.AddPage(400, 300).Text("SIGNED", 40, 80, 20).Rect(40, 90, 60, 30, red).Text("Keep me", 40, 220, 14);
        var session = await EditSession.OpenAsync(engine, pdf.Save(PathFor("in.pdf")), cancellationToken: Ct);
        var signature = new PdfRect(34, 58, 80, 68);

        PdfBitmap piece;
        PdfColor paper;
        await using (var renderer = new PageRenderService(engine))
        {
            var size = await renderer.GetPageSizeAsync(session.Pages[0], Ct);
            var page = await renderer.RenderAsync(session.Pages[0], 150, Ct);
            piece = AreaEditor.Crop(page, size, signature);
            paper = AreaEditor.Surrounding(page, size, signature);
        }
        Near(new PdfColor(255, 255, 255), paper, 0);
        Assert.InRange(piece.Width, signature.Width * 150 / 72 - 1, signature.Width * 150 / 72 + 2);

        session.ApplyAreaEdits(0, [new AreaEdit { Area = signature, Fill = paper }, new AreaEdit { Area = signature with { X = 250 }, Image = piece }]);
        Assert.True(session.HasAreaEdits);
        Assert.Equal(2, session.Pages[0].AreaEdits.Count);
        Assert.True(session.Undo());
        Assert.Empty(session.Pages[0].AreaEdits);
        Assert.True(session.Redo());

        await using (var renderer = new PageRenderService(engine))
        {
            var preview = await renderer.GetTextAsync(session.Pages[0], Ct);
            Assert.DoesNotContain("SIGNED", preview.GetText(), StringComparison.Ordinal);
            Assert.Contains("Keep me", preview.GetText(), StringComparison.Ordinal);
            var shown = await renderer.RenderAsync(session.Pages[0], 72, Ct);
            Near(paper, At(shown, 70, 105));
            Near(red, At(shown, 250 + 36, 105));
        }

        await session.SaveAsync(PathFor("out.pdf"), cancellationToken: Ct);

        using (var saved = engine.Open(PathFor("out.pdf")))
        {
            var lines = Lines(saved, 0);
            Assert.Contains("Keep me", lines);
            Assert.DoesNotContain(lines, l => l.Contains("SIGNED", StringComparison.Ordinal));
            var bitmap = saved.Render(0, 72, Ct);
            Near(paper, At(bitmap, 70, 105));
            Near(red, At(bitmap, 250 + 36, 105));
            Assert.Equal(0, Dark(bitmap, 36, 60, 110, 84));
            Assert.True(Dark(bitmap, 252, 60, 326, 84) > 40, "The pasted copy shows the signature's letters.");
        }
    }

    [Fact]
    public async Task ErasingPartOfAPicture_LeavesTheRestOfItAsItWas()
    {
        using var engine = CreateEngine();
        var pdf = new SyntheticPdf();
        // Big pixels (10 pt): removal takes whole pixels, which the edit must put back outside the area.
        pdf.AddPage(300, 200).Image(40, 40, 200, 100, 20, 10, (_, _) => 128);
        var session = await EditSession.OpenAsync(engine, pdf.Save(PathFor("in.pdf")), cancellationToken: Ct);

        session.ApplyAreaEdits(0, [new AreaEdit { Area = new PdfRect(103, 63, 34, 34), Fill = new PdfColor(255, 255, 255) }]);
        await session.SaveAsync(PathFor("out.pdf"), cancellationToken: Ct);

        using var saved = engine.Open(PathFor("out.pdf"));
        var bitmap = saved.Render(0, 72, Ct);
        Near(new PdfColor(255, 255, 255), At(bitmap, 120, 80));
        Near(new PdfColor(128, 128, 128), At(bitmap, 60, 50));
        Near(new PdfColor(128, 128, 128), At(bitmap, 100, 80));
        Near(new PdfColor(128, 128, 128), At(bitmap, 120, 100));
    }

    [Fact]
    public async Task ErasingPartOfAWord_RemovesItsLettersAndLeavesTheLookOfTheRest()
    {
        using var engine = CreateEngine();
        var pdf = new SyntheticPdf();
        pdf.AddPage(300, 200).Text("Hello world", 40, 80, 20).Text("Next line", 40, 120, 20);
        var session = await EditSession.OpenAsync(engine, pdf.Save(PathFor("in.pdf")), cancellationToken: Ct);
        PdfBitmap before;
        using (var original = engine.Open(PathFor("in.pdf"))) before = original.Render(0, 288, Ct);

        // Most of "world"; the "w" is only touched.
        session.ApplyAreaEdits(0, [new AreaEdit { Area = new PdfRect(100, 60, 80, 26) }]);
        await session.SaveAsync(PathFor("out.pdf"), cancellationToken: Ct);

        using var saved = engine.Open(PathFor("out.pdf"));
        var text = saved.ExtractText(0).GetText();
        Assert.Contains("Hello", text, StringComparison.Ordinal);
        Assert.Contains("Next line", text, StringComparison.Ordinal);
        Assert.DoesNotContain("world", text, StringComparison.Ordinal);
        var after = saved.Render(0, 288, Ct);
        // Left of the area the page looks the same (the touched "w" is drawn back there).
        var differing = new List<string>();
        for (var y = 55 * 4; y < 90 * 4; y++)
        for (var x = 30 * 4; x < 98 * 4; x++)
            if (Math.Abs(At(before, x, y).R - At(after, x, y).R) > 60) differing.Add($"{x},{y}:{At(before, x, y).R}>{At(after, x, y).R}");
        Assert.True(differing.Count < 40, $"{differing.Count} pixels changed outside the area: {string.Join(" ", differing)}");
        for (var x = 110; x < 170; x += 4) Near(new PdfColor(255, 255, 255), At(after, x * 4, 74 * 4));
    }

    [Fact]
    public async Task AreaEdit_OnAPageTurnedInTheEdit_IsRefused()
    {
        using var engine = CreateEngine();
        var pdf = new SyntheticPdf();
        pdf.AddPage(300, 200).Text("Hello", 40, 60, 12);
        var session = await EditSession.OpenAsync(engine, pdf.Save(PathFor("in.pdf")), cancellationToken: Ct);
        session.Rotate(0, clockwise: true);
        Assert.Throws<InvalidOperationException>(() => session.ApplyAreaEdits(0, [new AreaEdit { Area = new PdfRect(40, 50, 30, 12) }]));
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); }
        catch (IOException) { }
    }
}
