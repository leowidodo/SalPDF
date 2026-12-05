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
}
