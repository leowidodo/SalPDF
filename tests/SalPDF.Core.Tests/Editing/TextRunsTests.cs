// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using SalPDF.Core.Editing;
using SalPDF.Engine;
using Xunit;

namespace SalPDF.Core.Tests.Editing;

public sealed class TextRunsTests
{
    private static List<TextChar> Chars(string text, double x, double y, double size = 10, string font = "Helvetica",
        TextStyle style = TextStyle.None, double advance = 6) =>
        [.. text.Select((c, i) => new TextChar(c.ToString(), new PdfRect(x + i * advance, y, advance, size), font, size, style, PdfColor.Black)
            { Baseline = y + size * 0.8 })];

    private static StructuredTextPage Page(params List<TextChar>[] lines) =>
        new(new PdfSize(600, 800), [new TextBlock(default, [.. lines.Select(l => new TextLine(default, l))])]);

    [Fact]
    public void Words_SeparatedBySpaces_StayOneRun_ButColumnsSplit()
    {
        var line = Chars("Total due", 50, 100);
        line.AddRange(Chars("1,250.00", 300, 100)); // a table column far to the right
        var runs = TextRuns.Split(Page(line));

        Assert.Equal(["Total due", "1,250.00"], runs.Select(r => r.Text));
        Assert.Equal(50, runs[0].Bounds.X);
        Assert.Equal(108, runs[0].Baseline);
    }

    [Fact]
    public void FontChange_SplitsTheRun_AndKeepsItsStyle()
    {
        var line = Chars("Name: ", 50, 100);
        line.AddRange(Chars("Budi", 86, 100, font: "Times-Bold", style: TextStyle.Bold | TextStyle.Serif));
        var runs = TextRuns.Split(Page(line));

        Assert.Equal(["Name:", "Budi"], runs.Select(r => r.Text));
        Assert.Equal(StandardFont.Times, runs[1].Font);
        Assert.Equal(TextStyle.Bold, runs[1].ToEdit().Style);
    }

    /// <summary>Generators often set digits or punctuation in another font: a date must still be edited whole.</summary>
    [Fact]
    public void FontChangeInsideAWord_DoesNotSplit_ADate()
    {
        var line = Chars("Tanggal ", 50, 100);
        line.AddRange(Chars("05", 98, 100, font: "Calibri"));
        line.AddRange(Chars("‑", 110, 100, font: "Cambria"));
        line.AddRange(Chars("12", 116, 100, font: "Calibri"));
        line.AddRange(Chars("/", 128, 100, font: "Symbol"));
        line.AddRange(Chars("2026", 134, 100, font: "Calibri"));
        var runs = TextRuns.Split(Page(line));

        Assert.Equal(["Tanggal", "05‑12/2026"], runs.Select(r => r.Text));
        Assert.Equal("Calibri", runs[1].FontName); // the font most of it is set in
        Assert.Equal("Calibri", runs[1].ToEdit().OriginalFont);
        Assert.Null(runs[1].ToEdit(isScan: true).OriginalFont);
    }

    [Theory]
    [InlineData("ABCDEF+Calibri-Bold", "Calibri", "Calibri")]
    [InlineData("TimesNewRomanPS-BoldMT", "Times New Roman", "TimesNewRoman")]
    [InlineData("ArialMT", "Arial", "Arial")]
    [InlineData("Arial,Bold", "Arial", "Arial")]
    [InlineData("SegoeUI", "Segoe UI", "SegoeUI")]
    [InlineData("Helvetica", "Helvetica", "Helvetica")]
    public void FontNames_GiveTheFamily(string pdfName, string family, string raw)
    {
        Assert.Equal(family, FontNames.Family(pdfName));
        Assert.Equal(raw, FontNames.RawFamily(pdfName));
    }

    [Fact]
    public void At_FindsTheRunUnderThePoint_OrNothing()
    {
        var page = Page(Chars("Hello", 50, 100), Chars("World", 50, 120));
        Assert.Equal("World", TextRuns.At(page, 60, 125)?.Text);
        Assert.Equal("Hello", TextRuns.At(page, 81, 105)?.Text); // just past the end, within tolerance
        Assert.Null(TextRuns.At(page, 300, 300));
    }

    [Theory]
    [InlineData("CourierNewPSMT", TextStyle.None, StandardFont.Courier)]
    [InlineData("TimesNewRomanPSMT", TextStyle.None, StandardFont.Times)]
    [InlineData("NotoSans-Regular", TextStyle.None, StandardFont.Helvetica)]
    [InlineData("Unknown", TextStyle.Serif, StandardFont.Times)]
    [InlineData("Calibri", TextStyle.Serif, StandardFont.Helvetica)] // a wrong serif flag
    [InlineData("BookAntiqua", TextStyle.None, StandardFont.Times)]
    public void FontFor_PicksTheClosestStandardFamily(string name, TextStyle style, StandardFont expected) =>
        Assert.Equal(expected, TextRuns.FontFor(new TextChar("a", default, name, 10, style, PdfColor.Black)));

    [Fact]
    public void ScanColors_TakePaperAroundAndInkInside()
    {
        // 40×20 px cream paper with a dark-blue bar in the middle (the "text").
        const int w = 40, h = 20;
        var pixels = new byte[w * h * 4];
        for (var y = 0; y < h; y++)
        for (var x = 0; x < w; x++)
        {
            var ink = x is >= 12 and < 28 && y is >= 8 and < 12;
            var i = (y * w + x) * 4;
            (pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]) = ink ? ((byte)90, (byte)20, (byte)10, (byte)255) : ((byte)220, (byte)240, (byte)250, (byte)255);
        }
        var (background, text) = ScanColors.Sample(new PdfBitmap(w, h, w * 4, pixels), new PdfRect(10, 6, 20, 8), pixelsPerPoint: 1);

        Assert.Equal(new PdfColor(250, 240, 220), background);
        Assert.Equal(new PdfColor(10, 20, 90), text);
    }

    [Fact]
    public void RemovalBand_StaysInsideTheMiddleOfTheText()
    {
        var band = TextEditor.RemovalBand(new PdfRect(40, 62, 120, 18));
        Assert.True(band.Y > 62 + 18 * 0.3 && band.Bottom < 80 - 18 * 0.3);
        Assert.True(band.X > 40 && band.Right < 160);
    }

    [Theory]
    [InlineData("Reguirements 123 45", "Requirements", "Requirements 123 45")] // q read as g
    [InlineData("Tahun 2025", "Tahun 2026", "Tahun 2025")] // numbers stay as seen
    [InlineData("Surat baru", "Surat batu", "Surat baru")] // another word, not a misread one
    public void CorrectWith_FixesOnlyLettersThatLookAlike(string read, string known, string expected) =>
        Assert.Equal(expected, TextRuns.CorrectWith(read, known));
}
