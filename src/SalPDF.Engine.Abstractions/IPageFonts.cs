// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

namespace SalPDF.Engine;

/// <summary>
/// The embedded fonts of one page's text (<see cref="IPdfDocument.OpenPageFonts"/>). A font can set new text only with
/// the characters the page already shows in it: an embedded font is usually a subset of the original.
/// </summary>
public interface IPageFonts : IDisposable
{
    /// <summary>
    /// Width in points of <paramref name="text"/> in the font named <paramref name="fontName"/> (as
    /// <see cref="TextChar.FontName"/> gives it), or null when the page has no such font or it lacks a character.
    /// </summary>
    double? Measure(string fontName, string text, double fontSize);

    /// <summary>
    /// Writes <paramref name="text"/> in that font, the baseline starting at (<paramref name="x"/>, <paramref name="y"/>)
    /// (points, page as displayed). False, writing nothing, when the font cannot set the text.
    /// </summary>
    bool TryAddText(int pageIndex, string fontName, string text, double x, double y, double fontSize, PdfColor color);
}
