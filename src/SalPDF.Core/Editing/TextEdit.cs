// Copyright (C) 2026 SalSoftware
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

/// <summary>One line of the text an edit replaces: its box and baseline.</summary>
public readonly record struct EditedLine(PdfRect Area, double Baseline)
{
    /// <summary>The words of the line when they are pixels (a scan or a picture, see <see cref="SeenText"/>); null for real text.</summary>
    public IReadOnlyList<EditedWord>? Words { get; init; }

    /// <summary>The words that follow on the line; they move when the new text is wider or narrower.</summary>
    public IReadOnlyList<EditedWord>? After { get; init; }
}

/// <summary>A word after the edited text on the same line. It moves when the new text is wider or narrower.</summary>
/// <param name="Glyphs">Where its characters are drawn from (<see cref="TextEdit.Glyphs"/>).</param>
public sealed record FollowingText(string Text, double X, double Baseline, double FontSize, string FontName, StandardFont Font,
    TextStyle Style, PdfColor Color, IReadOnlyList<PdfRect> Glyphs);

/// <summary>
/// Replaces a piece of text on a page. Positions are in points of the source page as the engine shows it (its own
/// <c>/Rotate</c> applied, the rotation added in the edit not), turned back for text that does not run from left to right
/// (<see cref="Direction"/>).
/// <para>Native text: the original glyphs (<see cref="Glyphs"/>) are removed from the content (true removal, not a
/// cover) and the new text is set in a standard font. Scanned text (<see cref="IsScan"/>): the area is painted with
/// <see cref="Background"/>, the new text is drawn on it, and the page is flattened to a new image when saved, so the
/// old wording is gone from the pixels too (SalPDF 0.28 behaviour).</para>
/// </summary>
public sealed record TextEdit
{
    /// <summary>
    /// Which way the text runs on the page (<see cref="TextDirections"/>): 0, 90, 180 or 270 degrees clockwise. Every position in
    /// the edit is on the page turned back by that, where the text stands upright; it is written in the same direction again.
    /// </summary>
    public int Direction { get; init; }

    /// <summary>The original text's box: what is removed (native) or painted over (scan).</summary>
    public required PdfRect Area { get; init; }

    /// <summary>
    /// Small boxes around the pen position of every character replaced: exactly those are removed, so text around them
    /// stays whatever the size of its font's box. Null when the positions are unknown: the middle of each line then.
    /// </summary>
    public IReadOnlyList<PdfRect>? Glyphs { get; init; }

    /// <summary>The lines replaced, in reading order: each line of the new text starts where the old one did.</summary>
    public IReadOnlyList<EditedLine> Lines { get; init; } = [];

    /// <summary>The rest of the last line, which makes room for the new text.</summary>
    public IReadOnlyList<FollowingText> Following { get; init; } = [];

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

    /// <summary>
    /// The words on the page are part of a picture lying over the real text (<see cref="Glyphs"/>), or with no text under
    /// it. Their pixels are removed too and the area painted with <see cref="Background"/>; otherwise the old words would
    /// still show behind the new ones. Unlike a scan edit the page stays text.
    /// </summary>
    public bool InPicture { get; init; }

    /// <summary>
    /// For words that are pixels (<see cref="EditedLine.Words"/>): font, size and place are those of the original. The words
    /// that were not changed stay as they are then, and the new ones are fitted to them. False once a look was chosen.
    /// </summary>
    public bool KeepsLook { get; init; }

    /// <summary>Widening of the original font's letters along the line (1 = as designed); pictures of text are often stretched.</summary>
    public double Stretch { get; init; } = 1;

    /// <summary>
    /// The new text of a paragraph typed in place (<see cref="ParagraphText"/>), every piece where it goes and in its own look;
    /// <see cref="Glyphs"/> are removed and nothing else is laid out. An empty font name stands for the standard face. Null for
    /// other edits.
    /// </summary>
    public IReadOnlyList<FollowingText>? Placed { get; init; }

