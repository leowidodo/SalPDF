// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using SalPDF.Engine;

namespace SalPDF.Core.Printing;

/// <summary>How large a page is printed.</summary>
public enum PrintSizing
{
    /// <summary>As large as the page says (100 %), so margins and text keep their measures.</summary>
    ActualSize,

    /// <summary>As large as the printable area of the paper allows, smaller or larger than it is.</summary>
    Fit,

    /// <summary>A percentage of the actual size.</summary>
    Percent,
}

/// <summary>A sheet as the page is seen on it (a landscape sheet is wider than high), in points.</summary>
/// <param name="Printable">The part the printer can print on; most printers leave a few millimetres at each edge.</param>
public sealed record PaperInfo(double Width, double Height, PdfRect Printable);

/// <summary>Where a page lands on the paper: the same for the preview and for the print itself.</summary>
public static class PrintLayout
{
    public const double PointsPerMillimetre = 72 / 25.4;

    /// <summary>Paper sizes are rounded differently by drivers and by the programs that make PDFs.</summary>
    private const double Tolerance = 2 * PointsPerMillimetre;

    public static double Scale(PdfSize page, PaperInfo paper, PrintSizing sizing, double percent = 100)
    {
        ArgumentNullException.ThrowIfNull(paper);
        return sizing switch
        {
            PrintSizing.Fit when page.Width > 0 && page.Height > 0 =>
                Math.Min(paper.Printable.Width / page.Width, paper.Printable.Height / page.Height),
            PrintSizing.Percent => percent / 100,
            _ => 1,
        };
    }

    /// <summary>The page's place in points from the top-left corner of the paper: centred, and partly outside when it is larger.</summary>
    public static PdfRect Place(PdfSize page, PaperInfo paper, PrintSizing sizing, double percent = 100)
    {
        var scale = Scale(page, paper, sizing, percent);
        double width = page.Width * scale, height = page.Height * scale;
        var area = sizing == PrintSizing.Fit ? paper.Printable : new PdfRect(0, 0, paper.Width, paper.Height);
        return new PdfRect(area.X + (area.Width - width) / 2, area.Y + (area.Height - height) / 2, width, height);
    }

    /// <summary>The page is as large as the paper, whichever way either of them is turned.</summary>
    public static bool IsSameSize(PdfSize page, PaperInfo paper)
    {
        ArgumentNullException.ThrowIfNull(paper);
        return Math.Abs(Math.Min(page.Width, page.Height) - Math.Min(paper.Width, paper.Height)) <= Tolerance
            && Math.Abs(Math.Max(page.Width, page.Height) - Math.Max(paper.Width, paper.Height)) <= Tolerance;
    }

    /// <summary>Part of the page falls off the paper.</summary>
    public static bool IsCutOff(PdfSize page, PaperInfo paper, PrintSizing sizing, double percent = 100)
    {
        var place = Place(page, paper, sizing, percent);
        return place.Width > paper.Width + Tolerance || place.Height > paper.Height + Tolerance;
    }

    /// <summary>The picture in shades of grey; the given one stays as it is (it may belong to the render cache).</summary>
    public static PdfBitmap ToGray(PdfBitmap bitmap)
    {
        ArgumentNullException.ThrowIfNull(bitmap);
        var pixels = (byte[])bitmap.Pixels.Clone();
        for (var y = 0; y < bitmap.Height; y++)
        {
            var row = pixels.AsSpan(y * bitmap.Stride, bitmap.Width * 4);
            for (var i = 0; i < row.Length; i += 4)
                row[i] = row[i + 1] = row[i + 2] = (byte)((row[i] * 29 + row[i + 1] * 150 + row[i + 2] * 77 + 128) >> 8);
        }
        return new PdfBitmap(bitmap.Width, bitmap.Height, bitmap.Stride, pixels);
    }
}
