// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Globalization;
using System.Text;
using SalPDF.Core.Editing;
using SalPDF.Engine;

namespace SalPDF.Core.Viewing;

/// <summary>A run of selected or found text: its string and one rectangle per line it covers (points).</summary>
public sealed record TextRange(int Start, int End, string Text, IReadOnlyList<PdfRect> Rects);

/// <summary>
/// The characters of one page in reading order (block → line → character, as the engine returns them), for selecting
/// text with the mouse and finding text. Positions are in points with a top-left origin, like the page view.
/// </summary>
public sealed class PageText
{
    private readonly List<(TextChar Char, int Line)> _chars = [];
    private readonly List<int> _lineBlock = [];

    public PageText(StructuredTextPage page)
    {
        ArgumentNullException.ThrowIfNull(page);
        foreach (var (block, b) in page.Blocks.Select((block, b) => (block, b)))
            foreach (var line in block.Lines)
            {
                if (line.Chars.Count == 0) continue;
                _lineBlock.Add(b);
                foreach (var c in line.Chars) _chars.Add((c with { Bounds = TextRuns.VisibleBox(c) }, _lineBlock.Count - 1));
            }
    }

    public int Length => _chars.Count;

    /// <summary>The character under <paramref name="point"/>, or else the nearest one on the nearest line; -1 on an empty page.</summary>
    public int HitTest(double x, double y)
    {
        if (_chars.Count == 0) return -1;
        for (var i = 0; i < _chars.Count; i++)
        {
            var r = _chars[i].Char.Bounds;
            if (x >= r.X && x <= r.Right && y >= r.Y && y <= r.Bottom) return i;
        }
        var best = -1;
        var bestScore = double.MaxValue;
        for (var i = 0; i < _chars.Count; i++)
        {
            var r = _chars[i].Char.Bounds;
            var dy = y < r.Y ? r.Y - y : y > r.Bottom ? y - r.Bottom : 0;
            var dx = x < r.X ? r.X - x : x > r.Right ? x - r.Right : 0;
            var score = dy * 1000 + dx; // the line first, then the place on it
            if (score < bestScore) (best, bestScore) = (i, score);
        }
        return best;
    }

    /// <summary>Whether a character lies at <paramref name="x"/>, <paramref name="y"/> or within <paramref name="tolerance"/> points of it.</summary>
    public bool IsOnText(double x, double y, double tolerance = 2)
    {
        foreach (var (c, _) in _chars)
        {
            var r = c.Bounds;
            if (x >= r.X - tolerance && x <= r.Right + tolerance && y >= r.Y - tolerance && y <= r.Bottom + tolerance) return true;
        }
        return false;
    }

    /// <summary>Everything between two characters (in either order), as dragging from one to the other selects it.</summary>
    public TextRange Range(int from, int to)
    {
        if (_chars.Count == 0) return new TextRange(0, -1, "", []);
        var (start, end) = (Math.Clamp(Math.Min(from, to), 0, _chars.Count - 1), Math.Clamp(Math.Max(from, to), 0, _chars.Count - 1));
        var text = new StringBuilder();
        var rects = new List<PdfRect>();
        PdfRect? current = null;
        for (var i = start; i <= end; i++)
        {
            var (c, line) = _chars[i];
            if (i > start && line != _chars[i - 1].Line)
            {
                text.Append(_lineBlock[line] == _lineBlock[_chars[i - 1].Line] ? "\n" : "\n\n");
                rects.Add(current!.Value);
                current = null;
            }
            text.Append(c.Text);
            current = current is { } r ? Union(r, c.Bounds) : c.Bounds;
        }
        if (current is { } last) rects.Add(last);
        return new TextRange(start, end, text.ToString(), rects);
    }

    /// <summary>
    /// The text between two characters (in either order) as a piece to edit: exactly those characters, without the spaces
    /// around them. Null when nothing visible is selected.
    /// </summary>
    public TextRun? Run(int from, int to)
    {
        if (_chars.Count == 0) return null;
        var (start, end) = (Math.Clamp(Math.Min(from, to), 0, _chars.Count - 1), Math.Clamp(Math.Max(from, to), 0, _chars.Count - 1));
        // The letters of a ligature (fi) are one glyph: they are drawn, and so replaced, together.
        while (start > 0 && OneGlyph(start - 1, start)) start--;
        while (end < _chars.Count - 1 && OneGlyph(end, end + 1)) end++;
        while (end > start && string.IsNullOrWhiteSpace(_chars[end].Char.Text)) end--;
        var lines = Enumerable.Range(start, end - start + 1).GroupBy(i => _chars[i].Line).Select(g => (IReadOnlyList<TextChar>)[.. g.Select(i => _chars[i].Char)]).ToList();
        var after = Enumerable.Range(end + 1, _chars.Count - end - 1).TakeWhile(i => _chars[i].Line == _chars[end].Line).Select(i => _chars[i].Char).ToList();
        return TextRuns.Build(lines, after);
    }

