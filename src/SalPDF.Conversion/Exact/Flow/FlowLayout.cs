// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Text;
using System.Text.RegularExpressions;
using SalPDF.Conversion.Epub;
using SalPDF.Conversion.Exact.Excel;
using SalPDF.Conversion.Exact.Support;

namespace SalPDF.Conversion.Exact.Flow;

/// <summary>
/// Flowing Word (<see cref="WordLayout.Flowing"/>): a page as paragraphs in reading order instead of text boxes at fixed
/// positions.
/// <list type="number">
/// <item>Ruled grids become tables; their words and pictures go into the cells.</item>
/// <item>The other words become lines, split into pieces at wide gaps.</item>
/// <item>Reading order by recursive XY-cut: a region is cut at a vertical gap that runs through all of it when the two
/// sides are columns (their lines do not pair up row by row, or both sides are running text); otherwise it is cut at its
/// widest horizontal gaps, top to bottom. Columns of the page become Word section columns.</item>
/// <item>A line continues the paragraph before it when that one was full (its next word would not have fitted), the
/// font and the line spacing match and the left edge is the paragraph's.</item>
/// </list>
/// </summary>
internal static partial class FlowLayout
{
    /// <param name="book">For an e-book: list markers are never a column of their own, and a longer first column is read
    /// to its end (<see cref="FinishColumns"/>). Off for Word, whose results the regression gate holds as they are.</param>
    /// <param name="rules">Switches for flowing Word; without them the page is laid out as in 0.29.</param>
    public static FlowPage Build(ExcelPageLayout page, bool book = false, ConversionRules? rules = null, IReadOnlyList<BookLink>? links = null)
    {
        var switches = rules ?? ConversionRules.None;
        ArgumentNullException.ThrowIfNull(page);
        double width = page.Width, height = page.Height;
        var words = page.Text
            .Select(text => new FlowWord(text.Text.Trim(), text.X * width, text.Y * height, text.Width * width, text.Height * height,
                text.FontFamily, text.FontSize, text.Bold, text.Italic, text.ColorHex) { Baseline = switches.WordFlowTextFits ? text.Baseline * height : double.NaN, Advance = switches.WordFlowTextFits ? text.Advance * width : double.NaN })
            .Where(word => word.Text.Length > 0 && word.Width > 0 && word.Height > 0)
            .ToList();
        var lines = page.Rulings
            .Select(ruling => ruling.Horizontal
                ? new Rule(true, ruling.Coordinate * height, ruling.Start * width, ruling.End * width)
                : new Rule(false, ruling.Coordinate * width, ruling.Start * height, ruling.End * height))
            .ToList();
        if (switches.WordFlowLinks && links is { Count: > 0 })
            for (var index = 0; index < words.Count; index++)
                if (links.FirstOrDefault(link => Holds(link, (words[index].X + words[index].Width / 2) / width, words[index].Middle / height)) is { } link) words[index] = words[index] with { Uri = link.Uri, Place = link.Place };
        var pictures = page.Images.Where(image => image.PngBytes.Length > 0)
            .Select(image => new FlowPicture(image.PngBytes, image.X * width, image.Y * height, image.Width * width, image.Height * height))
            .Where(picture => picture.Width >= 3 && picture.Height >= 3)
            .ToList();
        var context = new Context(page.Rendered, width, height, book, switches.WordFlowTextFits);

        var items = new List<Item>();
        var tableRules = new HashSet<Rule>(ReferenceEqualityComparer.Instance);
        foreach (var grid in FindTables(lines, width, height))
        {
            var inside = words.Where(word => grid.Contains(word.X + word.Width / 2, word.Middle)).ToHashSet();
            var inPictures = pictures.Where(picture => grid.Contains(picture.X + picture.Width / 2, picture.Y + picture.Height / 2)).ToList();
            words.RemoveAll(inside.Contains);
            pictures.RemoveAll(inPictures.Contains);
            items.Add(Item.Of(BuildTable(grid, [.. inside], inPictures, context)));
            tableRules.UnionWith(grid.Rules);
        }
        if (switches.WordFlowDecoration)
            lines.RemoveAll(rule => rule.Horizontal && !tableRules.Contains(rule) && Underlines(rule, words));
        foreach (var rule in lines.Where(rule => rule.Horizontal && !tableRules.Contains(rule) &&
                     (rule.Length >= Math.Max(36, width * 0.2) || switches.WordFlowNotes && StandsOverNotes(rule, words, height))))
            items.Add(Item.Of(new FlowRule(rule.Start, rule.End, rule.Coordinate)));
        var text = TextItems(words);
        var floating = switches.WordFlowPictures ? TakeFloating(pictures, [.. items, .. text]) : [];
        items.AddRange(pictures.Select(Item.Of));
        items.AddRange(text);
        if (items.Count == 0) return new FlowPage(width, height, [], 0, width, 0, height);

        double left = items.Min(item => item.Left), right = items.Max(item => item.Right);
        var units = Order(items, left, right, allowColumns: true, context);
        var blocks = Blocks(book ? FinishColumns(units) : units, context, shade: true);
        // Word columns fill the text width: the first starts at the left margin and the last ends at the right one.
        for (var index = 0; index < blocks.Count; index++)
            if (blocks[index] is FlowColumns set)
            {
                var columns = set.Columns.ToArray();
                columns[0] = columns[0] with { Left = left };
                columns[^1] = columns[^1] with { Right = right };
                blocks[index] = new FlowColumns(columns);
            }
        var top = blocks.Min(block => block.TopEdge);
        Space(blocks, top, switches.WordFlowTextFits);
        // A floating picture moves with the block that starts beside or below its top.
        foreach (var group in floating.GroupBy(picture => blocks.FirstOrDefault(block => block is FlowParagraph && block.TopEdge >= picture.Y - 2)
                     ?? blocks.LastOrDefault(block => block is FlowParagraph) ?? blocks[0]))
            group.Key.Floating = [.. group];
        return new FlowPage(width, height, blocks, left, right, top, blocks.Max(block => block.BottomEdge)) { KeepGaps = switches.WordFlowTextFits };
    }

