// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Globalization;
using SalPDF.Conversion.Exact.Excel;

namespace SalPDF.Conversion.Epub;

/// <summary>
/// The lines of a printed table of contents: a title, dots and a page number at the right edge. In a book without pages
/// the dots and the number mean nothing; they are taken off before the page is laid out, so the titles remain.
/// </summary>
internal static class ContentsRows
{
    /// <param name="rows">The middle of each line found, in points from the top of the page.</param>
    public static IReadOnlyList<ExcelText> Strip(IReadOnlyList<ExcelText> words, double width, double height, out IReadOnlyList<double> rows)
    {
        ArgumentNullException.ThrowIfNull(words);
        var lines = BookFigures.Rows(words, height);
        var found = new List<(List<ExcelText> Line, int Title, int Number, bool Dots, double Right)>();
        foreach (var line in lines)
        {
            var last = line[^1];
            var digits = last.Text.TrimStart('.', '…', '·', '_');
            var number = digits.Length is > 0 and <= 4 && digits.All(char.IsAsciiDigit) ? int.Parse(digits, CultureInfo.InvariantCulture) : PageFurniture.Roman(digits);
            if (number is null) continue;
            var title = line.Count - 1;
            var dots = last.Text.Length - digits.Length;
            while (title > 0 && line[title - 1].Text.All(IsLeader)) dots += line[--title].Text.Length;
            if (title > 0) dots += line[title - 1].Text.Length - line[title - 1].Text.TrimEnd('.', '…', '·', '_').Length;
            if (title == 0 || !line.Take(title).Any(word => word.Text.Any(char.IsLetter))) continue;
            var gap = (last.X - line[title - 1].X - line[title - 1].Width) * width;
            if (dots < 3 && gap < 2 * last.FontSize) continue;
            found.Add((line, title, number.Value, dots >= 3, (last.X + last.Width) * width));
        }
        var dotted = found.Where(row => row.Dots).ToList();
        // Lines without dots (parts and chapters often have none) count when their number stands under those of the others.
        if (dotted.Count >= 2) found = [.. found.Where(row => row.Dots || dotted.Any(other => Math.Abs(other.Right - row.Right) <= 4))];
        else if (found.Count < 5 || found.Count < 0.6 * lines.Count || found.Max(row => row.Right) - found.Min(row => row.Right) > 4 ||
                 found.Zip(found.Skip(1), (a, b) => a.Number <= b.Number).Count(rises => rises) < 0.9 * (found.Count - 1))
            found = [];
        rows = [.. found.Select(row => Middle(row.Line) * height)];
        if (found.Count == 0) return words;

        var gone = new HashSet<ExcelText>(ReferenceEqualityComparer.Instance);
        var changed = new Dictionary<ExcelText, ExcelText>(ReferenceEqualityComparer.Instance);
        foreach (var (line, title, _, _, _) in found)
        {
            foreach (var word in line.Skip(title)) gone.Add(word);
            var end = line[title - 1];
            if (end.Text.TrimEnd('…', '·', '_', '.') is { Length: > 0 } bare && end.Text.Length - bare.Length >= 2) changed[end] = end with { Text = bare };
        }
        return [.. words.Where(word => !gone.Contains(word)).Select(word => changed.GetValueOrDefault(word, word))];

        // The middle the line has for FlowLayout: half of them above, half below.
        static double Middle(List<ExcelText> line) => line.Select(word => word.Y + word.Height / 2).Order().ElementAt(line.Count / 2);
    }

    private static bool IsLeader(char c) => c is '.' or '…' or '·' or '_' or '‧' or '•';
}
