// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using SalPDF.Engine;

namespace SalPDF.Core.Editing;

/// <summary>
/// Changes words that are pixels (<see cref="TextEdit.KeepsLook"/>). What was not changed stays exactly as it is: only the
/// words that differ are erased and set again, in the original's font, size, width and baseline. The words after them move
/// along.
/// </summary>
internal static class PictureTextEditor
{
    /// <summary>The resolution the page is read at and moved words are written at.</summary>
    public const double Dpi = 300;

    private const double Scale = Dpi / 72;

    private readonly record struct Piece(string Text, double X, double Baseline);

    /// <summary>Applies one edit; <paramref name="fonts"/> are those of the page before any edit.</summary>
    public static void Apply(IPdfDocument document, int pageIndex, TextEdit edit, IPageFonts? fonts)
    {
        // The original font needs only the words that are new: those that stay are not set again.
        var known = edit.Lines.SelectMany(l => l.Words ?? []).Select(w => w.Text).ToHashSet();
        var fresh = string.Join(' ', edit.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Where(w => !known.Contains(w)));
        if (edit.OriginalFont is null || fonts is null || !TextFit.CanSet(fonts, edit.OriginalFont, edit.Style, edit.Text, edit.OriginalText) &&
            (!TextFit.CanSet(fonts, edit.OriginalFont, edit.Style, fresh) || TextFit.Of(edit.Lines, TextFit.Page(fonts, edit.OriginalFont)) is null)) fonts = null;
        var face = fonts is null ? TextFit.Standard(document, edit.Font, edit.Style) : TextFit.Page(fonts, edit.OriginalFont!);
        var fit = TextFit.Of(edit.Lines, face) ?? new TextFit(edit.FontSize, 1, [.. edit.Lines.Select(l => l.Baseline)]);
        var em = fit.Size * fit.Stretch;
        var texts = edit.Text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var before = document.Render(pageIndex, Dpi);
        var pieces = new List<Piece>();
        var moved = new List<(PdfRect From, double Shift)>();
        double Pen(EditedWord w) => w.Ink.X - (face.Ink(w.Text)?.X ?? 0) * em;

        for (var i = 0; i < edit.Lines.Count; i++)
        {
            var line = edit.Lines[i];
            var old = line.Words ?? [];
            var now = i < texts.Length ? texts[i].Split(' ', StringSplitOptions.RemoveEmptyEntries) : [];
            // The words before and after the change stay.
            var head = 0;
            while (head < old.Count && head < now.Length && old[head].Text == now[head]) head++;
            var tail = 0;
            while (tail < old.Count - head && tail < now.Length - head && old[old.Count - 1 - tail].Text == now[now.Length - 1 - tail]) tail++;
            var gone = old.Skip(head).Take(old.Count - head - tail).ToList();
            var added = string.Join(' ', now.Skip(head).Take(now.Length - head - tail));
            if (gone.Count == 0 && added.Length == 0) continue;
            List<EditedWord> rest = [.. old.Skip(old.Count - tail), .. line.After ?? []];

            // Where the pen stands for the first new word.
            var previous = head > 0 ? old[head - 1] : (EditedWord?)null;
            double x;
            if (gone.Count > 0) x = Pen(gone[0]);
            else if (previous is { } p) x = face.Width(p.Text + " ") is { } width ? Pen(p) + width * em : p.Ink.Right + 0.25 * em;
            else x = rest.Count > 0 ? Pen(rest[0]) : line.Area.X;

            if (rest.Count > 0)
            {
                var shift = x + (added.Length == 0 ? 0 : (face.Width(added + " ") ?? 0) * em) - Pen(rest[0]);
                // Text of about the same length leaves the rest alone.
                if (Math.Abs(shift) > 0.03 * em) moved.Add((rest.Select(r => r.Ink).Aggregate(TextRuns.Union), shift));
                else rest.Clear();
            }
            var erased = gone.Concat(rest).Select(g => g.Ink).ToList();
            if (erased.Count > 0) Erase(document, pageIndex, edit, before, erased.Aggregate(TextRuns.Union), previous?.Ink.Right);
            if (added.Length > 0) pieces.Add(new Piece(added, x, fit.Baselines[i]));
        }
        // Lines added below the last one.
        var pitch = TextEditor.LinePitch(edit) ?? fit.Size * TextEdit.LineSpacing;
        for (var i = edit.Lines.Count; i < texts.Length; i++)
            if (texts[i].Trim() is { Length: > 0 } text)
                pieces.Add(new Piece(text, edit.Lines[^1].Area.X - (face.Ink(text)?.X ?? 0) * em, fit.Baselines[^1] + (i - edit.Lines.Count + 1) * pitch));

        foreach (var (from, shift) in moved)
        {
            int x0 = Math.Max(0, (int)Math.Floor((from.X - 0.4) * Scale)), x1 = Math.Min(before.Width, (int)Math.Ceiling((from.Right + 0.4) * Scale));
            int y0 = Math.Max(0, (int)Math.Floor((from.Y - 0.4) * Scale)), y1 = Math.Min(before.Height, (int)Math.Ceiling((from.Bottom + 0.4) * Scale));
            if (x1 > x0 && y1 > y0)
                document.AddImage(pageIndex, new PdfRect(x0 / Scale + shift, y0 / Scale, (x1 - x0) / Scale, (y1 - y0) / Scale), ScanColors.Crop(before, x0, y0, x1, y1));
        }
        foreach (var piece in pieces)
        {
            if (fonts is not null && fonts.TryAddText(pageIndex, edit.OriginalFont!, piece.Text, piece.X, piece.Baseline, fit.Size, edit.Color, fit.Stretch)) continue;
            document.AddText(pageIndex, piece.Text, piece.X, piece.Baseline, fit.Size, edit.Color, 1, 0, edit.Font, edit.Style, fit.Stretch);
        }
    }