    /// <summary>A short line low on the page at the left of the text, with nothing but small text below it.</summary>
    private static bool StandsOverNotes(Rule rule, List<FlowWord> words, double height)
    {
        if (rule.Length < 36 || rule.Coordinate < 0.4 * height || words.Count == 0 || Math.Abs(rule.Start - words.Min(word => word.X)) > 4) return false;
        var body = Median(words.SelectMany(word => Enumerable.Repeat(word.FontSize, word.Text.Length)));
        var next = words.Where(word => word.Middle > rule.Coordinate && word.Middle < rule.Coordinate + 3 * body).ToList();
        return next.Count > 0 && next.All(word => word.FontSize <= 0.93 * body);
    }

    private static bool Holds(BookLink link, double x, double y) => x >= link.X && x <= link.X + link.Width && y >= link.Y && y <= link.Y + link.Height;

    /// <summary>Whether the rule is the underline of words: it runs from the start of one to the end of another, right below
    /// where they stand. They are marked then.</summary>
    private static bool Underlines(Rule rule, List<FlowWord> words)
    {
        var over = new List<int>();
        for (var index = 0; index < words.Count; index++)
        {
            var word = words[index];
            var below = rule.Coordinate - (double.IsNaN(word.Baseline) ? word.Bottom - 0.2 * word.FontSize : word.Baseline);
            if (below >= -0.02 * word.FontSize && below <= 0.25 * word.FontSize && word.X + word.Width / 2 > rule.Start && word.X + word.Width / 2 < rule.End) over.Add(index);
        }
        if (over.Count == 0 || Math.Abs(over.Min(index => words[index].X) - rule.Start) > 3 || Math.Abs(over.Max(index => words[index].Right) - rule.End) > 3) return false;
        foreach (var index in over) words[index] = words[index] with { Underline = true };
        return true;
    }

    /// <summary>
    /// Takes the pictures out of the flow that stand beside, behind or on other content of the page: one after the other,
    /// they would push everything below them down.
    /// </summary>
    private static List<FlowPicture> TakeFloating(List<FlowPicture> pictures, IReadOnlyList<Item> others)
    {
        var all = others.Concat(pictures.Select(Item.Of)).ToList();
        var floating = new List<FlowPicture>();
        foreach (var picture in pictures.ToArray())
        {
            double top = picture.Y, bottom = picture.Y + picture.Height, left = picture.X, right = picture.X + picture.Width;
            var beside = all.Where(item => !ReferenceEquals(item.Block, picture) && item.Block is not FlowRule &&
                Math.Min(bottom, item.Bottom) - Math.Max(top, item.Top) > 0.25 * Math.Min(picture.Height, item.Bottom - item.Top)).ToList();
            if (beside.Count == 0) continue;
            pictures.Remove(picture);
            floating.Add(new FlowPicture(picture.Png, picture.X, picture.Y, picture.Width, picture.Height)
            {
                Behind = beside.Any(item => item.Block is not FlowPicture && Math.Min(right, item.Right) - Math.Max(left, item.Left) > 2),
            });
        }
        // The flow needs something to hold on to.
        if (floating.Count > 0 && others.Count == 0 && pictures.Count == 0)
        {
            pictures.Add(floating[^1]);
            floating.RemoveAt(floating.Count - 1);
        }
        return floating;
    }

    /// <summary>
    /// Headings over the whole document: short paragraphs in a font clearly larger than the body text (the most used
    /// size) become Heading 1, 2, 3 by size; a short bold line in the body size becomes the next level.
    /// </summary>
    public static void MarkHeadings(IReadOnlyList<FlowPage> pages)
    {
        ArgumentNullException.ThrowIfNull(pages);
        var paragraphs = pages.SelectMany(page => Paragraphs(page.Blocks, false)).ToList();
        if (paragraphs.Count == 0) return;
        // The body size counts the text in tables too (a form is mostly tables), though a cell holds no heading.
        var body = pages.SelectMany(page => Paragraphs(page.Blocks, true)).SelectMany(paragraph => paragraph.Lines).SelectMany(line => line.Words)
            .GroupBy(word => Math.Round(word.FontSize * 2) / 2)
            .OrderByDescending(group => group.Sum(word => word.Text.Length)).First().Key;
        var candidates = paragraphs.Where(paragraph =>
        {
            var text = paragraph.Text.Trim();
            var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
            if (paragraph.Lines.Count > 3 || words > 20 || paragraph.Alignment == FlowAlignment.Right ||
                paragraph.Lines.Any(line => line.Fragments.Count > 1) || text.Count(char.IsDigit) > 4 ||
                text.Contains(':') || text.Count(char.IsLetter) < 3) return false;
            return paragraph.FontSize >= body * 1.15 ||
                   paragraph.Bold && paragraph.Lines.Count == 1 && words <= 12 && paragraph.FontSize >= body * 0.95 &&
                   text.Count(char.IsLetter) >= 4 && !text.EndsWith('.') && !text.EndsWith(',') &&
                   paragraph.SpaceBefore >= 0.3 * paragraph.FontSize;
        }).ToList();
        var sizes = candidates.Where(paragraph => paragraph.FontSize >= body * 1.15)
            .Select(paragraph => Math.Round(paragraph.FontSize * 2) / 2).Distinct().OrderDescending().ToList();
        foreach (var paragraph in candidates)
        {
            var index = sizes.IndexOf(Math.Round(paragraph.FontSize * 2) / 2);
            paragraph.HeadingLevel = Math.Min(3, index < 0 ? sizes.Count + 1 : index + 1);
        }

        static IEnumerable<FlowParagraph> Paragraphs(IEnumerable<FlowBlock> blocks, bool cells) => blocks.SelectMany(block => block switch
        {
            FlowParagraph paragraph => [paragraph],
            FlowColumns columns => columns.Columns.SelectMany(column => Paragraphs(column.Blocks, cells)),
            FlowTable table when cells || table.Beside => table.Cells.SelectMany(cell => Paragraphs(cell.Content, cells)),
            _ => [],
        });
    }

    // ---- Reading order -------------------------------------------------------------------------------------------

    private enum ItemKind
    {
        Text,
        Block,
    }

    /// <summary>Something to put in reading order: a piece of a text line, or a picture, table or rule.</summary>
    private sealed class Item
    {
        public ItemKind Kind { get; private init; }
        public double Left { get; private init; }
        public double Right { get; private init; }
        public double Top { get; private init; }
        public double Bottom { get; private init; }

        /// <summary>The part that must not be cut through: for text the middle of the glyphs, so lines set tightly
        /// still have a gap between them.</summary>
        public double CoreTop { get; private init; }

