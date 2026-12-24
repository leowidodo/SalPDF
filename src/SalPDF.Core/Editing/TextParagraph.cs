// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Text;
using System.Text.RegularExpressions;
using SalPDF.Engine;

namespace SalPDF.Core.Editing;

/// <summary>How a character of a paragraph looks. Text typed next to it gets the same look.</summary>
/// <param name="FontName">The page's font (<see cref="TextChar.FontName"/>), or empty for the standard face <paramref name="Font"/>.</param>
/// <param name="Font">The standard face for characters the page's font does not have.</param>
/// <param name="Style">Bold and/or italic.</param>
/// <param name="FontSize">In points.</param>
/// <param name="Color">Fill colour.</param>
/// <param name="Rise">How far it stands above the line's baseline (superscripts), in points.</param>
public sealed record TextLook(string FontName, StandardFont Font, TextStyle Style, double FontSize, PdfColor Color, double Rise = 0);

/// <summary>
/// A paragraph as it stands on a page: a PDF only has lines, so which of them belong together is told from how they
/// lie. It is what a click with the pointer edits (<see cref="ParagraphText"/>). Positions are in points of the page turned
/// so that the text stands upright.
/// </summary>
public sealed partial class TextParagraph
{
    /// <summary>One line: its characters in <see cref="Text"/>, where they are, and what is removed when it changes.</summary>
    /// <param name="Next">Where the next line starts in the text: after the space the line break stands for.</param>
    public sealed record Line(int Start, int End, int Next, PdfRect Area, double Baseline, IReadOnlyList<PdfRect> Glyphs);

    private TextParagraph(string text, IReadOnlyList<TextLook> looks, IReadOnlyList<(double Left, double Right)> places, IReadOnlyList<Line> lines,
        double left, double right, TextAlignment alignment)
    {
        (Text, Looks, Places, Lines, Left, Right, Alignment) = (text, looks, places, lines, left, right, alignment);
        Size = TextRuns.Median(looks.Select(l => l.FontSize));
        var steps = lines.Zip(lines.Skip(1), (a, b) => b.Baseline - a.Baseline).ToList();
        Pitch = steps.Count > 0 ? TextRuns.Median(steps) : Size * TextEdit.LineSpacing;
    }

    /// <summary>The whole text without the breaks between its lines.</summary>
    public string Text { get; }

    /// <summary>The look of each character of <see cref="Text"/>.</summary>
    public IReadOnlyList<TextLook> Looks { get; }

    /// <summary>Where each character of <see cref="Text"/> stands on its line; NaN for a space a line break stands for.</summary>
    public IReadOnlyList<(double Left, double Right)> Places { get; }

    public IReadOnlyList<Line> Lines { get; }

    /// <summary>The left edge of the paragraph (that of its second and later lines when the first is indented).</summary>
    public double Left { get; }

    /// <summary>How far to the right lines may reach before their text goes on in the next.</summary>
    public double Right { get; }

    /// <summary>Distance between baselines.</summary>
    public double Pitch { get; }

    /// <summary>The size most of the text has.</summary>
    public double Size { get; }

    public TextAlignment Alignment { get; }

    /// <summary>A stretch of a line without wide gaps in it: a column of a table is one of its own.</summary>
    private sealed class Piece(IReadOnlyList<TextChar> all, IReadOnlyList<TextChar> chars)
    {
        /// <summary>With the spaces around the text.</summary>
        public IReadOnlyList<TextChar> All { get; } = all;
        public IReadOnlyList<TextChar> Chars { get; } = chars;
        public PdfRect Area { get; } = chars.Where(Visible).Select(TextRuns.VisibleBox).Aggregate(TextRuns.Union);
        public double Baseline { get; } = TextRuns.Median(chars.Where(Visible).Select(c => c.Baseline));
        public double Size { get; } = TextRuns.Median(chars.Where(Visible).Select(c => c.FontSize));
        public (string, TextStyle, PdfColor) Look { get; } = chars.Where(Visible).GroupBy(c => (c.FontName, Plain(c.Style), c.Color)).MaxBy(g => g.Count())!.Key;
        public string Text { get; } = string.Concat(chars.Select(c => c.Text));
        public double Middle => Area.X + Area.Width / 2;

