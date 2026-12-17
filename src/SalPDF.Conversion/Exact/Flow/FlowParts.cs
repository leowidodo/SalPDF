// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Globalization;
using SalPDF.Conversion.Epub;

namespace SalPDF.Conversion.Exact.Flow;

/// <summary>Finds what Word has a feature of its own for: tables without vertical lines, lists that count, footnotes, places that
/// links lead to and words cut at the end of a line.</summary>
internal static partial class FlowDocument
{
    // ---- Tables without vertical lines ---------------------------------------------------------------------------------

    /// <summary>Successive lines whose pieces stand in the same columns become a table, with the horizontal lines between
    /// them as its borders (rule WordFlowTables).</summary>
    private static FlowPage Tables(FlowPage page)
    {
        var result = new List<FlowBlock>();
        for (var i = 0; i < page.Blocks.Count; i++)
        {
            var (rows, rules, end) = Rows(page.Blocks, i);
            if (rows.Count >= 2 && BuildTable(rows, rules) is { } table)
            {
                // Only the block before can give its space to the table.
                table.SpaceBefore = Math.Max(0, table.TopEdge - (result.Count > 0 ? result[^1].BottomEdge : page.Top));
                table.Floating = [.. page.Blocks.Skip(i).Take(end - i).SelectMany(block => block.Floating)];
                result.Add(table);
                i = end - 1;
            }
            else result.Add(page.Blocks[i]);
        }
        if (result.Count == page.Blocks.Count) return page;
        FlowLayout.Space(result, page.Top, page.KeepGaps);
        return page with { Blocks = result };
    }

    private static (List<List<FlowParagraph>> Rows, List<FlowRule> Rules, int End) Rows(IReadOnlyList<FlowBlock> blocks, int start)
    {
        var rows = new List<List<FlowParagraph>>();
        var rules = new List<FlowRule>();
        var end = start;
        double bottom = 0;
        for (var i = start; i < blocks.Count; i++)
        {
            if (blocks[i] is FlowRule rule)
            {
                if (rows.Count > 0 && rule.Y - bottom > 2 * rows[^1][0].FontSize) break;
                rules.Add(rule);
                // A line at the end belongs to the table when it closes it.
                if (rows.Count > 0) end = i + 1;
                continue;
            }
            if (blocks[i] is not FlowParagraph { Lines.Count: 1 } line) break;
            if (rows.Count > 0 && (line.TopEdge - bottom > 2 * line.FontSize || line.Lines[0].Baseline < rows[^1][0].Lines[0].Baseline)) break;
            if (IsRow(line)) rows.Add([line]);
            // The second line of a cell: on its own, close under the row and not in the first column.
            else if (rows.Count > 0 && line.Lines[0].Baseline - rows[^1][^1].Lines[0].Baseline < 1.35 * line.FontSize &&
                     line.Lines[0].Left > rows[^1][0].Lines[0].Fragments[1][0].X - 3) rows[^1].Add(line);
            else break;
            bottom = line.BottomEdge;
            end = i + 1;
        }
        rules.RemoveAll(rule => blocks.Skip(end).Contains(rule));
        return (rows, rules, end);

        // A list item with its text set far from the marker is no row.
        static bool IsRow(FlowParagraph paragraph) => paragraph.Lines[0].Fragments.Count > (paragraph.Marker && paragraph.Lines[0].Fragments[0].Count == 1 ? 2 : 1) &&
            !paragraph.Lines[0].Words.Any(word => word.Text.Contains("....", StringComparison.Ordinal) || word.Text.Contains("……", StringComparison.Ordinal));
    }

