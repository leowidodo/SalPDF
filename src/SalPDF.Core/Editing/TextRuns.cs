// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using SalPDF.Engine;

namespace SalPDF.Core.Editing;

/// <summary>A piece of a text line that is edited as a whole, with the look to give its replacement.</summary>
public sealed record TextRun(string Text, PdfRect Bounds, double FontSize, StandardFont Font, TextStyle Style, PdfColor Color, double Baseline)
{
    /// <summary>The page font most of the run is set in (as <see cref="TextChar.FontName"/> gives it).</summary>
    public string? FontName { get; init; }

    /// <summary>See <see cref="TextEdit.Glyphs"/>.</summary>
    public IReadOnlyList<PdfRect>? Glyphs { get; init; }

    /// <summary>See <see cref="TextEdit.Lines"/>.</summary>
    public IReadOnlyList<EditedLine> Lines { get; init; } = [];

    /// <summary>See <see cref="TextEdit.Following"/>.</summary>
    public IReadOnlyList<FollowingText> Following { get; init; } = [];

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
        OriginalFont = isScan ? null : FontName,
        Glyphs = isScan ? null : Glyphs,
        Lines = Lines,
        Following = isScan ? [] : Following,
    };
}

/// <summary>
/// Splits page text into editable runs and finds the one under a point. A line splits where a gap is wider than the
/// font size (table columns, tab stops), where the size changes, and where the font or style changes between words,
/// much like the separately positioned text runs SalPDF 0.28 could edit. A font change inside a word does not split:
/// generators often set digits or punctuation in another font, and a date such as 05‑12‑2026 must stay whole.
/// </summary>
public static class TextRuns
{
    public static IReadOnlyList<TextRun> Split(StructuredTextPage page)
    {
        ArgumentNullException.ThrowIfNull(page);
        var runs = new List<TextRun>();
        foreach (var line in page.Blocks.SelectMany(b => b.Lines))
        {
            var start = 0;
            TextChar? previous = null;
            for (var i = 0; i < line.Chars.Count; i++)
            {
                var c = line.Chars[i];
                if (previous is not null && i > start && Breaks(previous, c))
                {
                    Add(runs, line.Chars, start, i);
                    start = i;
                }
                if (!string.IsNullOrWhiteSpace(c.Text)) previous = c;
            }
            Add(runs, line.Chars, start, line.Chars.Count);
        }
        return runs;
    }

    /// <summary>
    /// The page with its lines as they look: pieces standing side by side on one baseline become one line. In the file they
    /// may be far apart (an edit writes its text at the end of the page), and selecting from one to the other would
    /// otherwise take in every line between them.
    /// </summary>
    public static StructuredTextPage JoinLines(StructuredTextPage page)
    {
        ArgumentNullException.ThrowIfNull(page);
        var lines = page.Blocks.SelectMany((b, i) => b.Lines.Select(l => (Block: i, Line: l))).Where(l => l.Line.Chars.Count > 0).ToList();
        var taken = new bool[lines.Count];
        var blocks = page.Blocks.Select(b => (b.Bounds, Lines: new List<TextLine>())).ToList();
        for (var i = 0; i < lines.Count; i++)
        {
            if (taken[i]) continue;
            var first = lines[i].Line.Chars[0];
            var same = Enumerable.Range(i, lines.Count - i).Where(j => !taken[j] && OnBaseline(lines[j].Line, first.Baseline, first.FontSize)).ToList();
            var chars = same.SelectMany(j => lines[j].Line.Chars).OrderBy(c => c.Bounds.X).ToList();
            // A space left over from replaced text can lie under the new text.
            chars = [.. chars.Where((c, n) => !string.IsNullOrWhiteSpace(c.Text) ||
                !chars.Take(n).Reverse().Take(2).Any(p => !string.IsNullOrWhiteSpace(p.Text) && p.Bounds.Right > c.Bounds.X + c.Bounds.Width / 2))];
            if (same.Count < 2 || Overlaps(chars))
            {
                blocks[lines[i].Block].Lines.Add(lines[i].Line);
                continue;
            }
            foreach (var j in same) taken[j] = true;
            var current = new List<TextChar>();
            TextChar? previous = null;
            foreach (var c in chars)
            {
                if (previous is not null)
                {
                    var gap = c.Bounds.X - previous.Bounds.Right;
                    if (gap > Math.Max(previous.FontSize, 1))
                    {
                        blocks[lines[i].Block].Lines.Add(new TextLine(current.Select(VisibleBox).Aggregate(Union), current));
                        current = [];
                    }
                    else if (gap > previous.FontSize * 0.15 && !string.IsNullOrWhiteSpace(previous.Text) && !string.IsNullOrWhiteSpace(c.Text))
                        current.Add(previous with { Text = " ", OriginX = previous.Bounds.Right, Bounds = new PdfRect(previous.Bounds.Right, previous.Bounds.Y, gap, previous.Bounds.Height) });
                }
                current.Add(c);
                previous = c;
            }
            blocks[lines[i].Block].Lines.Add(new TextLine(current.Select(VisibleBox).Aggregate(Union), current));
        }
        return page with { Blocks = [.. blocks.Where(b => b.Lines.Count > 0).Select(b => new TextBlock(b.Bounds, b.Lines))] };
    }

