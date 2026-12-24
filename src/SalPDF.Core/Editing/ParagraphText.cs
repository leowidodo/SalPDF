// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Text;
using SalPDF.Engine;

namespace SalPDF.Core.Editing;

/// <summary>
/// A paragraph while it is typed in: the text with the look of every character, laid out in lines again after each change
/// like a word processor does. Lines that come out as they were are left alone on the page (<see cref="Row.Kept"/>), so only
/// what really changed is written anew.
/// </summary>
public sealed class ParagraphText
{
    /// <summary>One line of the layout: characters <paramref name="Start"/> to <paramref name="End"/>, the next line starting at
    /// <paramref name="Next"/>. <paramref name="Original"/> is the line of the paragraph it still is, or -1.</summary>
    public readonly record struct Row(int Start, int End, int Next, double X, double Baseline, double Size, int Original, bool Kept);

    /// <summary>A stretch of text in one look, for drawing and writing it.</summary>
    /// <param name="Look">Its look; the font name is empty where the page's font cannot set it.</param>
    public readonly record struct Piece(int Start, string Text, TextLook Look, double X, double Right, double Baseline);

    /// <summary>The state to come back to with undo.</summary>
    public sealed record State(string Text, IReadOnlyList<TextLook> Looks, IReadOnlyList<int> Sources);

    private readonly StringBuilder _text;
    private readonly List<TextLook> _looks;

    /// <summary>Which character of the original each one is; -1 for typed ones.</summary>
    private readonly List<int> _source;

    private readonly TextWidths _widths;
    private readonly List<Row> _rows = [];
    private double[] _left = [], _right = [];
    private bool[] _standard = [];
    private double _stretch = 1;

    public ParagraphText(TextParagraph original, TextWidths widths)
    {
        ArgumentNullException.ThrowIfNull(original);
        ArgumentNullException.ThrowIfNull(widths);
        Original = original;
        _widths = widths;
        _text = new StringBuilder(original.Text);
        _looks = [.. original.Looks];
        _source = [.. Enumerable.Range(0, original.Text.Length)];
        Layout();
        _stretch = MeasureStretch();
    }

    public TextParagraph Original { get; }

    public TextWidths Widths => _widths;

    public string Text => _text.ToString();

    public int Length => _text.Length;

    public IReadOnlyList<TextLook> Looks => _looks;

    public IReadOnlyList<Row> Rows => _rows;

    /// <summary>Widening of the letters: some generators set text wider or narrower than its font is.</summary>
    public double Stretch => _stretch;

    /// <summary>Whether anything is no longer as on the page.</summary>
    public bool IsChanged => _rows.Count != Original.Lines.Count || _rows.Exists(r => !r.Kept);

    /// <summary>The look typed text gets at a position: that of the character before it.</summary>
    public TextLook LookAt(int index) => _looks.Count == 0 ? Original.Looks[0]
        : index > 0 && (_text[index - 1] != '\n' || index >= _looks.Count) ? _looks[index - 1] : _looks[Math.Min(index, _looks.Count - 1)];

    // ------------------------------------------------------------- changing it