    private static FlowTable? BuildTable(List<List<FlowParagraph>> rows, List<FlowRule> rules)
    {
        var spans = new List<(double Left, double Right)>();
        foreach (var fragment in rows.SelectMany(row => row[0].Lines[0].Fragments).OrderBy(fragment => fragment[0].X))
        {
            double left = fragment[0].X, right = fragment.Max(word => word.Right);
            if (spans.Count > 0 && left < spans[^1].Right + 1) spans[^1] = (spans[^1].Left, Math.Max(spans[^1].Right, right));
            else spans.Add((left, right));
        }
        if (spans.Count is < 2 or > 10 || rows.Count < 3 && spans.Count < 3) return null;
        if (spans.Count == 2 && rows.Count(row => row[0].Lines[0].Fragments.Count == 2) >= 3 && IsContents()) return null;

        var parts = rows.Select(_ => Enumerable.Range(0, spans.Count).Select(_ => new List<(FlowParagraph Source, IReadOnlyList<FlowWord> Words)>()).ToArray()).ToList();
        for (var r = 0; r < rows.Count; r++)
            foreach (var line in rows[r])
                foreach (var fragment in line.Lines[0].Fragments)
                {
                    var column = spans.FindIndex(span => fragment[0].X >= span.Left - 0.5 && fragment[^1].Right <= span.Right + 0.5);
                    if (column < 0 || line == rows[r][0] && parts[r][column].Count > 0) return null;
                    parts[r][column].Add((line, fragment));
                }
        // Columns that hardly any row uses are lines that only happen to have gaps.
        if (Enumerable.Range(0, spans.Count).Any(column => parts.Count(row => row[column].Count > 0) < Math.Max(2, 0.34 * rows.Count))) return null;

        var alignments = spans.Select((span, column) => Alignment(column, span)).ToArray();
        var xs = new double[spans.Count + 1];
        xs[0] = Math.Min(spans[0].Left, rules.Select(rule => rule.Left).DefaultIfEmpty(double.MaxValue).Min());
        xs[^1] = Math.Max(spans[^1].Right + (alignments[^1] == FlowAlignment.Right ? 0 : 4), rules.Select(rule => rule.Right).DefaultIfEmpty(0).Max());
        for (var column = 1; column < spans.Count; column++)
            xs[column] = alignments[column] == FlowAlignment.Left ? spans[column].Left : spans[column - 1].Right + 0.35 * (spans[column].Left - spans[column - 1].Right);

        var ys = new double[rows.Count + 1];
        var lines = new List<FlowRule>[rows.Count + 1];
        for (var r = 0; r <= rows.Count; r++)
        {
            double above = r == 0 ? double.MinValue : rows[r - 1].Max(line => line.Lines[0].Baseline), below = r == rows.Count ? double.MaxValue : rows[r][0].Lines[0].Baseline;
            lines[r] = [.. rules.Where(rule => rule.Y > above && rule.Y < below)];
            ys[r] = lines[r].Count > 0 ? lines[r].Average(rule => rule.Y) : r == rows.Count ? rows[^1].Max(line => line.BottomEdge) : rows[r][0].TopEdge;
            if (r > 0 && ys[r] <= ys[r - 1]) return null;
        }

        var cells = new List<FlowCell>();
        for (var r = 0; r < rows.Count; r++)
            for (var column = 0; column < spans.Count; column++)
            {
                double left = xs[column], right = xs[column + 1];
                var content = new List<FlowBlock>();
                foreach (var (source, words) in parts[r][column])
                {
                    var line = new FlowLine([words]);
                    // Half the room on the narrower side, so that the text is centred where it stands.
                    var half = Math.Min((spans[column].Left + spans[column].Right) / 2 - left, right - (spans[column].Left + spans[column].Right) / 2);
                    var (from, to) = alignments[column] switch
                    {
                        FlowAlignment.Right => (left, spans[column].Right),
                        FlowAlignment.Center => ((spans[column].Left + spans[column].Right) / 2 - half, (spans[column].Left + spans[column].Right) / 2 + half),
                        _ => (line.Left, right),
                    };
                    content.Add(new FlowParagraph([line], from, to)
                    {
                        Alignment = alignments[column], BodyLeft = line.Left, FirstLeft = line.Left, LineSpacing = source.LineSpacing, Tight = source.Tight,
                    });
                }
                if (content.Count > 0)
                {
                    FlowLayout.Space(content, ys[r], fits: true);
                    FlowLayout.Squeeze(content, ys[r + 1] - ys[r] - 0.5);
                }
                cells.Add(new FlowCell(r, column, 1, 1, content, Drawn(lines[r], left, right), false, Drawn(lines[r + 1], left, right), false,
                    rows[r][0].Fill, FlowVerticalAlignment.Top, 0, 0));
            }
        return new FlowTable(xs, ys, cells);

        static bool Drawn(List<FlowRule> rules, double left, double right) =>
            rules.Any(rule => Math.Min(rule.Right, right) - Math.Max(rule.Left, left) >= 0.6 * (right - left));

        // Titles with page numbers that only go up: a table of contents reads better with tabs.
        bool IsContents()
        {
            var numbers = rows.Select(row => row[0].Lines[0].Fragments).Where(fragments => fragments.Count == 2).Select(fragments => FlowLayout.Join(fragments[1])).ToList();
            var values = numbers.Select(text => int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : -1).ToList();
            return values.All(value => value is >= 0 and < 5000) && values.Zip(values.Skip(1)).All(pair => pair.First <= pair.Second);
        }

        FlowAlignment Alignment(int column, (double Left, double Right) span)
        {
            var pieces = parts.SelectMany(row => row[column]).Select(part => (Left: part.Words[0].X, Right: part.Words[^1].Right)).ToList();
            if (pieces.Count < 2 || pieces.All(piece => piece.Left - span.Left <= 2)) return FlowAlignment.Left;
            if (pieces.All(piece => span.Right - piece.Right <= 2)) return FlowAlignment.Right;
            var center = (span.Left + span.Right) / 2;
            if (pieces.All(piece => Math.Abs((piece.Left + piece.Right) / 2 - center) <= 2)) return FlowAlignment.Center;
            // A head that stands otherwise than the values under it keeps its own place by its indent.
            return pieces.Count(piece => span.Right - piece.Right <= 2) > 0.7 * pieces.Count ? FlowAlignment.Right : FlowAlignment.Left;
        }
    }

