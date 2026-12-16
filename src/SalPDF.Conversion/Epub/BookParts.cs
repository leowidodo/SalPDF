// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Globalization;
using SalPDF.Conversion.Exact.Flow;

namespace SalPDF.Conversion.Epub;

/// <summary>Finds footnotes: only when it is certain, the number raised in the text and a smaller paragraph further on the
/// same page that starts with it. Anything else stays text.</summary>
internal static class BookNotes
{
    public static void Find(BookPage page, double body)
    {
        ArgumentNullException.ThrowIfNull(page);
        var references = new List<(BookWord Word, BookParagraph Paragraph, int Block)>();
        for (var i = 0; i < page.Blocks.Count; i++)
            foreach (var paragraph in BookBuilder.Paragraphs([page.Blocks[i]]))
                references.AddRange(Marks(paragraph).Select(word => (word, paragraph, i)));
        if (references.Count == 0) return;

        BookNote? open = null;
        double size = 0;
        var removed = new HashSet<BookBlock>(ReferenceEqualityComparer.Instance);
        for (var i = 0; i < page.Blocks.Count; i++)
        {
            if (page.Blocks[i] is not BookParagraph { Contents: false } paragraph)
            {
                if (page.Blocks[i] is not BookRule) open = null;
                continue;
            }
            var words = paragraph.Words.ToList();
            // The size of the text, not of a raised number in front of it.
            var written = (words.Count > 1 ? words[1] : words[0]).Word.FontSize;
            var small = written <= 0.93 * body;
            var (mark, rest) = SplitMark(words[0].Text);
            var uses = mark is null || !small ? [] : references.Where(reference => Mark(reference.Word.Text) == mark && reference.Word.Note is null &&
                // Below it on the page; in a page with columns the text may still go on at the top of the next one.
                (reference.Block < i || reference.Paragraph.Top < paragraph.Top) && !ReferenceEquals(reference.Paragraph, paragraph)).ToList();
            if (uses.Count > 0 && (rest.Length > 0 || words.Count > 1))
            {
                open = new BookNote(mark!, page.Index);
                size = written;
                foreach (var use in uses) use.Word.Note = open;
                if (rest.Length > 0) words[0].Text = rest;
                else paragraph.Lines[0].Fragments[0].RemoveAt(0);
                paragraph.Lines[0].Fragments.RemoveAll(fragment => fragment.Count == 0);
                paragraph.Lines.RemoveAll(line => line.Fragments.Count == 0);
                open.Content.Add(paragraph);
            }
            else if (open is not null && small && mark is null && Math.Abs(written - size) <= 0.5) open.Content.Add(paragraph);
            else
            {
                open = null;
                continue;
            }
            removed.Add(paragraph);
            if (i > 0 && page.Blocks[i - 1] is BookRule rule) removed.Add(rule);
        }
        page.Blocks.RemoveAll(removed.Contains);
    }

    /// <summary>Raised numbers behind a word; behind a single letter or in a formula they are exponents.</summary>
    private static IEnumerable<BookWord> Marks(BookParagraph paragraph)
    {
        BookWord? before = null;
        foreach (var word in paragraph.Words)
        {
            if (before is not null && word.Script == 1 && IsMark(word.Text) && !BookReader.IsMathFont(before.Word.FontFamily) &&
                (before.Text.Count(char.IsLetter) >= 2 || before.Text.Any(char.IsPunctuation) || BookText.IsIdeograph(before.Text[^1]))) yield return word;
            if (word.Script == 0) before = word;
        }
    }

    private static bool IsMark(string text) =>
        Mark(text) is { Length: > 0 and <= 3 } mark && (mark.All(char.IsAsciiDigit) || mark.All(c => c is '*' or '†' or '‡' or '§'));

    private static string Mark(string text) => text.Trim('(', ')', '[', ']', '.', ',');

    /// <summary>The note number a paragraph starts with, also stuck to its first word ("1See").</summary>
    private static (string? Mark, string Remainder) SplitMark(string text)
    {
        if (IsMark(text)) return (Mark(text), "");
        var length = text.TakeWhile(c => char.IsAsciiDigit(c) || c is '*' or '†' or '‡').Count();
        return length is > 0 and <= 3 && length < text.Length && char.IsLetter(text[length]) && IsMark(text[..length])
            ? (text[..length], text[length..]) : (null, text);
    }
}

