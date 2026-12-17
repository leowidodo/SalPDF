// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using SalPDF.Conversion.Epub;

namespace SalPDF.Conversion.Exact.Flow;

/// <summary>A word of the page, in points from the top left.</summary>
internal sealed record FlowWord(string Text, double X, double Y, double Width, double Height,
    string FontFamily, double FontSize, bool Bold, bool Italic, string ColorHex)
{
    public double Right => X + Width;
    public double Bottom => Y + Height;
    public double Middle => Y + Height / 2;

    /// <summary>Where the letters stand, or not a number when it is not known.</summary>
    public double Baseline { get; init; } = double.NaN;

    /// <summary>Where the next letter would stand (an italic "f" leans over it), or not a number when it is not known.</summary>
    public double Advance { get; init; } = double.NaN;

    /// <summary>Whether a space stands between this word and the next one on its line.</summary>
    public bool IsApart(FlowWord next) => next.X - (Advance < Right ? Advance : Right) > 0.1 * next.FontSize;

    /// <summary>A line stands right under the word.</summary>
    public bool Underline { get; init; }

    /// <summary>The address the word links to, or null.</summary>
    public string? Uri { get; init; }

    /// <summary>The place in the document the word links to, or null.</summary>
    public BookPlace? Place { get; init; }
}

/// <summary>One line of text: its pieces from left to right. A wide gap between two pieces becomes a tab.</summary>
internal sealed class FlowLine
{
    public FlowLine(IReadOnlyList<IReadOnlyList<FlowWord>> fragments)
    {
        Fragments = fragments;
        var words = fragments.SelectMany(fragment => fragment).ToArray();
        Left = words.Min(word => word.X);
        Right = words.Max(word => word.Right);
        Top = words.Min(word => word.Y);
        Bottom = words.Max(word => word.Bottom);
        Middle = FlowLayout.Median(words.Select(word => word.Middle));
        FontSize = FlowLayout.Median(words.SelectMany(word => Enumerable.Repeat(word.FontSize, Math.Max(1, word.Text.Length))));
        var standing = words.Where(word => !double.IsNaN(word.Baseline)).Select(word => word.Baseline).ToList();
        // Letters stand a quarter of the font size below the middle of the glyphs.
        Baseline = standing.Count > 0 ? FlowLayout.Median(standing) : Middle + FontSize * 0.25;
        Bold = words.Where(word => word.Bold).Sum(word => word.Text.Length) * 2 > words.Sum(word => word.Text.Length);
    }

    public IReadOnlyList<IReadOnlyList<FlowWord>> Fragments { get; }

    public IEnumerable<FlowWord> Words => Fragments.SelectMany(fragment => fragment);

    public double Left { get; }
    public double Right { get; }
    public double Top { get; }
    public double Bottom { get; }
    public double Middle { get; }
    public double FontSize { get; }
    public bool Bold { get; }

    /// <summary>Where the letters stand.</summary>
    public double Baseline { get; }

    /// <summary>What Word gives the line above the baseline and below it, in points: its tallest font counts.</summary>
    public (double Above, double Below) Box => (Words.Max(word => FontBoxes.Of(word.FontFamily).Ascent * word.FontSize),
        Words.Max(word => FontBoxes.Of(word.FontFamily) is var box ? (box.Height - box.Ascent) * word.FontSize : 0));

    public double Center => (Left + Right) / 2;

    /// <summary>How far a smaller word stands above the line (below it when negative), in points.</summary>
    public double Raise(FlowWord word) => word.FontSize <= 0.85 * FontSize && !double.IsNaN(word.Baseline) && Math.Abs(Baseline - word.Baseline) > 0.06 * FontSize
        ? Baseline - word.Baseline : 0;

    public string Text => string.Join('\t', Fragments.Select(FlowLayout.Join));
}

internal enum FlowAlignment
{
    Left,
    Center,
    Right,
    Justify,
}

internal enum FlowVerticalAlignment
{
    Top,
    Center,
    Bottom,
}

/// <summary>A block of the flow (paragraph, picture, rule, table or a set of columns), positions in points.</summary>
internal abstract class FlowBlock
{
    /// <summary>Top of the block as Word lays it out (line boxes, not glyphs).</summary>
    public abstract double TopEdge { get; }

    /// <summary>Bottom of the block as Word lays it out.</summary>
    public abstract double BottomEdge { get; }

    /// <summary>Space above the block: the gap to the block before it in the same flow.</summary>
    public double SpaceBefore { get; set; }

    /// <summary>Space below the block, where nothing follows it (the last line of a cell).</summary>
    public double SpaceAfter { get; set; }

    /// <summary>Pictures that float at their place and move with this block.</summary>
    public IReadOnlyList<FlowPicture> Floating { get; set; } = [];
}

