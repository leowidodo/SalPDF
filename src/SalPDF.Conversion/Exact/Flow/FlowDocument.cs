// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Globalization;
using System.Text.RegularExpressions;
using SalPDF.Conversion.Epub;

namespace SalPDF.Conversion.Exact.Flow;

/// <summary>
/// What only shows when the pages of a document are seen together, for flowing Word:
/// <list type="number">
/// <item>what stands at the same place at the top or bottom of neighbouring pages (text, a logo, a line, with a number that
/// counts along with the pages) is the header or footer of those pages (rule WordFlowHeaders);</item>
/// <item>a paragraph cut by the end of a page goes on as one paragraph (rule WordFlowPages);</item>
/// <item>tables without lines, lists, footnotes, links and cut words are what Word has for them.</item>
/// </list>
/// </summary>
internal static partial class FlowDocument
{
    /// <summary>Part of the page height at its top and at its bottom where a header or footer can be.</summary>
    private const double Zone = 0.16;

    public static IReadOnlyList<FlowPage> Finish(IReadOnlyList<FlowPage> pages, ConversionRules rules)
    {
        ArgumentNullException.ThrowIfNull(pages);
        ArgumentNullException.ThrowIfNull(rules);
        var result = pages;
        if (rules.WordFlowTables) result = [.. result.Select(Tables)];
        if (rules.WordFlowHeaders && pages.Count > 1) result = Lift(result);
        if (rules.WordFlowNotes)
        {
            var body = BodySize(result);
            result = [.. result.Select(page => Notes(page, body))];
        }
        if (rules.WordFlowLinks) Places(result);
        if (rules.WordFlowPages) Justify(result);
        if (rules.WordFlowPages && pages.Count > 1)
        {
            result = Join(result);
            Justify(result);
        }
        if (rules.WordFlowLists) Lists(result);
        if (rules.WordFlowHyphens) Hyphens(result);
        return result;
    }

    // ---- Headers and footers -----------------------------------------------------------------------------------------

    private static List<FlowPage> Lift(IReadOnlyList<FlowPage> pages)
    {
        var result = pages.Select((page, index) => LiftPage(pages, index, page)).ToList();
        for (var index = 1; index < result.Count; index++)
        {
            // Pages that share a header share their margins, so that they share it in Word too.
            var first = index - 1;
            if (!SameBands(result[first], result[index])) continue;
            while (first > 0 && SameBands(result[first - 1], result[first])) first--;
            var run = result[first..(index + 1)];
            double left = run.Min(page => page.Left), right = run.Max(page => page.Right);
            for (var at = first; at <= index; at++) result[at] = WithMargins(result[at], left, right);
        }
        return result;
    }

    /// <summary>Whether the header and footer of the second page are those of the first, apart from the page number.</summary>
    public static bool SameBands(FlowPage first, FlowPage second) =>
        Math.Abs(first.Width - second.Width) < 1 && Math.Abs(first.Height - second.Height) < 1 &&
        (first.Header is not null || first.Footer is not null) &&
        SameBand(first.Header, second.Header) && SameBand(first.Footer, second.Footer);

    private static bool SameBand(FlowBand? first, FlowBand? second)
    {
        if (first is null || second is null) return first is null && second is null;
        return first.Blocks.Count == second.Blocks.Count && first.Blocks.Zip(second.Blocks).All(pair =>
            Same(pair.First, pair.Second, null) && pair.First.Floating.Count == pair.Second.Floating.Count &&
            pair.First.Floating.Zip(pair.Second.Floating).All(pictures => Same(pictures.First, pictures.Second, null)));
    }

    private static FlowPage WithMargins(FlowPage page, double left, double right)
    {
        var blocks = page.Blocks.ToArray();
        for (var index = 0; index < blocks.Length; index++)
            if (blocks[index] is FlowColumns set)
            {
                var columns = set.Columns.ToArray();
                columns[0] = columns[0] with { Left = left };
                columns[^1] = columns[^1] with { Right = right };
                blocks[index] = new FlowColumns(columns) { SpaceBefore = set.SpaceBefore, Floating = set.Floating };
            }
        return page with { Left = left, Right = right, Blocks = blocks };
    }

