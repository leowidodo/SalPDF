// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

namespace SalPDF.Conversion.Exact.Flow;

/// <summary>A word of the page, in points from the top left.</summary>
internal sealed record FlowWord(string Text, double X, double Y, double Width, double Height,
    string FontFamily, double FontSize, bool Bold, bool Italic, string ColorHex)
{
    public double Right => X + Width;
    public double Bottom => Y + Height;
    public double Middle => Y + Height / 2;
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

    /// <summary>Where the letters stand: a quarter of the font size below the middle of the glyphs.</summary>
    public double Baseline => Middle + FontSize * 0.25;

    public double Center => (Left + Right) / 2;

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

    /// <summary>The column the paragraph was found in: alignment and wrapping are relative to it.</summary>
    public double ColumnLeft { get; } = columnLeft;

    public double ColumnRight { get; } = columnRight;

    public FlowAlignment Alignment { get; init; }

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

    public override double TopEdge => Lines[0].Baseline - 0.78 * Box;

    public override double BottomEdge => Lines[^1].Baseline + 0.22 * Box;
}

internal sealed class FlowPicture(byte[] png, double x, double y, double width, double height) : FlowBlock
{
    public byte[] Png { get; } = png;
    public double X { get; } = x;
    public double Y { get; } = y;
    public double Width { get; } = width;
    public double Height { get; } = height;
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

    public override double TopEdge => Rows[0];
    public override double BottomEdge => Rows[^1];
}

/// <param name="Padding">Space between the cell edges and its text, left and right.</param>
internal sealed record FlowCell(int Row, int Column, int RowSpan, int ColumnSpan, IReadOnlyList<FlowBlock> Content,
    bool TopBorder, bool LeftBorder, bool BottomBorder, bool RightBorder, string? Fill,
    FlowVerticalAlignment VerticalAlignment, double Padding);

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
    double Left, double Right, double Top, double Bottom);
