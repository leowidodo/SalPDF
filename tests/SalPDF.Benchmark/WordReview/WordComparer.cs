// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using SalPDF.Benchmark.Report;
using SalPDF.Benchmark.Scoring;
using SalPDF.Engine;

namespace SalPDF.Benchmark.WordReview;

/// <summary>How a page of the PDF came out; a share is 0 to 1, or <c>null</c> when the page has nothing of the kind.</summary>
internal sealed record PageReview(int Page)
{
    public int Words { get; init; }
    public IReadOnlyList<string> Missing { get; init; } = [];

    /// <summary>Words on the same page of the Word document, near their place.</summary>
    public double? Placed { get; init; }

    /// <summary>Words found near their place that also have their size and weight.</summary>
    public double? Styled { get; init; }

    /// <summary>How well the ink of both pages covers each other.</summary>
    public double? Look { get; init; }

    /// <summary>Ruled lines that are still drawn, near their place.</summary>
    public double? Lines { get; init; }

    /// <summary>Pictures that still show a picture at their place.</summary>
    public double? Pictures { get; init; }
}

/// <summary>A conversion compared with its PDF. Shares are 0 to 1; <c>null</c> was not measured.</summary>
internal sealed record WordReviewResult
{
    public int PdfPages { get; init; }
    public int? WordPages { get; init; }

    /// <summary>Words of the PDF that the Word document shows.</summary>
    public double? Words { get; init; }

    /// <summary>Words the Word document shows more often than the PDF.</summary>
    public IReadOnlyList<string> Extra { get; init; } = [];

    /// <summary>Groups of three words whose order in the document is that of the PDF.</summary>
    public double? Order { get; init; }

    /// <summary>Neighbours on a line of the PDF that are still neighbours in the document.</summary>
    public double? Together { get; init; }

    public double? Placed { get; init; }
    public double? Styled { get; init; }
    public double? Look { get; init; }
    public double? Lines { get; init; }
    public double? Pictures { get; init; }
    public IReadOnlyList<PageReview> Pages { get; init; } = [];

    /// <summary>One number to compare two conversions of the same PDF; what is not measured does not count.</summary>
    public double Score
    {
        get
        {
            (double? Value, double Weight)[] parts =
                [(Words, 0.30), (Together, 0.15), (Order, 0.10), (Placed, 0.15), (Styled, 0.05), (Look, 0.15), (Lines, 0.05), (Pictures, 0.05)];
            var measured = parts.Where(part => part.Value is not null).ToList();
            return measured.Count == 0 ? 0 : measured.Sum(part => part.Value!.Value * part.Weight) / measured.Sum(part => part.Weight);
        }
    }
}

/// <summary>
/// Compares a Word document with the PDF it was made from: the words against what Word shows (its own PDF of the
/// document), the order against the text of the document itself, and the look page by page. Needs no golden file, so any
/// PDF can be reviewed. Without Word's PDF only the text of the document is compared.
/// </summary>
internal static class WordComparer
{
    /// <summary>Points a word may stand off its place: about a line.</summary>
    public const double PlaceTolerance = 12;

    public const double PixelsPerPoint = 1.5;

    /// <summary>Pixels ink may be off its place (3 points).</summary>
    private const int InkReach = 4;

    /// <summary>Pixels a ruled line may be off its place (6 points).</summary>
    private const int LineReach = 9;

