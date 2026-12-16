// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Globalization;
using SalPDF.Benchmark.Scoring;
using SalPDF.Engine;

namespace SalPDF.Benchmark.Corpus;

/// <summary>A piece of a paragraph of a book. Pieces are set with a space between them; <paramref name="Note"/> puts a
/// raised number straight after the piece and the note at the foot of the page.</summary>
/// <param name="Uri">The piece is a link to the web.</param>
/// <param name="Target">The piece is a link to the heading with this title.</param>
public sealed record BookPiece(string Text, CorpusFont Font = CorpusFont.TimesRoman, string? Uri = null, string? Target = null, string? Note = null);

public sealed record BookContents(string Title, int Level);

/// <param name="Target">A web address, or the title of the heading it leads to.</param>
public sealed record BookLinkGolden(string Text, string Target, bool External);

/// <summary>What an e-book made from the PDF should hold besides its text (<c>golden/book.json</c>).</summary>
public sealed record BookGolden(IReadOnlyList<BookContents> Contents, IReadOnlyList<BookLinkGolden> Links, int Pictures, int Notes);

/// <summary>How the pages of a synthetic book are set.</summary>
public sealed record BookStyle
{
    public double Width { get; init; } = 420;
    public double Height { get; init; } = 595;
    public double Margin { get; init; } = 54;
    public double Size { get; init; } = 10;
    public int Columns { get; init; } = 1;

    /// <summary>Paragraphs start indented without space between them; otherwise flush with space between.</summary>
    public bool Indent { get; init; } = true;

    public bool Justify { get; init; } = true;
    public bool Hyphenate { get; init; } = true;

    /// <summary>Text at the head of every page but the first of a chapter; null for none.</summary>
    public string? Header { get; init; }

    public bool ChapterInHeader { get; init; }
    public bool PageNumbers { get; init; } = true;

    /// <summary>Headings become bookmarks of the PDF.</summary>
    public bool Bookmarks { get; init; } = true;

    public bool ChapterOnNewPage { get; init; } = true;
}

/// <summary>
/// Sets a book into a <see cref="CorpusPdfWriter"/> the way typesetting programs do: words placed one by one without
/// space characters, lines justified, long words cut with a hyphen at the line end, paragraphs running over columns and
/// pages, headers, page numbers and footnotes. What the book says is recorded on the side (<see cref="Build"/>).
/// </summary>
public sealed class BookTypesetter(TextMeasure measure, BookStyle style)
{
    private const double Leading = 1.25;
    private const double ColumnGap = 18;

    private sealed record Word(string Text, CorpusFont Font, BookPiece Piece, int Note = 0);

    private readonly List<string> _paragraphs = [];
    private readonly List<string> _chapterNotes = [];
    private readonly List<BenchTable> _tables = [];
    private readonly List<BookContents> _contents = [];
    private readonly List<BookLinkGolden> _links = [];
    private readonly Dictionary<string, (int Page, double Y)> _places = new(StringComparer.Ordinal);
    private readonly List<(CorpusPdfWriter.Page Page, double X, double Y, double W, double H, string Target)> _open = [];
    private readonly List<(int Number, List<List<Word>> Lines)> _foot = [];
    private CorpusPdfWriter.Page? _page;
    private int _pages;
    private int _column;
    private int _notes;
    private int _allNotes;
    private int _pictures;
    private double _y;
    private string _chapter = "";
    private bool _opening;

    public CorpusPdfWriter Pdf { get; } = new();

    /// <summary>Pages set so far; the number printed on the current one.</summary>
    public int PageCount => _pages;

    private CorpusPdfWriter.Page Page => _page ?? throw new InvalidOperationException("Start with Heading or NewPage.");
    private double Top => style.Margin + (style.Header is null ? 0 : 12);
    private double ColumnWidth => (style.Width - 2 * style.Margin - ColumnGap * (style.Columns - 1)) / style.Columns;
    private double Left => style.Margin + _column * (ColumnWidth + ColumnGap);
    private double NoteSize => style.Size * 0.8;
    private double FootHeight => _foot.Count == 0 ? 0 : 8 + _foot.Sum(note => note.Lines.Count) * NoteSize * Leading;
    private double Bottom => style.Height - style.Margin - FootHeight;

