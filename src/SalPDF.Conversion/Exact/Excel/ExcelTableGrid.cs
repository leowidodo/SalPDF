// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Globalization;
using System.Text.RegularExpressions;
using SalPDF.Conversion.Exact.Support;

namespace SalPDF.Conversion.Exact.Excel;

/// <summary>A value placed in the grid: the cell at (<see cref="Row"/>, <see cref="Column"/>), merged through
/// <see cref="EndColumn"/> when the text is wider than its column and through <see cref="EndRow"/> when it is text
/// wrapped over several lines in one ruled box. Rows and columns count from 0.</summary>
internal sealed record ExcelGridCell(int Row, int Column, int EndColumn, string Text, ExcelText Style,
    ExcelGridAlignment Alignment, ExcelNumber? Number)
{
    public int EndRow { get; init; } = Row;

    /// <summary>A number kept as text, as nothing tells how to read it (<see cref="ExcelNumberStyle.Unclear"/>).</summary>
    public bool Unclear { get; init; }
}

internal enum ExcelGridAlignment { Left, Center, Right }

/// <summary>A number read from the text: <see cref="Value"/> as written to the sheet (invariant, the decimals of the
/// PDF kept) and the Excel format that shows it as in the PDF (<c>null</c>: General).</summary>
internal sealed record ExcelNumber(string Value, string? Format);

/// <summary>A picture on the grid, in points from the page's top left corner.</summary>
internal sealed record ExcelGridPicture(byte[] PngBytes, double Left, double Top, double Right, double Bottom);

/// <summary>Borders of one grid cell: bit 1 left, 2 right, 4 top, 8 bottom.</summary>
[Flags]
internal enum ExcelEdges { None = 0, Left = 1, Right = 2, Top = 4, Bottom = 8 }

/// <summary>
/// The page as a table for <see cref="ExcelWorksheetMode.DataTables"/>: one row per line of text and one column where
/// values start, so every value stands in a cell of its own instead of being spread over a fine grid. Boundaries:
/// <list type="bullet">
/// <item>rows: the ruled lines of the page and, between two lines of text that no rule separates, the middle of the gap;</item>
/// <item>columns: the ruled lines and the left edge of each value; numbers aligned on their right edge share the
/// left edge of the widest of them, text in a ruled box starts at the box.</item>
/// </list>
/// A line of text is cut into values at wide gaps and at the ruled lines crossing it, never at a column that only other
/// rows have. Ruled lines become cell borders, coloured areas cell fills, and the pictures stay pictures.
/// All positions are in points from the page's top left corner.
/// </summary>
internal sealed partial class ExcelTableGrid
{
    /// <summary>Row boundaries, top to bottom: row <c>r</c> runs from <c>Rows[r]</c> to <c>Rows[r + 1]</c>.</summary>
    public required IReadOnlyList<double> Rows { get; init; }

    /// <summary>Column boundaries, left to right.</summary>
    public required IReadOnlyList<double> Columns { get; init; }

    public required IReadOnlyList<ExcelGridCell> Cells { get; init; }

    /// <summary>Borders by (row, column).</summary>
    public required IReadOnlyDictionary<(int Row, int Column), ExcelEdges> Borders { get; init; }

    /// <summary>Background colours (RRGGBB) by (row, column).</summary>
    public required IReadOnlyDictionary<(int Row, int Column), string> Fills { get; init; }

    public required IReadOnlyList<ExcelGridPicture> Pictures { get; init; }

    /// <summary>Heights of the rows in points: the distance between their boundaries, or more where the text of a row
    /// would not fit (Excel cuts off what is taller than its row).</summary>
    public required IReadOnlyList<double> RowHeights { get; init; }

    public int RowCount => Rows.Count - 1;
    public int ColumnCount => Columns.Count - 1;

    private sealed record Chunk(string Text, double Left, double Top, double Right, double Bottom, ExcelText Style)
    {
        public double Middle => (Top + Bottom) / 2;
        public double Height => Bottom - Top;
    }

    private readonly record struct Rule(double Position, double Start, double End);

    /// <summary>What the document tells about how its numbers are written, for <see cref="Build"/>.</summary>
    public static ExcelNumberEvidence Evidence(IReadOnlyList<ExcelPageLayout> pages) =>
        new([.. pages.Select(page => NumberTexts(Chunks(page.Text, page.Width, page.Height, VerticalRules(page))))]);

    private static ExcelNumberText[] NumberTexts(IEnumerable<Chunk> chunks) =>
        [.. chunks.Select(chunk => new ExcelNumberText(chunk.Text, chunk.Left, chunk.Top, chunk.Right, chunk.Bottom))];

