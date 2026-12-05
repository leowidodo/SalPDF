// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.ComponentModel;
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
/// The page list and thumbnails of one document. Pages render when their container is realized by the virtualizing
/// panel and drop their bitmap when it is recycled; the pointer selects text or pans (hand tool).
/// </summary>
public sealed partial class DocumentView : UserControl
{
    private DocumentViewModel? _document;
    private bool _syncingThumbnails;
    private (Point Start, Vector Offset)? _pan;
    private PageViewModel? _selectingPage;

    public DocumentView()
    {
        InitializeComponent();
        // A recycled container may already show another page, and ContainerClearing does not always see the page it
        // showed: remember which page each container holds, so a page that left the screen always frees its bitmap
        // (otherwise every page visited keeps one, and a zoom re-renders all of them).
        Track(PageList, p => p.Realize(), p => p.Unrealize());
        Track(Thumbnails, p => p.RealizeThumbnail(), p => p.UnrealizeThumbnail());
        Thumbnails.SelectionChanged += OnThumbnailSelectionChanged;
        Scroller.ScrollChanged += (_, _) => ReportScroll();
        Scroller.SizeChanged += (_, _) => ReportScroll();
        Scroller.AddHandler(PointerWheelChangedEvent, OnWheel, RoutingStrategies.Tunnel);
        PageList.AddHandler(PointerPressedEvent, OnPointerPressed, RoutingStrategies.Tunnel);
        PageList.AddHandler(PointerMovedEvent, OnPointerMoved, RoutingStrategies.Tunnel);
        PageList.AddHandler(PointerReleasedEvent, OnPointerReleased, RoutingStrategies.Tunnel);
        PageList.AddHandler(KeyDownEvent, OnEditorKeyDown, RoutingStrategies.Tunnel);
        // Dragging the panel's edge sizes the thumbnails (rendered again once, when the drag ends).
        PanelSplitter.DragCompleted += (_, _) =>
        {
            _document?.SetPanelWidth(SidePanelHost.Bounds.Width);
            UpdatePanelColumn();
        };
        SearchList.SelectionChanged += (_, _) =>
        {
            if (SearchList.SelectedItem is SearchResultItem result) _document?.ShowSearchResult(result);
        };
        DataContextChanged += (_, _) => Attach(DataContext as DocumentViewModel);
    }

    private static void Track(ItemsControl list, Action<PageViewModel> realize, Action<PageViewModel> unrealize)
    {
        var shown = new Dictionary<Control, PageViewModel>();
        list.ContainerPrepared += (_, e) =>
        {
            var page = (list.ItemFromContainer(e.Container) ?? e.Container.DataContext) as PageViewModel;
            if (shown.Remove(e.Container, out var previous) && !ReferenceEquals(previous, page)) unrealize(previous);
            if (page is not null)
            {
                shown[e.Container] = page;
                realize(page);
            }
        };
        list.ContainerClearing += (_, e) =>
        {
            if (shown.Remove(e.Container, out var page)) unrealize(page);
        };
    }

    private void Attach(DocumentViewModel? document)
    {
        if (_document is not null)
        {
            _document.ScrollRequested -= OnScrollRequested;
            _document.PropertyChanged -= OnDocumentPropertyChanged;
        }
        _document = document;
        if (document is null) return;
        document.ScrollRequested += OnScrollRequested;
        document.PropertyChanged += OnDocumentPropertyChanged;
        PageList.ContextMenu = BuildContextMenu(document);
        UpdateCursor();
        UpdatePanelColumn();
    }

    /// <summary>The side panel's column: the panel's width while it is open, nothing while it is closed.</summary>
    private void UpdatePanelColumn()
    {
        if (_document is not { } d) return;
        var column = Layout.ColumnDefinitions[1];
        column.MinWidth = d.ThumbnailsVisible ? DocumentViewModel.MinimumThumbnailWidth + DocumentViewModel.PanelMargin : 0;
        column.MaxWidth = DocumentViewModel.MaximumThumbnailWidth + DocumentViewModel.PanelMargin;
        column.Width = d.ThumbnailsVisible ? new GridLength(d.ThumbnailPaneWidth) : GridLength.Auto;
    }

    private static ContextMenu BuildContextMenu(DocumentViewModel d) => new()
    {
        Items =
        {
            new MenuItem { Header = Strings.CopyText, Command = d.CopyTextCommand, InputGesture = new KeyGesture(Key.C, KeyModifiers.Control) },
            new MenuItem { Header = Strings.SelectAllText, Command = d.SelectAllCommand, InputGesture = new KeyGesture(Key.A, KeyModifiers.Control) },
            new Separator(),
            new MenuItem { Header = Strings.RotateLeft, Command = d.RotateLeftCommand },
            new MenuItem { Header = Strings.RotateRight, Command = d.RotateRightCommand },
            new MenuItem { Header = Strings.DuplicatePage, Command = d.DuplicateCommand },
            new MenuItem { Header = Strings.DeletePage, Command = d.DeleteCommand },
        },
    };

