// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using SalPDF.Core.Editing;
using SalPDF.Engine.MuPdf;
using Xunit;

namespace SalPDF.Conversion.Tests;

public sealed class PicturesToPdfTests : IDisposable
{
    private readonly string _temp = Directory.CreateTempSubdirectory("salpdf-pictures-test-").FullName;

    public void Dispose() => Directory.Delete(_temp, recursive: true);

    [Theory]
    [InlineData(595.2, 841.9, 3508, false, 1)] // an A4 scan at 300 dpi
    [InlineData(841.9, 1190.5, 4961, false, 1)] // A3 at 300 dpi
    [InlineData(600, 450, 800, false, 1)] // a small picture keeps its size
    [InlineData(3000, 2250, 4000, false, 0.2646)] // a phone photo without a resolution: more than a metre wide
    [InlineData(1440, 810, 1920, false, 0.5846)] // a screenshot
    [InlineData(1800, 1200, 6000, false, 0.4677)] // a camera that writes 240 dpi
    [InlineData(1684, 2384, 6622, true, 1)] // an A1 drawing scanned as TIFF
    [InlineData(0, 0, 0, false, 1)]
    public void Scale_KeepsScansAndFitsPhotosToA4(double width, double height, int pixels, bool scanner, double expected) =>
        Assert.Equal(expected, PicturesToPdf.Scale(width, height, pixels, scanner), 3);

    [Fact]
    public async Task Photos_BecomePagesOfTheirOwnShape_WithAllTheirPixels()
    {
        if (!MuPdfEngine.IsAvailable) Assert.Skip("MuPDF is not built.");
        var token = TestContext.Current.CancellationToken;
        var photo = Bmp("photo.bmp", 2000, 1000, dotsPerMetre: 0);
        var scan = Bmp("scan.bmp", 827, 1169, dotsPerMetre: 3937); // A4 at 100 dpi
        var output = Path.Combine(_temp, "out.pdf");
        using var engine = new MuPdfEngine();

        await PicturesToPdf.MergeAsync(engine, [new PdfSource(photo), new PdfSource(scan)], output, null, token);

        using var pdf = engine.Open(output);
        Assert.Equal(2, pdf.PageCount);
        Assert.Equal(841.89, pdf.GetPageSize(0).Width, 1);
        Assert.Equal(420.9, pdf.GetPageSize(0).Height, 1);
        Assert.InRange(pdf.GetPageSize(1).Width, 594, 602); // BMP says it per metre, read as 99 dpi
        Assert.InRange(pdf.GetPageSize(1).Height, 841, 851);
        var picture = Assert.Single(pdf.ExtractImages(0));
        Assert.Equal((2000, 1000), (picture.PixelWidth, picture.PixelHeight));
        // Its red upper half is still the upper half, and it fills the page.
        var drawn = pdf.Render(0, 72, token);
        Assert.Equal((0, 0, 255), At(drawn, 10, 10));
        Assert.Equal((0, 0, 255), At(drawn, drawn.Width - 10, 200));
        Assert.Equal((255, 0, 0), At(drawn, 10, drawn.Height - 10));
    }

    private static (int Blue, int Green, int Red) At(SalPDF.Engine.PdfBitmap bitmap, int x, int y)
    {
        var i = y * bitmap.Stride + x * 4;
        return (bitmap.Pixels[i], bitmap.Pixels[i + 1], bitmap.Pixels[i + 2]);
    }

    /// <summary>A 24-bit BMP, red above and blue below.</summary>
    private string Bmp(string name, int width, int height, int dotsPerMetre)
    {
        var path = Path.Combine(_temp, name);
        var stride = (width * 3 + 3) & ~3;
        using var w = new BinaryWriter(File.Create(path));
        w.Write("BM"u8);
        foreach (var value in new[] { 54 + stride * height, 0, 54, 40, width, height }) w.Write(value);
        w.Write((short)1);
        w.Write((short)24);
        foreach (var value in new[] { 0, stride * height, dotsPerMetre, dotsPerMetre, 0, 0 }) w.Write(value);
        var row = new byte[stride];
        for (var y = 0; y < height; y++) // from the bottom up
        {
            for (var x = 0; x < width; x++) (row[x * 3], row[x * 3 + 1], row[x * 3 + 2]) = y < height / 2 ? ((byte)255, (byte)0, (byte)0) : ((byte)0, (byte)0, (byte)255);
            w.Write(row);
        }
        return path;
    }
}