    public void NewPage()
    {
        EndPage();
        _page = Pdf.AddPage(style.Width, style.Height);
        _pages++;
        _column = 0;
        _y = Top;
        var number = _pages.ToString(CultureInfo.InvariantCulture);
        if (style.PageNumbers)
            Page.Text(number, (style.Width - measure(number, CorpusFont.TimesRoman, 9)) / 2, style.Height - 26, CorpusFont.TimesRoman, 9, PdfColor.Black);
        if (style.Header is not null && !_opening)
        {
            var text = style.ChapterInHeader && _pages % 2 == 1 && _chapter.Length > 0 ? _chapter : style.Header;
            Page.Text(text, style.Margin, style.Margin - 12, CorpusFont.TimesItalic, 8.5, PdfColor.Black);
            Page.Line(style.Margin, style.Margin - 7, style.Width - style.Margin, style.Margin - 7, 0.5);
        }
    }

    private void EndPage()
    {
        if (_page is null || _foot.Count == 0) return;
        var y = style.Height - style.Margin - FootHeight + 4;
        Page.Line(style.Margin, y, style.Margin + 80, y, 0.5);
        y += 4;
        foreach (var (number, lines) in _foot)
            for (var i = 0; i < lines.Count; i++)
            {
                var x = style.Margin;
                if (i == 0)
                {
                    var mark = number.ToString(CultureInfo.InvariantCulture);
                    Page.Text(mark, x, y + 0.45 * NoteSize, CorpusFont.TimesRoman, NoteSize * 0.7, PdfColor.Black);
                    x += measure(mark, CorpusFont.TimesRoman, NoteSize * 0.7) + 2;
                }
                Draw(lines[i], x, y + 0.75 * NoteSize, NoteSize, 0);
                y += NoteSize * Leading;
            }
        _foot.Clear();
    }

    private void Break()
    {
        if (_column + 1 < style.Columns)
        {
            _column++;
            _y = Top;
        }
        else NewPage();
    }

    /// <summary>A heading; level 0 starts a chapter. <paramref name="label"/> ("Chapter 1") stands on a line above it.</summary>
    public void Heading(string title, int level = 0, string? label = null)
    {
        if (level == 0)
        {
            EndChapter();
            _chapter = title;
            if (style.ChapterOnNewPage || _page is null)
            {
                _opening = true;
                NewPage();
                _opening = false;
                _y += 30;
            }
        }
        var size = level == 0 ? style.Size * 1.8 : style.Size * 1.3;
        var lines = Lines([new BookPiece(title, CorpusFont.TimesBold)], ColumnWidth, size, 0, hyphenate: false);
        if (_y + 1.5 * size + (lines.Count + 2) * size * Leading > Bottom) Break();
        else if (_y > Top) _y += size;
        var full = label is null ? title : label + " " + title;
        _places[title] = (_pages - 1, _y);
        if (style.Bookmarks) Pdf.Bookmark(full, level, _pages - 1, _y - 2);
        _contents.Add(new BookContents(full, level));
        if (label is not null)
        {
            Page.Text(label, Left, _y + 0.75 * size, CorpusFont.TimesBold, size, PdfColor.Black);
            _y += size * Leading;
        }
        foreach (var line in lines)
        {
            Draw(line, Left, _y + 0.75 * size, size, 0);
            _y += size * Leading;
        }
        _y += 0.5 * size;
        _paragraphs.Add(full);
    }

    private void EndChapter()
    {
        _paragraphs.AddRange(_chapterNotes);
        _chapterNotes.Clear();
        // Chapters that share a page share the count: no page has two notes 1.
        if (style.ChapterOnNewPage) _notes = 0;
    }

    public void Paragraph(string text) => Paragraph([new BookPiece(text)]);

    public void Paragraph(IReadOnlyList<BookPiece> pieces)
    {
        Set(pieces, 0, style.Indent ? 1.5 * style.Size : 0, null);
        _y += style.Indent ? 0 : 0.6 * style.Size;
    }

    /// <summary>A bulleted (<paramref name="first"/> 0) or numbered list.</summary>
    public void List(IReadOnlyList<string> items, int first = 0)
    {
        ArgumentNullException.ThrowIfNull(items);
        _y += 0.4 * style.Size;
        for (var i = 0; i < items.Count; i++)
            Set([new BookPiece(items[i])], 2 * style.Size, 0, first == 0 ? "·" : string.Create(CultureInfo.InvariantCulture, $"{first + i}."));
        _y += 0.6 * style.Size;
    }

