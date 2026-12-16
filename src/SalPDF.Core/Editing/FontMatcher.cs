// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using SalPDF.Engine;

namespace SalPDF.Core.Editing;

/// <summary>
/// Finds the font of words that are only pixels: every candidate sets the same words over them, the closest one wins. The
/// candidates are the standard faces and common office fonts installed here.
/// </summary>
internal static class FontMatcher
{
    private static readonly string[] Installed =
        ["Calibri", "Cambria", "Aptos", "Segoe UI", "Verdana", "Tahoma", "Georgia", "Garamond", "Trebuchet MS", "Candara", "Book Antiqua",
         "Century Gothic", "Arial Narrow", "Open Sans", "Roboto", "DejaVu Sans", "Carlito", "Caladea"];

    private static readonly (TextStyle Style, string Suffix)[] Styles =
        [(TextStyle.None, ""), (TextStyle.Bold, "-Bold"), (TextStyle.Italic, "-Italic"), (TextStyle.Bold | TextStyle.Italic, "-BoldItalic")];

    private sealed record Candidate(string? Name, StandardFont Font, TextStyle Style, TextFit Fit, double Error);

    /// <summary><paramref name="edit"/> with the font of its words.</summary>
    /// <param name="edit">The words (<see cref="EditedLine.Words"/>).</param>
    /// <param name="scratch">A document with one page to try on; its content is lost.</param>
    /// <param name="picture">The page with the words.</param>
    /// <param name="pixelsPerPoint">Resolution of <paramref name="picture"/>.</param>
    /// <param name="cancellationToken">Stops between two fonts.</param>
    public static TextEdit Match(TextEdit edit, IPdfDocument scratch, PdfBitmap picture, double pixelsPerPoint, CancellationToken cancellationToken)
    {
        // The longest line says most, and one is enough.
        var line = edit.Lines.MaxBy(l => l.Area.Width);
        if (line.Words is not { } words) return edit;
        EditedLine[] lines = [line];
        var text = string.Join(' ', words.Select(w => w.Text));
        using var fonts = scratch.OpenPageFonts(0);
        var candidates = new List<Candidate>();
        foreach (var font in (StandardFont[])[StandardFont.Helvetica, StandardFont.Times, StandardFont.Courier])
            foreach (var (style, _) in Styles)
                if (TextFit.Measure(lines, TextFit.Standard(scratch, font, style)) is var (fit, error)) candidates.Add(new Candidate(null, font, style, fit, error));
        if (fonts is not null)
            foreach (var family in Installed)
                foreach (var (style, suffix) in Styles)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var name = family.Replace(" ", "", StringComparison.Ordinal) + suffix;
                    if (TextFit.CanSet(fonts, name, style, text) && TextFit.Measure(lines, TextFit.Page(fonts, name)) is var (fit, error))
                        candidates.Add(new Candidate(name, StandardFont.Helvetica, style, fit, error));
                }
        static double Distortion(Candidate c) => 0.4 * Math.Abs(Math.Log(c.Fit.Stretch));
        var best = candidates.OrderBy(c => 10 * c.Error + Distortion(c)).Take(8).ToList();
        if (best.Count == 0) return edit;

        // One under the other on an empty page, then compared with the original pixel by pixel.
        var page = scratch.GetPageSize(0);
        scratch.FlattenPage(0, 10);
        scratch.FillRectangle(0, new PdfRect(0, 0, page.Width, page.Height), new PdfColor(255, 255, 255));
        var (top, height) = (line.Area.Y - 1, line.Area.Height + 2);
        var rows = new List<(Candidate Candidate, double Y)>();
        foreach (var c in best)
        {
            var y = 2 + rows.Count * (height * 1.5 + 2);
            if (y + height > page.Height) break;
            var face = c.Name is null ? TextFit.Standard(scratch, c.Font, c.Style) : TextFit.Page(fonts!, c.Name);
            foreach (var w in words)
            {
                if (face.Ink(w.Text) is not { } ink) continue;
                var (x, baseline) = (w.Ink.X - ink.X * c.Fit.Size * c.Fit.Stretch, y + c.Fit.Baselines[0] - top);
                if (c.Name is null) scratch.AddText(0, w.Text, x, baseline, c.Fit.Size, PdfColor.Black, 1, 0, c.Font, c.Style, c.Fit.Stretch);
                else fonts!.TryAddText(0, c.Name, w.Text, x, baseline, c.Fit.Size, PdfColor.Black, c.Fit.Stretch);
            }
            rows.Add((c, y));
        }
        if (rows.Count == 0) return edit;
        var tried = scratch.Render(0, pixelsPerPoint * 72, cancellationToken);
        var (paper, color) = ScanColors.Sample(picture, line.Area, pixelsPerPoint);
        var contrast = Math.Max(1, Math.Abs(Luma(paper) - Luma(color)));
        var x0 = Math.Max(0, (int)((line.Area.X - 1) * pixelsPerPoint));
        var x1 = Math.Min(Math.Min(picture.Width, tried.Width), (int)((line.Area.Right + 1) * pixelsPerPoint));
        var winner = rows.MinBy(r =>
        {
            double difference = 0, all = 1;
            for (var i = 0; i < (int)(height * pixelsPerPoint); i++)
            {
                int from = (int)Math.Round(top * pixelsPerPoint) + i, to = (int)Math.Round(r.Y * pixelsPerPoint) + i;
                if (from < 0 || from >= picture.Height || to >= tried.Height) continue;
                for (var x = x0; x < x1; x++)
                {
                    var ink = Math.Clamp(Math.Abs(Luma(paper) - Luma(picture, x, from)) / contrast, 0, 1);
                    difference += Math.Abs(ink - (255 - Luma(tried, x, to)) / 255);
                    all += ink;
                }
            }
            return difference / all + Distortion(r.Candidate);
        }).Candidate;
        return edit with { OriginalFont = winner.Name, Font = winner.Font, Style = winner.Style };
    }

    private static double Luma(PdfColor c) => (c.R * 299 + c.G * 587 + c.B * 114) / 1000.0;

    private static double Luma(PdfBitmap b, int x, int y)
    {
        var i = y * b.Stride + x * 4;
        return (b.Pixels[i + 2] * 299 + b.Pixels[i + 1] * 587 + b.Pixels[i] * 114) / 1000.0;
    }
}