    /// <summary>
    /// Takes the words in <paramref name="area"/> off the page: the hidden text there, their pixels
    /// (<see cref="TextEdit.InPicture"/>), and paper in their place. Ink reaching in from the lines above and below stays.
    /// </summary>
    /// <param name="document">The document to change.</param>
    /// <param name="pageIndex">The page.</param>
    /// <param name="edit">What it is for.</param>
    /// <param name="before">The page at <see cref="Dpi"/> before the edit.</param>
    /// <param name="area">The box around the words.</param>
    /// <param name="notBefore">The end of the word that stays before them: nothing left of it is touched.</param>
    public static void Erase(IPdfDocument document, int pageIndex, TextEdit edit, PdfBitmap before, PdfRect area, double? notBefore)
    {
        // Between the word that stays and the first that goes: at most half the gap.
        var limit = notBefore is { } end ? Math.Min((end + area.X) / 2, area.X) : double.MinValue;
        if (edit.Glyphs is { } hidden)
        {
            // The hidden text does not stand exactly under the picture.
            var slack = Math.Max(area.Height * 0.4, 1);
            PdfRect[] here = [.. hidden.Where(g => g.X + g.Width / 2 is var x && g.Y + g.Height / 2 is var y &&
                x >= Math.Max(area.X - slack, limit) && x <= area.Right + slack && y >= area.Y && y <= area.Bottom + slack)];
            if (here.Length > 0) document.RemoveGlyphs(pageIndex, here);
        }
        // Soft edges of the letters reach a little outside their box; whole pixels are removed, and those on the edge reach
        // further still and would leave a dark line around the area.
        var edge = Math.Clamp(edit.FontSize * 0.04, 0.5, 2);
        var left = Math.Max(area.X - edge, limit + 0.3);
        var covered = new PdfRect(left, area.Y - edge, area.Right + edge - left, area.Height + 2 * edge);
        static double Snap(double v, bool up) => (up ? Math.Ceiling(v * Scale) : Math.Floor(v * Scale)) / Scale;
        var (x0, y0) = (Math.Max(0, Snap(Math.Max(covered.X - 0.75, limit), false)), Math.Max(0, Snap(covered.Y - 0.75, false)));
        var painted = new PdfRect(x0, y0, Snap(covered.Right + 0.75, true) - x0, Snap(covered.Bottom + 0.75, true) - y0);
        if (edit.InPicture) document.RemoveImagePixels(pageIndex, covered);
        if (ScanColors.PaperWithNeighbours(before, painted, Scale, edit.Background) is { } picture) document.AddImage(pageIndex, painted, picture);
        else document.FillRectangle(pageIndex, painted, edit.Background);
    }
}
