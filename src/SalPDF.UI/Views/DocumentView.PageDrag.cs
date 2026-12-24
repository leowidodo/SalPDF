// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Collections.Specialized;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SalPDF.UI.Resources;
using SalPDF.UI.ViewModels;

namespace SalPDF.UI.Views;

/// <summary>
/// Pages dragged in the thumbnails to another place, as slides are in PowerPoint: the page follows the pointer and the others
/// make room for it, Ctrl drops copies, Esc gives up, and the list scrolls while the pointer is at its top or bottom.
/// </summary>
public sealed partial class DocumentView
{
    /// <summary>How far the pointer moves before a press becomes a drag, in DIPs.</summary>
    private const double DragStart = 5;

    /// <summary>The strip at the top and bottom of the list that scrolls it during a drag.</summary>
    private const double ScrollEdge = 40;

    /// <summary>The page in the hand is a little larger than in the list.</summary>
    private const double Lifted = 1.05;

    private readonly DispatcherTimer _dragScroll = new() { Interval = TimeSpan.FromMilliseconds(16) };

    /// <summary>The thumbnail under the pressed button, until it is released, and where on it the pointer is.</summary>
    private (PageViewModel Page, Point At, Point On, bool KeptSelection)? _pagePress;

    private IReadOnlyList<PageViewModel> _dragged = [];
    private Point _dragAt;
    private bool _dragCopies;

    /// <summary>The page in the hand: its picture, and the size of its place in the list.</summary>
    private (Control Card, RenderTargetBitmap Picture, Size Slot)? _ghost;

    /// <summary>The pages that were just let go, on their way to their place.</summary>
    private HashSet<Guid> _landing = [];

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
            if (e.Key != Key.Escape) return;
            if (_dragged.Count > 0)
            {
                EndPageDrag();
                e.Handled = true;
            }
            else if (Thumbnails.IsKeyboardFocusWithin && _document is { PasteLine: not null } d)
            {
                d.ForgetPasteLine();
                ShowPasteLine();
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        _dragScroll.Tick += (_, _) => ScrollWhileDragging();
        DetachedFromVisualTree += (_, _) => EndPageDrag();
        InitializeFileDrop();
    }

    private void OnThumbnailPressed(object? sender, PointerPressedEventArgs e)
    {
        EndPageDrag();
        if (ChoosePastePlace(e)) return;
        // A finger scrolls the list.
        if (_document is not { CanEdit: true } d || e.Pointer.Type == PointerType.Touch || !e.GetCurrentPoint(Thumbnails).Properties.IsLeftButtonPressed
            || (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true) is not { DataContext: PageViewModel page } item) return;
        // A press on one of several picked pages may start dragging them all: they stay picked until the release.
        var keep = e.KeyModifiers == KeyModifiers.None && d.SelectedThumbnails.Count > 1 && d.SelectedThumbnails.Contains(page);
        _pagePress = (page, e.GetPosition(Thumbnails), e.GetPosition(item), keep);
        if (!keep) return;
        item.Focus();
        e.Pointer.Capture(Thumbnails);
        e.Handled = true;
    }

