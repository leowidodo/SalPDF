// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using SalPDF.Conversion.Exact.Flow;

namespace SalPDF.Conversion.Epub;

/// <summary>A place in the source: a page (of the pages converted) and how far down it, in points.</summary>
internal readonly record struct BookPlace(int Page, double Y);

/// <summary>A link on a converted page, as fractions of it: to the web, or to a place in the book.</summary>
internal sealed record BookLink(double X, double Y, double Width, double Height, string? Uri, BookPlace? Place);

/// <summary>An entry of the PDF's bookmarks that leads to one of the converted pages.</summary>
internal sealed record BookOutlineEntry(string Title, int Level, BookPlace Place);

/// <summary>A word and what it carries. On a right-to-left page X runs from the right edge, so words are in reading
/// order by X in every script.</summary>
internal sealed class BookWord(FlowWord word)
{
    public FlowWord Word { get; } = word;
    public string Text { get; set; } = word.Text;
    public string? Uri { get; set; }
    public BookPlace? Place { get; set; }

    /// <summary>The footnote this word refers to.</summary>
    public BookNote? Note { get; set; }

    /// <summary>Raised (1) or lowered (-1) small text.</summary>
    public int Script { get; set; }
}

internal sealed class BookLine(int page, IReadOnlyList<List<BookWord>> fragments, FlowLine line)
{
    public int Page { get; } = page;

    /// <summary>Pieces of the line set apart by wide gaps.</summary>
    public List<List<BookWord>> Fragments { get; } = [.. fragments];

    public double Left { get; } = line.Left;
    public double Right { get; } = line.Right;
    public double Middle { get; } = line.Middle;
    public double FontSize { get; } = line.FontSize;
    public bool Bold { get; } = line.Bold;

    /// <summary>The line ends an entry of a printed table of contents.</summary>
    public bool EndsEntry { get; set; }

    /// <summary>The line starts on a new line in the book too (a title under "Chapter 1").</summary>
    public bool Break { get; set; }

    public IEnumerable<BookWord> Words => Fragments.SelectMany(fragment => fragment);

    /// <summary>A line stretched to both edges of a narrow column has wide but equal gaps: it is one piece.</summary>
    public void JoinStretched(double right)
    {
        if (Fragments.Count < 2 || Right < right - 1.5) return;
        var words = Words.Where(word => word.Script == 0).ToList();
        var gaps = words.Skip(1).Zip(words, (next, word) => next.Word.X - word.Word.X - word.Word.Width).Where(gap => gap > 0.1 * FontSize).ToList();
        if (gaps.Count < 2 || gaps.Max() > 4 * FontSize || gaps.Min() < 0.7 * gaps.Max()) return;
        for (var i = 1; i < Fragments.Count; i++) Fragments[0].AddRange(Fragments[i]);
        Fragments.RemoveRange(1, Fragments.Count - 1);
    }
}

internal abstract class BookBlock
{
    public int Page { get; set; }
    public double Top { get; set; }
    public double Bottom { get; set; }

    /// <summary>Name of the place in the chapter's file, when something links to it.</summary>
    public string? Id { get; set; }
}

internal sealed class BookParagraph(List<BookLine> lines) : BookBlock
{
    public List<BookLine> Lines { get; } = lines;
    public FlowAlignment Alignment { get; init; }
    public double ColumnLeft { get; init; }
    public double ColumnRight { get; init; }
    public double FirstLeft { get; init; }
    public double BodyLeft { get; init; }
    public double SpaceBefore { get; set; }

    /// <summary>The first text on its page.</summary>
    public bool OnTop { get; set; }

    /// <summary>1–6 for a heading, 0 for text.</summary>
    public int Heading { get; set; }

    /// <summary>A line of a printed table of contents.</summary>
    public bool Contents { get; set; }

    public double FontSize => Lines[0].FontSize;
    public bool Bold => Lines.All(line => line.Bold);
    public IEnumerable<BookWord> Words => Lines.SelectMany(line => line.Words);
    public string Plain => string.Join(' ', Lines.Select(line => string.Join(' ', line.Words.Select(word => word.Text))));
}

/// <param name="File">The picture on disk (PNG or JPEG), named after its content.</param>
/// <param name="Share">Its width as a part of the text width, 0–1.</param>
internal sealed class BookPicture(string file, double share) : BookBlock
{
    public string File { get; } = file;
    public double Share { get; } = share;
    public BookParagraph? Caption { get; set; }

    /// <summary>The words drawn in it: what a reader hears who does not see it.</summary>
    public string Text { get; init; } = "";
}

internal sealed class BookRule : BookBlock;

internal sealed record BookCell(int Row, int Column, int RowSpan, int ColumnSpan, List<BookBlock> Content, bool Header);

/// <param name="Ruled">Drawn with lines in the PDF; otherwise columns of text that line up.</param>
internal sealed class BookTable(int rows, int columns, List<BookCell> cells, bool ruled) : BookBlock
{
    public int Rows { get; } = rows;
    public int Columns { get; } = columns;
    public List<BookCell> Cells { get; } = cells;
    public bool Ruled { get; } = ruled;
}

/// <summary>Text in a frame of its own.</summary>
internal sealed class BookBox(List<BookBlock> content) : BookBlock
{
    public List<BookBlock> Content { get; } = content;
}

internal sealed class BookNote(string mark, int page)
{
    public string Mark { get; } = mark;
    public int Page { get; } = page;
    public List<BookParagraph> Content { get; } = [];

    /// <summary>Number in the book, once the chapters are known.</summary>
    public int Number { get; set; }

    /// <summary>The number of references written so far; the first is where the note leads back to.</summary>
    public int References { get; set; }
}

/// <summary>One page, read: its blocks in reading order.</summary>
internal sealed record BookPage(int Index, double Width, double Height, List<BookBlock> Blocks, bool Recognized, bool Scan);

/// <summary>A place in the book that its table of contents lists.</summary>
internal sealed record BookEntry(string Title, int Level, BookBlock Target);

/// <summary>A file of the book.</summary>
internal sealed class BookChapter(string file)
{
    public string File { get; } = file;
    public List<BookBlock> Blocks { get; } = [];
    public List<BookNote> Notes { get; } = [];
}

internal sealed record Book(IReadOnlyList<BookChapter> Chapters, IReadOnlyList<BookEntry> Contents, BookText Text);
