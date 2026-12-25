// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Buffers.Binary;
using System.IO.Compression;
using SalPDF.Core.Editing;
using SalPDF.Core.Imaging;
using SalPDF.Engine;
using SalPDF.Engine.MuPdf;
using Xunit;

namespace SalPDF.Core.Tests.Imaging;

/// <summary>Enhance scan: white paper, no specks, straight lines, black-and-white text, the page size kept.</summary>
public sealed class ScanEnhanceTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("salpdf-scan-").FullName;
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private const int W = 600, H = 400;

    /// <summary>
    /// A poor scan at 150 dpi: yellowed paper that darkens towards the right (a shadow), faint grey "text" bars slanted
    /// by <paramref name="slant"/> degrees, pepper specks and a blue tint.
    /// </summary>
    private static PdfBitmap Scan(double slant = 0, bool specks = true)
    {
        var pixels = new byte[W * H * 4];
        var tan = Math.Tan(slant * Math.PI / 180);
        for (var y = 0; y < H; y++)
            for (var x = 0; x < W; x++)
            {
                var paper = 235 - 70.0 * x / W; // 235 → 165: shadow
                var ink = IsText(x, y, tan);
                var value = ink ? paper * 0.45 : paper;
                var p = (y * W + x) * 4;
                pixels[p] = (byte)Math.Clamp(value * 0.80, 0, 255); // B: yellow paper
                pixels[p + 1] = (byte)Math.Clamp(value * 0.97, 0, 255); // G
                pixels[p + 2] = (byte)Math.Clamp(value, 0, 255); // R
                pixels[p + 3] = 255;
            }
        if (specks)
            foreach (var (x, y) in Specks())
            {
                var p = (y * W + x) * 4;
                pixels[p] = pixels[p + 1] = pixels[p + 2] = 20;
            }
        return new PdfBitmap(W, H, W * 4, pixels);
    }

    /// <summary>Five lines of "words": bars 6 px high, 30 px long, 10 px apart, starting at x = 40.</summary>
    private static bool IsText(int x, int y, double tan)
    {
        if (x < 40 || x > 560) return false;
        var baseY = y - (x - W / 2) * tan;
        for (var line = 0; line < 5; line++)
        {
            var top = 80 + line * 50;
            if (baseY >= top && baseY < top + 6) return (x - 40) % 40 < 30;
        }
        return false;
    }

    private static IEnumerable<(int X, int Y)> Specks()
    {
        for (var i = 0; i < 60; i++) yield return (13 + i * 97 % (W - 26), 20 + i * 53 % 40); // in the top margin
    }

    private static double Share(ScanImage image, Func<int, int, bool> where, Func<byte, bool> test)
    {
        int total = 0, hits = 0;
        for (var y = 0; y < image.Height; y++)
            for (var x = 0; x < image.Width; x++)
                if (where(x, y))
                {
                    total++;
                    if (test(image.Pixels[y * image.Width + x])) hits++;
                }
        return (double)hits / total;
    }

    [Fact]
    public void BlackAndWhite_MakesThePaperWhite_TheTextBlack_AndRemovesSpecks()
    {
        var result = ScanFilter.Enhance(Scan(), ScanEnhanceOptions.Text with { Deskew = false }, 150, Ct);

        Assert.True(result.IsBilevel);
        Assert.Equal(1, result.Channels);
        Assert.All(result.Pixels, v => Assert.True(v is 0 or 255));
        // Paper, also in the shadow on the right.
        Assert.True(Share(result, (x, y) => y > 70 && !Near(x, y), v => v == 255) > 0.995);
        Assert.True(Share(result, (x, y) => x > 450 && y > 70 && !Near(x, y), v => v == 255) > 0.99);
        // Text: the middle of every bar is black.
        Assert.True(Share(result, (x, y) => IsText(x, y, 0) && IsText(x, y - 2, 0) && IsText(x, y + 2, 0) && IsText(x - 2, y, 0) && IsText(x + 2, y, 0), v => v == 0) > 0.98);
        // Specks in the margin are gone.
        Assert.True(Share(result, (_, y) => y < 70, v => v == 255) > 0.999);

        static bool Near(int x, int y) => Enumerable.Range(-3, 7).Any(d => IsText(x + d, y, 0) || IsText(x, y + d, 0));
    }

    [Fact]
    public void WithoutDespeckle_TheSpecksStay()
    {
        var result = ScanFilter.Enhance(Scan(), ScanEnhanceOptions.Text with { Deskew = false, Despeckle = false }, 150, Ct);
        Assert.True(Share(result, (_, y) => y < 70, v => v == 0) > 0);
    }

    [Fact]
    public void Grayscale_WhitensThePaper_AndKeepsDarkText()
    {
        var result = ScanFilter.Enhance(Scan(), ScanEnhanceOptions.Gray with { Deskew = false }, 150, Ct);

        Assert.False(result.IsBilevel);
        Assert.Equal(1, result.Channels);
        Assert.True(Share(result, (x, y) => y > 70 && !IsText(x, y, 0) && !IsText(x, y - 3, 0) && !IsText(x, y + 3, 0), v => v >= 240) > 0.97);
        Assert.True(Share(result, (x, y) => IsText(x, y, 0) && IsText(x, y - 2, 0) && IsText(x, y + 2, 0), v => v <= 110) > 0.9);
        // The median filter removed the single-pixel specks.
        Assert.True(Share(result, (_, y) => y < 70, v => v < 128) < 0.0005);
    }

    [Fact]
    public void Color_KeepsColour_ButMakesTintedPaperNeutral()
    {
        var page = Scan(specks: false);
        // A red stamp.
        for (var y = 300; y < 340; y++)
            for (var x = 400; x < 480; x++)
            {
                var p = (y * W + x) * 4;
                (page.Pixels[p], page.Pixels[p + 1], page.Pixels[p + 2]) = ((byte)40, (byte)40, (byte)200);
            }
        var result = ScanFilter.Enhance(page, ScanEnhanceOptions.Color with { Deskew = false }, 150, Ct);

        Assert.Equal(3, result.Channels);
        int Pixel(int x, int y, int c) => result.Pixels[(y * W + x) * 3 + c];
        // Paper: white and neutral (no yellow left).
        Assert.InRange(Pixel(20, 200, 0), 245, 255);
        Assert.InRange(Pixel(20, 200, 0) - Pixel(20, 200, 2), -3, 3);
        // Stamp: still clearly red.
        Assert.True(Pixel(440, 320, 0) > 150 && Pixel(440, 320, 1) < 100 && Pixel(440, 320, 2) < 100,
            $"stamp {Pixel(440, 320, 0)},{Pixel(440, 320, 1)},{Pixel(440, 320, 2)}");
    }

    [Theory]
    [InlineData(2.0)]
    [InlineData(-3.0)]
    [InlineData(0.0)]
    public void Deskew_FindsTheSlant_AndStraightensIt(double slant)
    {
        var gray = ScanFilter.Enhance(Scan(slant, specks: false), ScanEnhanceOptions.Gray with { Deskew = false, CleanBackground = false, Contrast = ScanContrast.Off, Sharpen = false, Despeckle = false }, 150, Ct);
        var found = ScanFilter.SkewAngle(gray.Pixels, W, H, 150);
        TestContext.Current.TestOutputHelper?.WriteLine($"found {found}");
        Assert.InRange(found, slant - 0.15, slant + 0.15);

        var straightened = ScanFilter.Enhance(Scan(slant, specks: false), ScanEnhanceOptions.Gray, 150, Ct);
        var rest = ScanFilter.SkewAngle(straightened.Pixels, W, H, 150);
        Assert.True(Math.Abs(rest) < 0.15, $"found {found}, after {rest}, at 300: {ScanFilter.SkewAngle(straightened.Pixels, W, H, 300)}");
    }

    // ----------------------------------------------------------------------------------- the edges after straightening

    private const int SheetW = 700, SheetH = 900;
    private const double Slant = 3.4;

    /// <summary>
    /// A whole sheet of cream paper (#E9DFC6) at 150 dpi, darker towards the left, its text slanted by <paramref name="slant"/>:
    /// straightened, the corners and the sides show places the scanner never saw.
    /// </summary>
    private static PdfBitmap CreamSheet(double slant)
    {
        var pixels = new byte[SheetW * SheetH * 4];
        var (sin, cos) = Math.SinCos(slant * Math.PI / 180);
        for (var y = 0; y < SheetH; y++)
            for (var x = 0; x < SheetW; x++)
            {
                double dx = x - SheetW / 2.0, dy = y - SheetH / 2.0;
                var ink = IsSheetText(dx * cos + dy * sin + SheetW / 2.0, dy * cos - dx * sin + SheetH / 2.0);
                var light = Math.Min(1, 0.68 + 0.32 * x / (0.35 * SheetW)) * (ink ? 0.2 : 1); // 0.68 → 1: a soft shadow
                var p = (y * SheetW + x) * 4;
                pixels[p] = (byte)(0xC6 * light);
                pixels[p + 1] = (byte)(0xDF * light);
                pixels[p + 2] = (byte)(0xE9 * light);
                pixels[p + 3] = 255;
            }
        return new PdfBitmap(SheetW, SheetH, SheetW * 4, pixels);
    }

    /// <summary>The text of the sheet once it is straight: lines of "words" 6 px high, in the middle of the page up to 8 px from
    /// the sides, higher and lower as close to the places without paper as fits.</summary>
    private static bool IsSheetText(double x, double y)
    {
        var line = (int)Math.Floor((y - 80) / 40);
        if (line is < 0 or > 18 || y - 80 - line * 40 >= 6) return false;
        var margin = 8 + Math.Abs(y - SheetH / 2.0) * Math.Tan(Slant * Math.PI / 180);
        return x >= margin && x < SheetW - margin && (x - margin) % 40 < 30;
    }

    private static bool NearSheetText(int x, int y, int distance)
    {
        for (var dy = -distance; dy <= distance; dy++)
            for (var dx = -distance; dx <= distance; dx++)
                if (IsSheetText(x + dx, y + dy)) return true;
        return false;
    }

    /// <summary>In the middle of a word, so the soft edge of the letters does not count.</summary>
    private static bool InSheetText(int x, int y) =>
        IsSheetText(x - 2, y - 2) && IsSheetText(x + 2, y - 2) && IsSheetText(x - 2, y + 2) && IsSheetText(x + 2, y + 2);

    [Theory]
    [InlineData(ScanColorMode.BlackAndWhite, Slant)]
    [InlineData(ScanColorMode.BlackAndWhite, -Slant)]
    [InlineData(ScanColorMode.Grayscale, Slant)]
    [InlineData(ScanColorMode.Grayscale, -Slant)]
    [InlineData(ScanColorMode.Color, Slant)]
    [InlineData(ScanColorMode.Color, -Slant)]
    public void Deskew_LeavesCleanEdges_AndKeepsTheTextNextToThem(ScanColorMode mode, double slant)
    {
        var options = mode switch
        {
            ScanColorMode.Color => ScanEnhanceOptions.Color,
            ScanColorMode.Grayscale => ScanEnhanceOptions.Gray,
            _ => ScanEnhanceOptions.Text,
        };
        var result = ScanFilter.Enhance(CreamSheet(slant), options, 150, Ct);

        int darkest = 255, marks = 0, words = 0, lost = 0;
        for (var y = 0; y < SheetH; y++)
            for (var x = 0; x < SheetW; x++)
            {
                var i = (y * SheetW + x) * result.Channels;
                var value = result.Channels == 1 ? result.Pixels[i] : Math.Min(result.Pixels[i], Math.Min(result.Pixels[i + 1], result.Pixels[i + 2]));
                if (!NearSheetText(x, y, 5))
                {
                    darkest = Math.Min(darkest, value);
                    if (value < 225) marks++;
                }
                else if (InSheetText(x, y))
                {
                    words++;
                    if (value > 100) lost++;
                }
            }
        TestContext.Current.TestOutputHelper?.WriteLine($"darkest paper {darkest}, paper below 225: {marks}, text lost {lost} of {words}");
        Assert.True(marks == 0, $"{marks} pixels of the paper are not white, the darkest {darkest}");
        Assert.True(lost <= words / 100, $"{lost} of {words} pixels of the text are gone");
    }

    /// <summary>A dark strip of the scanner's bed beside the sheet stays a strip: the corner next to it is filled with paper.</summary>
    [Theory]
    [InlineData(ScanColorMode.Grayscale)]
    [InlineData(ScanColorMode.Color)]
    public void Deskew_DoesNotSpreadTheDarkBedOfTheScanner(ScanColorMode mode)
    {
        var page = CreamSheet(Slant);
        for (var y = 0; y < SheetH; y++)
            page.Pixels.AsSpan((y * SheetW) * 4, 40 * 4).Fill(12);

        var result = ScanFilter.Enhance(page, new ScanEnhanceOptions(mode), 150, Ct);

        // At the bottom left about 25 pixels were never scanned.
        for (var x = 0; x < 15; x++)
            Assert.True(result.Pixels[((SheetH - 10) * SheetW + x) * result.Channels] >= 225, $"dark at {x}");
    }

    [Fact]
    public void Filters_HandleTinyAndBlankImages()
    {
        var blank = new PdfBitmap(3, 2, 12, Enumerable.Repeat((byte)255, 24).ToArray());
        foreach (var options in (ScanEnhanceOptions[])[ScanEnhanceOptions.Text, ScanEnhanceOptions.Gray, ScanEnhanceOptions.Color])
        {
            var result = ScanFilter.Enhance(blank, options, 300, Ct);
            Assert.Equal(3, result.Width);
            Assert.Equal(2, result.Height);
            Assert.All(result.Pixels, v => Assert.Equal(255, v));
        }
    }

    [Fact]
    public void Enhance_IsCancellable()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => ScanFilter.Enhance(Scan(), ScanEnhanceOptions.Text, 150, cts.Token));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Png_IsValid_WithTheResolution_AndThePixels(bool bilevel)
    {
        var pixels = new byte[13 * 5];
        for (var i = 0; i < pixels.Length; i++) pixels[i] = bilevel ? (byte)(i % 3 == 0 ? 0 : 255) : (byte)(i * 7);
        var image = new ScanImage(13, 5, 1, pixels) { IsBilevel = bilevel };
        using var stream = new MemoryStream();
        PngWriter.Write(image, 300, stream);
        var png = stream.ToArray();

        Assert.Equal(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }, png[..8]);
        var chunks = Chunks(png).ToDictionary(c => c.Type, c => c.Data);
        Assert.Equal(13, BinaryPrimitives.ReadInt32BigEndian(chunks["IHDR"]));
        Assert.Equal(5, BinaryPrimitives.ReadInt32BigEndian(chunks["IHDR"].AsSpan(4)));
        Assert.Equal(bilevel ? 1 : 8, chunks["IHDR"][8]);
        Assert.Equal(11811, BinaryPrimitives.ReadInt32BigEndian(chunks["pHYs"])); // 300 dpi in pixels per metre
        Assert.Equal(1, chunks["pHYs"][8]);

        using var inflate = new ZLibStream(new MemoryStream(chunks["IDAT"]), CompressionMode.Decompress);
        using var raw = new MemoryStream();
        inflate.CopyTo(raw);
        var rows = raw.ToArray();
        var rowBytes = bilevel ? 2 : 13;
        Assert.Equal(5 * (rowBytes + 1), rows.Length);
        var previous = new byte[rowBytes];
        for (var y = 0; y < 5; y++)
        {
            var row = rows.AsSpan(y * (rowBytes + 1) + 1, rowBytes).ToArray();
            if (rows[y * (rowBytes + 1)] == 2)
                for (var i = 0; i < rowBytes; i++) row[i] = (byte)(row[i] + previous[i]);
            for (var x = 0; x < 13; x++)
            {
                var value = bilevel ? ((row[x >> 3] >> (7 - (x & 7))) & 1) * 255 : row[x];
                Assert.Equal(pixels[y * 13 + x], value);
            }
            previous = row;
        }
    }

    private static IEnumerable<(string Type, byte[] Data)> Chunks(byte[] png)
    {
        for (var at = 8; at < png.Length;)
        {
            var length = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(at));
            var type = System.Text.Encoding.ASCII.GetString(png, at + 4, 4);
            var data = png[(at + 8)..(at + 8 + length)];
            var crc = BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(at + 8 + length));
            Assert.Equal(Crc(png.AsSpan(at + 4, 4 + length)), crc);
            yield return (type, data);
            at += 12 + length;
        }
    }

    private static uint Crc(ReadOnlySpan<byte> data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in data)
        {
            crc ^= b;
            for (var k = 0; k < 8; k++) crc = (crc & 1) != 0 ? 0xEDB88320u ^ (crc >> 1) : crc >> 1;
        }
        return crc ^ 0xFFFFFFFFu;
    }

    // --------------------------------------------------------------------------------------------- real engine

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

    [Fact]
    public async Task EnhanceAsync_ReplacesTheChosenPages_KeepsTheirSize_AndCopiesTheOthers()
    {
        using var engine = CreateEngine();
        var pdf = new SyntheticPdf();
        pdf.AddPage(595, 842).Text("Scanned invoice", 60, 80, 24).Image(60, 120, 400, 300, 800, 600, (x, y) => (byte)(200 - x / 8 + (x % 50 < 30 && y % 60 < 10 ? -120 : 0)));
        pdf.AddPage(842, 595).Text("Typed page", 60, 80, 24);
        var source = pdf.Save(Path.Combine(_dir, "in.pdf"));
        var pages = await PdfComposer.ReadPagesAsync(engine, new PdfSource(source), Ct);
        var destination = Path.Combine(_dir, "out.pdf");
        var reports = new List<double>();

        await ScanEnhancer.EnhanceAsync(engine, pages, [0], ScanEnhanceOptions.Text with { Dpi = 150 }, destination,
            new SyncProgress(reports.Add), Ct);

        using var result = engine.Open(destination);
        Assert.Equal(2, result.PageCount);
        // Within one pixel at 150 dpi (0.48 pt): the image has whole pixels.
        Assert.Equal(595, result.GetPageSize(0).Width, 0.5);
        Assert.Equal(842, result.GetPageSize(0).Height, 0.5);
        Assert.Equal(842, result.GetPageSize(1).Width, 0.01);
        // Page 1 is now an image (no text layer); page 2 still has its text.
        Assert.Equal("", result.ExtractText(0).GetText().Trim());
        Assert.Contains("Typed page", result.ExtractText(1).GetText(), StringComparison.Ordinal);
        Assert.Single(result.ExtractImages(0));
        Assert.Equal(1.0, reports[^1]);
        Assert.Empty(Directory.GetFiles(_dir, ".*"));

        // The page looks like the original: the title is still black, the paper white.
        var page = result.Render(0, 72, Ct);
        Assert.True(Dark(page, 60, 62, 300, 82) > 0.05);
        Assert.True(Dark(page, 470, 500, 580, 800) < 0.001);
    }

    [Fact]
    public async Task EnhanceAsync_RejectsBadArguments()
    {
        using var engine = CreateEngine();
        var pdf = new SyntheticPdf();
        pdf.AddPage().Text("x", 10, 10, 10);
        var source = pdf.Save(Path.Combine(_dir, "in.pdf"));
        var pages = await PdfComposer.ReadPagesAsync(engine, new PdfSource(source), Ct);
        var destination = Path.Combine(_dir, "out.pdf");
        await Assert.ThrowsAsync<ArgumentException>(() => ScanEnhancer.EnhanceAsync(engine, pages, [], ScanEnhanceOptions.Text, destination, null, Ct));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => ScanEnhancer.EnhanceAsync(engine, pages, [3], ScanEnhanceOptions.Text, destination, null, Ct));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => ScanEnhancer.EnhanceAsync(engine, pages, [0], ScanEnhanceOptions.Text with { Dpi = 1200 }, destination, null, Ct));
        Assert.False(File.Exists(destination));
    }

    private static double Dark(PdfBitmap page, int left, int top, int right, int bottom)
    {
        int dark = 0, total = 0;
        for (var y = top; y < Math.Min(bottom, page.Height); y++)
            for (var x = left; x < Math.Min(right, page.Width); x++)
            {
                total++;
                if (page.Pixels[y * page.Stride + x * 4 + 1] < 100) dark++;
            }
        return (double)dark / total;
    }

    private sealed class SyncProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }
}
