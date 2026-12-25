// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;

namespace SalPDF.UI.Views;

/// <summary>
/// PDF files dropped from Explorer between the thumbnails: their pages go in at the red line. Anywhere else in the window
/// dropped files open in tabs.
/// </summary>
public sealed partial class DocumentView
{
    /// <summary>The page the files held over the thumbnails go before; <c>null</c> when none are held there.</summary>
    private int? _filesAt;

    private void InitializeFileDrop()
    {
        DragDrop.SetAllowDrop(Thumbnails, true);
        Thumbnails.AddHandler(DragDrop.DragEnterEvent, OnFilesOver);
        Thumbnails.AddHandler(DragDrop.DragOverEvent, OnFilesOver);
        Thumbnails.AddHandler(DragDrop.DragLeaveEvent, (_, _) => HoldFilesAt(null));
        Thumbnails.AddHandler(DragDrop.DropEvent, OnFilesDropped);
    }

    /// <summary>The thumbnails take what is dragged or dropped here, so the window does not open it.</summary>
    internal static bool TakesFiles(DragEventArgs e) =>
        e.Handled && (e.Source as Visual)?.FindAncestorOfType<ListBox>(includeSelf: true)?.Name == nameof(Thumbnails);

    private void OnFilesOver(object? sender, DragEventArgs e)
    {
        if (_document is not { CanEdit: true, IsBusy: false } || !e.DataTransfer.Contains(DataFormat.File)) return;
        var at = e.GetPosition(Thumbnails);
        ScrollAtEdge(at);
        HoldFilesAt(PlaceForFiles(at));
        e.DragEffects = DragDropEffects.Copy;
        e.Handled = true;
    }

    private void OnFilesDropped(object? sender, DragEventArgs e)
    {
        HoldFilesAt(null);
        var paths = e.DataTransfer.TryGetFiles()?.Select(f => f.TryGetLocalPath()).OfType<string>().ToList() ?? [];
        e.Handled = _document?.DropFiles(paths, PlaceForFiles(e.GetPosition(Thumbnails))) == true;
    }

    private void HoldFilesAt(int? position)
    {
        if (_filesAt == position) return;
        _filesAt = position;
        ShowPasteLine();
    }

    /// <summary>The nearest place between two pages: above the page under the pointer, or below it from its middle on.</summary>
    private int PlaceForFiles(Point at)
    {
        var after = 0;
        foreach (var (container, page) in ShownThumbnails())
        {
            if (ContentOf(container) is not { } content) continue;
            if (at.Y < (content.Top + content.Bottom) / 2) return page.Index;
            after = page.Index + 1;
        }
        return after;
    }
}
