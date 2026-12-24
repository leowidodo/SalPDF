// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SalPDF.UI.ViewModels;

namespace SalPDF.UI.Views;

/// <summary>
/// The thumbnails in motion: whenever pages are moved, pasted, deleted or brought back, each slides from where it was to
/// where it is now, and new ones appear in their place. And the red line that shows between which pages a paste goes.
/// </summary>
public sealed partial class DocumentView
{
    private Motion _motion = null!;

    /// <summary>Where each page's thumbnail is seen: its top in the list as drawn, moving or not.</summary>
    private readonly Dictionary<Guid, (double X, double Y)> _seen = [];

    /// <summary>What <see cref="_seen"/> was before the pages changed, until they slid off from there; and all pages there were.</summary>
    private Dictionary<Guid, (double X, double Y)>? _before;
    private HashSet<Guid> _known = [];

    private readonly DispatcherTimer _blink = new() { Interval = TimeSpan.FromMilliseconds(530) };

    /// <summary>Whether nothing in the view is moving any more.</summary>
    internal bool IsStill => _motion.IsStill;

    private void InitializePageMotion()
    {
        _motion = new Motion(this);
        _motion.Moved += RememberPlaces;
        Thumbnails.LayoutUpdated += (_, _) => OnThumbnailsLaidOut();
        Thumbnails.ContainerClearing += (_, e) => _motion.Reset(e.Container);
        Thumbnails.AddHandler(PointerExitedEvent, (_, _) => PageGapHint.IsVisible = false);
        _blink.Tick += (_, _) => PageDropLine.Opacity = PageDropLine.Opacity < 1 ? 1 : 0.25;
        DetachedFromVisualTree += (_, _) =>
        {
            _blink.Stop();
            _motion.ResetAll();
        };
    }

    /// <summary>The place of a thumbnail in the list by its layout, however it is drawn at the moment.</summary>
    private double TopOf(Control container) =>
        container.GetVisualParent() is { } panel && panel.TranslatePoint(default, Thumbnails) is { } origin ? origin.Y + container.Bounds.Y : 0;

    private IEnumerable<(Control Container, PageViewModel Page)> ShownThumbnails() =>
        Thumbnails.GetRealizedContainers().Select(c => (c, Page: Thumbnails.ItemFromContainer(c) as PageViewModel)).Where(c => c.Page is not null)
            .OrderBy(c => c.Page!.Index)!;

    private void RememberPlaces()
    {
        _seen.Clear();
        foreach (var (container, page) in ShownThumbnails())
        {
            var pose = _motion.Of(container);
            _seen[page.Page.Id] = (pose.X, TopOf(container) + pose.Y);
        }
    }

    private void WatchPages(DocumentViewModel? before, DocumentViewModel? now)
    {
        if (before is not null) before.Pages.CollectionChanged -= OnPagesChanged;
        _motion.ResetAll();
        _seen.Clear();
        _before = null;
        if (now is null) return;
        now.Pages.CollectionChanged += OnPagesChanged;
        _known = [.. now.Pages.Select(p => p.Page.Id)];
    }

