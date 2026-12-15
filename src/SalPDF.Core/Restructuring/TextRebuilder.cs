// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using SalPDF.Engine;

namespace SalPDF.Core.Restructuring;

/// <summary>
/// Turns the words OCR read into native text: each word is compared with the standard faces (<see cref="FontAtlas"/>),
/// then the words of a line, and the lines of the page, agree on family, style, size and colour, so one misjudged word
/// does not change the look of a line. Words whose ink does not look like the text read (a signature, a stamp, an icon)
/// are left out: they stay pictures.
/// </summary>
internal static class TextRebuilder
{
    /// <summary>A line fits no face this badly unless it is not text.</summary>
    private const double Unlike = 0.35;

    /// <summary>The connected ink of the page: the number of each pixel's part (0 = none) and the parts.</summary>
    private sealed record InkParts(int[] Labels, List<Blob> Blobs);

    private sealed class Word
    {
        public required string Text { get; init; }
        public required Box Box { get; init; }
        public FaceFit[]? Fits { get; init; }
        public int Letters { get; init; }
        public PdfColor Color { get; init; }
        public TextStyle Style { get; set; }
    }

    /// <param name="InkWidth">Width of the words as the face is designed, in ems.</param>
    /// <param name="Width">Width of the words on the scan, in points.</param>
    private sealed record Run(NativeText Text, int Letters, double InkWidth, double Width);

    /// <returns>The text, and the boxes (pixels) of the words it holds.</returns>
    public static (List<NativeText> Texts, List<Box> Words) Rebuild(PageRaster page, StructuredTextPage read, FontAtlas atlas, bool[] ink,
        IReadOnlyList<NativeRule> rules, IReadOnlyList<NativeFill> fills, IReadOnlyList<Box> pictures)
    {
        var labels = new int[ink.Length];
        var parts = new InkParts(labels, PageRaster.Blobs(ink, page.Width, page.Height, labels));
        var segments = new List<List<Word>>();
        foreach (var line in read.Blocks.SelectMany(b => b.Lines))
        {
            var words = Split(line).Select(w => Measure(page, w.Text, w.Bounds, atlas, parts, fills)).OfType<Word>()
                .Where(w => !pictures.Any(p => p.Overlap(w.Box) > w.Box.Area / 2)).OrderBy(w => w.Box.Left).ToList();
            // A letter at the start of a line that does not look like it is a bullet or a tick box: it stays a picture.
            if (words.Count > 0 && words[0] is { Text: [var only] } first && char.IsLetter(only) && Best(first.Fits) < 0.7) words.RemoveAt(0);
            segments.AddRange(Segments(page, words, rules));
        }
        segments.RemoveAll(s => !IsText(s));
        if (segments.Count == 0) return ([], []);

        var all = segments.SelectMany(s => s).ToList();
        var family = Family(all, out _);
        var texts = new List<Run>();
        foreach (var segment in segments)
        {
            // A line keeps the page's family unless it is clearly set in another one.
            var own = Family(segment, out var lead);
            var chosen = own != family && lead > 0.06 && segment.Sum(w => w.Letters) >= 6 ? own : family;
            texts.AddRange(Build(page, segment, all, chosen, atlas));
        }
        return (EvenSizes(texts), [.. all.Select(w => w.Box)]);
    }

    private static IEnumerable<(string Text, PdfRect Bounds)> Split(TextLine line)
    {
        var text = "";
        double x0 = 0, y0 = 0, x1 = 0, y1 = 0;
        foreach (var c in line.Chars)
        {
            if (string.IsNullOrWhiteSpace(c.Text))
            {
                if (text.Length > 0) yield return (text, new PdfRect(x0, y0, x1 - x0, y1 - y0));
                text = "";
                continue;
            }
            if (text.Length == 0) (x0, y0, x1, y1) = (c.Bounds.X, c.Bounds.Y, c.Bounds.Right, c.Bounds.Bottom);
            else (x0, y0, x1, y1) = (Math.Min(x0, c.Bounds.X), Math.Min(y0, c.Bounds.Y), Math.Max(x1, c.Bounds.Right), Math.Max(y1, c.Bounds.Bottom));
            text += c.Text;
        }
        if (text.Length > 0) yield return (text, new PdfRect(x0, y0, x1 - x0, y1 - y0));
    }

