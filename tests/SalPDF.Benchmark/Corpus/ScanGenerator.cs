// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Globalization;
using SalPDF.Core.Imaging;
using SalPDF.Engine;

namespace SalPDF.Benchmark.Corpus;

/// <summary>
/// Category <c>scan</c>: pages of the synthetic corpus (letter, report, table, invoice, columns; in Helvetica and
/// Times) as a scanner would deliver them, pictures without text: slightly turned, on tinted paper, with noise and soft
/// edges, stored as JPEG. The golden is that of the page before scanning, so text, styles, tables and positions are
/// known exactly. Seeded: every run on the same engine writes the same files.
/// </summary>
public static class ScanGenerator
{
    public const string Category = "scan";

    private const double Dpi = 200;

    /// <summary>Text widths of the corpus faces, as <paramref name="document"/>'s engine sets them.</summary>
    public static TextMeasure Measure(IPdfDocument document) => (text, font, size) => font switch
    {
        CorpusFont.Courier => 0.6 * size * text.Length,
        >= CorpusFont.TimesRoman => document.MeasureText(text, size, StandardFont.Times, Style(font - CorpusFont.TimesRoman)),
        _ => document.MeasureText(text, size, Style((int)font)),
    };

    private static TextStyle Style(int face) =>
        ((face & 1) != 0 ? TextStyle.Bold : TextStyle.None) | ((face & 2) != 0 ? TextStyle.Italic : TextStyle.None);

    public static IReadOnlyList<CorpusDocument> Generate(IPdfEngine engine, CorpusGenerator generator, string root, int count)
    {
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentNullException.ThrowIfNull(generator);
        var written = new List<CorpusDocument>();
        for (var n = 1; n <= count; n++)
        {
            var id = $"{Category}/{Category}-{n:00}";
            var seed = CorpusGenerator.StableHash(id);
            var random = new Prng(seed);
            var content = CorpusGenerator.Categories[(n - 1) % CorpusGenerator.Categories.Count];
            var serif = n % 2 == 0;
            var (pdf, golden, language) = generator.Build(content, n, random, serif);
            var directory = Path.Combine(root, Category, $"{Category}-{n:00}");
            Directory.CreateDirectory(directory);
            Scan(engine, pdf, Path.Combine(directory, CorpusDocument.ScanName), random, out var slant);
            CorpusStore.WriteGolden(Path.Combine(directory, "golden"), golden);
            CorpusStore.WriteMeta(directory, new CorpusMeta(id, Category, language, CorpusGenerator.Source, CorpusGenerator.License, false,
                string.Create(CultureInfo.InvariantCulture, $"Seed {seed}; scan of a {content} page in {(serif ? "Times" : "Helvetica")}, turned {slant:0.00}°, {Dpi:0} dpi; ")
                + "regenerate with: dotnet run --project tests/SalPDF.Benchmark -- generate-corpus"));
            written.Add(new CorpusDocument(id, directory));
        }
        return written;
    }

    private static void Scan(IPdfEngine engine, byte[] pdf, string destination, Prng random, out double slant)
    {
        var work = Directory.CreateTempSubdirectory("salpdf-scan-").FullName;
        try
        {
            var clean = Path.Combine(work, "clean.pdf");
            File.WriteAllBytes(clean, pdf);
            slant = (random.Next(2) == 0 ? -1 : 1) * (0.2 + random.Next(130) / 100.0);
            byte[] paper = [(byte)random.Next(244, 254), (byte)random.Next(242, 252), (byte)random.Next(232, 250)];
            using var source = engine.Open(clean);
            using var output = engine.CreateEmpty();
            for (var p = 0; p < source.PageCount; p++)
            {
                var page = source.Render(p, Dpi);
                var picture = Path.Combine(work, $"p{p}.png");
                using (var file = File.Create(picture)) PngWriter.Write(Degrade(page, slant, paper, random), Dpi, file);
                using var image = engine.Open(picture);
                output.InsertPageFrom(image, 0, p);
            }
            output.Compress(new PdfCompressionOptions { JpegQuality = 70, LosslessToJpeg = true, RemoveMetadata = true });
            output.Save(destination, new PdfSaveOptions());
        }
        finally
        {
            Directory.Delete(work, recursive: true);
        }
    }

    /// <summary>Turns the page about its centre (bilinear, which also softens the edges), tints the paper and adds noise.</summary>
    private static ScanImage Degrade(PdfBitmap page, double degrees, byte[] paper, Prng random)
    {
        int width = page.Width, height = page.Height;
        var rgb = new byte[width * height * 3];
        double cos = Math.Cos(degrees * Math.PI / 180), sin = Math.Sin(degrees * Math.PI / 180);
        double cx = (width - 1) / 2.0, cy = (height - 1) / 2.0;
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                double sx = cx + (x - cx) * cos + (y - cy) * sin, sy = cy - (x - cx) * sin + (y - cy) * cos;
                int x0 = (int)Math.Floor(sx), y0 = (int)Math.Floor(sy);
                double fx = sx - x0, fy = sy - y0;
                var noise = random.Next(9) - 4;
                for (var c = 0; c < 3; c++)
                {
                    double At(int px, int py) => px < 0 || py < 0 || px >= width || py >= height ? 255 : page.Pixels[py * page.Stride + px * 4 + 2 - c];
                    var value = (At(x0, y0) * (1 - fx) + At(x0 + 1, y0) * fx) * (1 - fy) + (At(x0, y0 + 1) * (1 - fx) + At(x0 + 1, y0 + 1) * fx) * fy;
                    // Ink is never quite black on a scan: 0-255 becomes 28-paper.
                    rgb[(y * width + x) * 3 + c] = (byte)Math.Clamp(Math.Round(28 + value * (paper[c] - 28) / 255.0) + noise, 0, 255);
                }
            }
        return new ScanImage(width, height, 3, rgb);
    }
}
