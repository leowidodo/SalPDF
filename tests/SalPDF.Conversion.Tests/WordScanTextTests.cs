// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.IO.Compression;
using System.Text;
using DocumentFormat.OpenXml.Packaging;
using SalPDF.Core;
using SalPDF.Core.Editing;
using SalPDF.Engine;
using SalPDF.Engine.MuPdf;
using Xunit;
using V = DocumentFormat.OpenXml.Vml;
using W = DocumentFormat.OpenXml.Wordprocessing;

namespace SalPDF.Conversion.Tests;

/// <summary>
/// Rule WordScanText (rules.json version 6) on a self-made scan: a letter drawn as text, a square bullet and a blue
/// signature, rendered to a picture so the page holds no text and is read with OCR. Needs SALPDF_TESSDATA.
/// </summary>
public sealed partial class WordRulesTests
{
    [Fact]
    public async Task Word_ScanText_ALineWithDescendersStaysOneLine()
    {
        var ocr = Ocr();
        using var engine = Engine();
        var off = await ConvertScanAsync(engine, ocr, ConversionRules.Default with { WordScanText = false });
        var on = await ConvertScanAsync(engine, ocr, ConversionRules.Default);
        // "To" stands on the baseline, "Genpo" reaches below it: the OCR boxes end at different heights.
        Assert.DoesNotContain(off.Lines, line => line.Contains("To", StringComparison.Ordinal) && line.Contains("Genpo", StringComparison.Ordinal));
        Assert.Contains(on.Lines, line => line.Contains("To", StringComparison.Ordinal) && line.Contains("Genpo", StringComparison.Ordinal));
        Assert.Contains(on.Lines, line => line.Contains("Thank you for your", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Word_ScanText_BulletAndSignatureStayInTheBackground()
    {
        var ocr = Ocr();
        using var engine = Engine();
        var scan = await ConvertScanAsync(engine, ocr, ConversionRules.Default);
        Assert.Contains(scan.Lines, line => line.Contains("Date", StringComparison.Ordinal));
        // The bullet is not typed as a letter in front of "Date"; it stays drawn, as does the signature.
        Assert.DoesNotContain(scan.Lines, line => line.TrimStart().Length > 1 && line.TrimStart()[1] == ' ' &&
                                                   line.Contains("Date", StringComparison.Ordinal));
        Assert.True(scan.Page.InkIn(61, 705, 66, 710) > 0.8, $"bullet: {scan.Page.InkIn(61, 705, 66, 710):0.00} dark");
        Assert.True(scan.Page.BlueIn(200, 585, 290, 645) > 0.005, $"signature: {scan.Page.BlueIn(200, 585, 290, 645):0.000} blue");
        // The text itself left the background.
        Assert.True(scan.Page.InkIn(80, 650, 300, 660) < 0.02, $"text left: {scan.Page.InkIn(80, 650, 300, 660):0.00}");
    }

    private static OcrOptions Ocr()
    {
        var data = Environment.GetEnvironmentVariable("SALPDF_TESSDATA");
        if (string.IsNullOrEmpty(data) || !File.Exists(Path.Combine(data, "eng.traineddata")))
            Assert.Skip("SALPDF_TESSDATA does not point to Tesseract language files.");
        return new OcrOptions(data, "eng");
    }

    private sealed record Scan(WordPage Page, IReadOnlyList<string> Lines);

    private async Task<Scan> ConvertScanAsync(MuPdfEngine engine, OcrOptions ocr, ConversionRules rules)
    {
        var drawn = Path.Combine(_temp, $"drawn-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(drawn, LetterPdf());
        PdfBitmap picture;
        using (var document = engine.Open(drawn)) picture = document.Render(0, 200);
        var source = Path.Combine(_temp, $"scan-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(source, ScanPdf(picture));

        var pages = await PdfComposer.ReadPagesAsync(engine, new PdfSource(source), TestContext.Current.CancellationToken);
        var output = Path.Combine(_temp, $"scan-{Guid.NewGuid():N}.docx");
        await PdfConverter.ConvertAsync(engine, pages, OfficeFormat.Word, output, ocr: ocr, rules: rules,
            cancellationToken: TestContext.Current.CancellationToken);
        using var word = WordprocessingDocument.Open(output, false);
        var lines = word.MainDocumentPart!.Document!.Descendants<V.Shape>()
            .Where(shape => shape.Id?.Value?.StartsWith("SalPDF_Text_", StringComparison.Ordinal) == true)
            .SelectMany(shape => shape.Descendants<W.Paragraph>())
            .Select(paragraph => string.Concat(paragraph.Descendants().Select(item => item switch
            {
                W.Text text => text.Text,
                W.TabChar => " ",
                _ => "",
            })))
            .ToArray();
        return new Scan(WordPage.Read(output), lines);
    }

    /// <summary>One A4 page: an address line, a bulleted line, a closing line, a name and a blue signature beside it.</summary>
    private static byte[] LetterPdf()
    {
        var content = string.Join("\n",
            "BT /F1 14 Tf 60 760 Td (To : Genpo IT Managers) Tj ET",
            "0 g 60 704 7 7 re f",
            "BT /F1 14 Tf 80 704 Td (Date:    Tuesday, 10 November 2026) Tj ET",
            "BT /F1 14 Tf 80 650 Td (Thank you for your co-operation.) Tj ET",
            "BT /F1 14 Tf 60 600 Td (Signed) Tj ET",
            "0 0 0.8 RG 2.5 w 205 600 m 225 640 l 240 590 l 255 632 l 285 595 l S");
        return SinglePagePdf(
            "/Resources << /Font << /F1 5 0 R >> >>", content,
            Ascii("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>"));
    }

    /// <summary>The page as a scanner writes it: one picture covering an A4 page, no text.</summary>
    private static byte[] ScanPdf(PdfBitmap picture)
    {
        var rgb = new byte[picture.Width * picture.Height * 3];
        for (var y = 0; y < picture.Height; y++)
        for (var x = 0; x < picture.Width; x++)
        {
            var from = y * picture.Stride + x * 4;
            var to = (y * picture.Width + x) * 3;
            rgb[to] = picture.Pixels[from + 2];
            rgb[to + 1] = picture.Pixels[from + 1];
            rgb[to + 2] = picture.Pixels[from];
        }
        using var packed = new MemoryStream();
        using (var deflate = new ZLibStream(packed, CompressionLevel.Fastest, leaveOpen: true)) deflate.Write(rgb);
        return SinglePagePdf("/Resources << /XObject << /Im1 5 0 R >> >>", "q 595 0 0 842 0 0 cm /Im1 Do Q",
            Stream($"/Type /XObject /Subtype /Image /Width {picture.Width} /Height {picture.Height} " +
                   "/ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /FlateDecode", packed.ToArray()));
    }

    private static byte[] SinglePagePdf(string resources, string content, byte[] resource)
    {
        var objects = new List<byte[]>
        {
            Ascii("<< /Type /Catalog /Pages 2 0 R >>"),
            Ascii("<< /Type /Pages /Kids [3 0 R] /Count 1 >>"),
            Ascii($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Contents 4 0 R {resources} >>"),
            Stream("", Ascii(content)),
            resource,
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
    }

    private static byte[] Ascii(string text) => Encoding.ASCII.GetBytes(text);

    private static byte[] Stream(string dictionary, byte[] data) =>
        [.. Ascii($"<< {dictionary} /Length {data.Length} >>\nstream\n"), .. data, .. Ascii("\nendstream")];

    private sealed partial class WordPage
    {
        /// <summary>Share of clearly blue pixels in a rectangle given in PDF points.</summary>
        public double BlueIn(double x1, double y1, double x2, double y2)
        {
            int left = Px(x1, _width, PageWidth), right = Px(x2, _width, PageWidth);
            int top = Px(PageHeight - y2, _height, PageHeight), bottom = Px(PageHeight - y1, _height, PageHeight);
            var blue = 0;
            for (var y = top; y < bottom; y++)
                for (var x = left; x < right; x++)
                {
                    var o = (y * _width + x) * 3;
                    if (_rgb[o + 2] > 120 && _rgb[o + 2] - Math.Max(_rgb[o], _rgb[o + 1]) > 60) blue++;
                }
            return blue / (double)Math.Max(1, (right - left) * (bottom - top));
        }
    }
}
