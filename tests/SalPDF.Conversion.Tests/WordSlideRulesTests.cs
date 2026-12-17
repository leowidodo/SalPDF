// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using DocumentFormat.OpenXml.Packaging;
using SalPDF.Core;
using SalPDF.Core.Editing;
using SalPDF.Engine.MuPdf;
using Xunit;
using V = DocumentFormat.OpenXml.Vml;
using W = DocumentFormat.OpenXml.Wordprocessing;

namespace SalPDF.Conversion.Tests;

/// <summary>
/// The Word rules for slide-like pages (rules.json version 4), on a self-made page: a light photo covering the page with
/// a logo over it, white text on a dark banner, a title, and text at the very bottom that the PDF writes first.
/// </summary>
public sealed partial class WordRulesTests
{
    [Fact]
    public async Task Word_PageBackdrop_APictureOverABackgroundPhotoStaysSelectable()
    {
        using var engine = Engine();
        var swallowed = await ConvertSlideAsync(engine, ConversionRules.None with { WordSeparateGraphics = true });
        var separate = await ConvertSlideAsync(engine, ConversionRules.None with { WordSeparateGraphics = true, WordPageBackdrop = true });
        Assert.Equal(0, swallowed.Page.Pictures); // the photo covering the page took the logo with it
        Assert.Equal(1, separate.Page.Pictures);
    }

    [Fact]
    public async Task Word_InkErase_TheBannerUnderWhiteTextStays()
    {
        using var engine = Engine();
        var flat = await ConvertSlideAsync(engine, ConversionRules.None);
        var ink = await ConvertSlideAsync(engine, ConversionRules.None with { WordInkErase = true });
        // Where the white words were: the old erase cut a white block out of the banner, so the white text vanished.
        Assert.True(flat.Page.InkIn(75, 575, 250, 588) < 0.5, $"flat erase: {flat.Page.InkIn(75, 575, 250, 588):0.00} dark");
        Assert.True(ink.Page.InkIn(75, 575, 250, 588) > 0.97, $"ink erase: {ink.Page.InkIn(75, 575, 250, 588):0.00} dark");
        // And no white text box covers it.
        Assert.DoesNotContain(ink.Shapes, shape => shape.Text.Contains("Timeline", StringComparison.Ordinal) && shape.Filled);
    }

    [Fact]
    public async Task Word_BottomText_IsKept_AndReadingOrderFollowsThePdf()
    {
        using var engine = Engine();
        var footerless = await ConvertSlideAsync(engine, ConversionRules.None);
        var kept = await ConvertSlideAsync(engine, ConversionRules.None with { WordBottomText = true });
        var ordered = await ConvertSlideAsync(engine, ConversionRules.None with { WordBottomText = true, WordReadingOrder = true });
        Assert.DoesNotContain("Created", footerless.Text, StringComparison.Ordinal);
        Assert.True(kept.Text.IndexOf("Poster", StringComparison.Ordinal) < kept.Text.IndexOf("Created", StringComparison.Ordinal),
            "top to bottom");
        // The PDF writes the bottom line first.
        Assert.True(ordered.Text.IndexOf("Created", StringComparison.Ordinal) < ordered.Text.IndexOf("Poster", StringComparison.Ordinal),
            ordered.Text);
    }

    [Fact]
    public async Task Word_TextFits_NoLineIsTallerThanItsBox()
    {
        using var engine = Engine();
        var slide = await ConvertSlideAsync(engine, ConversionRules.None with { WordTextFits = true, WordBottomText = true });
        Assert.NotEmpty(slide.Shapes);
        foreach (var shape in slide.Shapes.Where(shape => shape.LineTwips > 0))
            Assert.True(shape.LineTwips <= shape.HeightPoints * 20 + 1e-6, $"'{shape.Text}': line {shape.LineTwips} twips, box {shape.HeightPoints} pt");
    }

    [Fact]
    public async Task Word_Baselines_LettersStandWhereThePdfHasThem()
    {
        using var engine = Engine();
        var slide = await ConvertSlideAsync(engine, ConversionRules.None with { WordTextFits = true, WordBottomText = true, WordBaselines = true });
        // Baselines of the content stream; Word puts the letters at 0.8 of an exact line.
        foreach (var (text, baseline) in new[] { ("Created", 10.0), ("Timeline", 574), ("Poster", 760) })
        {
            var shape = Assert.Single(slide.Shapes, shape => shape.Text.StartsWith(text, StringComparison.Ordinal));
            Assert.InRange(shape.TopPoints + 0.8 * shape.LineTwips / 20, 842 - baseline - 0.6, 842 - baseline + 0.6);
        }
    }

    private sealed record SlideShape(string Text, bool Filled, double TopPoints, double HeightPoints, int LineTwips);

    private sealed record Slide(WordPage Page, IReadOnlyList<SlideShape> Shapes)
    {
        /// <summary>The text of the text boxes in document order.</summary>
        public string Text => string.Join(" | ", Shapes.Select(shape => shape.Text));
    }

