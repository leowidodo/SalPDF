// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using Avalonia;
using SalPDF.Core.Editing;
using SalPDF.Core.Viewing;
using SalPDF.Engine;
using SalPDF.UI.Resources;

namespace SalPDF.UI.ViewModels;

/// <summary>
/// The edit tool: dragging over text marks exactly the piece to change, a click takes the whole run under it. Only that
/// text can be changed in the editor; the rest of the page stays.
/// </summary>
public sealed partial class DocumentViewModel
{
    /// <summary>Movement (DIPs) that makes a click a drag.</summary>
    private const double DragStart = 4;

    /// <summary>The mouse is down with the edit tool.</summary>
    private sealed class TextBlockDrag(PageViewModel page, Point start)
    {
        public PageViewModel Page { get; } = page;
        public Point Start { get; } = start;
        public Point Focus { get; set; } = start;
        public bool Moved { get; set; }

        /// <summary>Which way the text runs that is marked (<see cref="TextDirections"/>), known with <see cref="Text"/>.</summary>
        public int Direction { get; set; }

        /// <summary>The text to mark, on the page turned back by <see cref="Direction"/>, or null on a scan: an area is
        /// marked there and read afterwards.</summary>
        public Task<PageText?> Text { get; set; } = Task.FromResult<PageText?>(null);

        public Rect Area => new Rect(Start, Focus).Normalize();
    }

    private TextBlockDrag? _block;

    /// <summary>Mouse down on a page (point in page DIPs): the start of a click or of marking text.</summary>
    public void TextEditPressed(PageViewModel page, Point dip)
    {
        ArgumentNullException.ThrowIfNull(page);
        if (IsBusy) return;
        CancelTextEdit();
        var drag = _block = new TextBlockDrag(page, dip);
        if (page.Page.Rotation == 0) drag.Text = LoadBlockTextAsync(drag);
    }

    public void TextEditMoved(Point dip)
    {
        if (_block is not { } drag) return;
        drag.Focus = dip;
        drag.Moved |= Math.Abs(dip.X - drag.Start.X) >= DragStart || Math.Abs(dip.Y - drag.Start.Y) >= DragStart;
        ShowBlock(drag);
    }

    /// <summary>Mouse up: opens the editor on the marked text, or on the run under a click.</summary>
    public async Task TextEditReleasedAsync()
    {
        if (_block is not { } drag) return;
        _block = null;
        if (!drag.Moved || drag.Page.Page.Rotation != 0)
        {
            drag.Page.SelectionRects = [];
            await BeginTextEditAsync(drag.Page, drag.Start);
            return;
        }
        if (Tool == ViewerTool.EditText && await EditInsertedTextAsync(drag.Page, ToPoints(drag.Page, drag.Start)))
        {
            drag.Page.SelectionRects = [];
            return;
        }
        var area = ToPoints(drag.Area, drag.Page);
        var text = await drag.Text;
        var (start, end) = (ToUpright(drag.Page, drag.Start, drag.Direction), ToUpright(drag.Page, drag.Focus, drag.Direction));
        ShowBlock(drag);
        try
        {
            if (Tool != ViewerTool.EditText || IsBusy || Editor is not null || !Pages.Contains(drag.Page)) return;
            if (text is null) await BeginScanEditAsync(drag.Page, lines => SeenText.In(lines, area));
            else if (BlockRange(drag, text) is var (from, to) && text.Run(from, to) is { } run)
                await OpenRunAsync(drag.Page, run, drag.Direction, lines => SeenText.Between(lines, (start.X, start.Y), (end.X, end.Y)));
            else if (await Renderer.HasImageAsync(drag.Page.Page, area))
                await BeginPictureEditAsync(drag.Page, null, 0, lines => SeenText.In(lines, area));
            else Status = Strings.EditNoText;
        }
        finally
        {
            drag.Page.SelectionRects = [];
        }
    }

    private void EndTextBlock()
    {
        if (_block is not { } drag) return;
        _block = null;
        drag.Page.SelectionRects = [];
    }