/// <summary>
/// A paragraph: lines that continue each other (the line before was full), or a single line. Positions are page
/// positions; the writer makes them relative to the margins, the column or the cell it is written in.
/// </summary>
internal sealed class FlowParagraph(IReadOnlyList<FlowLine> lines, double columnLeft, double columnRight) : FlowBlock
{
    /// <summary>Word's single line height for a font size (most fonts are close to 1.15 em).</summary>
    public const double LineBox = 1.15;

    public IReadOnlyList<FlowLine> Lines { get; } = lines;

    /// <summary>Word gets a little more room than the text needs, so that it breaks no line the PDF does not break.</summary>
    public bool Tight { get; init; }

    /// <summary>The paragraph goes on over the end of a page.</summary>
    public bool OverPages => PageStarts.Count > 0;

    /// <summary>The lines that start a new page of the PDF.</summary>
    public IReadOnlyList<int> PageStarts { get; init; } = [];

    /// <summary>The lines that start with the second part of a word that was cut only because the line before was full.</summary>
    public HashSet<int> Cuts { get; } = [];

    /// <summary>The list the paragraph is an item of; Word writes its marker.</summary>
    public FlowList? Item { get; set; }

    /// <summary>Places that links lead to.</summary>
    public List<string> Bookmarks { get; } = [];

    /// <summary>The same paragraph with other lines.</summary>
    public FlowParagraph With(IReadOnlyList<FlowLine> others) => new(others, ColumnLeft, ColumnRight)
    {
        Tight = Tight, Alignment = Alignment, BodyLeft = BodyLeft, FirstLeft = FirstLeft, Marker = Marker, LineSpacing = LineSpacing, Fill = Fill,
        SpaceBefore = SpaceBefore, SpaceAfter = SpaceAfter, Squeezed = Squeezed, Floating = Floating,
    };

    /// <summary>Part of the line height that is left where the PDF sets lines closer than Word would (a low table row).</summary>
    public double Squeezed { get; set; } = 1;

    /// <summary>The column the paragraph was found in: alignment and wrapping are relative to it.</summary>
    public double ColumnLeft { get; } = columnLeft;

    public double ColumnRight { get; } = columnRight;

    public FlowAlignment Alignment { get; set; }

    /// <summary>Where the second and later lines start (for a list item, the text after the marker).</summary>
    public double BodyLeft { get; init; }

    /// <summary>Where the first line starts.</summary>
    public double FirstLeft { get; init; }

    /// <summary>The first word is a list marker followed by a tab to the text.</summary>
    public bool Marker { get; init; }

    /// <summary>Line spacing as a multiple of single spacing.</summary>
    public double LineSpacing { get; init; } = 1;

    /// <summary>Background colour (RRGGBB) behind the text, or <c>null</c>.</summary>
    public string? Fill { get; init; }

    /// <summary>1–3 for a heading (Word's Heading 1–3 styles, which build the navigation pane), 0 for body text.</summary>
    public int HeadingLevel { get; set; }

    public double FontSize => Lines[0].FontSize;

    public bool Bold => Lines.All(line => line.Bold);

    public string Text => string.Join(' ', Lines.Select(line => line.Text));

    private double Box => LineBox * FontSize * LineSpacing;

    /// <summary>Word takes what a line has less than its single height from above the letters, and adds what it has more
    /// below them.</summary>
    public override double TopEdge => Tight ? Lines[0].Baseline - Lines[0].Box.Above * Math.Min(1, LineSpacing * Squeezed) : Lines[0].Baseline - 0.78 * Box;

    public override double BottomEdge => Tight
        ? TopEdge + Lines.Sum(line => line.Box.Above + line.Box.Below) * LineSpacing * Squeezed
        : Lines[^1].Baseline + 0.22 * Box;
}

internal sealed class FlowPicture(byte[] png, double x, double y, double width, double height) : FlowBlock
{
    public byte[] Png { get; } = png;
    public double X { get; } = x;
    public double Y { get; } = y;
    public double Width { get; } = width;
    public double Height { get; } = height;

    /// <summary>Text of the page stands on the picture.</summary>
    public bool Behind { get; init; }

    public override double TopEdge => Y;
    public override double BottomEdge => Y + Height;
}

/// <summary>A horizontal line on its own (under a letterhead, between sections).</summary>
internal sealed class FlowRule(double left, double right, double y) : FlowBlock
{
    public double Left { get; } = left;
    public double Right { get; } = right;
    public double Y { get; } = y;
    public override double TopEdge => Y - 1.5;
    public override double BottomEdge => Y + 1.5;
}

