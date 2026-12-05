// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using SalPDF.Conversion.Exact.Support;

namespace SalPDF.Conversion.Exact;

/// <summary>
/// Rules <see cref="ConversionRules.WordSolidHairlines"/> and <see cref="ConversionRules.WordSplitPictures"/>.
/// </summary>
internal sealed partial class PdfConversionService
{
    /// <summary>
    /// Thin ruled lines of the page background at least two pixels wide (about 0.66 pt at the 1800-pixel render) and as
    /// dark as their darkest pixel. Word shows the background scaled down (2.3 × at 100 % zoom): a hairline one pixel wide
    /// turned faint grey, or dropped out in places, and the table looked cut into pieces.
    /// </summary>
    private static RenderedPage SolidifyHairlines(RenderedPage page, double pageWidthPoints, IReadOnlyCollection<ConversionText> words)
    {
        var mask = FindRuleLines(page, pageWidthPoints, words);
        var ink = new bool[page.Width * page.Height];
        for (var y = 0; y < page.Height; y++)
            for (var x = 0; x < page.Width; x++)
                ink[y * page.Width + x] = IsInk(page, x, y);
        var across = RunLengths(ink, page.Width, page.Height, vertical: true);
        var along = RunLengths(ink, page.Width, page.Height, vertical: false);
        var pixels = page.Pixels.ToArray();
        for (var y = 0; y < page.Height; y++)
            for (var x = 0; x < page.Width; x++)
            {
                var i = y * page.Width + x;
                if (!mask[i]) continue;
                // A horizontal line is longer along x than across; its other pixels are above and below.
                var horizontal = along[i] >= across[i];
                var (dx, dy) = horizontal ? (0, 1) : (1, 0);
                var darkest = Darkest(page, x, y, x - dx, y - dy, x + dx, y + dy);
                Set(x, y, darkest);
                if ((horizontal ? across[i] : along[i]) == 1) Set(x + dx, y + dy, darkest);
            }
        return page with { Pixels = pixels };

        void Set(int x, int y, int from)
        {
            if (x >= page.Width || y >= page.Height) return;
            var to = y * page.Stride + x * 4;
            if (Luminance(pixels, to) <= Luminance(page.Pixels, from)) return;
            Buffer.BlockCopy(page.Pixels, from, pixels, to, 4);
        }
    }

    /// <summary>Byte offset of the darkest of the given pixels (those outside the page are skipped).</summary>
    private static int Darkest(RenderedPage page, params int[] coordinates)
    {
        var best = -1;
        for (var k = 0; k + 1 < coordinates.Length; k += 2)
        {
            int x = coordinates[k], y = coordinates[k + 1];
            if (x < 0 || y < 0 || x >= page.Width || y >= page.Height) continue;
            var offset = y * page.Stride + x * 4;
            if (best < 0 || Luminance(page.Pixels, offset) < Luminance(page.Pixels, best)) best = offset;
        }
        return best;
    }

    /// <summary>Brightness of a BGRA pixel composited on white (0 black … 765 white).</summary>
    private static int Luminance(byte[] pixels, int offset)
    {
        var alpha = pixels[offset + 3];
        return (pixels[offset] * alpha + pixels[offset + 1] * alpha + pixels[offset + 2] * alpha + 3 * 255 * (255 - alpha)) / 255;
    }

    /// <summary>
    /// A picture that holds several things side by side or one above the other (a logo next to the organisation's
    /// name, for example) is cut at blank gaps of at least <paramref name="gapPoints"/> that run across the whole picture,
    /// so each part is its own Word picture. Pieces smaller than 8 pt stay with their neighbour; a picture without such a
    /// gap is returned as it is.
    /// </summary>
    private static IEnumerable<ConversionImage> SplitAtGaps(RenderedPage rendered, ConversionImage image, double pageWidthPoints,
        double gapPoints = 4)
    {
        var pixelsPerPoint = rendered.Width / pageWidthPoints;
        var left = Math.Clamp((int)Math.Floor(image.X * rendered.Width), 0, rendered.Width - 1);
        var top = Math.Clamp((int)Math.Floor(image.Y * rendered.Height), 0, rendered.Height - 1);
        var right = Math.Clamp((int)Math.Ceiling((image.X + image.Width) * rendered.Width), left + 1, rendered.Width);
        var bottom = Math.Clamp((int)Math.Ceiling((image.Y + image.Height) * rendered.Height), top + 1, rendered.Height);
        var gap = (int)Math.Ceiling(gapPoints * pixelsPerPoint);
        var smallest = 8 * pixelsPerPoint;

        var columns = Segments(left, right, x => Enumerable.Range(top, bottom - top).Any(y => IsInk(rendered, x, y)));
        if (columns.Count > 1)
            return columns.Select(c => CropVisible(rendered, c.Start / (double)rendered.Width, image.Y,
                (c.End - c.Start) / (double)rendered.Width, image.Height)).OfType<ConversionImage>().ToArray();
        var rows = Segments(top, bottom, y => Enumerable.Range(left, right - left).Any(x => IsInk(rendered, x, y)));
        if (rows.Count > 1)
            return rows.Select(r => CropVisible(rendered, image.X, r.Start / (double)rendered.Height,
                image.Width, (r.End - r.Start) / (double)rendered.Height)).OfType<ConversionImage>().ToArray();
        return [image];

        // Runs of lines with ink separated by blank runs of at least `gap`; a run too small to stand alone joins the previous one.
        List<(int Start, int End)> Segments(int from, int to, Func<int, bool> inked)
        {
            var result = new List<(int Start, int End)>();
            int start = -1, lastInk = -1;
            for (var i = from; i < to; i++)
            {
                if (!inked(i)) continue;
                if (start < 0) start = i;
                else if (i - lastInk > gap)
                {
                    result.Add((start, lastInk + 1));
                    start = i;
                }
                lastInk = i;
            }
            if (start >= 0) result.Add((start, lastInk + 1));
            for (var k = result.Count - 1; k > 0; k--)
                if (result[k].End - result[k].Start < smallest || result[k - 1].End - result[k - 1].Start < smallest)
                {
                    result[k - 1] = (result[k - 1].Start, result[k].End);
                    result.RemoveAt(k);
                }
            return result;
        }
    }
}
