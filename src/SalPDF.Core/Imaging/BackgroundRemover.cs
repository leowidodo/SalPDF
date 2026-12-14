// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using SalPDF.Engine;

namespace SalPDF.Core.Imaging;

/// <summary>
/// Makes the plain background of an image transparent (a logo, a signature or a product photographed on white): the
/// colour most of its edge has, from the edges inwards as far as that colour goes, or everywhere in the image. No
/// model, no download: it suits plain backgrounds, not photographs of scenes.
/// </summary>
public static class BackgroundRemover
{
    /// <summary>The default <c>tolerance</c>: how far (0 to 1 of the largest difference) a colour may be from the
    /// background's and still count as background.</summary>
    public const double DefaultTolerance = 0.15;

    /// <summary>The background colour: the colour most of the image's edge has, or null when the edge is transparent.</summary>
    public static PdfColor? FindBackground(PdfBitmap image)
    {
        ArgumentNullException.ThrowIfNull(image);
        var counts = new Dictionary<int, (int Count, long R, long G, long B)>();
        foreach (var (x, y) in Edge(image.Width, image.Height))
        {
            var i = y * image.Stride + x * 4;
            if (image.Pixels[i + 3] < 128) continue;
            int b = image.Pixels[i], g = image.Pixels[i + 1], r = image.Pixels[i + 2];
            var bin = (r >> 4 << 8) | (g >> 4 << 4) | (b >> 4);
            counts.TryGetValue(bin, out var c);
            counts[bin] = (c.Count + 1, c.R + r, c.G + g, c.B + b);
        }
        if (counts.Count == 0) return null;
        var top = counts.Values.MaxBy(c => c.Count);
        return new PdfColor((byte)(top.R / top.Count), (byte)(top.G / top.Count), (byte)(top.B / top.Count));
    }

    /// <summary>A copy of <paramref name="image"/> (BGRA, alpha not premultiplied) whose background is transparent;
    /// the image itself when it has no background to take away. Pixels a little further from the background colour
    /// than <paramref name="tolerance"/> become partly transparent, so edges stay smooth.</summary>
    /// <param name="everywhere">Also take away the background colour where it does not touch the edge (inside a
    /// letter O, between the arms of a logo).</param>
    public static PdfBitmap Remove(PdfBitmap image, double tolerance = DefaultTolerance, bool everywhere = false)
    {
        ArgumentNullException.ThrowIfNull(image);
        if (FindBackground(image) is not { } background) return image;
        tolerance = Math.Clamp(tolerance, 0, 1);
        int w = image.Width, h = image.Height;
        var soft = Math.Max(tolerance * 1.6, tolerance + 0.02);
        // Distance of every pixel from the background colour, 0 to 1.
        var distance = new float[w * h];
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                var i = y * image.Stride + x * 4;
                double db = image.Pixels[i] - background.B, dg = image.Pixels[i + 1] - background.G, dr = image.Pixels[i + 2] - background.R;
                distance[y * w + x] = (float)(Math.Sqrt(dr * dr + dg * dg + db * db) / (255 * Math.Sqrt(3)));
            }

        // Background: within the tolerance, and joined to the edge through such pixels (or anywhere, when asked).
        var isBackground = new bool[w * h];
        if (everywhere)
        {
            for (var p = 0; p < w * h; p++) isBackground[p] = distance[p] <= tolerance;
        }
        else
        {
            var queue = new Queue<int>();
            foreach (var (x, y) in Edge(w, h))
            {
                var p = y * w + x;
                if (!isBackground[p] && distance[p] <= tolerance) { isBackground[p] = true; queue.Enqueue(p); }
            }
            while (queue.Count > 0)
            {
                var p = queue.Dequeue();
                int x = p % w, y = p / w;
                Visit(x - 1, y); Visit(x + 1, y); Visit(x, y - 1); Visit(x, y + 1);
            }

            void Visit(int x, int y)
            {
                if (x < 0 || y < 0 || x >= w || y >= h) return;
                var p = y * w + x;
                if (isBackground[p] || distance[p] > tolerance) return;
                isBackground[p] = true;
                queue.Enqueue(p);
            }
        }

        var pixels = new byte[w * h * 4];
        for (var y = 0; y < h; y++)
        {
            image.Pixels.AsSpan(y * image.Stride, w * 4).CopyTo(pixels.AsSpan(y * w * 4));
            for (var x = 0; x < w; x++)
            {
                var p = y * w + x;
                var i = p * 4;
                double alpha;
                if (isBackground[p]) alpha = 0;
                else if (distance[p] < soft && NextToBackground(x, y)) alpha = (distance[p] - tolerance) / (soft - tolerance);
                else continue;
                alpha = Math.Clamp(alpha, 0, 1);
                if (alpha > 0)
                {
                    // Take the background's tint out of a partly transparent edge pixel.
                    pixels[i] = Unmix(pixels[i], background.B, alpha);
                    pixels[i + 1] = Unmix(pixels[i + 1], background.G, alpha);
                    pixels[i + 2] = Unmix(pixels[i + 2], background.R, alpha);
                }
                pixels[i + 3] = (byte)Math.Round(pixels[i + 3] * alpha);
            }
        }
        return new PdfBitmap(w, h, w * 4, pixels);

        bool NextToBackground(int x, int y)
        {
            for (var dy = -1; dy <= 1; dy++)
                for (var dx = -1; dx <= 1; dx++)
                {
                    int nx = x + dx, ny = y + dy;
                    if (nx >= 0 && ny >= 0 && nx < w && ny < h && isBackground[ny * w + nx]) return true;
                }
            return false;
        }
    }

    private static byte Unmix(byte value, byte background, double alpha) =>
        (byte)Math.Clamp(Math.Round((value - (1 - alpha) * background) / alpha), 0, 255);

    private static IEnumerable<(int X, int Y)> Edge(int w, int h)
    {
        for (var x = 0; x < w; x++)
        {
            yield return (x, 0);
            if (h > 1) yield return (x, h - 1);
        }
        for (var y = 1; y < h - 1; y++)
        {
            yield return (0, y);
            if (w > 1) yield return (w - 1, y);
        }
    }
}
