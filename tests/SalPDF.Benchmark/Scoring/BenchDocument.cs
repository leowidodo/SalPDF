// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

namespace SalPDF.Benchmark.Scoring;

/// <summary>
/// The neutral form that both the golden files of a corpus document and a conversion result are reduced to before
/// scoring (docs/MIGRATION_PLAN.md §9.4): reading-order text, layout blocks, table structure and styled text spans.
/// A part that a format cannot express (for example layout in plain text) is <c>null</c> and its metric is not scored.
/// </summary>
public sealed record BenchDocument
{
    /// <summary>Paragraphs in reading order (<c>golden/text.txt</c>: paragraphs separated by a blank line).</summary>
    public required IReadOnlyList<string> Paragraphs { get; init; }

    /// <summary>Pages with their blocks (<c>golden/layout.json</c>).</summary>
    public IReadOnlyList<LayoutPage>? Layout { get; init; }

    /// <summary>Tables in reading order (<c>golden/tables.json</c>).</summary>
    public IReadOnlyList<BenchTable>? Tables { get; init; }

    /// <summary>Styled runs of text in reading order (<c>golden/fonts.json</c>).</summary>
    public IReadOnlyList<TextSpan>? Spans { get; init; }
}

public enum BlockType
{
    Paragraph,
    Table,
    Image,
}

/// <summary>A block in points, origin top-left of the displayed page.</summary>
public sealed record LayoutBlock(BlockType Type, double X, double Y, double Width, double Height);

public sealed record LayoutPage(double Width, double Height, IReadOnlyList<LayoutBlock> Blocks);

public sealed record BenchCell(string Text, int RowSpan = 1, int ColSpan = 1);

public sealed record BenchTable(int Page, IReadOnlyList<IReadOnlyList<BenchCell>> Rows);

/// <param name="Color">Hex <c>#rrggbb</c>.</param>
public sealed record TextSpan(string Text, string Family, double Size, bool Bold, bool Italic, string Color);