    public static WordReviewResult Compare(IPdfDocument pdf, IPdfDocument? printed, string docxText, Func<IPdfDocument, int, StructuredTextPage> read,
        CancellationToken cancellationToken = default)
    {
        var source = Enumerable.Range(0, pdf.PageCount).Select(page => ReviewPage.Read(read(pdf, page))).ToList();
        var shown = printed is null ? [] : Enumerable.Range(0, printed.PageCount).Select(page => ReviewPage.Read(read(printed, page))).ToList();
        var text = ReviewPage.Split(docxText).ToList();
        List<string> candidate = printed is null ? text : [.. shown.SelectMany(page => page.Words).Select(word => word.Text)];

        var (missing, extra) = Difference(source, candidate);
        var pages = new List<PageReview>();
        for (var page = 0; page < source.Count; page++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var review = new PageReview(page + 1) { Words = source[page].Words.Count, Missing = missing[page] };
            if (printed is not null && source[page].Words.Count > 0)
            {
                var (placed, styled) = Places(source[page], page < shown.Count ? shown[page] : null);
                review = review with { Placed = placed, Styled = styled };
            }
            if (printed is not null) review = Looks(review, pdf, printed, page, cancellationToken);
            pages.Add(review);
        }

        var total = pages.Sum(page => page.Words);
        return new WordReviewResult
        {
            PdfPages = pdf.PageCount,
            WordPages = printed?.PageCount,
            Words = total == 0 ? null : 1 - pages.Sum(page => page.Missing.Count) / (double)total,
            Extra = extra,
            Order = OrderOf([.. source.SelectMany(page => page.Words).Select(word => word.Text)], text),
            Together = TogetherOf(source, text),
            Placed = Mean(pages, page => page.Placed, page => page.Words),
            Styled = Mean(pages, page => page.Styled, page => page.Words),
            Look = Mean(pages, page => page.Look, _ => 1),
            Lines = Mean(pages, page => page.Lines, _ => 1),
            Pictures = Mean(pages, page => page.Pictures, _ => 1),
            Pages = pages,
        };
    }

    private static double? Mean(List<PageReview> pages, Func<PageReview, double?> value, Func<PageReview, double> weight)
    {
        var measured = pages.Where(page => value(page) is not null && weight(page) > 0).ToList();
        return measured.Count == 0 ? null : measured.Sum(page => value(page)!.Value * weight(page)) / measured.Sum(weight);
    }

    /// <summary>The words of each page that the candidate lacks, and the words it has too many of.</summary>
    internal static (List<List<string>> Missing, List<string> Extra) Difference(IReadOnlyList<ReviewPage> source, IReadOnlyList<string> candidate)
    {
        var left = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var word in candidate) left[word] = left.GetValueOrDefault(word) + 1;
        var pairs = candidate.Zip(candidate.Skip(1)).ToHashSet();
        var all = source.SelectMany((page, index) => page.Words.Select(word => (Page: index, word.Text))).ToList();

        // Words that stand next to the same neighbour go first, so what is called missing is the one that really is.
        var found = new bool[all.Count];
        foreach (var besideNeighbour in new[] { true, false })
            for (var i = 0; i < all.Count; i++)
            {
                if (found[i] || left.GetValueOrDefault(all[i].Text) == 0) continue;
                if (besideNeighbour && !(i > 0 && pairs.Contains((all[i - 1].Text, all[i].Text))) &&
                    !(i + 1 < all.Count && pairs.Contains((all[i].Text, all[i + 1].Text)))) continue;
                found[i] = true;
                left[all[i].Text]--;
            }

        // The same letters cut into words differently (a word over two lines) are neither missing nor extra.
        var letters = string.Concat(candidate);
        var recut = new System.Text.StringBuilder();
        for (var i = 0; i < all.Count; i++)
        {
            if (found[i]) continue;
            var around = string.Concat(all.Skip(Math.Max(0, i - 1)).Take(i == 0 ? 2 : 3).Select(word => word.Text));
            if (around.Length == all[i].Text.Length || !letters.Contains(around, StringComparison.Ordinal)) continue;
            found[i] = true;
            recut.Append(around).Append(' ');
        }
        var missing = source.Select(_ => new List<string>()).ToList();
        for (var i = 0; i < all.Count; i++)
            if (!found[i]) missing[all[i].Page].Add(all[i].Text);