    private static Word? Measure(PageRaster page, string text, PdfRect bounds, FontAtlas atlas, InkParts parts, IReadOnlyList<NativeFill> fills)
    {
        // Ligatures become letters; characters the standard fonts lack are dropped (OCR reads Latin text only).
        var clean = string.Concat(text.Replace("ﬁ", "fi", StringComparison.Ordinal).Replace("ﬂ", "fl", StringComparison.Ordinal)
            .Where(c => NativePageWriter.Code(c) >= 0));
        if (clean.Length == 0) return null;
        double x = bounds.X + bounds.Width / 2, y = bounds.Y + bounds.Height / 2;
        var around = fills.LastOrDefault(f => f.Area.X <= x && f.Area.Right >= x && f.Area.Y <= y && f.Area.Bottom >= y);
        var light = around is null || Inks.Luma(around.Color) > ScanRestructurer.DarkGround;
        var paper = around?.Color ?? Inks.White;
        if (Crop(page, page.ToPixels(bounds), paper, light ? parts : null, out var box, out var color) is not { } crop) return null;
        var fits = atlas.Fit(clean, crop, box.Width, box.Height);
        if (Best(fits) < 0.5)
        {
            // OCR sometimes gives a word the height of two lines: keep the one that looks like it.
            foreach (var band in Bands(crop, box))
                if (Crop(page, band, paper, light ? parts : null, out var cut, out var tint) is { } part
                    && atlas.Fit(clean, part, cut.Width, cut.Height) is { } better && Best(better) > Best(fits) + 0.1)
                    (crop, box, color, fits) = (part, cut, tint, better);
        }
        foreach (var other in Lookalikes(clean))
            if (atlas.Fit(other, crop, box.Width, box.Height) is { } better && Best(better) > Best(fits) + 0.035)
                (clean, fits) = (other, better);
        if (clean.Length <= 2 && Best(fits) < Unlike) return null;
        // A wrong digit is worse than a number that cannot be edited: a doubtful one stays a picture.
        if (fits is not null && clean.Any(char.IsAsciiDigit)
            && atlas.HasDoubtfulDigit(clean, Array.FindIndex(fits, f => f.Score == Best(fits)), crop, box.Width, box.Height)) return null;
        return new Word { Text = clean, Box = box, Color = color, Letters = clean.Count(char.IsLetterOrDigit), Fits = fits };
    }

    private static double Best(FaceFit[]? fits) => fits is null ? -1 : fits.Max(f => f.Score);

    /// <summary>Rows of ink in a word's box with empty rows between them, when there are several.</summary>
    private static List<Box> Bands(float[] crop, Box box)
    {
        var bands = new List<Box>();
        var start = -1;
        for (var y = 0; y <= box.Height; y++)
        {
            var ink = y < box.Height && crop.AsSpan(y * box.Width, box.Width).ContainsAnyInRange(0.45f, 1f);
            if (ink && start < 0) start = y;
            if (ink || start < 0) continue;
            bands.Add(new Box(box.Left, box.Top + start, box.Right, box.Top + y));
            start = -1;
        }
        var tallest = bands.Count == 0 ? 0 : bands.Max(b => b.Height);
        bands.RemoveAll(b => b.Height < 0.5 * tallest);
        return bands.Count > 1 ? bands : [];
    }

    /// <summary>Marks OCR takes for each other. Letters and digits are never exchanged: judged by shape alone that spoils
    /// more words than it mends, and an amount must stay as it was read.</summary>
    private static readonly Dictionary<char, char> s_lookalikes = new()
    {
        ['|'] = 'I', ['\u00AB'] = '<', ['\u00BB'] = '>', ['\u2018'] = '*', ['\u00B0'] = '*',
    };

    /// <summary>The word with one mark exchanged, or a per cent sign for "Yo".</summary>
    private static IEnumerable<string> Lookalikes(string text)
    {
        if (text.Contains("Yo", StringComparison.Ordinal)) yield return text.Replace("Yo", "%", StringComparison.Ordinal);
        if (text.Length > 1 && text.All(c => c == '|')) yield return new string('I', text.Length);
        for (var i = 0; i < text.Length; i++)
            if (s_lookalikes.TryGetValue(text[i], out var other)) yield return string.Concat(text.AsSpan(0, i), [other], text.AsSpan(i + 1));
    }

