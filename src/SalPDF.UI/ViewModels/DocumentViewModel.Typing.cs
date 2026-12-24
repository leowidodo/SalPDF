// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using Avalonia;
using CommunityToolkit.Mvvm.ComponentModel;
using SalPDF.Core.Editing;
using SalPDF.Core.Viewing;
using SalPDF.Engine;
using SalPDF.UI.Resources;

namespace SalPDF.UI.ViewModels;

/// <summary>
/// Typing right in the page: a click on text with the hand or the select tool puts the caret there, without the edit tool.
/// The paragraph's lines are laid out again while typing; what was typed is one step to undo.
/// </summary>
public sealed partial class DocumentViewModel
{
    /// <summary>The paragraph being typed in, or null.</summary>
    [ObservableProperty]
    public partial TypingViewModel? Typing { get; private set; }

    /// <summary>What was just typed, while the session takes it over.</summary>
    private TypingViewModel? _settling;

    private int _typingRequests;

    /// <summary>Whether a click on text starts typing.</summary>
    internal bool TypesOnClick => CanEdit && !IsBusy && (Tool is ViewerTool.Hand or ViewerTool.SelectText);

    /// <summary>Whether the pointer (page DIPs) is over text a click would type in. The page's text is read the first time.</summary>
    internal bool IsOverText(PageViewModel page, Point dip)
    {
        if (!TypesOnClick || page.Page.Rotation != 0) return false;
        if (page.Text is { } text) return text.IsOnText(dip.X / page.PointsToDip, dip.Y / page.PointsToDip, 1);
        if (!page.TextAsked)
        {
            page.TextAsked = true;
            _ = TextOfAsync(page);
        }
        return false;
    }

    /// <summary>A click on a page (page DIPs): the caret goes into the text there. False when there is none to type in.</summary>
    public async Task<bool> BeginTypingAsync(PageViewModel page, Point dip)
    {
        ArgumentNullException.ThrowIfNull(page);
        FinishTyping();
        if (!TypesOnClick || !Pages.Contains(page)) return false;
        var request = ++_typingRequests;
        var (x, y) = (dip.X / page.PointsToDip, dip.Y / page.PointsToDip);
        if (await EditInsertedTextAsync(page, new Point(x, y))) return true;
        try
        {
            var text = await Renderer.GetTextAsync(page.Page);
            var direction = TextDirections.At(text, x, y);
            var (ux, uy) = PageGeometry.Rotate(x, y, page.Size, -direction);
            var upright = TextDirections.Upright(text, direction);
            if (TextParagraph.At(upright, ux, uy) is not { } paragraph)
            {
                // Words that are only pixels, or in a script whose letters join: the edit tool reads those.
                if (request == _typingRequests && (new PageText(text).IsOnText(x, y) || await Renderer.IsScannedAsync(page.Page))) Status = Strings.TypingNotHere;
                return false;
            }
            if (page.Page.Rotation != 0)
            {
                Status = Strings.EditRotatedPage;
                return false;
            }
            var widths = await Renderer.MeasureAsync(page.Page, paragraph.Looks, paragraph.Text);
            var turned = Upright(page, direction);
            if (await Renderer.IsHiddenAsync(turned, [.. paragraph.Lines.SelectMany(l => l.Glyphs)], paragraph.Lines.Select(l => l.Area).Aggregate(Around)))
            {
                Status = Strings.TypingNotHere;
                return false;
            }
            // Something else may have happened while the page was read.
            if (request != _typingRequests || !TypesOnClick || !Pages.Contains(page)) return false;
            ClearSelection();
            var typed = new ParagraphText(paragraph, widths);
            var typing = new TypingViewModel(this, page, typed, direction, typed.HitTest(ux, uy));
            page.Typing = typing;
            Typing = typing;
            Status = Strings.TypingHint;
            return true;
        }
        catch (Exception ex) when (ex is ObjectDisposedException or PdfEngineException or OperationCanceledException or NotSupportedException)
        {
            return false;
        }

        static PdfRect Around(PdfRect a, PdfRect b)
        {
            var (left, top) = (Math.Min(a.X, b.X), Math.Min(a.Y, b.Y));
            return new PdfRect(left, top, Math.Max(a.Right, b.Right) - left, Math.Max(a.Bottom, b.Bottom) - top);
        }
    }

    /// <summary>Up on the first line or Down on the last: on in the paragraph above or below.</summary>
    internal async Task TypeBesideAsync(TypingViewModel typing, int step)
    {
        var (page, bounds, size, column) = (typing.Page, typing.Text.Bounds, typing.Text.Original.Size, typing.Column);
        StructuredTextPage text;
        try { text = TextDirections.Upright(await Renderer.GetTextAsync(page.Page), typing.Direction); }
        catch (Exception ex) when (ex is ObjectDisposedException or PdfEngineException or OperationCanceledException) { return; }
        if (Typing != typing) return;
        for (var away = 0.5; away < 5; away += 0.5)
        {
            var y = step < 0 ? bounds.Y - away * size : bounds.Bottom + away * size;
            // Shorter lines there may end before the caret's column.
            var next = new[] { column, (bounds.X + column) / 2, bounds.X + size / 2 }.Select(x => TextParagraph.At(text, x, y, size / 2)).FirstOrDefault(p => p is not null);
            if (next is null || next.Lines[0].Baseline == typing.Text.Original.Lines[0].Baseline) continue;
            var line = step < 0 ? next.Lines[^1] : next.Lines[0];
            var at = PageGeometry.Rotate(Math.Clamp(column, line.Area.X, line.Area.Right), line.Baseline - next.Size * 0.3, typing.Upright, typing.Direction);
            var index = page.Index;
            FinishTyping();
            if (Pages.ElementAtOrDefault(index) is { } now) await BeginTypingAsync(now, new Point(at.X * now.PointsToDip, at.Y * now.PointsToDip));
            return;
        }
    }

    /// <summary>
    /// Ends typing and keeps what was typed (one step to undo). Called before anything else is done with the document, so
    /// that nothing typed is ever left out.
    /// </summary>
    public void FinishTyping()
    {
        _typingRequests++;
        if (Typing is not { } typing) return;
        Typing = null;
        typing.IsFinished = true;
        if (Status == Strings.TypingHint) Status = "";
        var (index, edit) = (Pages.IndexOf(typing.Page), typing.Text.Build(typing.Direction));
        if (index >= 0 && edit is not null)
        {
            _settling = typing;
            try
            {
                Session.ApplyTextEdit(index, edit);
                Status = Strings.StatusTextEdited;
            }
            finally { _settling = null; }
            if (Pages[index].Typing == typing) return; // shown until the page is drawn with the new text
        }
        typing.Page.EndTyping(typing);
    }

    internal Task<bool> MayCopyAsync() => PermittedAsync(PdfPermissions.Copy);

    /// <summary>The page was replaced by something else than typing (undo, delete): the caret goes.</summary>
    private void DropTyping()
    {
        if (Typing is not { } typing) return;
        Typing = null;
        typing.IsFinished = true;
        typing.Page.EndTyping(typing);
    }
}
