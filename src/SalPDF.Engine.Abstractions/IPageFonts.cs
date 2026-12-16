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
    /// <param name="stretch">Widens the letters along the line (1 = as designed).</param>
    bool TryAddText(int pageIndex, string fontName, string text, double x, double y, double fontSize, PdfColor color, double stretch = 1);

    /// <summary>
    /// Where <paramref name="text"/> has ink, for size 1 and the pen starting at 0,0 on the baseline (y down, so letters have a
    /// negative top). Null when there is no such font or it lacks a character.
    /// </summary>
    PdfRect? Ink(string fontName, string text) => null;

    /// <summary>
    /// Lets <paramref name="fontName"/> also set <paramref name="characters"/>, taken from a font file with one face (an
    /// installed copy of the font); only their glyphs are embedded. False when the file lacks one of them.
    /// </summary>
    bool AddFile(string fontName, byte[] file, string characters) => false;
}