        public double CoreBottom { get; private init; }
        public double FontSize { get; private init; }
        public int LineId { get; private init; } = -1;
        public IReadOnlyList<FlowWord> Words { get; private init; } = [];
        public FlowBlock? Block { get; private init; }

        public static Item Of(IReadOnlyList<FlowWord> words, int lineId)
        {
            var middle = Median(words.Select(word => word.Middle));
            var height = Median(words.Select(word => word.Height));
            return new Item
            {
                Kind = ItemKind.Text, Words = words, LineId = lineId,
                Left = words.Min(word => word.X), Right = words.Max(word => word.Right),
                Top = words.Min(word => word.Y), Bottom = words.Max(word => word.Bottom),
                CoreTop = middle - height * 0.3, CoreBottom = middle + height * 0.3,
                FontSize = Median(words.Select(word => word.FontSize)),
            };
        }

        public static Item Of(FlowBlock block)
        {
            var (left, right) = block switch
            {
                FlowPicture picture => (picture.X, picture.X + picture.Width),
                FlowRule rule => (rule.Left, rule.Right),
                FlowTable table => (table.Columns[0], table.Columns[^1]),
                _ => throw new ArgumentOutOfRangeException(nameof(block)),
            };
            var (top, bottom) = block is FlowRule line ? (line.Y - 0.5, line.Y + 0.5) : (block.TopEdge, block.BottomEdge);
            return new Item
            {
                Kind = ItemKind.Block, Block = block, Left = left, Right = right,
                Top = top, Bottom = bottom, CoreTop = top, CoreBottom = bottom,
            };
        }
    }

    private abstract record Unit;

    /// <param name="Left">Left edge of the column the line was found in.</param>
    private sealed record LineUnit(FlowLine Line, double Left, double Right) : Unit;

    private sealed record BlockUnit(FlowBlock Block) : Unit;

    private sealed record ColumnsUnit(IReadOnlyList<(double Left, double Right, IReadOnlyList<Unit> Units)> Columns) : Unit
    {
        /// <summary>Written as a table of one row without lines instead of Word columns.</summary>
        public bool InTable { get; init; }
    }

    /// <summary>Lines of the words, split into pieces where the gap is much wider than a space.</summary>
    private static List<Item> TextItems(IEnumerable<FlowWord> words)
    {
        var items = new List<Item>();
        var id = 0;
        foreach (var line in GroupLines(words))
        {
            var fragment = new List<FlowWord> { line[0] };
            for (var index = 1; index < line.Count; index++)
            {
                var size = Math.Max(line[index - 1].FontSize, line[index].FontSize);
                if (line[index].X - line[index - 1].Right > Math.Max(6, 0.8 * size))
                {
                    items.Add(Item.Of(fragment, id));
                    fragment = [];
                }
                fragment.Add(line[index]);
            }
            items.Add(Item.Of(fragment, id++));
        }
        return items;
    }

    /// <summary>Words on the same line: their middles are close and they do not overlap each other.</summary>
    private static List<List<FlowWord>> GroupLines(IEnumerable<FlowWord> words)
    {
        var lines = new List<(List<FlowWord> Words, double Middle, double Height)>();
        foreach (var word in words.OrderBy(word => word.Middle).ThenBy(word => word.X))
        {
            var best = -1;
            var bestDistance = double.MaxValue;
            for (var index = lines.Count - 1; index >= Math.Max(0, lines.Count - 12); index--)
            {
                var (members, middle, height) = lines[index];
                var distance = Math.Abs(middle - word.Middle);
                if (distance > 0.4 * Math.Max(height, word.Height) || distance >= bestDistance) continue;
                if (members.Any(other => Math.Min(other.Right, word.Right) - Math.Max(other.X, word.X) > 0.3 * Math.Min(other.Width, word.Width)))
                    continue;
                best = index;
                bestDistance = distance;
            }
            if (best < 0)
            {
                lines.Add(([word], word.Middle, word.Height));
                continue;
            }
            var line = lines[best].Words;
            line.Add(word);
            lines[best] = (line, Median(line.Select(member => member.Middle)), Median(line.Select(member => member.Height)));
        }
        return lines.Select(line => line.Words.OrderBy(word => word.X).ToList()).ToList();
    }

    /// <summary>Recursive XY-cut (see the class summary). <paramref name="left"/>..<paramref name="right"/> is the
    /// column the items are in.</summary>
    private static List<Unit> Order(List<Item> items, double left, double right, bool allowColumns, Context context)
    {
        if (items.Count == 0) return [];
        var text = items.Where(item => item.Kind == ItemKind.Text).ToList();
        var allText = text.Count == items.Count;
        if (allText && text.Select(item => item.LineId).Distinct().Count() == 1)
            return [new LineUnit(MakeLine(text), left, right)];
        var size = text.Count > 0 ? Median(text.Select(item => item.FontSize)) : 10;
        var yGaps = Gaps(items.Select(item => (item.CoreTop, item.CoreBottom)), 0.01);
        var xGaps = ColumnGaps(items, Math.Max(8, size));
        if (xGaps.Count > 0)
        {
            var parts = Split(items, xGaps, item => item.Left);
            // Bullets and numbers belong to the text beside them: a column of markers only goes with the next one.
            if (context.TextFits) parts = WithMarkers(parts);
            if (parts.Count >= 2 && (yGaps.Count == 0 || AreColumns(parts, size, context.Book)))
            {
                var columns = parts.Select(part => (Left: part.Min(item => item.Left), Right: part.Max(item => item.Right), Items: part)).ToList();
                var height = items.Max(item => item.Bottom) - items.Min(item => item.Top);
                // Only running text goes on from one column into the next; other things side by side (boxes, a label and an
                // address) keep their places in a table without lines.
                if (allowColumns && columns.Count <= 4 && height >= 2.5 * size && columns.All(column => column.Right - column.Left >= 36) &&
                    (!context.TextFits || parts.All(IsProse)))
                    return [new ColumnsUnit([.. columns.Select(column => (column.Left, column.Right,
                        (IReadOnlyList<Unit>)Order(column.Items, column.Left, column.Right, false, context)))])];
                if (context.TextFits && columns.Count <= 12)
                    return [new ColumnsUnit([.. columns.Select((column, index) => (column.Left, Right: index + 1 < columns.Count ? columns[index + 1].Left : right,
                        (IReadOnlyList<Unit>)Order(column.Items, column.Left, column.Right, false, context)))]) { InTable = true }];
                return [.. columns.SelectMany(column => Order(column.Items, column.Left, column.Right, false, context))];
            }
        }
        if (yGaps.Count == 0) return Overlapping(items, left, right);
        var widest = yGaps.Max(gap => gap.End - gap.Start);
        var cuts = yGaps.Where(gap => gap.End - gap.Start >= widest - Math.Max(0.5, 0.15 * widest)).ToList();
        return [.. Split(items, cuts, item => item.CoreTop).SelectMany(part => Order(part, left, right, allowColumns, context))];
    }