    private static FlowPage LiftPage(IReadOnlyList<FlowPage> pages, int index, FlowPage page)
    {
        var numbers = new Dictionary<FlowWord, FlowPageNumber>(ReferenceEqualityComparer.Instance);
        var neighbours = new[] { index - 1, index + 1, index - 2, index + 2 }.Where(at => at >= 0 && at < pages.Count &&
            Math.Abs(pages[at].Width - page.Width) < 1 && Math.Abs(pages[at].Height - page.Height) < 1).ToList();
        var head = neighbours.Select(at => Shared(page.Blocks, pages[at].Blocks, at - index)).DefaultIfEmpty(0).Max();
        var rest = page.Blocks.Reverse().ToList();
        var foot = neighbours.Select(at => Shared(rest, pages[at].Blocks.Reverse().ToList(), at - index, foot: true)).DefaultIfEmpty(0).Max();
        // A page that is the same as its neighbour from top to bottom has no header.
        if (head + foot >= page.Blocks.Count) return page;
        var header = page.Blocks.Take(head).ToList();
        var footer = page.Blocks.Skip(page.Blocks.Count - foot).ToList();
        var body = page.Blocks.Skip(head).Take(page.Blocks.Count - head - foot).ToList();

        var logos = new List<FlowPicture>();
        foreach (var block in body)
        {
            var shared = block.Floating.Where(picture => neighbours.Any(at => pages[at].Blocks.SelectMany(other => other.Floating)
                .Any(other => Same(picture, other, null))) && (InZone(picture, false) || InZone(picture, true))).ToList();
            if (shared.Count == 0) continue;
            logos.AddRange(shared);
            block.Floating = [.. block.Floating.Except(shared)];
        }
        var top = logos.Where(picture => InZone(picture, false)).ToList();
        var bottom = logos.Except(top).ToList();
        if (head == 0 && foot == 0 && logos.Count == 0) return page;

        double start = body[0].TopEdge;
        FlowLayout.Space(body, start, page.KeepGaps);
        var number = header.Concat(footer).SelectMany(Words).Select(word => numbers.GetValueOrDefault(word)).FirstOrDefault(found => found is not null);
        return page with
        {
            Blocks = body, Top = start, Bottom = body.Max(block => block.BottomEdge),
            Header = Band(header, top), Footer = Band(footer, bottom),
            Number = number?.Number, RomanNumber = number?.Roman ?? false,
        };

        // How many blocks from the edge of the page inwards this page has in common with another one.
        int Shared(IReadOnlyList<FlowBlock> mine, IReadOnlyList<FlowBlock> theirs, int apart, bool foot = false)
        {
            var count = 0;
            while (count < mine.Count && count < theirs.Count && count < 8 && InZone(mine[count], foot) && Same(mine[count], theirs[count], apart)) count++;
            // Lines alone are no header.
            while (count > 0 && !mine.Take(count).Any(block => block is not FlowRule)) count--;
            return count;
        }

        bool InZone(FlowBlock block, bool foot) => foot ? block.TopEdge > (1 - Zone) * page.Height : block.BottomEdge < Zone * page.Height;

        FlowBand? Band(List<FlowBlock> blocks, List<FlowPicture> pictures)
        {
            if (blocks.Count == 0 && pictures.Count == 0) return null;
            if (pictures.Count > 0)
            {
                if (blocks.Count == 0) blocks = [pictures[0], ];
                else blocks[0].Floating = [.. blocks[0].Floating, .. pictures];
            }
            var edge = blocks.Min(block => block.TopEdge);
            FlowLayout.Space(blocks, edge, page.KeepGaps);
            return new FlowBand(blocks, edge, blocks.Max(block => block.BottomEdge), numbers);
        }

        bool Same(FlowBlock first, FlowBlock second, int? apart) => FlowDocument.Same(first, second, apart, numbers, pages.Count);
    }

    private static IEnumerable<FlowWord> Words(FlowBlock block) => block switch
    {
        FlowParagraph paragraph => paragraph.Lines.SelectMany(line => line.Words),
        FlowTable table => table.Cells.SelectMany(cell => cell.Content).SelectMany(Words),
        _ => [],
    };

