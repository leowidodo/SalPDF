// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using SalPDF.Conversion.Exact.Support;

namespace SalPDF.Conversion.Exact;

/// <summary>Rule WordTableLook: a table redrawn by Word keeps the colour of its lines and of its cells.</summary>
internal sealed partial class PdfConversionService
{
    private static ConversionTable WithLook(ConversionTable table, RenderedPage page, double pageWidth, double pageHeight)
    {
        var columns = Edges(table.X * page.Width, table.ColumnWidths, page.Width / pageWidth);
        var rows = Edges(table.Y * page.Height, table.RowHeights, page.Height / pageHeight);
        var cells = new List<ConversionTableCell>();
        foreach (var cell in table.Cells.OrderBy(cell => cell.Row).ThenBy(cell => cell.Column))
        {
            var (left, top, right, bottom) = (columns[cell.Column], rows[cell.Row], columns[cell.Column + cell.ColumnSpan], rows[cell.Row + 1]);
            var lines = new ConversionCellLines(HasLine(page, left, top, bottom, true), HasLine(page, top, left, right, false),
                HasLine(page, right, top, bottom, true), HasLine(page, bottom, left, right, false));
            // A sentence that runs on over a column edge without a line there is in one cell.
            if (cells.Count > 0 && cells[^1] is var before && before.Row == cell.Row && before.Column + before.ColumnSpan == cell.Column &&
                before.VerticalMerge == VerticalMergeKind.None && cell.VerticalMerge == VerticalMergeKind.None &&
                !lines.Left && RunsOn(before.Text, cell.Text, pageWidth))
            {
                cells[^1] = before with
                {
                    ColumnSpan = before.ColumnSpan + cell.ColumnSpan, Text = [.. before.Text, .. cell.Text],
                    Lines = before.Lines! with { Right = lines.Right },
                };
                continue;
            }
            cells.Add(cell with { FillHex = FillHex(page, left, top, right, bottom), Lines = lines });
        }
        return table with { Cells = cells, BorderHex = LineHex(page, columns, rows) };
    }

    /// <summary>A box around one piece of text, or lines that only look like a grid, stay on the page as they are.</summary>
    private static bool IsTable(ConversionTable table, IReadOnlyList<ConversionText> words, double pageWidth) =>
        table.Cells.Count(cell => cell.Text.Any(word => !string.IsNullOrWhiteSpace(word.Text))) > 1 && !CutsSentences(table, words, pageWidth);

    /// <summary>Whether sentences run over the left or right edge of the table: underlines, pictures and boxes that look
    /// like a grid, but not a table.</summary>
    private static bool CutsSentences(ConversionTable table, IReadOnlyList<ConversionText> words, double pageWidth)
    {
        if (!table.HasBorders && !table.UseExactRowHeights) return false;
        var (right, bottom) = (table.X + table.Width, table.Y + table.Height);
        var beside = words.Where(word => word.Y + word.Height / 2 is var middle && middle > table.Y && middle < bottom).ToArray();
        var before = beside.Where(word => word.X + word.Width / 2 < table.X).ToArray();
        var inside = beside.Where(word => word.X + word.Width / 2 is var middle && middle >= table.X && middle <= right).ToArray();
        var after = beside.Where(word => word.X + word.Width / 2 > right).ToArray();
        return inside.Length > 0 && (RunsOn(before, inside, pageWidth) || RunsOn(inside, after, pageWidth));
    }

    private static bool RunsOn(IReadOnlyList<ConversionText> before, IReadOnlyList<ConversionText> after, double pageWidth) =>
        after.Any(word => before.Any(other => Math.Abs((other.Stand ?? other.Y + other.Height) - (word.Stand ?? word.Y + word.Height)) < 0.002 &&
            (word.X - other.X - other.Width) * pageWidth is > -2 and var gap && gap < 0.5 * word.FontSize));

    private static double[] Edges(double start, IReadOnlyList<double> sizes, double scale)
    {
        var edges = new double[sizes.Count + 1];
        edges[0] = start;
        for (var index = 0; index < sizes.Count; index++) edges[index + 1] = edges[index] + sizes[index] * scale;
        return edges;
    }

