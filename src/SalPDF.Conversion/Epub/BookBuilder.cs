// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using SalPDF.Conversion.Exact.Flow;

namespace SalPDF.Conversion.Epub;

/// <summary>
/// Makes one running book of the pages:
/// <list type="number">
/// <item>headers, footers and page numbers go (<see cref="PageFurniture"/>);</item>
/// <item>lines of a printed table of contents (<see cref="ContentsRows"/>) lead to their heading;</item>
/// <item>small text at the foot of a page whose number is raised in the text above becomes a note;</item>
/// <item>headings come from the PDF's bookmarks, else from the size and weight of the letters;</item>
/// <item>a paragraph that runs on in the next column or on the next page is made whole, past a picture between them;</item>
/// <item>lines whose pieces stand in the same columns become a table (<see cref="BookTables"/>);</item>
/// <item>chapters start at the bookmarks or headings of the highest level that has more than one.</item>
/// </list>
/// </summary>
internal static partial class BookBuilder
{
    /// <summary>A chapter without headings is cut into files of about this many characters, so readers stay quick.</summary>
    private const int LongChapter = 150_000;

    public static Book Build(IReadOnlyList<BookPage> pages, IReadOnlyList<BookOutlineEntry> outline, string title)
    {
        ArgumentNullException.ThrowIfNull(pages);
        ArgumentNullException.ThrowIfNull(outline);
        PageFurniture.Remove(pages);
        foreach (var page in pages)
            if (page.Blocks.OfType<BookParagraph>().FirstOrDefault() is { } first) (first.SpaceBefore, first.OnTop) = (0, true);

        var body = BodySize(pages);
        foreach (var page in pages) JoinLines(page.Blocks);
        var text = new BookText();
        foreach (var paragraph in pages.SelectMany(page => Paragraphs(page.Blocks))) text.Learn(paragraph);

        foreach (var page in pages)
        {
            SplitContentsLines(page);
            BookNotes.Find(page, body);
            TrimRules(page);
        }
        var entries = FindHeadings(pages, outline, body, text);
        var blocks = Join(pages, body);
        foreach (var page in pages) page.Blocks.Clear();
        blocks = BookTables.Gather(blocks);
        BookTables.JoinPages(blocks, text);
        for (var i = blocks.Count - 1; i > 0; i--)
            if (blocks[i] is BookRule && blocks[i - 1] is BookRule) blocks.RemoveAt(i);
        AttachCaptions(blocks);

        // Blocks that were joined or gathered into others are no places of their own any more.
        var standing = blocks.ToHashSet<BookBlock>(ReferenceEqualityComparer.Instance);
        entries = [.. entries.Where(entry => standing.Contains(entry.Target))];
        LinkContentsLines(blocks, entries, text);
        return Divide(blocks, entries, text, title);
    }

    internal static IEnumerable<BookParagraph> Paragraphs(IEnumerable<BookBlock> blocks) => blocks.SelectMany(block => block switch
    {
        BookParagraph paragraph => [paragraph],
        BookTable table => table.Cells.SelectMany(cell => Paragraphs(cell.Content)),
        BookBox box => Paragraphs(box.Content),
        BookPicture { Caption: { } caption } => [caption],
        _ => (IEnumerable<BookParagraph>)[],
    });

    /// <summary>The size most of the text is set in.</summary>
    private static double BodySize(IReadOnlyList<BookPage> pages) => pages.SelectMany(page => Paragraphs(page.Blocks)).SelectMany(paragraph => paragraph.Lines)
        .GroupBy(line => Math.Round(line.FontSize * 2) / 2)
        .OrderByDescending(group => group.Sum(line => line.Words.Sum(word => word.Text.Length)))
        .Select(group => group.Key).FirstOrDefault(10);

    /// <summary>Lines above the first and below the last block of a page only separated what is gone now.</summary>
    private static void TrimRules(BookPage page)
    {
        while (page.Blocks.Count > 0 && page.Blocks[0] is BookRule) page.Blocks.RemoveAt(0);
        while (page.Blocks.Count > 0 && page.Blocks[^1] is BookRule) page.Blocks.RemoveAt(page.Blocks.Count - 1);
    }

    // ---- Printed table of contents ---------------------------------------------------------------------------------------