    // ---- Lists -----------------------------------------------------------------------------------------------------------

    /// <summary>Bullets, and numbers or letters that count on from each other, become Word lists (rule WordFlowLists).</summary>
    private static void Lists(IReadOnlyList<FlowPage> pages)
    {
        var open = new Dictionary<(MarkerKind, string, string, int), (FlowList List, int Last)>();
        foreach (var paragraph in pages.SelectMany(page => page.Blocks).SelectMany(Paragraphs).ToList())
        {
            if (!paragraph.Marker || paragraph.Alignment is FlowAlignment.Center or FlowAlignment.Right) continue;
            var line = paragraph.Lines[0];
            var marker = line.Fragments[0][0];
            var text = line.Words.ElementAt(1);
            // Word sets the text of a list item at its indent.
            if (Math.Abs(text.X - paragraph.BodyLeft) > 2 || paragraph.BodyLeft < marker.Right + 1) continue;
            if (marker.Text.Length == 1)
            {
                var key = (MarkerKind.Bullet, marker.Text, marker.FontFamily, (int)Math.Round(marker.FontSize * 2));
                if (!open.TryGetValue(key, out var bullets)) open[key] = bullets = (new FlowList(MarkerKind.Bullet, marker.Text, "", 0, marker), 0);
                bullets.List.Count++;
                paragraph.Item = bullets.List;
                continue;
            }
            var before = marker.Text[0] == '(' ? "(" : "";
            var bare = marker.Text[before.Length..^1];
            var after = marker.Text[^1..];
            var column = (int)Math.Round(marker.Right / 6);
            var kinds = bare.All(char.IsAsciiDigit) ? [(MarkerKind.Number, int.Parse(bare, CultureInfo.InvariantCulture))]
                : new[] { (MarkerKind.Letter, bare.Length == 1 ? bare[0] - 'a' + 1 : -1), (MarkerKind.Roman, PageFurniture.Roman(bare) ?? -1) }.Where(kind => kind.Item2 > 0).ToArray();
            var found = false;
            foreach (var (kind, value) in kinds)
                foreach (var near in new[] { column, column - 1, column + 1 })
                    if (!found && open.TryGetValue((kind, before, after, near), out var list) && value == list.Last + 1)
                    {
                        open[(kind, before, after, near)] = (list.List, value);
                        list.List.Count++;
                        paragraph.Item = list.List;
                        found = true;
                    }
            if (found || kinds.Length == 0) continue;
            // "i." starts a list of Roman numbers, any other letter one of letters.
            var (first, start) = bare == "i" ? kinds[^1] : kinds[0];
            var fresh = new FlowList(first, before, after, start, marker) { Count = 1 };
            open[(first, before, after, column)] = (fresh, start);
            paragraph.Item = fresh;
        }
        // A number on its own counts nothing.
        foreach (var paragraph in pages.SelectMany(page => page.Blocks).SelectMany(Paragraphs))
            if (paragraph.Item is { Kind: not MarkerKind.Bullet, Count: < 2 }) paragraph.Item = null;
    }

