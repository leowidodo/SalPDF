// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

namespace SalPDF.Conversion.Text;

/// <summary>The files "Extract text" writes. All are UTF-8 without a byte order mark.</summary>
public enum TextExtractFormat
{
    /// <summary>Everything, for programs and AI tools: pages, blocks, lines, words with positions, tables, key–value pairs
    /// (schema <c>docs/schemas/salpdf-text-v1.schema.json</c>).</summary>
    Json,

    /// <summary>Reading-order text with GitHub-flavoured Markdown tables, the usual input of language models.</summary>
    Markdown,

    /// <summary>Plain text in reading order; pages separated by a form feed (U+000C), as pdftotext does.</summary>
    PlainText,
}

/// <summary>When "Extract text" reads a page with OCR instead of its text layer.</summary>
public enum OcrMode
{
    /// <summary>Only pages without text (scans).</summary>
    Auto,

    /// <summary>Every page, also those with a text layer (a broken or unreliable one).</summary>
    Always,

    /// <summary>Never: pages without text stay empty.</summary>
    Never,
}

/// <summary>What "Extract text" reads and how.</summary>
/// <param name="Ocr">Tesseract settings; <c>null</c> reads no page with OCR (as <see cref="OcrMode.Never"/>).</param>
public sealed record TextExtractOptions(OcrMode OcrMode = OcrMode.Auto, Engine.OcrOptions? Ocr = null, bool DetectTables = true,
    bool FindKeyValues = true);

/// <summary>A rectangle in points (1/72 inch), origin at the top-left corner of the page as displayed: left, top, right, bottom.</summary>
public readonly record struct Box(double Left, double Top, double Right, double Bottom)
{
    public double Width => Right - Left;

    public double Height => Bottom - Top;

    public static Box Of(Engine.PdfRect rect) => new(rect.X, rect.Y, rect.X + rect.Width, rect.Y + rect.Height);

    public Box Union(Box other) => new(Math.Min(Left, other.Left), Math.Min(Top, other.Top), Math.Max(Right, other.Right), Math.Max(Bottom, other.Bottom));

    public bool Contains(double x, double y) => x >= Left && x <= Right && y >= Top && y <= Bottom;
}

/// <summary>Where the text of a page comes from.</summary>
public enum TextSource
{
    /// <summary>The text layer of the PDF: exact characters.</summary>
    Text,

    /// <summary>Recognised from the page image (OCR): check important values.</summary>
    Ocr,

    /// <summary>The page has no text and was not read with OCR.</summary>
    None,
}

public sealed record ExtractedWord(string Text, Box Box);

public sealed record ExtractedLine(string Text, Box Box, IReadOnlyList<ExtractedWord> Words);

/// <summary>A paragraph (a block of lines) in reading order.</summary>
public sealed record ExtractedParagraph(string Text, Box Box, IReadOnlyList<ExtractedLine> Lines);

/// <summary>A cell of a table: its text, row and column (0-based) and the number of rows and columns it spans.</summary>
public sealed record ExtractedCell(int Row, int Column, string Text, Box Box, int RowSpan = 1, int ColumnSpan = 1);

/// <summary>A table found from its ruling lines; <see cref="Rows"/> × <see cref="Columns"/> grid of cells.</summary>
public sealed record ExtractedTable(Box Box, int Rows, int Columns, IReadOnlyList<ExtractedCell> Cells)
{
    /// <summary>The cell texts by row, for writers: empty strings where no cell starts.</summary>
    public string[][] Grid()
    {
        var grid = new string[Rows][];
        for (var r = 0; r < Rows; r++) grid[r] = Enumerable.Repeat("", Columns).ToArray();
        foreach (var cell in Cells) grid[cell.Row][cell.Column] = cell.Text;
        return grid;
    }
}

/// <summary>The kind of a value, for automation (compare an invoice number, sum totals).</summary>
public enum ValueKind
{
    Text,
    Number,
    Date,
}

/// <summary>
/// A label and its value as printed ("No. Invoice: INV-2026-001", "Total    Rp 1.250.000"). <see cref="Value"/> is the
/// exact printed text; <see cref="Normalized"/> is a number in invariant form (<c>1250000</c>) or an ISO date
/// (<c>2026-03-15</c>) when the value is one, otherwise the text.
/// </summary>
public sealed record KeyValue(string Key, string Value, ValueKind Kind, string Normalized, Box Box, string? Currency = null);

public sealed record ExtractedImage(Box Box, int PixelWidth, int PixelHeight);

/// <summary>A block of the page in reading order: a paragraph or a table.</summary>
public abstract record PageBlock(Box Box);

public sealed record ParagraphBlock(ExtractedParagraph Paragraph) : PageBlock(Paragraph.Box);

public sealed record TableBlock(ExtractedTable Table) : PageBlock(Table.Box);

/// <summary>One page of "Extract text". <see cref="Number"/> is 1-based.</summary>
public sealed record ExtractedPage(int Number, double Width, double Height, TextSource Source, IReadOnlyList<PageBlock> Blocks,
    IReadOnlyList<KeyValue> KeyValues, IReadOnlyList<ExtractedImage> Images)
{
    public IEnumerable<ExtractedParagraph> Paragraphs => Blocks.OfType<ParagraphBlock>().Select(b => b.Paragraph);

    public IEnumerable<ExtractedTable> Tables => Blocks.OfType<TableBlock>().Select(b => b.Table);

    /// <summary>The text of the page in reading order: paragraphs separated by a blank line, table rows as tab-separated lines.</summary>
    public string Text => string.Join("\n\n", Blocks.Select(block => block switch
    {
        ParagraphBlock p => p.Paragraph.Text,
        TableBlock t => string.Join("\n", t.Table.Grid().Select(row => string.Join("\t", row.Select(c => c.Replace('\n', ' '))))),
        _ => "",
    }).Where(text => text.Length > 0));
}
