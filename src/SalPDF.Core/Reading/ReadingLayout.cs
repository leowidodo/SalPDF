// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using SalPDF.Engine;

namespace SalPDF.Core.Reading;

/// <summary>Colours of a book's pages while it is read.</summary>
public enum ReaderTheme
{
    Light,
    Sepia,
    Dark,
}

/// <summary>How SalPDF lays a book (EPUB) out: page size, text size and the theme's colours.</summary>
public static class ReadingLayout
{
    /// <summary>A paperback page (6 × 9 inches), in points.</summary>
    public const double PageWidth = 432, PageHeight = 648;

    /// <summary>Text sizes offered by smaller / larger text, in points.</summary>
    public static IReadOnlyList<double> FontSizes { get; } = [8, 9, 10, 11, 12, 13, 14, 16, 18, 20, 24, 28, 32];

    public const double DefaultFontSize = 12;

    public static ReflowLayout Create(double fontSize, ReaderTheme theme) =>
        new(PageWidth, PageHeight, Math.Clamp(fontSize, FontSizes[0], FontSizes[^1]), StyleSheet(theme));

    /// <summary>The next text size up (<paramref name="steps"/> &gt; 0) or down, or the same size at either end.</summary>
    public static double Step(double fontSize, int steps)
    {
        if (steps > 0) return FontSizes.FirstOrDefault(s => s > fontSize + 0.01, FontSizes[^1]);
        if (steps < 0) return FontSizes.LastOrDefault(s => s < fontSize - 0.01, FontSizes[0]);
        return fontSize;
    }

    /// <summary>
    /// The style sheet laid over the book's own: page and text colours (stronger than the book's, so its text stays
    /// readable on a dark page). Null for the light theme: the book as published.
    /// </summary>
    public static string? StyleSheet(ReaderTheme theme) => theme switch
    {
        ReaderTheme.Sepia => Colors("#f4ecd8", "#5b4636", "#8a4b0f"),
        ReaderTheme.Dark => Colors("#1e1f22", "#dcdcdc", "#8ab4f8"),
        _ => null,
    };

    private static string Colors(string page, string text, string link) =>
        $"html,body{{background-color:{page} !important}}" +
        $"body,p,div,span,li,td,th,h1,h2,h3,h4,h5,h6,blockquote,pre,code,em,strong,b,i,small,sup,sub{{color:{text} !important}}" +
        $"a{{color:{link} !important}}";
}
