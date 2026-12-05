// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using SalPDF.Conversion.Exact.Support;

namespace SalPDF.Conversion.Exact;

/// <summary>
/// Rule <see cref="ConversionRules.WordKeepRuleLines"/>: table borders and other ruled lines must stay whole in the Word page
/// background. Erasing the text with a generous margin used to cut every line that passed near a word, so a table
/// border ended up in pieces. The lines are found in the rendered page as long, thin, straight runs of ink that are not
/// part of one word's glyphs.
/// </summary>
internal sealed partial class PdfConversionService
{
    /// <summary>
    /// A mask (one entry per pixel of <paramref name="page"/>) of the pixels on horizontal or vertical ruled lines.
    /// </summary>
    /// <param name="pageWidthPoints">Page width in points, to turn point sizes into pixels.</param>
    /// <param name="words">The page's text (normalised coordinates): a stroke inside a single word is a glyph, not a line.</param>
    private static bool[] FindRuleLines(RenderedPage page, double pageWidthPoints, IReadOnlyCollection<ConversionText> words)
    {
        int width = page.Width, height = page.Height;
        var pixelsPerPoint = width / Math.Max(1, pageWidthPoints);
        var ink = new bool[width * height];
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
                ink[y * width + x] = IsInk(page, x, y);

        // Thickness of the ink across each pixel: the vertical run for horizontal lines and the other way round.
        var verticalRun = RunLengths(ink, width, height, vertical: true);
        var horizontalRun = RunLengths(ink, width, height, vertical: false);

        var textHeight = words.Count == 0 ? 10 * pixelsPerPoint
            : words.Select(w => w.Height * height).Order().ElementAt(words.Count / 2);
        // Longer than glyph strokes of the body text, and thin: a filled box or a bold heading is not a line.
        var minimumHorizontal = Math.Max(16 * pixelsPerPoint, 2.0 * textHeight);
        var minimumVertical = Math.Max(10 * pixelsPerPoint, 1.4 * textHeight);
        var maximumThickness = Math.Max(2, Math.Min(3 * pixelsPerPoint, 0.3 * textHeight));
        var boxes = words.Select(w => (
            Left: (w.X * width) - pixelsPerPoint, Top: (w.Y * height) - pixelsPerPoint,
            Right: ((w.X + w.Width) * width) + pixelsPerPoint, Bottom: ((w.Y + w.Height) * height) + pixelsPerPoint)).ToArray();

        var mask = new bool[width * height];
        for (var y = 0; y < height; y++)
            Scan(width, x => y * width + x, verticalRun, minimumHorizontal,
                (start, end) => !boxes.Any(b => y >= b.Top && y <= b.Bottom && start >= b.Left && end <= b.Right));
        for (var x = 0; x < width; x++)
            Scan(height, y => y * width + x, horizontalRun, minimumVertical,
                (start, end) => !boxes.Any(b => x >= b.Left && x <= b.Right && start >= b.Top && end <= b.Bottom));
        return mask;

        // One row or column: runs of ink long enough, and thin over most of their length (crossings are thicker).
        void Scan(int length, Func<int, int> at, ushort[] across, double minimum, Func<int, int, bool> notInOneWord)
        {
            var start = -1;
            for (var i = 0; i <= length; i++)
            {
                var on = i < length && ink[at(i)];
                if (on && start < 0) start = i;
                if (on || start < 0) continue;
                var end = i;
                if (end - start >= minimum)
                {
                    var thin = 0;
                    for (var j = start; j < end; j++)
                        if (across[at(j)] <= maximumThickness) thin++;
                    if (thin >= 0.7 * (end - start) && notInOneWord(start, end))
                        for (var j = start; j < end; j++) mask[at(j)] = true;
                }
                start = -1;
            }
        }
    }

    /// <summary>For each pixel, the length of the run of ink it belongs to along the given direction (0 off ink).</summary>
    private static ushort[] RunLengths(bool[] ink, int width, int height, bool vertical)
    {
        var runs = new ushort[ink.Length];
        int lines = vertical ? width : height, length = vertical ? height : width;
        for (var line = 0; line < lines; line++)
        {
            var start = -1;
            for (var i = 0; i <= length; i++)
            {
                var index = i < length ? (vertical ? i * width + line : line * width + i) : -1;
                var on = index >= 0 && ink[index];
                if (on && start < 0) start = i;
                if (on || start < 0) continue;
                var run = (ushort)Math.Min(ushort.MaxValue, i - start);
                for (var j = start; j < i; j++) runs[vertical ? j * width + line : line * width + j] = run;
                start = -1;
            }
        }
        return runs;
    }

    /// <summary>Visibly darker than paper: light grey table borders count, anti-aliasing fringes of white do not.</summary>
    private static bool IsInk(RenderedPage page, int x, int y)
    {
        var offset = y * page.Stride + x * 4;
        var alpha = page.Pixels[offset + 3];
        var blue = (page.Pixels[offset] * alpha + 255 * (255 - alpha)) / 255;
        var green = (page.Pixels[offset + 1] * alpha + 255 * (255 - alpha)) / 255;
        var red = (page.Pixels[offset + 2] * alpha + 255 * (255 - alpha)) / 255;
        return red + green + blue < 660;
    }

    /// <summary>Whether a Word text box drawn for <paramref name="word"/> (see CreateWordTextBox) would lie over a line.</summary>
    private static bool TextBoxCoversRule(bool[] rules, RenderedPage page, ConversionText word, double pageWidth, double pageHeight)
    {
        var lineHeight = Math.Max(word.Height * pageHeight * 1.35, word.FontSize * 1.48) / pageHeight;
        var boxWidth = (word.Width * pageWidth * 1.08 + 6) / pageWidth;
        var left = Math.Clamp((int)Math.Floor(word.X * page.Width), 0, page.Width - 1);
        var top = Math.Clamp((int)Math.Floor(word.Y * page.Height), 0, page.Height - 1);
        var right = Math.Clamp((int)Math.Ceiling((word.X + boxWidth) * page.Width), left + 1, page.Width);
        var bottom = Math.Clamp((int)Math.Ceiling((word.Y + lineHeight) * page.Height), top + 1, page.Height);
        for (var y = top; y < bottom; y++)
            for (var x = left; x < right; x++)
                if (rules[y * page.Width + x]) return true;
        return false;
    }
}
