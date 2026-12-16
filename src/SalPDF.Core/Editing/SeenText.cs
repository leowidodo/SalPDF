// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using SalPDF.Engine;

namespace SalPDF.Core.Editing;

/// <summary>A word as it shows on the page: its letters and the box around their ink (points).</summary>
public readonly record struct EditedWord(string Text, PdfRect Ink);

/// <summary>Words side by side on one baseline. <paramref name="Size"/> is only an estimate (see <see cref="TextFit"/>).</summary>
public sealed record SeenLine(IReadOnlyList<EditedWord> Words, double Baseline, double Size)
{
    public PdfRect Area { get; } = Words.Select(w => w.Ink).Aggregate(TextRuns.Union);

    /// <summary>The words of the line after the ones chosen.</summary>
    public IReadOnlyList<EditedWord> After { get; init; } = [];
}

/// <summary>
/// Words that are pixels (a scan, or a picture on a page), read with OCR, as the lines a reader sees. The engine gives a loose
/// box per word and lines that fall apart where the heights of words differ; the boxes are fitted to the ink here and the
/// words put on lines by their baselines.
/// </summary>
public static class SeenText
{
    /// <param name="read">The page as <see cref="IPdfDocument.RecognizeText"/> gives it.</param>
    /// <param name="picture">The page rendered at <paramref name="pixelsPerPoint"/>.</param>
    /// <param name="pixelsPerPoint">Resolution of <paramref name="picture"/>.</param>
    public static IReadOnlyList<SeenLine> Lines(StructuredTextPage read, PdfBitmap picture, double pixelsPerPoint)
    {
        ArgumentNullException.ThrowIfNull(read);
        ArgumentNullException.ThrowIfNull(picture);
        var words = read.Blocks.SelectMany(b => b.Lines).SelectMany(Words).Select(w =>
        {
            var ink = ScanColors.InkBox(picture, w.Ink, pixelsPerPoint) ?? w.Ink;
            double above = w.Text.Max(Above), below = w.Text.Max(Below);
            var size = above > 0 ? ink.Height / (above + below) : 0;
            return (Word: w with { Ink = ink }, Size: size, Baseline: ink.Bottom - below * size);
        }).OrderBy(w => w.Word.Ink.X).ToList();

        // From left to right each word joins the line whose last word it follows, also on a slightly tilted scan.
        var lines = new List<List<(EditedWord Word, double Size, double Baseline)>>();
        foreach (var w in words)
        {
            List<(EditedWord Word, double Size, double Baseline)>? line = null;
            var nearest = double.MaxValue;
            foreach (var candidate in lines)
            {
                var gap = w.Word.Ink.X - candidate[^1].Word.Ink.Right;
                var known = candidate.FindLast(c => c.Size > 0);
                var size = known.Size > 0 ? known.Size : w.Size;
                bool fits;
                if (known.Size > 0 && w.Size > 0)
                    fits = Math.Abs(known.Baseline - w.Baseline) < 0.35 * Math.Min(known.Size, w.Size) && Math.Max(known.Size, w.Size) < 1.7 * Math.Min(known.Size, w.Size);
                else if (size > 0) // a dash or dots beside letters: somewhere in their height
                {
                    var baseline = known.Size > 0 ? known.Baseline : w.Baseline;
                    var mark = known.Size > 0 ? w.Word.Ink : candidate[^1].Word.Ink;
                    fits = mark.Y > baseline - size && mark.Bottom < baseline + 0.3 * size;
                }
                else fits = Math.Abs(w.Word.Ink.Bottom - candidate[^1].Word.Ink.Bottom) < 2;
                if (!fits || gap < -0.5 * size || gap > 1.6 * Math.Max(size, 4) || Math.Abs(gap) >= nearest) continue;
                (line, nearest) = (candidate, Math.Abs(gap));
            }
            if (line is null) lines.Add([w]);
            else line.Add(w);
        }
        return [.. lines.Select(l =>
        {
            var letters = l.Where(w => w.Size > 0).ToList();
            return new SeenLine([.. l.Select(w => w.Word)],
                letters.Count > 0 ? TextRuns.Median(letters.Select(w => w.Baseline)) : l[0].Word.Ink.Bottom,
                letters.Count > 0 ? TextRuns.Median(letters.Select(w => w.Size)) : Math.Max(l[0].Word.Ink.Height, 4));
        }).OrderBy(l => l.Baseline).ThenBy(l => l.Area.X)];
    }

