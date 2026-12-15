// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using SalPDF.Engine;

namespace SalPDF.Core.Editing;

/// <summary>
/// Paper and ink colour of a piece of a scan, so a scan edit paints the area with the paper colour and writes in the
/// ink colour (SalPDF 0.28 asked the same of its preview).
/// </summary>
public static class ScanColors
{
    /// <param name="bitmap">The page rendered at <paramref name="pixelsPerPoint"/> (BGRA).</param>
    /// <param name="area">The text's box in points.</param>
    public static (PdfColor Background, PdfColor Text) Sample(PdfBitmap bitmap, PdfRect area, double pixelsPerPoint)
    {
        ArgumentNullException.ThrowIfNull(bitmap);
        int Clamp(double v, int max) => Math.Clamp((int)Math.Round(v), 0, max - 1);
        var margin = Math.Max(2, area.Height * 0.15);
        int x0 = Clamp((area.X - margin) * pixelsPerPoint, bitmap.Width), x1 = Clamp((area.Right + margin) * pixelsPerPoint, bitmap.Width);
        int y0 = Clamp((area.Y - margin) * pixelsPerPoint, bitmap.Height), y1 = Clamp((area.Bottom + margin) * pixelsPerPoint, bitmap.Height);
        int ix0 = Clamp(area.X * pixelsPerPoint, bitmap.Width), ix1 = Clamp(area.Right * pixelsPerPoint, bitmap.Width);
        int iy0 = Clamp(area.Y * pixelsPerPoint, bitmap.Height), iy1 = Clamp(area.Bottom * pixelsPerPoint, bitmap.Height);

        var border = new List<(int Luma, PdfColor Color)>();
        var inside = new List<(int Luma, PdfColor Color)>();
        for (var y = y0; y <= y1; y++)
        {
            for (var x = x0; x <= x1; x++)
            {
                var i = y * bitmap.Stride + x * 4;
                var color = new PdfColor(bitmap.Pixels[i + 2], bitmap.Pixels[i + 1], bitmap.Pixels[i]);
                var luma = (color.R * 299 + color.G * 587 + color.B * 114) / 1000;
                if (x >= ix0 && x <= ix1 && y >= iy0 && y <= iy1) inside.Add((luma, color));
                else border.Add((luma, color));
            }
        }
        if (border.Count == 0) border = inside;
        if (border.Count == 0) return (new PdfColor(255, 255, 255), PdfColor.Black);
        // Paper: the median of the surrounding pixels. Ink: the median of the darkest tenth inside the box.
        var background = border.OrderBy(p => p.Luma).ElementAt(border.Count / 2).Color;
        var dark = inside.OrderBy(p => p.Luma).Take(Math.Max(1, inside.Count / 10)).ToList();
        var text = dark.Count == 0 ? PdfColor.Black : dark[dark.Count / 2].Color;
        return (background, text);
    }

    /// <summary>
    /// The rows of the word in <paramref name="area"/> that have ink (points): from the middle up and down to the first empty
    /// row, so parts of the lines above and below are left out. Null when nothing stands out from the paper.
    /// </summary>
    public static (double Top, double Height)? InkRows(PdfBitmap bitmap, PdfRect area, double pixelsPerPoint)
    {
        ArgumentNullException.ThrowIfNull(bitmap);
        var (paper, ink) = Sample(bitmap, area, pixelsPerPoint);
        var contrast = Difference(paper, ink.R, ink.G, ink.B);
        if (contrast < 60) return null;
        int x0 = Math.Clamp((int)(area.X * pixelsPerPoint), 0, bitmap.Width), x1 = Math.Clamp((int)Math.Ceiling(area.Right * pixelsPerPoint), x0, bitmap.Width);
        int y0 = Math.Clamp((int)(area.Y * pixelsPerPoint), 0, bitmap.Height), y1 = Math.Clamp((int)Math.Ceiling(area.Bottom * pixelsPerPoint), y0, bitmap.Height);
        bool HasInk(int y)
        {
            for (var x = x0; x < x1; x++)
            {
                var i = y * bitmap.Stride + x * 4;
                if (Difference(paper, bitmap.Pixels[i + 2], bitmap.Pixels[i + 1], bitmap.Pixels[i]) > contrast * 0.4) return true;
            }
            return false;
        }
        var middle = (y0 + y1) / 2;
        if (y1 - y0 < 3 || !HasInk(middle)) return null;
        var (top, bottom) = (middle, middle + 1);
        while (top > y0 && HasInk(top - 1)) top--;
        while (bottom < y1 && HasInk(bottom)) bottom++;
        return (top / pixelsPerPoint, (bottom - top) / pixelsPerPoint);
    }