    private static Rule[] VerticalRules(ExcelPageLayout page) => page.Rulings.Where(line => !line.Horizontal)
        .Select(line => new Rule(line.Coordinate * page.Width, line.Start * page.Height, line.End * page.Height))
        .Where(rule => rule.End - rule.Start >= 6).ToArray();

    /// <param name="evidence">How the document writes its numbers (<see cref="Evidence"/>); <c>null</c>: only this page tells.</param>
    public static ExcelTableGrid Build(ExcelPageLayout page, ExcelNumberEvidence? evidence = null)
    {
        double width = page.Width, height = page.Height;
        var horizontal = page.Rulings.Where(line => line.Horizontal)
            .Select(line => new Rule(line.Coordinate * height, line.Start * width, line.End * width))
            .Where(rule => rule.End - rule.Start >= 6).ToArray();
        var vertical = VerticalRules(page);
        var chunks = Chunks(page.Text, width, height, vertical);

        // Rows: lines of text, by their middles. Values side by side that overlap in height (the levels of a header
        // next to each other) share a row as long as they do not overlap in width.
        var lines = new List<List<Chunk>>();
        foreach (var chunk in chunks.OrderBy(chunk => chunk.Middle).ThenBy(chunk => chunk.Left))
        {
            var line = lines.LastOrDefault();
            var aligned = line is not null && Math.Abs(line.Average(item => item.Middle) - chunk.Middle) <=
                0.3 * Math.Min(line.Min(item => item.Height), chunk.Height);
            var beside = line is not null &&
                Math.Min(line.Max(item => item.Bottom), chunk.Bottom) - Math.Max(line.Min(item => item.Top), chunk.Top) >=
                0.5 * Math.Min(line.Min(item => item.Height), chunk.Height) &&
                line.All(item => item.Right + 1 < chunk.Left || chunk.Right + 1 < item.Left);
            if (aligned || beside) line!.Add(chunk);
            else lines.Add([chunk]);
        }
        var textRows = lines.Select(line => (Top: line.Min(item => item.Top), Bottom: line.Max(item => item.Bottom),
            Middle: line.Average(item => item.Middle))).ToArray();

        var pictures = page.Images
            .Select(image => new ExcelGridPicture(image.PngBytes, image.X * width, image.Y * height,
                (image.X + image.Width) * width, (image.Y + image.Height) * height))
            .Where(picture => picture.Right - picture.Left >= 4 && picture.Bottom - picture.Top >= 4)
            .Where(picture => (picture.Right - picture.Left) * (picture.Bottom - picture.Top) < 0.75 * width * height)
            // Text is in the cells; a drawing around text (a box, a banner) would cover it. Its lines are borders.
            .Where(picture => !chunks.Any(chunk => (chunk.Left + chunk.Right) / 2 > picture.Left &&
                (chunk.Left + chunk.Right) / 2 < picture.Right && chunk.Middle > picture.Top && chunk.Middle < picture.Bottom))
            .ToArray();

        var top = Math.Max(0, new[] { textRows.Select(row => row.Top), horizontal.Select(rule => rule.Position),
            vertical.Select(rule => rule.Start), pictures.Select(picture => picture.Top) }.SelectMany(values => values)
            .DefaultIfEmpty(0).Min() - 0.5);
        var bottom = Math.Min(height, new[] { textRows.Select(row => row.Bottom), horizontal.Select(rule => rule.Position),
            vertical.Select(rule => rule.End), pictures.Select(picture => picture.Bottom) }.SelectMany(values => values)
            .DefaultIfEmpty(height).Max() + 0.5);
        if (bottom - top < 1) (top, bottom) = (0, height);

        // A rule through the middle of a line of text (struck through, or text over a line) separates nothing; one across
        // the edge of a line of text (a header level beside it) moves to that edge, so the row keeps the whole line.
        var rowRules = new List<(double Position, double Boundary)>();
        foreach (var y in Cluster(horizontal.Select(rule => rule.Position), 1.2))
        {
            var boundary = y;
            var through = false;
            foreach (var row in textRows)
            {
                var size = row.Bottom - row.Top;
                if (boundary <= row.Top + 0.3 || boundary >= row.Bottom - 0.3) continue;
                if (boundary > row.Top + 0.25 * size && boundary < row.Bottom - 0.15 * size) { through = true; break; }
                boundary = boundary - row.Top < row.Bottom - boundary ? row.Top : row.Bottom;
            }
            if (!through && boundary > top + 0.5 && boundary < bottom - 0.5) rowRules.Add((y, boundary));
        }
        var rowBoundaries = new List<double> { top, bottom };
        foreach (var (_, boundary) in rowRules)
            if (rowBoundaries.All(y => Math.Abs(y - boundary) > 0.8)) rowBoundaries.Add(boundary);
        // A picture gets rows of its own where it does not stand beside text, so it does not cover the cells.
        foreach (var edge in pictures.SelectMany(picture => new[] { picture.Top, picture.Bottom }))
            if (edge > top + 0.5 && edge < bottom - 0.5 && !textRows.Any(row => edge > row.Top - 0.3 && edge < row.Bottom + 0.3) &&
                rowBoundaries.All(y => Math.Abs(y - edge) > 0.8))
                rowBoundaries.Add(edge);
        for (var index = 0; index + 1 < textRows.Length; index++)
        {
            var (upper, lower) = (textRows[index], textRows[index + 1]);
            if (rowBoundaries.Any(y => y > upper.Middle && y < lower.Middle)) continue;
            var middle = Math.Clamp((upper.Bottom + lower.Top) / 2, upper.Middle + 0.1, lower.Middle - 0.1);
            rowBoundaries.Add(middle);
        }
        // A line of text next to a wide empty space (the empty rest of a table) keeps a row of its own height; the
        // space becomes an empty row, so the text stays where it is on the page.
        foreach (var row in textRows)
        {
            var size = row.Bottom - row.Top;
            var above = rowBoundaries.Where(y => y <= row.Middle).DefaultIfEmpty(top).Max();
            var below = rowBoundaries.Where(y => y >= row.Middle).DefaultIfEmpty(bottom).Min();
            if (below - row.Bottom > size + 4) rowBoundaries.Add(row.Bottom + Math.Min(0.35 * size + 1, (below - row.Bottom) / 2));
            if (row.Top - above > size + 4) rowBoundaries.Add(row.Top - Math.Min(0.35 * size + 1, (row.Top - above) / 2));
        }
        var rows = rowBoundaries.Order().ToArray();

        // Columns: ruled lines are fixed; a value starts at the box around it, at the left edge of the numbers it is aligned
        // with, or at its own left edge.
        var ruledColumns = Cluster(vertical.Select(rule => rule.Position), 1.0).ToList();
        var anchors = new Dictionary<Chunk, double>();
        var boxes = new Dictionary<Chunk, (double Left, double Right)?>();
        foreach (var line in lines)
        {
            Chunk? previous = null;
            foreach (var chunk in line.OrderBy(item => item.Left))
            {
                var left = vertical.Where(rule => rule.Position <= chunk.Left + 1 && Crosses(rule, chunk))
                    .Select(rule => (double?)rule.Position).Max();
                var right = vertical.Where(rule => rule.Position >= chunk.Right - 1 && Crosses(rule, chunk))
                    .Select(rule => (double?)rule.Position).Min();
                boxes[chunk] = left is { } l && right is { } r ? (l, r) : null;
                // The first value in a box starts at the box; another one in the same box keeps its own place.
                if (left is { } boxLeft && (previous is null || previous.Right <= boxLeft) &&
                    (right is not null || chunk.Left - boxLeft <= 6))
                    anchors[chunk] = boxLeft;
                previous = chunk;
            }
        }
        var numeric = chunks.Where(chunk => !anchors.ContainsKey(chunk) && ParseNumber(chunk.Text, false) is not null).ToArray();
        foreach (var group in RightAligned(numeric, lines))
        {
            var left = group.Min(chunk => chunk.Left);
            foreach (var chunk in group) anchors[chunk] = left;
        }
        foreach (var chunk in chunks)
            if (!anchors.ContainsKey(chunk)) anchors[chunk] = chunk.Left;

        var free = new List<double>();
        foreach (var chunk in chunks)
        {
            var anchor = anchors[chunk];
            var near = ruledColumns.Where(x => Math.Abs(x - anchor) <= 2.5).Select(x => (double?)x).FirstOrDefault();
            if (near is { } snapped) anchors[chunk] = snapped;
            else free.Add(anchor);
        }
        var freeColumns = ClusterLeft(free, 3.0);
        foreach (var chunk in chunks)
            if (!ruledColumns.Contains(anchors[chunk]))
                anchors[chunk] = freeColumns.Where(x => x <= anchors[chunk] + 1e-6).DefaultIfEmpty(freeColumns.Min()).Max();

        var left0 = Math.Max(0, new[] { chunks.Select(chunk => Math.Min(chunk.Left, anchors[chunk])), ruledColumns,
            horizontal.Select(rule => rule.Start), pictures.Select(picture => picture.Left) }.SelectMany(values => values)
            .DefaultIfEmpty(0).Min() - 0.5);
        var right0 = Math.Min(width, new[] { chunks.Select(chunk => chunk.Right), ruledColumns,
            horizontal.Select(rule => rule.End), pictures.Select(picture => picture.Right) }.SelectMany(values => values)
            .DefaultIfEmpty(width).Max() + 0.5);
        if (right0 - left0 < 1) (left0, right0) = (0, width);
        var columnBoundaries = ruledColumns.Concat(freeColumns).Where(x => x > left0 + 0.5 && x < right0 - 0.5)
            .Append(left0).Append(right0).Order().ToList();
        for (var index = columnBoundaries.Count - 2; index >= 1; index--)
            if (columnBoundaries[index + 1] - columnBoundaries[index] < 0.5) columnBoundaries.RemoveAt(index);
        var columns = columnBoundaries.ToArray();

        int ColumnAt(double x)
        {
            var index = Array.FindLastIndex(columns, boundary => boundary <= x + 0.01);
            return Math.Clamp(index, 0, columns.Length - 2);
        }
        int RowAt(double y)
        {
            var index = Array.FindLastIndex(rows, boundary => boundary <= y);
            return Math.Clamp(index, 0, rows.Length - 2);
        }

        // Cells.
        var values = NumberTexts(chunks);
        var numberStyle = (evidence ?? new ExcelNumberEvidence([values])).Of(values);
        var cells = new List<ExcelGridCell>();
        var sources = new Dictionary<ExcelGridCell, (Chunk Chunk, (double Left, double Right)? Box)>(ReferenceEqualityComparer.Instance);
        foreach (var line in lines)
        {
            var row = RowAt(line.Average(chunk => chunk.Middle));
            var placed = line.OrderBy(chunk => chunk.Left)
                .Select(chunk => (Chunk: chunk, Start: ColumnAt(anchors[chunk]))).ToList();
            // A value that would start in the column of the one before it moves to the next column when it reaches
            // into it (a header over numbers that start further right); otherwise the two share the cell.
            for (var index = 1; index < placed.Count; index++)
            {
                if (placed[index].Start > placed[index - 1].Start) continue;
                var next = placed[index - 1].Start + 1;
                if (next < columns.Length - 1 && columns[next] < placed[index].Chunk.Right - 0.5 &&
                    (index + 1 >= placed.Count || placed[index + 1].Start > next))
                {
                    placed[index] = (placed[index].Chunk, next);
                    continue;
                }
            }
            for (var index = placed.Count - 1; index >= 1; index--)
            {
                if (placed[index].Start > placed[index - 1].Start) continue;
                var (first, second) = (placed[index - 1].Chunk, placed[index].Chunk);
                placed[index - 1] = (first with
                {
                    Text = first.Text + " " + second.Text, Right = Math.Max(first.Right, second.Right),
                    Top = Math.Min(first.Top, second.Top), Bottom = Math.Max(first.Bottom, second.Bottom)
                }, placed[index - 1].Start);
                boxes[placed[index - 1].Chunk] = boxes.GetValueOrDefault(first);
                placed.RemoveAt(index);
            }
            for (var index = 0; index < placed.Count; index++)
            {
                var (chunk, start) = placed[index];
                var end = Math.Max(start, ColumnAt(chunk.Right - 0.5));
                var box = boxes.GetValueOrDefault(chunk);
                if (box is { } ruled)
                {
                    var boxEnd = Array.FindIndex(columns, x => Math.Abs(x - ruled.Right) <= 0.6) - 1;
                    if (boxEnd >= start) end = Math.Max(end, boxEnd);
                }
                if (index + 1 < placed.Count) end = Math.Min(end, placed[index + 1].Start - 1);
                end = Math.Max(start, end);

                var unclear = numberStyle == ExcelNumberStyle.Unclear && ExcelNumberEvidence.IsUnclear(chunk.Text);
                var number = unclear ? null : ParseNumber(chunk.Text, numberStyle == ExcelNumberStyle.DecimalComma);
                var alignment = ExcelGridAlignment.Left;
                if (number is not null || unclear) alignment = ExcelGridAlignment.Right;
                else if (box is { } cellBox && chunk.Left - cellBox.Left > 4 &&
                         Math.Abs((chunk.Left + chunk.Right) / 2 - (cellBox.Left + cellBox.Right) / 2) <=
                         0.12 * (cellBox.Right - cellBox.Left))
                    alignment = ExcelGridAlignment.Center;
                else if (box is { } rightBox && chunk.Left - rightBox.Left > 4 && rightBox.Right - chunk.Right <= 4)
                    alignment = ExcelGridAlignment.Right;
                // Plain text runs on over the empty cells beside it, as typed text does; merging would cut it off where
                // the font of the sheet is wider than the PDF's. Numbers (which Excel never lets run on) and text in a
                // ruled box take the cells they cover.
                if (number is null && box is null && alignment == ExcelGridAlignment.Left) end = start;
                var cell = new ExcelGridCell(row, start, end, chunk.Text, chunk.Style, alignment, number) { Unclear = unclear };
                cells.Add(cell);
                sources[cell] = (chunk, box);
            }
        }

        // Text wrapped in a ruled box: a line alone in its row, under a line in the same box with no rule between them,
        // continues that line's cell (a description over two lines), instead of standing in a row of its own.
        foreach (var next in cells.OrderBy(cell => cell.Row).ToList())
        {
            var (chunk, box) = sources[next];
            if (next.Number is not null || next.Unclear || box is not { } nextBox) continue;
            // Alone in its row: the other boxes have nothing on this line (a number centred between the lines may be).
            if (cells.Any(cell => cell != next && cell.Row <= next.Row && cell.EndRow >= next.Row &&
                                  sources[cell].Chunk.Middle >= chunk.Top && sources[cell].Chunk.Middle <= chunk.Bottom)) continue;
            var previous = cells.Where(cell => cell.EndRow < next.Row && cell.Column == next.Column && cell.Number is null && !cell.Unclear &&
                                               sources[cell].Box is { } box2 && Math.Abs(box2.Left - nextBox.Left) < 0.6 &&
                                               Math.Abs(box2.Right - nextBox.Right) < 0.6)
                .MaxBy(cell => cell.EndRow);
            if (previous is null || cells.Any(cell => cell.Row > previous.EndRow && cell.Row < next.Row &&
                                                      cell.Column <= previous.EndColumn && cell.EndColumn >= previous.Column)) continue;
            var above = sources[previous].Chunk;
            if (chunk.Top - above.Bottom > Math.Max(above.Height, chunk.Height) ||
                rowRules.Any(rule => rule.Boundary > above.Bottom - 0.3 && rule.Boundary < chunk.Top + 0.3)) continue;
            var joined = previous with
            {
                Text = previous.Text + "\n" + next.Text, EndColumn = Math.Max(previous.EndColumn, next.EndColumn), EndRow = next.Row
            };
            sources[joined] = (above with { Bottom = chunk.Bottom }, sources[previous].Box);
            cells[cells.IndexOf(previous)] = joined;
            cells.Remove(next);
        }

        // Borders.
        var borders = new Dictionary<(int, int), ExcelEdges>();
        void AddEdge(int row, int column, ExcelEdges edge)
        {
            if (row < 0 || column < 0 || row >= rows.Length - 1 || column >= columns.Length - 1) return;
            borders[(row, column)] = borders.GetValueOrDefault((row, column)) | edge;
        }
        foreach (var rule in horizontal)
        {
            var moved = rowRules.Where(item => Math.Abs(item.Position - rule.Position) <= 1.2)
                .Select(item => (double?)item.Boundary).FirstOrDefault();
            if (moved is not { } position) continue;
            var boundary = Array.FindIndex(rows, y => Math.Abs(y - position) <= 0.8);
            if (boundary < 0) continue;
            for (var column = 0; column < columns.Length - 1; column++)
            {
                if (columns[column] < rule.Start - 1.5 || columns[column + 1] > rule.End + 1.5) continue;
                AddEdge(boundary - 1, column, ExcelEdges.Bottom);
                AddEdge(boundary, column, ExcelEdges.Top);
            }
        }
        foreach (var rule in vertical)
        {
            var boundary = Array.FindIndex(columns, x => Math.Abs(x - rule.Position) <= 1.5);
            if (boundary < 0) continue;
            for (var row = 0; row < rows.Length - 1; row++)
            {
                if (rows[row] < rule.Start - 1.5 || rows[row + 1] > rule.End + 1.5) continue;
                AddEdge(row, boundary - 1, ExcelEdges.Right);
                AddEdge(row, boundary, ExcelEdges.Left);
            }
        }

        // Fills, sampled inside each cell of the page.
        var fills = new Dictionary<(int, int), string>();
        for (var row = 0; row < rows.Length - 1; row++)
        for (var column = 0; column < columns.Length - 1; column++)
        {
            double cellLeft = columns[column] + 1.2, cellTop = rows[row] + 1.2;
            double cellRight = columns[column + 1] - 1.2, cellBottom = rows[row + 1] - 1.2;
            if (cellRight - cellLeft < 1.5 || cellBottom - cellTop < 1.5) continue;
            if (pictures.Any(picture => cellLeft < picture.Right && cellRight > picture.Left &&
                                        cellTop < picture.Bottom && cellBottom > picture.Top)) continue;
            if (SampleFill(page.Rendered, cellLeft / width, cellTop / height, cellRight / width, cellBottom / height) is { } fill)
                fills[(row, column)] = fill;
        }

        var heights = new double[rows.Length - 1];
        for (var row = 0; row < heights.Length; row++) heights[row] = rows[row + 1] - rows[row];
        foreach (var cell in cells.Where(cell => cell.EndRow == cell.Row))
            heights[cell.Row] = Math.Max(heights[cell.Row], cell.Style.FontSize * 1.15);

        return new ExcelTableGrid
        {
            Rows = rows, Columns = columns, Cells = cells, Borders = borders, Fills = fills, Pictures = pictures,
            RowHeights = heights
        };

        static bool Crosses(Rule rule, Chunk chunk) => rule.Start <= chunk.Middle && rule.End >= chunk.Middle;
    }