    /// <summary>The ink of a word (0 background – 1 its full colour), cut to the ink.</summary>
    /// <param name="parts">The connected ink of the page, or null to take everything unlike the background (light text on a
    /// dark area). Only parts that lie mostly in the word are its ink: not the descenders of the line above.</param>
    private static float[]? Crop(PageRaster page, Box box, PdfColor background, InkParts? parts, out Box cut, out PdfColor color)
    {
        cut = default;
        color = default;
        var area = box.Grow(2).Clip(page.Width, page.Height);
        var own = new HashSet<int>();
        if (parts is not null)
        {
            var reach = box.Grow(Math.Max(2, box.Height / 4)).Clip(page.Width, page.Height);
            for (var y = box.Top; y < box.Bottom; y++)
                for (var x = box.Left; x < box.Right; x++)
                    if (parts.Labels[y * page.Width + x] is > 0 and var label && !own.Contains(label) && parts.Blobs[label - 1].Box is var part
                        && part.Height <= Math.Max(box.Height * 1.5, box.Height + 4) && part.Overlap(box) >= 0.35 * part.Area) own.Add(label);
            foreach (var label in own) area = area.Union(parts.Blobs[label - 1].Box.Grow(1));
            area = new Box(Math.Max(area.Left, reach.Left), Math.Max(area.Top, reach.Top), Math.Min(area.Right, reach.Right), Math.Min(area.Bottom, reach.Bottom));
        }
        bool Mine(int x, int y) => parts is null || (x >= 0 && y >= 0 && x < page.Width && y < page.Height && own.Contains(parts.Labels[y * page.Width + x]));
        var distances = new List<(int Distance, PdfColor Color)>();
        for (var y = area.Top; y < area.Bottom; y++)
            for (var x = area.Left; x < area.Right; x++)
                if (Mine(x, y))
                {
                    var pixel = page.Color(x, y);
                    distances.Add((Inks.Distance(pixel, background), pixel));
                }
        if (distances.Count < 6) return null;
        distances.Sort((a, b) => b.Distance.CompareTo(a.Distance));
        var strong = distances[..Math.Max(3, distances.Count / 5)];
        var full = strong[strong.Count / 2].Distance;
        if (full < 24) return null;
        color = Inks.Snap(Inks.Middle([.. strong.Select(s => s.Color)]));

        var shares = new float[area.Width * area.Height];
        int left = area.Width, top = area.Height, right = 0, bottom = 0;
        for (int y = area.Top, i = 0; y < area.Bottom; y++)
            for (var x = area.Left; x < area.Right; x++, i++)
            {
                // Next to ink counts too: the soft edge of a stroke tells its thickness.
                if (!Mine(x, y) && !Mine(x - 1, y) && !Mine(x + 1, y) && !Mine(x, y - 1) && !Mine(x, y + 1)) continue;
                var share = Math.Min(1f, Inks.Distance(page.Color(x, y), background) / (float)full);
                shares[i] = share;
                if (share < 0.45f) continue;
                (left, right) = (Math.Min(left, x - area.Left), Math.Max(right, x - area.Left + 1));
                (top, bottom) = (Math.Min(top, y - area.Top), Math.Max(bottom, y - area.Top + 1));
            }
        if (right <= left || bottom <= top) return null;
        cut = new Box(area.Left + left, area.Top + top, area.Left + right, area.Top + bottom);
        var result = new float[cut.Width * cut.Height];
        for (var y = 0; y < cut.Height; y++) Array.Copy(shares, (top + y) * area.Width + left, result, y * cut.Width, cut.Width);
        return result;
    }

    /// <summary>A line read across table cells or columns is several texts: cut at ruled lines and wide gaps.</summary>
    private static IEnumerable<List<Word>> Segments(PageRaster page, List<Word> words, IReadOnlyList<NativeRule> rules)
    {
        if (words.Count == 0) yield break;
        var height = words.Select(w => w.Box.Height).Order().ElementAt(words.Count / 2);
        var current = new List<Word> { words[0] };
        for (var i = 1; i < words.Count; i++)
        {
            Box a = words[i - 1].Box, b = words[i].Box;
            double middle = (b.Top + b.Bottom) / 2.0 / page.Scale, from = (a.Right - 2) / page.Scale, to = (b.Left + 2) / page.Scale;
            if (b.Left - a.Right > height * 2.2 || rules.Any(r => !r.IsHorizontal && r.X1 >= from && r.X1 <= to && r.Y1 <= middle && r.Y2 >= middle))
            {
                yield return current;
                current = [];
            }
            current.Add(words[i]);
        }
        yield return current;
    }

