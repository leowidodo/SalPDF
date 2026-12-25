// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Globalization;
using CommunityToolkit.Mvvm.Input;
using SalPDF.Core;
using SalPDF.Core.Editing;
using SalPDF.Engine;
using SalPDF.UI.Resources;

namespace SalPDF.UI.ViewModels;

/// <summary>Pages copied, cut, pasted and moved to another place, as slides are in PowerPoint.</summary>
public sealed partial class DocumentViewModel
{
    /// <summary>Pages copied in any window: they can be pasted into any open document.</summary>
    internal static PageClipboard PageClipboard { get; } = new();

    /// <summary>What Ctrl+V means outside the thumbnails: pages when they were copied after the last piece of a page.</summary>
    private static bool s_pagesCopiedLast;

    /// <summary>Pages were copied and not pasted yet: the thumbnails show where they would go.</summary>
    private static bool s_pasteAwaited;

    /// <summary>The place between two pages chosen for pasting: the index of the page below it. Null when none was chosen.</summary>
    public int? PastePosition { get; private set; }

    /// <summary>Where the line for pasting is shown: the place chosen, or once pages were copied where they go otherwise.</summary>
    public int? PasteLine => PastePosition ?? (s_pasteAwaited && PageClipboard.Count > 0 ? PlaceAfterPicked() : null);

    internal void ChoosePastePosition(int? position) => PastePosition = position is { } at ? Math.Clamp(at, 0, Pages.Count) : null;

    /// <summary>Esc: no line any more; what was copied can still be pasted.</summary>
    internal void ForgetPasteLine()
    {
        PastePosition = null;
        s_pasteAwaited = false;
    }

    /// <summary>After the last of the pages picked, or after the current page.</summary>
    private int PlaceAfterPicked() => TargetIndices() is { Count: > 0 } targets ? targets[^1] + 1 : Pages.Count;

    /// <summary>Asks the view to pick these pages in the thumbnails (pasted or moved pages).</summary>
    public event EventHandler<IReadOnlyList<PageViewModel>>? PagesPicked;

    [RelayCommand(CanExecute = nameof(CanEdit))]
    internal async Task<bool> CopyPagesAsync()
    {
        var targets = TargetIndices();
        if (targets.Count == 0 || !await PermittedAsync(PdfPermissions.Copy)) return false;
        PageClipboard.Copy(Session, targets);
        s_pagesCopiedLast = s_pasteAwaited = true;
        PastePosition = null;
        Status = Counted(Strings.StatusPagesCopied, targets.Count);
        return true;
    }

    [RelayCommand(CanExecute = nameof(CanDelete))]
    private async Task CutPagesAsync()
    {
        var targets = TargetIndices();
        if (targets.Count >= Pages.Count)
        {
            if (Ui is { } ui) await ui.ShowMessageAsync(Strings.CannotDeleteAll);
            return;
        }
        if (!await CopyPagesAsync()) return;
        Session.Delete(targets);
        GoToPage(Math.Min(targets[0], Pages.Count - 1));
        Status = Counted(Strings.StatusPagesCut, targets.Count);
    }

    /// <summary>The copied pages go in at the place chosen between two pages, or else after the last of the pages picked.</summary>
    [RelayCommand(CanExecute = nameof(CanEdit))]
    internal async Task PastePagesAsync()
    {
        if (PageClipboard.Count == 0)
        {
            Status = Strings.NoPagesToPaste;
            return;
        }
        await RunAsync(Strings.StatusPastingPages, async (progress, token) =>
        {
            var pages = await PageClipboard.TakeAsync(_engine, Session, progress, token);
            if (pages.Count == 0)
            {
                Status = Strings.NoPagesToPaste;
                return;
            }
            var position = PastePosition ?? PlaceAfterPicked();
            s_pasteAwaited = false;
            Session.InsertPages(position, pages);
            Pick(pages, 0);
            Status = Counted(Strings.StatusPagesPasted, pages.Count);
        });
    }

    /// <summary>Ctrl+V: the pages or the piece of a page copied last; with the area tool always the piece.</summary>
    [RelayCommand]
    private Task Paste() => s_pagesCopiedLast && Tool != ViewerTool.Area && CanEdit ? PastePagesAsync() : PasteAreaAsync();

