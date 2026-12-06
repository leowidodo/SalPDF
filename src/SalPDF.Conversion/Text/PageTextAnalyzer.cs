// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Text.RegularExpressions;
using SalPDF.Engine;

namespace SalPDF.Conversion.Text;

/// <summary>A table grid in points: the x of every column edge and the y of every row edge, left to right and top to bottom.</summary>
public sealed record TableGrid(IReadOnlyList<double> ColumnEdges, IReadOnlyList<double> RowEdges);

/// <summary>
/// Turns the text of one page (its text layer or OCR) into "Extract text" blocks: words with positions, paragraphs in the
/// engine's reading order, tables (words inside a ruled grid become cells, not paragraphs) and the key–value pairs
/// printed on the page.
/// </summary>
public static partial class PageTextAnalyzer
{
    /// <param name="number">1-based page number.</param>
    /// <param name="tables">Grids found on the page (ruling lines), in points.</param>
    public static ExtractedPage Analyze(int number, StructuredTextPage text, TextSource source, IReadOnlyList<TableGrid> tables,
        IReadOnlyList<PdfImageInfo> images, bool findKeyValues = true)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(tables);
        ArgumentNullException.ThrowIfNull(images);

        // Words of each engine line, kept with the block they came from.
        var blocks = text.Blocks.Select(block => block.Lines.Select(Words).Where(words => words.Count > 0).ToList())
            .Where(lines => lines.Count > 0).ToList();

        // Tables: every word whose centre is in a cell belongs to the table. A grid with fewer than 2 rows or columns is a frame.
        var found = new List<(ExtractedTable Table, HashSet<ExtractedWord> Words)>();
        foreach (var grid in tables.Where(g => g.ColumnEdges.Count >= 3 && g.RowEdges.Count >= 3))
        {
            var taken = new HashSet<ExtractedWord>(ReferenceEqualityComparer.Instance);
            var cells = new Dictionary<(int Row, int Column), List<(ExtractedWord Word, int Line)>>();
            var lineNumber = 0;
            foreach (var line in blocks.SelectMany(lines => lines))
            {
                lineNumber++;
                foreach (var word in line)
                {
                    var cx = (word.Box.Left + word.Box.Right) / 2;
                    var cy = (word.Box.Top + word.Box.Bottom) / 2;
                    var column = Slot(grid.ColumnEdges, cx);
                    var row = Slot(grid.RowEdges, cy);
                    if (column < 0 || row < 0) continue;
                    taken.Add(word);
                    if (!cells.TryGetValue((row, column), out var list)) cells[(row, column)] = list = [];
                    list.Add((word, lineNumber));
                }
            }
            if (taken.Count == 0) continue;
            var extractedCells = cells.OrderBy(c => c.Key.Row).ThenBy(c => c.Key.Column).Select(c => new ExtractedCell(c.Key.Row, c.Key.Column,
                string.Join(" ", c.Value.GroupBy(w => w.Line).Select(g => string.Join(" ", g.Select(w => w.Word.Text)))),
                new Box(grid.ColumnEdges[c.Key.Column], grid.RowEdges[c.Key.Row], grid.ColumnEdges[c.Key.Column + 1], grid.RowEdges[c.Key.Row + 1])))
                .ToList();
            var box = new Box(grid.ColumnEdges[0], grid.RowEdges[0], grid.ColumnEdges[^1], grid.RowEdges[^1]);
            found.Add((new ExtractedTable(box, grid.RowEdges.Count - 1, grid.ColumnEdges.Count - 1, extractedCells), taken));
        }
        var inTables = new HashSet<ExtractedWord>(found.SelectMany(t => t.Words), ReferenceEqualityComparer.Instance);

        // Paragraphs: the engine's blocks without the table words.
        var paragraphs = new List<ExtractedParagraph>();
        foreach (var block in blocks)
        {
            var lines = block.Select(words => words.Where(w => !inTables.Contains(w)).ToList()).Where(words => words.Count > 0)
                .Select(words => new ExtractedLine(string.Join(" ", words.Select(w => w.Text)), Union(words.Select(w => w.Box)), words)).ToList();
            if (lines.Count == 0) continue;
            paragraphs.Add(new ExtractedParagraph(string.Join("\n", lines.Select(l => l.Text)), Union(lines.Select(l => l.Box)), lines));
        }