/// <summary>A ruled table: the grid lines and its cells, a merged cell spanning several grid rows or columns.</summary>
internal sealed class FlowTable(IReadOnlyList<double> columns, IReadOnlyList<double> rows, IReadOnlyList<FlowCell> cells) : FlowBlock
{
    /// <summary>The x of every vertical grid line, left to right.</summary>
    public IReadOnlyList<double> Columns { get; } = columns;

    /// <summary>The y of every horizontal grid line, top to bottom.</summary>
    public IReadOnlyList<double> Rows { get; } = rows;

    public IReadOnlyList<FlowCell> Cells { get; } = cells;

    /// <summary>Not a table of the page, but parts of it that stand beside each other.</summary>
    public bool Beside { get; init; }

    public override double TopEdge => Rows[0];
    public override double BottomEdge => Rows[^1];
}

/// <param name="Padding">Space between the left edge of the cell and its text.</param>
/// <param name="RightPadding">Space the cell keeps free on the right.</param>
internal sealed record FlowCell(int Row, int Column, int RowSpan, int ColumnSpan, IReadOnlyList<FlowBlock> Content,
    bool TopBorder, bool LeftBorder, bool BottomBorder, bool RightBorder, string? Fill,
    FlowVerticalAlignment VerticalAlignment, double Padding, double RightPadding);

/// <summary>Text in columns side by side (Word section columns), each column read to its end before the next.</summary>
internal sealed class FlowColumns(IReadOnlyList<FlowColumn> columns) : FlowBlock
{
    public IReadOnlyList<FlowColumn> Columns { get; } = columns;

    public override double TopEdge => Columns.SelectMany(column => column.Blocks).Select(block => block.TopEdge).DefaultIfEmpty(0).Min();
    public override double BottomEdge => Columns.SelectMany(column => column.Blocks).Select(block => block.BottomEdge).DefaultIfEmpty(0).Max();
}

/// <param name="Left">Left edge of the column on the page (the first column starts at the left margin).</param>
/// <param name="Right">Right edge of the column (the last column ends at the right margin).</param>
internal sealed record FlowColumn(double Left, double Right, IReadOnlyList<FlowBlock> Blocks);

/// <param name="Left">Left edge of the content (the left margin).</param>
/// <param name="Right">Right edge of the content.</param>
/// <param name="Top">Top of the first block.</param>
/// <param name="Bottom">Bottom of the last block.</param>
internal sealed record FlowPage(double Width, double Height, IReadOnlyList<FlowBlock> Blocks,
    double Left, double Right, double Top, double Bottom)
{
    /// <summary>The gaps above tables and columns are written too.</summary>
    public bool KeepGaps { get; init; }

    public FlowBand? Header { get; init; }

    public FlowBand? Footer { get; init; }

    /// <summary>The first page of it has another header or footer than the rest: these.</summary>
    public (FlowBand? Header, FlowBand? Footer)? First { get; init; }

    /// <summary>Footnotes by the raised number in the text.</summary>
    public IReadOnlyDictionary<FlowWord, FlowNote>? Notes { get; init; }

    /// <summary>The line above the footnotes.</summary>
    public FlowRule? NoteRule { get; init; }

    public double NoteTop { get; init; }

    public double? NoteBottom { get; init; }

    /// <summary>The number printed on the page in its header or footer, or null.</summary>
    public int? Number { get; init; }

    public bool RomanNumber { get; init; }

    /// <summary>Pages of the PDF in it: more than one when paragraphs go on from page to page.</summary>
    public int Pages { get; init; } = 1;

    /// <summary>Where the last line stands on the pages whose last paragraph goes on, or null.</summary>
    public double? JoinedBottom { get; init; }
}

/// <summary>The header or footer of a page.</summary>
/// <param name="Numbers">The words that are page numbers or the number of pages.</param>
internal sealed record FlowBand(IReadOnlyList<FlowBlock> Blocks, double Top, double Bottom, IReadOnlyDictionary<FlowWord, FlowPageNumber> Numbers);

/// <summary>A page number inside a word: "3", "-3-", "3/20", "iv". <paramref name="Number"/> 0: the number of pages alone.</summary>
/// <param name="Total">The number of pages follows after <paramref name="Between"/>.</param>
internal sealed record FlowPageNumber(string Before, int Number, string Between, bool Total, string After, bool Roman);

/// <summary>A list of Word: its items share the marker, or count on from <paramref name="Start"/>.</summary>
/// <param name="Before">What stands before the number, or the bullet itself.</param>
/// <param name="Look">A marker as the PDF shows it.</param>
internal sealed record FlowList(MarkerKind Kind, string Before, string After, int Start, FlowWord Look)
{
    public int Count { get; set; }
}

internal sealed class FlowNote(string mark)
{
    public string Mark { get; } = mark;

    /// <summary>The number in front of the note.</summary>
    public FlowWord Own { get; set; } = null!;

    public List<FlowParagraph> Content { get; } = [];
}
