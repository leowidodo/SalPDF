// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Security.Cryptography;
using Xunit;

namespace SalPDF.Engine.Spike.Tests;

/// <summary>
/// SPIKE-001 gate 3 (core features F1-F13). Every engine adapter runs this same suite.
/// A capability the engine does not claim is reported as Skipped (not Passed) so the gap is visible.
/// </summary>
public abstract class PdfEngineContractTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("salpdf-spike-").FullName;

    protected abstract IPdfEngine CreateEngine();

    private string PathFor(string name) => Path.Combine(_dir, name);

    private static SyntheticPdf ThreePages()
    {
        var pdf = new SyntheticPdf();
        for (var i = 1; i <= 3; i++) pdf.AddPage(300, 400).Text($"Page {i}", 40, 60, 20);
        return pdf;
    }

    private static string FirstLine(IPdfDocument doc, int page) =>
        doc.ExtractText(page).Blocks.SelectMany(b => b.Lines).Select(l => l.Text.Trim()).First(t => t.Length > 0);

    private static void RequireCapability(IPdfEngine engine, PdfEngineCapabilities capability) =>
        Assert.SkipUnless(engine.Capabilities.HasFlag(capability), $"{engine.Name} does not support {capability}.");

    // F1 -----------------------------------------------------------------------------------------
    [Fact]
    public void F1_Encrypted_Aes256_RequiresCorrectPassword()
    {
        using var engine = CreateEngine();
        RequireCapability(engine, PdfEngineCapabilities.Encryption);
        var source = ThreePages().Save(PathFor("plain.pdf"));
        var encrypted = PathFor("aes.pdf");
        using (var doc = engine.Open(source))
            doc.Save(encrypted, new PdfSaveOptions { Encryption = new PdfEncryption("user-pass-123", "owner-pass-456", PdfPermissions.Print) });

        Assert.Throws<PdfPasswordException>(() => engine.Open(encrypted).Dispose());
        Assert.Throws<PdfPasswordException>(() => engine.Open(encrypted, "wrong").Dispose());
        using var opened = engine.Open(encrypted, "user-pass-123");
        Assert.True(opened.IsEncrypted);
        Assert.Equal(3, opened.PageCount);
        Assert.Equal("Page 2", FirstLine(opened, 1));
        using var owner = engine.Open(encrypted, "owner-pass-456");
        Assert.Equal(3, owner.PageCount);
    }

    // F2 -----------------------------------------------------------------------------------------
    [Fact]
    public void F2_BrokenXref_IsRepaired()
    {
        using var engine = CreateEngine();
        var pdf = ThreePages();
        pdf.BreakXref = true;
        using var doc = engine.Open(pdf.Save(PathFor("broken.pdf")));
        Assert.Equal(3, doc.PageCount);
        Assert.Equal("Page 3", FirstLine(doc, 2));
    }

    // F3 -----------------------------------------------------------------------------------------
    [Fact]
    public void F3_Render_ProducesExpectedPixelsIncludingAnnotations()
    {
        using var engine = CreateEngine();
        var pdf = new SyntheticPdf();
        pdf.AddPage(200, 100).Rect(10, 10, 50, 50, new PdfColor(255, 0, 0)).Annotation(120, 10, 50, 50);
        using var doc = engine.Open(pdf.Save(PathFor("render.pdf")));

        var bitmap = doc.Render(0, 144);
        Assert.Equal(400, bitmap.Width);
        Assert.Equal(200, bitmap.Height);
        AssertPixel(bitmap, 70, 70, r: 255, g: 0, b: 0);    // red rectangle
        AssertPixel(bitmap, 290, 70, r: 0, g: 0, b: 255);   // annotation appearance
        AssertPixel(bitmap, 390, 190, r: 255, g: 255, b: 255); // white background

        var again = doc.Render(0, 144);
        Assert.Equal(SHA256.HashData(bitmap.Pixels), SHA256.HashData(again.Pixels)); // deterministic
    }

    private static void AssertPixel(PdfBitmap bitmap, int x, int y, int r, int g, int b)
    {
        var i = y * bitmap.Stride + x * 4;
        var (pb, pg, pr) = (bitmap.Pixels[i], bitmap.Pixels[i + 1], bitmap.Pixels[i + 2]);
        Assert.True(Math.Abs(pr - r) <= 8 && Math.Abs(pg - g) <= 8 && Math.Abs(pb - b) <= 8,
            $"Pixel ({x},{y}) expected rgb({r},{g},{b}) but was rgb({pr},{pg},{pb}).");
    }

    // F4 -----------------------------------------------------------------------------------------
    [Fact]
    public void F4_StructuredText_HasTextPositionFontAndStyle()
    {
        using var engine = CreateEngine();
        var pdf = new SyntheticPdf();
        pdf.AddPage(400, 300)
            .Text("Hello SalPDF", 50, 100, 12)
            .Text("Bold Heading", 50, 60, 18, bold: true, color: new PdfColor(200, 0, 0));
        using var doc = engine.Open(pdf.Save(PathFor("text.pdf")));
        var page = doc.ExtractText(0);
        var lines = page.Blocks.SelectMany(b => b.Lines).ToList();

        var body = Assert.Single(lines, l => l.Text.Trim() == "Hello SalPDF");
        var first = body.Chars[0];
        Assert.InRange(first.Bounds.X, 49, 51);
        Assert.InRange(first.FontSize, 11.5, 12.5);
        // Line box sits above the baseline. Engines differ in what "top" means (PDFium: glyph boxes,
        // MuPDF: font ascender = 1.075 em for Helvetica/Nimbus), so allow up to 1.2 em.
        Assert.InRange(body.Bounds.Y, 100 - 12 * 1.2, 100);
        Assert.InRange(body.Bounds.Bottom, 99, 104);            // descender just below the baseline
        Assert.Contains("Helvetica", first.FontName, StringComparison.OrdinalIgnoreCase);

        var heading = Assert.Single(lines, l => l.Text.Trim() == "Bold Heading");
        Assert.True(heading.Chars[0].Style.HasFlag(TextStyle.Bold), "Bold flag missing.");
        Assert.InRange(heading.Chars[0].FontSize, 17.5, 18.5);
        Assert.InRange(heading.Chars[0].Color.R, 190, 210);
    }

    // F5 -----------------------------------------------------------------------------------------
    [Fact]
    public void F5_ImagesAndRuleLines_AreExtracted()
    {
        using var engine = CreateEngine();
        RequireCapability(engine, PdfEngineCapabilities.ImageAndPathExtraction);
        var pdf = new SyntheticPdf();
        pdf.AddPage(400, 400).Image(100, 50, 200, 100, 64, 32)
            .Line(50, 200, 350, 200).Line(50, 250, 350, 250).Line(50, 200, 50, 250).Line(350, 200, 350, 250);
        using var doc = engine.Open(pdf.Save(PathFor("images.pdf")));

        var image = Assert.Single(doc.ExtractImages(0));
        Assert.Equal(64, image.PixelWidth);
        Assert.Equal(32, image.PixelHeight);
        Assert.InRange(image.Bounds.X, 99, 101);
        Assert.InRange(image.Bounds.Y, 49, 51);
        Assert.InRange(image.Bounds.Width, 199, 201);

        var lines = doc.ExtractLines(0);
        Assert.Equal(2, lines.Count(l => Math.Abs(l.Y1 - l.Y2) < 0.5 && Math.Abs(l.X2 - l.X1) > 290));
        Assert.Equal(2, lines.Count(l => Math.Abs(l.X1 - l.X2) < 0.5 && Math.Abs(l.Y2 - l.Y1) > 45));
    }

    // F6 -----------------------------------------------------------------------------------------
    [Fact]
    public void F6_PageOperations_SurviveSaveAndReopen()
    {
        using var engine = CreateEngine();
        RequireCapability(engine, PdfEngineCapabilities.PageEditing);
        var other = new SyntheticPdf();
        other.AddPage(300, 400).Text("Inserted", 40, 60, 20);
        var output = PathFor("edited.pdf");
        using (var doc = engine.Open(ThreePages().Save(PathFor("three.pdf"))))
        using (var source = engine.Open(other.Save(PathFor("other.pdf"))))
        {
            doc.SetPageRotation(0, 90);   // [1r, 2, 3]
            doc.DeletePage(1);            // [1r, 3]
            doc.MovePage(1, 0);           // [3, 1r]
            doc.InsertPageFrom(source, 0, 1); // [3, Inserted, 1r]
            doc.Save(output, new PdfSaveOptions());
        }

        using var reopened = engine.Open(output);
        Assert.Equal(3, reopened.PageCount);
        Assert.Equal("Page 3", FirstLine(reopened, 0));
        Assert.Equal("Inserted", FirstLine(reopened, 1));
        Assert.Equal("Page 1", FirstLine(reopened, 2));
        Assert.Equal(90, reopened.GetPageRotation(2));
        Assert.Equal(0, reopened.GetPageRotation(0));
    }

    [Fact]
    public void F6_MergeAndSplit()
    {
        using var engine = CreateEngine();
        RequireCapability(engine, PdfEngineCapabilities.PageEditing);
        var a = ThreePages().Save(PathFor("a.pdf"));
        var b = ThreePages().Save(PathFor("b.pdf"));
        var merged = PathFor("merged.pdf");
        using (var target = engine.CreateEmpty())
        {
            foreach (var path in new[] { a, b })
            {
                using var src = engine.Open(path);
                for (var i = 0; i < src.PageCount; i++) target.InsertPageFrom(src, i, target.PageCount);
            }
            target.Save(merged, new PdfSaveOptions());
        }
        using var result = engine.Open(merged);
        Assert.Equal(6, result.PageCount);
        Assert.Equal("Page 1", FirstLine(result, 3));

        var split = PathFor("split.pdf");
        using (var part = engine.CreateEmpty())
        {
            part.InsertPageFrom(result, 4, 0);
            part.Save(split, new PdfSaveOptions());
        }
        using var single = engine.Open(split);
        Assert.Equal(1, single.PageCount);
        Assert.Equal("Page 2", FirstLine(single, 0));
    }

    // F7 -----------------------------------------------------------------------------------------
    [Fact]
    public void F7_SaveWithCompression_DoesNotGrowFile()
    {
        using var engine = CreateEngine();
        var pdf = new SyntheticPdf();
        for (var i = 0; i < 20; i++)
        {
            var page = pdf.AddPage();
            for (var line = 0; line < 40; line++) page.Text($"Line {line} of page {i} with some repeated text text text", 40, 60 + line * 18, 10);
        }
        var source = pdf.Save(PathFor("uncompressed.pdf"));
        var output = PathFor("compressed.pdf");
        using (var doc = engine.Open(source)) doc.Save(output, new PdfSaveOptions { Compress = true, GarbageCollect = true });
        Assert.True(new FileInfo(output).Length <= new FileInfo(source).Length,
            $"Saved {new FileInfo(output).Length} bytes > source {new FileInfo(source).Length} bytes.");
        using var reopened = engine.Open(output);
        Assert.Equal(20, reopened.PageCount);
    }

    // F8 is covered by F1 (AES-256 with permissions). Permission read-back is verified in the ADR manually.

    // F9 -----------------------------------------------------------------------------------------
    [Fact]
    public void F9_AddText_IsExtractableAfterSave()
    {
        using var engine = CreateEngine();
        RequireCapability(engine, PdfEngineCapabilities.ContentInsertion);
        var output = PathFor("watermarked.pdf");
        using (var doc = engine.Open(ThreePages().Save(PathFor("three.pdf"))))
        {
            doc.AddText(0, "CONFIDENTIAL", 60, 300, 24, new PdfColor(128, 128, 128), opacity: 0.4);
            doc.Save(output, new PdfSaveOptions());
        }
        using var reopened = engine.Open(output);
        var line = Assert.Single(reopened.ExtractText(0).Blocks.SelectMany(b => b.Lines), l => l.Text.Trim() == "CONFIDENTIAL");
        Assert.InRange(line.Chars[0].Bounds.X, 58, 62);
        Assert.InRange(line.Bounds.Bottom, 298, 300 + 24 * 0.33); // baseline 300 + descender (≤ 1/3 em)
    }

    // F10 ----------------------------------------------------------------------------------------
    [Fact]
    public void F10_Redaction_RemovesTextUnderArea()
    {
        using var engine = CreateEngine();
        RequireCapability(engine, PdfEngineCapabilities.Redaction);
        var pdf = new SyntheticPdf();
        pdf.AddPage(400, 300).Text("Public line", 50, 60).Text("SECRET 12345", 50, 120);
        var output = PathFor("redacted.pdf");
        using (var doc = engine.Open(pdf.Save(PathFor("secret.pdf"))))
        {
            doc.Redact(0, new PdfRect(45, 105, 200, 20));
            doc.Save(output, new PdfSaveOptions());
        }
        using var reopened = engine.Open(output);
        var text = reopened.ExtractText(0).GetText();
        Assert.DoesNotContain("SECRET", text, StringComparison.Ordinal);
        Assert.DoesNotContain("12345", text, StringComparison.Ordinal);
        Assert.Contains("Public line", text, StringComparison.Ordinal);
    }

    // F11 ----------------------------------------------------------------------------------------
    [Fact]
    public void F11_Metadata_AndLegacySalPdfPageKey()
    {
        using var engine = CreateEngine();
        RequireCapability(engine, PdfEngineCapabilities.Metadata);
        var pdf = new SyntheticPdf().WithInfo("Title", "Original title");
        var json = """[{"OriginalText":"a","ReplacementText":"b"}]""";
        pdf.AddPage().Text("x", 10, 20).ExtraStrings["SalPDFTextEdits"] = json;
        var output = PathFor("meta.pdf");
        using (var doc = engine.Open(pdf.Save(PathFor("meta-src.pdf"))))
        {
            Assert.Equal("Original title", doc.GetMetadata("Title"));
            Assert.Equal(json, doc.GetPageDictionaryString(0, "SalPDFTextEdits"));
            doc.SetMetadata("Title", "Judul baru é");
            doc.Save(output, new PdfSaveOptions());
        }
        using var reopened = engine.Open(output);
        Assert.Equal("Judul baru é", reopened.GetMetadata("Title"));
    }

    // F12 ----------------------------------------------------------------------------------------
    [Fact]
    public async Task F12_ParallelRendering_IsSafeAndDeterministic()
    {
        using var engine = CreateEngine();
        var pdf = new SyntheticPdf();
        for (var i = 0; i < 25; i++) pdf.AddPage(300, 400).Text($"Parallel page {i}", 30, 50, 14).Rect(30, 100, 100, 100, new PdfColor((byte)(i * 10), 0, 0));
        var path = pdf.Save(PathFor("parallel.pdf"));

        string[] expected;
        using (var doc = engine.Open(path))
            expected = Enumerable.Range(0, 25).Select(i => Convert.ToHexString(SHA256.HashData(doc.Render(i, 36).Pixels))).ToArray();

        var failures = 0;
        await Task.WhenAll(Enumerable.Range(0, 4).Select(worker => Task.Run(() =>
        {
            using var doc = engine.Open(path); // one handle per thread
            for (var round = 0; round < 10; round++)
            for (var i = 0; i < 25; i++)
                if (Convert.ToHexString(SHA256.HashData(doc.Render(i, 36).Pixels)) != expected[i])
                    Interlocked.Increment(ref failures);
        }, TestContext.Current.CancellationToken)));
        Assert.Equal(0, failures); // 4 threads x 250 renders = 1000
    }

    // F13 ----------------------------------------------------------------------------------------
    [Fact]
    public void F13_ImagesOpenAsDocuments()
    {
        using var engine = CreateEngine();
        RequireCapability(engine, PdfEngineCapabilities.ImageDocuments);
        var png = PathFor("one.png");
        File.WriteAllBytes(png, SyntheticImages.Png(120, 80));
        using (var doc = engine.Open(png))
        {
            Assert.Equal(1, doc.PageCount);
            var bitmap = doc.Render(0, 72);
            Assert.True(bitmap.Width > 0 && bitmap.Height > 0);
        }
        var tiff = PathFor("three.tiff");
        File.WriteAllBytes(tiff, SyntheticImages.Tiff(64, 48, 3));
        using var multi = engine.Open(tiff);
        Assert.Equal(3, multi.PageCount);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        GC.SuppressFinalize(this);
    }
}
