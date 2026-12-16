// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Globalization;

namespace SalPDF.Conversion.Epub;

/// <summary>
/// Takes running headers, footers and page numbers off the pages: they belong to the paper, not to the book. A line at
/// the top or bottom of a page goes when the same line stands at the same height on other pages, where a number in it
/// may count along with the pages ("12", "Page 3 of 20", "iv"); once most pages are known to have a line there, a line
/// of the same size at that height goes too (a running title that changes with every chapter).
/// </summary>
internal static class PageFurniture
{
    private const double Zone = 0.14;

    /// <param name="Apart">Set off from the text of the page: by more space than its lines have, a rule or another size.</param>
    private sealed record Row(int Page, bool Head, double Y, double Size, IReadOnlyList<BookLine> Lines, string Text, bool Apart)
    {
        public bool Removed { get; set; }
    }

    public static void Remove(IReadOnlyList<BookPage> pages)
    {
        ArgumentNullException.ThrowIfNull(pages);
        var need = pages.Count < 6 ? 2 : 3;
        var rows = pages.SelectMany(Edges).ToList();
        var groups = new Dictionary<string, List<Row>>(StringComparer.Ordinal);
        foreach (var row in rows)
            foreach (var key in Keys(row))
            {
                if (!groups.TryGetValue(key, out var group)) groups[key] = group = [];
                group.Add(row);
            }
        // Too few pages to compare: the page's own number, alone at its foot.
        if (pages.Count < need)
            foreach (var row in rows.Where(row => !row.Head && row.Apart && row.Text == (row.Page + 1).ToString(CultureInfo.InvariantCulture)))
                row.Removed = true;
        foreach (var (key, group) in groups)
        {
            // A bare page number may move about (bottom on a chapter's first page); other text stays at its height.
            var alone = key.EndsWith("|#", StringComparison.Ordinal);
            foreach (var row in group.Where(row => alone || row.Apart))
                if (group.Where(other => alone || Math.Abs(other.Y - row.Y) <= 4).Select(other => other.Page).Distinct().Count() >= need)
                    row.Removed = true;
        }
        foreach (var head in new[] { true, false })
        {
            var known = rows.Where(row => row.Head == head && row.Removed).ToList();
            if (known.Select(row => row.Page).Distinct().Count() < Math.Max(3, 0.4 * pages.Count)) continue;
            foreach (var row in rows.Where(row => row.Head == head && !row.Removed))
                if (row.Text.Length <= 90 && row.Apart &&
                    known.Count(other => Math.Abs(other.Y - row.Y) <= 3 && Math.Abs(other.Size - row.Size) <= 0.6) >= 3)
                    row.Removed = true;
        }
        foreach (var page in pages)
        {
            var gone = rows.Where(row => row.Page == page.Index && row.Removed).ToList();
            if (gone.Count > 0) Clean(page, gone);
        }
        RemoveRepeatedPictures(pages, need);
    }

    /// <summary>The first and last two rows of a page that stand in its top or bottom zone.</summary>
    private static IEnumerable<Row> Edges(BookPage page)
    {
        var rows = new List<(double Y, List<BookLine> Lines)>();
        foreach (var line in page.Blocks.OfType<BookParagraph>().SelectMany(paragraph => paragraph.Lines).OrderBy(line => line.Middle))
        {
            if (rows.Count > 0 && Math.Abs(rows[^1].Y - line.Middle) <= 0.4 * line.FontSize) rows[^1].Lines.Add(line);
            else rows.Add((line.Middle, [line]));
        }
        var gaps = rows.Zip(rows.Skip(1), (a, b) => b.Y - a.Y).Order().ToList();
        var usual = gaps.Count == 0 ? 0 : gaps[gaps.Count / 2];
        for (var i = 0; i < rows.Count; i++)
        {
            var (y, lines) = rows[i];
            var head = y < Zone * page.Height && i < 2;
            if (!head && !(y > (1 - Zone) * page.Height && i >= rows.Count - 2)) continue;
            // Two lines of a header are set off together.
            var apart = head ? Enumerable.Range(i, 2 - i).Any(at => IsApart(at, at + 1)) : Enumerable.Range(rows.Count - 2, i - rows.Count + 3).Any(at => IsApart(at, at - 1));
            yield return new Row(page.Index, head, y, lines[0].FontSize, lines,
                string.Join(' ', lines.OrderBy(line => line.Left).SelectMany(line => line.Words).Select(word => word.Text)), apart);
        }

        bool IsApart(int at, int inner)
        {
            if (at < 0 || at >= rows.Count) return false;
            if (inner < 0 || inner >= rows.Count) return true;
            double y = rows[at].Y, next = rows[inner].Y;
            return Math.Abs(next - y) > Math.Max(1.3 * usual, 1.6 * rows[at].Lines[0].FontSize) || Math.Abs(rows[at].Lines[0].FontSize - rows[inner].Lines[0].FontSize) >= 0.6 ||
                   page.Blocks.Any(block => block is BookRule && block.Top > Math.Min(y, next) && block.Top < Math.Max(y, next));
        }
    }

