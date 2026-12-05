// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Buffers.Binary;
using SalPDF.Engine;

namespace SalPDF.Conversion.Exact.Support;

/// <summary>
/// Stands in for 0.28's Tesseract OCR service: the PNG the 0.28 code hands over is opened as an image document and read
/// with the engine's OCR (Tesseract inside MuPDF), one word per box, positions normalised to the image (0–1).
/// </summary>
internal sealed class EngineOcrService(IPdfEngine engine, OcrOptions options, CancellationToken cancellationToken) : IPdfOcrService
{
    public Task<IReadOnlyList<OcrWord>> RecognizeAsync(byte[] pngBytes)
    {
        ArgumentNullException.ThrowIfNull(pngBytes);
        if (pngBytes.Length < 24) throw new ArgumentException("Not a PNG image.", nameof(pngBytes));
        cancellationToken.ThrowIfCancellationRequested();
        var path = Path.Combine(Path.GetTempPath(), $"salpdf-ocr-{Guid.NewGuid():N}.png");
        try
        {
            File.WriteAllBytes(path, pngBytes);
            StructuredTextPage text;
            using (var image = engine.Open(path))
            {
                // Recognise the pixels 1:1: the image page is pixelWidth px wide and size.Width pt wide.
                var size = image.GetPageSize(0);
                var pixelWidth = BinaryPrimitives.ReadInt32BigEndian(pngBytes.AsSpan(16, 4)); // IHDR width
                var dpi = Math.Clamp(72 * pixelWidth / Math.Max(size.Width, 1), 72, 600);
                text = image.RecognizeText(0, options with { Dpi = dpi }, cancellationToken);
            }
            return Task.FromResult<IReadOnlyList<OcrWord>>(Words(text));
        }
        finally
        {
            try { File.Delete(path); }
            catch (IOException) { }
        }
    }

    /// <summary>Splits each recognised line at spaces into words with their boxes, normalised to the page.</summary>
    internal static List<OcrWord> Words(StructuredTextPage text)
    {
        var (width, height) = (Math.Max(text.PageSize.Width, 1), Math.Max(text.PageSize.Height, 1));
        var words = new List<OcrWord>();
        foreach (var line in text.Blocks.SelectMany(b => b.Lines))
        {
            var current = new List<TextChar>();
            foreach (var c in line.Chars.Append(null))
            {
                if (c is not null && !string.IsNullOrWhiteSpace(c.Text))
                {
                    current.Add(c);
                    continue;
                }
                if (current.Count > 0)
                {
                    double x0 = current.Min(ch => ch.Bounds.X), y0 = current.Min(ch => ch.Bounds.Y);
                    double x1 = current.Max(ch => ch.Bounds.Right), y1 = current.Max(ch => ch.Bounds.Bottom);
                    words.Add(new OcrWord(string.Concat(current.Select(ch => ch.Text)), x0 / width, y0 / height, (x1 - x0) / width, (y1 - y0) / height));
                    current.Clear();
                }
            }
        }
        return words;
    }
}