    private void Set(IReadOnlyList<BookPiece> pieces, double inset, double indent, string? marker)
    {
        var lines = Lines(pieces, ColumnWidth - inset, style.Size, indent, style.Hyphenate);
        for (var i = 0; i < lines.Count; i++)
        {
            var notes = lines[i].Where(word => word.Note > 0)
                .Select(word => (Number: word.Note, Lines: Lines([new BookPiece(word.Piece.Note!)], style.Width - 2 * style.Margin - 8, NoteSize, 0, hyphenate: false))).ToList();
            var foot = notes.Sum(note => note.Lines.Count) * NoteSize * Leading + (notes.Count > 0 && _foot.Count == 0 ? 8 : 0);
            if (_y + style.Size * Leading > Bottom - foot) Break();
            _foot.AddRange(notes);
            var baseline = _y + 0.75 * style.Size;
            if (i == 0 && marker is not null) Page.Text(marker, Left + (marker.Length == 1 ? 8 : 3), baseline, CorpusFont.TimesRoman, style.Size, PdfColor.Black);
            var start = i == 0 ? indent : 0;
            var spare = style.Justify && i + 1 < lines.Count ? ColumnWidth - inset - start - Width(lines[i], style.Size) : 0;
            Draw(lines[i], Left + inset + start, baseline, style.Size, spare);
            _y += style.Size * Leading;
        }
        _paragraphs.Add(string.Join(' ', pieces.Select(piece => piece.Text)));
        foreach (var piece in pieces)
        {
            if (piece.Uri is not null) _links.Add(new BookLinkGolden(piece.Text, piece.Uri, true));
            if (piece.Target is not null) _links.Add(new BookLinkGolden(piece.Text, piece.Target, false));
            if (piece.Note is not null) _chapterNotes.Add(piece.Note);
        }
    }

    public void Picture(double width, double height, int seed, string? caption = null)
    {
        if (_y + height + 40 > Bottom) Break();
        _y += 0.8 * style.Size;
        Page.Image(Left + (ColumnWidth - width) / 2, _y, width, height, 96, 64, seed);
        _pictures++;
        _y += height + 0.6 * style.Size;
        if (caption is not null)
        {
            var size = 0.9 * style.Size;
            foreach (var line in Lines([new BookPiece(caption, CorpusFont.TimesItalic)], ColumnWidth, size, 0, hyphenate: false))
            {
                Draw(line, Left + (ColumnWidth - Width(line, size)) / 2, _y + 0.75 * size, size, 0);
                _y += size * Leading;
            }
            _paragraphs.Add(caption);
        }
        _y += 0.8 * style.Size;
    }

