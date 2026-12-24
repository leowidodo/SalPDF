// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using SalPDF.Core.Viewing;
using SalPDF.Engine;

namespace SalPDF.Core.Editing;

/// <summary>
/// Which way text runs on a page: 0 from left to right, 90 from top to bottom (turned clockwise, as in narrow table
/// columns), 180 upside down, 270 from bottom to top. Text is edited on the page turned back by that, where it stands
/// upright like any other text (<see cref="TextEdit.Direction"/>).
/// </summary>
public static class TextDirections
{
    /// <summary>The direction of a line; 0 for slanted text and where the engine does not tell.</summary>
    public static int Of(TextLine line)
    {
        ArgumentNullException.ThrowIfNull(line);
        var chars = line.Chars.Where(c => !string.IsNullOrWhiteSpace(c.Text) && !double.IsNaN(c.OriginX) && !double.IsNaN(c.Baseline) &&
            c.Bounds.Width > 0 && c.Bounds.Height > 0).ToList();
        if (chars.Count == 0) return 0;
        var (dx, dy) = (Math.Abs(chars[^1].OriginX - chars[0].OriginX), Math.Abs(chars[^1].Baseline - chars[0].Baseline));
        int[] possible = [0, 90, 180, 270];
        if (dx > 0.01 || dy > 0.01)
        {
            // Along the page's edges only: slanted text (a watermark) stays as it is.
            if (Math.Min(dx, dy) > 0.1 * Math.Max(dx, dy)) return 0;
            possible = dx > dy ? [0, 180] : [90, 270];
        }
        // The pen stands at the start of a character's box and about a fifth of its height above the bottom: where that
        // is on the page tells how the character is turned, also for a single one and for text written from right to left.
        return chars.GroupBy(c => possible.MinBy(d => Distance(c, d))).MaxBy(g => g.Count())!.Key;
    }

    private static double Distance(TextChar c, int direction)
    {
        var (x, y) = ((c.OriginX - c.Bounds.X) / c.Bounds.Width, (c.Baseline - c.Bounds.Y) / c.Bounds.Height);
        var (px, py) = direction switch { 90 => (0.2, 0.0), 180 => (1.0, 0.2), 270 => (0.8, 1.0), _ => (0.0, 0.8) };
        return (x - px) * (x - px) + (y - py) * (y - py);
    }

    /// <summary>The direction of the text at a point, or of the nearest within <paramref name="tolerance"/> points; 0 without any.</summary>
    public static int At(StructuredTextPage page, double x, double y, double tolerance = 2)
    {
        ArgumentNullException.ThrowIfNull(page);
        TextLine? nearest = null;
        var best = tolerance;
        foreach (var line in page.Blocks.SelectMany(b => b.Lines))
            foreach (var c in line.Chars.Where(c => !string.IsNullOrWhiteSpace(c.Text)))
            {
                var b = TextRuns.VisibleBox(c);
                var (dx, dy) = (Math.Max(Math.Max(b.X - x, x - b.Right), 0), Math.Max(Math.Max(b.Y - y, y - b.Bottom), 0));
                var distance = Math.Sqrt(dx * dx + dy * dy);
                if (nearest is null ? distance <= best : distance < best) (nearest, best) = (line, distance);
            }
        return nearest is null ? 0 : Of(nearest);
    }

    /// <summary>
    /// The lines of <paramref name="page"/> that run in <paramref name="direction"/>, on the page turned so that they
    /// stand upright. The other lines are left out: they would be mixed up with these.
    /// </summary>
    public static StructuredTextPage Upright(StructuredTextPage page, int direction)
    {
        ArgumentNullException.ThrowIfNull(page);
        var blocks = page.Blocks.Select(b => new TextBlock(b.Bounds, [.. b.Lines.Where(l => Of(l) == direction)])).Where(b => b.Lines.Count > 0);
        return PageGeometry.Rotate(page with { Blocks = [.. blocks] }, -direction);
    }
}