    /// <summary>
    /// The pages' grids one below the other, for one worksheet (<see cref="ExcelWorksheetMode.SingleWorksheet"/>): each
    /// page keeps its rows, its values in cells of their own, its borders, fills and pictures. The pages share the
    /// columns: column boundaries of different pages less than <paramref name="tolerance"/> points apart become one, so
    /// the columns of a table that runs over several pages line up. A value of a page column that now spans several
    /// columns takes them all (merged), except plain text, which runs on as in <see cref="Build"/>.
    /// </summary>
    /// <param name="pageRows">The first row of each page, for the page breaks.</param>
    public static ExcelTableGrid Stack(IReadOnlyList<ExcelTableGrid> pages, out IReadOnlyList<int> pageRows, double tolerance = 2.0)
    {
        ArgumentNullException.ThrowIfNull(pages);
        if (pages.Count == 0) throw new ArgumentException("At least one page is required.", nameof(pages));

        // Shared columns: boundaries close together merge, at the leftmost of them, unless one page has two of them.
        var clusters = new List<(double Position, HashSet<int> Pages)>();
        var boundaryOf = new Dictionary<(int Page, int Boundary), int>();
        foreach (var (position, page, boundary) in pages
                     .SelectMany((grid, page) => grid.Columns.Select((x, boundary) => (Position: x, Page: page, Boundary: boundary)))
                     .OrderBy(item => item.Position).ThenBy(item => item.Page))
        {
            if (clusters.Count == 0 || position - clusters[^1].Position > tolerance || clusters[^1].Pages.Contains(page))
                clusters.Add((position, []));
            clusters[^1].Pages.Add(page);
            boundaryOf[(page, boundary)] = clusters.Count - 1;
        }
        var columns = clusters.Select(cluster => cluster.Position).ToArray();

        var rows = new List<double>();
        var heights = new List<double>();
        var cells = new List<ExcelGridCell>();
        var borders = new Dictionary<(int, int), ExcelEdges>();
        var fills = new Dictionary<(int, int), string>();
        var pictures = new List<ExcelGridPicture>();
        var starts = new List<int>();
        for (var page = 0; page < pages.Count; page++)
        {
            var grid = pages[page];
            int rowOffset = heights.Count;
            var y0 = rows.Count == 0 ? 0 : rows[^1];
            starts.Add(rowOffset);
            double Y(double y) => y0 + y - grid.Rows[0];
            for (var index = rows.Count == 0 ? 0 : 1; index < grid.Rows.Count; index++) rows.Add(Y(grid.Rows[index]));
            heights.AddRange(grid.RowHeights);
            int First(int column) => boundaryOf[(page, column)];
            int Last(int column) => boundaryOf[(page, column + 1)] - 1;

            foreach (var cell in grid.Cells)
            {
                // Plain text outside a ruled box runs on; a value in a box fills the box.
                var runsOn = cell.Number is null && cell.Alignment == ExcelGridAlignment.Left &&
                             cell.EndColumn == cell.Column && cell.EndRow == cell.Row &&
                             !grid.Borders.ContainsKey((cell.Row, cell.Column));
                cells.Add(cell with
                {
                    Row = rowOffset + cell.Row, EndRow = rowOffset + cell.EndRow, Column = First(cell.Column),
                    EndColumn = runsOn ? First(cell.Column) : Last(cell.EndColumn)
                });
            }
            foreach (var ((row, column), edges) in grid.Borders)
            {
                int first = First(column), last = Last(column);
                for (var target = first; target <= last; target++)
                {
                    var edge = edges & (ExcelEdges.Top | ExcelEdges.Bottom);
                    if (target == first) edge |= edges & ExcelEdges.Left;
                    if (target == last) edge |= edges & ExcelEdges.Right;
                    if (edge == ExcelEdges.None) continue;
                    var key = (rowOffset + row, target);
                    borders[key] = borders.GetValueOrDefault(key) | edge;
                }
            }
            foreach (var ((row, column), color) in grid.Fills)
                for (var target = First(column); target <= Last(column); target++) fills[(rowOffset + row, target)] = color;
            pictures.AddRange(grid.Pictures.Select(picture => picture with { Top = Y(picture.Top), Bottom = Y(picture.Bottom) }));
        }

        pageRows = starts;
        return new ExcelTableGrid
        {
            Rows = rows, Columns = columns, Cells = cells, Borders = borders, Fills = fills, Pictures = pictures, RowHeights = heights
        };
    }