    private async Task<Slide> ConvertSlideAsync(MuPdfEngine engine, ConversionRules rules)
    {
        var source = Path.Combine(_temp, $"slide-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(source, SlidePagePdf());
        var pages = await PdfComposer.ReadPagesAsync(engine, new PdfSource(source), TestContext.Current.CancellationToken);
        var output = Path.Combine(_temp, $"slide-{Guid.NewGuid():N}.docx");
        await PdfConverter.ConvertAsync(engine, pages, OfficeFormat.Word, output, rules: rules,
            cancellationToken: TestContext.Current.CancellationToken);
        using var document = WordprocessingDocument.Open(output, false);
        var shapes = document.MainDocumentPart!.Document!.Descendants<V.Shape>()
            .Where(shape => shape.Id?.Value?.StartsWith("SalPDF_Text_", StringComparison.Ordinal) == true)
            .Select(shape => new SlideShape(
                string.Concat(shape.Descendants<W.Text>().Select(text => text.Text)),
                shape.Filled?.Value == true,
                double.Parse(Top().Match(shape.Style!.Value!).Groups[1].Value, CultureInfo.InvariantCulture),
                double.Parse(Height().Match(shape.Style!.Value!).Groups[1].Value, CultureInfo.InvariantCulture),
                int.TryParse(shape.Descendants<W.SpacingBetweenLines>().FirstOrDefault()?.Line?.Value, out var line) ? line : 0))
            .ToArray();
        return new Slide(WordPage.Read(output), shapes);
    }

    [GeneratedRegex(@"(?:^|;)height:([0-9.]+)pt")]
    private static partial Regex Height();

    [GeneratedRegex(@"(?:^|;)margin-top:([0-9.]+)pt")]
    private static partial Regex Top();

    /// <summary>
    /// One A4 page (as the page helpers expect): a light grey "photo" covering the page, a dark 60 pt logo over it, a
    /// dark banner with white text, a title, and a line at the very bottom. The content stream writes the bottom line
    /// first, so the PDF's reading order differs from top to bottom.
    /// </summary>
    private static byte[] SlidePagePdf()
    {
        var content = string.Join("\n",
            "q 595 0 0 842 0 0 cm /Im1 Do Q",
            "BT /F1 10 Tf 60 10 Td (Created By POD Dept) Tj ET",
            "q 450 700 60 60 re W n 60 0 0 60 450 700 cm /Im2 Do Q",
            "0.35 g 60 560 300 40 re f",
            "1 g BT /F1 18 Tf 70 574 Td (Timeline Implementation) Tj ET",
            "0 0 0.4 rg BT /F1 30 Tf 60 760 Td (Poster Competition) Tj ET");
        // The photo: soft light grey shades; the logo: dark with a lighter cross.
        var photo = new byte[64 * 64];
        for (var i = 0; i < photo.Length; i++) photo[i] = (byte)(214 + (i / 64 + i % 64) % 7 * 3);
        var logo = new byte[16 * 16];
        for (var i = 0; i < logo.Length; i++) logo[i] = (byte)(i / 16 == 8 || i % 16 == 8 ? 160 : 40);
        var objects = new List<byte[]>
        {
            Ascii("<< /Type /Catalog /Pages 2 0 R >>"),
            Ascii("<< /Type /Pages /Kids [3 0 R] /Count 1 >>"),
            Ascii("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Contents 4 0 R " +
                  "/Resources << /Font << /F1 5 0 R >> /XObject << /Im1 6 0 R /Im2 7 0 R >> >> >>"),
            Stream("", Ascii(content)),
            Ascii("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>"),
            Stream("/Type /XObject /Subtype /Image /Width 64 /Height 64 /ColorSpace /DeviceGray /BitsPerComponent 8", photo),
            Stream("/Type /XObject /Subtype /Image /Width 16 /Height 16 /ColorSpace /DeviceGray /BitsPerComponent 8", logo),
        };
        using var pdf = new MemoryStream();
        pdf.Write(Ascii("%PDF-1.4\n"));
        var offsets = new List<long>();
        for (var i = 0; i < objects.Count; i++)
        {
            offsets.Add(pdf.Position);
            pdf.Write(Ascii($"{i + 1} 0 obj\n"));
            pdf.Write(objects[i]);
            pdf.Write(Ascii("\nendobj\n"));
        }
        var xref = pdf.Position;
        pdf.Write(Ascii($"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n"));
        foreach (var offset in offsets) pdf.Write(Ascii($"{offset:D10} 00000 n \n"));
        pdf.Write(Ascii($"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n"));
        return pdf.ToArray();

        static byte[] Ascii(string text) => Encoding.ASCII.GetBytes(text);
        static byte[] Stream(string dictionary, byte[] data) =>
            [.. Ascii($"<< {dictionary} /Length {data.Length} >>\nstream\n"), .. data, .. Ascii("\nendstream")];
    }
}
