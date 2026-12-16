// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using SalPDF.Core.Fonts;
using SalPDF.Engine;

namespace SalPDF.Core.Editing;

/// <summary>
/// The size, width and baselines that make a font set words exactly over the ink they have on the page. Pictures of text
/// are often scaled more one way than the other, so the width is fitted on its own.
/// </summary>
/// <param name="Size">Font size in points.</param>
/// <param name="Stretch">Widening of the letters (1 = as designed).</param>
/// <param name="Baselines">One per line.</param>
public sealed record TextFit(double Size, double Stretch, IReadOnlyList<double> Baselines)
{
    /// <summary>A font to set or measure text with: the ink box and the advance width of a text at size 1.</summary>
    internal readonly record struct Face(Func<string, PdfRect?> Ink, Func<string, double?> Width);

    internal static Face Standard(IPdfDocument document, StandardFont font, TextStyle style) =>
        new(t => document.MeasureInk(t, font, style), t => document.MeasureText(t, 1000, font, style) / 1000);

    internal static Face Page(IPageFonts fonts, string name) => new(t => fonts.Ink(name, t), t => fonts.Measure(name, t, 1000) / 1000);

    /// <summary>Null when the font has none of the words.</summary>
    internal static TextFit? Of(IReadOnlyList<EditedLine> lines, Face face) => Measure(lines, face)?.Fit;

    /// <summary>The fit, and how far the words are off it (0 = all boxes match).</summary>
    internal static (TextFit Fit, double Error)? Measure(IReadOnlyList<EditedLine> lines, Face face)
    {
        var words = lines.SelectMany((l, i) => (l.Words ?? []).Select(w => (Line: i, w.Ink, Face: w.Text.Any(char.IsLetterOrDigit) ? face.Ink(w.Text) : null)))
            .Where(w => w.Face is { Height: > 0.2, Width: > 0.05 }).Select(w => (w.Line, w.Ink, Face: w.Face!.Value)).ToList();
        if (words.Count == 0) return null;
        var size = Middle(words.Select(w => (w.Ink.Height / w.Face.Height, w.Ink.Width)));
        var stretch = Math.Clamp(Middle(words.Select(w => (w.Ink.Width / (w.Face.Width * size), w.Ink.Width))), 0.4, 2.5);
        if (Math.Abs(stretch - 1) < 0.025) stretch = 1;
        var baselines = new List<double>();
        for (var i = 0; i < lines.Count; i++)
        {
            var own = words.Where(w => w.Line == i).Select(w => (w.Ink.Y + w.Ink.Height / 2 - (w.Face.Y + w.Face.Height / 2) * size, w.Ink.Width)).ToList();
            baselines.Add(own.Count > 0 ? Middle(own) : lines[i].Baseline);
        }
        var error = words.Sum(w => Math.Abs(w.Ink.Width - w.Face.Width * size * stretch) + 2 * Math.Abs(w.Ink.Height - w.Face.Height * size)) /
            words.Sum(w => w.Ink.Width);
        return (new TextFit(size, stretch, baselines), error);
    }

    /// <summary><paramref name="edit"/> with the size, width and baselines that fit its font to the words on the page.</summary>
    internal static TextEdit Apply(TextEdit edit, IPdfDocument document, IPageFonts? fonts)
    {
        TextFit? fit = null;
        if (edit.OriginalFont is { } name)
        {
            if (fonts is not null)
            {
                CanSet(fonts, name, edit.Style, edit.Text); // a font that has only some of the words can still be measured by them
                fit = Of(edit.Lines, Page(fonts, name));
            }
            if (fit is null) edit = edit with { OriginalFont = null };
        }
        fit ??= Of(edit.Lines, Standard(document, edit.Font, edit.Style));
        return fit is null ? edit : edit with
        {
            FontSize = Math.Round(fit.Size, 1),
            Stretch = fit.Stretch,
            Baseline = fit.Baselines[0],
            Lines = [.. edit.Lines.Select((l, i) => l with { Baseline = fit.Baselines[i] })],
        };
    }

    /// <summary>The median, a word counting by its width.</summary>
    private static double Middle(IEnumerable<(double Value, double Weight)> values)
    {
        var sorted = values.OrderBy(v => v.Value).ToList();
        var half = sorted.Sum(v => v.Weight) / 2;
        foreach (var (value, weight) in sorted)
            if ((half -= weight) <= 0) return value;
        return sorted[^1].Value;
    }

    /// <summary>
    /// Makes sure <paramref name="fonts"/> can set <paramref name="text"/> in the font <paramref name="name"/>: from the page, or
    /// else from the same font installed here (the page usually has only the characters it shows).
    /// </summary>
    internal static bool CanSet(IPageFonts fonts, string name, TextStyle style, string text, string alsoMeasure = "")
    {
        static string OneLine(string s) => s.Replace("\r", "", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal);
        static string Characters(string s) => new([.. s.Distinct()]);
        text = OneLine(text);
        if (fonts.Measure(name, text, 1) is not null) return true;
        if (FontCatalog.Current.FindExact(FontNames.RawFamily(name), style.HasFlag(TextStyle.Bold), style.HasFlag(TextStyle.Italic)) is not { } face ||
            FontCatalog.Load(face) is not { } file) return false;
        return (fonts.AddFile(name, file, Characters(text + " " + OneLine(alsoMeasure))) || fonts.AddFile(name, file, Characters(text + " "))) &&
            fonts.Measure(name, text, 1) is not null;
    }
}