    /// <summary>The page's words as values: words on one baseline, cut at wide gaps and at the ruled lines between them.</summary>
    private static List<Chunk> Chunks(IReadOnlyList<ExcelText> words, double width, double height, IReadOnlyList<Rule> vertical)
    {
        var lines = new List<List<ExcelText>>();
        foreach (var word in words.Where(word => !string.IsNullOrWhiteSpace(word.Text))
                     .OrderBy(word => word.Y + word.Height).ThenBy(word => word.X))
        {
            var baseline = (word.Y + word.Height) * height;
            var line = lines.LastOrDefault(candidate =>
            {
                var baselines = candidate.Select(item => (item.Y + item.Height) * height).Order().ToArray();
                var tolerance = IsPunctuation(word.Text) ? 0.030 * height : Math.Max(1.2, 0.3 * word.Height * height);
                return Math.Abs(baseline - baselines[baselines.Length / 2]) <= tolerance;
            });
            if (line is null) { line = []; lines.Add(line); }
            line.Add(word);
        }

        var chunks = new List<Chunk>();
        foreach (var line in lines)
        {
            var current = new List<ExcelText>();
            foreach (var word in line.OrderBy(word => word.X))
            {
                if (current.Count > 0)
                {
                    var previous = current[^1];
                    double previousRight = (previous.X + previous.Width) * width, left = word.X * width;
                    var character = previous.Width * width / Math.Max(1, previous.Text.Length);
                    var split = Math.Max(previous.FontSize * 0.9, character * 2.2);
                    var middle = (Math.Min(previous.Y, word.Y) + Math.Max(previous.Y + previous.Height, word.Y + word.Height)) / 2 * height;
                    var ruled = vertical.Any(rule => rule.Position > previousRight - 0.5 && rule.Position < left + 0.5 &&
                                                     rule.Start <= middle && rule.End >= middle);
                    if (left - previousRight > split || ruled) { chunks.Add(Combine(current)); current.Clear(); }
                }
                current.Add(word);
            }
            if (current.Count > 0) chunks.Add(Combine(current));
        }
        return chunks;

        Chunk Combine(IReadOnlyList<ExcelText> items)
        {
            var style = items.GroupBy(word => (word.FontFamily, Size: Math.Round(word.FontSize * 2) / 2, word.Bold, word.Italic, word.ColorHex))
                .OrderByDescending(group => group.Sum(word => Math.Max(1, word.Text.Length))).First().First();
            return new Chunk(string.Join(' ', items.Select(item => item.Text.Trim())).Trim(),
                items.Min(item => item.X) * width, items.Min(item => item.Y) * height,
                items.Max(item => item.X + item.Width) * width, items.Max(item => item.Y + item.Height) * height, style);
        }
    }