        // Reading order: each table goes before the first paragraph that starts below its top.
        var ordered = new List<PageBlock>(paragraphs.Select(p => (PageBlock)new ParagraphBlock(p)));
        foreach (var (table, _) in found.OrderBy(t => t.Table.Box.Top))
        {
            var at = ordered.FindIndex(b => b is ParagraphBlock && b.Box.Top >= table.Box.Top - 1);
            ordered.Insert(at < 0 ? ordered.Count : at, new TableBlock(table));
        }

        var keyValues = findKeyValues ? FindKeyValues(paragraphs, found.Select(t => t.Table)) : [];
        var pictures = images.Select(i => new ExtractedImage(Box.Of(i.Bounds), i.PixelWidth, i.PixelHeight)).ToList();
        var size = text.PageSize;
        var actualSource = source != TextSource.None && ordered.Count == 0 ? TextSource.None : source;
        return new ExtractedPage(number, size.Width, size.Height, actualSource, ordered, keyValues, pictures);
    }

    /// <summary>Whether a page has text worth keeping (scans with a few stray characters have not).</summary>
    public static bool HasText(StructuredTextPage text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var count = 0;
        foreach (var ch in text.Blocks.SelectMany(b => b.Lines).SelectMany(l => l.Chars))
            if (!string.IsNullOrWhiteSpace(ch.Text) && ++count >= 3) return true;
        return false;
    }

    /// <summary>The words of a line: characters split at spaces and at gaps wider than a third of the font size.</summary>
    internal static List<ExtractedWord> Words(TextLine line)
    {
        var words = new List<ExtractedWord>();
        var text = new System.Text.StringBuilder();
        Box? box = null;
        var previousRight = double.NaN;
        foreach (var ch in line.Chars)
        {
            var value = ValueNormalizer.CleanText(ch.Text);
            var bounds = Box.Of(ch.Bounds);
            var gap = !double.IsNaN(previousRight) && bounds.Left - previousRight > Math.Max(1, ch.FontSize / 3);
            if (string.IsNullOrWhiteSpace(value) || gap) Flush();
            if (!string.IsNullOrWhiteSpace(value))
            {
                text.Append(value.Trim());
                box = box is { } b ? b.Union(bounds) : bounds;
                previousRight = bounds.Right;
            }
        }
        Flush();
        return words;

        void Flush()
        {
            if (text.Length > 0 && box is { } b) words.Add(new ExtractedWord(text.ToString(), Round(b)));
            text.Clear();
            box = null;
            previousRight = double.NaN;
        }
    }

    /// <summary>
    /// Labels and values: "Label: value" (also several on one line, separated by wide gaps), a label and a value far apart
    /// on one line ("Total      Rp 1.250.000"), and table rows of exactly two cells whose first is a label.
    /// </summary>
    internal static List<KeyValue> FindKeyValues(IEnumerable<ExtractedParagraph> paragraphs, IEnumerable<ExtractedTable> tables)
    {
        var pairs = new List<KeyValue>();
        foreach (var row in Rows(paragraphs.SelectMany(p => p.Lines)))
        {
            var segments = Segments(row);
            var withColon = false;
            foreach (var segment in segments)
            {
                var segmentText = string.Join(" ", segment.Select(w => w.Text));
                var match = ColonPair().Match(segmentText);
                if (!match.Success) continue;
                var key = match.Groups["k"].Value.Trim();
                var value = match.Groups["v"].Value.Trim();
                if (!IsLabel(key) || value.Length == 0 || value.StartsWith("//", StringComparison.Ordinal)) continue;
                if (char.IsAsciiDigit(key[^1]) && char.IsAsciiDigit(value[0])) continue; // a time: "Jam 10:30"
                withColon = true;
                Add(key, value, Union(segment.Select(w => w.Box)));
            }
            // "Label: value" spread over two segments ("No. Invoice :" … "INV-001").
            if (!withColon && segments.Count == 2)
            {
                var key = string.Join(" ", segments[0].Select(w => w.Text)).TrimEnd(':', '：', ' ');
                var value = string.Join(" ", segments[1].Select(w => w.Text)).TrimStart(':', '：', ' ');
                if (IsLabel(key) && segments[0].Count <= 6 && segments[1].Count <= 8 && value.Length > 0)
                    Add(key, value, Union(row.Select(w => w.Box)));
            }
        }
        foreach (var table in tables)
            foreach (var row in table.Cells.GroupBy(c => c.Row))
            {
                var cells = row.Where(c => c.Text.Length > 0).OrderBy(c => c.Column).ToList();
                // The first row of a table is usually its header ("Uraian | Jumlah"): a pair only when its value has a digit.
                var header = row.Key == 0 && !cells.Any(c => c.Text.Any(char.IsDigit));
                if (cells.Count == 2 && !header && IsLabel(cells[0].Text.TrimEnd(':', '：')))
                    Add(cells[0].Text.TrimEnd(':', '：', ' '), cells[1].Text, cells[0].Box.Union(cells[1].Box));
            }
        return pairs;

        void Add(string key, string value, Box box)
        {
            var (kind, normalized, currency) = ValueNormalizer.Normalize(value);
            pairs.Add(new KeyValue(key, value, kind, normalized, Round(box), currency));
        }
    }

    /// <summary>
    /// The words of lines printed on the same baseline, left to right: a label and its value far apart are often two
    /// lines (or two blocks) for the engine.
    /// </summary>
    private static List<List<ExtractedWord>> Rows(IEnumerable<ExtractedLine> lines)
    {
        var rows = new List<(double Top, double Bottom, List<ExtractedWord> Words)>();
        foreach (var line in lines.OrderBy(l => l.Box.Top))
        {
            var index = rows.FindIndex(r =>
            {
                var overlap = Math.Min(r.Bottom, line.Box.Bottom) - Math.Max(r.Top, line.Box.Top);
                return overlap > 0.5 * Math.Min(r.Bottom - r.Top, line.Box.Height);
            });
            if (index < 0) rows.Add((line.Box.Top, line.Box.Bottom, [.. line.Words]));
            else
            {
                var row = rows[index];
                row.Words.AddRange(line.Words);
                rows[index] = (Math.Min(row.Top, line.Box.Top), Math.Max(row.Bottom, line.Box.Bottom), row.Words);
            }
        }
        return [.. rows.Select(r => r.Words.OrderBy(w => w.Box.Left).ToList())];
    }

    /// <summary>Groups of words separated by gaps wider than 1.5 times the line height.</summary>
    private static List<List<ExtractedWord>> Segments(IReadOnlyList<ExtractedWord> words)
    {
        var segments = new List<List<ExtractedWord>>();
        if (words.Count == 0) return segments;
        var height = words.Max(w => w.Box.Height);
        var current = new List<ExtractedWord> { words[0] };
        for (var i = 1; i < words.Count; i++)
        {
            if (words[i].Box.Left - words[i - 1].Box.Right > Math.Max(6, height * 1.5))
            {
                segments.Add(current);
                current = [];
            }
            current.Add(words[i]);
        }
        segments.Add(current);
        return segments;
    }

    /// <summary>A label has letters, is short and is not itself a number or an amount.</summary>
    private static bool IsLabel(string key) =>
        key.Length is >= 2 and <= 48 && key.Any(char.IsLetter) && key.Count(char.IsLetter) >= key.Count(char.IsDigit) &&
        !ValueNormalizer.TryNumber(key, out _, out _) && !key.Contains("http", StringComparison.OrdinalIgnoreCase);

    private static int Slot(IReadOnlyList<double> edges, double value)
    {
        for (var i = 0; i < edges.Count - 1; i++)
            if (value >= edges[i] && value < edges[i + 1]) return i;
        return -1;
    }

    private static Box Union(IEnumerable<Box> boxes) => Round(boxes.Aggregate((a, b) => a.Union(b)));

    private static Box Round(Box box) => new(Math.Round(box.Left, 2), Math.Round(box.Top, 2), Math.Round(box.Right, 2), Math.Round(box.Bottom, 2));

    [GeneratedRegex(@"^(?<k>[^:：]{2,48}?)\s*[:：]\s*(?<v>.*)$", RegexOptions.CultureInvariant)]
    private static partial Regex ColonPair();
}