internal enum MarkerKind
{
    None,
    Bullet,
    Number,
    Letter,
    Roman,
}

/// <summary>List markers: bullets, and numbers or letters that count.</summary>
internal static class BookLists
{
    public static bool StartsWithMarker(BookParagraph paragraph) => Marker(paragraph).Kind != MarkerKind.None;

    /// <summary>The list marker a paragraph starts with, and its value when it counts.</summary>
    public static (MarkerKind Kind, int Value) Marker(BookParagraph paragraph)
    {
        ArgumentNullException.ThrowIfNull(paragraph);
        if (paragraph.Heading > 0 || paragraph.Contents || paragraph.Lines.Count == 0) return default;
        var words = paragraph.Lines[0].Words.Take(2).ToList();
        if (words.Count < 2) return default;
        var text = words[0].Text;
        if (text.Length == 1 && (text[0] is '•' or '●' or '○' or '■' or '□' or '▪' or '▫' or '◦' or '‣' or '∙' or '·' or '➢' or '✓' or '➤' or '❖'
                                 or >= '' and <= ''))
            return (MarkerKind.Bullet, 0);
        if (text is "-" or "*") return (MarkerKind.Bullet, 0);
        // A long dash also opens speech in a novel; in a list the text hangs beside it.
        if (text is "–" or "—") return paragraph.Lines.Count > 1 && paragraph.BodyLeft > paragraph.FirstLeft + 4 ? (MarkerKind.Bullet, 0) : default;
        if (text.Length < 2 || text[^1] is not ('.' or ')')) return default;
        var bare = text.Trim('(', ')', '.');
        if (bare.Length is > 0 and <= 3 && bare.All(char.IsAsciiDigit)) return (MarkerKind.Number, int.Parse(bare, CultureInfo.InvariantCulture));
        if (bare.Length > 1 && PageFurniture.Roman(bare) is { } roman) return (MarkerKind.Roman, roman);
        return bare.Length == 1 && bare[0] is >= 'a' and <= 'z' ? (MarkerKind.Letter, bare[0] - 'a' + 1) : default;
    }
}

/// <summary>Tables without lines: successive lines whose pieces stand in the same columns.</summary>
internal static class BookTables
{
    public static List<BookBlock> Gather(List<BookBlock> blocks)
    {
        ArgumentNullException.ThrowIfNull(blocks);
        var result = new List<BookBlock>();
        for (var i = 0; i < blocks.Count; i++)
        {
            if (!IsRow(blocks[i]))
            {
                result.Add(blocks[i]);
                continue;
            }
            var rows = new List<List<BookLine>>();
            var last = (BookParagraph)blocks[i];
            var end = i;
            for (; end < blocks.Count; end++)
            {
                if (blocks[end] is not BookParagraph paragraph || paragraph.Page != last.Page ||
                    end > i && (paragraph.Top - last.Bottom > 2.5 * last.FontSize || paragraph.Top < last.Top)) break;
                if (IsRow(paragraph)) rows.Add([paragraph.Lines[0]]);
                // The second line of a cell: on its own, close under the row and not in the first column.
                else if (paragraph is { Heading: 0, Lines.Count: 1 } && paragraph.Top - last.Bottom < 0.8 * last.FontSize &&
                         paragraph.Lines[0].Left > rows[^1][0].Fragments[1][0].Word.X - 3) rows[^1].Add(paragraph.Lines[0]);
                else break;
                last = paragraph;
            }
            if (rows.Count >= 2 && Columns(rows) is { } table)
            {
                table.Page = blocks[i].Page;
                table.Top = blocks[i].Top;
                table.Bottom = last.Bottom;
                result.Add(table);
                i = end - 1;
            }
            else result.Add(blocks[i]);
        }
        return result;

        static bool IsRow(BookBlock block) => block is BookParagraph { Heading: 0, Contents: false, Lines: [{ Fragments.Count: > 1 }] };
    }

