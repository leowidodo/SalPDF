// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Globalization;

namespace SalPDF.Core;

/// <summary>
/// Parses user page-range input such as <c>"1-3, 5, 7-8"</c> into zero-based page groups.
/// Ported from SalPDF 0.28 (PdfPageRangeParser) with culture-invariant number parsing.
/// </summary>
public static class PageRangeParser
{
    public static IReadOnlyList<IReadOnlyList<int>> ParseGroups(string value, int pageCount)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new ArgumentException("Enter one or more page ranges.", nameof(value));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pageCount);

        var groups = new List<IReadOnlyList<int>>();
        foreach (var token in value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var bounds = token.Split('-', StringSplitOptions.TrimEntries);
            if (bounds.Length is < 1 or > 2 ||
                !TryParsePage(bounds[0], out var start) ||
                (bounds.Length == 2 && !TryParsePage(bounds[1], out _)))
                throw new ArgumentException($"Invalid page range: {token}", nameof(value));

            var end = bounds.Length == 1 ? start : int.Parse(bounds[1], NumberStyles.None, CultureInfo.InvariantCulture);
            if (start < 1 || end < start || end > pageCount)
                throw new ArgumentOutOfRangeException(nameof(value), $"Page range {token} is outside 1-{pageCount}.");
            groups.Add(Enumerable.Range(start - 1, end - start + 1).ToArray());
        }

        if (groups.Count == 0) throw new ArgumentException("Enter one or more page ranges.", nameof(value));
        return groups;
    }

    private static bool TryParsePage(string text, out int page) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out page);
}