    /// <summary>
    /// Where the first column goes on below the others (they ended early, or a picture did not fit any more), the cut at
    /// the gap above a heading in it puts the rest of it after the last column. It goes back into its column when its
    /// lines are as wide as that: two or more of them, so a short heading over the next set of columns stays where it is.
    /// </summary>
    private static List<Unit> FinishColumns(List<Unit> units)
    {
        for (var i = 0; i < units.Count; i++)
        {
            if (units[i] is not ColumnsUnit { Columns: var columns }) continue;
            var (left, right, first) = columns[0];
            var end = i + 1;
            while (end < units.Count && Inside(units[end])) end++;
            var rest = units.GetRange(i + 1, end - i - 1);
            if (rest.OfType<LineUnit>().Count(unit => unit.Line.Right - unit.Line.Left >= 0.9 * (right - left)) < 2) continue;
            units[i] = new ColumnsUnit([(left, right, [.. first, .. rest.Select(unit => unit is LineUnit line ? new LineUnit(line.Line, left, right) : unit)]),
                .. columns.Skip(1)]);
            units.RemoveRange(i + 1, rest.Count);

            bool Inside(Unit unit)
            {
                var (from, to) = unit switch
                {
                    LineUnit line => (line.Line.Left, line.Line.Right),
                    BlockUnit block when Item.Of(block.Block) is var item => (item.Left, item.Right),
                    _ => (double.MinValue, double.MaxValue),
                };
                return from >= left - 2 && to <= right + 2;
            }
        }
        return units;
    }

    /// <summary>
    /// Whether the parts on either side of vertical gaps are columns, read one after the other. They are not when
    /// their lines pair up row by row (a form or a table without lines: label and value belong together), unless both
    /// sides are running text, whose lines pair up too when the columns share a baseline grid.
    /// </summary>
    private static bool AreColumns(IReadOnlyList<List<Item>> parts, double size, bool book)
    {
        for (var index = 0; index + 1 < parts.Count; index++)
        {
            var a = LineMiddles(parts[index]);
            var b = LineMiddles(parts[index + 1]);
            if (a.Count == 0 || b.Count == 0) continue;
            // A single line beside a few others is a label and its value, or a word sticking out of a block.
            if (a.Count < 2 || b.Count < 2) return false;
            // Bullets and numbers belong to the text beside them, however many lines each item has.
            if (book && parts[index].All(item => item.Kind == ItemKind.Text && item.Words.Count == 1 && IsMarker(item.Words[0].Text))) return false;
            var tolerance = 0.35 * size;
            var pairedA = a.Count(middle => b.Any(other => Math.Abs(middle - other) <= tolerance)) / (double)a.Count;
            var pairedB = b.Count(middle => a.Any(other => Math.Abs(middle - other) <= tolerance)) / (double)b.Count;
            if (pairedA >= 0.7 && pairedB >= 0.7 && !(IsProse(parts[index]) && IsProse(parts[index + 1]))) return false;
        }
        return true;

        static bool IsMarker(string text) => text is "•" or "●" or "○" or "▪" or "■" or "◦" or "‣" or "–" or "\uF0B7" or "\uF0A7" ||
            text.Length is >= 2 and <= 4 && text[^1] is ('.' or ')') && (text[..^1].All(char.IsAsciiDigit) || text.Length == 2 && char.IsAsciiLetter(text[0]));

        static List<double> LineMiddles(List<Item> part) => [.. part.Where(item => item.Kind == ItemKind.Text)
            .GroupBy(item => item.LineId).Select(line => Median(line.SelectMany(item => item.Words).Select(word => word.Middle)))];

    }

    /// <summary>Puts a part that holds nothing but list markers together with the part after it.</summary>
    private static List<List<Item>> WithMarkers(List<List<Item>> parts)
    {
        var result = new List<List<Item>>();
        for (var index = 0; index < parts.Count; index++)
        {
            if (index + 1 < parts.Count && parts[index].Count > 0 &&
                parts[index].All(item => item.Kind == ItemKind.Text && item.Words.All(word => IsBullet(word.Text) || IsMarker(word.Text, true))))
                parts[index + 1] = [.. parts[index], .. parts[index + 1]];
            else result.Add(parts[index]);
        }
        return result;
    }

    /// <summary>A bullet of any shape, also from a symbol font (private use area).</summary>
    private static bool IsBullet(string text) =>
        text.Length == 1 && (text[0] is '❑' or '❒' or '➢' or '➤' or '►' or '▶' or '◆' or '◇' or '✓' or '✔' or '❖' or '♦' or '\u2219' ||
                             text[0] is >= '\uF000' and <= '\uF0FF');

    private static bool IsProse(List<Item> part)
    {
        var lines = part.Where(item => item.Kind == ItemKind.Text).GroupBy(item => item.LineId).ToList();
        return lines.Count >= 3 && lines.Sum(line => line.Sum(item => item.Words.Count)) >= 4.0 * lines.Count;
    }