    /// <summary>Every line of a printed table of contents is a paragraph of its own; a title on two lines stays one.</summary>
    private static void SplitContentsLines(BookPage page)
    {
        for (var i = 0; i < page.Blocks.Count; i++)
        {
            if (page.Blocks[i] is not BookParagraph paragraph || !paragraph.Lines.Any(line => line.EndsEntry)) continue;
            var lines = new List<BookLine>();
            // The first line of a title that the page has on two.
            if (i > 0 && page.Blocks[i - 1] is BookParagraph { Lines: [{ EndsEntry: false } start], Contents: false } before && i > 1 &&
                page.Blocks[i - 2] is BookParagraph { Contents: true } && paragraph.Top - before.Bottom < 0.8 * start.FontSize &&
                start.FontSize - paragraph.FontSize < 0.5)
            {
                lines.Add(start);
                page.Blocks.RemoveAt(--i);
            }
            var parts = new List<BookBlock>();
            for (var l = 0; l < paragraph.Lines.Count; l++)
            {
                lines.Add(paragraph.Lines[l]);
                if (!paragraph.Lines[l].EndsEntry && l + 1 < paragraph.Lines.Count) continue;
                parts.Add(new BookParagraph(lines)
                {
                    Page = paragraph.Page, Top = lines[0].Middle - 0.5 * lines[0].FontSize, Bottom = lines[^1].Middle + 0.5 * lines[^1].FontSize,
                    ColumnLeft = paragraph.ColumnLeft, ColumnRight = paragraph.ColumnRight, FirstLeft = lines[0].Left, BodyLeft = lines[^1].Left,
                    SpaceBefore = parts.Count == 0 ? paragraph.SpaceBefore : 0, Contents = lines[^1].EndsEntry,
                });
                lines = [];
            }
            page.Blocks.RemoveAt(i);
            page.Blocks.InsertRange(i, parts);
            i += parts.Count - 1;
        }
    }