    /// <summary>Puts <paramref name="text"/> in the place of <paramref name="length"/> characters.</summary>
    public void Replace(int start, int length, string text, TextLook look)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(look);
        _text.Remove(start, length).Insert(start, text);
        _looks.RemoveRange(start, length);
        _looks.InsertRange(start, Enumerable.Repeat(look, text.Length));
        _source.RemoveRange(start, length);
        _source.InsertRange(start, Enumerable.Repeat(-1, text.Length));
        Layout();
    }

    public void Restyle(int start, int length, Func<TextLook, TextLook> change)
    {
        ArgumentNullException.ThrowIfNull(change);
        for (var i = start; i < start + length; i++) _looks[i] = change(_looks[i]);
        Layout();
    }

    public State Save() => new(Text, [.. _looks], [.. _source]);

    public void Restore(State state)
    {
        ArgumentNullException.ThrowIfNull(state);
        _text.Clear().Append(state.Text);
        _looks.Clear();
        _looks.AddRange(state.Looks);
        _source.Clear();
        _source.AddRange(state.Sources);
        Layout();
    }

    // ------------------------------------------------------------- lines

    private bool IsOriginal(int index, int source) =>
        index < _source.Count && _source[index] == source && _looks[index] == Original.Looks[source];

    /// <summary>Lays the text out again; also after more characters were measured.</summary>
    public void Layout()
    {
        var advances = Advances();
        (_left, _right) = (new double[Length], new double[Length]);
        _rows.Clear();
        var lines = Original.Lines;
        var baseline = 0.0;
        for (int start = 0, hard = -1; ; )
        {
            var number = _rows.Count;
            if (hard < start) hard = HardEnd(start);
            var opens = start == 0 || _text[start - 1] == '\n';
            var x = opens ? lines[0].Area.X : lines.Count > 1 ? lines[1].Area.X : lines[0].Area.X;
            var original = LineAt(start, hard);
            var (end, next) = original >= 0 && StaysWhole(original, start, hard) ? EndOf(original, start) : Fit(start, hard, Original.Right - x, advances);
            if (original >= 0 && end != start + lines[original].End - lines[original].Start) original = -1;

            var size = end > start ? Enumerable.Range(start, end - start).Max(i => _looks[i].FontSize) : LookAt(start).FontSize;
            var usual = Original.Size;
            if (original >= 0) usual = Math.Max(usual, size);
            else if (number < lines.Count) usual = Math.Max(usual, Enumerable.Range(lines[number].Start, lines[number].End - lines[number].Start).Max(i => Original.Looks[i].FontSize));
            var step = number == 0 ? 0 : number < lines.Count ? lines[number].Baseline - lines[number - 1].Baseline : Original.Pitch;
            baseline = number == 0 ? lines[0].Baseline : baseline + step * (size > 1.05 * usual ? size / usual : 1);

            if (original >= 0) x = PlaceOriginal(original, start, end, number, x, advances);
            else x = PlaceNew(start, end, x, filled: end < hard, advances);
            for (var i = end; i < Math.Max(next, end); i++)
                (_left[i], _right[i]) = (i > start ? _right[i - 1] : x, (i > start ? _right[i - 1] : x) + (_text[i] == '\n' ? 0 : advances[i]));
            _rows.Add(new Row(start, end, next, x, baseline, size, original,
                original == number && Math.Abs(baseline - lines[number].Baseline) < 0.01 && Math.Abs(x - lines[number].Area.X) < 0.01));
            if (next >= Length && !(end < next && _text[next - 1] == '\n')) break;
            start = next;
        }
    }

    private int HardEnd(int start)
    {
        while (start < Length && _text[start] != '\n') start++;
        return start;
    }

    /// <summary>The original line whose characters all follow from here, unchanged; -1 when there is none.</summary>
    private int LineAt(int start, int hard)
    {
        if (start >= Length || _source[start] < 0) return -1;
        var lines = Original.Lines;
        for (var k = 0; k < lines.Count; k++)
        {
            if (lines[k].Start != _source[start]) continue;
            var length = lines[k].End - lines[k].Start;
            if (start + length > hard) return -1;
            for (var i = 0; i < length; i++)
                if (!IsOriginal(start + i, lines[k].Start + i)) return -1;
            return k;
        }
        return -1;
    }

    /// <summary>Whether the original line is still followed by its line break, or by the word that did not go on it.</summary>
    private bool StaysWhole(int line, int start, int hard)
    {
        var l = Original.Lines[line];
        var end = start + l.End - l.Start;
        if (end == hard) return true;
        if (line == Original.Lines.Count - 1) return false;
        var next = end + l.Next - l.End;
        if (next > end && _text[end] != ' ' || next >= hard) return false;
        // The word after it is the one it was, or a longer one: that has no more room on this line than before.
        if (!IsOriginal(next, l.Next)) return false;
        var (now, before) = (next, l.Next);
        while (now < hard && _text[now] != ' ') now++;
        while (before < Original.Text.Length && Original.Text[before] != ' ') before++;
        return now - next >= before - l.Next;
    }

    private (int End, int Next) EndOf(int line, int start)
    {
        var l = Original.Lines[line];
        var end = start + l.End - l.Start;
        return end < Length && _text[end] == '\n' ? (end, end + 1) : (end, Math.Min(end + l.Next - l.End, Length));
    }

    /// <summary>As many words as have room.</summary>
    private (int End, int Next) Fit(int start, int hard, double room, double[] advances)
    {
        room += 0.05 * Original.Size;
        var width = 0.0;
        (int End, int Next)? word = null;
        for (var i = start; i < hard; i++)
        {
            if (_text[i] == ' ')
            {
                var after = i;
                while (after < hard && _text[after] == ' ') width += advances[after++];
                if (i > start) word = (i, after);
                i = after - 1;
                continue;
            }
            if (width + advances[i] > room && i > start && !char.IsLowSurrogate(_text[i]))
            {
                if (word is { } fits && fits.Next <= i) return fits;
                return (i, i); // one word longer than the line
            }
            width += advances[i];
            if (_text[i] is '-' or '\u2010' && i > start && i + 1 < hard && char.IsLetter(_text[i - 1]) && char.IsLetter(_text[i + 1])) word = (i + 1, i + 1);
        }
        return (hard, Math.Min(hard < Length ? hard + 1 : hard, Length));
    }

    private double PlaceOriginal(int line, int start, int end, int number, double x, double[] advances)
    {
        var l = Original.Lines[line];
        if (line == number || Original.Alignment == TextAlignment.Center) x = l.Area.X;
        var by = x - l.Area.X;
        for (var i = start; i < end; i++)
        {
            var (left, right) = Original.Places[l.Start + i - start];
            (_left[i], _right[i]) = double.IsNaN(left) ? (i > start ? _right[i - 1] : x, (i > start ? _right[i - 1] : x) + advances[i]) : (left + by, right + by);
        }
        return x;
    }

    private double PlaceNew(int start, int end, double x, bool filled, double[] advances)
    {
        var (width, spaces) = (0.0, 0);
        for (var i = start; i < end; i++)
        {
            width += advances[i];
            if (_text[i] == ' ') spaces++;
        }
        if (Original.Alignment == TextAlignment.Center) x = (Original.Left + Original.Right - width) / 2;
        var extra = Original.Alignment == TextAlignment.Justify && filled && spaces > 0 ? (Original.Right - x - width) / spaces : 0;
        if (extra > Original.Size) extra = 0;
        var pen = x;
        for (var i = start; i < end; i++)
        {
            _left[i] = pen;
            pen += advances[i] + (_text[i] == ' ' ? extra : 0);
            _right[i] = pen;
        }
        return x;
    }

    /// <summary>The width of every character. A word is set in one font: the standard face when the page's lacks a letter of it.</summary>
    private double[] Advances()
    {
        var advances = new double[Length];
        _standard = new bool[Length];
        for (var start = 0; start < Length;)
        {
            var end = start + 1;
            if (_text[start] is not (' ' or '\n')) while (end < Length && _text[end] is not (' ' or '\n')) end++;
            var standard = false;
            for (var i = start; i < end && !standard; i++)
                if (Rune.TryGetRuneAt(Window(i), 0, out var c) && _text[i] != '\n') standard = _widths.Own(_looks[i], c) is null;
            for (var i = start; i < end; i++)
            {
                _standard[i] = standard;
                if (_text[i] == '\n' || !Rune.TryGetRuneAt(Window(i), 0, out var c)) continue;
                advances[i] = (standard ? _widths.Standard(_looks[i], c) : _widths.Own(_looks[i], c)!.Value) * _looks[i].FontSize * _stretch;
            }
            start = end;
        }
        return advances;

        string Window(int i) => char.IsHighSurrogate(_text[i]) && i + 1 < Length ? $"{_text[i]}{_text[i + 1]}" : _text[i].ToString();
    }

    /// <summary>How much wider the words are on the page than their font makes them.</summary>
    private double MeasureStretch()
    {
        var ratios = new List<double>();
        var advances = Advances();
        foreach (var line in Original.Lines)
            for (var start = line.Start; start < line.End;)
            {
                var end = start;
                while (end < line.End && _text[end] != ' ') end++;
                if (end - start >= 3)
                {
                    var width = 0.0;
                    for (var i = start; i < end; i++) width += advances[i];
                    var (left, right) = (Original.Places[start].Left, Original.Places[end - 1].Right);
                    if (width > 0 && right > left) ratios.Add((right - left) / width);
                }
                start = Math.Max(end, start + 1);
            }
        if (ratios.Count == 0) return 1;
        var ratio = TextRuns.Median(ratios);
        return Math.Abs(ratio - 1) < 0.02 ? 1 : Math.Clamp(ratio, 0.5, 2);
    }

    // ------------------------------------------------------------- places

    /// <summary>The line a caret position is on. Right after the space at the end of a line is the start of the next.</summary>
    public int RowOf(int index)
    {
        for (var r = _rows.Count - 1; r > 0; r--)
            if (index >= _rows[r].Start) return r;
        return 0;
    }

    public double CaretX(int index)
    {
        var row = _rows[RowOf(index)];
        return index <= row.Start ? row.X : _right[index - 1];
    }

    /// <summary>The caret position nearest to a point.</summary>
    public int HitTest(double x, double y)
    {
        var nearest = 0;
        for (var r = 1; r < _rows.Count; r++)
            if (Math.Abs(Middle(_rows[r]) - y) < Math.Abs(Middle(_rows[nearest]) - y)) nearest = r;
        return HitTestRow(nearest, x);

        static double Middle(Row row) => row.Baseline - 0.35 * row.Size;
    }

    public int HitTestRow(int row, double x)
    {
        var r = _rows[Math.Clamp(row, 0, _rows.Count - 1)];
        for (var i = r.Start; i < r.End; i++)
            if (x < (_left[i] + _right[i]) / 2 && !char.IsLowSurrogate(_text[i])) return i;
        // At the end of a line that goes on in the next one, the caret stands before the space.
        return r.End;
    }

    /// <summary>The box of a line's characters from one position to another, for showing the selection.</summary>
    public PdfRect RowPart(int row, int from, int to)
    {
        var r = _rows[row];
        var (left, right) = (from <= r.Start ? r.X : _right[from - 1], to <= r.Start ? r.X : _right[to - 1]);
        return new PdfRect(left, r.Baseline - r.Size * 0.9, Math.Max(right - left, 0), r.Size * 1.2);
    }

    /// <summary>The box all of the text is in, with the original.</summary>
    public PdfRect Bounds
    {
        get
        {
            var box = Original.Lines.Select(l => l.Area).Aggregate(TextRuns.Union);
            for (var r = 0; r < _rows.Count; r++) box = TextRuns.Union(box, RowPart(r, _rows[r].Start, _rows[r].End));
            return box;
        }
    }

    // ------------------------------------------------------------- writing it

    /// <summary>The pieces a line is drawn and written in; justified lines word by word.</summary>
    public IEnumerable<Piece> Pieces(Row row)
    {
        var words = Original.Alignment == TextAlignment.Justify || row.Original >= 0;
        for (var start = row.Start; start < row.End;)
        {
            if (_text[start] == ' ')
            {
                start++;
                continue;
            }
            var end = start + 1;
            while (end < row.End && _looks[end] == _looks[start] && _standard[end] == _standard[start] && !(words && _text[end] == ' ')) end++;
            var shown = end;
            if (end == row.End) while (shown > start && _text[shown - 1] == ' ') shown--;
            var look = _standard[start] ? _looks[start] with { FontName = "" } : _looks[start];
            yield return new Piece(start, _text.ToString(start, shown - start), look, _left[start], _right[shown - 1], row.Baseline - look.Rise);
            start = end;
        }
    }

    /// <summary>The original lines that no longer stand as they were.</summary>
    public IEnumerable<TextParagraph.Line> ChangedLines
    {
        get
        {
            var kept = _rows.Where(r => r.Kept).Select(r => r.Original).ToHashSet();
            return Original.Lines.Where((_, i) => !kept.Contains(i));
        }
    }

    /// <summary>The edit to record for the page, or null when nothing changed.</summary>
    /// <param name="direction">Which way the paragraph runs (<see cref="TextEdit.Direction"/>).</param>
    public TextEdit? Build(int direction = 0)
    {
        if (!IsChanged) return null;
        var changed = ChangedLines.ToList();
        var look = Original.Looks[0];
        var area = (changed.Count > 0 ? changed : Original.Lines).Select(l => l.Area).Aggregate(TextRuns.Union);
        return new TextEdit
        {
            Direction = direction,
            Area = area,
            OriginalText = Original.Text,
            Text = Text,
            FontSize = Original.Size,
            Font = look.Font,
            Style = look.Style,
            Color = look.Color,
            Alignment = Original.Alignment,
            Baseline = (changed.Count > 0 ? changed[0] : Original.Lines[^1]).Baseline,
            Lines = [.. changed.Select(l => new EditedLine(l.Area, l.Baseline))],
            Glyphs = [.. changed.SelectMany(l => l.Glyphs)],
            Stretch = _stretch,
            Placed = [.. _rows.Where(r => !r.Kept).SelectMany(Pieces).Select(p =>
                new FollowingText(p.Text, p.X, p.Baseline, p.Look.FontSize, p.Look.FontName, p.Look.Font, p.Look.Style, p.Look.Color, []))],
        };
    }
}