    private async Task<PageText?> LoadBlockTextAsync(TextBlockDrag drag)
    {
        try
        {
            var all = await Renderer.GetTextAsync(drag.Page.Page);
            var at = ToPoints(drag.Page, drag.Start);
            drag.Direction = TextDirections.At(all, at.X, at.Y, tolerance: 4);
            var text = new PageText(TextRuns.JoinLines(TextDirections.Upright(all, drag.Direction)));
            var upright = ToUpright(drag.Page, drag.Start, drag.Direction);
            if (!text.IsOnText(upright.X, upright.Y, tolerance: 4) && await Renderer.IsScannedAsync(drag.Page.Page)) text = null;
            if (_block == drag) Avalonia.Threading.Dispatcher.UIThread.Post(() => { if (_block == drag) ShowBlock(drag); });
            return text;
        }
        catch (Exception ex) when (ex is ObjectDisposedException or PdfEngineException or OperationCanceledException)
        {
            return new PageText(new StructuredTextPage(drag.Page.Size, []));
        }
    }

    /// <summary>Marks what would be edited if the mouse were let go now.</summary>
    private static void ShowBlock(TextBlockDrag drag)
    {
        if (!drag.Moved || !drag.Text.IsCompletedSuccessfully || drag.Page.Page.Rotation != 0) return;
        if (drag.Text.Result is not { } text) drag.Page.SelectionRects = [drag.Area];
        else drag.Page.SelectionRects = BlockRange(drag, text) is var (from, to) ? [.. text.Range(from, to).Rects.Select(r => ToDip(FromUpright(r, drag.Page, drag.Direction), drag.Page))] : [];
    }

    /// <summary>The characters between the two ends of the drag; null when it touches no line of text.</summary>
    private static (int From, int To)? BlockRange(TextBlockDrag drag, PageText text)
    {
        var (start, focus) = (ToUpright(drag.Page, drag.Start, drag.Direction), ToUpright(drag.Page, drag.Focus, drag.Direction));
        var from = text.HitTest(start.X, start.Y);
        var to = text.HitTest(focus.X, focus.Y);
        if (from < 0 || to < 0) return null;
        var area = PageGeometry.Rotate(ToPoints(drag.Area, drag.Page), drag.Page.Size, -drag.Direction);
        var touched = text.Range(from, to).Rects.Any(r => r.X <= area.Right && r.Right >= area.X && r.Y <= area.Bottom && r.Bottom >= area.Y);
        return touched ? (from, to) : null;
    }

    /// <summary>A point of the page (DIPs) on the page turned back by <paramref name="direction"/>, in points: where text
    /// that runs that way is edited (<see cref="TextEdit.Direction"/>).</summary>
    private static Point ToUpright(PageViewModel page, Point dip, int direction)
    {
        var (x, y) = PageGeometry.Rotate(dip.X / page.PointsToDip, dip.Y / page.PointsToDip, page.Size, -direction);
        return new Point(x, y);
    }

    /// <summary>Back from the turned page to the page as it shows.</summary>
    private static PdfRect FromUpright(PdfRect r, PageViewModel page, int direction) =>
        PageGeometry.Rotate(r, PageGeometry.Rotate(page.Size, -direction), direction);

    /// <summary>The page turned back so that text running in <paramref name="direction"/> stands upright.</summary>
    private static PageReference Upright(PageViewModel page, int direction) =>
        direction == 0 ? page.Page : page.Page.Rotate(-direction);

    private static PdfRect ToPoints(Rect r, PageViewModel page)
    {
        var k = page.PointsToDip;
        return new PdfRect(r.X / k, r.Y / k, r.Width / k, r.Height / k);
    }