    /// <summary>
    /// Text read with OCR, ready to edit: one size, font and baseline per line. The engine only knows the box of each word
    /// and guesses the rest from it: the sizes differ from word to word, which would split a line into words (see
    /// <see cref="Split"/>), and the baseline lies near the top of the letters. Here both follow from how far the letters of
    /// each word reach above and below the line.
    /// </summary>
    /// <param name="page">The page as <see cref="IPdfDocument.RecognizeText"/> gives it.</param>
    /// <param name="picture">The page rendered at <paramref name="pixelsPerPoint"/>: the boxes are larger than the words, by much or
    /// little, and are fitted to their ink.</param>
    public static StructuredTextPage FromOcr(StructuredTextPage page, PdfBitmap picture, double pixelsPerPoint)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(picture);
        return page with { Blocks = [.. page.Blocks.Select(b => new TextBlock(b.Bounds, [.. b.Lines.Select(Measured)]))] };

        TextLine Measured(TextLine line)
        {
            var chars = new List<TextChar>();
            var words = new List<(double Bottom, double Height, double Above, double Below)>();
            for (var i = 0; i < line.Chars.Count;)
            {
                var box = line.Chars[i].Bounds;
                var (above, below) = (0.0, 0.0);
                var first = i;
                for (; i < line.Chars.Count && line.Chars[i].Bounds.Y == box.Y && line.Chars[i].Bounds.Bottom == box.Bottom; i++)
                    foreach (var c in line.Chars[i].Text)
                        (above, below) = (Math.Max(above, Above(c)), Math.Max(below, Below(c)));
                var word = line.Chars.Skip(first).Take(i - first).ToList();
                var (top, height) = ScanColors.InkRows(picture, word.Select(c => c.Bounds).Aggregate(Union), pixelsPerPoint) ?? (box.Y, box.Height);
                chars.AddRange(word.Select(c => c with { Bounds = new PdfRect(c.Bounds.X, top, c.Bounds.Width, height) }));
                if (above > 0) words.Add((top + height, height, above, below));
            }
            if (words.Count == 0) return line;
            var size = Median(words.Select(w => w.Height / (w.Above + w.Below)));
            var baseline = Median(words.Select(w => w.Bottom - w.Below * size));
            var name = line.Chars[0].FontName;
            return new TextLine(line.Bounds, [.. chars.Select(c => c with { FontSize = size, Baseline = baseline, FontName = name, Style = TextStyle.None })]);
        }