        /// <summary>Width of the first word: it went to this line because the one above had no room for it.</summary>
        public double FirstWord { get; } = chars.TakeWhile(Visible).Last().Bounds.Right - chars[0].Bounds.X;
    }

    private static bool Visible(TextChar c) => !string.IsNullOrWhiteSpace(c.Text);

    private static TextStyle Plain(TextStyle style) => style & (TextStyle.Bold | TextStyle.Italic);

    /// <summary>
    /// The paragraph at a point, or within <paramref name="tolerance"/> points of it; null where there is no text that can be
    /// edited in place (text that runs from right to left or whose letters change with their neighbours is not).
    /// </summary>
    /// <param name="page">The page's text, turned upright (<see cref="TextDirections.Upright"/>).</param>
    /// <param name="x">Points from the left.</param>
    /// <param name="y">Points from the top.</param>
    /// <param name="tolerance">How far beside the text still counts.</param>
    public static TextParagraph? At(StructuredTextPage page, double x, double y, double tolerance = 2)
    {
        ArgumentNullException.ThrowIfNull(page);
        var pieces = Pieces(TextRuns.JoinLines(page));
        Piece? clicked = null;
        var best = tolerance;
        foreach (var piece in pieces)
        {
            var b = piece.Area;
            var (dx, dy) = (Math.Max(Math.Max(b.X - x, x - b.Right), 0), Math.Max(Math.Max(b.Y - y, y - b.Bottom), 0));
            var distance = Math.Sqrt(dx * dx + dy * dy);
            if (clicked is null ? distance <= best : distance < best) (clicked, best) = (piece, distance);
        }
        if (clicked is null) return null;
        var lines = Around(clicked, pieces);
        return lines.TrueForAll(Editable) ? Build(lines, pieces, page.PageSize) : null;
    }

    private static List<Piece> Pieces(StructuredTextPage page)
    {
        var pieces = new List<Piece>();
        foreach (var line in page.Blocks.SelectMany(b => b.Lines))
        {
            var start = 0;
            TextChar? previous = null;
            for (var i = 0; i <= line.Chars.Count; i++)
            {
                var next = i < line.Chars.Count ? line.Chars[i] : null;
                if (next is not null && !Visible(next)) continue;
                if (next is null || previous is not null && (next.Bounds.X - previous.Bounds.Right > Math.Max(previous.FontSize, 1) || next.Bounds.X < previous.Bounds.X - previous.FontSize))
                {
                    Add(line.Chars.Skip(start).Take(i - start).ToList());
                    start = i;
                }
                previous = next;
            }
        }
        return pieces;

        void Add(List<TextChar> all)
        {
            var (first, last) = (all.FindIndex(Visible), all.FindLastIndex(Visible));
            if (first >= 0) pieces.Add(new Piece(all, all.GetRange(first, last - first + 1)));
        }
    }

    private static bool Editable(Piece piece) => piece.Chars.All(c => !double.IsNaN(c.OriginX) && !double.IsNaN(c.Baseline) &&
        c.Text.All(u => u is not ((>= '\u0590' and <= '\u08FF') or (>= '\u0900' and <= '\u0DFF') or (>= '\uFB1D' and <= '\uFDFF') or (>= '\uFE70' and <= '\uFEFF') or '\uFFFD')));

    // ------------------------------------------------------------- which lines belong together

