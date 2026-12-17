// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using SalPDF.Core.Editing;
using SalPDF.Core.Imaging;
using SalPDF.Engine;
using SalPDF.Engine.MuPdf;
using Xunit;

namespace SalPDF.Core.Tests.Editing;

/// <summary>Text boxes, images and shapes: written as annotations with SalPDF's own look, read back, kept through saving.</summary>
public sealed class PageObjectTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("salpdf-objects-").FullName;
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly PdfColor Red = new(220, 20, 20);
    private static readonly PdfColor Blue = new(20, 40, 220);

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

    private string BlankPdf(string name = "blank.pdf", Action<SyntheticPdf.PageSpec>? page = null)
    {
        var pdf = new SyntheticPdf();
        var spec = pdf.AddPage();
        page?.Invoke(spec);
        return pdf.Save(Path.Combine(_dir, name));
    }

    /// <summary>The colour at a point of the page (points), rendered at 72 dpi.</summary>
    private static PdfColor At(PdfBitmap page, double x, double y)
    {
        var i = (int)y * page.Stride + (int)x * 4;
        return new PdfColor(page.Pixels[i + 2], page.Pixels[i + 1], page.Pixels[i]);
    }

    private static bool Near(PdfColor a, PdfColor b, int tolerance = 40) =>
        Math.Abs(a.R - b.R) <= tolerance && Math.Abs(a.G - b.G) <= tolerance && Math.Abs(a.B - b.B) <= tolerance;

    private static bool AnyDark(PdfBitmap page, PdfRect area)
    {
        for (var y = (int)area.Y; y < (int)area.Bottom; y++)
            for (var x = (int)area.X; x < (int)area.Right; x++)
                if (At(page, x, y) is { } c && c.R + c.G + c.B < 300) return true;
        return false;
    }

    /// <summary>A 40 x 20 image: red left half, blue right half; transparent when asked, top-left quarter.</summary>
    private static byte[] TwoColourPng(bool hole = false)
    {
        const int w = 40, h = 20;
        var pixels = new byte[w * h * 4];
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                var c = x < w / 2 ? Red : Blue;
                var i = (y * w + x) * 4;
                pixels[i] = c.B; pixels[i + 1] = c.G; pixels[i + 2] = c.R;
                pixels[i + 3] = hole && x < w / 2 && y < h / 2 ? (byte)0 : (byte)255;
            }
        return PngWriter.EncodeRgba(new PdfBitmap(w, h, w * 4, pixels));
    }

    private static PageObject Box(double x, double y, double w, double h, ShapeKind shape = ShapeKind.Rectangle, PdfColor? fill = null) =>
        new() { Kind = PageObjectKind.Shape, Shape = shape, Bounds = new PdfRect(x, y, w, h), Fill = fill ?? Red, Stroke = PdfColor.Black, StrokeWidth = 2 };

    [Fact]
    public void Shapes_AreDrawnWithTheirOwnLook_AndReadBack()
    {
        using var engine = CreateEngine();
        using var document = engine.Open(BlankPdf(), null);
        PageObject[] objects =
        [
            Box(50, 50, 100, 60),
            Box(200, 50, 100, 60, ShapeKind.Ellipse, Blue),
            Box(50, 150, 100, 100, ShapeKind.Star),
            Box(200, 150, 100, 100, ShapeKind.Octagon, Blue),
            new PageObject { Kind = PageObjectKind.Shape, Shape = ShapeKind.Arrow, Bounds = new PdfRect(50, 300, 200, 0), Stroke = Blue, StrokeWidth = 3 },
        ];

        PageObjectWriter.Apply(document, 0, objects);
        var page = document.Render(0, 72, Ct);

        Assert.True(Near(At(page, 100, 80), Red), $"rectangle: {At(page, 100, 80)}");
        Assert.True(Near(At(page, 250, 80), Blue), $"ellipse: {At(page, 250, 80)}");
        Assert.True(Near(At(page, 202, 52), new PdfColor(255, 255, 255)), "an ellipse leaves its corners");
        Assert.True(Near(At(page, 100, 205), Red), $"star centre: {At(page, 100, 205)}");
        Assert.True(Near(At(page, 52, 152), new PdfColor(255, 255, 255)), "a star leaves its corners");
        Assert.True(Near(At(page, 150, 300), Blue), $"arrow: {At(page, 150, 300)}");

        var read = PageObjectWriter.Read(document, 0);
        Assert.Equal(objects.Select(o => (o.Id, o.Shape)), read.Select(o => (o.Id, o.Shape)));
        for (var i = 0; i < objects.Length; i++)
        {
            Assert.Equal(objects[i].Bounds.X, read[i].Bounds.X, 1);
            Assert.Equal(objects[i].Bounds.Y, read[i].Bounds.Y, 1);
            Assert.Equal(objects[i].Bounds.Width, read[i].Bounds.Width, 1);
            Assert.Equal(objects[i].Bounds.Height, read[i].Bounds.Height, 1);
            Assert.Equal(objects[i].Fill, read[i].Fill);
            Assert.Equal(objects[i].StrokeWidth, read[i].StrokeWidth);
        }
    }

    [Fact]
    public void ATextBox_LaysItsTextOutInTheBox_AndGrowsToHoldIt()
    {
        using var engine = CreateEngine();
        using var document = engine.Open(BlankPdf(), null);
        var text = new PageObject
        {
            Kind = PageObjectKind.Text,
            Bounds = new PdfRect(60, 60, 150, 10),
            Text = "Halo SalPDF, ini kotak teks yang cukup panjang untuk turun ke baris berikutnya.",
            FontFamily = "Times",
            FontSize = 14,
            Bold = true,
            Fill = new PdfColor(255, 255, 200),
            Stroke = Blue,
            StrokeWidth = 1,
        };

        var height = PageObjectWriter.TextBoxHeight(document, text);
        Assert.True(height > 3 * 14, $"several lines: {height}");
        PageObjectWriter.Apply(document, 0, [text]);

        var page = document.Render(0, 72, Ct);
        Assert.True(AnyDark(page, new PdfRect(66, 66, 138, height - 12)), "the text is drawn");
        Assert.True(Near(At(page, 200, 60 + height - 6), new PdfColor(255, 255, 200), 10), "the box grew to hold the text");
        var read = Assert.Single(PageObjectWriter.Read(document, 0));
        Assert.Equal(text.Text, read.Text);
        Assert.True(read.Bold);
        Assert.Equal("Times", read.FontFamily);
        Assert.Equal(height, read.Bounds.Height, 1);
    }

    [Fact]
    public async Task TextBoxesInSeveralDocumentsAtOnce_DoNotTripOverEachOther()
    {
        // HarfBuzz in MuPDF keeps the context shaping text in one process-wide variable: documents laying text out on
        // several threads at once crashed the process before the shim shared its lock between them.
        using var engine = CreateEngine();
        var blank = BlankPdf();
        await Task.WhenAll(Enumerable.Range(0, 8).Select(n => Task.Run(() =>
        {
            for (var round = 0; round < 15; round++)
            {
                using var document = engine.Open(blank, null);
                PageObjectWriter.Apply(document, 0,
                [
                    new PageObject
                    {
                        Kind = PageObjectKind.Text, Bounds = new PdfRect(60, 60, 200, 20), FontSize = 12 + n,
                        Text = $"Dokumen {n}, putaran {round}: teks yang cukup panjang untuk beberapa baris. Русский ไทย",
                    },
                ]);
                Assert.Single(PageObjectWriter.Read(document, 0));
            }
        }, Ct)));
    }

    [Fact]
    public async Task TextInOtherScripts_UsesEngineFonts_CutDownToTheGlyphsUsed()
    {
        using var engine = CreateEngine();
        var session = await EditSession.OpenAsync(engine, BlankPdf(), cancellationToken: Ct);
        {
            session.SetPageObjects(0,
            [
                new PageObject { Kind = PageObjectKind.Text, Bounds = new PdfRect(60, 60, 300, 20), Text = "中文测试 日本語 Русский ไทย हिन्दी العربية", FontSize = 16 },
            ]);
            var saved = Path.Combine(_dir, "scripts.pdf");
            await session.SaveAsync(saved, cancellationToken: Ct);

            Assert.True(new FileInfo(saved).Length < 400_000, $"{new FileInfo(saved).Length} bytes: fonts are not embedded whole");
            using var reopened = engine.Open(saved, null);
            Assert.Equal("中文测试 日本語 Русский ไทย हिन्दी العربية", Assert.Single(PageObjectWriter.Read(reopened, 0)).Text);
            var page = reopened.Render(0, 72, Ct);
            Assert.True(AnyDark(page, new PdfRect(64, 64, 290, 16)), "the text is drawn");
        }
    }

    [Fact]
    public async Task Objects_SurviveSavingAndOpening_AndChangeWithoutCopies()
    {
        using var engine = CreateEngine();
        var source = BlankPdf("source.pdf", p => p.Text("Page text", 50, 500).Annotation(400, 700, 50, 50));
        var first = Path.Combine(_dir, "first.pdf");
        var image = new PageObject { Kind = PageObjectKind.Image, Bounds = new PdfRect(300, 300, 80, 40), Image = TwoColourPng(), Opacity = 1 };
        {
            var session = await EditSession.OpenAsync(engine, source, cancellationToken: Ct);
            session.SetPageObjects(0, [Box(50, 50, 100, 60), image, new PageObject { Kind = PageObjectKind.Text, Bounds = new PdfRect(50, 200, 200, 20), Text = "Saved text" }]);
            await session.SaveAsync(first, cancellationToken: Ct);
        }

        var second = Path.Combine(_dir, "second.pdf");
        {
            var session = await EditSession.OpenAsync(engine, first, cancellationToken: Ct);
            IReadOnlyList<PageObject> objects;
            using (var opened = engine.Open(first, null)) objects = PageObjectWriter.Read(opened, 0);
            Assert.Equal(3, objects.Count);
            Assert.Equal([PageObjectKind.Shape, PageObjectKind.Image, PageObjectKind.Text], objects.Select(o => o.Kind));
            Assert.Null(objects[1].Image); // the PDF keeps the image
            // Move the image (it keeps the picture the PDF has), recolour the rectangle, drop the text, change the order.
            session.SetPageObjects(0,
            [
                objects[1] with { Bounds = new PdfRect(100, 400, 80, 40), Opacity = 0.5 },
                objects[0] with { Fill = Blue },
            ]);
            await session.SaveAsync(second, cancellationToken: Ct);
        }

        using var document = engine.Open(second, null);
        var read = PageObjectWriter.Read(document, 0);
        Assert.Equal([PageObjectKind.Image, PageObjectKind.Shape], read.Select(o => o.Kind));
        Assert.Equal(Blue, read[1].Fill);
        var page = document.Render(0, 72, Ct);
        var left = At(page, 120, 420);
        Assert.True(left.R > 200 && left.G > 100 && left.B > 100 && left.G < 200, $"half-transparent red: {left}");
        Assert.True(Near(At(page, 100, 80), Blue), "the rectangle changed");
        Assert.True(Near(At(page, 330, 320), new PdfColor(255, 255, 255)), "the image left its old place");
        Assert.Contains("Page text", document.ExtractText(0).GetText(), StringComparison.Ordinal);
        Assert.True(Near(At(page, 425, 725), new PdfColor(0, 0, 255), 60), $"the page's own annotation is kept: {At(page, 425, 725)}");
        var png = document.GetObjectImage(0, read[0].Id);
        var decoded = document.DecodeImage(png);
        Assert.Equal((40, 20), (decoded.Width, decoded.Height));
    }

    [Fact]
    public async Task ACopyToRead_HasTheObjectsAndTheFilesOwnAnnotations_AsContent()
    {
        using var engine = CreateEngine();
        var source = BlankPdf("annotated.pdf", p => p.Text("Page text", 50, 500).Annotation(400, 700, 50, 50));
        var withObjects = Path.Combine(_dir, "with-objects.pdf");
        var session = await EditSession.OpenAsync(engine, source, cancellationToken: Ct);
        session.SetPageObjects(0, [Box(50, 50, 100, 60, fill: Red),
            new PageObject { Kind = PageObjectKind.Text, Bounds = new PdfRect(100, 300, 300, 20), Text = "Boxed words" }]);
        await session.SaveAsync(withObjects, cancellationToken: Ct);

        // As conversion reads it: the file opened again, unedited; and the edit itself.
        var reopened = await EditSession.OpenAsync(engine, withObjects, cancellationToken: Ct);
        foreach (var (name, pages) in new[] { ("saved", reopened.Pages), ("edited", session.Pages) })
        {
            var copy = Path.Combine(_dir, $"read-{name}.pdf");
            await PdfComposer.WriteForReadingAsync(engine, pages, copy, cancellationToken: Ct);
            using var document = engine.Open(copy, null);
            var page = document.Render(0, 72, Ct);
            Assert.True(Near(At(page, 100, 80), Red), $"{name}: the object is there");
            Assert.True(Near(At(page, 425, 725), new PdfColor(0, 0, 255), 60), $"{name}: the file's own annotation (a stamp, a signature) is there");
            Assert.Empty(PageObjectWriter.Read(document, 0));
            Assert.True(document.ExtractText(0).GetText().Contains("Boxed words", StringComparison.Ordinal), $"{name}: the words of a text box are text");
        }
    }

    [Fact]
    public void Images_KeepTheirTransparency()
    {
        using var engine = CreateEngine();
        using var document = engine.Open(BlankPdf(), null);
        var png = TwoColourPng(hole: true);
        var decoded = document.DecodeImage(png);
        Assert.Equal(0, decoded.Pixels[3]);
        Assert.Equal(255, decoded.Pixels[(10 * 40 + 30) * 4 + 3]);

        PageObjectWriter.Apply(document, 0, [new PageObject { Kind = PageObjectKind.Image, Bounds = new PdfRect(100, 100, 80, 40), Image = png }]);
        var page = document.Render(0, 72, Ct);
        Assert.True(Near(At(page, 110, 105), new PdfColor(255, 255, 255)), $"the transparent corner shows the page: {At(page, 110, 105)}");
        Assert.True(Near(At(page, 110, 135), Red), "the rest is drawn");
    }

    [Fact]
    public async Task OnATurnedPage_TextStaysUpright()
    {
        using var engine = CreateEngine();
        var turned = Path.Combine(_dir, "turned.pdf");
        {
            var session = await EditSession.OpenAsync(engine, BlankPdf(), cancellationToken: Ct);
            session.Rotate(0, clockwise: true);
            await session.SaveAsync(turned, cancellationToken: Ct);
        }
        using var document = engine.Open(turned, null);
        Assert.Equal(90, document.GetPageRotation(0));

        PageObjectWriter.Apply(document, 0, [new PageObject { Kind = PageObjectKind.Text, Bounds = new PdfRect(100, 100, 400, 20), Text = "Upright words on a turned page" }]);

        // Upright, the words fill a band across the box; turned, they would run down the page from its corner.
        var page = document.Render(0, 72, Ct);
        Assert.True(AnyDark(page, new PdfRect(104, 102, 60, 20)), "the start of the line");
        Assert.True(AnyDark(page, new PdfRect(200, 102, 60, 20)), "further along the line");
        Assert.False(AnyDark(page, new PdfRect(100, 130, 30, 200)), "nothing runs down the page");
    }

    [Fact]
    public void TheDescription_RoundTrips()
    {
        var o = new PageObject
        {
            Kind = PageObjectKind.Text,
            Bounds = new PdfRect(1.5, 2, 3, 4),
            Text = "a \"quoted\" <b>line</b>\nand é",
            FontFamily = "Noto Serif",
            FontSize = 13.5,
            Italic = true,
            Underline = true,
            TextColor = new PdfColor(1, 2, 3),
            Alignment = TextAlignment.Justify,
            Fill = null,
            Stroke = new PdfColor(9, 8, 7),
        };
        var back = PageObject.Parse(o.Serialize());
        Assert.NotNull(back);
        Assert.Equal(o with { Id = back.Id }, back);
        Assert.Null(PageObject.Parse("{\"v\":99,\"kind\":\"text\"}"));
        Assert.Null(PageObject.Parse("not json"));
    }

    [Fact]
    public void Lines_KeepTheirDirection()
    {
        var line = new PageObject { Kind = PageObjectKind.Shape, Shape = ShapeKind.Line, Bounds = default }
            .WithLineEnds(new PdfPoint(300, 100), new PdfPoint(100, 250));
        Assert.Equal(new PdfRect(100, 100, 200, 150), line.Bounds);
        Assert.Equal((new PdfPoint(300, 100), new PdfPoint(100, 250)), line.LineEnds());
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }
}