    private void OnThumbnailMoved(object? sender, PointerEventArgs e)
    {
        if (_pagePress is not { } press || _document is not { } d)
        {
            HintPastePlace(e);
            return;
        }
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
            PageGapHint.IsVisible = PageDropLine.IsVisible = false;
            LiftPage(press.Page);
            _dragScroll.Start();
        }
        _dragCopies = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        Thumbnails.Cursor = CursorOf(_dragCopies ? StandardCursorType.DragCopy : StandardCursorType.DragMove);
        MakeRoom();
        e.Handled = true;
    }

    private void OnThumbnailReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_pagePress is not { } press || e.InitialPressMouseButton != MouseButton.Left) return;
        var (pages, at) = (_dragged, _dropAt);
        if (pages.Count > 0)
        {
            var copy = e.KeyModifiers.HasFlag(KeyModifiers.Control);
            EndPageDrag(() => { if (at is { } position) _document?.DropPages(pages, position, copy); }, copy && at is not null);
            e.Pointer.Capture(null);
            e.Handled = true;
            return;
        }
        EndPageDrag();
        if (press.KeptSelection)
        {
            // Only a click after all: that page alone is picked.
            e.Pointer.Capture(null);
            Thumbnails.SelectedItem = press.Page;
            _document?.GoToPage(press.Page.Index);
        }
    }

    /// <summary>Lets go of the pages: after <paramref name="drop"/> they glide from the hand to their place, new or old.</summary>
    private void EndPageDrag(Action? drop = null, bool copies = false)
    {
        _pagePress = null;
        _dropAt = null;
        _dragScroll.Stop();
        Thumbnails.Cursor = null;
        if (_dragged.Count == 0) return;
        var dragged = _dragged;
        _dragged = [];
        foreach (var page in dragged) page.IsDragged = false;
        if (_ghost is { } ghost)
        {
            _ghost = null;
            var hand = HandPlace();
            if (copies) _motion.Go(ghost.Card, _motion.Of(ghost.Card) with { Opacity = 0, Scale = 1 }, arrived: () => Remove(ghost));
            else
            {
                Remove(ghost);
                foreach (var page in dragged) _seen[page.Page.Id] = (hand.X, hand.Y);
            }
        }
        _landing = [.. dragged.Select(p => p.Page.Id)];
        // From here every page slides from where it is seen now.
        OnPagesChanged(null, new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
        drop?.Invoke();
        if (VisualRoot is null) _before = null;
        else
        {
            Thumbnails.UpdateLayout();
            OnThumbnailsLaidOut();
        }

        void Remove((Control Card, RenderTargetBitmap Picture, Size Slot) gone)
        {
            _motion.Reset(gone.Card);
            PageGhostLayer.Children.Remove(gone.Card);
            gone.Picture.Dispose();
        }
    }

    /// <summary>Takes the page into the hand: a card of its own above everything, with those that come along behind it.</summary>
    private void LiftPage(PageViewModel page)
    {
        if (Thumbnails.ContainerFromItem(page) is not { } container) return;
        var scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        var size = new Size(page.ThumbnailWidth, page.ThumbnailHeight);
        // A picture of its own: the thumbnail's goes away when the list scrolls on.
        var picture = new RenderTargetBitmap(new PixelSize(Math.Max(1, (int)(size.Width * scale)), Math.Max(1, (int)(size.Height * scale))), new Vector(96 * scale, 96 * scale));
        using (var context = picture.CreateDrawingContext())
        {
            context.FillRectangle(Brushes.White, new Rect(size));
            if (page.Thumbnail is { } thumbnail) context.DrawImage(thumbnail, new Rect(size));
        }
        var card = new Panel { Width = size.Width, Height = size.Height };
        for (var behind = Math.Min(_dragged.Count - 1, 2); behind > 0; behind--)
            card.Children.Add(new Border { Classes = { "carried" }, RenderTransform = new TranslateTransform(5 * behind, 5 * behind) });
        card.Children.Add(new Border { Classes = { "carried" }, Child = new Image { Source = picture, Stretch = Stretch.Fill } });
        if (_dragged.Count > 1)
            card.Children.Add(new Border
            {
                Classes = { "count" },
                Child = new TextBlock { Text = _dragged.Count.ToString(CultureInfo.CurrentCulture) },
            });
        PageGhostLayer.Children.Add(card);
        _ghost = (card, picture, container.Bounds.Size);
    }

    /// <summary>How far beside its column the page in the hand is held, and where the top of its place would be.</summary>
    private Point HandPlace() => new(_dragAt.X - _pageAt.X, _dragAt.Y - _pageOn.Y);

    /// <summary>Where the pointer took the page: in the list, and on the page's place.</summary>
    private Point _pageAt, _pageOn;

    /// <summary>
    /// The page in the hand follows the pointer; its place in the list closes, and one opens where it would go now. That is
    /// told from where the pages lie without the gap, so it does not flicker between two places.
    /// </summary>
    private void MakeRoom()
    {
        if (_dragged.Count == 0 || _ghost is not { } ghost) return;
        if (_pagePress is { } press) (_pageAt, _pageOn) = (press.At, press.On);
        var hand = HandPlace();
        var inside = _dragAt.X >= 0 && _dragAt.X <= Thumbnails.Bounds.Width;
        if (Thumbnails.TranslatePoint(new Point((Thumbnails.Bounds.Width - ghost.Card.Width) / 2 + hand.X, hand.Y + ThumbTop), PageGhostLayer) is { } corner)
            _motion.Set(ghost.Card, new Motion.Pose(corner.X, corner.Y, Lifted, inside ? 1 : 0.6));

        var shown = ShownThumbnails().ToList();
        if (shown.Count == 0) return;
        // A page's place is as much higher than its picture as any other's.
        var margin = shown[0].Container.Bounds.Height - shown[0].Page.ThumbnailHeight;
        var closes = inside && !_dragCopies;
        var middle = hand.Y + ghost.Slot.Height / 2;
        var room = ghost.Slot.Height;
        _dropAt = null;
        var above = closes ? _dragged.Where(p => p.Index < shown[0].Page.Index).Sum(p => p.ThumbnailHeight + margin) : 0;
        foreach (var (container, page) in shown)
        {
            var height = container.Bounds.Height;
            if (closes && _dragged.Contains(page))
            {
                _motion.Go(container, new(0, 0, 1, 0), new(0, 0, 1, 0));
                above += height;
                continue;
            }
            if (inside && _dropAt is null && middle < TopOf(container) - above + (height + room) / 2) _dropAt = page.Index;
            _motion.Go(container, new(0, _dropAt is not null ? room - above : -above, 1, _dragged.Contains(page) ? 0.5 : 1));
        }
        if (inside) _dropAt ??= shown[^1].Page.Index + 1;
    }

    /// <summary>How far below the top of its place a page's picture begins.</summary>
    private double ThumbTop => ShownThumbnails().Select(t => ContentOf(t.Container) is { } c ? c.Top - TopOf(t.Container) : 0).FirstOrDefault();

    private void ScrollWhileDragging()
    {
        if (_dragged.Count > 0 && ScrollAtEdge(_dragAt)) MakeRoom();
    }

    /// <summary>Scrolls the list a little while something dragged is at its top or bottom; <c>false</c> when it did not.</summary>
    private bool ScrollAtEdge(Point at)
    {
        if (Thumbnails.Scroll is not { } scroll) return false;
        var beyond = at.Y < ScrollEdge ? at.Y - ScrollEdge : Math.Max(0, at.Y - (Thumbnails.Bounds.Height - ScrollEdge));
        if (beyond == 0 || at.X < 0 || at.X > Thumbnails.Bounds.Width) return false;
        var target = Math.Clamp(scroll.Offset.Y + Math.Clamp(beyond / 4, -16, 16), 0, Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height));
        if (Math.Abs(target - scroll.Offset.Y) < 0.5) return false;
        scroll.Offset = scroll.Offset.WithY(target);
        Thumbnails.UpdateLayout();
        return true;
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
        SlidePagesIn(-1, pages[0].Index);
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