    /// <summary>A table with one line of text per cell, first row bold; with lines or only lined up in columns.</summary>
    public void Table(IReadOnlyList<IReadOnlyList<string>> rows, bool ruled = true)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var height = 1.6 * style.Size;
        if (_y + (rows.Count + 1) * height > Bottom) Break();
        _y += 0.8 * style.Size;
        var width = ColumnWidth / rows[0].Count;
        var top = _y;
        for (var r = 0; r < rows.Count; r++)
        {
            if (ruled) Page.Line(Left, _y, Left + ColumnWidth, _y);
            for (var c = 0; c < rows[r].Count; c++)
            {
                Page.Text(rows[r][c], Left + c * width + 4, _y + 1.1 * style.Size, r == 0 ? CorpusFont.TimesBold : CorpusFont.TimesRoman, style.Size, PdfColor.Black);
                _paragraphs.Add(rows[r][c]);
            }
            _y += height;
        }
        if (ruled)
        {
            Page.Line(Left, _y, Left + ColumnWidth, _y);
            for (var c = 0; c <= rows[0].Count; c++) Page.Line(Left + c * width, top, Left + c * width, _y);
        }
        _tables.Add(new BenchTable(0, [.. rows.Select(row => (IReadOnlyList<BenchCell>)[.. row.Select(cell => new BenchCell(cell))])]));
        _y += 0.8 * style.Size;
    }

    /// <summary>A printed table of contents of the headings to come, with dots, page numbers and (when asked) links.</summary>
    public void PrintedContents(IReadOnlyList<(string Title, int Page)> entries, bool linked)
    {
        ArgumentNullException.ThrowIfNull(entries);
        foreach (var (title, page) in entries)
        {
            var number = page.ToString(CultureInfo.InvariantCulture);
            var baseline = _y + 0.75 * style.Size;
            Page.Text(title, Left, baseline, CorpusFont.TimesRoman, style.Size, PdfColor.Black);
            var right = Left + ColumnWidth - measure(number, CorpusFont.TimesRoman, style.Size);
            var x = Left + measure(title, CorpusFont.TimesRoman, style.Size) + 4;
            var dots = new string('.', Math.Max(0, (int)((right - x - 4) / measure(".", CorpusFont.TimesRoman, style.Size))));
            if (dots.Length > 0) Page.Text(dots, x, baseline, CorpusFont.TimesRoman, style.Size, PdfColor.Black);
            Page.Text(number, right, baseline, CorpusFont.TimesRoman, style.Size, PdfColor.Black);
            if (linked) _open.Add((Page, Left, _y, ColumnWidth, style.Size, title));
            _links.Add(new BookLinkGolden(title, title, false));
            _paragraphs.Add(title);
            _y += 1.4 * style.Size;
        }
    }

    public (byte[] Pdf, BenchDocument Document, BookGolden Book) Build()
    {
        EndPage();
        EndChapter();
        foreach (var (page, x, y, w, h, target) in _open)
            if (_places.TryGetValue(target, out var place)) page.Link(x, y, w, h, place.Page, place.Y - 2);
        var titles = _contents.ToDictionary(entry => entry.Title, StringComparer.Ordinal);
        // A link names the heading; with a label above it, the whole of it is what it leads to.
        var links = _links.Select(link => link.External ? link
            : link with { Target = titles.Keys.FirstOrDefault(title => title == link.Target || title.EndsWith(" " + link.Target, StringComparison.Ordinal)) ?? link.Target });
        return (Pdf.Build(), new BenchDocument { Paragraphs = [.. _paragraphs], Tables = _tables.Count == 0 ? null : [.. _tables] },
            new BookGolden([.. _contents], [.. links], _pictures, _allNotes));
    }

    // ---- Lines -------------------------------------------------------------------------------------------------------------

    private List<List<Word>> Lines(IReadOnlyList<BookPiece> pieces, double width, double size, double indent, bool hyphenate)
    {
        var words = new Queue<Word>();
        foreach (var piece in pieces)
        {
            var parts = piece.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            for (var i = 0; i < parts.Length; i++)
            {
                var note = i == parts.Length - 1 && piece.Note is not null ? ++_notes : 0;
                if (note > 0) _allNotes++;
                words.Enqueue(new Word(parts[i], piece.Font, piece, note));
            }
        }
        var lines = new List<List<Word>> { new() };
        while (words.TryDequeue(out var word))
        {
            var room = width - (lines.Count == 1 ? indent : 0);
            var line = lines[^1];
            if (line.Count == 0 || Width([.. line, word], size) <= room)
            {
                line.Add(word);
                continue;
            }
            if (hyphenate && word.Note == 0 && word.Text.Length >= 7 && word.Text.All(char.IsLetter))
                for (var at = word.Text.Length - 3; at >= 3; at--)
                {
                    var head = word with { Text = word.Text[..at] + "-" };
                    if (Width([.. line, head], size) > room) continue;
                    line.Add(head);
                    word = word with { Text = word.Text[at..] };
                    break;
                }
            lines.Add([word]);
        }
        return lines;
    }

    private double Width(IReadOnlyList<Word> line, double size) => line.Sum(word => WordWidth(word, size)) +
        line.Skip(1).Sum(word => measure(" ", word.Font, size));

    private double WordWidth(Word word, double size) => measure(word.Text, word.Font, size) +
        (word.Note > 0 ? measure(word.Note.ToString(CultureInfo.InvariantCulture), word.Font, 0.65 * size) : 0);

    private void Draw(List<Word> line, double x, double baseline, double size, double spare)
    {
        var gap = line.Count > 1 && spare > 0 ? spare / (line.Count - 1) : 0;
        for (var i = 0; i < line.Count; i++)
        {
            var word = line[i];
            var width = measure(word.Text, word.Font, size);
            Page.Text(word.Text, x, baseline, word.Font, size, PdfColor.Black);
            if (word.Note > 0)
                Page.Text(word.Note.ToString(CultureInfo.InvariantCulture), x + width, baseline - 0.35 * size, word.Font, 0.65 * size, PdfColor.Black);
            var next = i + 1 < line.Count ? gap + measure(" ", line[i + 1].Font, size) : 0;
            // The clickable area runs on over the space when the next word belongs to the same link.
            var covered = width + (i + 1 < line.Count && ReferenceEquals(line[i + 1].Piece, word.Piece) ? next : 0);
            if (word.Piece.Uri is { } uri) Page.Link(x, baseline - 0.75 * size, covered, size, uri);
            if (word.Piece.Target is { } target) _open.Add((Page, x, baseline - 0.75 * size, covered, size, target));
            x += WordWidth(word, size) + next;
        }
    }
}
