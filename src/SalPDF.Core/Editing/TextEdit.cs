// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using SalPDF.Engine;

namespace SalPDF.Core.Editing;

public enum TextAlignment
{
    Left,
    Center,
    Right,

    /// <summary>Both edges straight (text boxes; a text edit keeps it as <see cref="Left"/>).</summary>
    Justify,
}

/// <summary>
/// Replaces a piece of text on a page. Positions are in points of the source page as the engine shows it (its own
/// <c>/Rotate</c> applied, the rotation added in the edit not).
/// <para>Native text: the original glyphs under <see cref="Area"/> are removed from the content (true removal, not a
/// cover) and the new text is set in a standard font. Scanned text (<see cref="IsScan"/>): the area is painted with
/// <see cref="Background"/>, the new text is drawn on it, and the page is flattened to a new image when saved, so the
/// old wording is gone from the pixels too (SalPDF 0.28 behaviour).</para>
/// </summary>
public sealed record TextEdit
{
    /// <summary>The original text's box: what is removed (native) or painted over (scan).</summary>
    public required PdfRect Area { get; init; }

    public required string OriginalText { get; init; }

    /// <summary>The new text; may span several lines (<c>\n</c>). Empty removes the original.</summary>
    public required string Text { get; init; }

    public double FontSize { get; init; } = 12;

    /// <summary>The standard face used when the original font cannot set the text (or one was chosen).</summary>
    public StandardFont Font { get; init; }

    /// <summary>
    /// The page font of the original text (<see cref="TextChar.FontName"/>): the new text is set in it when it has every
    /// character, so it looks like the rest of the page. Null to use <see cref="Font"/> (a face or style was chosen).
    /// </summary>
    public string? OriginalFont { get; init; }

    /// <summary>Bold and/or Italic.</summary>
    public TextStyle Style { get; init; }

    public PdfColor Color { get; init; } = PdfColor.Black;

    public TextAlignment Alignment { get; init; }

    /// <summary>Baseline of the first line, in points from the top of the page.</summary>
    public required double Baseline { get; init; }

    /// <summary>Moves the new text (points) without moving what is removed.</summary>
    public double OffsetX { get; init; }

    public double OffsetY { get; init; }

    public bool IsScan { get; init; }

    /// <summary>Paint for the area of a scan edit.</summary>
    public PdfColor Background { get; init; } = new(255, 255, 255);

    /// <summary>Distance between baselines of the new text, as a multiple of the font size.</summary>
    public const double LineSpacing = 1.2;
}

/// <summary>Writes <see cref="TextEdit"/>s into a page: the same code for saving and for the on-screen preview.</summary>
public static class TextEditor
{
    /// <summary>One line of new text and where its baseline starts.</summary>
    public readonly record struct PlacedLine(string Text, double X, double Y);

    /// <summary>Lays out the lines of <paramref name="edit"/> in the width of its area, aligned as asked.</summary>
    public static IReadOnlyList<PlacedLine> Layout(IPdfDocument measure, TextEdit edit) => Layout(measure, edit, null);

    /// <summary>Like <see cref="Layout(IPdfDocument, TextEdit)"/>, measuring in the original font when it sets the text.</summary>
    public static IReadOnlyList<PlacedLine> Layout(IPdfDocument measure, TextEdit edit, IPageFonts? fonts)
    {
        ArgumentNullException.ThrowIfNull(measure);
        ArgumentNullException.ThrowIfNull(edit);
        var lines = edit.Text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var result = new List<PlacedLine>(lines.Length);
        for (var i = 0; i < lines.Length; i++)
        {
            if (lines[i].Length == 0) continue;
            var width = edit.Alignment == TextAlignment.Left ? 0
                : OriginalWidth(fonts, edit, lines[i]) ?? measure.MeasureText(lines[i], edit.FontSize, edit.Font, edit.Style);
            var x = edit.Alignment switch
            {
                TextAlignment.Center => edit.Area.X + (edit.Area.Width - width) / 2,
                TextAlignment.Right => edit.Area.Right - width,
                _ => edit.Area.X,
            };
            result.Add(new PlacedLine(lines[i], x + edit.OffsetX, edit.Baseline + i * edit.FontSize * TextEdit.LineSpacing + edit.OffsetY));
        }
        return result;
    }

