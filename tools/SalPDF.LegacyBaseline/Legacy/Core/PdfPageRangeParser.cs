// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later
// Frozen copy of SalPDF 0.28.0 (Core/PdfPageRangeParser.cs); see tools/SalPDF.LegacyBaseline/README.md. Do not change behaviour.

namespace SalPDF.Legacy.Core;

public static class PdfPageRangeParser
{
    public static IReadOnlyList<IReadOnlyList<int>> ParseGroups(string value, int pageCount)
    {
        if (string.IsNullOrWhiteSpace(value)) throw new ArgumentException("Enter one or more page ranges.", nameof(value));
        var groups = new List<IReadOnlyList<int>>();
        foreach (var token in value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var bounds = token.Split('-', StringSplitOptions.TrimEntries);
            if (bounds.Length is < 1 or > 2 || !int.TryParse(bounds[0], out var start) ||
                (bounds.Length == 2 && !int.TryParse(bounds[1], out _)))
                throw new ArgumentException($"Invalid page range: {token}", nameof(value));
            var end = bounds.Length == 1 ? start : int.Parse(bounds[1]);
            if (start < 1 || end < start || end > pageCount)
                throw new ArgumentOutOfRangeException(nameof(value), $"Page range {token} is outside 1-{pageCount}.");
            groups.Add(Enumerable.Range(start - 1, end - start + 1).ToArray());
        }
        return groups;
    }
}