    private static bool IsText(List<Word> segment)
    {
        var letters = segment.Sum(w => w.Letters);
        // Marks alone (a colon, a dash) count as much as a letter.
        return letters == 0 ? segment.Max(w => Best(w.Fits)) >= Unlike : segment.Sum(w => Best(w.Fits) * w.Letters) / letters >= Unlike;
    }

    private static StandardFont Family(IEnumerable<Word> words, out double lead)
    {
        var scores = new double[3];
        var letters = 0;
        foreach (var word in words)
        {
            if (word.Fits is not { } fits || word.Letters < 2) continue;
            letters += word.Letters;
            for (var f = 0; f < 3; f++) scores[f] += word.Letters * fits.Skip(f * 4).Take(4).Max(x => x.Score);
        }
        var best = Array.IndexOf(scores, scores.Max());
        lead = letters == 0 ? 0 : (scores[best] - scores.Where((_, i) => i != best).Max()) / letters;
        return (StandardFont)best;
    }

    private static IEnumerable<Run> Build(PageRaster page, List<Word> segment, List<Word> all, StandardFont family, FontAtlas atlas)
    {
        // 1. The style of the line, then words that clearly differ from it.
        var styled = segment.Where(w => w.Fits is not null && w.Letters >= 2).ToList();
        if (styled.Count == 0) styled = [.. segment.Where(w => w.Fits is not null && w.Letters > 0)];
        var height = styled.Count == 0 ? 0 : Middle(styled.Select(w => (Score(w, family, 0).SizePixels, (double)w.Letters)));
        var normal = NormalWeight(all, family, height);
        double Heaviness(Word w) => Score(w, family, 0).Weight / normal;
        bool bold = styled.Count > 0 && Middle(styled.Select(w => (Heaviness(w), (double)w.Letters))) > Bold;
        double Slant(Word w, bool heavy) => Score(w, family, heavy ? 3 : 2).Score - Score(w, family, heavy ? 1 : 0).Score;
        var italic = styled.Count > 0 && styled.Sum(w => Slant(w, bold) * w.Letters) / styled.Sum(w => w.Letters) > 0.01;
        foreach (var word in segment)
        {
            bool heavy = bold, slanted = italic;
            if (word.Fits is not null && word.Letters >= 3)
            {
                heavy = bold ? Heaviness(word) > Bold - 0.08 : Heaviness(word) > Bold + 0.04;
                slanted = italic ? Slant(word, heavy) > -0.04 : Slant(word, heavy) > 0.06;
            }
            word.Style = (heavy ? TextStyle.Bold : TextStyle.None) | (slanted ? TextStyle.Italic : TextStyle.None);
        }
        // 2. One size and one baseline for the whole line.
        var sized = segment.Where(w => w.Fits is not null).ToList();
        double size, baseline;
        if (sized.Count > 0)
        {
            size = Middle(sized.Select(w => (Fit(w, family).SizePixels, (double)w.Letters)));
            baseline = Middle(sized.Select(w => (w.Box.Bottom - Fit(w, family).Descent * size, (double)w.Letters)));
        }
        else
        {
            size = segment.Max(w => w.Box.Height) * 1.4;
            baseline = segment.Max(w => w.Box.Bottom);
        }
        // 3. Runs of words that look the same.
        for (var start = 0; start < segment.Count;)
        {
            var end = start + 1;
            while (end < segment.Count && (segment[end].Letters == 0
                   || (segment[end].Style == segment[start].Style && Inks.Distance(segment[end].Color, segment[start].Color) < 70))) end++;
            var run = segment[start..end];
            var face = NativePageWriter.FaceIndex(family, run[0].Style);
            var words = run.Select(w => new NativeWord((w.Box.Left - (w.Fits is { } f ? f[face].Bearing : 0) * size) / page.Scale, w.Text)).ToList();
            var colors = run.Where(w => w.Letters > 0).DefaultIfEmpty(run[0]).OrderBy(w => Inks.Luma(w.Color)).ToList();
            yield return new Run(new NativeText(words, baseline / page.Scale, size / page.Scale, family, run[0].Style, colors[colors.Count / 2].Color),
                run.Sum(w => w.Letters), run.Sum(w => w.Fits is { } f ? f[face].InkWidth : 0), run.Sum(w => w.Fits is null ? 0 : w.Box.Width / page.Scale));
            start = end;
        }
    }