    private static IEnumerable<EditedWord> Words(TextLine line)
    {
        for (var i = 0; i < line.Chars.Count;)
        {
            if (string.IsNullOrWhiteSpace(line.Chars[i].Text))
            {
                i++;
                continue;
            }
            var first = line.Chars[i].Bounds;
            var (box, text) = (first, "");
            for (; i < line.Chars.Count && !string.IsNullOrWhiteSpace(line.Chars[i].Text) && line.Chars[i].Bounds.Y == first.Y && line.Chars[i].Bounds.Bottom == first.Bottom; i++)
                (box, text) = (TextRuns.Union(box, line.Chars[i].Bounds), text + line.Chars[i].Text);
            yield return new EditedWord(text, box);
        }
    }

    /// <summary>The line at a point, or nothing when none is within <paramref name="tolerance"/> points.</summary>
    public static IReadOnlyList<SeenLine> At(IReadOnlyList<SeenLine> lines, double x, double y, double tolerance = 4)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var line = Nearest(lines, x, y);
        return line is not null && Distance(line.Area, x, y) is var (dx, dy) && dx <= tolerance && dy <= tolerance ? [line] : [];
    }

    /// <summary>The words whose middle lies in <paramref name="area"/>.</summary>
    public static IReadOnlyList<SeenLine> In(IReadOnlyList<SeenLine> lines, PdfRect area)
    {
        ArgumentNullException.ThrowIfNull(lines);
        return [.. lines.Select(l => Part(l, w => w.X + w.Width / 2 is var x && w.Y + w.Height / 2 is var y &&
            x >= area.X && x <= area.Right && y >= area.Y && y <= area.Bottom)).OfType<SeenLine>()];
    }

    /// <summary>The words from one point to another, whole lines between them included, as marking text with the mouse does.</summary>
    /// <param name="lines">The lines of the page.</param>
    /// <param name="start">Where the mark begins.</param>
    /// <param name="end">Where it ends.</param>
    public static IReadOnlyList<SeenLine> Between(IReadOnlyList<SeenLine> lines, (double X, double Y) start, (double X, double Y) end)
    {
        ArgumentNullException.ThrowIfNull(lines);
        if (Nearest(lines, start.X, start.Y) is not { } first || Nearest(lines, end.X, end.Y) is not { } last) return [];
        static bool SameRow(SeenLine a, SeenLine b) => Math.Abs(a.Baseline - b.Baseline) < 0.4 * Math.Min(a.Size, b.Size);
        if (SameRow(first, last) ? end.X < start.X : last.Baseline < first.Baseline) (first, last, start, end) = (last, first, end, start);
        // Only this column: lines beside it are no part of what was marked.
        var left = Math.Min(Math.Min(first.Area.X, last.Area.X), Math.Min(start.X, end.X));
        var right = Math.Max(Math.Max(first.Area.Right, last.Area.Right), Math.Max(start.X, end.X));
        var rows = new List<List<SeenLine>>();
        foreach (var l in lines.Where(l => l.Area.X < right && l.Area.Right > left &&
            (SameRow(l, first) || SameRow(l, last) || l.Baseline > first.Baseline && l.Baseline < last.Baseline)))
            if (rows.Count > 0 && SameRow(rows[^1][0], l)) rows[^1].Add(l);
            else rows.Add([l]);
        return [.. rows.SelectMany(r => r.OrderBy(l => l.Area.X)).Select(l => Part(l, w =>
            (!SameRow(l, first) || w.Right >= start.X) && (!SameRow(l, last) || w.X <= end.X))).OfType<SeenLine>()];
    }

    private static SeenLine? Part(SeenLine line, Func<PdfRect, bool> chosen)
    {
        var from = Enumerable.Range(0, line.Words.Count).FirstOrDefault(i => chosen(line.Words[i].Ink), -1);
        if (from < 0) return null;
        var to = Enumerable.Range(0, line.Words.Count).Last(i => chosen(line.Words[i].Ink));
        return new SeenLine([.. line.Words.Skip(from).Take(to - from + 1)], line.Baseline, line.Size) { After = [.. line.Words.Skip(to + 1)] };
    }

    private static SeenLine? Nearest(IReadOnlyList<SeenLine> lines, double x, double y) =>
        lines.MinBy(l => Distance(l.Area, x, y) is var (dx, dy) ? dy * 1000 + dx : 0);

    private static (double X, double Y) Distance(PdfRect r, double x, double y) =>
        (Math.Max(0, Math.Max(r.X - x, x - r.Right)), Math.Max(0, Math.Max(r.Y - y, y - r.Bottom)));

    /// <summary>The edit that starts with these words; its font and size come from <see cref="TextFit"/>.</summary>
    /// <param name="lines">What was chosen.</param>
    /// <param name="known">The text the file has there, to spell misread words.</param>
    public static TextEdit ToEdit(IReadOnlyList<SeenLine> lines, string known = "")
    {
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentNullException.ThrowIfNull(known);
        var words = known.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Where(w => w.Length >= 3 && !w.Any(char.IsAsciiDigit)).ToList();
        var edited = lines.Select(l => new EditedLine(l.Area, l.Baseline)
        {
            Words = [.. l.Words.Select(w => w with { Text = Correct(w.Text, words) })],
            After = l.After,
        }).ToList();
        var text = string.Join('\n', edited.Select(l => string.Join(' ', l.Words!.Select(w => w.Text))));
        return new TextEdit
        {
            Area = lines.Select(l => l.Area).Aggregate(TextRuns.Union),
            Lines = edited,
            OriginalText = text,
            Text = text,
            Baseline = edited[0].Baseline,
            FontSize = Math.Round(TextRuns.Median(lines.Select(l => l.Size)), 1),
            KeepsLook = true,
        };
    }

    /// <summary>
    /// A word read with OCR, spelled as in <paramref name="known"/> where it differs only in letters OCR mixes up, such as q
    /// and g. A word that says something else stays as read.
    /// </summary>
    public static string Correct(string word, IReadOnlyList<string> known)
    {
        ArgumentNullException.ThrowIfNull(word);
        ArgumentNullException.ThrowIfNull(known);
        if (known.Contains(word, StringComparer.Ordinal)) return word;
        return known.FirstOrDefault(k => k.Length == word.Length && word.Zip(k).All(p => p.First == p.Second || Alike(p.First, p.Second))) ?? word;

        static bool Alike(char a, char b) =>
            Array.Exists(LookAlikes, set => set.Contains(a, StringComparison.Ordinal) && set.Contains(b, StringComparison.Ordinal));
    }

    private static readonly string[] LookAlikes =
        ["qg9", "lI1|i", "O0oQ", "ce", "S5s", "B8", "Z2z", "eéèêë", "aáàâä", "iíìîï", "oóòôö", "uúùûü"];

    // How far letters reach above and below the baseline, in ems, about the same in common text fonts. Dashes and dots say
    // nothing about the size: 0.
    private static double Above(char c) => c switch
    {
        't' or 'i' or 'j' => 0.68,
        'b' or 'd' or 'f' or 'h' or 'k' or 'l' => 0.72,
        _ when char.IsLower(c) && c < 128 => 0.52,
        _ when char.IsLetterOrDigit(c) => 0.71,
        _ => 0,
    };

    private static double Below(char c) => c switch
    {
        'g' or 'j' or 'p' or 'q' or 'y' or '(' or ')' or '[' or ']' or '{' or '}' or '|' => 0.21,
        ',' or ';' or 'Q' => 0.14,
        _ => 0.01,
    };
}