    /// <summary>Paint for the area of a scan edit, or of words in a picture.</summary>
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
            var left = i < edit.Lines.Count ? edit.Lines[i].Area.X : edit.Area.X;
            var x = edit.Alignment switch
            {
                TextAlignment.Center => edit.Area.X + (edit.Area.Width - width) / 2,
                TextAlignment.Right => edit.Area.Right - width,
                _ => left,
            };
            result.Add(new PlacedLine(lines[i], x + edit.OffsetX, BaselineOf(edit, i) + edit.OffsetY));
        }
        return result;
    }

    /// <summary>The baselines of the original lines, unless the new size needs more room; further lines follow at the same distance.</summary>
    private static double BaselineOf(TextEdit edit, int line)
    {
        var apart = edit.FontSize * TextEdit.LineSpacing;
        var lines = edit.Lines;
        if (lines.Count < 2) return edit.Baseline + line * apart;
        var pitch = LinePitch(edit);
        if (pitch is { } p && edit.FontSize > p * 1.05) return edit.Baseline + line * apart;
        return line < lines.Count ? lines[line].Baseline : lines[^1].Baseline + (line - lines.Count + 1) * (pitch ?? apart);
    }

    /// <summary>Distance between the baselines of the original lines, or null for one line.</summary>
    public static double? LinePitch(TextEdit edit)
    {
        ArgumentNullException.ThrowIfNull(edit);
        var steps = edit.Lines.Zip(edit.Lines.Skip(1), (a, b) => b.Baseline - a.Baseline).Where(d => d > 1).Order().ToList();
        return steps.Count == 0 ? null : steps[steps.Count / 2];
    }

    private static double? OriginalWidth(IPageFonts? fonts, TextEdit edit, string text) =>
        fonts is not null && edit.OriginalFont is { } name ? fonts.Measure(name, text, edit.FontSize) * edit.Stretch : null;

    /// <summary>The box covering both what the edit removes and the new text: where clicking edits it again (on the page
    /// turned back by <see cref="TextEdit.Direction"/>, like the edit itself).</summary>
    public static PdfRect Bounds(IPdfDocument measure, TextEdit edit)
    {
        ArgumentNullException.ThrowIfNull(edit);
        double x0 = edit.Area.X, y0 = edit.Area.Y, x1 = edit.Area.Right, y1 = edit.Area.Bottom;
        if (edit.Placed is { } placed)
            foreach (var piece in placed)
            {
                x0 = Math.Min(x0, piece.X);
                x1 = Math.Max(x1, piece.X + measure.MeasureText(piece.Text, piece.FontSize, piece.Font, piece.Style) * edit.Stretch);
                y0 = Math.Min(y0, piece.Baseline - piece.FontSize * 0.8);
                y1 = Math.Max(y1, piece.Baseline + piece.FontSize * 0.25);
            }
        else foreach (var line in Layout(measure, edit))
        {
            var width = measure.MeasureText(line.Text, edit.FontSize, edit.Font, edit.Style) * edit.Stretch;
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
        using var fonts = edits.Any(e => e.OriginalFont is not null || e.Following.Count > 0 || e.Placed is not null) ? document.OpenPageFonts(pageIndex) : null;
        // One after the other: a later edit was made on the page as the earlier ones left it.
        foreach (var edit in edits) ApplyUpright(document, pageIndex, edit, fonts);
        if (flatten && edits.Any(e => e.IsScan)) document.FlattenPage(pageIndex, ScanDpi(document.GetPageSize(pageIndex)));
    }

    /// <summary>Turns the page while the edit is applied, so text that runs down or up the page is handled like any other.</summary>
    private static void ApplyUpright(IPdfDocument document, int pageIndex, TextEdit edit, IPageFonts? fonts)
    {
        if (edit.Direction == 0)
        {
            Apply(document, pageIndex, edit, fonts);
            return;
        }
        var rotation = document.GetPageRotation(pageIndex);
        document.SetPageRotation(pageIndex, PageReference.Normalize(rotation - edit.Direction));
        try { Apply(document, pageIndex, edit, fonts); }
        finally { document.SetPageRotation(pageIndex, rotation); }
    }

    private static void Apply(IPdfDocument document, int pageIndex, TextEdit edit, IPageFonts? fonts)
    {
        if (edit.KeepsLook && edit.Lines.Any(l => l.Words is not null))
        {
            PictureTextEditor.Apply(document, pageIndex, edit, fonts);
            return;
        }
        if (edit.Placed is { } placed)
        {
            Place(document, pageIndex, edit, placed, fonts);
            return;
        }
        // One font for the whole edit: the original when it has every character of every line.
        var original = fonts is not null && edit.OriginalFont is { } name && TextFit.CanSet(fonts, name, edit.Style, edit.Text, edit.OriginalText);
        var lines = Layout(document, edit, original ? fonts : null);
        var shift = edit.IsScan || edit.InPicture ? 0 : Shift(document, edit, original ? fonts : null, fonts);

        IEnumerable<PdfRect> areas = edit.Lines.Count > 0 ? edit.Lines.Select(l => l.Area) : [edit.Area];
        if (edit.IsScan)
            foreach (var area in areas) document.FillRectangle(pageIndex, area, edit.Background);
        else if (edit.InPicture)
        {
            var before = document.Render(pageIndex, PictureTextEditor.Dpi);
            foreach (var area in areas) PictureTextEditor.Erase(document, pageIndex, edit, before, area, null);
        }
        else if (edit.Glyphs is { } glyphs)
            document.RemoveGlyphs(pageIndex, shift == 0 ? glyphs : [.. glyphs, .. edit.Following.SelectMany(f => f.Glyphs)]);
        else
            foreach (var area in areas) document.RemoveText(pageIndex, RemovalBand(area));

        foreach (var line in lines)
        {
            if (original && fonts!.TryAddText(pageIndex, edit.OriginalFont!, line.Text, line.X, line.Y, edit.FontSize, edit.Color, edit.Stretch)) continue;
            document.AddText(pageIndex, line.Text, line.X, line.Y, edit.FontSize, edit.Color, 1, 0, edit.Font, edit.Style, edit.Stretch);
        }
        if (shift == 0) return;
        foreach (var word in edit.Following)
        {
            if (fonts is not null && fonts.TryAddText(pageIndex, word.FontName, word.Text, word.X + shift, word.Baseline, word.FontSize, word.Color)) continue;
            document.AddText(pageIndex, word.Text, word.X + shift, word.Baseline, word.FontSize, word.Color, 1, 0, word.Font, word.Style);
        }
    }

    private static void Place(IPdfDocument document, int pageIndex, TextEdit edit, IReadOnlyList<FollowingText> placed, IPageFonts? fonts)
    {
        // All characters of a font at once: a font installed here is then added once, not for every piece.
        if (fonts is not null)
            foreach (var look in placed.Where(p => p.FontName.Length > 0).GroupBy(p => (p.FontName, p.Style)))
                if (look.Any(p => fonts.Measure(p.FontName, p.Text, 1) is null))
                    TextFit.CanSet(fonts, look.Key.FontName, look.Key.Style, string.Concat(look.Select(p => p.Text)));
        document.RemoveGlyphs(pageIndex, edit.Glyphs ?? []);
        foreach (var p in placed)
            if (p.FontName.Length == 0 || fonts is null || !fonts.TryAddText(pageIndex, p.FontName, p.Text, p.X, p.Baseline, p.FontSize, p.Color, edit.Stretch))
                document.AddText(pageIndex, p.Text, p.X, p.Baseline, p.FontSize, p.Color, 1, 0, p.Font, p.Style, edit.Stretch);
    }

    /// <summary>
    /// How far the rest of the line moves to make room for the new text (negative: closes the gap). 0 when it stays: the
    /// text was aligned or moved by hand, has another number of lines, or the rest cannot be set again looking the same.
    /// </summary>
    private static double Shift(IPdfDocument document, TextEdit edit, IPageFonts? measured, IPageFonts? fonts)
    {
        if (edit.Following.Count == 0 || edit.Glyphs is null || edit.Lines.Count == 0 || edit.Alignment != TextAlignment.Left ||
            edit.OffsetX != 0 || edit.OffsetY != 0) return 0;
        var lines = edit.Text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        if (lines.Length != edit.Lines.Count) return 0;
        var width = lines[^1].Length == 0 ? 0
            : OriginalWidth(measured, edit, lines[^1]) ?? document.MeasureText(lines[^1], edit.FontSize, edit.Font, edit.Style);
        var shift = width - edit.Lines[^1].Area.Width;
        if (Math.Abs(shift) < 0.1) return 0;
        return edit.Following.All(f => IsStandard(f.FontName) || fonts?.Measure(f.FontName, f.Text, f.FontSize) is not null) ? shift : 0;
    }

    /// <summary>One of the standard faces, which <see cref="IPdfDocument.AddText(int, string, double, double, double, PdfColor, double, double, StandardFont, TextStyle, double)"/> sets itself.</summary>
    private static bool IsStandard(string fontName) =>
        FontNames.RawFamily(fontName) is "Helvetica" or "Times" or "Courier" or "NimbusSans" or "NimbusRoman" or "NimbusMonoPS";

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
