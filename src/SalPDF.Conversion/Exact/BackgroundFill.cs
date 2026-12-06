// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

namespace SalPDF.Conversion.Exact;

/// <summary>
/// Rule <see cref="ConversionRules.WordInkErase"/>: removing text and pictures from the Word page background without
/// leaving flat patches. Only the pixels of the glyphs (found by the colour of the text) are removed, and every removed
/// pixel is filled from the nearest kept pixels to its left, right, top and bottom, so a coloured banner, an arrow or a
/// photo continues underneath. Erasing a whole rectangle with one colour cut white blocks out of such backgrounds, and
/// white text on a dark banner then disappeared on the white block.
/// </summary>
internal static class BackgroundFill
{
    /// <summary>How close (RGB distance) a pixel must be to the text colour to count as part of a glyph.</summary>
    private const int InkTolerance = 72;

    /// <summary>Pixels around the glyphs also removed: their anti-aliased edge.</summary>
    private const int InkHalo = 2;

    /// <summary>A text item of the page: where it is (in pixels) and its colour.</summary>
    internal readonly record struct Ink(int Left, int Top, int Right, int Bottom, byte R, byte G, byte B);

    /// <summary>
    /// Removes the glyphs of <paramref name="inks"/> inside the rectangle and fills them in. Returns <c>false</c> without
    /// changing anything when too few pixels have the text colour (text painted with a pattern, or a colour the PDF
    /// reports wrongly), so the caller can erase the rectangle the old way and no raster text is left behind.
    /// </summary>
    public static bool EraseInk(byte[] pixels, int width, int height, int stride, int left, int top, int right, int bottom,
        IReadOnlyList<Ink> inks, bool[]? protectedPixels, bool[]? keptPixels)
    {
        var w = right - left;
        var h = bottom - top;
        if (w <= 0 || h <= 0 || inks.Count == 0) return false;
        var ink = new bool[w * h];
        var count = 0;
        long boxArea = 0;
        foreach (var item in inks)
        {
            var l = Math.Max(left, item.Left);
            var t = Math.Max(top, item.Top);
            var r = Math.Min(right, item.Right);
            var b = Math.Min(bottom, item.Bottom);
            if (r <= l || b <= t) continue;
            boxArea += (long)(r - l) * (b - t);
            for (var y = t; y < b; y++)
            for (var x = l; x < r; x++)
            {
                var offset = y * stride + x * 4;
                var alpha = pixels[offset + 3];
                var red = Composite(pixels[offset + 2], alpha) - item.R;
                var green = Composite(pixels[offset + 1], alpha) - item.G;
                var blue = Composite(pixels[offset], alpha) - item.B;
                if (red * red + green * green + blue * blue > InkTolerance * InkTolerance) continue;
                var index = (y - top) * w + x - left;
                if (!ink[index]) count++;
                ink[index] = true;
            }
        }
        // Glyphs cover a fifth to a third of their box; far less means the colour did not match.
        if (boxArea == 0 || count < boxArea * 0.02) return false;

        var mask = Dilate(ink, w, h, InkHalo);
        for (var y = 0; y < h; y++)
        for (var x = 0; x < w; x++)
        {
            var page = (top + y) * width + left + x;
            if (protectedPixels?[page] == true || keptPixels?[page] == true) mask[y * w + x] = false;
        }
        Fill(pixels, width, height, stride, left, top, w, h, mask);
        return true;
    }

    /// <summary>Fills the whole rectangle from its surroundings (a picture or drawing moved out of the background).</summary>
    public static void FillRectangle(byte[] pixels, int width, int height, int stride, int left, int top, int right, int bottom,
        bool[]? protectedPixels)
    {
        var w = right - left;
        var h = bottom - top;
        if (w <= 0 || h <= 0) return;
        var mask = new bool[w * h];
        for (var y = 0; y < h; y++)
        for (var x = 0; x < w; x++)
            mask[y * w + x] = protectedPixels is null || !protectedPixels[(top + y) * width + left + x];
        Fill(pixels, width, height, stride, left, top, w, h, mask);
    }