    /// <summary>
    /// Click with the edit tool (point in page DIPs): opens the editor on the last edit, on the text run there, or —
    /// on a scanned page — on the words OCR reads there (0.28 behaviour).
    /// </summary>
    public async Task BeginTextEditAsync(PageViewModel page, Point dip)
    {
        ArgumentNullException.ThrowIfNull(page);
        if (IsBusy) return;
        CancelTextEdit();
        if (page.Page.Rotation != 0)
        {
            Status = Strings.EditRotatedPage;
            return;
        }
        var (x, y) = (dip.X / page.PointsToDip, dip.Y / page.PointsToDip); // before anything that waits: a zoom changes it
        if (await EditInsertedTextAsync(page, new Point(x, y))) return;
        // Only the last edit is changed in place: later ones were made on the text an earlier one left.
        var edits = page.Page.TextEdits;
        if (edits.Count > 0)
        {
            var b = TextEditor.Bounds(_measurer ??= _engine.CreateEmpty(), edits[^1]);
            var (ex, ey) = PageGeometry.Rotate(x, y, page.Size, -edits[^1].Direction);
            if (ex >= b.X && ex <= b.Right && ey >= b.Y && ey <= b.Bottom)
            {
                await OpenEditorAsync(page, edits[^1], edits.Count - 1);
                return;
            }
        }
        try
        {
            // Text that runs down or up the page (narrow table columns) is edited standing upright, and stays as it was.
            var text = await Renderer.GetTextAsync(page.Page);
            var direction = TextDirections.At(text, x, y);
            var (ux, uy) = PageGeometry.Rotate(x, y, page.Size, -direction);
            if (TextRuns.At(TextRuns.JoinLines(TextDirections.Upright(text, direction)), ux, uy) is { } run)
            {
                await OpenRunAsync(page, run, direction, lines => SeenText.At(lines, ux, uy));
                return;
            }
            if (!await Renderer.IsScannedAsync(page.Page))
            {
                if (await Renderer.HasImageAsync(page.Page, new PdfRect(x - 1, y - 1, 2, 2)))
                {
                    await BeginPictureEditAsync(page, null, 0, lines => SeenText.At(lines, x, y));
                    return;
                }
                Status = Strings.EditNoText;
                return;
            }
        }
        catch (Exception ex) when (ex is ObjectDisposedException or PdfEngineException or OperationCanceledException)
        {
            return;
        }
        await BeginScanEditAsync(page, lines => SeenText.At(lines, x, y));
    }

    /// <summary>
    /// Opens the editor on text of the page, unless it cannot be seen: what shows there is then a picture of words
    /// (<see cref="PageRenderService.IsHiddenAsync"/>), and those are read and replaced.
    /// </summary>
    /// <param name="page">The page.</param>
    /// <param name="run">The text, on the page turned back by <paramref name="direction"/>.</param>
    /// <param name="direction">Which way it runs (<see cref="TextDirections"/>).</param>
    /// <param name="pick">Finds the words when they are a picture, on the turned page too.</param>
    private async Task OpenRunAsync(PageViewModel page, TextRun run, int direction, Func<IReadOnlyList<SeenLine>, IReadOnlyList<SeenLine>> pick)
    {
        bool hidden;
        try { hidden = run.Glyphs is { } glyphs && await Renderer.IsHiddenAsync(Upright(page, direction), glyphs, run.Bounds); }
        catch (Exception ex) when (ex is ObjectDisposedException or PdfEngineException or OperationCanceledException or NotSupportedException)
        {
            hidden = false;
        }
        if (hidden) await BeginPictureEditAsync(page, run, direction, pick);
        else await OpenEditorAsync(page, run.ToEdit() with { Direction = direction }, null);
    }

    /// <summary>Resolution at which words that are pixels are read and measured.</summary>
    private const double SeenDpi = 300;