    /// <summary>Whether two blocks of different pages look the same at the same place.</summary>
    /// <param name="apart">Pages from the first to the second, by which a number in the text may differ; null when any page
    /// number may (the blocks are known to be headers).</param>
    private static bool Same(FlowBlock first, FlowBlock second, int? apart, Dictionary<FlowWord, FlowPageNumber>? numbers = null, int pages = 0)
    {
        if (first.GetType() != second.GetType() || Math.Abs(first.TopEdge - second.TopEdge) > 3 || Math.Abs(first.BottomEdge - second.BottomEdge) > 3) return false;
        switch (first)
        {
            case FlowPicture picture:
                var other = (FlowPicture)second;
                return Math.Abs(picture.X - other.X) <= 2 && Math.Abs(picture.Width - other.Width) <= 2;
            case FlowRule rule:
                return Math.Abs(rule.Left - ((FlowRule)second).Left) <= 2 && Math.Abs(rule.Right - ((FlowRule)second).Right) <= 2;
            case FlowColumns:
                return false;
        }
        var (mine, theirs) = (Words(first).ToList(), Words(second).ToList());
        if (mine.Count == 0 || mine.Count != theirs.Count) return false;
        var found = new List<(FlowWord, FlowPageNumber)>();
        for (var index = 0; index < mine.Count; index++)
        {
            if (Math.Abs(mine[index].FontSize - theirs[index].FontSize) > 0.6) return false;
            if (mine[index].Text == theirs[index].Text) continue;
            if (PageNumber(mine[index].Text, pages) is not { } one || PageNumber(theirs[index].Text, pages) is not { } two ||
                one.Before != two.Before || one.Between != two.Between || one.Total != two.Total || one.After != two.After || one.Roman != two.Roman ||
                apart is { } distance && two.Number - one.Number != distance) return false;
            found.Add((mine[index], one));
        }
        if (numbers is null) return true;
        foreach (var (word, number) in found)
        {
            var at = mine.IndexOf(word);
            // "Page 3 of 20": the number after it that is the same on every page and the number of pages.
            var total = mine.Skip(at + 1).Take(2).FirstOrDefault(next => next.Text == pages.ToString(CultureInfo.InvariantCulture));
            numbers[word] = number;
            if (total is not null) numbers[total] = new FlowPageNumber("", 0, "", true, "", false);
        }
        return true;
    }

