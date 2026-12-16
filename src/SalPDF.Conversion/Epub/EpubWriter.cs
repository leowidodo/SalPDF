// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;
using SalPDF.Conversion.Exact.Flow;

namespace SalPDF.Conversion.Epub;

/// <summary>
/// Writes a <see cref="Book"/> as EPUB 3 (with an NCX for readers of EPUB 2): one XHTML file per chapter, its notes at its
/// end, the pictures, a table of contents and a small style sheet that leaves fonts, colours and text size to the reader.
/// </summary>
internal sealed class EpubWriter(Book book, EpubOptions options, string language, string? cover)
{
    private readonly Dictionary<BookBlock, BookChapter> _home = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<BookNote, BookChapter> _noteHome = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string, string> _pictures = new(StringComparer.Ordinal);
    private readonly List<BookBlock> _order = [];
    private int _ids;

    public int Pictures { get; private set; }

    public int Tables { get; private set; }

    private bool RightToLeft => language is "ar" or "he" or "fa" or "ur";

    public void Write(Stream output)
    {
        foreach (var chapter in book.Chapters)
        {
            foreach (var block in chapter.Blocks)
            {
                _home[block] = chapter;
                _order.Add(block);
            }
            foreach (var note in chapter.Notes) _noteHome[note] = chapter;
        }
        // Everything that is linked to gets its name first; the chapters are written with them.
        var contents = book.Contents.Select(entry => (entry.Title, entry.Level, Href: Address(entry.Target, entry.Target == _home[entry.Target].Blocks[0]))).ToList();
        // A book of empty pages still needs a contents list.
        if (contents.Count == 0) contents.Add((options.Title, 1, book.Chapters[0].File));
        foreach (var place in book.Chapters.SelectMany(chapter => BookBuilder.Paragraphs(chapter.Blocks).Concat(chapter.Notes.SelectMany(note => note.Content)))
                     .SelectMany(paragraph => paragraph.Words).Select(word => word.Place).OfType<BookPlace>().Distinct())
            Address(place);
        var files = book.Chapters.Select((chapter, index) => (chapter.File, Content: Chapter(chapter, index))).ToList();

        using var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true, Encoding.UTF8);
        // The first file says what the zip is, uncompressed, so programs can tell without unpacking it.
        Add(zip, "mimetype", "application/epub+zip", CompressionLevel.NoCompression);
        Add(zip, "META-INF/container.xml", """
            <?xml version="1.0" encoding="UTF-8"?>
            <container version="1.0" xmlns="urn:oasis:names:tc:opendocument:xmlns:container">
              <rootfiles><rootfile full-path="OEBPS/content.opf" media-type="application/oebps-package+xml"/></rootfiles>
            </container>
            """);
        var id = "urn:uuid:" + Guid.NewGuid().ToString("D");
        Add(zip, "OEBPS/content.opf", Package(id, files.Select(file => file.File)));
        Add(zip, "OEBPS/nav.xhtml", Navigation(contents));
        Add(zip, "OEBPS/toc.ncx", Ncx(id, contents));
        Add(zip, "OEBPS/style.css", Style);
        if (cover is not null) Add(zip, "OEBPS/cover.xhtml", CoverPage());
        foreach (var (file, content) in files) Add(zip, "OEBPS/" + file, content);
        foreach (var (path, name) in _pictures.OrderBy(picture => picture.Value, StringComparer.Ordinal)) Copy(zip, path, "OEBPS/" + name);
        if (cover is not null) Copy(zip, cover, "OEBPS/" + CoverName);
    }

    private string CoverName => "images/cover" + Path.GetExtension(cover);

    private static void Add(ZipArchive zip, string name, string content, CompressionLevel level = CompressionLevel.Optimal)
    {
        using var stream = zip.CreateEntry(name, level).Open();
        stream.Write(Encoding.UTF8.GetBytes(content));
    }

    /// <summary>Pictures are compressed already.</summary>
    private static void Copy(ZipArchive zip, string path, string name)
    {
        using var source = File.OpenRead(path);
        using var stream = zip.CreateEntry(name, CompressionLevel.NoCompression).Open();
        source.CopyTo(stream);
    }

    // ---- Places ------------------------------------------------------------------------------------------------------------

    /// <summary>The address of a block, named when it is not simply the start of its file.</summary>
    private string Address(BookBlock block, bool startOfFile = false)
    {
        var file = _home[block].File;
        if (startOfFile) return file;
        block.Id ??= string.Create(CultureInfo.InvariantCulture, $"p{++_ids}");
        return file + "#" + block.Id;
    }

    private readonly Dictionary<BookPlace, string?> _places = [];

    /// <summary>The address of the first block at or below a place, or null when the book has nothing there.</summary>
    private string? Address(BookPlace place)
    {
        if (_places.TryGetValue(place, out var known)) return known;
        var target = _order.FirstOrDefault(block => block.Page == place.Page && block.Bottom >= place.Y + 2) ??
                     _order.Where(block => block.Page > place.Page).MinBy(block => block.Page) ?? _order.LastOrDefault(block => block.Page == place.Page);
        return _places[place] = target is null ? null : Address(target);
    }

    // ---- Chapters ----------------------------------------------------------------------------------------------------------

    private string Chapter(BookChapter chapter, int index)
    {
        var title = chapter.Blocks.OfType<BookParagraph>().FirstOrDefault(paragraph => paragraph.Heading > 0) is { } heading
            ? book.Text.Plain(heading) : index == 0 ? options.Title : string.Create(CultureInfo.InvariantCulture, $"{options.Title} ({index + 1})");
        var html = new StringBuilder(Head(title));
        Blocks(html, chapter.Blocks, chapter.File, cell: false);
        if (chapter.Notes.Count > 0)
        {
            html.Append("<section class=\"notes\" epub:type=\"footnotes\">\n<hr/>\n");
            foreach (var note in chapter.Notes)
            {
                html.Append(CultureInfo.InvariantCulture, $"<aside epub:type=\"footnote\" id=\"fn{note.Number}\">");
                for (var p = 0; p < note.Content.Count; p++)
                {
                    html.Append("<p>");
                    if (p == 0) html.Append(CultureInfo.InvariantCulture, $"<a href=\"#fr{note.Number}\">{note.Number}</a>. ");
                    Runs(html, book.Text.Flow(note.Content[p]), chapter.File);
                    html.Append("</p>");
                }
                html.Append("</aside>\n");
            }
            html.Append("</section>\n");
        }
        // A file must hold something.
        if (chapter.Blocks.Count == 0) html.Append("<p></p>\n");
        return html.Append("</body>\n</html>\n").ToString();
    }

    private string Head(string title) => $"""
        <?xml version="1.0" encoding="UTF-8"?>
        <!DOCTYPE html>
        <html xmlns="http://www.w3.org/1999/xhtml" xmlns:epub="http://www.idpf.org/2007/ops" lang="{Escape(language)}" xml:lang="{Escape(language)}"{(RightToLeft ? " dir=\"rtl\"" : "")}>
        <head>
        <meta charset="UTF-8"/>
        <title>{Escape(title)}</title>
        <link rel="stylesheet" type="text/css" href="style.css"/>
        </head>
        <body>

        """.ReplaceLineEndings("\n");

    private void Blocks(StringBuilder html, List<BookBlock> blocks, string file, bool cell)
    {
        for (var i = 0; i < blocks.Count; i++)
            switch (blocks[i])
            {
                case BookParagraph paragraph:
                    var items = cell ? 0 : List(html, blocks, i, file);
                    if (items > 0) i += items - 1;
                    else Paragraph(html, paragraph, file, cell);
                    break;
                case BookPicture picture:
                    Picture(html, picture, file);
                    break;
                case BookRule rule:
                    html.Append("<hr").Append(Name(rule)).Append("/>\n");
                    break;
                case BookTable table:
                    Table(html, table, file);
                    break;
                case BookBox box when box.Content.Count > 0:
                    html.Append("<div class=\"box\"").Append(Name(box)).Append(">\n");
                    Blocks(html, box.Content, file, cell: false);
                    html.Append("</div>\n");
                    break;
            }
    }

    private static string Name(BookBlock block) => block.Id is null ? "" : $" id=\"{block.Id}\"";

    private void Paragraph(StringBuilder html, BookParagraph paragraph, string file, bool cell)
    {
        if (paragraph.Heading > 0 && !cell)
        {
            html.Append(CultureInfo.InvariantCulture, $"<h{paragraph.Heading}{Name(paragraph)}{Class(paragraph.Alignment == FlowAlignment.Center ? "c" : "")}>");
            Runs(html, book.Text.Flow(paragraph, plain: true), file);
            html.Append(CultureInfo.InvariantCulture, $"</h{paragraph.Heading}>\n");
            return;
        }
        var classes = new List<string>();
        if (paragraph.Contents) classes.Add("toc");
        var column = Math.Max(1, paragraph.ColumnRight - paragraph.ColumnLeft);
        if (paragraph.Alignment == FlowAlignment.Center && !paragraph.Contents) classes.Add("c");
        // Text that happens to end at the edge is not set to the right.
        else if (paragraph.Alignment == FlowAlignment.Right && !cell && paragraph.FirstLeft - paragraph.ColumnLeft > 0.3 * column) classes.Add("r");
        else if (!cell)
        {
            var size = Math.Max(1, paragraph.FontSize);
            if (paragraph.Lines.Count > 1 && paragraph.FirstLeft > paragraph.BodyLeft + 0.5 * size) classes.Add("i");
            var inset = ((paragraph.Lines.Count > 1 ? Math.Min(paragraph.BodyLeft, paragraph.FirstLeft) : paragraph.FirstLeft) - paragraph.ColumnLeft) / size;
            // One line starting further in is an indented paragraph that happens to be short, up to a few letters.
            if (paragraph.Lines.Count == 1 && !paragraph.Contents && inset is > 0.5 and <= 3) classes.Add("i");
            else if (inset >= 1) classes.Add(inset < 2.5 ? "in1" : inset < 5 ? "in2" : "in3");
        }
        if (!cell && paragraph.SpaceBefore >= 0.35 * paragraph.FontSize) classes.Add("g");
        html.Append("<p").Append(Name(paragraph)).Append(Class(string.Join(' ', classes))).Append('>');
        Runs(html, book.Text.Flow(paragraph), file);
        html.Append("</p>\n");
    }

    private static string Class(string names) => names.Length == 0 ? "" : $" class=\"{names}\"";

    // ---- Lists ---------------------------------------------------------------------------------------------------------------

    private sealed record ListPlan(MarkerKind Kind, int Value, List<(BookParagraph Paragraph, ListPlan? Nested)> Items, int Blocks);

    /// <summary>Writes the list that starts at <paramref name="start"/> and returns how many blocks it took; 0 when there is none.</summary>
    private int List(StringBuilder html, List<BookBlock> blocks, int start, string file)
    {
        if (PlanList(blocks, start) is not { } plan) return 0;
        WriteList(html, plan, file);
        return plan.Blocks;
    }

    /// <summary>The items of a list, with a list further in as part of the item before it. Numbers must count up from one
    /// item to the next: a single "1." or "2026." is text.</summary>
    private static ListPlan? PlanList(List<BookBlock> blocks, int start)
    {
        var first = (BookParagraph)blocks[start];
        var (kind, value) = BookLists.Marker(first);
        if (kind == MarkerKind.None) return null;
        // "i." before "ii." is a Roman number, after "h." a letter.
        if (kind == MarkerKind.Letter && value == 9 && blocks.Skip(start + 1).OfType<BookParagraph>().FirstOrDefault() is { } second &&
            BookLists.Marker(second) == (MarkerKind.Roman, 2)) (kind, value) = (MarkerKind.Roman, 1);
        var items = new List<(BookParagraph Paragraph, ListPlan? Nested)>();
        var end = start;
        while (end < blocks.Count && blocks[end] is BookParagraph paragraph)
        {
            var (nextKind, next) = BookLists.Marker(paragraph);
            if (nextKind == MarkerKind.None) break;
            if (items.Count > 0 && paragraph.Page == items[^1].Paragraph.Page && paragraph.FirstLeft > first.FirstLeft + 6)
            {
                if (items[^1].Nested is not null || PlanList(blocks, end) is not { } nested) break;
                items[^1] = (items[^1].Paragraph, nested);
                end += nested.Blocks;
                continue;
            }
            if (kind == MarkerKind.Roman && nextKind == MarkerKind.Letter && PageFurniture.Roman(((char)('a' + next - 1)).ToString()) is { } roman)
                (nextKind, next) = (MarkerKind.Roman, roman);
            if (nextKind != kind || kind != MarkerKind.Bullet && next != value + items.Count ||
                paragraph.Page == first.Page && paragraph.FirstLeft < first.FirstLeft - 6) break;
            items.Add((paragraph, null));
            end++;
        }
        return kind != MarkerKind.Bullet && items.Count < 2 ? null : new ListPlan(kind, value, items, end - start);
    }

    private void WriteList(StringBuilder html, ListPlan plan, string file)
    {
        var tag = plan.Kind == MarkerKind.Bullet ? "ul" : "ol";
        html.Append('<').Append(tag);
        if (plan.Kind is MarkerKind.Letter or MarkerKind.Roman) html.Append(plan.Kind == MarkerKind.Letter ? " type=\"a\"" : " type=\"i\"");
        if (plan.Kind != MarkerKind.Bullet && plan.Value != 1) html.Append(CultureInfo.InvariantCulture, $" start=\"{plan.Value}\"");
        html.Append(">\n");
        foreach (var (paragraph, nested) in plan.Items)
        {
            html.Append("<li").Append(Name(paragraph)).Append('>');
            Runs(html, book.Text.Flow(paragraph, skip: 1), file);
            if (nested is not null)
            {
                html.Append('\n');
                WriteList(html, nested, file);
            }
            html.Append("</li>\n");
        }
        html.Append("</").Append(tag).Append(">\n");
    }

    // ---- Pictures and tables ----------------------------------------------------------------------------------------------------

    private void Picture(StringBuilder html, BookPicture picture, string file)
    {
        if (!_pictures.TryGetValue(picture.File, out var name))
            _pictures[picture.File] = name = string.Create(CultureInfo.InvariantCulture, $"images/picture-{_pictures.Count + 1:000}{Path.GetExtension(picture.File)}");
        Pictures++;
        var alt = picture.Text.Length > 0 ? picture.Text.Length > 500 ? picture.Text[..500] + "…" : picture.Text
            : picture.Caption is { } titled ? book.Text.Plain(titled) : "";
        html.Append(CultureInfo.InvariantCulture,
            $"<figure{Name(picture)}><img src=\"{name}\" alt=\"{Escape(alt)}\" style=\"width:{Math.Clamp(Math.Round(picture.Share * 100), 2, 100)}%\"/>");
        if (picture.Caption is { } caption)
        {
            html.Append("<figcaption").Append(Name(caption)).Append('>');
            Runs(html, book.Text.Flow(caption), file);
            html.Append("</figcaption>");
        }
        html.Append("</figure>\n");
    }

    private void Table(StringBuilder html, BookTable table, string file)
    {
        Tables++;
        html.Append("<table").Append(Name(table)).Append(Class(table.Ruled ? "ruled" : "")).Append(">\n");
        for (var row = 0; row < table.Rows; row++)
        {
            html.Append("<tr>");
            foreach (var cell in table.Cells.Where(cell => cell.Row == row).OrderBy(cell => cell.Column))
            {
                var tag = cell.Header ? "th" : "td";
                html.Append('<').Append(tag);
                if (cell.ColumnSpan > 1) html.Append(CultureInfo.InvariantCulture, $" colspan=\"{cell.ColumnSpan}\"");
                if (cell.RowSpan > 1) html.Append(CultureInfo.InvariantCulture, $" rowspan=\"{cell.RowSpan}\"");
                if (cell.Content is [BookParagraph only])
                {
                    html.Append(Class(only.Alignment switch { FlowAlignment.Right => "r", FlowAlignment.Center => "c", _ => "" })).Append('>');
                    Runs(html, book.Text.Flow(only, plain: cell.Header), file);
                }
                else
                {
                    html.Append('>');
                    Blocks(html, cell.Content, file, cell: true);
                }
                html.Append("</").Append(tag).Append('>');
            }
            html.Append("</tr>\n");
        }
        html.Append("</table>\n");
    }

    // ---- Text ----------------------------------------------------------------------------------------------------------------------

    private void Runs(StringBuilder html, List<Inline> runs, string file)
    {
        string? open = null;
        foreach (var run in runs)
        {
            var href = run.Note is null ? Link(run, file) : null;
            if (open is not null && href != open)
            {
                html.Append("</a>");
                open = null;
            }
            if (run.Break)
            {
                html.Append("<br/>");
                continue;
            }
            if (run.Note is { } note)
            {
                var home = _noteHome.TryGetValue(note, out var chapter) && chapter.File != file ? chapter.File : "";
                html.Append("<sup><a epub:type=\"noteref\"");
                if (note.References++ == 0) html.Append(CultureInfo.InvariantCulture, $" id=\"fr{note.Number}\"");
                html.Append(CultureInfo.InvariantCulture, $" href=\"{home}#fn{note.Number}\">{note.Number}</a></sup>");
                continue;
            }
            if (href is not null && open is null)
            {
                html.Append("<a href=\"").Append(Escape(href)).Append("\">");
                open = href;
            }
            var blank = string.IsNullOrWhiteSpace(run.Text);
            if (run.Bold && !blank) html.Append("<b>");
            if (run.Italic && !blank) html.Append("<i>");
            if (run.Script != 0) html.Append(run.Script > 0 ? "<sup>" : "<sub>");
            html.Append(Escape(run.Text));
            if (run.Script != 0) html.Append(run.Script > 0 ? "</sup>" : "</sub>");
            if (run.Italic && !blank) html.Append("</i>");
            if (run.Bold && !blank) html.Append("</b>");
        }
        if (open is not null) html.Append("</a>");
    }

    private string? Link(Inline run, string file)
    {
        if (run.Uri is not null) return run.Uri;
        if (run.Place is not { } place || Address(place) is not { } address) return null;
        return address.StartsWith(file + "#", StringComparison.Ordinal) ? address[file.Length..] : address;
    }

    private static string Escape(string text)
    {
        var builder = new StringBuilder(text.Length + 8);
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                builder.Append(c).Append(text[++i]);
                continue;
            }
            switch (c)
            {
                case '&': builder.Append("&amp;"); break;
                case '<': builder.Append("&lt;"); break;
                case '>': builder.Append("&gt;"); break;
                case '"': builder.Append("&quot;"); break;
                case '­': break;
                default:
                    if (XmlConvert.IsXmlChar(c)) builder.Append(c);
                    break;
            }
        }
        return builder.ToString();
    }

    // ---- Package ------------------------------------------------------------------------------------------------------------------

    private string Package(string id, IEnumerable<string> files)
    {
        var chapters = files.ToList();
        var opf = new StringBuilder();
        opf.Append("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n")
            .Append(CultureInfo.InvariantCulture, $"<package xmlns=\"http://www.idpf.org/2007/opf\" version=\"3.0\" unique-identifier=\"id\" xml:lang=\"{Escape(language)}\">\n")
            .Append("<metadata xmlns:dc=\"http://purl.org/dc/elements/1.1/\">\n")
            .Append(CultureInfo.InvariantCulture, $"<dc:identifier id=\"id\">{id}</dc:identifier>\n<dc:title>{Escape(options.Title)}</dc:title>\n<dc:language>{Escape(language)}</dc:language>\n");
        if (!string.IsNullOrWhiteSpace(options.Author)) opf.Append(CultureInfo.InvariantCulture, $"<dc:creator>{Escape(options.Author.Trim())}</dc:creator>\n");
        opf.Append(CultureInfo.InvariantCulture, $"<meta property=\"dcterms:modified\">{DateTime.UtcNow:yyyy-MM-dd'T'HH:mm:ss'Z'}</meta>\n");
        if (cover is not null) opf.Append("<meta name=\"cover\" content=\"cover-image\"/>\n");
        opf.Append("</metadata>\n<manifest>\n")
            .Append("<item id=\"nav\" href=\"nav.xhtml\" media-type=\"application/xhtml+xml\" properties=\"nav\"/>\n")
            .Append("<item id=\"ncx\" href=\"toc.ncx\" media-type=\"application/x-dtbncx+xml\"/>\n")
            .Append("<item id=\"style\" href=\"style.css\" media-type=\"text/css\"/>\n");
        if (cover is not null)
            opf.Append("<item id=\"cover\" href=\"cover.xhtml\" media-type=\"application/xhtml+xml\"/>\n")
                .Append(CultureInfo.InvariantCulture, $"<item id=\"cover-image\" href=\"{CoverName}\" media-type=\"{MediaType(CoverName)}\" properties=\"cover-image\"/>\n");
        for (var i = 0; i < chapters.Count; i++)
            opf.Append(CultureInfo.InvariantCulture, $"<item id=\"c{i + 1}\" href=\"{chapters[i]}\" media-type=\"application/xhtml+xml\"/>\n");
        var number = 0;
        foreach (var name in _pictures.Values.Order(StringComparer.Ordinal))
            opf.Append(CultureInfo.InvariantCulture, $"<item id=\"i{++number}\" href=\"{name}\" media-type=\"{MediaType(name)}\"/>\n");
        opf.Append(CultureInfo.InvariantCulture, $"</manifest>\n<spine toc=\"ncx\"{(RightToLeft ? " page-progression-direction=\"rtl\"" : "")}>\n");
        if (cover is not null) opf.Append("<itemref idref=\"cover\"/>\n");
        for (var i = 0; i < chapters.Count; i++) opf.Append(CultureInfo.InvariantCulture, $"<itemref idref=\"c{i + 1}\"/>\n");
        return opf.Append("</spine>\n</package>\n").ToString();
    }

    private static string MediaType(string name) => name.EndsWith(".jpg", StringComparison.Ordinal) ? "image/jpeg" : "image/png";

    private string CoverPage() => Head(options.Title) +
        $"<div class=\"cover\"><img src=\"{CoverName}\" alt=\"{Escape(options.Title)}\"/></div>\n</body>\n</html>\n";

    private string Navigation(IReadOnlyList<(string Title, int Level, string Href)> contents)
    {
        var html = new StringBuilder(Head(options.Title));
        html.Append("<nav epub:type=\"toc\" id=\"toc\">\n<h1>").Append(Escape(options.Title)).Append("</h1>\n");
        Tree(contents, () => html.Append("<ol>\n"), () => html.Append("</ol>\n"),
            entry => html.Append(CultureInfo.InvariantCulture, $"<li><a href=\"{entry.Href}\">{Escape(Short(entry.Title))}</a>"), () => html.Append("</li>\n"));
        return html.Append("</nav>\n</body>\n</html>\n").ToString();
    }

    private string Ncx(string id, IReadOnlyList<(string Title, int Level, string Href)> contents)
    {
        var xml = new StringBuilder();
        xml.Append("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n")
            .Append(CultureInfo.InvariantCulture, $"<ncx xmlns=\"http://www.daisy.org/z3986/2005/ncx/\" version=\"2005-1\" xml:lang=\"{Escape(language)}\">\n")
            .Append(CultureInfo.InvariantCulture, $"<head><meta name=\"dtb:uid\" content=\"{id}\"/><meta name=\"dtb:depth\" content=\"3\"/>")
            .Append("<meta name=\"dtb:totalPageCount\" content=\"0\"/><meta name=\"dtb:maxPageNumber\" content=\"0\"/></head>\n")
            .Append("<docTitle><text>").Append(Escape(options.Title)).Append("</text></docTitle>\n<navMap>\n");
        var number = 0;
        Tree(contents, () => { }, () => { }, entry => xml.Append(CultureInfo.InvariantCulture,
            $"<navPoint id=\"n{++number}\"><navLabel><text>{Escape(Short(entry.Title))}</text></navLabel><content src=\"{entry.Href}\"/>"), () => xml.Append("</navPoint>\n"));
        return xml.Append("</navMap>\n</ncx>\n").ToString();
    }

    private static string Short(string title) => string.Join(' ', title.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>Walks a list with levels as a tree; a level that is skipped (1 → 3) counts as one step down.</summary>
    private static void Tree<T>(IReadOnlyList<(string Title, int Level, T Href)> entries, Action open, Action close,
        Action<(string Title, int Level, T Href)> start, Action end)
    {
        var levels = new Stack<int>();
        foreach (var entry in entries)
        {
            if (levels.Count == 0 || entry.Level > levels.Peek())
            {
                open();
                levels.Push(entry.Level);
            }
            else
            {
                end();
                while (levels.Count > 1 && entry.Level < levels.Peek())
                {
                    levels.Pop();
                    if (levels.Peek() < entry.Level)
                    {
                        // Between two known levels: it stays with the deeper list.
                        levels.Push(entry.Level);
                        break;
                    }
                    close();
                    end();
                }
                if (entry.Level < levels.Peek())
                {
                    levels.Pop();
                    levels.Push(entry.Level);
                }
            }
            start(entry);
        }
        while (levels.Count > 0)
        {
            end();
            close();
            levels.Pop();
        }
    }

    private const string Style = """
        p { margin: 0; }
        p.g { margin-top: 0.8em; }
        p.i { text-indent: 1.4em; }
        p.c, h1.c, h2.c, h3.c, h4.c, h5.c, h6.c { text-align: center; }
        p.r { text-align: right; }
        p.in1 { margin-left: 1.5em; }
        p.in2 { margin-left: 3em; }
        p.in3 { margin-left: 4.5em; }
        p.toc { margin-top: 0.3em; }
        h1, h2, h3, h4, h5, h6 { line-height: 1.25; margin: 1.4em 0 0.6em; page-break-after: avoid; break-after: avoid; }
        h1 { font-size: 1.6em; }
        h2 { font-size: 1.4em; }
        h3 { font-size: 1.2em; }
        h4, h5, h6 { font-size: 1.05em; }
        ul, ol { margin: 0.6em 0; padding-left: 1.8em; }
        li { margin: 0.2em 0; }
        figure { margin: 1em 0; text-align: center; page-break-inside: avoid; break-inside: avoid; }
        figure img { max-width: 100%; height: auto; }
        figcaption { font-size: 0.9em; margin-top: 0.4em; }
        table { border-collapse: collapse; margin: 1em 0; font-size: 0.9em; }
        th, td { padding: 0.25em 0.6em; vertical-align: top; text-align: left; }
        table.ruled th, table.ruled td { border: 1px solid #888; }
        td.r, th.r { text-align: right; }
        td.c, th.c { text-align: center; }
        div.box { border: 1px solid #888; padding: 0.5em 0.8em; margin: 1em 0; }
        hr { border: none; border-top: 1px solid #888; margin: 1em 0; }
        sup, sub { font-size: 0.75em; line-height: 0; }
        section.notes { margin-top: 2em; font-size: 0.9em; }
        section.notes hr { width: 30%; margin-left: 0; }
        aside { margin: 0.4em 0; }
        div.cover { text-align: center; }
        div.cover img { max-width: 100%; max-height: 100%; }
        """;
}