    /// <summary>A word this much heavier than the page's normal text is bold (the bold faces have a third more ink).</summary>
    private const double Bold = 1.17;

    /// <summary>
    /// The ink of normal text on this page, for the ink of the regular face: scans print heavier or lighter than the
    /// faces, so bold is judged against the page itself. Most text is not bold, so it is the lower third of the words
    /// of about the same size.
    /// </summary>
    private static double NormalWeight(List<Word> all, StandardFont family, double height)
    {
        var words = all.Where(w => w.Fits is not null && w.Letters >= 2).ToList();
        var alike = words.Where(w => Math.Abs(Score(w, family, 0).SizePixels / Math.Max(1, height) - 1) < 0.25).ToList();
        if (alike.Sum(w => w.Letters) >= 60) words = alike;
        if (words.Count == 0) return 1;
        var ordered = words.OrderBy(w => Score(w, family, 0).Weight).ToList();
        var third = ordered.Sum(w => w.Letters) * 0.33;
        foreach (var word in ordered)
            if ((third -= word.Letters) <= 0) return Math.Clamp(Score(word, family, 0).Weight, 0.75, 1.2);
        return 1;
    }

    private static FaceFit Score(Word word, StandardFont family, int style) => word.Fits![(int)family * 4 + style];

    private static FaceFit Fit(Word word, StandardFont family) => word.Fits![NativePageWriter.FaceIndex(family, word.Style)];

    /// <summary>The weighted middle value.</summary>
    private static double Middle(IEnumerable<(double Value, double Weight)> values)
    {
        var ordered = values.OrderBy(v => v.Value).ToList();
        var half = ordered.Sum(v => Math.Max(v.Weight, 0.1)) / 2;
        foreach (var (value, weight) in ordered)
            if ((half -= Math.Max(weight, 0.1)) <= 0) return value;
        return ordered[^1].Value;
    }

    /// <summary>A document is set in few sizes: lines within 3% of each other get the same one, rounded to a half point.</summary>
    private static List<NativeText> EvenSizes(List<Run> texts)
    {
        var left = texts.Where(t => t.Letters > 0).ToList();
        var sizes = new List<(double Around, double Size)>();
        while (left.Count > 0)
        {
            var center = left.Select(t => t.Text.Size).Distinct().MaxBy(s => left.Where(t => Math.Abs(t.Text.Size / s - 1) <= 0.03).Sum(t => t.Letters));
            var group = left.Where(t => Math.Abs(t.Text.Size / center - 1) <= 0.03).ToList();
            var mean = group.Sum(t => t.Text.Size * t.Letters) / group.Sum(t => t.Letters);
            sizes.Add((center, Math.Max(3, Math.Round(mean * 2) / 2)));
            left.RemoveAll(group.Contains);
        }
        return [.. texts.Select(t =>
        {
            var size = t.Text.Size;
            if (sizes.Count > 0 && sizes.MinBy(s => Math.Abs(s.Around - size)) is var near && Math.Abs(size / near.Around - 1) <= 0.06) size = near.Size;
            var gaps = t.Text.Words.Sum(w => w.Text.Length - 1);
            // A print much narrower than the face is set smaller, or its words would run into each other.
            if (gaps > 0 && t.Width > 0 && (t.Width - t.InkWidth * size) / gaps < -0.06 * size)
                size = Math.Max(size * 0.8, Math.Floor(t.Width / (t.InkWidth - 0.06 * gaps) * 10) / 10);
            // A little wider or narrower: spread the difference over the letters.
            var spacing = gaps <= 0 || t.Width <= 0 ? 0 : Math.Clamp((t.Width - t.InkWidth * size) / gaps, -0.06 * size, 0.12 * size);
            return t.Text with { Size = size, Spacing = Math.Abs(spacing) < 0.004 * size ? 0 : spacing };
        })];
    }
}