    /// <summary>
    /// Opens the editor on words that are part of a picture on a page of text, read with OCR. <paramref name="under"/> is
    /// the real text hidden below them, if any: it gives the font, and goes with the words.
    /// </summary>
    private async Task BeginPictureEditAsync(PageViewModel page, TextRun? under, int direction, Func<IReadOnlyList<SeenLine>, IReadOnlyList<SeenLine>> pick)
    {
        var upright = Upright(page, direction);
        TextEdit? edit = null;
        await RunAsync(Strings.EditReadingScan, async (_, token) =>
        {
            var bitmap = await Renderer.RenderAsync(upright, SeenDpi, token);
            var seen = OcrOptions is { } ocr ? pick(SeenText.Lines(await Renderer.ReadVisibleTextAsync(upright, ocr, token), bitmap, SeenDpi / 72)) : [];
            if (seen.Count == 0 && under is null)
            {
                Status = OcrOptions is null ? Strings.EditOcrUnavailable : Strings.EditNoText;
                return;
            }
            var text = await Renderer.GetTextAsync(upright, token);
            var found = seen.Count > 0 ? SeenText.ToEdit(seen, text.GetText()) : under!.ToEdit();
            var (paper, ink) = ScanColors.Sample(bitmap, found.Area, SeenDpi / 72);
            // The same colour as the old text, as far as reading pixels tells: then exactly that one.
            if (under is not null && Math.Abs(ink.R - under.Color.R) + Math.Abs(ink.G - under.Color.G) + Math.Abs(ink.B - under.Color.B) < 30) ink = under.Color;
            // What is hidden under the words goes with them.
            var around = found.Lines.SelectMany(l => (l.After ?? []).Select(w => w.Ink).Append(l.Area)).ToList();
            var reach = Math.Max(found.FontSize * 0.4, 1);
            var glyphs = (under?.Glyphs ?? []).Concat(around.SelectMany(a =>
                TextRuns.OriginsIn(text, new PdfRect(a.X - reach, a.Y, a.Width + 2 * reach, a.Height + reach)))).Distinct().ToList();
            edit = found with
            {
                InPicture = true,
                Direction = direction,
                Background = paper,
                Color = ink,
                Glyphs = glyphs,
                Following = [],
                Font = under?.Font ?? StandardFont.Helvetica,
                Style = (under?.Style ?? TextStyle.None) & (TextStyle.Bold | TextStyle.Italic),
                OriginalFont = under?.FontName,
            };
            if (seen.Count > 0) edit = await Renderer.FitLookAsync(upright, edit, bitmap, SeenDpi / 72, token);
            Status = seen.Count == 0 ? "" : Strings.EditReviewOcr;
        });
        if (edit is not null) await OpenEditorAsync(page, edit, null);
    }

    /// <summary>Reads the scan with OCR and opens the editor on what <paramref name="pick"/> takes of it.</summary>
    private async Task BeginScanEditAsync(PageViewModel page, Func<IReadOnlyList<SeenLine>, IReadOnlyList<SeenLine>> pick)
    {
        if (OcrOptions is not { } ocr)
        {
            Status = Strings.EditOcrUnavailable;
            if (Ui is { } ui) await ui.ShowMessageAsync(Status);
            return;
        }
        TextEdit? scan = null;
        await RunAsync(Strings.EditReadingScan, async (_, token) =>
        {
            var bitmap = await Renderer.RenderAsync(page.Page, SeenDpi, token);
            var seen = pick(SeenText.Lines(await Renderer.RecognizeTextAsync(page.Page, ocr, token), bitmap, SeenDpi / 72));
            if (seen.Count == 0)
            {
                Status = Strings.EditNoText;
                return;
            }
            var found = SeenText.ToEdit(seen);
            var (paper, ink) = ScanColors.Sample(bitmap, found.Area, SeenDpi / 72);
            scan = await Renderer.FitLookAsync(page.Page, found with { IsScan = true, Background = paper, Color = ink }, bitmap, SeenDpi / 72, token);
            Status = Strings.EditReviewOcr;
        });
        if (scan is not null) await OpenEditorAsync(page, scan, null);
    }

    private async Task OpenEditorAsync(PageViewModel page, TextEdit edit, int? replace)
    {
        var paper = edit.IsScan || edit.InPicture ? edit.Background : await PaperAsync(page, edit);
        if (Tool != ViewerTool.EditText || !Pages.Contains(page)) return;
        CancelTextEdit();
        ClearSelection();
        var editor = new TextEditorViewModel(this, page, edit, replace, paper);
        page.Editor = editor;
        Editor = editor;
    }

    /// <summary>The colour the text stands on, for the editor to show it the same way; white when it cannot be told.</summary>
    private async Task<PdfColor> PaperAsync(PageViewModel page, TextEdit edit)
    {
        const double dpi = 96;
        try
        {
            return ScanColors.Sample(await Renderer.RenderAsync(Upright(page, edit.Direction), dpi), edit.Area, dpi / 72).Background;
        }
        catch (Exception ex) when (ex is ObjectDisposedException or PdfEngineException or OperationCanceledException or NotSupportedException)
        {
            return edit.Background;
        }
    }
}