    /// <summary>
    /// <paramref name="area"/> of the page as plain <paramref name="paper"/>, except for the ink that reaches into it from
    /// outside, such as the tails of the letters in the line above. Null when none does.
    /// </summary>
    internal static PdfBitmap? PaperWithNeighbours(PdfBitmap page, PdfRect area, double pixelsPerPoint, PdfColor paper)
    {
        int x0 = Math.Clamp((int)Math.Round(area.X * pixelsPerPoint), 0, page.Width), x1 = Math.Clamp((int)Math.Round(area.Right * pixelsPerPoint), x0, page.Width);
        int y0 = Math.Clamp((int)Math.Round(area.Y * pixelsPerPoint), 0, page.Height), y1 = Math.Clamp((int)Math.Round(area.Bottom * pixelsPerPoint), y0, page.Height);
        var (width, height) = (x1 - x0, y1 - y0);
        if (width < 1 || height < 3) return null;
        bool Ink(int x, int y)
        {
            var i = y * page.Stride + x * 4;
            return Difference(paper, page.Pixels[i + 2], page.Pixels[i + 1], page.Pixels[i]) > 60;
        }
        var kept = new bool[width * height];
        var seen = new bool[width * height];
        var any = false;
        foreach (var (edge, outside) in ((int, int)[])[(y0, y0 - 1), (y1 - 1, y1)])
        {
            if (outside < 0 || outside >= page.Height) continue;
            for (var x = x0; x < x1; x++)
            {
                if (seen[(edge - y0) * width + x - x0] || !Ink(x, edge) || !Ink(x, outside)) continue;
                var piece = new List<int>();
                var next = new Stack<(int X, int Y)>([(x, edge)]);
                var reach = 0;
                while (next.TryPop(out var p))
                {
                    var i = (p.Y - y0) * width + p.X - x0;
                    if (seen[i] || !Ink(p.X, p.Y)) continue;
                    seen[i] = true;
                    piece.Add(i);
                    reach = Math.Max(reach, Math.Abs(p.Y - edge));
                    for (var dy = -1; dy <= 1; dy++)
                        for (var dx = -1; dx <= 1; dx++)
                            if (p.X + dx >= x0 && p.X + dx < x1 && p.Y + dy >= y0 && p.Y + dy < y1) next.Push((p.X + dx, p.Y + dy));
                }
                // Deeper than any tail: the words themselves, which go.
                if (reach > height * 0.4) continue;
                foreach (var i in piece) kept[i] = true;
                any = true;
            }
        }
        if (!any) return null;
        var pixels = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var to = (y * width + x) * 4;
                // The soft edge of a kept letter goes with it.
                var keep = false;
                for (var dy = -1; dy <= 1 && !keep; dy++)
                    for (var dx = -1; dx <= 1 && !keep; dx++)
                        keep = x + dx >= 0 && x + dx < width && y + dy >= 0 && y + dy < height && kept[(y + dy) * width + x + dx];
                if (keep) page.Pixels.AsSpan((y + y0) * page.Stride + (x + x0) * 4, 4).CopyTo(pixels.AsSpan(to));
                else (pixels[to], pixels[to + 1], pixels[to + 2]) = (paper.B, paper.G, paper.R);
                pixels[to + 3] = 255;
            }
        return new PdfBitmap(width, height, width * 4, pixels);
    }

    private static int Difference(PdfColor a, byte r, byte g, byte b) => Math.Abs(a.R - r) + Math.Abs(a.G - g) + Math.Abs(a.B - b);
}