    /// <summary>A table that goes on on the next page with its head repeated is one table.</summary>
    public static void JoinPages(List<BookBlock> blocks, BookText text)
    {
        ArgumentNullException.ThrowIfNull(blocks);
        for (var i = blocks.Count - 1; i > 0; i--)
        {
            if (blocks[i] is not BookTable next || blocks[i - 1] is not BookTable table || next.Page == table.Page || next.Columns != table.Columns || next.Rows < 2) continue;
            var head = Head(next);
            if (head.Length == 0 || head != Head(table)) continue;
            blocks[i - 1] = new BookTable(table.Rows + next.Rows - 1, table.Columns,
                [.. table.Cells, .. next.Cells.Where(cell => cell.Row > 0).Select(cell => cell with { Row = cell.Row + table.Rows - 1 })], table.Ruled)
            {
                Page = table.Page, Top = table.Top, Bottom = table.Bottom,
            };
            blocks.RemoveAt(i);
        }

        string Head(BookTable table)
        {
            var cells = table.Cells.Where(cell => cell.Row == 0).OrderBy(cell => cell.Column).ToList();
            return cells.Any(cell => cell.RowSpan > 1) ? "" : string.Join('\t', cells.Select(cell => $"{cell.Column}:{string.Join(' ', BookBuilder.Paragraphs(cell.Content).Select(paragraph => text.Plain(paragraph)))}"));
        }
    }

    /// <summary>The columns the pieces of the lines stand in, or null when they do not line up.</summary>
    private static BookTable? Columns(List<List<BookLine>> rows)
    {
        var spans = new List<(double Left, double Right)>();
        foreach (var fragment in rows.SelectMany(row => row[0].Fragments).OrderBy(fragment => fragment[0].Word.X))
        {
            double left = fragment[0].Word.X, right = fragment.Max(word => word.Word.Right);
            if (spans.Count > 0 && left < spans[^1].Right) spans[^1] = (spans[^1].Left, Math.Max(spans[^1].Right, right));
            else spans.Add((left, right));
        }
        if (spans.Count is < 2 or > 8) return null;
        var cells = new List<BookCell>();
        for (var r = 0; r < rows.Count; r++)
        {
            var parts = Enumerable.Range(0, spans.Count).Select(_ => new List<BookLine>()).ToArray();
            foreach (var line in rows[r])
                foreach (var fragment in line.Fragments)
                {
                    var column = spans.FindIndex(span => In(fragment, span));
                    if (column < 0 || line == rows[r][0] && parts[column].Count > 0) return null;
                    parts[column].Add(new BookLine(line.Page, [fragment], new FlowLine([[.. fragment.Select(word => word.Word)]])));
                }
            for (var c = 0; c < parts.Length; c++)
            {
                var content = new List<BookBlock>();
                if (parts[c].Count > 0)
                    content.Add(new BookParagraph(parts[c])
                    {
                        Page = rows[r][0].Page, ColumnLeft = spans[c].Left, ColumnRight = spans[c].Right,
                        FirstLeft = parts[c][0].Left, BodyLeft = parts[c][0].Left,
                        Alignment = EndsTogether(spans[c]) ? FlowAlignment.Right : FlowAlignment.Left,
                    });
                cells.Add(new BookCell(r, c, 1, 1, content, false));
            }
        }
        return new BookTable(rows.Count, spans.Count, cells, ruled: false);

        static bool In(List<BookWord> fragment, (double Left, double Right) span) =>
            fragment[0].Word.X >= span.Left - 0.5 && fragment[0].Word.X < span.Right + 0.5;

        // Right aligned: the pieces of the column end together and do not start together.
        bool EndsTogether((double Left, double Right) span)
        {
            var pieces = rows.SelectMany(row => row[0].Fragments).Where(fragment => In(fragment, span)).ToList();
            return pieces.Count >= 2 && pieces.All(fragment => span.Right - fragment[^1].Word.Right <= 2) &&
                   pieces.Any(fragment => fragment[0].Word.X - span.Left > 3);
        }
    }
}
