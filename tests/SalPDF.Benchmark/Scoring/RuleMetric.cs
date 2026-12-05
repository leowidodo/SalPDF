// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using SalPDF.Benchmark.Readers;
using SalPDF.Engine;

namespace SalPDF.Benchmark.Scoring;

/// <summary>
/// Ruled-line metric (<see cref="Metrics.Rules"/>, Word only): the share of the source page's ruled lines (table borders,
/// separators, form lines) that is still visible in the Word page as Word draws it (<see cref="DocxComposite"/>). A line
/// erased with the text next to it, or hidden under a white text box, counts as missing; a native Word table border
/// counts as present. A line is a straight run of ink at least <see cref="MinimumHorizontal"/> /
/// <see cref="MinimumVertical"/> points long and at most <see cref="MaximumThickness"/> thick, so body text never counts.
/// Not part of the composite: it is gated on its own once the baseline has it.
/// </summary>
public static class RuleMetric
{
    public const double PixelsPerPoint = 1.5;
    public const double MinimumHorizontal = 24, MinimumVertical = 18, MaximumThickness = 3;

    /// <summary>Tolerance across the line, in pixels: a line drawn one pixel off still counts.</summary>
    private const int Reach = 2;

    /// <summary>The score, or <c>null</c> when the source has (almost) no ruled lines.</summary>
    public static double? Score(IPdfEngine engine, string sourcePdf, string docx, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(engine);
        var candidate = DocxComposite.Read(docx, PixelsPerPoint);
        using var pdf = engine.Open(sourcePdf);
        long total = 0, kept = 0;
        for (var p = 0; p < pdf.PageCount; p++)
        {
            var bitmap = pdf.Render(p, 72 * PixelsPerPoint, cancellationToken);
            var source = new bool[bitmap.Width * bitmap.Height];
            for (var y = 0; y < bitmap.Height; y++)
                for (var x = 0; x < bitmap.Width; x++)
                {
                    var s = y * bitmap.Stride + x * 4;
                    source[y * bitmap.Width + x] = bitmap.Pixels[s] + bitmap.Pixels[s + 1] + bitmap.Pixels[s + 2] < 660;
                }
            var lines = Lines(source, bitmap.Width, bitmap.Height);
            var page = p < candidate.Count ? candidate[p] : null;
            for (var i = 0; i < lines.Length; i++)
            {
                if (!lines[i]) continue;
                total++;
                if (page is not null && InkNear(page, i % bitmap.Width * page.Width / bitmap.Width, i / bitmap.Width * page.Height / bitmap.Height))
                    kept++;
            }
        }
        return total < MinimumHorizontal * PixelsPerPoint ? null : Math.Round(kept / (double)total, 6);
    }

    private static bool InkNear(DocxComposite.InkPage page, int x, int y)
    {
        for (var dy = -Reach; dy <= Reach; dy++)
            for (var dx = -Reach; dx <= Reach; dx++)
            {
                int px = x + dx, py = y + dy;
                if (px >= 0 && py >= 0 && px < page.Width && py < page.Height && page.Ink[py * page.Width + px]) return true;
            }
        return false;
    }

    /// <summary>Pixels on long, thin horizontal or vertical runs of ink.</summary>
    internal static bool[] Lines(bool[] ink, int width, int height)
    {
        var lines = new bool[ink.Length];
        var thickness = (int)Math.Ceiling(MaximumThickness * PixelsPerPoint);
        Mark(width, height, MinimumHorizontal * PixelsPerPoint, (row, i) => row * width + i, (row, i, d) => (row + d) * width + i, height);
        Mark(height, width, MinimumVertical * PixelsPerPoint, (column, i) => i * width + column, (column, i, d) => i * width + column + d, width);
        return lines;

        // Along each line of pixels: runs of ink long enough whose thickness across is small over most of the run.
        void Mark(int length, int lineCount, double minimum, Func<int, int, int> at, Func<int, int, int, int> across, int acrossCount)
        {
            for (var line = 0; line < lineCount; line++)
            {
                var start = -1;
                for (var i = 0; i <= length; i++)
                {
                    var on = i < length && ink[at(line, i)];
                    if (on && start < 0) start = i;
                    if (on || start < 0) continue;
                    if (i - start >= minimum)
                    {
                        var thin = 0;
                        for (var j = start; j < i; j++)
                        {
                            var run = 1;
                            for (var d = 1; d <= thickness && line - d >= 0 && ink[across(line, j, -d)]; d++) run++;
                            for (var d = 1; d <= thickness && line + d < acrossCount && ink[across(line, j, d)]; d++) run++;
                            if (run <= thickness) thin++;
                        }
                        if (thin >= 0.7 * (i - start))
                            for (var j = start; j < i; j++) lines[at(line, j)] = true;
                    }
                    start = -1;
                }
            }
        }
    }
}