    private static List<Piece> Around(Piece clicked, List<Piece> pieces)
    {
        var chain = new List<Piece> { clicked };
        double? pitch = null;
        // The nearer neighbour tells the distance between lines: the other one may be another paragraph.
        var (above, below) = (Neighbour(clicked, pieces, -1), Neighbour(clicked, pieces, +1));
        if (above is not null && below is not null) pitch = Math.Min(clicked.Baseline - above.Baseline, below.Baseline - clicked.Baseline);
        foreach (var step in (int[])[-1, +1])
            for (var from = clicked; Neighbour(from, pieces, step) is { } next;)
            {
                var distance = Math.Abs(next.Baseline - from.Baseline);
                if (Math.Abs(distance - (pitch ??= distance)) > 0.15 * clicked.Size) break;
                if (step < 0) chain.Insert(0, next);
                else chain.Add(next);
                from = next;
            }
        if (chain.Count == 1) return chain;

        var limit = chain.Max(p => p.Area.Right);
        if (limit - chain.Min(p => p.Area.X) < 12 * clicked.Size) return [clicked]; // a narrow cell or a list of names
        var centred = Centred(chain);
        var first = 0;
        var found = new List<Piece> { chain[0] };
        for (var i = 1; i < chain.Count; i++)
        {
            if (StartsAnew(chain[i - 1], chain[i], isFirst: i - 1 == first, limit, centred))
            {
                if (found.Contains(clicked)) return found;
                found = [];
                first = i;
            }
            found.Add(chain[i]);
        }
        return found;
    }

    /// <summary>The line of the same kind of text right above or below; null when there is none or it cannot be told.</summary>
    private static Piece? Neighbour(Piece line, List<Piece> pieces, int step)
    {
        var near = pieces.Where(p => p != line && (p.Baseline - line.Baseline) * step is var d && d > 0.5 * line.Size && d < 2.2 * line.Size &&
            p.Area.X < line.Area.Right && p.Area.Right > line.Area.X).OrderBy(p => Math.Abs(p.Baseline - line.Baseline)).ToList();
        if (near.Count == 0) return null;
        // Two pieces side by side are columns, not the next line of this one.
        if (near.Count > 1 && Math.Abs(near[1].Baseline - near[0].Baseline) < 0.3 * line.Size) return null;
        return Math.Abs(near[0].Size - line.Size) <= 0.06 * line.Size && near[0].Look == line.Look ? near[0] : null;
    }

    private static bool Centred(List<Piece> lines) =>
        lines.Max(p => p.Area.X) - lines.Min(p => p.Area.X) > 0.5 * lines[0].Size && lines.Max(p => p.Middle) - lines.Min(p => p.Middle) < 0.3 * lines[0].Size;

    /// <summary>Whether a paragraph ends at <paramref name="line"/> and <paramref name="next"/> starts another.</summary>
    private static bool StartsAnew(Piece line, Piece next, bool isFirst, double limit, bool centred)
    {
        var size = line.Size;
        // The first word of the next line had room on this one: the line was ended there on purpose.
        var room = centred ? 2 * (limit - line.Middle) - line.Area.Width : limit - line.Area.Right;
        // (In the middle of a sentence some programs end a line early to spread the words better.)
        var goesOn = char.IsLower(next.Text[0]) && line.Text[^1] is not ('.' or ':' or ';' or '!' or '?');
        if (room > next.FirstWord + (goesOn ? 4 : 0.6) * size) return true;
        if (centred) return false;
        if (Item().IsMatch(next.Text) && next.Area.X <= line.Area.X + 0.5 * size) return true;
        var inwards = next.Area.X - line.Area.X;
        if (inwards > 0.5 * size) return !(isFirst && Item().IsMatch(line.Text));
        return inwards < -0.5 * size && !isFirst;
    }

    [GeneratedRegex(@"^([•◦▪●○■□‣·*–—-]|\(?(\d{1,3}|[a-zA-Z]|[ivxIVX]{1,4})[.)])\s")]
    private static partial Regex Item();

    // ------------------------------------------------------------- the text