    /// <summary>What a row is compared by: its text, and its text with a number in it counted from the page.</summary>
    private static IEnumerable<string> Keys(Row row)
    {
        var zone = row.Head ? "h" : "f";
        var tokens = row.Text.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Any(token => token.Any(char.IsLetter) || token.Length > 4)) yield return zone + string.Join(' ', tokens);
        for (var i = 0; i < tokens.Length; i++)
        {
            var bare = tokens[i].Trim('-', '–', '—', '|', '.', '[', ']', '(', ')', '/');
            int number;
            if (bare.Length is > 0 and <= 4 && bare.All(char.IsAsciiDigit)) number = int.Parse(bare, CultureInfo.InvariantCulture);
            else if (Roman(bare) is { } roman) number = roman;
            else continue;
            var rest = string.Join(' ', tokens.Where((token, at) => at != i && token.Any(char.IsLetterOrDigit)));
            yield return string.Create(CultureInfo.InvariantCulture, $"{zone}{(bare.All(char.IsAsciiDigit) ? 'n' : 'r')}{number - row.Page}:{rest}{(rest.Length == 0 ? "|#" : "")}");
        }
    }

    internal static int? Roman(string text)
    {
        if (text.Length is 0 or > 8) return null;
        var total = 0;
        for (var i = 0; i < text.Length; i++)
        {
            var value = Value(text[i]);
            if (value == 0) return null;
            total += i + 1 < text.Length && Value(text[i + 1]) > value ? -value : value;
        }
        return total;

        static int Value(char c) => c switch { 'i' => 1, 'v' => 5, 'x' => 10, 'l' => 50, 'c' => 100, _ => 0 };
    }

    private static void Clean(BookPage page, List<Row> rows)
    {
        var lines = rows.SelectMany(row => row.Lines).ToHashSet();
        foreach (var paragraph in page.Blocks.OfType<BookParagraph>()) paragraph.Lines.RemoveAll(lines.Contains);
        page.Blocks.RemoveAll(block => block is BookParagraph { Lines.Count: 0 });
        // The line that set it off from the text goes with it.
        var head = rows.Where(row => row.Head).Select(row => row.Y).DefaultIfEmpty(double.NaN).Max();
        var foot = rows.Where(row => !row.Head).Select(row => row.Y).DefaultIfEmpty(double.NaN).Min();
        page.Blocks.RemoveAll(block => block is BookRule && (Math.Abs(block.Top - head) < 30 || Math.Abs(block.Top - foot) < 30));
    }

    /// <summary>A logo at the same place at the edge of the pages.</summary>
    private static void RemoveRepeatedPictures(IReadOnlyList<BookPage> pages, int need)
    {
        var repeated = pages.SelectMany(page => page.Blocks.OfType<BookPicture>().Where(picture =>
                picture.Bottom < 1.3 * Zone * page.Height || picture.Top > (1 - 1.3 * Zone) * page.Height))
            .GroupBy(picture => (picture.File, Math.Round(picture.Top / 3)))
            .Where(group => group.Select(picture => picture.Page).Distinct().Count() >= need)
            .SelectMany(group => group).ToHashSet<BookBlock>();
        if (repeated.Count == 0) return;
        foreach (var page in pages) page.Blocks.RemoveAll(repeated.Contains);
    }
}
