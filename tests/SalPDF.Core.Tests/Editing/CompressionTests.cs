// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using SalPDF.Core.Editing;
using SalPDF.Engine;
using SalPDF.Engine.MuPdf;
using Xunit;

namespace SalPDF.Core.Tests.Editing;

/// <summary>Compress PDF: images downsampled and re-encoded, metadata removed, text and password kept.</summary>
public sealed class CompressionTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("salpdf-compress-").FullName;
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

    /// <summary>
    /// A page with a title and a photo-like 1200 x 1200 pixel picture (soft shading with grain, stored losslessly as
    /// a camera or scanner app might) shown 200 pt wide: 432 pixels per inch.
    /// </summary>
    private string PicturePdf(string name)
    {
        var pdf = new SyntheticPdf().WithInfo("Title", "Secret title");
        pdf.AddPage().Text("Annual report", 60, 80, 24).Image(60, 120, 200, 200, 1200, 1200, Photo);
        return pdf.Save(PathFor(name));

        static byte Photo(int x, int y)
        {
            var shade = 128 + 80 * Math.Sin(x / 90.0) * Math.Cos(y / 130.0);
            var grain = (int)((uint)(x * 73856093 ^ y * 19349663) % 25) - 12;
            return (byte)Math.Clamp(shade + grain, 0, 255);
        }
    }

    private static string Text(MuPdfEngine engine, string path, string? password = null)
    {
        using var document = engine.Open(path, password);
        return document.ExtractText(0).GetText().Trim();
    }

    private static async Task<long> CompressAsync(MuPdfEngine engine, string source, string destination,
        PdfCompressionOptions options, string? password = null)
    {
        var pages = await PdfComposer.ReadPagesAsync(engine, new PdfSource(source), Ct);
        await PdfComposer.CompressAsync(engine, pages, destination, options, password, cancellationToken: Ct);
        return new FileInfo(destination).Length;
    }

    [Fact]
    public async Task Presets_MakeAPictureSmaller_AndKeepTheText()
    {
        using var engine = CreateEngine();
        var source = PicturePdf("in.pdf");
        var pages = await PdfComposer.ReadPagesAsync(engine, new PdfSource(source), Ct);
        await PdfComposer.WriteAsync(engine, pages, PathFor("plain.pdf"), cancellationToken: Ct);
        var plain = new FileInfo(PathFor("plain.pdf")).Length;

        var lossless = await CompressAsync(engine, source, PathFor("lossless.pdf"), CompressionPresets.Lossless);
        var high = await CompressAsync(engine, source, PathFor("high.pdf"), CompressionPresets.HighQuality);
        var balanced = await CompressAsync(engine, source, PathFor("balanced.pdf"), CompressionPresets.Balanced);
        var smallest = await CompressAsync(engine, source, PathFor("smallest.pdf"), CompressionPresets.Smallest);

        Assert.True(lossless <= plain, $"lossless {lossless} > plain {plain}");
        Assert.True(high < plain, $"high {high} >= plain {plain}");
        Assert.True(balanced < high, $"balanced {balanced} >= high {high}");
        Assert.True(smallest < balanced, $"smallest {smallest} >= balanced {balanced}");
        Assert.True(balanced * 3 < plain, $"balanced {balanced} vs plain {plain}");
        foreach (var name in new[] { "lossless.pdf", "high.pdf", "balanced.pdf", "smallest.pdf" })
            Assert.Equal("Annual report", Text(engine, PathFor(name)));
    }

    [Fact]
    public async Task Compress_KeepsTheOpenPassword()
    {
        using var engine = CreateEngine();
        await CompressAsync(engine, PicturePdf("in.pdf"), PathFor("out.pdf"), CompressionPresets.Balanced, "Correct-Horse-9");
        Assert.Throws<PdfPasswordException>(() => engine.Open(PathFor("out.pdf")).Dispose());
        Assert.Equal("Annual report", Text(engine, PathFor("out.pdf"), "Correct-Horse-9"));
    }

    [Fact]
    public void RemoveMetadata_RemovesTheDocumentInformation_OnlyWhenAsked()
    {
        using var engine = CreateEngine();
        var source = PicturePdf("in.pdf");
        foreach (var remove in new[] { false, true })
        {
            var output = PathFor($"metadata-{remove}.pdf");
            using (var document = engine.Open(source))
            {
                document.Compress(new PdfCompressionOptions { RemoveMetadata = remove });
                document.Save(output, new PdfSaveOptions { DeduplicateStreams = true });
            }
            using var saved = engine.Open(output);
            Assert.Equal(remove ? null : "Secret title", NullIfEmpty(saved.GetMetadata("Title")));
            Assert.Equal("Annual report", saved.ExtractText(0).GetText().Trim());
        }

        static string? NullIfEmpty(string? value) => string.IsNullOrEmpty(value) ? null : value;
    }

    [Fact]
    public async Task EditSession_SaveCompressed_ContinuesOnTheFileOnlyWhenItReplacedIt()
    {
        using var engine = CreateEngine();
        var source = PicturePdf("in.pdf");
        var session = await EditSession.OpenAsync(engine, source, cancellationToken: Ct);
        session.Rotate(0, clockwise: true);

        await session.SaveCompressedAsync(PathFor("copy.pdf"), CompressionPresets.Balanced, cancellationToken: Ct);
        Assert.Equal(source, session.FilePath);
        Assert.True(session.IsModified);
        using (var copy = engine.Open(PathFor("copy.pdf"))) Assert.Equal(90, copy.GetPageRotation(0));

        var before = new FileInfo(source).Length;
        await session.SaveCompressedAsync(source, CompressionPresets.Balanced, cancellationToken: Ct);
        Assert.False(session.IsModified);
        Assert.True(new FileInfo(source).Length < before);
    }

    [Fact]
    public void Compress_KeepsGradientsPaintedWithAShadingPattern()
    {
        // MuPDF 1.28.7 lost such patterns when rewriting images: native/patches/0001-color-filter-keeps-shading-patterns.patch.
        using var engine = CreateEngine();
        var source = PathFor("gradient.pdf");
        File.WriteAllBytes(source, GradientPdf());
        var output = PathFor("gradient-compressed.pdf");
        using (var document = engine.Open(source))
        {
            document.Compress(CompressionPresets.Smallest);
            document.Save(output, new PdfSaveOptions { DeduplicateStreams = true });
        }
        using var before = engine.Open(source);
        using var after = engine.Open(output);
        var a = before.Render(0, 72, Ct);
        var b = after.Render(0, 72, Ct);
        // Inside the gradient rectangle (x 50-250, y 50-250 from the bottom of the 842 pt page).
        double difference = 0;
        var count = 0;
        for (var y = 842 - 240; y < 842 - 60; y += 4)
        for (var x = 60; x < 240; x += 4)
        for (var c = 0; c < 3; c++)
        {
            difference += Math.Abs(a.Pixels[y * a.Stride + x * 4 + c] - b.Pixels[y * b.Stride + x * 4 + c]);
            count++;
        }
        Assert.True(difference / count < 4, $"mean difference {difference / count:0.0}");
        Assert.True(a.Pixels[(842 - 150) * a.Stride + 150 * 4] < 200 || a.Pixels[(842 - 150) * a.Stride + 150 * 4 + 2] < 200,
            "the gradient is drawn");
    }

    /// <summary>A red-to-blue gradient filled through a shading pattern (<c>/P1 scn</c>) and a photo-like picture.</summary>
    private static byte[] GradientPdf()
    {
        var photo = new byte[600 * 600];
        for (var i = 0; i < photo.Length; i++)
            photo[i] = (byte)Math.Clamp(128 + 80 * Math.Sin(i % 600 / 40.0) + (int)((uint)(i * 2654435761) % 21) - 10, 0, 255);
        var compressed = new MemoryStream();
        using (var zlib = new System.IO.Compression.ZLibStream(compressed, System.IO.Compression.CompressionLevel.Optimal, leaveOpen: true))
            zlib.Write(photo);
        var content = "/Pattern cs /P1 scn 50 50 200 200 re f q 200 0 0 200 300 300 cm /Im1 Do Q";
        var objects = new List<byte[]>
        {
            Ascii("<< /Type /Catalog /Pages 2 0 R >>"),
            Ascii("<< /Type /Pages /Kids [3 0 R] /Count 1 >>"),
            Ascii("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Contents 4 0 R " +
                  "/Resources << /Pattern << /P1 5 0 R >> /XObject << /Im1 6 0 R >> >> >>"),
            Stream("", Ascii(content)),
            Ascii("<< /PatternType 2 /Shading << /ShadingType 2 /ColorSpace /DeviceRGB /Coords [50 0 250 0] " +
                  "/Function << /FunctionType 2 /Domain [0 1] /C0 [1 0 0] /C1 [0 0 1] /N 1 >> >> >>"),
            Stream("/Type /XObject /Subtype /Image /Width 600 /Height 600 /ColorSpace /DeviceGray /BitsPerComponent 8 /Filter /FlateDecode",
                compressed.ToArray()),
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

        static byte[] Ascii(string text) => System.Text.Encoding.ASCII.GetBytes(text);
        static byte[] Stream(string dictionary, byte[] data) =>
            [.. Ascii($"<< {dictionary} /Length {data.Length} >>\nstream\n"), .. data, .. Ascii("\nendstream")];
    }

    [Fact]
    public void Compress_RejectsInvalidSettings()
    {
        using var engine = CreateEngine();
        using var document = engine.Open(PicturePdf("in.pdf"));
        Assert.Throws<ArgumentOutOfRangeException>(() => document.Compress(new PdfCompressionOptions { JpegQuality = 101 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => document.Compress(new PdfCompressionOptions { ImageDpi = -1 }));
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
