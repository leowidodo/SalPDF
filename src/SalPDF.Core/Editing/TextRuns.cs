// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using SalPDF.Engine;

namespace SalPDF.Core.Editing;

/// <summary>A piece of a text line that is edited as a whole, with the look to give its replacement.</summary>
public sealed record TextRun(string Text, PdfRect Bounds, double FontSize, StandardFont Font, TextStyle Style, PdfColor Color, double Baseline)
{
    /// <summary>A text edit that starts with this run's text and look.</summary>
    public TextEdit ToEdit(bool isScan = false, PdfColor? background = null) => new()
    {
        Area = Bounds,
        OriginalText = Text,
        Text = Text,
        FontSize = FontSize,
        Font = Font,
        Style = Style & (TextStyle.Bold | TextStyle.Italic),
        Color = Color,
        Baseline = Baseline,
        IsScan = isScan,
        Background = background ?? new PdfColor(255, 255, 255),
    };
}

/// <summary>
/// Splits page text into editable runs and finds the one under a point. A line splits where the font or size changes
/// or where a gap is wider than the font size (table columns, tab stops), much like the separately positioned text
/// runs SalPDF 0.28 could edit.
/// </summary>
public static class TextRuns
{
    public static IReadOnlyList<TextRun> Split(StructuredTextPage page)
    {
        ArgumentNullException.ThrowIfNull(page);
        var runs = new List<TextRun>();
        foreach (var line in page.Blocks.SelectMany(b => b.Lines))
        {
            var current = new List<TextChar>();
            TextChar? previous = null;
            foreach (var c in line.Chars)
            {
                if (previous is not null && current.Count > 0 && Breaks(previous, c))
                {
                    Add(runs, current);
                    current = [];
                }
                current.Add(c);
                if (!string.IsNullOrWhiteSpace(c.Text)) previous = c;
            }
            Add(runs, current);
        }
        return runs;
    }

    /// <summary>The run whose box contains (<paramref name="x"/>, <paramref name="y"/>), or the nearest one within
    /// <paramref name="tolerance"/> points; null when there is none.</summary>
    public static TextRun? At(StructuredTextPage page, double x, double y, double tolerance = 2)
    {
        TextRun? best = null;
        var bestDistance = double.MaxValue;
        foreach (var run in Split(page))
        {
            var b = run.Bounds;
            var dx = Math.Max(Math.Max(b.X - x, x - b.Right), 0);
            var dy = Math.Max(Math.Max(b.Y - y, y - b.Bottom), 0);
            var distance = Math.Sqrt(dx * dx + dy * dy);
            if (distance <= tolerance && distance < bestDistance)
            {
                best = run;
                bestDistance = distance;
            }
        }
        return best;
    }

    private static bool Breaks(TextChar previous, TextChar next)
    {
        var size = Math.Max(previous.FontSize, 1);
        if (Math.Abs(previous.FontSize - next.FontSize) > 0.5 || previous.FontName != next.FontName ||
            (previous.Style & (TextStyle.Bold | TextStyle.Italic)) != (next.Style & (TextStyle.Bold | TextStyle.Italic)))
            return !string.IsNullOrWhiteSpace(next.Text);
        return next.Bounds.X - previous.Bounds.Right > size;
    }

    private static void Add(List<TextRun> runs, List<TextChar> chars)
    {
        var visible = chars.Where(c => !string.IsNullOrWhiteSpace(c.Text)).ToList();
        if (visible.Count == 0) return;
        var first = chars.FindIndex(c => !string.IsNullOrWhiteSpace(c.Text));
        var last = chars.FindLastIndex(c => !string.IsNullOrWhiteSpace(c.Text));
        var text = string.Concat(chars.Skip(first).Take(last - first + 1).Select(c => c.Text));
        var x0 = visible.Min(c => c.Bounds.X);
        var y0 = visible.Min(c => c.Bounds.Y);
        var x1 = visible.Max(c => c.Bounds.Right);
        var y1 = visible.Max(c => c.Bounds.Bottom);
        var size = Median(visible.Select(c => c.FontSize));
        var baselines = visible.Select(c => c.Baseline).Where(b => !double.IsNaN(b)).ToList();
        var baseline = baselines.Count > 0 ? Median(baselines) : y1 - size * 0.2;
        var sample = visible.GroupBy(c => (c.FontName, c.Style)).MaxBy(g => g.Count())!.First();
        var color = visible.GroupBy(c => c.Color).MaxBy(g => g.Count())!.Key;
        runs.Add(new TextRun(text, new PdfRect(x0, y0, x1 - x0, y1 - y0), Math.Round(size, 1), FontFor(sample), sample.Style, color, baseline));
    }

    /// <summary>The standard family closest to a font: serif → Times, monospace → Courier, otherwise Helvetica.</summary>
    public static StandardFont FontFor(TextChar c)
    {
        ArgumentNullException.ThrowIfNull(c);
        var name = c.FontName;
        if (c.Style.HasFlag(TextStyle.Monospace) || name.Contains("Courier", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("Mono", StringComparison.OrdinalIgnoreCase) || name.Contains("Consolas", StringComparison.OrdinalIgnoreCase))
            return StandardFont.Courier;
        if (c.Style.HasFlag(TextStyle.Serif) || name.Contains("Times", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("Serif", StringComparison.OrdinalIgnoreCase) && !name.Contains("Sans", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("Cambria", StringComparison.OrdinalIgnoreCase) || name.Contains("Georgia", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("Garamond", StringComparison.OrdinalIgnoreCase))
            return StandardFont.Times;
        return StandardFont.Helvetica;
    }

    private static double Median(IEnumerable<double> values)
    {
        var sorted = values.Order().ToArray();
        return sorted.Length == 0 ? 0 : sorted[sorted.Length / 2];
    }
}