    /// <summary>A contents line without a link of its own leads to the heading it names.</summary>
    private static void LinkContentsLines(IEnumerable<BookBlock> blocks, IReadOnlyList<BookEntry> entries, BookText text)
    {
        var headings = new Dictionary<string, BookBlock>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            headings.TryAdd(Key(entry.Title), entry.Target);
            if (entry.Target is BookParagraph paragraph) headings.TryAdd(Key(text.Plain(paragraph)), entry.Target);
        }
        foreach (var line in blocks.OfType<BookParagraph>().Where(paragraph => paragraph.Contents))
        {
            if (line.Words.Any(word => word.Place is not null || word.Uri is not null)) continue;
            if (!headings.TryGetValue(Key(text.Plain(line)), out var target)) continue;
            foreach (var word in line.Words) word.Place = new BookPlace(target.Page, target.Top);
        }
    }

    /// <summary>Letters and digits only, to compare titles written with different spaces, dots and capitals.</summary>
    internal static string Key(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var c in text.Normalize(NormalizationForm.FormKC))
            if (char.IsLetterOrDigit(c)) builder.Append(char.ToLowerInvariant(c));
        return builder.ToString();
    }

    // ---- Headings ----------------------------------------------------------------------------------------------------------

    private static List<BookEntry> FindHeadings(IReadOnlyList<BookPage> pages, IReadOnlyList<BookOutlineEntry> outline, double body, BookText text)
    {
        var entries = new List<BookEntry>();
        var sizes = new Dictionary<double, int>();
        var top = outline.Count == 0 ? 0 : outline.Min(entry => entry.Level);
        foreach (var entry in outline)
        {
            var page = pages.FirstOrDefault(page => page.Index == entry.Place.Page);
            if (page is null) continue;
            var level = Math.Clamp(entry.Level - top + 1, 1, 6);
            if (FindTitle(page, entry, text) is { } heading)
            {
                if (heading.Heading == 0) heading.Heading = level;
                sizes.TryAdd(Math.Round(heading.FontSize), heading.Heading);
                entries.Add(new BookEntry(entry.Title, level, heading));
                continue;
            }
            // No such text (a title that is a picture): the first thing at or below the place it leads to.
            var target = page.Blocks.FirstOrDefault(block => block.Bottom >= entry.Place.Y + 2) ??
                         pages.Where(other => other.Index > page.Index).SelectMany(other => other.Blocks).FirstOrDefault() ?? page.Blocks.LastOrDefault();
            if (target is not null) entries.Add(new BookEntry(entry.Title, level, target));
        }

        // Titles by their look: larger than the text, or bold on a line of their own.
        var candidates = pages.SelectMany(page => page.Blocks).OfType<BookParagraph>()
            .Where(paragraph => paragraph.Heading == 0 && LooksLikeHeading(paragraph, body, text)).ToList();
        // The sizes OCR gives vary from line to line: only clearly larger titles that read like one count.
        var recognized = pages.Where(page => page.Recognized).Select(page => page.Index).ToHashSet();
        candidates.RemoveAll(paragraph => recognized.Contains(paragraph.Page) && (paragraph.FontSize < 1.3 * body || !ReadsLikeTitle(text.Plain(paragraph))));
        if (entries.Count > 0)
        {
            var deepest = entries.Max(entry => entry.Level);
            var first = entries.Min(entry => (entry.Target.Page, entry.Target.Top));
            // What stands before the first bookmark is a title page: names and dates are set large too.
            candidates.RemoveAll(paragraph => (paragraph.Page, paragraph.Top).CompareTo(first) < 0 && paragraph.FontSize < 1.5 * body);
            foreach (var paragraph in candidates)
                paragraph.Heading = sizes.TryGetValue(Math.Round(paragraph.FontSize), out var level) ? level : Math.Min(6, deepest + 1);
            return entries;
        }
        // On a title page the names and the date are set large as well: a look that occurs on the first page only, next to a
        // larger one, makes no heading.
        if (pages.Count > 2 && candidates.Count > 0)
        {
            var later = candidates.Where(paragraph => paragraph.Page > pages[0].Index).Select(Look).ToHashSet();
            var largest = candidates.Where(paragraph => paragraph.Page == pages[0].Index).Select(paragraph => paragraph.FontSize).DefaultIfEmpty(0).Max();
            candidates.RemoveAll(paragraph => paragraph.Page == pages[0].Index && !later.Contains(Look(paragraph)) && paragraph.FontSize < largest - 0.5 &&
                !ChapterWord().IsMatch(paragraph.Plain));
        }
        var ranks = candidates.Where(paragraph => paragraph.FontSize >= 1.12 * body).Select(paragraph => Math.Round(paragraph.FontSize))
            .Distinct().OrderDescending().Take(4).ToList();
        foreach (var paragraph in candidates)
        {
            var rank = ranks.IndexOf(Math.Round(paragraph.FontSize));
            paragraph.Heading = rank >= 0 ? rank + 1 : paragraph.FontSize >= 1.12 * body ? 5 : Math.Min(6, ranks.Count + 1);
        }
        foreach (var page in pages) MergeTitles(page);
        foreach (var heading in pages.SelectMany(page => page.Blocks).OfType<BookParagraph>().Where(paragraph => paragraph.Heading > 0))
            entries.Add(new BookEntry(text.Plain(heading), heading.Heading, heading));
        return entries;
    }

    private static bool ReadsLikeTitle(string text) => !char.IsLower(text[0]) && text.Count(char.IsLetterOrDigit) >= 4 &&
        text.Count(c => char.IsLetterOrDigit(c) || c == ' ') >= 0.85 * text.Length;

    private static (double Size, bool Bold) Look(BookParagraph paragraph) => (Math.Round(paragraph.FontSize), paragraph.Bold);

    private static bool LooksLikeHeading(BookParagraph paragraph, double body, BookText text)
    {
        if (paragraph.Contents || paragraph.Lines.Count > 4) return false;
        // A gap is fine behind the number of a section only.
        if (paragraph.Lines.Any(line => line.Fragments.Count > 2 || line.Fragments.Count == 2 &&
            !(line.Fragments[0].Count == 1 && SectionNumber().IsMatch(line.Fragments[0][0].Text)))) return false;
        var content = text.Plain(paragraph);
        var letters = content.Count(char.IsLetter);
        var words = content.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
        if (letters < 2 || words > 22 || content.Length > 160 || IsCaption(content) || content.Contains("://", StringComparison.Ordinal) ||
            content.StartsWith("www.", StringComparison.OrdinalIgnoreCase)) return false;
        if (ChapterWord().IsMatch(content) && paragraph.FontSize >= 0.95 * body && words <= 12 && content[^1] is not ('.' or ',' or ';')) return true;
        if (content.Count(char.IsDigit) > Math.Max(6, letters / 2)) return false;
        if (paragraph.FontSize >= 1.12 * body) return true;
        return paragraph.Bold && paragraph.Lines.Count <= 2 && words <= 14 && paragraph.FontSize >= 0.95 * body && letters >= 4 &&
               content[^1] is not ('.' or ',' or ';' or ':') && paragraph.Alignment != FlowAlignment.Right &&
               (paragraph.SpaceBefore >= 0.3 * paragraph.FontSize || paragraph.OnTop);
    }

    [GeneratedRegex(@"^([A-Z]|[IVXLC]+|\d{1,3})([.)]?|(\.\d{1,3})+\.?)$", RegexOptions.CultureInvariant)]
    private static partial Regex SectionNumber();

    /// <summary>"Chapter 1", "BAB II", "Part Three" at the start of a short line.</summary>
    [GeneratedRegex(@"^(chapter|part|book|appendix|annex|annexe|anexo|bab|bagian|lampiran|cap[ií]tulo|parte|chapitre|kapitel|teil|глава|часть|الفصل|第)\s*(\d+|[ivxlc]+\b|[A-Z]\b|one|two|three|four|five|six|seven|eight|nine|ten|satu|dua|tiga|empat|lima|[一二三四五六七八九十百]+)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ChapterWord();

    /// <summary>"Chapter 1" and the title under it are one heading on two lines.</summary>
    private static void MergeTitles(BookPage page)
    {
        for (var i = 0; i + 1 < page.Blocks.Count; i++)
        {
            if (page.Blocks[i] is not BookParagraph { Heading: > 0 } label || page.Blocks[i + 1] is not BookParagraph { Heading: > 0 } name) continue;
            // A title on several lines that the page analysis kept apart (centred lines).
            if (Look(label) == Look(name) && name.Lines[0].Middle - label.Lines[^1].Middle is > 0 and var step && step <= 1.6 * label.FontSize &&
                label.Alignment == name.Alignment && label.Lines.Count + name.Lines.Count <= 5 &&
                (label.Alignment == FlowAlignment.Center || label.Lines[^1].Right > label.ColumnRight - 0.25 * (label.ColumnRight - label.ColumnLeft)))
            {
                label.Lines.AddRange(name.Lines);
                label.Bottom = name.Bottom;
                page.Blocks.RemoveAt(i + 1);
                i--;
                continue;
            }
            if (label.Lines.Count > 1) continue;
            if (label.Words.Count() > 3 || !ChapterWord().IsMatch(label.Plain) || ChapterWord().IsMatch(name.Plain)) continue;
            label.Heading = Math.Min(label.Heading, name.Heading);
            Append(label, name);
            page.Blocks.RemoveAt(i + 1);
        }
    }

    private static void Append(BookParagraph heading, BookParagraph next)
    {
        next.Lines[0].Break = true;
        heading.Lines.AddRange(next.Lines);
        heading.Bottom = next.Bottom;
    }

    /// <summary>The heading a bookmark names: one to three paragraphs of its page that together read as its title, the
    /// nearest to where it leads. Several become one.</summary>
    private static BookParagraph? FindTitle(BookPage page, BookOutlineEntry entry, BookText text)
    {
        var wanted = Key(entry.Title);
        if (wanted.Length == 0) return null;
        (int At, int Count, double Distance)? best = null;
        for (var i = 0; i < page.Blocks.Count; i++)
        {
            var key = "";
            for (var count = 1; count <= 3 && i + count <= page.Blocks.Count; count++)
            {
                if (page.Blocks[i + count - 1] is not BookParagraph { Contents: false, Lines.Count: <= 5 } part) break;
                key += Key(text.Plain(part));
                if (key.Length > wanted.Length + 12) break;
                // The bookmark may leave out the number, or have one the page shows elsewhere.
                var same = key == wanted || key.Length >= 4 && wanted.Length >= 4 &&
                    (key.EndsWith(wanted, StringComparison.Ordinal) ||
                     wanted.EndsWith(key, StringComparison.Ordinal) && wanted.Length - key.Length <= 12 && key.Length >= 0.5 * wanted.Length);
                if (!same) continue;
                var distance = Math.Abs(page.Blocks[i].Top - entry.Place.Y) + (key == wanted ? 0 : 40) + (part.Heading > 0 ? 200 : 0);
                if (best is null || distance < best.Value.Distance) best = (i, count, distance);
            }
        }
        if (best is not { } found) return null;
        var heading = (BookParagraph)page.Blocks[found.At];
        for (var n = 1; n < found.Count; n++)
        {
            Append(heading, (BookParagraph)page.Blocks[found.At + 1]);
            page.Blocks.RemoveAt(found.At + 1);
        }
        return heading;
    }

    // ---- Lines the page analysis kept apart ---------------------------------------------------------------------------------

    /// <summary>The page analysis starts a new paragraph after a short line; when the sentence goes on in the line under it,
    /// it was none.</summary>
    private static void JoinLines(List<BookBlock> blocks)
    {
        for (var i = 0; i < blocks.Count; i++)
        {
            if (blocks[i] is BookTable table)
                foreach (var cell in table.Cells) JoinLines(cell.Content);
            if (blocks[i] is BookBox box) JoinLines(box.Content);
            if (i == 0 || blocks[i] is not BookParagraph next || blocks[i - 1] is not BookParagraph last || BookLists.StartsWithMarker(next)) continue;
            var (end, start) = (last.Lines[^1], next.Lines[0]);
            if (end.EndsEntry || start.EndsEntry) continue;
            end.JoinStretched(last.ColumnRight);
            start.JoinStretched(next.ColumnRight);
            if (end.Fragments.Count > 1 || start.Fragments.Count > 1) continue;
            if (start.Middle <= end.Middle || start.Middle - end.Middle > 1.75 * Math.Max(end.FontSize, start.FontSize)) continue;
            // A bold line is no title when the sentence runs through it.
            if (Math.Abs(end.FontSize - start.FontSize) > 0.15 * end.FontSize || last.Bold && !start.Bold && end.Words.All(word => word.Word.Bold)) continue;
            var (before, after) = (end.Words.Last().Text, start.Words.First().Text);
            var runsOn = !EndsSentence(before) && (char.IsLower(after[0]) || char.IsAsciiDigit(after[0]) && last.Lines.Count > 1);
            // In text set to both edges, a line that is full to the end goes on in one that is not indented.
            var full = last.Lines.Count > 1 && !last.Bold && last.Lines.All(line => line.Right > last.ColumnRight - 1.5) && Math.Abs(last.BodyLeft - start.Left) < 1.5 &&
                start.Middle - end.Middle <= 1.1 * (end.Middle - last.Lines[^2].Middle);
            if (!runsOn && !full) continue;
            last.Lines.AddRange(next.Lines);
            last.Bottom = next.Bottom;
            blocks.RemoveAt(i--);
        }
    }

    private static bool EndsSentence(string word)
    {
        var bare = word.TrimEnd('"', '\'', '”', '’', ')', ']', '»');
        return bare.Length == 0 || bare[^1] is '.' or '!' or '?' or ':' or ';' or '…' or '。' or '！' or '？' or '؟' or '।';
    }

    // ---- Paragraphs over columns and pages ------------------------------------------------------------------------------

    private static List<BookBlock> Join(IReadOnlyList<BookPage> pages, double body)
    {
        var result = new List<BookBlock>();
        var several = pages.SelectMany(page => page.Blocks).OfType<BookParagraph>().Where(paragraph => paragraph.Lines.Count > 1 && paragraph.Heading == 0).ToList();
        var indented = several.Count > 0 && several.Count(paragraph => paragraph.FirstLeft > paragraph.BodyLeft + 4) >= 0.4 * several.Count;
        foreach (var block in pages.SelectMany(page => page.Blocks))
        {
            if (block is BookParagraph { Heading: 0, Contents: false } next && !BookLists.StartsWithMarker(next))
            {
                // The paragraph it may continue: the last one, past pictures and tables set between the two halves.
                var at = result.Count - 1;
                while (at >= 0 && at >= result.Count - 4 &&
                       (result[at] is BookPicture or BookTable or BookRule || result[at] is BookParagraph caption && IsCaption(caption.Plain))) at--;
                if (at >= 0 && result[at] is BookParagraph { Heading: 0, Contents: false } last &&
                    Continues(last, next, at == result.Count - 1, indented, body))
                {
                    last.Lines.AddRange(next.Lines);
                    last.Bottom = next.Bottom;
                    continue;
                }
            }
            result.Add(block);
        }
        return result;
    }

    private static bool Continues(BookParagraph last, BookParagraph next, bool direct, bool indentedBook, double body)
    {
        var (end, start) = (last.Lines[^1], next.Lines[0]);
        // Within a column the page analysis has joined what belongs together.
        if (end.Page == start.Page && start.Middle > end.Middle) return false;
        if (last.Alignment == FlowAlignment.Center || next.Alignment is FlowAlignment.Center or FlowAlignment.Right) return false;
        if (Math.Abs(end.FontSize - start.FontSize) > 0.15 * end.FontSize || end.Fragments.Count > 1 || start.Fragments.Count > 1) return false;
        var before = (end.Words.LastOrDefault(word => word.Note is null && word.Script <= 0) ?? end.Words.Last()).Text;
        var after = start.Words.First().Text;
        if (before.Length > 1 && BookText.IsHyphen(before[^1]) && char.IsLower(after[0])) return true;
        var full = end.Right >= last.ColumnRight - Math.Max(0.12 * (last.ColumnRight - last.ColumnLeft), 2 * body);
        var ended = EndsSentence(before);
        if (!ended && char.IsLower(after[0])) return true;
        if (!direct || !full) return false;
        if (!ended) return end.Bold == start.Bold;
        // A full last line that ends a sentence: only a book that indents its paragraphs shows that this one goes on.
        return indentedBook && next.Lines.Count > 1 && next.FirstLeft <= next.BodyLeft + 1.5;
    }

    // ---- Captions -----------------------------------------------------------------------------------------------------------

    internal static bool IsCaption(string text) => text.Length <= 400 && CaptionWord().IsMatch(text);

    [GeneratedRegex(@"^(fig(ure|\.)?|gambar|table|tabel|foto|photo|image|diagram|grafik|chart|bagan|figura|abb(ildung|\.)|рис(унок|\.)|图|図|表)\s*\d+",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CaptionWord();

    private static void AttachCaptions(List<BookBlock> blocks)
    {
        for (var i = 0; i + 1 < blocks.Count; i++)
            if (blocks[i] is BookPicture picture && blocks[i + 1] is BookParagraph { Heading: 0 } caption && caption.Page == picture.Page &&
                caption.Top - picture.Bottom < 30 && IsCaption(caption.Plain))
            {
                picture.Caption = caption;
                blocks.RemoveAt(i + 1);
            }
    }

    // ---- Chapters -----------------------------------------------------------------------------------------------------------

    private static Book Divide(List<BookBlock> blocks, List<BookEntry> entries, BookText text, string title)
    {
        var order = new Dictionary<BookBlock, int>(ReferenceEqualityComparer.Instance);
        for (var i = 0; i < blocks.Count; i++) order[blocks[i]] = i;
        // Pages may have been put in another order than the bookmarks.
        entries = [.. entries.OrderBy(entry => order[entry.Target])];
        // Chapters start at the highest level found on several pages: the titles on a title page are no chapters.
        var split = entries.GroupBy(entry => entry.Level).Where(group => group.Select(entry => entry.Target.Page).Distinct().Count() > 1)
            .Select(group => group.Key).DefaultIfEmpty(0).Min();
        if (split == 0) split = entries.GroupBy(entry => entry.Level).Where(group => group.Count() > 1).Select(group => group.Key).DefaultIfEmpty(0).Min();
        if (split == 0 && entries.Count > 0) split = entries.Max(entry => entry.Level);
        var starts = entries.Where(entry => entry.Level <= split).Select(entry => entry.Target).ToHashSet<BookBlock>(ReferenceEqualityComparer.Instance);

        var chapters = new List<BookChapter>();
        var noted = new HashSet<BookNote>(ReferenceEqualityComparer.Instance);
        var length = 0;
        foreach (var block in blocks)
        {
            // A heading straight after a chapter's own (part and chapter on one page) does not start another file.
            var onlyTitles = chapters.Count > 0 && chapters[^1].Blocks.All(other => other is BookParagraph { Heading: > 0 } && other.Page == block.Page);
            if (chapters.Count == 0 || starts.Contains(block) && !onlyTitles || length > LongChapter && block is BookParagraph)
            {
                chapters.Add(new BookChapter(string.Create(CultureInfo.InvariantCulture, $"chapter-{chapters.Count + 1:000}.xhtml")));
                length = 0;
            }
            chapters[^1].Blocks.Add(block);
            foreach (var paragraph in Paragraphs([block]))
            {
                length += paragraph.Words.Sum(word => word.Text.Length + 1);
                foreach (var note in paragraph.Words.Select(word => word.Note).OfType<BookNote>())
                    if (noted.Add(note))
                    {
                        chapters[^1].Notes.Add(note);
                        note.Number = chapters[^1].Notes.Count;
                    }
            }
        }
        if (chapters.Count == 0) chapters.Add(new BookChapter("chapter-001.xhtml"));

        // No more than two levels below the chapters, and no book without a contents list.
        var contents = entries.Where(entry => entry.Level <= split + 2 && entry.Title.Trim().Length > 0).ToList();
        if (contents.Count == 0 && blocks.Count > 0) contents.Add(new BookEntry(title, 1, blocks[0]));
        return new Book(chapters, contents, text);
    }
}