    /// <summary>
    /// Every masked pixel takes the colour the nearest unmasked pixels in the four directions agree on: of those (up to
    /// four) candidates, the two closest in colour and every other near them, averaged by the inverse of their distance.
    /// A plain average smeared a dark line next to the hole across all of it; agreement ignores the odd one out.
    /// Pixels outside the rectangle count as unmasked; the page edge is not a source.
    /// </summary>
    private static void Fill(byte[] pixels, int width, int height, int stride, int left, int top, int w, int h, bool[] mask)
    {
        // Per masked pixel and direction (left, right, up, down): the page offset of the source pixel and its distance.
        var sources = new int[w * h * 4];
        var distances = new int[w * h * 4];
        Array.Fill(sources, -1);
        for (var y = 0; y < h; y++)
        {
            var py = top + y;
            var last = left > 0 ? left - 1 : -1;
            for (var x = 0; x < w; x++)
            {
                if (!mask[y * w + x]) { last = left + x; continue; }
                if (last >= 0) Set(y * w + x, 0, last, py, left + x - last);
            }
            last = left + w < width ? left + w : -1;
            for (var x = w - 1; x >= 0; x--)
            {
                if (!mask[y * w + x]) { last = left + x; continue; }
                if (last >= 0) Set(y * w + x, 1, last, py, last - left - x);
            }
        }
        for (var x = 0; x < w; x++)
        {
            var px = left + x;
            var last = top > 0 ? top - 1 : -1;
            for (var y = 0; y < h; y++)
            {
                if (!mask[y * w + x]) { last = top + y; continue; }
                if (last >= 0) Set(y * w + x, 2, px, last, top + y - last);
            }
            last = top + h < height ? top + h : -1;
            for (var y = h - 1; y >= 0; y--)
            {
                if (!mask[y * w + x]) { last = top + y; continue; }
                if (last >= 0) Set(y * w + x, 3, px, last, last - top - y);
            }
        }
        // Sources are read before anything is written: every source pixel is unmasked, so writing in place is safe.
        Span<bool> chosen = stackalloc bool[4];
        for (var index = 0; index < w * h; index++)
        {
            if (!mask[index]) continue;
            var count = 0;
            for (var d = 0; d < 4; d++) if (sources[index * 4 + d] >= 0) count++;
            if (count == 0) continue;
            chosen.Clear();
            if (count <= 2)
                for (var d = 0; d < 4; d++) chosen[d] = sources[index * 4 + d] >= 0;
            else
            {
                var (a, b, best) = (-1, -1, int.MaxValue);
                for (var i = 0; i < 4; i++)
                for (var j = i + 1; j < 4; j++)
                {
                    var si = sources[index * 4 + i];
                    var sj = sources[index * 4 + j];
                    if (si < 0 || sj < 0) continue;
                    var distance = ColourDistance(pixels, si, sj);
                    if (distance < best) (a, b, best) = (i, j, distance);
                }
                chosen[a] = chosen[b] = true;
                var limit = Math.Max(best, AgreementTolerance * AgreementTolerance);
                for (var d = 0; d < 4; d++)
                {
                    var source = sources[index * 4 + d];
                    if (source >= 0 && !chosen[d] &&
                        Math.Min(ColourDistance(pixels, source, sources[index * 4 + a]),
                            ColourDistance(pixels, source, sources[index * 4 + b])) <= limit)
                        chosen[d] = true;
                }
            }
            double weight = 0, blue = 0, green = 0, red = 0, alpha = 0;
            for (var d = 0; d < 4; d++)
            {
                if (!chosen[d]) continue;
                var source = sources[index * 4 + d];
                var wgt = 1.0 / Math.Max(1, distances[index * 4 + d]);
                weight += wgt;
                blue += pixels[source] * wgt;
                green += pixels[source + 1] * wgt;
                red += pixels[source + 2] * wgt;
                alpha += pixels[source + 3] * wgt;
            }
            var offset = (top + index / w) * stride + (left + index % w) * 4;
            pixels[offset] = (byte)Math.Round(blue / weight);
            pixels[offset + 1] = (byte)Math.Round(green / weight);
            pixels[offset + 2] = (byte)Math.Round(red / weight);
            pixels[offset + 3] = (byte)Math.Round(alpha / weight);
        }

        void Set(int index, int direction, int x, int y, int distance)
        {
            sources[index * 4 + direction] = y * stride + x * 4;
            distances[index * 4 + direction] = distance;
        }
    }

    /// <summary>Candidates this close (RGB distance) to the agreeing pair join it.</summary>
    private const int AgreementTolerance = 24;

    private static int ColourDistance(byte[] pixels, int a, int b)
    {
        var blue = pixels[a] - pixels[b];
        var green = pixels[a + 1] - pixels[b + 1];
        var red = pixels[a + 2] - pixels[b + 2];
        return blue * blue + green * green + red * red;
    }

    private static bool[] Dilate(bool[] mask, int w, int h, int radius)
    {
        var result = new bool[mask.Length];
        for (var y = 0; y < h; y++)
        for (var x = 0; x < w; x++)
        {
            if (!mask[y * w + x]) continue;
            for (var dy = -radius; dy <= radius; dy++)
            {
                var yy = y + dy;
                if (yy < 0 || yy >= h) continue;
                for (var dx = -radius; dx <= radius; dx++)
                {
                    var xx = x + dx;
                    if (xx >= 0 && xx < w) result[yy * w + xx] = true;
                }
            }
        }
        return result;
    }

    private static int Composite(byte channel, byte alpha) => (channel * alpha + 255 * (255 - alpha) + 127) / 255;
}
