// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SalPDF.UI.Resources;
using SalPDF.UI.ViewModels;

namespace SalPDF.UI.Views;

/// <summary>
/// Pages dragged in the thumbnails to another place, as slides are in PowerPoint: a line shows where they go, Ctrl drops
/// copies, Esc gives up, and the list scrolls while the pointer is at its top or bottom.
/// </summary>
public sealed partial class DocumentView
{
    /// <summary>How far the pointer moves before a press becomes a drag, in DIPs.</summary>
    private const double DragStart = 5;

    /// <summary>The strip at the top and bottom of the list that scrolls it during a drag.</summary>
    private const double ScrollEdge = 40;

    private readonly DispatcherTimer _dragScroll = new() { Interval = TimeSpan.FromMilliseconds(30) };

    /// <summary>The thumbnail under the pressed button, until it is released.</summary>
    private (PageViewModel Page, Point At, bool KeptSelection)? _pagePress;

    private IReadOnlyList<PageViewModel> _dragged = [];
    private Point _dragAt;

    /// <summary>The page the dragged pages go before (the number of pages: at the end); <c>null</c> outside the list.</summary>
    private int? _dropAt;

    private void InitializePageDrag()
    {
        Thumbnails.AddHandler(PointerPressedEvent, OnThumbnailPressed, RoutingStrategies.Tunnel);
        Thumbnails.AddHandler(PointerMovedEvent, OnThumbnailMoved, RoutingStrategies.Tunnel | RoutingStrategies.Direct, handledEventsToo: true);
        Thumbnails.AddHandler(PointerReleasedEvent, OnThumbnailReleased, RoutingStrategies.Tunnel | RoutingStrategies.Direct, handledEventsToo: true);
        Thumbnails.PointerCaptureLost += (_, _) => { if (_dragged.Count > 0) EndPageDrag(); };
        // Esc may be taken by a shortcut before it gets here.
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (_dragged.Count == 0 || e.Key != Key.Escape) return;
            EndPageDrag();
            e.Handled = true;
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        _dragScroll.Tick += (_, _) => ScrollWhileDragging();
        DetachedFromVisualTree += (_, _) => EndPageDrag();
    }

    private void OnThumbnailPressed(object? sender, PointerPressedEventArgs e)
    {
        EndPageDrag();
        // A finger scrolls the list.
        if (_document is not { CanEdit: true } d || e.Pointer.Type == PointerType.Touch || !e.GetCurrentPoint(Thumbnails).Properties.IsLeftButtonPressed
            || (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true) is not { DataContext: PageViewModel page } item) return;
        // A press on one of several picked pages may start dragging them all: they stay picked until the release.
        var keep = e.KeyModifiers == KeyModifiers.None && d.SelectedThumbnails.Count > 1 && d.SelectedThumbnails.Contains(page);
        _pagePress = (page, e.GetPosition(Thumbnails), keep);
        if (!keep) return;
        item.Focus();
        e.Pointer.Capture(Thumbnails);
        e.Handled = true;
    }

    private void OnThumbnailMoved(object? sender, PointerEventArgs e)
    {
        if (_pagePress is not { } press || _document is not { } d) return;
        _dragAt = e.GetPosition(Thumbnails);
        if (_dragged.Count == 0)
        {
            if (!e.GetCurrentPoint(Thumbnails).Properties.IsLeftButtonPressed)
            {
                _pagePress = null;
                return;
            }
            if (Math.Max(Math.Abs(_dragAt.X - press.At.X), Math.Abs(_dragAt.Y - press.At.Y)) < DragStart) return;
            e.Pointer.Capture(Thumbnails);
            _dragged = d.DraggedWith(press.Page);
            foreach (var page in _dragged) page.IsDragged = true;
            _dragScroll.Start();
        }
        Thumbnails.Cursor = CursorOf(e.KeyModifiers.HasFlag(KeyModifiers.Control) ? StandardCursorType.DragCopy : StandardCursorType.DragMove);
        ShowDropPlace();
        e.Handled = true;
    }

