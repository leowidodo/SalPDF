// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using DocumentFormat.OpenXml.Packaging;
using SalPDF.Core;
using SalPDF.Core.Editing;
using SalPDF.Engine.MuPdf;
using Xunit;
using DW = DocumentFormat.OpenXml.Drawing.Wordprocessing;
using V = DocumentFormat.OpenXml.Vml;

namespace SalPDF.Conversion.Tests;

/// <summary>
/// The Word rules of rules.json on a self-made page: text sitting on ruled lines, a vertical rule next to the text, a
/// vector logo and a raster logo. Off, the page is converted as in 0.28 (the lines are cut where text was erased);
/// on, the lines stay whole and both logos are pictures of their own.
/// </summary>
public sealed partial class WordRulesTests : IDisposable
{
    private const double PageWidth = 595, PageHeight = 842;

    /// <summary>Ruled lines of the test page in PDF points (x1, y1, x2, y2), origin bottom-left.</summary>
    private static readonly (double X1, double Y1, double X2, double Y2)[] Lines =
    [
        (60, 649, 535, 649), (60, 619, 535, 619), (60, 589, 535, 589), (250, 580, 250, 665),
    ];

    private readonly string _temp = Directory.CreateTempSubdirectory("salpdf-rules-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_temp, recursive: true); }
        catch (IOException) { }
    }

    [Fact]
    public void RulesFile_CategoriesInheritTheDefaultProfile_AndTyposAreErrors()
    {
        Assert.True(ConversionRules.Version >= 3);
        Assert.True(ConversionRules.Default.WordKeepRuleLines && ConversionRules.Default.WordSeparateGraphics);
        Assert.Equal(ConversionRules.Default, ConversionRules.For("no-such-category"));
        using var json = new MemoryStream(Encoding.UTF8.GetBytes(
            """{ "version": 3, "profiles": { "default": { "WordKeepRuleLines": true }, "table": { "WordSeparateGraphics": true } } }"""));
        var file = ConversionRules.Parse(json);
        Assert.Equal(3, file.Version);
        var table = file.Overrides["table"](file.Profiles["default"]);
        Assert.True(table.WordKeepRuleLines);
        Assert.True(table.WordSeparateGraphics);
        using var typo = new MemoryStream(Encoding.UTF8.GetBytes("""{ "version": 1, "profiles": { "default": { "WordKeepRuleLine": true } } }"""));
        Assert.Throws<FormatException>(() => ConversionRules.Parse(typo));
    }

    [Fact]
    public async Task Word_RulesOff_IsThePortedConversion()
    {
        using var engine = Engine();
        var page = await ConvertAsync(engine, ConversionRules.None);
        Assert.Equal(0, page.Pictures);
        // Erasing the text cut the lines: the reason for the rule.
        Assert.True(Lines.Min(page.VisibleFraction) < 0.9, $"visible: {string.Join(", ", Lines.Select(page.VisibleFraction))}");
    }

    [Fact]
    public async Task Word_KeepRuleLines_LinesStayWhole()
    {
        using var engine = Engine();
        var page = await ConvertAsync(engine, ConversionRules.None with { WordKeepRuleLines = true });
        foreach (var line in Lines)
            Assert.True(page.VisibleFraction(line) >= 0.98, $"line {line}: {page.VisibleFraction(line):0.000} visible");
        Assert.True(page.TextLeftInBackground < 0.002, $"text left in the background: {page.TextLeftInBackground:0.0000}");
    }

    [Fact]
    public async Task Word_SeparateGraphics_LogosArePicturesOfTheirOwn()
    {
        using var engine = Engine();
        var page = await ConvertAsync(engine, ConversionRules.None with { WordSeparateGraphics = true });
        Assert.Equal(2, page.Pictures);
        Assert.True(page.InkIn(60, 742, 110, 792) < 0.01, "raster logo removed from the background");
        Assert.True(page.InkIn(480, 742, 530, 792) < 0.01, "vector logo removed from the background");
    }

    private static MuPdfEngine Engine()
    {
        if (!MuPdfEngine.IsAvailable)
        {
            Assert.False(Environment.GetEnvironmentVariable("SALPDF_REQUIRE_MUPDF") == "1", "salpdf_mupdf missing");
            Assert.Skip("Native salpdf_mupdf library not found.");
        }
        return new MuPdfEngine();
    }

    [Fact]
    public async Task Word_SolidHairlines_ThinLinesBecomeTwoPixelsAndDark()
    {
        using var engine = Engine();
        var thin = await ConvertAsync(engine, ConversionRules.None, lineWidth: 0.2);
        var solid = await ConvertAsync(engine, ConversionRules.None with { WordSolidHairlines = true }, lineWidth: 0.2);
        // Across the rule at y = 589, well away from any text.
        Assert.True(thin.ThicknessAcross(400, 589) <= 1, $"source hairline: {thin.ThicknessAcross(400, 589)} px");
        Assert.True(solid.ThicknessAcross(400, 589) >= 2, $"solid hairline: {solid.ThicknessAcross(400, 589)} px");
        Assert.True(solid.ThicknessAcross(400, 589) <= 3);
    }