    /// <summary>Items that overlap without a gap to cut at: pictures and tables by their top, each text line as one.</summary>
    private static List<Unit> Overlapping(List<Item> items, double left, double right)
    {
        var size = Median(items.Where(item => item.Kind == ItemKind.Text).Select(item => item.FontSize).DefaultIfEmpty(10));
        var lines = new List<List<Item>>();
        foreach (var line in items.Where(item => item.Kind == ItemKind.Text).GroupBy(item => item.LineId)
                     .Select(group => group.ToList()).OrderBy(group => Median(group.Select(item => (item.CoreTop + item.CoreBottom) / 2))))
        {
            // A superscript or a raised word beside a line belongs to it.
            var previous = lines.LastOrDefault();
            if (previous is not null &&
                Math.Abs(Middle(previous) - Middle(line)) <= 0.6 * size &&
                !line.Any(item => previous.Any(other => Math.Min(other.Right, item.Right) > Math.Max(other.Left, item.Left))))
                previous.AddRange(line);
            else
                lines.Add(line);
        }
        return [.. items.Where(item => item.Kind == ItemKind.Block).Select(item => (Top: item.Top, Unit: (Unit)new BlockUnit(item.Block!)))
            .Concat(lines.Select(line => (Top: line.Min(item => item.Top), Unit: (Unit)new LineUnit(MakeLine(line), left, right))))
            .OrderBy(entry => entry.Top).Select(entry => entry.Unit)];

        static double Middle(List<Item> line) => Median(line.Select(item => (item.CoreTop + item.CoreBottom) / 2));
    }

    /// <summary>One line from its pieces; pieces closer than about a word space apart are one piece.</summary>
    private static FlowLine MakeLine(IEnumerable<Item> pieces)
    {
        var fragments = new List<List<FlowWord>>();
        foreach (var piece in pieces.OrderBy(item => item.Left))
        {
            var last = fragments.LastOrDefault();
            var gap = last is null ? double.MaxValue : piece.Left - last.Max(word => word.Right);
            if (last is not null && gap < 1.2 * Math.Max(piece.FontSize, last.Max(word => word.FontSize)))
                last.AddRange(piece.Words);
            else
                fragments.Add([.. piece.Words]);
        }
        return new FlowLine(fragments);
    }

    /// <summary>Vertical gaps through all the items: at least <paramref name="minimum"/> wide between text, or a few
    /// points beside a picture, table or rule (no word space is there to mistake for a column gap).</summary>
    private static List<(double Start, double End)> ColumnGaps(List<Item> items, double minimum)
    {
        var sorted = items.OrderBy(item => item.Left).ToList();
        var gaps = new List<(double Start, double End)>();
        var end = sorted[0].Right;
        var block = sorted[0].Kind == ItemKind.Block;
        foreach (var item in sorted.Skip(1))
        {
            var width = item.Left - end;
            if (width >= minimum || width >= 4 && (block || item.Kind == ItemKind.Block)) gaps.Add((end, item.Left));
            if (item.Right > end) (end, block) = (item.Right, item.Kind == ItemKind.Block);
            else if (Math.Abs(item.Right - end) < 0.01) block |= item.Kind == ItemKind.Block;
        }
        return gaps;
    }

    private static List<(double Start, double End)> Gaps(IEnumerable<(double Start, double End)> spans, double minimum)
    {
        var sorted = spans.OrderBy(span => span.Start).ToList();
        var gaps = new List<(double Start, double End)>();
        if (sorted.Count == 0) return gaps;
        var end = sorted[0].End;
        foreach (var span in sorted.Skip(1))
        {
            if (span.Start - end >= minimum) gaps.Add((end, span.Start));
            end = Math.Max(end, span.End);
        }
        return gaps;
    }

    private static List<List<Item>> Split(List<Item> items, IReadOnlyList<(double Start, double End)> gaps, Func<Item, double> key)
    {
        var parts = Enumerable.Range(0, gaps.Count + 1).Select(_ => new List<Item>()).ToList();
        foreach (var item in items)
            parts[gaps.Count(gap => key(item) >= gap.End - 1e-6)].Add(item);
        return [.. parts.Where(part => part.Count > 0)];
    }

    // ---- Paragraphs --------------------------------------------------------------------------------------------------

    private sealed record Context(RenderedPage Rendered, double Width, double Height, bool Book, bool TextFits)
    {
        /// <summary>Every line of the cell being read ends at the same right edge.</summary>
        public bool RightAligned { get; init; }
    }

    private static List<FlowBlock> Blocks(IReadOnlyList<Unit> units, Context context, bool shade)
    {
        var blocks = new List<FlowBlock>();
        List<FlowLine>? lines = null;
        double? until = null;
        double left = 0, right = 0;
        for (var at = 0; at < units.Count; at++)
        {
            var unit = units[at];
            switch (unit)
            {
                case LineUnit line:
                    // Text beside a picture ends before the column does: its own longest line is its edge.
                    if (context.TextFits && lines is not null && right == line.Right && Edge(at) is var edge && edge < right - 12 &&
                        lines[^1].Words.Count() >= 6 && (lines.Count > 1 || MarkerTextStart(lines[0]) is not null) | char.IsLower(line.Line.Words.First().Text[0]) &&
                        !IsValue(line.Line) && Continues(lines, line.Line, edge, true))
                    {
                        lines.Add(line.Line);
                        until = edge;
                        continue;
                    }
                    if (lines is not null && Math.Abs(left - line.Left) < 1 && Math.Abs(right - line.Right) < 1 &&
                        !(context.TextFits && (context.RightAligned || IsValue(lines[^1]) || IsValue(line.Line))) && Continues(lines, line.Line, right, context.TextFits))
                    {
                        lines.Add(line.Line);
                        continue;
                    }
                    Flush();
                    (lines, left, right) = ([line.Line], line.Left, line.Right);
                    break;
                case BlockUnit block:
                    Flush();
                    blocks.Add(block.Block);
                    break;
                case ColumnsUnit { InTable: true } beside:
                    Flush();
                    blocks.Add(SideBySide(beside, context, shade));
                    break;
                case ColumnsUnit columns:
                    Flush();
                    blocks.Add(new FlowColumns([.. columns.Columns.Select(column =>
                        new FlowColumn(column.Left, column.Right, Blocks(column.Units, context, shade)))]));
                    break;
            }
        }
        Flush();
        return blocks;

        void Flush()
        {
            if (lines is not null) blocks.Add(MakeParagraph(lines, left, until ?? right, context, shade));
            (lines, until) = (null, null);
        }

        // Where the longest line around the one at this place ends.
        double Edge(int at)
        {
            var own = (LineUnit)units[at];
            double result = 0;
            int first = at, last = at;
            while (first > 0 && Beside(units[first - 1])) first--;
            while (last + 1 < units.Count && Beside(units[last + 1])) last++;
            for (var index = first; index <= last; index++) result = Math.Max(result, ((LineUnit)units[index]).Line.Right);
            return last - first >= 2 ? result : double.MaxValue;

            bool Beside(Unit other) => other is LineUnit line && line.Left == own.Left && line.Right == own.Right;
        }
    }

