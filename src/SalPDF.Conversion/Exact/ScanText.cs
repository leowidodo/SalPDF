// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using SalPDF.Conversion.Exact.Support;

namespace SalPDF.Conversion.Exact;

/// <summary>
/// Rule <see cref="ConversionRules.WordScanText"/>: the text of a scanned page, read with OCR, in Word.
/// <list type="bullet">
/// <item>Lines: OCR boxes reach down to the descenders, so "Genpo" ended lower than "To" and a line fell apart into two
/// text boxes that overlapped. Words are put in lines by an estimated baseline instead.</item>
/// <item>Marks that are not text (a bullet read as "m", an envelope icon read as "&lt;]", a signature read as "2.")
/// stay in the page background, as the page shows them, instead of being typed as letters and erased.</item>
/// <item>Erasing: only the text's own ink goes (its colour sampled from the scan), filled in from around it, instead of a
/// rectangle with a wide margin that also took the bullets, icons and signature next to the text.</item>
/// </list>
/// </summary>
internal sealed partial class PdfConversionService
{
    /// <summary>Letters and marks that reach below the baseline.</summary>
    private const string Descenders = "gjpqy(),;[]{}|@_";

    /// <summary>The bottom of the word without its descenders: where it stands, for putting words in lines.</summary>
    private static double EstimatedBaseline(ConversionText word) =>
        word.Y + word.Height * (word.Text.Any(character => Descenders.Contains(character)) ? 0.77 : 1);

    /// <summary>The OCR words of a scanned page for Word: marks that are not text left out, the rest with their
    /// estimated baseline (for lines) and, for erasing, the colour of their ink in the scan.</summary>
    private static List<ConversionText> PrepareScanWords(IReadOnlyList<ConversionText> words, RenderedPage page)
    {
        var kept = words.Where(word => !IsScanMark(word, words, page))
            .Select(word => word with { GroupBaseline = EstimatedBaseline(word), InkHex = SampleInkHex(page, word) }).ToList();
        // Punctuation alone ("-" in "- Note -") has a box only around its own ink, half way up the line: it takes the
        // baseline of the word beside it.
        for (var index = 0; index < kept.Count; index++)
        {
            var mark = kept[index];
            if (mark.Text.Any(char.IsLetterOrDigit)) continue;
            var middle = mark.Y + mark.Height / 2;
            var neighbour = kept.Where(word => word.Text.Any(char.IsLetterOrDigit) && middle >= word.Y && middle <= word.Y + word.Height)
                .MinBy(word => Math.Min(Math.Abs(word.X - (mark.X + mark.Width)), Math.Abs(mark.X - (word.X + word.Width))));
            if (neighbour is not null) kept[index] = mark with { GroupBaseline = neighbour.GroupBaseline };
        }
        return kept;
    }

    /// <summary>
    /// Whether an OCR word is a mark that is not text:
    /// <list type="bullet">
    /// <item>much taller than the text of the page (a signature, a stamp);</item>
    /// <item>a solid block (a square bullet: letters cover far less of their box);</item>
    /// <item>a short token of symbols at the start of a line with a gap after it (an icon before an e-mail address or a
    /// phone number), such as "&lt;]", "LX!" or "©".</item>
    /// </list>
    /// </summary>
    private static bool IsScanMark(ConversionText word, IReadOnlyList<ConversionText> words, RenderedPage page)
    {
        var text = word.Text.Trim();
        if (text.Length == 0) return true;
        var heights = words.Where(item => item.Text.Count(char.IsLetter) >= 3).Select(item => item.Height).Order().ToArray();
        var typical = heights.Length == 0 ? word.Height : heights[heights.Length / 2];
        if (word.Height > typical * 2.2) return true;
        if (text.Length <= 2 && InkCoverage(page, word) >= 0.6) return true;
        var middle = word.Y + word.Height / 2;
        bool SameLine(ConversionText other) => other != word && Math.Abs(other.Y + other.Height / 2 - middle) <= typical * 0.6;
        // Positions across the page are fractions of its width, heights of its height: the text height across.
        var across = typical * page.Height / Math.Max(1, page.Width);
        var leading = !words.Any(other => SameLine(other) && other.X + other.Width <= word.X + 0.001 &&
                                          word.X - (other.X + other.Width) < across * 1.5);
        var next = words.Where(other => SameLine(other) && other.X >= word.X + word.Width - 0.001).MinBy(other => other.X);
        var gap = next is null ? double.PositiveInfinity : next.X - (word.X + word.Width);
        // A single letter or sign set apart at the start of a line (further than a space between words) is a bullet read
        // as a letter ("m", "a", "©").
        if (text.Length == 1 && !char.IsDigit(text[0]) && leading && gap >= across * 0.45) return true;
        if (text.Length > 3 || text.All(character => char.IsLetterOrDigit(character) || ".,:;-–'\"’“”()".Contains(character)))
            return false;
        return leading && gap >= across * 0.4;
    }

    /// <summary>How much of the word's box is dark (0–1).</summary>
    private static double InkCoverage(RenderedPage page, ConversionText word)
    {
        var (left, top, right, bottom) = Box(page, word);
        var dark = 0;
        for (var y = top; y < bottom; y++)
        for (var x = left; x < right; x++)
            if (Luminance(page, x, y) < 140) dark++;
        return (double)dark / Math.Max(1, (right - left) * (bottom - top));
    }

    /// <summary>The colour of the word's ink in the scan: the average of its darkest pixels (RRGGBB), or <c>null</c>
    /// when the box holds no ink.</summary>
    private static string? SampleInkHex(RenderedPage page, ConversionText word)
    {
        var (left, top, right, bottom) = Box(page, word);
        var samples = new List<(int Luminance, int Offset)>();
        for (var y = top; y < bottom; y++)
        for (var x = left; x < right; x++)
            samples.Add((Luminance(page, x, y), y * page.Stride + x * 4));
        if (samples.Count == 0) return null;
        var ink = samples.OrderBy(sample => sample.Luminance).Take(Math.Max(1, samples.Count / 10))
            .Where(sample => sample.Luminance < 160).ToArray();
        if (ink.Length == 0) return null;
        int Average(int channel) => (int)Math.Round(ink.Average(sample => (double)page.Pixels[sample.Offset + channel]));
        return $"{Average(2):X2}{Average(1):X2}{Average(0):X2}";
    }

    private static (int Left, int Top, int Right, int Bottom) Box(RenderedPage page, ConversionText word) =>
        (Math.Clamp((int)Math.Floor(word.X * page.Width), 0, page.Width - 1),
         Math.Clamp((int)Math.Floor(word.Y * page.Height), 0, page.Height - 1),
         Math.Clamp((int)Math.Ceiling((word.X + word.Width) * page.Width), 1, page.Width),
         Math.Clamp((int)Math.Ceiling((word.Y + word.Height) * page.Height), 1, page.Height));

    private static int Luminance(RenderedPage page, int x, int y)
    {
        var offset = y * page.Stride + x * 4;
        var alpha = page.Pixels[offset + 3];
        int Channel(int index) => (page.Pixels[offset + index] * alpha + 255 * (255 - alpha)) / 255;
        return (Channel(2) * 299 + Channel(1) * 587 + Channel(0) * 114) / 1000;
    }
}