    private static double? OriginalWidth(IPageFonts? fonts, TextEdit edit, string text) =>
        fonts is not null && edit.OriginalFont is { } name ? fonts.Measure(name, text, edit.FontSize) : null;

    /// <summary>The box covering both what the edit removes and the new text: where clicking edits it again.</summary>
    public static PdfRect Bounds(IPdfDocument measure, TextEdit edit)
    {
        ArgumentNullException.ThrowIfNull(edit);
        double x0 = edit.Area.X, y0 = edit.Area.Y, x1 = edit.Area.Right, y1 = edit.Area.Bottom;
        foreach (var line in Layout(measure, edit))
        {
            var width = measure.MeasureText(line.Text, edit.FontSize, edit.Font, edit.Style);
            x0 = Math.Min(x0, line.X);
            x1 = Math.Max(x1, line.X + width);
            y0 = Math.Min(y0, line.Y - edit.FontSize * 0.8);
            y1 = Math.Max(y1, line.Y + edit.FontSize * 0.25);
        }
        return new PdfRect(x0, y0, x1 - x0, y1 - y0);
    }

    /// <summary>Applies <paramref name="edits"/> to page <paramref name="pageIndex"/>; with <paramref name="flatten"/>,
    /// a page with scan edits is then replaced by an image of itself (saving), otherwise left as vector (preview).</summary>
    public static void Apply(IPdfDocument document, int pageIndex, IReadOnlyList<TextEdit> edits, bool flatten)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(edits);
        if (edits.Count == 0) return;
        // The original fonts are read before their text is removed: afterwards the page may no longer use them.
        using var fonts = edits.Any(e => e.OriginalFont is not null && !e.IsScan) ? document.OpenPageFonts(pageIndex) : null;
        foreach (var edit in edits)
        {
            if (edit.IsScan) document.FillRectangle(pageIndex, edit.Area, edit.Background);
            else document.RemoveText(pageIndex, RemovalBand(edit.Area));
        }
        foreach (var edit in edits)
        {
            // One font for the whole edit: the original when it has every character of every line.
            var original = fonts is not null && edit.OriginalFont is { } name && !edit.IsScan &&
                fonts.Measure(name, edit.Text.Replace("\r", "", StringComparison.Ordinal).Replace("\n", "", StringComparison.Ordinal), edit.FontSize) is not null;
            foreach (var line in Layout(document, edit, original ? fonts : null))
            {
                if (original && fonts!.TryAddText(pageIndex, edit.OriginalFont!, line.Text, line.X, line.Y, edit.FontSize, edit.Color)) continue;
                document.AddText(pageIndex, line.Text, line.X, line.Y, edit.FontSize, edit.Color, 1, 0, edit.Font, edit.Style);
            }
        }
        if (flatten && edits.Any(e => e.IsScan)) document.FlattenPage(pageIndex, ScanDpi(document.GetPageSize(pageIndex)));
    }

    /// <summary>
    /// The engine removes every glyph whose box (shrunk by a tenth) touches the area. The middle band of the text's box
    /// still meets each of its glyphs but not those of the lines above and below, whose boxes may overlap it.
    /// </summary>
    public static PdfRect RemovalBand(PdfRect area)
    {
        var inset = Math.Min(0.5, area.Width / 4);
        return new PdfRect(area.X + inset, area.Y + area.Height * 0.35, Math.Max(area.Width - 2 * inset, 0.01), Math.Max(area.Height * 0.3, 0.01));
    }

    /// <summary>About 300 DPI for the flattened scan, bounded like 0.28 (1200–4500 pixels across).</summary>
    public static double ScanDpi(PdfSize size)
    {
        var width = Math.Max(size.Width, 1);
        var pixels = Math.Clamp(Math.Ceiling(width * 300 / 72), 1200, 4500);
        return Math.Min(pixels / width * 72, 1200);
    }
}