        // In ems, about the same in common text fonts. Dashes and dots say nothing about the size: 0.
        static double Above(char c) => c switch
        {
            't' or 'i' or 'j' => 0.68,
            'b' or 'd' or 'f' or 'h' or 'k' or 'l' => 0.72,
            _ when char.IsLower(c) && c < 128 => 0.52,
            _ when char.IsLetterOrDigit(c) => 0.71,
            _ => 0,
        };
        static double Below(char c) => c switch
        {
            'g' or 'j' or 'p' or 'q' or 'y' or '(' or ')' or '[' or ']' or '{' or '}' or '|' => 0.21,
            ',' or ';' or 'Q' => 0.14,
            _ => 0.01,
        };
    }

    /// <summary>
    /// Words read with OCR, spelled as in <paramref name="known"/> (what the file has there) where they differ only in letters
    /// OCR mixes up, such as q and g. A word that says something else stays as read.
    /// </summary>
    public static string CorrectWith(string read, string known)
    {
        ArgumentNullException.ThrowIfNull(read);
        ArgumentNullException.ThrowIfNull(known);
        var words = known.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Where(w => w.Length >= 3 && !w.Any(char.IsAsciiDigit)).ToList();
        return string.Join('\n', read.Split('\n').Select(line => string.Join(' ', line.Split(' ').Select(w => words.Find(k => LooksLike(w, k)) ?? w))));

        static bool LooksLike(string a, string b) => a.Length == b.Length && a.Zip(b).All(p => p.First == p.Second ||
            Array.Exists(LookAlikes, set => set.Contains(p.First, StringComparison.Ordinal) && set.Contains(p.Second, StringComparison.Ordinal)));
    }

    private static readonly string[] LookAlikes = ["qg9", "lI1|i", "O0oQ", "ce", "S5s", "B8", "Z2z"];

    /// <summary>Whether the whole line runs from left to right on this baseline (positions known).</summary>
    private static bool OnBaseline(TextLine line, double baseline, double size)
    {
        var tolerance = Math.Max(size, 1) * 0.06;
        TextChar? previous = null;
        foreach (var c in line.Chars)
        {
            if (!(Math.Abs(c.Baseline - baseline) <= tolerance) || double.IsNaN(c.OriginX) || previous is not null && c.Bounds.X < previous.Bounds.X) return false;
            previous = c;
        }
        return true;
    }

    /// <summary>Text printed over other text cannot be put in order from left to right.</summary>
    private static bool Overlaps(List<TextChar> chars)
    {
        TextChar? previous = null;
        foreach (var c in chars.Where(c => !string.IsNullOrWhiteSpace(c.Text)))
        {
            if (previous is not null && previous.Bounds.Right - c.Bounds.X > 0.5 * Math.Min(previous.Bounds.Width, c.Bounds.Width)) return true;
            previous = c;
        }
        return false;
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
        var gap = next.Bounds.X - previous.Bounds.Right;
        if (gap > size) return true;
        if (string.IsNullOrWhiteSpace(next.Text)) return false;
        if (Math.Abs(previous.FontSize - next.FontSize) > 0.5) return !InsideWord(previous, next, gap);
        if (previous.FontName != next.FontName ||
            (previous.Style & (TextStyle.Bold | TextStyle.Italic)) != (next.Style & (TextStyle.Bold | TextStyle.Italic)))
            return !InsideWord(previous, next, gap);
        return false;
    }

    /// <summary>Two characters of the same word: touching (no space between them) and of about the same size.</summary>
    private static bool InsideWord(TextChar previous, TextChar next, double gap) =>
        gap < Math.Max(previous.FontSize, 1) * 0.15 && Math.Abs(previous.FontSize - next.FontSize) <= Math.Max(previous.FontSize, 1) * 0.25;

    private static void Add(List<TextRun> runs, IReadOnlyList<TextChar> line, int start, int end)
    {
        if (Build([[.. line.Skip(start).Take(end - start)]], [.. line.Skip(end)]) is { } run) runs.Add(run);
    }

    /// <summary>
    /// The text of whole or partial lines as one run in the look most of it has. <paramref name="after"/> is the rest of the
    /// last line. Null when there is nothing visible.
    /// </summary>
    internal static TextRun? Build(IReadOnlyList<IReadOnlyList<TextChar>> lines, IReadOnlyList<TextChar> after)
    {
        var texts = new List<string>();
        var boxes = new List<EditedLine>();
        var all = new List<TextChar>();
        var glyphs = new List<PdfRect>();
        foreach (var chars in lines)
        {
            var first = -1;
            var last = -1;
            for (var i = 0; i < chars.Count; i++)
            {
                if (string.IsNullOrWhiteSpace(chars[i].Text)) continue;
                if (first < 0) first = i;
                last = i;
            }
            if (first < 0) continue;
            var kept = chars.Skip(first).Take(last - first + 1).ToList();
            var visible = kept.Where(c => !string.IsNullOrWhiteSpace(c.Text)).ToList();
            var box = visible.Select(VisibleBox).Aggregate(Union);
            var baselines = visible.Select(c => c.Baseline).Where(b => !double.IsNaN(b)).ToList();
            texts.Add(string.Concat(kept.Select(c => c.Text)));
            boxes.Add(new EditedLine(box, baselines.Count > 0 ? Median(baselines) : box.Bottom - Median(visible.Select(c => c.FontSize)) * 0.2));
            glyphs.AddRange(kept.Select(OriginBox));
            all.AddRange(visible);
        }
        if (all.Count == 0) return null;
        var sample = all.GroupBy(c => (c.FontName, c.Style)).MaxBy(g => g.Count())!.First();
        var color = all.GroupBy(c => c.Color).MaxBy(g => g.Count())!.Key;
        return new TextRun(string.Join('\n', texts), boxes.Select(b => b.Area).Aggregate(Union), Math.Round(Median(all.Select(c => c.FontSize)), 1),
            FontFor(sample), sample.Style, color, boxes[0].Baseline)
        {
            FontName = string.IsNullOrEmpty(sample.FontName) ? null : sample.FontName,
            Glyphs = glyphs.Exists(g => double.IsNaN(g.X) || double.IsNaN(g.Y)) ? null : glyphs,
            Lines = boxes,
            Following = Words(all[^1], after),
        };
    }

    /// <summary>The words that follow <paramref name="previous"/> without a wide gap.</summary>
    private static List<FollowingText> Words(TextChar previous, IReadOnlyList<TextChar> after)
    {
        var words = new List<FollowingText>();
        var word = new List<TextChar>();
        var spaces = new List<TextChar>(); // removed with the word after them, so none stays behind under the new text
        void Flush()
        {
            if (word.Count == 0) return;
            var c = word[0];
            words.Add(new FollowingText(string.Concat(word.Select(w => w.Text)), c.OriginX, c.Baseline, c.FontSize, c.FontName, FontFor(c),
                c.Style & (TextStyle.Bold | TextStyle.Italic), c.Color, [.. spaces.Concat(word).Select(OriginBox)]));
            word.Clear();
            spaces.Clear();
        }
        foreach (var c in after)
        {
            if (string.IsNullOrWhiteSpace(c.Text))
            {
                Flush();
                if (!double.IsNaN(c.OriginX) && !double.IsNaN(c.Baseline)) spaces.Add(c);
                continue;
            }
            // A column further on stays where it is, and so does text that does not run from left to right.
            if (c.Bounds.X - previous.Bounds.Right > Math.Max(previous.FontSize, 1) || c.Bounds.X < previous.Bounds.X) break;
            if (double.IsNaN(c.OriginX) || double.IsNaN(c.Baseline)) return [];
            if (word.Count > 0 && (word[0].FontName != c.FontName || word[0].Color != c.Color || word[0].Style != c.Style ||
                Math.Abs(word[0].FontSize - c.FontSize) > 0.05 || Math.Abs(word[0].Baseline - c.Baseline) > 0.05)) Flush();
            word.Add(c);
            previous = c;
        }
        Flush();
        return words;
    }

    /// <summary>The pen positions (<see cref="TextEdit.Glyphs"/>) of the characters drawn inside <paramref name="area"/>.</summary>
    public static IEnumerable<PdfRect> OriginsIn(StructuredTextPage page, PdfRect area)
    {
        ArgumentNullException.ThrowIfNull(page);
        return page.Blocks.SelectMany(b => b.Lines).SelectMany(l => l.Chars)
            .Where(c => c.OriginX >= area.X - 0.5 && c.OriginX <= area.Right && c.Baseline >= area.Y && c.Baseline <= area.Bottom + 1)
            .Select(OriginBox);
    }

    /// <summary>A small box around the pen position of a character, too small to hold that of a neighbour.</summary>
    private static PdfRect OriginBox(TextChar c)
    {
        var reach = Math.Max(c.FontSize, 1) * 0.06;
        return new PdfRect(c.OriginX - reach, c.Baseline - reach, 2 * reach, 2 * reach);
    }

    /// <summary>
    /// The character's box without the extra height some fonts declare (Cambria: several lines), which would cover the
    /// lines above and below when clicking, selecting and painting.
    /// </summary>
    public static PdfRect VisibleBox(TextChar c)
    {
        ArgumentNullException.ThrowIfNull(c);
        var b = c.Bounds;
        if (double.IsNaN(c.Baseline) || b.Height <= c.FontSize * 1.4 || b.Height <= b.Width) return b;
        var top = Math.Max(b.Y, c.Baseline - c.FontSize * 0.95);
        var bottom = Math.Min(b.Bottom, c.Baseline + c.FontSize * 0.3);
        return bottom > top ? new PdfRect(b.X, top, b.Width, bottom - top) : b;
    }

    private static PdfRect Union(PdfRect a, PdfRect b)
    {
        var (x, y) = (Math.Min(a.X, b.X), Math.Min(a.Y, b.Y));
        return new PdfRect(x, y, Math.Max(a.Right, b.Right) - x, Math.Max(a.Bottom, b.Bottom) - y);
    }

    /// <summary>The standard family closest to a font: serif → Times, monospace → Courier, otherwise Helvetica.</summary>
    public static StandardFont FontFor(TextChar c)
    {
        ArgumentNullException.ThrowIfNull(c);
        var name = c.FontName;
        if (c.Style.HasFlag(TextStyle.Monospace) || name.Contains("Courier", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("Mono", StringComparison.OrdinalIgnoreCase) || name.Contains("Consolas", StringComparison.OrdinalIgnoreCase))
            return StandardFont.Courier;
        if (name.Contains("Times", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("Serif", StringComparison.OrdinalIgnoreCase) && !name.Contains("Sans", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("Cambria", StringComparison.OrdinalIgnoreCase) || name.Contains("Georgia", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("Garamond", StringComparison.OrdinalIgnoreCase) || name.Contains("Antiqua", StringComparison.OrdinalIgnoreCase))
            return StandardFont.Times;
        // A well-known sans family wins over the serif flag, which some generators set wrongly.
        if (SansFamilies.Any(f => name.Contains(f, StringComparison.OrdinalIgnoreCase))) return StandardFont.Helvetica;
        return c.Style.HasFlag(TextStyle.Serif) ? StandardFont.Times : StandardFont.Helvetica;
    }

    private static readonly string[] SansFamilies =
        ["Sans", "Arial", "Helvetica", "Calibri", "Segoe", "Verdana", "Tahoma", "Inter", "Roboto", "Lato", "Gothic", "Trebuchet", "Aptos", "Candara", "Corbel"];

    private static double Median(IEnumerable<double> values)
    {
        var sorted = values.Order().ToArray();
        return sorted.Length == 0 ? 0 : sorted[sorted.Length / 2];
    }
}