    private void OnThumbnailReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_pagePress is not { } press || e.InitialPressMouseButton != MouseButton.Left) return;
        var (pages, at) = (_dragged, _dropAt);
        EndPageDrag();
        if (pages.Count > 0)
        {
            e.Pointer.Capture(null);
            e.Handled = true;
            if (at is { } position) _document?.DropPages(pages, position, copy: e.KeyModifiers.HasFlag(KeyModifiers.Control));
        }
        else if (press.KeptSelection)
        {
            // Only a click after all: that page alone is picked.
            e.Pointer.Capture(null);
            Thumbnails.SelectedItem = press.Page;
            _document?.GoToPage(press.Page.Index);
        }
    }

    private void EndPageDrag()
    {
        _pagePress = null;
        _dropAt = null;
        _dragScroll.Stop();
        PageDropLine.IsVisible = false;
        Thumbnails.Cursor = null;
        foreach (var page in _dragged) page.IsDragged = false;
        _dragged = [];
    }

    /// <summary>The line between the two pages the dragged ones go between.</summary>
    private void ShowDropPlace()
    {
        _dropAt = null;
        double? line = null;
        if (_dragAt.X >= 0 && _dragAt.X <= Thumbnails.Bounds.Width)
            foreach (var container in Thumbnails.GetRealizedContainers().OrderBy(Thumbnails.IndexFromContainer))
            {
                if (container.TranslatePoint(default, Thumbnails) is not { } top) continue;
                var index = Thumbnails.IndexFromContainer(container);
                if (_dragAt.Y < top.Y + container.Bounds.Height / 2)
                {
                    if (_dropAt is null) (_dropAt, line) = (index, top.Y);
                    break;
                }
                (_dropAt, line) = (index + 1, top.Y + container.Bounds.Height);
            }
        PageDropLine.IsVisible = line is not null;
        if (line is { } y) PageDropLine.Margin = new Thickness(10, Math.Clamp(y - 1.5, 0, Math.Max(0, Thumbnails.Bounds.Height - 3)), 10, 0);
    }

    private void ScrollWhileDragging()
    {
        if (_dragged.Count == 0 || Thumbnails.Scroll is not { } scroll) return;
        var beyond = _dragAt.Y < ScrollEdge ? _dragAt.Y - ScrollEdge : Math.Max(0, _dragAt.Y - (Thumbnails.Bounds.Height - ScrollEdge));
        if (beyond == 0) return;
        var target = Math.Clamp(scroll.Offset.Y + Math.Clamp(beyond / 2, -30, 30), 0, Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height));
        if (Math.Abs(target - scroll.Offset.Y) < 0.5) return;
        scroll.Offset = scroll.Offset.WithY(target);
        Thumbnails.UpdateLayout();
        ShowDropPlace();
    }

    private void OnPagesPicked(object? sender, IReadOnlyList<PageViewModel> pages)
    {
        _syncingThumbnails = true;
        try
        {
            Thumbnails.Selection.BeginBatchUpdate();
            Thumbnails.Selection.Clear();
            foreach (var page in pages) Thumbnails.Selection.Select(page.Index);
        }
        finally
        {
            Thumbnails.Selection.EndBatchUpdate();
            _syncingThumbnails = false;
        }
        Thumbnails.ScrollIntoView(pages[0].Index);
    }

    private static MenuItem[] PageClipboardItems(DocumentViewModel d) =>
    [
        new() { Header = Strings.CutPage, Command = d.CutPagesCommand },
        new() { Header = Strings.CopyPage, Command = d.CopyPagesCommand },
        new() { Header = Strings.PastePage, Command = d.PastePagesCommand },
    ];

    /// <summary>
    /// Right click on the thumbnails: what the pages picked can do. The shortcuts shown work there (elsewhere Ctrl+C and
    /// Ctrl+X are for text and areas).
    /// </summary>
    private static ContextMenu BuildThumbnailMenu(DocumentViewModel d)
    {
        var clipboard = PageClipboardItems(d);
        foreach (var (item, key) in clipboard.Zip([Key.X, Key.C, Key.V])) item.InputGesture = new KeyGesture(key, KeyModifiers.Control);
        return new ContextMenu
        {
            Items =
            {
                clipboard[0], clipboard[1], clipboard[2],
                new Separator(),
                new MenuItem { Header = Strings.DuplicatePage, Command = d.DuplicateCommand },
                new MenuItem { Header = Strings.DeletePage, Command = d.DeleteCommand },
                new Separator(),
                new MenuItem { Header = Strings.RotateLeft, Command = d.RotateLeftCommand },
                new MenuItem { Header = Strings.RotateRight, Command = d.RotateRightCommand },
            },
        };
    }
}