    /// <summary>The colour that covers at least half of the cell, or null for white and for a cell without one colour.</summary>
    private static string? FillHex(RenderedPage page, double left, double top, double right, double bottom)
    {
        var counts = new Dictionary<int, int>();
        var total = 0;
        for (var y = (int)top + 5; y < Math.Min(page.Height, bottom - 4); y += 2)
        for (var x = (int)left + 5; x < Math.Min(page.Width, right - 4); x += 2)
        {
            var color = ColorAt(page, x, y);
            counts[color] = counts.GetValueOrDefault(color) + 1;
            total++;
        }
        if (total == 0) return null;
        var (most, count) = counts.MaxBy(pair => pair.Value);
        var white = (most >> 16) >= 250 && (most >> 8 & 255) >= 250 && (most & 255) >= 250;
        return count * 2 >= total && !white ? $"{most:X6}" : null;
    }

    /// <summary>The usual colour of the lines between the rows and the columns.</summary>
    private static string? LineHex(RenderedPage page, double[] columns, double[] rows)
    {
        var colors = new List<int>();
        foreach (var row in rows)
            for (var x = columns[0] + 6; x < columns[^1] - 6; x += 7)
                if (LineAt(page, x, row, false) is { } color) colors.Add(color);
        foreach (var column in columns)
            for (var y = rows[0] + 6; y < rows[^1] - 6; y += 7)
                if (LineAt(page, column, y, true) is { } color) colors.Add(color);
        return colors.Count < 8 ? null : $"{colors.OrderBy(Luminance).ElementAt(colors.Count / 2):X6}";
    }

    /// <summary>Whether the page has a line at <paramref name="edge"/> along most of the way from start to end.</summary>
    private static bool HasLine(RenderedPage page, double edge, double start, double end, bool vertical)
    {
        var (found, count) = (0, 0);
        for (var along = start + Math.Min(6, (end - start) / 4); along < end - Math.Min(6, (end - start) / 4); along += 3)
        {
            count++;
            if ((vertical ? LineAt(page, edge, along, true) : LineAt(page, along, edge, false)) is not null) found++;
        }
        return count == 0 || found * 2 >= count;
    }

    /// <summary>The colour of a line through the point: darker than the page on both sides of it. Null without a line.</summary>
    private static int? LineAt(RenderedPage page, double x, double y, bool vertical)
    {
        const int reach = 5;
        var (line, at) = (0xFFFFFF, 0);
        for (var step = -3; step <= 3; step++)
            if (At(step) is { } color && Luminance(color) < Luminance(line)) (line, at) = (color, step);
        // Text may touch the line on one side, so the lightest point of each side counts.
        var (before, after) = (0, 0);
        for (var step = -reach; step < at; step++) before = Math.Max(before, Luminance(At(step) ?? 0xFFFFFF));
        for (var step = at + 1; step <= reach; step++) after = Math.Max(after, Luminance(At(step) ?? 0xFFFFFF));
        return Luminance(line) < Math.Min(before, after) - 6_000 ? line : null;

        int? At(int step)
        {
            var px = (int)Math.Round(x) + (vertical ? step : 0);
            var py = (int)Math.Round(y) + (vertical ? 0 : step);
            return px < 0 || py < 0 || px >= page.Width || py >= page.Height ? null : ColorAt(page, px, py);
        }
    }

    private static int Luminance(int color) => 299 * (color >> 16) + 587 * (color >> 8 & 255) + 114 * (color & 255);

    private static int ColorAt(RenderedPage page, int x, int y)
    {
        var offset = y * page.Stride + x * 4;
        var alpha = page.Pixels[offset + 3];
        int Channel(int channel) => (page.Pixels[offset + channel] * alpha + 255 * (255 - alpha)) / 255;
        return Channel(2) << 16 | Channel(1) << 8 | Channel(0);
    }

    /// <summary>The sides of a cell where the page has a line.</summary>
    private sealed record ConversionCellLines(bool Left, bool Top, bool Right, bool Bottom);
}
