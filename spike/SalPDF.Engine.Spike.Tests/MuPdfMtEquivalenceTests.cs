// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using SalPDF.Engine.MuPdf;
using Xunit;

namespace SalPDF.Engine.Spike.Tests;

/// <summary>
/// SPIKE-001 experiment: the per-document-context shim (mupdf-mt) must produce the same pixels and the same
/// structured text as the SWIG adapter, otherwise its benchmark numbers are not comparable.
/// </summary>
public sealed class MuPdfMtEquivalenceTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("salpdf-mt-").FullName;

    private static void RequireBoth()
    {
        // CI does not build the shim yet, so it has its own switch.
        var required = Environment.GetEnvironmentVariable("SALPDF_REQUIRE_MUPDF_SHIM") == "1";
        var available = MuPdfNative.IsAvailable && MuPdfMtEngine.IsAvailable;
        Assert.False(required && !available, "MuPDF or salpdf_mupdf shim missing.");
        Assert.SkipUnless(available, "MuPDF build or salpdf_mupdf shim not present.");
    }

    private string Sample()
    {
        var pdf = new SyntheticPdf();
        pdf.AddPage(400, 300).Text("Hello SalPDF", 50, 100, 12).Text("Bold Heading", 50, 60, 18, bold: true, color: new PdfColor(200, 0, 0))
            .Rect(10, 150, 80, 40, new PdfColor(0, 128, 0)).Annotation(200, 150, 50, 50).Image(300, 200, 60, 40, 16, 8);
        pdf.AddPage(300, 400).Text("Second page", 40, 60, 20);
        return pdf.Save(Path.Combine(_dir, "sample.pdf"));
    }

    [Fact]
    public void Render_MatchesSwigAdapter()
    {
        RequireBoth();
        var path = Sample();
        using var swig = new MuPdfEngine();
        using var mt = new MuPdfMtEngine();
        using var a = swig.Open(path);
        using var b = mt.Open(path);
        Assert.Equal(a.PageCount, b.PageCount);
        for (var page = 0; page < a.PageCount; page++)
        {
            var x = a.Render(page, 96);
            var y = b.Render(page, 96);
            Assert.Equal((x.Width, x.Height), (y.Width, y.Height));
            var maxDiff = 0;
            for (var i = 0; i < x.Pixels.Length; i++) maxDiff = Math.Max(maxDiff, Math.Abs(x.Pixels[i] - y.Pixels[i]));
            Assert.True(maxDiff <= 2, $"Page {page}: max channel difference {maxDiff}.");
        }
    }

    [Fact]
    public void Text_MatchesSwigAdapter()
    {
        RequireBoth();
        var path = Sample();
        using var swig = new MuPdfEngine();
        using var mt = new MuPdfMtEngine();
        using var a = swig.Open(path);
        using var b = mt.Open(path);
        for (var page = 0; page < a.PageCount; page++)
        {
            var x = a.ExtractText(page);
            var y = b.ExtractText(page);
            Assert.Equal(x.GetText(), y.GetText());
            var xc = x.Blocks.SelectMany(bl => bl.Lines).SelectMany(l => l.Chars).ToList();
            var yc = y.Blocks.SelectMany(bl => bl.Lines).SelectMany(l => l.Chars).ToList();
            Assert.Equal(xc, yc); // record equality: text, bounds, font, size, style, colour
        }
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
