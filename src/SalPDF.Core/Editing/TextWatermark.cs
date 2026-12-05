// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using SalPDF.Engine;

namespace SalPDF.Core.Editing;

public enum WatermarkPosition
{
    TopLeft, TopCenter, TopRight,
    CenterLeft, Center, CenterRight,
    BottomLeft, BottomCenter, BottomRight,
}

/// <summary>
/// A text watermark applied when the document is saved (SalPDF 0.28 <c>TextWatermark</c>). The text is set in
/// Helvetica; characters outside Windows-1252 are not supported by the engine yet and become '?'.
/// </summary>
public sealed record TextWatermark
{
    public TextWatermark(string text)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        Text = text;
    }

    public string Text { get; }

    /// <summary>Font size in points; reduced automatically when the text is wider than the page.</summary>
    public double FontSize { get; init; } = 48;

    public PdfColor Color { get; init; } = new(128, 128, 128);

    public double Opacity { get; init; } = 0.3;

    /// <summary>Degrees clockwise as displayed (0.28 used the same convention; -45 rises to the right).</summary>
    public double Rotation { get; init; } = -45;

    public WatermarkPosition Position { get; init; } = WatermarkPosition.Center;

    /// <summary>
    /// When true (the 0.28 behaviour) the watermarked page is saved as an image, so the watermark cannot be removed
    /// and the page has no selectable text. When false the watermark is vector text on top of the original page.
    /// </summary>
    public bool Flatten { get; init; } = true;

    /// <summary>
    /// Repeats the text over the whole page in staggered rows (<see cref="Position"/> is then ignored). Together with
    /// <see cref="Flatten"/> it is the hardest to remove: no single area can be cropped or painted over to clear it.
    /// </summary>
    public bool Tiled { get; init; }
}

/// <summary>Where a watermark goes on a page; same rules as 0.28 (24 pt margin, shrink to fit the page width).</summary>
public static class WatermarkLayout
{
    public const double Margin = 24;

    // Helvetica: the box of a line is taken as 0.75 em above and 0.25 em below the baseline.
    private const double Ascent = 0.75;

    /// <summary>
    /// Font size and baseline start (points from the top-left of the displayed page) for text that is
    /// <paramref name="textWidth"/> wide at <see cref="TextWatermark.FontSize"/>. The unrotated text box is placed at
    /// <see cref="TextWatermark.Position"/> and then turned around its centre.
    /// </summary>
    public static (double FontSize, double X, double Y) Place(PdfSize page, double textWidth, TextWatermark watermark)
    {
        ArgumentNullException.ThrowIfNull(watermark);
        var fontSize = watermark.FontSize;
        var width = textWidth;
        var maximumWidth = Math.Max(10, page.Width - Margin * 2);
        if (width > maximumWidth)
        {
            fontSize *= maximumWidth / width;
            width = maximumWidth;
        }
        var height = fontSize;

        var column = (int)watermark.Position % 3;
        var row = (int)watermark.Position / 3;
        var left = column switch { 0 => Margin, 2 => page.Width - width - Margin, _ => (page.Width - width) / 2 };
        var top = row switch { 0 => Margin, 2 => page.Height - height - Margin, _ => (page.Height - height) / 2 };
        var (x, y) = Baseline(left + width / 2, top + height / 2, width, fontSize, watermark.Rotation);
        return (fontSize, x, y);
    }

    /// <summary>
    /// Font size and baseline starts for <see cref="TextWatermark.Tiled"/>: copies of the text in rows that follow its
    /// rotation and cover the whole page, every other row shifted by half a copy, about two lines apart.
    /// </summary>
    public static (double FontSize, IReadOnlyList<(double X, double Y)> Starts) Tile(PdfSize page, double textWidth, TextWatermark watermark)
    {
        ArgumentNullException.ThrowIfNull(watermark);
        var fontSize = watermark.FontSize;
        var width = textWidth;
        var maximumWidth = Math.Max(10, Math.Min(page.Width, page.Height) - Margin * 2);
        if (width > maximumWidth)
        {
            fontSize *= maximumWidth / width;
            width = maximumWidth;
        }
        // A grid in the text's own directions: u along the line, v across the lines, centred on the page.
        var (sin, cos) = Math.SinCos(watermark.Rotation * Math.PI / 180);
        var stepU = width + fontSize * 1.5;
        var stepV = fontSize * 3.5;
        var reach = Math.Sqrt(page.Width * page.Width + page.Height * page.Height) / 2 + stepU;
        var (midX, midY) = (page.Width / 2, page.Height / 2);
        var starts = new List<(double, double)>();
        var rows = (int)Math.Ceiling(reach / stepV);
        var columns = (int)Math.Ceiling(reach / stepU);
        for (var j = -rows; j <= rows; j++)
        {
            var shift = (j & 1) == 0 ? 0 : stepU / 2;
            for (var i = -columns; i <= columns; i++)
            {
                var (u, v) = (i * stepU + shift, j * stepV);
                var (cx, cy) = (midX + u * cos - v * sin, midY + u * sin + v * cos);
                // Keep the copies that reach onto the page.
                if (cx < -width / 2 || cx > page.Width + width / 2 || cy < -width / 2 || cy > page.Height + width / 2) continue;
                starts.Add(Baseline(cx, cy, width, fontSize, watermark.Rotation));
            }
        }
        return (fontSize, starts);
    }

    /// <summary>Baseline start of a line <paramref name="width"/> wide whose box is centred on (cx, cy), turned clockwise.</summary>
    private static (double X, double Y) Baseline(double cx, double cy, double width, double fontSize, double rotation)
    {
        // Baseline start relative to the box centre, turned clockwise (y grows downwards).
        var dx = -width / 2;
        var dy = (Ascent - 0.5) * fontSize;
        var (sin, cos) = Math.SinCos(rotation * Math.PI / 180);
        return (cx + dx * cos - dy * sin, cy + dx * sin + dy * cos);
    }

    /// <summary>Resolution for a flattened page: ~300 DPI as in 0.28, at least 1200 px wide, at most 6000 px on the longest edge.</summary>
    public static double FlattenDpi(PdfSize page)
    {
        var dpi = Math.Max(300, 1200 * 72 / page.Width);
        return Math.Min(Math.Min(dpi, 6000 * 72 / Math.Max(page.Width, page.Height)), 1200);
    }
}