    /// <summary>A number, an amount or a date without words: one value under the other, never one sentence.</summary>
    private static bool IsValue(FlowLine line) => line.Text.Any(char.IsDigit) && !line.Text.Any(char.IsLetter);

    /// <summary>The parts of the page that stand beside each other, as a table of one row without lines.</summary>
    private static FlowTable SideBySide(ColumnsUnit unit, Context context, bool shade)
    {
        var contents = unit.Columns.Select(column => Blocks(column.Units, context with { RightAligned = false }, shade)).ToList();
        var top = contents.SelectMany(content => content).Min(block => block.TopEdge);
        var bottom = contents.SelectMany(content => content).Max(block => block.BottomEdge);
        foreach (var content in contents) Space(content, top, fits: true);
        return new FlowTable([.. unit.Columns.Select(column => column.Left), Math.Max(unit.Columns[^1].Right, unit.Columns[^1].Left + 1)], [top, bottom],
            [.. contents.Select((content, index) => new FlowCell(0, index, 1, 1, content, false, false, false, false, null, FlowVerticalAlignment.Top, 0, 0))]) { Beside = true };
    }

    /// <summary>Makes the content of a cell as low as the cell, so that Word does not make the row taller: less space
    /// between the lines first, then lower lines.</summary>
    internal static void Squeeze(IReadOnlyList<FlowBlock> content, double room)
    {
        var excess = content.Sum(block => block.SpaceBefore + block.BottomEdge - block.TopEdge) + content[^1].SpaceAfter - room;
        if (excess <= 0) return;
        Take(content[^1].SpaceAfter, left => content[^1].SpaceAfter = left);
        foreach (var block in content.Reverse())
            Take(block.SpaceBefore, left => block.SpaceBefore = left);
        var lines = content.OfType<FlowParagraph>().ToList();
        var height = lines.Sum(line => line.BottomEdge - line.TopEdge);
        if (excess > 0 && height > 0)
            foreach (var line in lines) line.Squeezed *= Math.Max(0.75, 1 - excess / height);

        void Take(double space, Action<double> set)
        {
            var taken = Math.Min(space, Math.Max(0, excess));
            excess -= taken;
            set(space - taken);
        }
    }

    /// <summary>Whether <paramref name="next"/> continues the paragraph of <paramref name="lines"/> (see the class summary).</summary>
    /// <param name="hanging">A list marker may stand far from its text.</param>
    private static bool Continues(IReadOnlyList<FlowLine> lines, FlowLine next, double right, bool hanging = false)
    {
        var last = lines[^1];
        var marked = hanging && lines.Count == 1 && last.Fragments is [{ Count: 1 }, _] && MarkerTextStart(last) is not null;
        if (last.Fragments.Count > (marked ? 2 : 1) || next.Fragments.Count > 1) return false;
        var size = last.FontSize;
        if (next.FontSize < size * 0.87 || next.FontSize > size * 1.15 || next.Bold != last.Bold) return false;
        var pitch = next.Middle - last.Middle;
        if (pitch < 0.6 * size || pitch > 1.75 * size) return false;
        if (lines.Count >= 2)
        {
            var before = lines[^1].Middle - lines[^2].Middle;
            if (Math.Abs(pitch - before) > 0.2 * before + 0.6) return false;
        }
        var first = next.Words.First();
        if (IsMarker(first.Text, next.Words.Skip(1).Any())) return false;
        // The last line was full: the next word would not have fitted after it.
        if (last.Right + 0.28 * size + first.Width <= right + 1) return false;
        // ...and it filled most of the column (in a narrow column, a long next word says little).
        var start = lines.Count >= 2 ? lines[1].Left : lines[0].Left;
        if (last.Right - start < 0.6 * (right - start)) return false;
        var body = lines.Count >= 2 ? lines[1].Left : MarkerTextStart(lines[0]) ?? lines[0].Left;
        if (Math.Abs(next.Left - body) <= 2.5) return true;
        // An indented first line.
        return lines.Count == 1 && next.Left < lines[0].Left && lines[0].Left - next.Left <= 4 * size;
    }

    private static FlowParagraph MakeParagraph(List<FlowLine> lines, double left, double right, Context context, bool shade)
    {
        var first = lines[0];
        var markerStart = MarkerTextStart(first);
        var body = lines.Count >= 2 ? lines.Skip(1).Min(line => line.Left) : markerStart ?? first.Left;
        var size = first.FontSize;
        var spacing = 1.0;
        if (lines.Count >= 2)
        {
            if (context.TextFits)
                spacing = Math.Clamp((lines[^1].Baseline - first.Baseline) / lines.Skip(1).Sum(line => line.Box.Above + line.Box.Below), 0.6, 3);
            else
                spacing = Math.Clamp(Median(lines.Skip(1).Select((line, index) => line.Middle - lines[index].Middle)) / (FlowParagraph.LineBox * size), 0.8, 3);
        }
        string? fill = null;
        if (shade)
        {
            var pad = 0.3 * size;
            fill = ExcelTableGrid.SampleFill(context.Rendered,
                Math.Max(0, lines.Min(line => line.Left) - pad) / context.Width, Math.Max(0, first.Top - pad) / context.Height,
                Math.Min(context.Width, lines.Max(line => line.Right) + pad) / context.Width,
                Math.Min(context.Height, lines[^1].Bottom + pad) / context.Height);
        }
        return new FlowParagraph(lines, left, right)
        {
            Alignment = context.RightAligned && lines.Count == 1 && first.Fragments.Count == 1 ? FlowAlignment.Right : Alignment(lines, left, right),
            BodyLeft = body,
            FirstLeft = first.Left,
            Marker = markerStart is not null,
            LineSpacing = spacing,
            Tight = context.TextFits,
            Fill = fill,
        };
    }

    private static FlowAlignment Alignment(IReadOnlyList<FlowLine> lines, double left, double right)
    {
        var center = (left + right) / 2;
        if (lines.Count == 1)
        {
            var line = lines[0];
            if (line.Fragments.Count > 1 || line.Left <= left + 6) return FlowAlignment.Left;
            if (Math.Abs(line.Center - center) <= Math.Max(2, 0.01 * (right - left))) return FlowAlignment.Center;
            return right - line.Right <= 2 ? FlowAlignment.Right : FlowAlignment.Left;
        }
        // Lines continue each other only from the same left edge, so a longer paragraph is left aligned or justified:
        // justified when every line but the last ends at the right edge.
        var full = lines.Take(lines.Count - 1).ToList();
        return full.Count >= 2 && full.All(line => right - line.Right <= 1.5) ? FlowAlignment.Justify : FlowAlignment.Left;
    }