    [Fact]
    public async Task Word_SplitPictures_ALogoBesideItsNameBecomesTwoPictures()
    {
        using var engine = Engine();
        var whole = await ConvertAsync(engine, ConversionRules.None with { WordSeparateGraphics = true }, splitLogo: true);
        var split = await ConvertAsync(engine, ConversionRules.None with { WordSeparateGraphics = true, WordSplitPictures = true }, splitLogo: true);
        Assert.Equal(2, whole.Pictures); // raster (logo + name) and the vector logo
        Assert.Equal(3, split.Pictures);
    }

    private async Task<WordPage> ConvertAsync(MuPdfEngine engine, ConversionRules rules, double lineWidth = 0.75, bool splitLogo = false)
    {
        var source = Path.Combine(_temp, $"ruled-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(source, RuledPagePdf(lineWidth, splitLogo));
        var pages = await PdfComposer.ReadPagesAsync(engine, new PdfSource(source), TestContext.Current.CancellationToken);
        var output = Path.Combine(_temp, $"out-{Guid.NewGuid():N}.docx");
        await PdfConverter.ConvertAsync(engine, pages, OfficeFormat.Word, output, rules: rules,
            cancellationToken: TestContext.Current.CancellationToken);
        return WordPage.Read(output);
    }

    /// <summary>The page as Word shows it: background bitmap, pictures over it, white-filled text boxes over both.</summary>
    private sealed partial class WordPage
    {
        private readonly byte[] _rgb;
        private readonly int _width, _height;
        private readonly List<(double Left, double Top, double Right, double Bottom)> _covers;

        private WordPage(byte[] rgb, int width, int height, int pictures, List<(double, double, double, double)> covers)
        {
            _rgb = rgb;
            _width = width;
            _height = height;
            Pictures = pictures;
            _covers = covers;
        }

        /// <summary>Anchored pictures other than the page background.</summary>
        public int Pictures { get; }

        /// <summary>Share of the text area that is still dark in the background (the text itself is editable on top).</summary>
        public double TextLeftInBackground => InkIn(62, 652, 230, 660);

        public static WordPage Read(string docx)
        {
            using var document = WordprocessingDocument.Open(docx, false);
            var main = document.MainDocumentPart!;
            var anchors = main.Document!.Descendants<DW.Anchor>().ToList();
            var background = anchors.Single(a => a.BehindDoc?.Value == true);
            var id = background.Descendants<DocumentFormat.OpenXml.Drawing.Blip>().Single().Embed!.Value!;
            using var stream = main.GetPartById(id).GetStream();
            using var bytes = new MemoryStream();
            stream.CopyTo(bytes);
            var (rgb, width, height) = DecodePng(bytes.ToArray());
            var covers = main.Document.Descendants<V.Shape>().Where(s => s.Filled?.Value == true)
                .Select(s => Box(s.Style!.Value!)).ToList();
            return new WordPage(rgb, width, height, anchors.Count - 1, covers);
        }

        /// <summary>Fraction of a ruled line (PDF points) that is drawn and not hidden by a white text box.</summary>
        public double VisibleFraction((double X1, double Y1, double X2, double Y2) line)
        {
            var horizontal = Math.Abs(line.Y1 - line.Y2) < 0.01;
            var length = horizontal ? line.X2 - line.X1 : line.Y2 - line.Y1;
            var steps = (int)(length * 2);
            var visible = 0;
            for (var i = 2; i < steps - 2; i++)
            {
                var x = horizontal ? line.X1 + i / 2.0 : line.X1;
                var y = horizontal ? line.Y1 : line.Y1 + i / 2.0;
                var top = PageHeight - y;
                if (_covers.Any(c => x >= c.Left && x <= c.Right && top >= c.Top && top <= c.Bottom)) continue;
                if (DarkNear(x, top)) visible++;
            }
            return visible / (double)(steps - 4);
        }

        /// <summary>Dark pixels across a horizontal line at (x, y) in PDF points, counted around it.</summary>
        public int ThicknessAcross(double x, double y)
        {
            int px = Px(x, _width, PageWidth), py = Px(PageHeight - y, _height, PageHeight);
            var count = 0;
            for (var dy = -6; dy <= 6; dy++)
            {
                var o = ((py + dy) * _width + px) * 3;
                if (_rgb[o] + _rgb[o + 1] + _rgb[o + 2] < 400) count++;
            }
            return count;
        }

        /// <summary>Share of dark pixels in a rectangle given in PDF points.</summary>
        public double InkIn(double x1, double y1, double x2, double y2)
        {
            int left = Px(x1, _width, PageWidth), right = Px(x2, _width, PageWidth);
            int top = Px(PageHeight - y2, _height, PageHeight), bottom = Px(PageHeight - y1, _height, PageHeight);
            var dark = 0;
            for (var y = top; y < bottom; y++)
                for (var x = left; x < right; x++)
                    if (Dark(x, y)) dark++;
            return dark / (double)Math.Max(1, (right - left) * (bottom - top));
        }

        private bool DarkNear(double x, double top)
        {
            int px = Px(x, _width, PageWidth), py = Px(top, _height, PageHeight);
            for (var dy = -3; dy <= 3; dy++)
                for (var dx = -3; dx <= 3; dx++)
                    if (Dark(Math.Clamp(px + dx, 0, _width - 1), Math.Clamp(py + dy, 0, _height - 1))) return true;
            return false;
        }

        private bool Dark(int x, int y)
        {
            var o = (y * _width + x) * 3;
            return _rgb[o] + _rgb[o + 1] + _rgb[o + 2] < 600;
        }

        private static int Px(double points, int pixels, double size) => Math.Clamp((int)Math.Round(points / size * pixels), 0, pixels);

        private static (double, double, double, double) Box(string style)
        {
            double Get(string name) => double.Parse(StyleValue().Matches(style).Single(m => m.Groups[1].Value == name).Groups[2].Value,
                CultureInfo.InvariantCulture);
            var left = Get("margin-left");
            var top = Get("margin-top");
            return (left, top, left + Get("width"), top + Get("height"));
        }

        [GeneratedRegex(@"(margin-left|margin-top|width|height):([0-9.]+)pt")]
        private static partial Regex StyleValue();

        /// <summary>PNG as written by the conversion (8-bit RGB or RGBA, filter 0), composited on white.</summary>
        private static (byte[] Rgb, int Width, int Height) DecodePng(byte[] png)
        {
            int width = 0, height = 0, channels = 0;
            using var idat = new MemoryStream();
            for (var at = 8; at < png.Length;)
            {
                var length = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(at));
                var type = Encoding.ASCII.GetString(png, at + 4, 4);
                var data = png.AsSpan(at + 8, length);
                if (type == "IHDR")
                {
                    width = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(data);
                    height = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(data[4..]);
                    channels = data[9] == 6 ? 4 : 3;
                }
                else if (type == "IDAT") idat.Write(data);
                at += 12 + length;
            }
            idat.Position = 0;
            using var inflate = new ZLibStream(idat, CompressionMode.Decompress);
            using var raw = new MemoryStream();
            inflate.CopyTo(raw);
            var bytes = raw.ToArray();
            var rgb = new byte[width * height * 3];
            for (var y = 0; y < height; y++)
            {
                var row = y * (width * channels + 1);
                Assert.Equal(0, bytes[row]);
                for (var x = 0; x < width; x++)
                {
                    var s = row + 1 + x * channels;
                    var alpha = channels == 4 ? bytes[s + 3] : 255;
                    for (var c = 0; c < 3; c++)
                        rgb[(y * width + x) * 3 + c] = (byte)((bytes[s + c] * alpha + 255 * (255 - alpha)) / 255);
                }
            }
            return (rgb, width, height);
        }
    }