    private static IEnumerable<FlowParagraph> Paragraphs(FlowBlock block) => block switch
    {
        FlowParagraph paragraph => [paragraph],
        FlowColumns columns => columns.Columns.SelectMany(column => column.Blocks).SelectMany(Paragraphs),
        FlowTable table => table.Cells.SelectMany(cell => cell.Content).SelectMany(Paragraphs),
        _ => [],
    };

    // ---- Words cut at the end of a line ----------------------------------------------------------------------------------

    /// <summary>A hyphen that only cuts a word at the end of its line shows in Word only where the line ends there too (rule
    /// WordFlowHyphens).</summary>
    private static void Hyphens(IReadOnlyList<FlowPage> pages)
    {
        var paragraphs = pages.SelectMany(page => page.Blocks).SelectMany(Paragraphs).ToList();
        var text = new BookText();
        foreach (var paragraph in paragraphs) text.Learn([.. paragraph.Lines.Select(line => line.Words.Select(word => word.Text).ToList())]);
        foreach (var paragraph in paragraphs)
            for (var index = 1; index < paragraph.Lines.Count; index++)
            {
                var before = paragraph.Lines[index - 1].Words.Last().Text;
                if (before.Length > 1 && BookText.IsHyphen(before[^1]) && char.IsLetter(before[^2]) && !text.KeepsHyphen(before, paragraph.Lines[index].Words.First().Text))
                    paragraph.Cuts.Add(index);
            }
    }