    /// <summary>Where the text after a list marker starts, when the line begins with one.</summary>
    private static double? MarkerTextStart(FlowLine line)
    {
        var words = line.Fragments[0];
        if (words.Count >= 2 && IsMarker(words[0].Text, true)) return words[1].X;
        if (line.Fragments.Count >= 2 && words.Count == 1 && IsMarker(words[0].Text, true)) return line.Fragments[1][0].X;
        return null;
    }

    private static bool IsMarker(string text, bool followed) => followed && ListMarker().IsMatch(text);

    [GeneratedRegex(@"^(?:[•●○■□▪▫◦‣∙·\-–—*]|\(?\d{1,3}[.)]|\(?[a-z][.)]|\(?(?:i|ii|iii|iv|v|vi|vii|viii|ix|x)[.)])$", RegexOptions.CultureInvariant)]
    private static partial Regex ListMarker();

    /// <summary>The gaps above each block, from <paramref name="top"/> for the first one; columns and their blocks too.</summary>
    /// <param name="fits">Where a block starts above the end of the one before it, its line gets lower; the gaps below
    /// make up for what is left of the difference.</param>
    internal static void Space(IReadOnlyList<FlowBlock> blocks, double top, bool fits = false)
    {
        var previous = top;
        foreach (var block in blocks)
        {
            if (fits && block is FlowParagraph { Lines.Count: 1 } line)
            {
                line.Squeezed = 1;
                if (line.TopEdge < previous)
                    line.Squeezed = Math.Clamp((line.Lines[0].Baseline - previous) / line.Lines[0].Box.Above, 0.7, 1);
            }
            block.SpaceBefore = Math.Max(0, block.TopEdge - previous);
            previous = fits ? Math.Max(previous, block.TopEdge) + block.BottomEdge - block.TopEdge : block.BottomEdge;
            if (block is FlowColumns columns)
                foreach (var column in columns.Columns)
                    Space(column.Blocks, columns.TopEdge, fits);
        }
    }

    // ---- Tables ------------------------------------------------------------------------------------------------------

    /// <param name="Coordinate">y of a horizontal rule, x of a vertical one.</param>
    private sealed record Rule(bool Horizontal, double Coordinate, double Start, double End)
    {
        public double Length => End - Start;
    }

    private sealed record Grid(double[] Xs, double[] Ys, IReadOnlyList<Rule> Rules)
    {
        public bool Contains(double x, double y) => x >= Xs[0] - 1 && x <= Xs[^1] + 1 && y >= Ys[0] - 1 && y <= Ys[^1] + 1;

        /// <summary>Whether a rule covers most of the edge from <paramref name="from"/> to <paramref name="to"/>.</summary>
        public bool HasEdge(bool horizontal, double coordinate, double from, double to)
        {
            var covered = Rules.Where(rule => rule.Horizontal == horizontal && Math.Abs(rule.Coordinate - coordinate) <= 2)
                .Select(rule => (Start: Math.Max(from, rule.Start), End: Math.Min(to, rule.End)))
                .Where(span => span.End > span.Start).OrderBy(span => span.Start).ToList();
            double total = 0, end = from;
            foreach (var span in covered)
            {
                if (span.End <= end) continue;
                total += span.End - Math.Max(end, span.Start);
                end = span.End;
            }
            return total >= 0.6 * (to - from);
        }
    }

    /// <summary>Connected horizontal and vertical rules with at least two of each; a frame around a large part of the
    /// page, or around another grid, is not a table (what is inside flows as usual).</summary>
    private static List<Grid> FindTables(IReadOnlyList<Rule> rules, double width, double height)
    {
        var horizontal = rules.Where(rule => rule.Horizontal && rule.Length >= 4).ToArray();
        var vertical = rules.Where(rule => !rule.Horizontal && rule.Length >= 4).ToArray();
        if (horizontal.Length < 2 || vertical.Length < 2) return [];
        var parent = Enumerable.Range(0, horizontal.Length + vertical.Length).ToArray();
        for (var h = 0; h < horizontal.Length; h++)
        for (var v = 0; v < vertical.Length; v++)
            if (vertical[v].Coordinate >= horizontal[h].Start - 2 && vertical[v].Coordinate <= horizontal[h].End + 2 &&
                horizontal[h].Coordinate >= vertical[v].Start - 2 && horizontal[h].Coordinate <= vertical[v].End + 2)
                parent[Find(h)] = Find(horizontal.Length + v);

        var grids = new List<Grid>();
        foreach (var component in Enumerable.Range(0, parent.Length).GroupBy(Find))
        {
            var members = component.Select(index => index < horizontal.Length ? horizontal[index] : vertical[index - horizontal.Length]).ToList();
            var xs = Cluster(members.Where(rule => !rule.Horizontal).Select(rule => rule.Coordinate));
            var ys = Cluster(members.Where(rule => rule.Horizontal).Select(rule => rule.Coordinate));
            if (xs.Length < 2 || ys.Length < 2) continue;
            double w = xs[^1] - xs[0], h = ys[^1] - ys[0];
            if (w < 24 || h < 8) continue;
            if (xs.Length == 2 && ys.Length == 2 && w * h > 0.35 * width * height) continue;
            grids.Add(new Grid(xs, ys, members));
        }
        return [.. grids.Where(grid => !grids.Any(other => !ReferenceEquals(other, grid) &&
            grid.Contains((other.Xs[0] + other.Xs[^1]) / 2, (other.Ys[0] + other.Ys[^1]) / 2) &&
            (other.Xs[^1] - other.Xs[0]) * (other.Ys[^1] - other.Ys[0]) < (grid.Xs[^1] - grid.Xs[0]) * (grid.Ys[^1] - grid.Ys[0])))];

        int Find(int value)
        {
            while (parent[value] != value) value = parent[value] = parent[parent[value]];
            return value;
        }

        static double[] Cluster(IEnumerable<double> values)
        {
            var groups = new List<List<double>>();
            foreach (var value in values.Order())
            {
                if (groups.Count > 0 && value - groups[^1].Average() <= 2) groups[^1].Add(value);
                else groups.Add([value]);
            }
            return [.. groups.Select(group => group.Average())];
        }
    }