    /// <summary>Numbers in a column with their right edges in line (amounts, quantities): groups of two or more.</summary>
    private static IEnumerable<List<Chunk>> RightAligned(IReadOnlyList<Chunk> numbers, IReadOnlyList<List<Chunk>> lines)
    {
        var lineOf = new Dictionary<Chunk, int>();
        for (var index = 0; index < lines.Count; index++)
            foreach (var chunk in lines[index]) lineOf[chunk] = index;
        var groups = new List<List<Chunk>>();
        foreach (var chunk in numbers.OrderBy(chunk => chunk.Right))
        {
            var group = groups.FirstOrDefault(candidate => Math.Abs(candidate.Average(item => item.Right) - chunk.Right) <= 1.5 &&
                                                           candidate.All(item => lineOf[item] != lineOf[chunk]));
            if (group is null) groups.Add([chunk]); else group.Add(chunk);
        }
        return groups.Where(group => group.Count >= 2 && group.Max(item => item.Left) - group.Min(item => item.Left) > 0.5);
    }

    private static List<double> Cluster(IEnumerable<double> values, double tolerance)
    {
        var groups = new List<List<double>>();
        foreach (var value in values.Order())
        {
            if (groups.Count > 0 && value - groups[^1][^1] <= tolerance) groups[^1].Add(value);
            else groups.Add([value]);
        }
        return groups.Select(group => group.Average()).ToList();
    }