    private static TextParagraph Build(List<Piece> lines, List<Piece> pieces, PdfSize page)
    {
        var text = new StringBuilder();
        var looks = new List<TextLook>();
        var places = new List<(double, double)>();
        var result = new List<Line>();
        var known = new Dictionary<TextLook, TextLook>();
        for (var n = 0; n < lines.Count; n++)
        {
            var line = lines[n];
            var chars = line.Chars.ToList();
            // A word divided at the end of the line: the invisible hyphen goes, a written one stays.
            while (chars.Count > 1 && chars[^1].Text == "\u00AD") chars.RemoveAt(chars.Count - 1);
            var start = text.Length;
            foreach (var c in chars)
            {
                var rise = line.Baseline - c.Baseline;
                var look = new TextLook(c.FontName, TextRuns.FontFor(c), Plain(c.Style), c.FontSize, c.Color, Math.Abs(rise) < 0.03 * line.Size ? 0 : rise);
                if (!known.TryGetValue(look, out var same)) known[look] = same = look;
                var written = Visible(c) ? c.Text : " ";
                text.Append(written);
                foreach (var _ in written)
                {
                    looks.Add(same);
                    places.Add((c.Bounds.X, c.Bounds.Right));
                }
            }
            var end = text.Length;
            var divided = chars.Count < line.Chars.Count || text[end - 1] is '-' or '\u2010';
            if (n + 1 < lines.Count && !(divided && char.IsLower(lines[n + 1].Chars[0].Text[0])))
            {
                text.Append(' ');
                looks.Add(looks[^1]);
                places.Add((double.NaN, double.NaN));
            }
            result.Add(new Line(start, end, text.Length, line.Area, line.Baseline,
                [.. line.All.Where(c => !double.IsNaN(c.OriginX) && !double.IsNaN(c.Baseline)).Select(TextRuns.OriginBox)]));
        }

        var size = TextRuns.Median(lines.Select(l => l.Size));
        var (left, right) = (lines.Skip(lines.Count > 1 ? 1 : 0).Min(l => l.Area.X), lines.Max(l => l.Area.Right));
        if (lines.Count > 1 && Centred(lines)) return new(text.ToString(), looks, places, result, lines.Min(l => l.Area.X), right, TextAlignment.Center);
        if (lines.Count == 1 && AloneInTheMiddle(lines[0], pieces, page))
            return new(text.ToString(), looks, places, result, Math.Min(left, page.Width - right), Math.Max(right, page.Width - left), TextAlignment.Center);

        // Other paragraphs of the same column show how wide it is, and whether its lines are filled to the edge.
        var column = pieces.Where(p => !lines.Contains(p) && Math.Abs(p.Area.X - left) < 0.5 * size && Math.Abs(p.Size - size) < 0.06 * size).ToList();
        var full = lines.SkipLast(1).Concat(column).Select(p => p.Area.Right).ToList();
        if (full.Count > 0) right = Math.Max(right, full.Max());
        var justified = lines.Count > 1 && lines.SkipLast(1).All(l => Math.Abs(l.Area.Right - right) < 0.06 * size) && full.Count(r => Math.Abs(r - right) < 0.06 * size) > 1;
        if (lines.Count == 1)
        {
            // One line alone goes on as far as the page's text does, but not over what stands beside it.
            var own = lines[0].Area;
            var beside = pieces.Where(p => p != lines[0] && p.Area.X >= own.Right && p.Area.Y < own.Bottom && p.Area.Bottom > own.Y).ToList();
            right = Math.Max(right, pieces.Max(p => p.Area.Right));
            if (own.Right > right - size) right = Math.Max(right, page.Width - Math.Min(own.X, 36));
            if (beside.Count > 0) right = double.PositiveInfinity;
        }
        return new(text.ToString(), looks, places, result, left, right, justified ? TextAlignment.Justify : TextAlignment.Left);
    }

    /// <summary>A heading in the middle of the page stays there while it is changed.</summary>
    private static bool AloneInTheMiddle(Piece line, List<Piece> pieces, PdfSize page) =>
        Math.Abs(line.Middle - page.Width / 2) < 1 && line.Area.X > pieces.Min(p => p.Area.X) + line.Size &&
        !pieces.Exists(p => p != line && p.Area.Y < line.Area.Bottom && p.Area.Bottom > line.Area.Y);
}
