// Copyright (C) 2026 Leo R Widodo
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

        /// <summary>The text to mark, or null on a scan: an area is marked there and read afterwards.</summary>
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
        var text = await drag.Text;
        ShowBlock(drag);
        try
        {
            if (Tool != ViewerTool.EditText || IsBusy || Editor is not null || !Pages.Contains(drag.Page)) return;
            if (text is null) await BeginScanEditAsync(drag.Page, recognized => new PageText(recognized).RunIn(ToPoints(drag.Area, drag.Page)));
            else if (BlockRange(drag, text) is var (from, to) && text.Run(from, to) is { } run) await OpenEditorAsync(drag.Page, run.ToEdit(), null);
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
            var text = new PageText(TextRuns.JoinLines(await Renderer.GetTextAsync(drag.Page.Page)));
            var at = ToPoints(drag.Area, drag.Page);
            if (!text.IsOnText(at.X, at.Y, tolerance: 4) && await Renderer.IsScannedAsync(drag.Page.Page)) text = null;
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
        else drag.Page.SelectionRects = BlockRange(drag, text) is var (from, to) ? [.. text.Range(from, to).Rects.Select(r => ToDip(r, drag.Page))] : [];
    }

    /// <summary>The characters between the two ends of the drag; null when it touches no line of text.</summary>
    private static (int From, int To)? BlockRange(TextBlockDrag drag, PageText text)
    {
        var k = drag.Page.PointsToDip;
        var from = text.HitTest(drag.Start.X / k, drag.Start.Y / k);
        var to = text.HitTest(drag.Focus.X / k, drag.Focus.Y / k);
        if (from < 0 || to < 0) return null;
        var area = ToPoints(drag.Area, drag.Page);
        var touched = text.Range(from, to).Rects.Any(r => r.X <= area.Right && r.Right >= area.X && r.Y <= area.Bottom && r.Bottom >= area.Y);
        return touched ? (from, to) : null;
    }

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
        var (x, y) = (dip.X / page.PointsToDip, dip.Y / page.PointsToDip);
        // Only the last edit is changed in place: later ones were made on the text an earlier one left.
        var edits = page.Page.TextEdits;
        if (edits.Count > 0)
        {
            var b = TextEditor.Bounds(_measurer ??= _engine.CreateEmpty(), edits[^1]);
            if (x >= b.X && x <= b.Right && y >= b.Y && y <= b.Bottom)
            {
                await OpenEditorAsync(page, edits[^1], edits.Count - 1);
                return;
            }
        }
        try
        {
            if (TextRuns.At(TextRuns.JoinLines(await Renderer.GetTextAsync(page.Page)), x, y) is { } run)
            {
                await OpenEditorAsync(page, run.ToEdit(), null);
                return;
            }
            if (!await Renderer.IsScannedAsync(page.Page))
            {
                Status = Strings.EditNoText;
                return;
            }
        }
        catch (Exception ex) when (ex is ObjectDisposedException or PdfEngineException or OperationCanceledException)
        {
            return;
        }
        await BeginScanEditAsync(page, recognized => TextRuns.At(recognized, x, y, tolerance: 4));
    }

    /// <summary>Reads the scan with OCR and opens the editor on what <paramref name="pick"/> takes of it.</summary>
    private async Task BeginScanEditAsync(PageViewModel page, Func<StructuredTextPage, TextRun?> pick)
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
            if (pick(await Renderer.RecognizeTextAsync(page.Page, ocr, token)) is not { } found)
            {
                Status = Strings.EditNoText;
                return;
            }
            const double dpi = 150;
            var bitmap = await Renderer.RenderAsync(page.Page, dpi, token);
            var (paper, ink) = ScanColors.Sample(bitmap, found.Bounds, dpi / 72);
            scan = found.ToEdit(isScan: true, paper) with { Color = ink, Font = StandardFont.Helvetica, Style = TextStyle.None };
            Status = Strings.EditReviewOcr;
        });
        if (scan is not null) await OpenEditorAsync(page, scan, null);
    }

    private async Task OpenEditorAsync(PageViewModel page, TextEdit edit, int? replace)
    {
        var paper = edit.IsScan ? edit.Background : await PaperAsync(page, edit);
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
            return ScanColors.Sample(await Renderer.RenderAsync(page.Page, dpi), edit.Area, dpi / 72).Background;
        }
        catch (Exception ex) when (ex is ObjectDisposedException or PdfEngineException or OperationCanceledException or NotSupportedException)
        {
            return edit.Background;
        }
    }
}