    // ---- Footnotes --------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Small paragraphs at the foot of a page that each start with a number raised in the text above them become footnotes
    /// (rule WordFlowNotes). Only when all of them do: anything else stays text.
    /// </summary>
    private static FlowPage Notes(FlowPage page, double body)
    {
        if (page.Blocks.Any(block => block is FlowColumns)) return page;
        var first = page.Blocks.Count;
        while (first > 0 && page.Blocks[first - 1] is FlowParagraph { Floating.Count: 0 } small && Size(small) <= 0.93 * body) first--;
        while (first < page.Blocks.Count && Mark((FlowParagraph)page.Blocks[first]) is null) first++;
        if (first == 0 || first == page.Blocks.Count) return page;

        var references = page.Blocks.Take(first).SelectMany(Paragraphs).SelectMany(Raised).ToList();
        var notes = new Dictionary<FlowWord, FlowNote>(ReferenceEqualityComparer.Instance);
        FlowNote? open = null;
        foreach (var paragraph in page.Blocks.Skip(first).Cast<FlowParagraph>())
        {
            if (Mark(paragraph) is { } mark)
            {
                var word = references.FirstOrDefault(word => Bare(word.Text) == mark && !notes.ContainsKey(word));
                if (word is null) return page;
                notes[word] = open = new FlowNote(mark);
                var own = paragraph.Lines[0].Words.First();
                if (own.Text.Length > mark.Length && char.IsLetter(own.Text[mark.Length]))
                {
                    // The number is stuck to the first word of the note.
                    var share = own.Width * mark.Length / own.Text.Length;
                    var number = own with { Text = mark, Width = share };
                    var rest = own with { Text = own.Text[mark.Length..], X = own.X + share, Width = own.Width - share };
                    open.Own = number;
                    open.Content.Add(paragraph.With([new FlowLine([[number, rest, .. paragraph.Lines[0].Fragments[0].Skip(1)], .. paragraph.Lines[0].Fragments.Skip(1)]), .. paragraph.Lines.Skip(1)]));
                    continue;
                }
                open.Own = own;
            }
            open!.Content.Add(paragraph);
        }
        // The separator of Word holds the room above the first note.
        notes.Values.First().Content[0].SpaceBefore = 0;
        var rule = page.Blocks[first - 1] as FlowRule;
        var text = page.Blocks.Take(rule is null ? first : first - 1).ToList();
        if (text.Count == 0) return page;
        return page with
        {
            Blocks = text, Bottom = text.Max(block => block.BottomEdge), Notes = notes, NoteRule = rule,
            NoteTop = page.Blocks[first].TopEdge, NoteBottom = page.Blocks[^1].BottomEdge,
        };

        // The size of the text, not of a raised number in front of it.
        static double Size(FlowParagraph paragraph) => paragraph.Lines[0].Words.ElementAtOrDefault(1)?.FontSize ?? paragraph.FontSize;

        static string? Mark(FlowParagraph paragraph)
        {
            var text = paragraph.Lines[0].Words.First().Text;
            if (IsMark(text)) return paragraph.Lines[0].Words.Skip(1).Any() ? Bare(text) : null;
            var length = text.TakeWhile(c => char.IsAsciiDigit(c) || c is '*' or '†' or '‡').Count();
            return length is > 0 and <= 3 && length < text.Length && char.IsLetter(text[length]) && IsMark(text[..length]) ? text[..length] : null;
        }

        static IEnumerable<FlowWord> Raised(FlowParagraph paragraph)
        {
            foreach (var line in paragraph.Lines)
            {
                FlowWord? before = null;
                foreach (var word in line.Words)
                {
                    // Behind a single letter or in a formula it is an exponent.
                    if (before is not null && word.FontSize <= 0.82 * line.FontSize && line.Raise(word) > 0.12 * line.FontSize && IsMark(word.Text) &&
                        !BookReader.IsMathFont(before.FontFamily) && (before.Text.Count(char.IsLetter) >= 2 || before.Text.Any(char.IsPunctuation))) yield return word;
                    if (word.FontSize > 0.82 * line.FontSize) before = word;
                }
            }
        }

        static bool IsMark(string text) => Bare(text) is { Length: > 0 and <= 3 } mark && (mark.All(char.IsAsciiDigit) || mark.All(c => c is '*' or '†' or '‡' or '§'));

        static string Bare(string text) => text.Trim('(', ')', '[', ']', '.', ',');
    }

    /// <summary>The size most of the text is set in.</summary>
    private static double BodySize(IEnumerable<FlowPage> pages) => pages.SelectMany(page => page.Blocks).SelectMany(Words)
        .GroupBy(word => Math.Round(word.FontSize * 2) / 2).OrderByDescending(group => group.Sum(word => word.Text.Length)).FirstOrDefault()?.Key ?? 10;

    // ---- Places that links lead to ----------------------------------------------------------------------------------------

    /// <summary>The name of the bookmark at <paramref name="place"/>.</summary>
    public static string Bookmark(BookPlace place) => string.Create(CultureInfo.InvariantCulture, $"_Page{place.Page + 1}_{(int)Math.Round(place.Y)}");

    private static void Places(IReadOnlyList<FlowPage> pages)
    {
        foreach (var place in pages.SelectMany(page => page.Blocks).SelectMany(Words).Select(word => word.Place).OfType<BookPlace>().Distinct())
        {
            if (place.Page >= pages.Count) continue;
            var paragraphs = pages[place.Page].Blocks.SelectMany(Paragraphs).ToList();
            (paragraphs.FirstOrDefault(paragraph => paragraph.BottomEdge > place.Y + 2) ?? paragraphs.LastOrDefault())?.Bookmarks.Add(Bookmark(place));
        }
    }
}