    private void OnPagesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_before is not null) return;
        _before = new(_seen);
        // Until the change and the scrolling it asks for are done, the layout may run more than once.
        Dispatcher.UIThread.Post(() =>
        {
            Thumbnails.UpdateLayout();
            _before = null;
            _known = [.. _document?.Pages.Select(p => p.Page.Id) ?? []];
            _landing.Clear();
            OnThumbnailsLaidOut();
        }, DispatcherPriority.Loaded);
    }

    private void OnThumbnailsLaidOut()
    {
        if (_before is { } before)
            foreach (var (container, page) in ShownThumbnails())
            {
                var id = page.Page.Id;
                if (before.TryGetValue(id, out var was))
                {
                    var (x, y) = (was.X, was.Y - TopOf(container));
                    var far = Thumbnails.Bounds.Height;
                    if (Math.Abs(y) > 0.5 || Math.Abs(x) > 0.5) _motion.Go(container, Motion.Pose.Home, new(x, Math.Clamp(y, -far, far)));
                    else _motion.Reset(container);
                    // The page that was in the hand passes over the others.
                    if (_landing.Contains(id)) container.ZIndex = 1;
                }
                else if (!_known.Contains(id)) _motion.Go(container, Motion.Pose.Home, new(0, 0, 0.82, 0));
            }
        else if (_dragged.Count > 0) MakeRoom();
        RememberPlaces();
        ShowPasteLine();
    }

    // ---------------------------------------------------------------- where a paste goes

    /// <summary>The pages a point of the list lies between: the index of the one below it, or null on a page.</summary>
    private int? GapAt(Point point)
    {
        int? last = null;
        foreach (var (container, page) in ShownThumbnails())
        {
            if (ContentOf(container) is not { } content) continue;
            if (point.Y < content.Top) return page.Index;
            if (point.Y <= content.Bottom) return null;
            last = page.Index + 1;
        }
        return last;
    }

    /// <summary>Top and bottom in the list of what a thumbnail shows: the page and its number.</summary>
    private (double Top, double Bottom)? ContentOf(Control container)
    {
        if (container.GetVisualDescendants().OfType<Border>().FirstOrDefault(b => b.Classes.Contains("thumb"))?.GetVisualParent() is not Control content) return null;
        double y = TopOf(container);
        for (Visual? v = content; v is not null && v != container; v = v.GetVisualParent()) y += v.Bounds.Y;
        return (y, y + content.Bounds.Height);
    }

    /// <summary>The middle of the gap above the page at <paramref name="index"/>; null when it is out of sight.</summary>
    private double? LineAt(int index)
    {
        (double Top, double Bottom)? above = null, below = null;
        foreach (var (container, page) in ShownThumbnails())
            if (page.Index == index - 1) above = ContentOf(container);
            else if (page.Index == index) below = ContentOf(container);
        var y = (above, below) switch
        {
            ({ } a, { } b) => (a.Bottom + b.Top) / 2,
            ({ } a, null) => a.Bottom + 14,
            (null, { } b) => Math.Max(2, b.Top - 10),
            _ => double.NaN,
        };
        return y >= 0 && y <= Thumbnails.Bounds.Height ? y : null;
    }

    private static void Place(Border line, double? y)
    {
        line.IsVisible = y is not null;
        var margin = new Thickness(12, Math.Round((y ?? 0) - 1.5), 12, 0);
        if (y is not null && line.Margin != margin) line.Margin = margin;
    }

    private void ShowPasteLine()
    {
        var at = _document is { CanEdit: true } d && _dragged.Count == 0 && _before is null && Thumbnails.IsVisible ? _filesAt ?? d.PasteLine : null;
        Place(PageDropLine, at is { } index ? LineAt(index) : null);
        // Chosen with a click it blinks as a caret does.
        var blinks = PageDropLine.IsVisible && _filesAt is null && _document?.PastePosition is not null;
        if (blinks == _blink.IsEnabled) return;
        _blink.IsEnabled = blinks;
        PageDropLine.Opacity = 1;
    }

    /// <summary>A press between two pages chooses the place for a paste, as in PowerPoint.</summary>
    private bool ChoosePastePlace(PointerPressedEventArgs e)
    {
        if (_document is not { CanEdit: true } d || e.KeyModifiers != KeyModifiers.None || (e.Source as Visual)?.FindAncestorOfType<Avalonia.Controls.Primitives.ScrollBar>(includeSelf: true) is not null
            || GapAt(e.GetPosition(Thumbnails)) is not { } gap) return false;
        // The list keeps the keyboard: Ctrl+V pastes pages there.
        (Thumbnails.ContainerFromIndex(Math.Clamp(gap, 0, d.Pages.Count - 1)) ?? Thumbnails).Focus();
        Thumbnails.Selection.Clear();
        PageGapHint.IsVisible = false;
        d.ChoosePastePosition(gap);
        ShowPasteLine();
        e.Handled = true;
        return true;
    }

    /// <summary>With pages copied, a faint line under the pointer shows that they can go between the pages there.</summary>
    private void HintPastePlace(PointerEventArgs e)
    {
        var gap = _document is { CanEdit: true } d && DocumentViewModel.PageClipboard.Count > 0 ? GapAt(e.GetPosition(Thumbnails)) : null;
        Place(PageGapHint, gap is { } index && index != _document!.PasteLine ? LineAt(index) : null);
    }

    // ---------------------------------------------------------------- the page shown

    /// <summary>The page gone to comes in from the side it lies on.</summary>
    private void SlidePagesIn(int from, int to)
    {
        if (from != to) _motion.Go(PageList, Motion.Pose.Home, new(0, to > from ? 28 : -28, 1, 0.3));
    }
}