    /// <summary>One A4 page: three labelled lines with their text just above the rule, a vertical rule close to the text,
    /// a 16 × 16 grey raster logo (top left) and a red vector logo (top right).</summary>
    /// <param name="splitLogo">The raster logo is 64 × 16: a block, a blank gap, a block (a logo beside its name).</param>
    private static byte[] RuledPagePdf(double lineWidth, bool splitLogo)
    {
        var content = string.Join("\n",
            splitLogo ? "q 200 0 0 50 60 742 cm /Im1 Do Q" : "q 50 0 0 50 60 742 cm /Im1 Do Q",
            "0.8 0.1 0.1 rg 480 742 50 50 re f 1 1 1 rg 490 752 m 520 752 l 505 782 l h f",
            string.Create(CultureInfo.InvariantCulture, $"0 0 0 rg 0 0 0 RG {lineWidth} w"),
            "BT /F1 11 Tf 60 652 Td (Nama lengkap: Contoh Pemohon) Tj ET",
            "BT /F1 11 Tf 60 622 Td (Alamat: Jalan Sampel Nomor 12) Tj ET",
            "BT /F1 11 Tf 60 592 Td (Tanggal: 05-12-2026) Tj ET",
            string.Join("\n", Lines.Select(l => string.Create(CultureInfo.InvariantCulture, $"{l.X1} {l.Y1} m {l.X2} {l.Y2} l S"))),
            "BT /F1 11 Tf 260 652 Td (Keterangan tambahan) Tj ET");
        var logoWidth = splitLogo ? 64 : 16;
        var logo = new byte[logoWidth * 16];
        for (var i = 0; i < logo.Length; i++)
            logo[i] = splitLogo && i % logoWidth is >= 16 and < 28 ? (byte)255 : (byte)((i / logoWidth + i % logoWidth) % 4 == 0 ? 30 : 110);
        var objects = new List<byte[]>
        {
            Ascii("<< /Type /Catalog /Pages 2 0 R >>"),
            Ascii("<< /Type /Pages /Kids [3 0 R] /Count 1 >>"),
            Ascii("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Contents 4 0 R " +
                  "/Resources << /Font << /F1 5 0 R >> /XObject << /Im1 6 0 R >> >> >>"),
            Stream("", Ascii(content)),
            Ascii("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>"),
            Stream($"/Type /XObject /Subtype /Image /Width {logoWidth} /Height 16 /ColorSpace /DeviceGray /BitsPerComponent 8", logo),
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