    /// <summary>Clusters left edges; each cluster stands at its leftmost value, so every value starts inside its column.</summary>
    private static List<double> ClusterLeft(IEnumerable<double> values, double tolerance)
    {
        var groups = new List<List<double>>();
        foreach (var value in values.Order())
        {
            if (groups.Count > 0 && value - groups[^1][0] <= tolerance) groups[^1].Add(value);
            else groups.Add([value]);
        }
        return groups.Select(group => group[0]).ToList();
    }

    private static bool IsPunctuation(string text)
    {
        var value = text.Trim();
        return value.Length > 0 && value.All(character => char.IsPunctuation(character) || char.IsSymbol(character));
    }

    // A group of thousands never starts with a zero: 0,125 is not 125.
    [GeneratedRegex(@"^[1-9]\d{0,2}(,\d{3})+(\.\d+)?$")]
    private static partial Regex CommaThousands();

    [GeneratedRegex(@"^[1-9]\d{0,2}(\.\d{3})+(,\d+)?$")]
    private static partial Regex DotThousands();

    [GeneratedRegex(@"^\d+(\.\d+)?$")]
    private static partial Regex PointDecimal();

    [GeneratedRegex(@"^\d+(,\d+)?$")]
    private static partial Regex CommaDecimal();

    /// <summary>
    /// The number in <paramref name="text"/>, or <c>null</c> when it is not a plain number. Codes with leading zeros
    /// (007, 0523) and numbers with more than 15 digits stay text, as Excel would lose them.
    /// </summary>
    /// <param name="decimalComma">Read 1.234,56; otherwise 1,234.56.</param>
    internal static ExcelNumber? ParseNumber(string text, bool decimalComma)
    {
        var value = text.Trim();
        var negative = value.StartsWith('-');
        if (negative) value = value[1..];
        if (value.Length == 0 || value.Length > 1 && value[0] == '0' && char.IsDigit(value[1])) return null;

        string digits;
        int decimals;
        bool thousands;
        if (!decimalComma && CommaThousands().IsMatch(value) || decimalComma && DotThousands().IsMatch(value))
        {
            var (group, point) = decimalComma ? ('.', ',') : (',', '.');
            var parts = value.Replace(group.ToString(), "", StringComparison.Ordinal).Split(point);
            digits = parts[0] + (parts.Length > 1 ? "." + parts[1] : "");
            decimals = parts.Length > 1 ? parts[1].Length : 0;
            thousands = true;
        }
        else if (!decimalComma && PointDecimal().IsMatch(value) || decimalComma && CommaDecimal().IsMatch(value))
        {
            digits = value.Replace(',', '.');
            var point = digits.IndexOf('.');
            decimals = point < 0 ? 0 : digits.Length - point - 1;
            thousands = false;
        }
        else return null;

        if (digits.Count(char.IsDigit) > 15 || !double.TryParse(digits, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out _))
            return null;
        var fraction = decimals > 0 ? "." + new string('0', decimals) : "";
        var format = thousands ? "#,##0" + fraction : decimals > 0 ? "0" + fraction : null;
        return new ExcelNumber((negative ? "-" : "") + digits, format);
    }