    /// <summary>The pages dragging <paramref name="page"/> takes along: all pages picked when it is one of them.</summary>
    internal IReadOnlyList<PageViewModel> DraggedWith(PageViewModel page) =>
        SelectedThumbnails.Contains(page) ? [.. SelectedThumbnails.OrderBy(p => p.Index)] : [page];

    /// <summary>
    /// Pages dropped before the page at <paramref name="position"/> (the number of pages: at the end) move there, or
    /// with <paramref name="copy"/> copies of them go in there. One step to undo.
    /// </summary>
    internal void DropPages(IReadOnlyList<PageViewModel> pages, int position, bool copy)
    {
        var indices = pages.Where(Pages.Contains).Select(p => p.Index).Order().ToArray();
        if (!CanEdit || indices.Length == 0) return;
        if (copy)
        {
            var copies = indices.Select(i => Session.Pages[i].Duplicate()).ToList();
            Session.InsertPages(position, copies);
            Pick(copies, 0);
            Status = Counted(Strings.StatusPagesPasted, copies.Count);
            return;
        }
        var moved = indices.Select(i => Session.Pages[i]).ToList();
        var shown = Math.Max(0, Array.IndexOf(indices, CurrentIndex));
        if (!Session.MovePages(indices, position)) return;
        Pick(moved, shown);
        Status = Counted(Strings.StatusPagesMoved, moved.Count);
    }

    /// <summary>
    /// Puts all pages of <paramref name="files"/>, one file after the other, before the page at <paramref name="position"/>
    /// (the number of pages: at the end). One step to undo; nothing goes in when a file cannot be read or its password is
    /// not given.
    /// </summary>
    internal Task InsertFilesAsync(IEnumerable<string> files, int position)
    {
        var paths = files.ToList();
        return RunAsync(Strings.StatusInserting, async (progress, token) =>
        {
            var pages = new List<PageReference>();
            var done = 0;
            foreach (var path in paths)
            {
                var name = Path.GetFileName(path);
                try
                {
                    var read = await _owner.WithPasswordAsync(path, password => PdfComposer.ReadPagesAsync(_engine, new PdfSource(path, password), token));
                    if (read.Cancelled)
                    {
                        Status = Strings.StatusCancelled;
                        return;
                    }
                    pages.AddRange(read.Result);
                }
                catch (Exception ex) when (paths.Count > 1 && ex is (IOException or UnauthorizedAccessException or PdfEngineException))
                {
                    throw new InvalidOperationException($"{name}: {ex.Message}", ex); // which of the files it is
                }
                progress.Report((double)++done / paths.Count);
            }
            var at = Math.Min(position, Pages.Count);
            Session.InsertPages(at, pages);
            Pick(pages, 0);
            Status = paths.Count == 1
                ? string.Format(CultureInfo.CurrentCulture, Strings.StatusInserted, pages.Count, Path.GetFileName(paths[0]))
                : string.Format(CultureInfo.CurrentCulture, Strings.StatusInsertedFiles, pages.Count, paths.Count);
        });
    }

    /// <summary>
    /// Files dropped from Explorer between the thumbnails: the PDFs go in there, in order of their names. <c>false</c> when
    /// there is no PDF among them (the window then opens them or says what is wrong).
    /// </summary>
    internal bool DropFiles(IReadOnlyList<string> files, int position)
    {
        var pdfs = FileNames.InOrder(files.Where(FilesDialogViewModel.IsPdf));
        if (!CanEdit || IsBusy || pdfs.Count == 0) return false;
        _ = InsertFilesAsync(pdfs, position);
        return true;
    }

    /// <summary>Picks pages in the thumbnails and shows one of them.</summary>
    private void Pick(IReadOnlyList<PageReference> pages, int shown)
    {
        var ids = pages.Select(p => p.Id).ToHashSet();
        var picked = Pages.Where(p => ids.Contains(p.Page.Id)).ToList();
        if (picked.Count == 0) return;
        PagesPicked?.Invoke(this, picked);
        GoToPage(picked[Math.Min(shown, picked.Count - 1)].Index);
    }

    private static string Counted(string text, int count) => string.Format(CultureInfo.CurrentCulture, text, count);
}