        var cutOtherwise = recut.ToString();
        var extra = left.Where(entry => entry.Value > 0 && !cutOtherwise.Contains(entry.Key, StringComparison.Ordinal))
            .SelectMany(entry => Enumerable.Repeat(entry.Key, entry.Value)).ToList();
        return (missing, extra);
    }

    /// <summary>The share of word groups that keep their order: the longest run in order of the groups both have once.</summary>
    internal static double? OrderOf(IReadOnlyList<string> source, IReadOnlyList<string> candidate)
    {
        var places = Once(candidate);
        var order = Once(source).OrderBy(group => group.Value).Where(group => places.ContainsKey(group.Key)).Select(group => places[group.Key]).ToList();
        if (order.Count < 5) return null;
        var tails = new List<int>(); // the smallest last place of an ordered run of each length
        foreach (var place in order)
        {
            var at = tails.BinarySearch(place);
            if (at < 0) at = ~at;
            if (at == tails.Count) tails.Add(place);
            else tails[at] = place;
        }
        return tails.Count / (double)order.Count;

        static Dictionary<(string, string, string), int> Once(IReadOnlyList<string> words)
        {
            var groups = new Dictionary<(string, string, string), int>();
            for (var i = 0; i + 2 < words.Count; i++)
                if (!groups.TryAdd((words[i], words[i + 1], words[i + 2]), i)) groups[(words[i], words[i + 1], words[i + 2])] = -1;
            return groups.Where(group => group.Value >= 0).ToDictionary();
        }
    }

    private static double? TogetherOf(IReadOnlyList<ReviewPage> source, IReadOnlyList<string> text)
    {
        var pairs = new Dictionary<(string, string), int>();
        foreach (var pair in text.Zip(text.Skip(1))) pairs[pair] = pairs.GetValueOrDefault(pair) + 1;
        int total = 0, kept = 0;
        foreach (var line in source.SelectMany(page => page.Lines))
            for (var i = 0; i + 1 < line.Count; i++)
            {
                total++;
                var pair = (line[i].Text, line[i + 1].Text);
                if (pairs.GetValueOrDefault(pair) == 0) continue;
                pairs[pair]--;
                kept++;
            }
        return total == 0 ? null : kept / (double)total;
    }

    private static (double Placed, double? Styled) Places(ReviewPage source, ReviewPage? shown)
    {
        if (shown is null) return (0, null);
        var byText = shown.Words.GroupBy(word => word.Text).ToDictionary(group => group.Key, group => group.ToList(), StringComparer.Ordinal);
        int placed = 0, styled = 0;
        foreach (var word in source.Words)
        {
            if (!byText.TryGetValue(word.Text, out var same) || same.Count == 0) continue;
            var nearest = same.MinBy(other => Math.Max(Math.Abs(other.X - word.X), Math.Abs(other.Y - word.Y)))!;
            if (Math.Max(Math.Abs(nearest.X - word.X), Math.Abs(nearest.Y - word.Y)) > PlaceTolerance) continue;
            same.Remove(nearest);
            placed++;
            if (Math.Abs(nearest.Size - word.Size) <= 0.6 && nearest.Bold == word.Bold) styled++;
        }
        return (placed / (double)source.Words.Count, placed == 0 ? null : styled / (double)placed);
    }

    private static PageReview Looks(PageReview review, IPdfDocument pdf, IPdfDocument printed, int page, CancellationToken cancellationToken)
    {
        var bitmap = pdf.Render(page, 72 * PixelsPerPoint, cancellationToken);
        var (width, height) = (bitmap.Width, bitmap.Height);
        var ink = Ink(bitmap, width, height);
        var other = page < printed.PageCount ? Ink(printed.Render(page, 72 * PixelsPerPoint, cancellationToken), width, height) : new bool[ink.Length];
        var lines = RuleMetric.Lines(ink, width, height);
        var pictures = Pictures(pdf, page);
        var shown = page < printed.PageCount ? Pictures(printed, page) : [];
        return review with
        {
            Look = LookOf(ink, other, width, height),
            Lines = lines.Count(on => on) < RuleMetric.MinimumHorizontal * PixelsPerPoint ? null
                : Covered(lines, Grow(RuleMetric.Lines(other, width, height), width, height, LineReach)),
            Pictures = pictures.Count == 0 ? null : pictures.Average(area => shown.Sum(s => Overlap(area, s)) >= 0.5 * area.Width * area.Height ? 1 : 0.0),
        };
    }

    /// <summary>How much of the ink of either page has ink of the other near it (harmonic mean); two empty pages are alike.</summary>
    internal static double LookOf(bool[] a, bool[] b, int width, int height)
    {
        var (inA, inB) = (a.Contains(true), b.Contains(true));
        if (!inA || !inB) return inA == inB ? 1 : 0;
        var recall = Covered(a, Grow(b, width, height, InkReach));
        var precision = Covered(b, Grow(a, width, height, InkReach));
        return recall + precision == 0 ? 0 : 2 * recall * precision / (recall + precision);
    }

    private static double Covered(bool[] ink, bool[] by)
    {
        int total = 0, covered = 0;
        for (var i = 0; i < ink.Length; i++)
        {
            if (!ink[i]) continue;
            total++;
            if (by[i]) covered++;
        }
        return total == 0 ? 1 : covered / (double)total;
    }

    /// <summary>The ink of a page on a raster of the given size (pages of different size are laid over each other at the top left).</summary>
    internal static bool[] Ink(PdfBitmap bitmap, int width, int height)
    {
        var ink = new bool[width * height];
        for (var y = 0; y < Math.Min(height, bitmap.Height); y++)
            for (var x = 0; x < Math.Min(width, bitmap.Width); x++)
            {
                var s = y * bitmap.Stride + x * 4;
                ink[y * width + x] = bitmap.Pixels[s] + bitmap.Pixels[s + 1] + bitmap.Pixels[s + 2] < 660;
            }
        return ink;
    }

    /// <summary>Every pixel with ink at most <paramref name="reach"/> pixels away.</summary>
    internal static bool[] Grow(bool[] ink, int width, int height, int reach)
    {
        return Along(Along(ink, height, width, 1, width), width, height, width, 1);

        bool[] Along(bool[] from, int lines, int length, int step, int lineStep)
        {
            var to = new bool[from.Length];
            for (var line = 0; line < lines; line++)
            {
                var last = int.MinValue / 2;
                for (var i = 0; i < length; i++)
                {
                    if (from[line * lineStep + i * step]) last = i;
                    to[line * lineStep + i * step] = i - last <= reach;
                }
                last = int.MaxValue / 2;
                for (var i = length - 1; i >= 0; i--)
                {
                    if (from[line * lineStep + i * step]) last = i;
                    if (last - i <= reach) to[line * lineStep + i * step] = true;
                }
            }
            return to;
        }
    }

    /// <summary>Pictures large enough to see, cut to the page.</summary>
    private static List<PdfRect> Pictures(IPdfDocument document, int page)
    {
        var size = document.GetPageSize(page);
        var result = new List<PdfRect>();
        foreach (var image in document.ExtractImages(page))
        {
            double left = Math.Max(0, image.Bounds.X), top = Math.Max(0, image.Bounds.Y);
            double right = Math.Min(size.Width, image.Bounds.Right), bottom = Math.Min(size.Height, image.Bounds.Bottom);
            if (right - left >= 12 && bottom - top >= 12) result.Add(new PdfRect(left, top, right - left, bottom - top));
        }
        return result;
    }

    private static double Overlap(PdfRect a, PdfRect b) =>
        Math.Max(0, Math.Min(a.Right, b.Right) - Math.Max(a.X, b.X)) * Math.Max(0, Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Y, b.Y));

    /// <summary>Both pages over each other: grey where they agree, red what only the PDF has, blue what only Word shows.</summary>
    public static Canvas Overlay(PdfBitmap pdf, PdfBitmap? word)
    {
        var (width, height) = (Math.Max(pdf.Width, word?.Width ?? 0), Math.Max(pdf.Height, word?.Height ?? 0));
        var a = Ink(pdf, width, height);
        var b = word is null ? new bool[a.Length] : Ink(word, width, height);
        var (nearA, nearB) = (Grow(a, width, height, 2), Grow(b, width, height, 2));
        var canvas = new Canvas(width, height);
        for (var i = 0; i < a.Length; i++)
        {
            if (a[i]) canvas.Blend(i % width, i / width, nearB[i] ? new Rgb(173, 181, 189) : new Rgb(214, 51, 108), 1);
            else if (b[i]) canvas.Blend(i % width, i / width, nearA[i] ? new Rgb(206, 212, 218) : new Rgb(28, 126, 214), 1);
        }
        return canvas;
    }
}
