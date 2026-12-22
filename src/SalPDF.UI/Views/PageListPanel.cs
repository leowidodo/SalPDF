// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using SalPDF.UI.ViewModels;

namespace SalPDF.UI.Views;

/// <summary>
/// The pages of a document one below the other, only those on screen as controls. Unlike a VirtualizingStackPanel, which
/// guesses the height of the pages it has not shown from the ones it has, it takes every page's height from its view
/// model: with pages of different heights (one turned, mixed paper) each still stands exactly where
/// <see cref="DocumentViewModel.PageTop"/> counts it, so the current page is the one that is seen.
/// </summary>
public sealed class PageListPanel : VirtualizingPanel
{
    private readonly Dictionary<PageViewModel, Control> _shown = [];
    private readonly Stack<Control> _spare = [];
    private readonly HashSet<PageViewModel> _watched = [];
    private Rect _viewport;

    public PageListPanel() => EffectiveViewportChanged += OnEffectiveViewportChanged;

    private static double Extent(PageViewModel page) => page.Height + DocumentViewModel.PageGap;

    private void OnEffectiveViewportChanged(object? sender, EffectiveViewportChangedEventArgs e)
    {
        if (e.EffectiveViewport == _viewport) return;
        _viewport = e.EffectiveViewport;
        if (NeedsOtherPages()) InvalidateMeasure();
    }

    /// <summary>The pages the viewport touches, first and last (none: last before first).</summary>
    private (int First, int Last) Visible()
    {
        var (first, last) = (-1, -2);
        if (_viewport.Height <= 0) return (0, -1);
        var y = 0.0;
        for (var i = 0; i < Items.Count; i++)
        {
            var bottom = y + Extent((PageViewModel)Items[i]!);
            if (bottom > _viewport.Top && y < _viewport.Bottom)
            {
                if (first < 0) first = i;
                last = i;
            }
            else if (first >= 0) break;
            y = bottom;
        }
        return first < 0 ? (0, -1) : (first, last);
    }

    private bool NeedsOtherPages()
    {
        var (first, last) = Visible();
        for (var i = first; i <= last; i++)
            if (!_shown.ContainsKey((PageViewModel)Items[i]!)) return true;
        return _shown.Count > last - first + 1;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        Watch(Items.OfType<PageViewModel>()); // the items a new panel starts with come without OnItemsChanged
        var (first, last) = Visible();
        var wanted = new HashSet<PageViewModel>();
        for (var i = first; i <= last; i++) wanted.Add((PageViewModel)Items[i]!);
        // A page being typed in stays, even out of sight: taking its control away would end the editing.
        foreach (var (page, control) in _shown.ToList())
            if (!wanted.Contains(page) && !control.IsKeyboardFocusWithin) Release(page);
        for (var i = first; i <= last; i++) Show(i);

        double width = 0, height = 0;
        foreach (var item in Items)
        {
            var page = (PageViewModel)item!;
            width = Math.Max(width, page.Width);
            height += Extent(page);
        }
        var across = double.IsInfinity(availableSize.Width) ? width : Math.Max(width, availableSize.Width);
        foreach (var (page, control) in _shown) control.Measure(new Size(across, Extent(page)));
        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var y = 0.0;
        foreach (var item in Items)
        {
            var page = (PageViewModel)item!;
            if (_shown.TryGetValue(page, out var control)) control.Arrange(new Rect(0, y, finalSize.Width, Extent(page)));
            y += Extent(page);
        }
        return finalSize;
    }

    private Control Show(int index)
    {
        var page = (PageViewModel)Items[index]!;
        if (_shown.TryGetValue(page, out var shown)) return shown;
        var generator = ItemContainerGenerator!;
        Control container;
        if (_spare.TryPop(out var spare))
        {
            container = spare;
            container.SetCurrentValue(IsVisibleProperty, true);
            generator.PrepareItemContainer(container, page, index);
        }
        else
        {
            generator.NeedsContainer(page, index, out var recycleKey);
            container = generator.CreateContainer(page, index, recycleKey);
            generator.PrepareItemContainer(container, page, index);
            AddInternalChild(container);
        }
        _shown[page] = container;
        generator.ItemContainerPrepared(container, page, index);
        return container;
    }

    private void Release(PageViewModel page)
    {
        if (!_shown.Remove(page, out var container)) return;
        ItemContainerGenerator!.ClearItemContainer(container);
        container.SetCurrentValue(IsVisibleProperty, false);
        _spare.Push(container);
    }

    protected override void OnItemsChanged(IReadOnlyList<object?> items, NotifyCollectionChangedEventArgs e)
    {
        base.OnItemsChanged(items, e);
        var indices = new Dictionary<PageViewModel, int>();
        for (var i = 0; i < items.Count; i++) indices[(PageViewModel)items[i]!] = i;
        foreach (var page in _shown.Keys.ToList())
            if (!indices.ContainsKey(page)) Release(page);
        foreach (var (page, container) in _shown)
            if (ItemsControl!.IndexFromContainer(container) is var old && old != indices[page])
                ItemContainerGenerator!.ItemContainerIndexChanged(container, old, indices[page]);
        Watch(indices.Keys);
        InvalidateMeasure();
    }

    /// <summary>A page that gets taller or wider moves the ones below it, whether it is on screen or not.</summary>
    private void Watch(IEnumerable<PageViewModel> pages)
    {
        var now = pages.ToHashSet();
        foreach (var gone in _watched.Where(p => !now.Contains(p)).ToList())
        {
            gone.PropertyChanged -= OnPageChanged;
            _watched.Remove(gone);
        }
        foreach (var page in now)
            if (_watched.Add(page)) page.PropertyChanged += OnPageChanged;
    }

    private void OnPageChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PageViewModel.Height) or nameof(PageViewModel.Width)) InvalidateMeasure();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        InvalidateMeasure();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        Watch([]); // the pages outlive this view (a document moved to another window)
    }

    protected override Control? ContainerFromIndex(int index) =>
        index >= 0 && index < Items.Count && Items[index] is PageViewModel page ? _shown.GetValueOrDefault(page) : null;

    protected override int IndexFromContainer(Control container)
    {
        foreach (var (page, control) in _shown)
            if (ReferenceEquals(control, container))
                for (var i = 0; i < Items.Count; i++)
                    if (ReferenceEquals(Items[i], page)) return i;
        return -1;
    }

    protected override IEnumerable<Control>? GetRealizedContainers() => _shown.Values;

    protected override Control? ScrollIntoView(int index)
    {
        if (index < 0 || index >= Items.Count) return null;
        var container = Show(index);
        UpdateLayout();
        container.BringIntoView();
        return container;
    }

    protected override IInputElement? GetControl(NavigationDirection direction, IInputElement? from, bool wrap)
    {
        if (Items.Count == 0) return null;
        var index = from is Control control ? IndexFromContainer(control) : -1;
        var next = direction switch
        {
            NavigationDirection.First => 0,
            NavigationDirection.Last => Items.Count - 1,
            NavigationDirection.Next or NavigationDirection.Down => index + 1,
            NavigationDirection.Previous or NavigationDirection.Up => index - 1,
            _ => index,
        };
        if (wrap) next = (next + Items.Count) % Items.Count;
        return next == index || next < 0 || next >= Items.Count ? null : ContainerFromIndex(next);
    }
}