    /// <summary>The colour of an area of the rendered page, or <c>null</c> when it is white (0.28 sampling).</summary>
    internal static string? SampleFill(RenderedPage rendered, double left, double top, double right, double bottom)
    {
        if (rendered.Width <= 1 || rendered.Height <= 1) return null;
        var colors = new List<(byte R, byte G, byte B)>();
        foreach (var px in new[] { 0.12, 0.31, 0.50, 0.69, 0.88 })
        foreach (var py in new[] { 0.15, 0.32, 0.50, 0.68, 0.85 })
        {
            var x = Math.Clamp((int)Math.Round((left + (right - left) * px) * rendered.Width), 0, rendered.Width - 1);
            var y = Math.Clamp((int)Math.Round((top + (bottom - top) * py) * rendered.Height), 0, rendered.Height - 1);
            var offset = y * rendered.Stride + x * 4;
            var alpha = rendered.Pixels[offset + 3];
            static byte Composite(byte channel, byte alpha) => (byte)((channel * alpha + 255 * (255 - alpha) + 127) / 255);
            colors.Add((Composite(rendered.Pixels[offset + 2], alpha), Composite(rendered.Pixels[offset + 1], alpha),
                Composite(rendered.Pixels[offset], alpha)));
        }
        // Text and lines are dark and thin; a cell is filled only when most of it has one colour.
        var mode = colors.GroupBy(color => (R: color.R / 24, G: color.G / 24, B: color.B / 24))
            .OrderByDescending(group => group.Count()).First().ToArray();
        if (mode.Length < colors.Count * 0.6) return null;
        var r = (byte)mode.Average(color => color.R);
        var g = (byte)mode.Average(color => color.G);
        var b = (byte)mode.Average(color => color.B);
        if (r > 244 && g > 244 && b > 244) return null;
        return $"{r:X2}{g:X2}{b:X2}";
    }
}