    private static FlowPageNumber? PageNumber(string text, int pages)
    {
        if (NumberWord().Match(text) is { Success: true } match)
        {
            var between = match.Groups[3].Value;
            var total = match.Groups[4].Value;
            var isTotal = total.Length > 0 && total == pages.ToString(CultureInfo.InvariantCulture);
            return new FlowPageNumber(match.Groups[1].Value, int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture), isTotal ? between : between + total, isTotal,
                match.Groups[5].Value, false);
        }
        return PageFurniture.Roman(text) is { } roman ? new FlowPageNumber("", roman, "", false, "", true) : null;
    }

    [GeneratedRegex(@"^(\D*)(\d{1,4})(?:(\s*/\s*)(\d{1,4}))?(\D*)$", RegexOptions.CultureInvariant)]
    private static partial Regex NumberWord();

    // ---- Paragraphs over the end of a page ---------------------------------------------------------------------------

    /// <summary>In a document set to both edges, two lines are too: the first one is full to the edge.</summary>
    private static void Justify(IReadOnlyList<FlowPage> pages)
    {
        var paragraphs = pages.SelectMany(page => page.Blocks).SelectMany(Paragraphs).Where(paragraph => paragraph.Lines.Count > 1).ToList();
        if (paragraphs.Count(paragraph => paragraph.Alignment == FlowAlignment.Justify) < 0.6 * paragraphs.Count(paragraph => paragraph.Lines.Count > 2)) return;
        foreach (var paragraph in paragraphs.Where(paragraph => paragraph.Alignment == FlowAlignment.Left && (paragraph.Lines.Count == 2 || paragraph.OverPages)))
            if (paragraph.Lines.SkipLast(1).All(line => Math.Abs(paragraph.ColumnRight - line.Right) <= 1.5)) paragraph.Alignment = FlowAlignment.Justify;
    }

    private static List<FlowPage> Join(IReadOnlyList<FlowPage> pages)
    {
        var result = new List<FlowPage>();
        foreach (var page in pages)
        {
            if (result.Count > 0 && JoinPages(result[^1], page) is { } joined) result[^1] = joined;
            else result.Add(page);
        }
        return result;
    }

    private static FlowPage? JoinPages(FlowPage first, FlowPage second)
    {
        if (first.Blocks.LastOrDefault() is not FlowParagraph end || second.Blocks.FirstOrDefault() is not FlowParagraph start || start.Floating.Count > 0) return null;
        var pitch = end.FontSize * 1.15 * end.LineSpacing;
        if (Math.Abs(first.Width - second.Width) > 1 || Math.Abs(first.Height - second.Height) > 1 ||
            Math.Abs((first.JoinedBottom ?? first.Bottom) - first.Bottom) > 0.7 * pitch || !GoesOn(end, start)) return null;
        // The first page of a chapter starts lower and without a header: Word can tell the first page of a section apart.
        var lower = first.Pages == 1 && first.Top > second.Top + 2 && first.Blocks.Count > 1;
        if (!lower && Math.Abs(first.Top - second.Top) > 2 || first.Blocks[0] is FlowTable or FlowColumns && lower) return null;
        var apart = !Inherits(first, second);
        if (apart && (first.Pages > 1 || !Counts(first, second) || !SamePlace(first.Header?.Top, second.Header?.Top) || !SamePlace(first.Footer?.Bottom, second.Footer?.Bottom))) return null;
        if (lower) first.Blocks[0].SpaceBefore += first.Top - second.Top;
        double left = Math.Min(first.Left, second.Left), right = Math.Max(first.Right, second.Right);
        var paragraph = new FlowParagraph([.. end.Lines, .. start.Lines], Math.Min(end.ColumnLeft, start.ColumnLeft), Math.Max(end.ColumnRight, start.ColumnRight))
        {
            Alignment = end.Alignment == FlowAlignment.Justify || start.Alignment == FlowAlignment.Justify ? FlowAlignment.Justify : end.Lines.Count > 1 ? end.Alignment : start.Alignment, BodyLeft = end.Lines.Count > 1 ? end.BodyLeft : start.BodyLeft,
            PageStarts = [.. end.PageStarts, end.Lines.Count, .. start.PageStarts.Select(line => line + end.Lines.Count)],
            FirstLeft = end.FirstLeft, Marker = end.Marker, LineSpacing = end.Lines.Count > 1 ? end.LineSpacing : start.LineSpacing, Tight = end.Tight, Fill = end.Fill,
            SpaceBefore = end.SpaceBefore, Floating = end.Floating,
        };
        paragraph.Bookmarks.AddRange([.. end.Bookmarks, .. start.Bookmarks]);
        var (before, after) = (WithMargins(first, left, right), WithMargins(second, left, right));
        Dictionary<FlowWord, FlowNote>? notes = null;
        if (first.Notes is not null || second.Notes is not null)
            notes = new Dictionary<FlowWord, FlowNote>([.. first.Notes ?? new Dictionary<FlowWord, FlowNote>(), .. second.Notes ?? new Dictionary<FlowWord, FlowNote>()], ReferenceEqualityComparer.Instance);
        return before with
        {
            Top = Math.Min(first.Top, second.Top), Header = second.Header, Footer = second.Footer, First = apart ? (first.Header, first.Footer) : first.First,
            Notes = notes, NoteRule = first.NoteRule ?? second.NoteRule, NoteTop = first.NoteBottom is null ? second.NoteTop : first.NoteTop,
            NoteBottom = first.NoteBottom is { } one && second.NoteBottom is { } two ? Math.Max(one, two) : first.NoteBottom ?? second.NoteBottom,
            Blocks = [.. before.Blocks.Take(before.Blocks.Count - 1), paragraph, .. after.Blocks.Skip(1)],
            Bottom = second.Bottom, JoinedBottom = Math.Max(first.JoinedBottom ?? 0, first.Bottom), Pages = first.Pages + second.Pages,
        };
    }

    /// <summary>Whether the second page can be in the section of the first: the same header and footer, the next number.</summary>
    private static bool Inherits(FlowPage first, FlowPage second) =>
        (first.Header is null && first.Footer is null && second.Header is null && second.Footer is null || SameBands(first, second)) && Counts(first, second);

    private static bool SamePlace(double? first, double? second) => first is null || second is null || Math.Abs(first.Value - second.Value) <= 3;

    private static bool Counts(FlowPage first, FlowPage second) =>
        (second.Number is null || first.Number is null || second.Number == first.Number + first.Pages) && first.RomanNumber == second.RomanNumber;

    private static bool GoesOn(FlowParagraph end, FlowParagraph start)
    {
        var (last, next) = (end.Lines[^1], start.Lines[0]);
        if (last.Fragments.Count > 1 || next.Fragments.Count > 1 || start.Marker || end.Fill != start.Fill) return false;
        if (Math.Abs(last.FontSize - next.FontSize) > 0.6 || last.Bold != next.Bold) return false;
        // The line before the end of the page was full, and the sentence is not over.
        var first = next.Words.First();
        if (last.Right + 0.28 * last.FontSize + first.Width <= end.ColumnRight + 1) return false;
        if (last.Right - last.Left < 0.6 * (end.ColumnRight - end.ColumnLeft)) return false;
        var text = last.Words.Last().Text.TrimEnd('"', '\'', '”', '’', ')', ']');
        var over = text.Length > 0 && text[^1] is '.' or '!' or '?' or ':' or ';';
        if (over && !first.Text.Any(char.IsLower) || over && char.IsUpper(first.Text[0])) return false;
        var body = end.Lines.Count > 1 ? end.BodyLeft : start.Lines.Count > 1 ? start.BodyLeft : end.FirstLeft;
        return Math.Abs(next.Left - body) <= 3;
    }
}