    private bool OneGlyph(int first, int second)
    {
        var (a, b) = (_chars[first], _chars[second]);
        return a.Line == b.Line && a.Char.OriginX == b.Char.OriginX && a.Char.Baseline == b.Char.Baseline &&
            !string.IsNullOrWhiteSpace(a.Char.Text) && !string.IsNullOrWhiteSpace(b.Char.Text);
    }

    /// <summary>The characters whose middle lies in <paramref name="area"/> as a piece to edit (text read with OCR on a scan).</summary>
    public TextRun? RunIn(PdfRect area)
    {
        var lines = _chars.Where(c => c.Char.Bounds is var b && b.X + b.Width / 2 is var x && b.Y + b.Height / 2 is var y &&
                x >= area.X && x <= area.Right && y >= area.Y && y <= area.Bottom)
            .GroupBy(c => c.Line).Select(g => (IReadOnlyList<TextChar>)[.. g.Select(c => c.Char)]).ToList();
        return TextRuns.Build(lines, []);
    }

    /// <summary>The word (run of letters and digits) at a character; a space or symbol selects only itself.</summary>
    public TextRange Word(int index)
    {
        if (index < 0 || index >= _chars.Count) return new TextRange(0, -1, "", []);
        static bool IsWord(string s) => s.Length > 0 && (char.IsLetterOrDigit(s, 0) || s[0] is '-' or '\'' or '’');
        if (!IsWord(_chars[index].Char.Text)) return Range(index, index);
        var line = _chars[index].Line;
        var (start, end) = (index, index);
        while (start > 0 && _chars[start - 1].Line == line && IsWord(_chars[start - 1].Char.Text)) start--;
        while (end < _chars.Count - 1 && _chars[end + 1].Line == line && IsWord(_chars[end + 1].Char.Text)) end++;
        return Range(start, end);
    }

    /// <summary>All text of the page: lines separated by a line break, blocks by an empty line.</summary>
    public string AllText() => _chars.Count == 0 ? "" : Range(0, _chars.Count - 1).Text;

    /// <summary>
    /// Every occurrence of <paramref name="query"/>, ignoring case, accents (é = e) and runs of spaces; a match may
    /// continue from the end of one line onto the next of the same block.
    /// </summary>
    public IReadOnlyList<TextRange> Find(string query)
    {
        var needle = Fold(query.Trim());
        if (needle.Length == 0 || _chars.Count == 0) return [];
        // One folded character per source character, so a match maps straight back; a line break inside a block reads as a space.
        var haystack = new StringBuilder(_chars.Count + _lineBlock.Count);
        var map = new List<int>(_chars.Count + _lineBlock.Count);
        for (var i = 0; i < _chars.Count; i++)
        {
            var (c, line) = _chars[i];
            if (i > 0 && line != _chars[i - 1].Line)
            {
                haystack.Append(_lineBlock[line] == _lineBlock[_chars[i - 1].Line] ? ' ' : '\n');
                map.Add(-1);
            }
            var folded = Fold(c.Text);
            haystack.Append(folded.Length == 0 ? ' ' : folded[0]);
            map.Add(i);
        }
        var text = Collapse(haystack.ToString(), map, out var collapsedMap);
        var hits = new List<TextRange>();
        for (var at = text.IndexOf(needle, StringComparison.Ordinal); at >= 0; at = text.IndexOf(needle, at + needle.Length, StringComparison.Ordinal))
        {
            var first = collapsedMap.Skip(at).Take(needle.Length).FirstOrDefault(i => i >= 0, -1);
            var last = collapsedMap.Skip(at).Take(needle.Length).LastOrDefault(i => i >= 0, -1);
            if (first >= 0) hits.Add(Range(first, last));
        }
        return hits;
    }

    /// <summary>Lower case without accents, every whitespace run as one space.</summary>
    public static string Fold(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var decomposed = text.Normalize(NormalizationForm.FormD);
        var folded = new StringBuilder(decomposed.Length);
        foreach (var c in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            if (char.IsWhiteSpace(c)) { if (folded.Length == 0 || folded[^1] != ' ') folded.Append(' '); continue; }
            folded.Append(char.ToLowerInvariant(c));
        }
        return folded.ToString();
    }

    private static string Collapse(string text, List<int> map, out List<int> collapsedMap)
    {
        var builder = new StringBuilder(text.Length);
        collapsedMap = new List<int>(map.Count);
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == ' ' && builder.Length > 0 && builder[^1] == ' ') continue;
            builder.Append(text[i]);
            collapsedMap.Add(map[i]);
        }
        return builder.ToString();
    }

    private static PdfRect Union(PdfRect a, PdfRect b)
    {
        var (x, y) = (Math.Min(a.X, b.X), Math.Min(a.Y, b.Y));
        return new PdfRect(x, y, Math.Max(a.Right, b.Right) - x, Math.Max(a.Bottom, b.Bottom) - y);
    }
}