    private void OnDocumentPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(DocumentViewModel.Tool):
                UpdateCursor();
                break;
            case nameof(DocumentViewModel.ThumbnailsVisible) or nameof(DocumentViewModel.ThumbnailPaneWidth):
                UpdatePanelColumn();
                break;
            case nameof(DocumentViewModel.IsSearchPanel) when _document?.IsSearchPanel == true:
                Dispatcher.UIThread.Post(() => PanelSearchBox.Focus(), DispatcherPriority.Background);
                break;
            case nameof(DocumentViewModel.CurrentIndex) when _document is { } d && d.CurrentIndex < d.Pages.Count && !_syncingThumbnails:
                Thumbnails.ScrollIntoView(d.CurrentIndex);
                break;
        }
    }

    private void UpdateCursor() => PageList.Cursor = new Cursor(_document?.Tool switch
    {
        ViewerTool.Hand => StandardCursorType.Hand,
        ViewerTool.EditText => StandardCursorType.Cross,
        _ => StandardCursorType.Ibeam,
    });

    /// <summary>The editor's text box takes the keyboard as soon as it opens, with its text selected.</summary>
    private void OnEditorLoaded(object? sender, RoutedEventArgs e)
    {
        if (sender is not TextBox box) return;
        box.Focus();
        box.SelectAll();
    }

    /// <summary>Ctrl+Enter finishes the edit and Esc cancels it (Enter alone starts a new line).</summary>
    private void OnEditorKeyDown(object? sender, KeyEventArgs e)
    {
        if (_document?.Editor is not { } editor) return;
        if (e.Key == Key.Escape)
        {
            editor.CancelCommand.Execute(null);
            Scroller.Focus();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            // Push a size still being typed in the format bar before building the edit.
            if (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is TextBox { Name: not "EditorBox" } size &&
                Avalonia.Data.BindingOperations.GetBindingExpressionBase(size, TextBox.TextProperty) is { } binding)
                binding.UpdateSource();
            editor.FinishCommand.Execute(null);
            Scroller.Focus();
            e.Handled = true;
        }
    }

    private static bool InEditor(PointerEventArgs e) =>
        (e.Source as Visual)?.GetSelfAndVisualAncestors().Any(v => v is Canvas { Name: "EditorLayer" }) == true;

    private void ReportScroll() => _document?.OnScrolled(Scroller.Offset.Y, Scroller.Viewport);

    private void OnScrollRequested(object? sender, ScrollRequest request)
    {
        // After a zoom the page heights change first: scroll once the layout has caught up.
        Dispatcher.UIThread.Post(() =>
        {
            if (_document is not { } d || request.PageIndex >= d.Pages.Count) return;
            var page = d.Pages[request.PageIndex];
            var y = d.PageTop(request.PageIndex) + (request.PageY is { } py ? Math.Max(0, py - Scroller.Viewport.Height / 3) : request.Fraction * page.Height);
            Scroller.Offset = new Vector(Scroller.Offset.X, Math.Max(0, y - (request.PageY is null ? DocumentViewModel.PageGap / 2 : 0)));
        }, DispatcherPriority.Background);
    }

    private void OnThumbnailSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_document is not { } d) return;
        _syncingThumbnails = true;
        try
        {
            foreach (var removed in e.RemovedItems.OfType<PageViewModel>()) d.SelectedThumbnails.Remove(removed);
            foreach (var added in e.AddedItems.OfType<PageViewModel>()) if (!d.SelectedThumbnails.Contains(added)) d.SelectedThumbnails.Add(added);
            if (e.AddedItems.Count == 1 && e.AddedItems[0] is PageViewModel page) d.GoToPage(page.Index);
        }
        finally
        {
            _syncingThumbnails = false;
        }
    }

    private void OnWheel(object? sender, PointerWheelEventArgs e)
    {
        if (_document is null || !e.KeyModifiers.HasFlag(KeyModifiers.Control)) return;
        _document.ZoomByWheel(e.Delta.Y);
        e.Handled = true;
    }

    private static (PageViewModel Page, Control Surface)? PageAt(PointerEventArgs e) =>
        (e.Source as Visual)?.GetSelfAndVisualAncestors().OfType<Border>().FirstOrDefault(b => b.Name == "PageSurface") is { DataContext: PageViewModel page } surface
            ? (page, surface)
            : null;

    private async void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_document is not { } d) return;
        var point = e.GetCurrentPoint(PageList);
        if (!point.Properties.IsLeftButtonPressed || InEditor(e)) return;
        Scroller.Focus();
        if (d.Tool == ViewerTool.Hand)
        {
            _pan = (e.GetPosition(Scroller), Scroller.Offset);
            e.Pointer.Capture(PageList);
            e.Handled = true;
            return;
        }
        if (d.Tool == ViewerTool.EditText)
        {
            // A click elsewhere keeps what was typed (Finish), then opens the editor at the new spot.
            d.Editor?.FinishCommand.Execute(null);
            e.Handled = true;
            if (PageAt(e) is { } target) await d.BeginTextEditAsync(target.Page, e.GetPosition(target.Surface));
            return;
        }
        if (PageAt(e) is not { } hit)
        {
            d.ClearSelection();
            return;
        }
        _selectingPage = hit.Page;
        e.Pointer.Capture(PageList);
        await d.BeginSelectionAsync(hit.Page, e.GetPosition(hit.Surface));
    }

    private void OnPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_document is not { } d) return;
        if (_pan is { } pan)
        {
            var delta = e.GetPosition(Scroller) - pan.Start;
            Scroller.Offset = new Vector(Math.Max(0, pan.Offset.X - delta.X), Math.Max(0, pan.Offset.Y - delta.Y));
            return;
        }
        if (_selectingPage is not { } page) return;
        var surface = PageList.GetVisualDescendants().OfType<Border>().FirstOrDefault(b => b.Name == "PageSurface" && b.DataContext == page);
        if (surface is not null) d.ExtendSelection(page, e.GetPosition(surface));
    }

    /// <summary>
    /// Ends a pan or a selection drag. The pointer is let go only when the viewer captured it: this handler runs (tunnel)
    /// before the control under the pointer, and taking the capture from a button in the editor's format bar made it
    /// drop its click, so Finish and ✕ did nothing.
    /// </summary>
    private void OnPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_pan is null && _selectingPage is null) return;
        _pan = null;
        _selectingPage = null;
        if (ReferenceEquals(e.Pointer.Captured, PageList)) e.Pointer.Capture(null);
    }
}