    /// <summary>The cells of a grid: a cell extends right and down as long as no rule closes it.</summary>
    private static FlowTable BuildTable(Grid grid, IReadOnlyList<FlowWord> words, IReadOnlyList<FlowPicture> pictures, Context context)
    {
        var (xs, ys) = (grid.Xs, grid.Ys);
        int rows = ys.Length - 1, columns = xs.Length - 1;
        var taken = new bool[rows, columns];
        var cells = new List<FlowCell>();
        for (var row = 0; row < rows; row++)
        for (var column = 0; column < columns; column++)
        {
            if (taken[row, column]) continue;
            var span = 1;
            while (column + span < columns && !taken[row, column + span] && !grid.HasEdge(false, xs[column + span], ys[row], ys[row + 1]))
                span++;
            var rowSpan = 1;
            while (row + rowSpan < rows &&
                   Enumerable.Range(column, span).All(c => !taken[row + rowSpan, c] && !grid.HasEdge(true, ys[row + rowSpan], xs[c], xs[c + 1])) &&
                   Enumerable.Range(column + 1, span - 1).All(c => !grid.HasEdge(false, xs[c], ys[row + rowSpan], ys[row + rowSpan + 1])))
                rowSpan++;
            for (var r = row; r < row + rowSpan; r++)
            for (var c = column; c < column + span; c++)
                taken[r, c] = true;
            double left = xs[column], right = xs[column + span], top = ys[row], bottom = ys[row + rowSpan];
            bool Inside(double x, double y) => x >= left && x < right && y >= top && y < bottom;
            var cellWords = words.Where(word => Inside(word.X + word.Width / 2, word.Middle)).ToList();
            var cellPictures = pictures.Where(picture => Inside(picture.X + picture.Width / 2, picture.Y + picture.Height / 2)).ToList();
            var padding = cellWords.Count > 0 ? Math.Clamp(cellWords.Min(word => word.X) - left, 1, 6) : 2;
            var items = TextItems(cellWords);
            var ends = items.GroupBy(item => item.LineId).Select(line => (Left: line.Min(item => item.Left), Right: line.Max(item => item.Right))).ToList();
            var cellContext = context with
            {
                RightAligned = context.TextFits && ends.Count >= 2 && ends.Max(line => line.Right) - ends.Min(line => line.Right) <= 1.5 &&
                    ends.Max(line => line.Left) - ends.Min(line => line.Left) > 3,
            };
            items.AddRange(cellPictures.Select(Item.Of));
            // Numbers often stand right at the border: the room on the right is what the text leaves, not what is on the left.
            var rightPadding = context.TextFits && cellWords.Count > 0 ? Math.Clamp(right - cellWords.Max(word => word.Right), 0, padding) : padding;
            var content = Blocks(Order(items, left + padding, right - rightPadding, false, cellContext), cellContext, shade: false);
            var alignment = FlowVerticalAlignment.Top;
            if (content.Count > 0)
            {
                Space(content, content[0].TopEdge, context.TextFits);
                var inkTop = cellWords.Select(word => word.Y).Concat(cellPictures.Select(picture => picture.Y)).Min();
                var inkBottom = cellWords.Select(word => word.Bottom).Concat(cellPictures.Select(picture => picture.Y + picture.Height)).Max();
                double above = inkTop - top, below = bottom - inkBottom;
                if (below < above - 4) alignment = FlowVerticalAlignment.Bottom;
                else if (above > 3 && Math.Abs(above - below) <= Math.Max(3, 0.15 * (bottom - top))) alignment = FlowVerticalAlignment.Center;
                if (context.TextFits)
                {
                    // Text that only happens to end near the bottom of a tall cell stays where it starts.
                    if (alignment == FlowVerticalAlignment.Bottom && inkBottom - inkTop > 0.5 * (bottom - top)) alignment = FlowVerticalAlignment.Top;
                    if (alignment == FlowVerticalAlignment.Center && inkBottom - inkTop > 0.6 * (bottom - top)) alignment = FlowVerticalAlignment.Top;
                    if (alignment == FlowVerticalAlignment.Center)
                    {
                        // Word centres the line boxes, not the ink.
                        var lower = content[0].TopEdge - top - (bottom - content[^1].BottomEdge);
                        (content[0].SpaceBefore, content[^1].SpaceAfter) = (Math.Max(0, lower), Math.Max(0, -lower));
                    }
                    if (alignment == FlowVerticalAlignment.Top) Space(content, top, fits: true);
                    else if (alignment == FlowVerticalAlignment.Bottom) content[^1].SpaceAfter = Math.Max(0, bottom - content[^1].BottomEdge);
                    Squeeze(content, bottom - top - 0.5);
                }
            }
            cells.Add(new FlowCell(row, column, rowSpan, span, content,
                grid.HasEdge(true, top, left, right), grid.HasEdge(false, left, top, bottom),
                grid.HasEdge(true, bottom, left, right), grid.HasEdge(false, right, top, bottom),
                ExcelTableGrid.SampleFill(context.Rendered, (left + 1) / context.Width, (top + 1) / context.Height,
                    (right - 1) / context.Width, (bottom - 1) / context.Height),
                alignment, padding, context.TextFits ? 0 : padding));
        }
        return new FlowTable(xs, ys, cells);
    }

    // ---- Helpers -----------------------------------------------------------------------------------------------------

    /// <summary>The words of a piece of a line with a space between them, none where the PDF set them touching.</summary>
    internal static string Join(IReadOnlyList<FlowWord> words)
    {
        var builder = new StringBuilder();
        for (var index = 0; index < words.Count; index++)
        {
            if (index > 0 && words[index - 1].IsApart(words[index])) builder.Append(' ');
            builder.Append(words[index].Text);
        }
        return builder.ToString();
    }

    internal static double Median(IEnumerable<double> values)
    {
        var sorted = values.Order().ToArray();
        return sorted.Length == 0 ? 0 : sorted.Length % 2 == 1 ? sorted[sorted.Length / 2] : (sorted[sorted.Length / 2 - 1] + sorted[sorted.Length / 2]) / 2;
    }
}
