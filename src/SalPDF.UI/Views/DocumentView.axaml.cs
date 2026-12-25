// Copyright (C) 2026 SalSoftware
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

    /// <summary>How far the pointer may move and still be a click, in DIPs.</summary>
    private const double ClickReach = 4;

    private PageViewModel? _selectingPage;
    private PageViewModel? _areaPage;
    private PageViewModel? _objectPage;

    /// <summary>The page text is being marked on with the edit tool.</summary>
    private PageViewModel? _editPage;

    public DocumentView()
    {
        InitializeComponent();
        InitializeAssistant();
        InitializePageMotion();
        InitializePageDrag();
        // A recycled container may already show another page, and ContainerClearing does not always see the page it
        // showed: remember which page each container holds, so a page that left the screen always frees its bitmap
        // (otherwise every page visited keeps one, and a zoom re-renders all of them).
        Track(PageList, p => p.ShowIn(PageList), p => p.LeaveFrom(PageList));
        Track(Thumbnails, p => p.ShowThumbnailIn(Thumbnails), p => p.LeaveThumbnailFrom(Thumbnails), lingers: true);
        Thumbnails.SelectionChanged += OnThumbnailSelectionChanged;
        // A click on the thumbnail that is picked already goes back to its page.
        Thumbnails.Tapped += (_, e) =>
        {
            if (e.KeyModifiers == KeyModifiers.None && _document is { } d && (e.Source as StyledElement)?.DataContext is PageViewModel page
                && d.CurrentIndex != page.Index) d.GoToPage(page.Index);
        };
        Scroller.ScrollChanged += (_, _) => ReportScroll();
        Scroller.SizeChanged += (_, _) => ReportScroll();
        Scroller.AddHandler(PointerWheelChangedEvent, OnWheel, RoutingStrategies.Tunnel);
        PageList.AddHandler(PointerPressedEvent, OnPointerPressed, RoutingStrategies.Tunnel);
        PageList.AddHandler(PointerMovedEvent, OnPointerMoved, RoutingStrategies.Tunnel);
        PageList.AddHandler(PointerReleasedEvent, OnPointerReleased, RoutingStrategies.Tunnel);
        PageList.AddHandler(KeyDownEvent, OnEditorKeyDown, RoutingStrategies.Tunnel);
        PageList.AddHandler(KeyDownEvent, OnTypingKeyDown, RoutingStrategies.Tunnel);
        Scroller.AddHandler(KeyDownEvent, OnAreaKeyDown, RoutingStrategies.Tunnel);
        Scroller.AddHandler(KeyDownEvent, OnObjectKeyDown, RoutingStrategies.Tunnel);
        // Dragging the panel's edge sizes the thumbnails (rendered again once, when the drag ends).
        // Dragged narrower than the smallest thumbnails, the panel closes (the rail's buttons open it again).
        PanelSplitter.DragCompleted += (_, _) =>
        {
            if (_document is { } d)
            {
                if (SidePanelHost.Bounds.Width < ClosePanelWidth) d.ThumbnailsVisible = false;
                else d.SetPanelWidth(SidePanelHost.Bounds.Width);
            }
            UpdatePanelColumn();
        };
        SidePanelHost.SizeChanged += (_, _) => UpdateQuickActions();
        SearchList.SelectionChanged += (_, _) =>
        {
            if (SearchList.SelectedItem is SearchResultItem result) _document?.ShowSearchResult(result);
        };
        ContentsList.SelectionChanged += (_, _) =>
        {
            if (ContentsList.SelectedItem is OutlineEntryViewModel entry) _document?.ShowOutlineEntry(entry);
        };
        DataContextChanged += (_, _) => Attach(DataContext as DocumentViewModel);
    }

    /// <param name="list">The list.</param>
    /// <param name="realize">A page came on screen.</param>
    /// <param name="unrealize">It left the screen.</param>
    /// <param name="lingers">A page moved in the list leaves its container and gets another one at once: it keeps its picture.</param>
    private static void Track(ItemsControl list, Action<PageViewModel> realize, Action<PageViewModel> unrealize, bool lingers = false)
    {
        var shown = new Dictionary<Control, PageViewModel>();
        if (lingers)
        {
            var gone = unrealize;
            unrealize = page => Dispatcher.UIThread.Post(() => { if (!shown.ContainsValue(page)) gone(page); }, DispatcherPriority.Loaded);
        }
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
            _document.PagesPicked -= OnPagesPicked;
            _document.PropertyChanged -= OnDocumentPropertyChanged;
        }
        WatchPages(_document, document);
        _document = document;
        AttachAssistant(document);
        if (document is null) return;
        document.ScrollRequested += OnScrollRequested;
        document.PagesPicked += OnPagesPicked;
        document.PropertyChanged += OnDocumentPropertyChanged;
        PageList.ContextMenu = BuildContextMenu(document);
        Thumbnails.ContextMenu = BuildThumbnailMenu(document);
        UpdateCursor();
        UpdatePanelColumn();
        document.ResumeView();
    }

    /// <summary>A panel dragged narrower than this closes when the drag ends.</summary>
    internal const double ClosePanelWidth = DocumentViewModel.MinimumThumbnailWidth + DocumentViewModel.PanelMargin - 24;

    /// <summary>The quick page actions fit in one row of the panel from this width; narrower they go to the rail.</summary>
    internal const double QuickActionsPanelWidth = 200;

    /// <summary>
    /// The side panel's column: the panel's width while it is open, nothing while it is closed. It may be dragged down
    /// to nothing; a drag that ends below <see cref="ClosePanelWidth"/> closes the panel.
    /// </summary>
    private void UpdatePanelColumn()
    {
        if (_document is not { } d) return;
        var column = Layout.ColumnDefinitions[1];
        column.MinWidth = 0;
        column.MaxWidth = DocumentViewModel.MaximumThumbnailWidth + DocumentViewModel.PanelMargin;
        column.Width = d.ThumbnailsVisible ? new GridLength(d.ThumbnailPaneWidth) : GridLength.Auto;
        UpdateQuickActions();
    }

    /// <summary>
    /// The quick page actions sit above the thumbnails when the pages panel is wide enough, otherwise (panel narrow,
    /// closed or showing the search) in the rail on the far left, so they are always one click away.
    /// </summary>
    private void UpdateQuickActions()
    {
        if (_document is not { } d) return;
        var width = SidePanelHost.Bounds.Width > 0 ? SidePanelHost.Bounds.Width : d.ThumbnailPaneWidth;
        var inPanel = d.ThumbnailsVisible && d.IsPagesPanel && width >= QuickActionsPanelWidth;
        // A book (EPUB) is read, not edited: no page actions until it is saved as a PDF.
        PanelQuickActions.IsVisible = inPanel && d.CanEdit;
        RailQuickActions.IsVisible = !inPanel && d.CanEdit;
    }

    private static ContextMenu BuildContextMenu(DocumentViewModel d)
    {
        var menu = BuildTextMenu(d);
        var at = menu.Items.OfType<Separator>().First();
        foreach (var item in PageClipboardItems(d).Reverse()) menu.Items.Insert(menu.Items.IndexOf(at) + 1, item);
        return menu;
    }

    private static ContextMenu BuildTextMenu(DocumentViewModel d) => new()
    {
        Items =
        {
            new MenuItem { Header = Strings.CopyText, Command = d.CopyTextCommand, InputGesture = new KeyGesture(Key.C, KeyModifiers.Control) },
            new MenuItem { Header = Strings.SelectAllText, Command = d.SelectAllCommand, InputGesture = new KeyGesture(Key.A, KeyModifiers.Control) },
            new Separator(),
            new MenuItem { Header = Strings.RotateLeft, Command = d.RotateLeftCommand },
            new MenuItem { Header = Strings.RotateRight, Command = d.RotateRightCommand },
            new MenuItem { Header = Strings.RotatePages, Command = d.RotatePagesCommand, InputGesture = new KeyGesture(Key.K, KeyModifiers.Control) },
            new MenuItem { Header = Strings.DuplicatePage, Command = d.DuplicateCommand },
            new MenuItem { Header = Strings.DeletePage, Command = d.DeleteCommand },
        },
    };

    private void OnDocumentPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(DocumentViewModel.Tool):
            case nameof(DocumentViewModel.IsDrawingObject):
                UpdateCursor();
                break;
            case nameof(DocumentViewModel.ThumbnailsVisible) or nameof(DocumentViewModel.ThumbnailPaneWidth):
                UpdatePanelColumn();
                break;
            case nameof(DocumentViewModel.IsPagesPanel) or nameof(DocumentViewModel.CanEdit):
                UpdateQuickActions();
                break;
            case nameof(DocumentViewModel.IsSearchPanel) when _document?.IsSearchPanel == true:
                Dispatcher.UIThread.Post(() => PanelSearchBox.Focus(), DispatcherPriority.Background);
                break;
            case nameof(DocumentViewModel.CurrentIndex) when _document is { } d && d.CurrentIndex < d.Pages.Count && !_syncingThumbnails:
                Thumbnails.ScrollIntoView(d.CurrentIndex);
                break;
        }
    }

    private void UpdateCursor() => SetCursor(_document?.Tool switch
    {
        ViewerTool.Hand => StandardCursorType.Hand,
        ViewerTool.EditText or ViewerTool.Area => StandardCursorType.Cross,
        ViewerTool.Objects => _document.IsDrawingObject ? StandardCursorType.Cross : StandardCursorType.Arrow,
        _ => StandardCursorType.Ibeam,
    });

    private readonly Dictionary<StandardCursorType, Cursor> _cursors = [];
    private StandardCursorType? _cursor;

    private void SetCursor(StandardCursorType type)
    {
        if (_cursor == type) return;
        _cursor = type;
        PageList.Cursor = CursorOf(type);
    }

    private Cursor CursorOf(StandardCursorType type)
    {
        if (!_cursors.TryGetValue(type, out var cursor)) _cursors[type] = cursor = new Cursor(type);
        return cursor;
    }

    /// <summary>The pointer over the objects tool's page: a resize arrow on a handle, the move cross on an object.</summary>
    private void UpdateObjectCursor(PointerEventArgs e)
    {
        if (_document is not { Tool: ViewerTool.Objects } d || InPopup(e.Source)) return;
        var over = PageAt(e) is { } spot && !On(e, "ObjectToolbar") && !On(e, "ObjectEditorBox") ? d.ObjectHover(spot.Page, e.GetPosition(spot.Surface)) : null;
        SetCursor(over switch
        {
            "draw" => StandardCursorType.Cross,
            "text" => StandardCursorType.Ibeam,
            "move" => StandardCursorType.SizeAll,
            "nw" => StandardCursorType.TopLeftCorner,
            "ne" => StandardCursorType.TopRightCorner,
            "se" => StandardCursorType.BottomRightCorner,
            "sw" => StandardCursorType.BottomLeftCorner,
            "n" => StandardCursorType.TopSide,
            "s" => StandardCursorType.BottomSide,
            "e" => StandardCursorType.RightSide,
            "w" => StandardCursorType.LeftSide,
            "start" or "end" => StandardCursorType.Cross,
            _ => StandardCursorType.Arrow,
        });
    }

    /// <summary>The text box being typed in takes the keyboard as soon as it shows, with its text selected.</summary>
    private void OnObjectEditorLoaded(object? sender, RoutedEventArgs e)
    {
        if (sender is not TextBox { IsVisible: true, DataContext: ObjectSelectionViewModel s } box) return;
        box.Focus();
        box.CaretIndex = box.Text?.Length ?? 0;
        // After a choice in the format bar typing goes on where it was.
        s.Restyled += (_, _) => Dispatcher.UIThread.Post(() => { if (s.IsEditing) box.Focus(); }, DispatcherPriority.Background);
    }

    /// <summary>
    /// With the objects tool: Esc stops typing or drops the selection, Ctrl+Enter stops typing; with an object selected,
    /// Delete removes it, Enter types in a text box, the arrows move it, Ctrl+D copies it, Ctrl+Shift+] / [ bring it to
    /// the front or send it to the back, Ctrl+B / I / U set a text box's style.
    /// </summary>
    private void OnObjectKeyDown(object? sender, KeyEventArgs e)
    {
        if (_document is not { Tool: ViewerTool.Objects } d) return;
        var typing = e.Source is TextBox { Name: "ObjectEditorBox" };
        if (typing)
        {
            if (e.Key == Key.Escape || e.Key == Key.Enter && e.KeyModifiers.HasFlag(KeyModifiers.Control))
            {
                d.FinishObjectText();
                Scroller.Focus();
                e.Handled = true;
            }
            return;
        }
        // The format bar's own boxes and lists keep their keys; Enter sets the size typed at once.
        if (e.Source is TextBox field)
        {
            if (e.Key != Key.Enter) return;
            Avalonia.Data.BindingOperations.GetBindingExpressionBase(field, TextBox.TextProperty)?.UpdateSource();
            if (d.ObjectSelection is { IsEditing: false }) Scroller.Focus();
            e.Handled = true;
            return;
        }
        if (InPopup(e.Source) || (e.Source as Visual)?.FindAncestorOfType<ComboBox>(includeSelf: true) is not null) return;
        if (e.Key == Key.Escape && (d.ObjectSelection is not null || d.IsDrawingObject))
        {
            d.CancelObject();
            e.Handled = true;
            return;
        }
        if (d.ObjectSelection is not { } s) return;
        var step = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 10 : 1;
        var control = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        e.Handled = (e.Key, control, shift) switch
        {
            (Key.Delete or Key.Back, false, _) => Run(d.DeleteObjectCommand),
            (Key.Enter, false, false) when s.IsText => Do(d.BeginObjectText),
            (Key.Left, false, _) => d.NudgeObject(-step, 0),
            (Key.Right, false, _) => d.NudgeObject(step, 0),
            (Key.Up, false, _) => d.NudgeObject(0, -step),
            (Key.Down, false, _) => d.NudgeObject(0, step),
            (Key.D, true, false) => Run(d.DuplicateObjectCommand),
            (Key.OemCloseBrackets, true, true) => Run(d.BringToFrontCommand),
            (Key.OemOpenBrackets, true, true) => Run(d.SendToBackCommand),
            (Key.B, true, false) when s.IsText => Do(() => s.Bold = !s.Bold),
            (Key.I, true, false) when s.IsText => Do(() => s.Italic = !s.Italic),
            (Key.U, true, false) when s.IsText => Do(() => s.Underline = !s.Underline),
            _ => false,
        };

        static bool Run(System.Windows.Input.ICommand command)
        {
            if (command.CanExecute(null)) command.Execute(null);
            return true;
        }

        static bool Do(Action action)
        {
            action();
            return true;
        }
    }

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
        else if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None && e.Source is TextBox { Name: not "EditorBox" } field)
        {
            Avalonia.Data.BindingOperations.GetBindingExpressionBase(field, TextBox.TextProperty)?.UpdateSource();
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

    /// <summary>Whether an event comes from a list opened from a format bar, not from the pages themselves.</summary>
    private bool InPopup(object? source) => source is Visual v && !ReferenceEquals(v, Scroller) && !Scroller.IsVisualAncestorOf(v);

    /// <summary>The caret stands in the text of a page (see <see cref="ParagraphEditor"/>).</summary>
    private void OnParagraphEditorLoaded(object? sender, RoutedEventArgs e)
    {
        // Once for each control: it may be given one paragraph after another.
        if (sender is not ParagraphEditor { ContextMenu: null } editor) return;
        editor.Ended += (_, _) => { if (editor.Typing is { IsFinished: false } typing) typing.Finish(); };
        editor.Left += async (_, step) => { if (_document is { } d && editor.Typing is { IsFinished: false } typing) await d.TypeBesideAsync(typing, step); };
        var menu = new ContextMenu();
        foreach (var (header, key, action) in ((string, Key, Func<Task>)[])[(Strings.TypingCut, Key.X, () => editor.CopyAsync(cut: true)),
            (Strings.TypingCopy, Key.C, () => editor.CopyAsync(cut: false)), (Strings.TypingPaste, Key.V, editor.PasteAsync)])
        {
            var item = new MenuItem { Header = header, InputGesture = new KeyGesture(key, KeyModifiers.Control) };
            item.Click += async (_, _) => { await action(); editor.Focus(); };
            menu.Items.Add(item);
        }
        menu.Closed += (_, _) => Dispatcher.UIThread.Post(() => { if (editor.Typing is { IsFinished: false }) editor.Focus(); });
        editor.ContextMenu = menu;
        if (editor.Typing is { IsFinished: false }) editor.Focus();
    }

    /// <summary>
    /// A press on the small bar over a selection. Its buttons take no keyboard focus, so it went on to the scroller around the
    /// pages and that ended typing before the click was made; the bar takes it instead and gives it back to the text.
    /// </summary>
    private void OnTypingBarGotFocus(object? sender, FocusChangedEventArgs e) =>
        (sender as Visual)?.GetVisualAncestors().OfType<Panel>().FirstOrDefault(p => p.Name == "TypingLayer")?
            .Children.OfType<ParagraphEditor>().FirstOrDefault()?.Focus();

    /// <summary>
    /// Keys while typing: Esc ends it, and a shortcut of the window (save, print, a page command) is about the document with what
    /// was typed in it, so that is taken over first.
    /// </summary>
    private void OnTypingKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Source is not ParagraphEditor || _document is not { Typing: not null } d) return;
        if (e.Key == Key.Escape)
        {
            d.FinishTyping();
            Scroller.Focus();
            e.Handled = true;
        }
    }

    private static bool InEditor(PointerEventArgs e) =>
        (e.Source as Visual)?.GetSelfAndVisualAncestors().Any(v => v is Canvas { Name: "EditorLayer" } or ParagraphEditor or Border { Name: "TypingBar" }) == true;

    private static bool On(PointerEventArgs e, string name) =>
        (e.Source as Visual)?.GetSelfAndVisualAncestors().Any(v => v is Control c && c.Name == name) == true;

    /// <summary>With the area tool: Enter puts a floating piece down, Esc drops the selection, the arrows move the piece.</summary>
    private void OnAreaKeyDown(object? sender, KeyEventArgs e)
    {
        if (_document is not { Tool: ViewerTool.Area, AreaSelection: not null } d || e.Source is TextBox) return;
        var step = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 10 : 1;
        e.Handled = e.Key switch
        {
            Key.Escape => Do(d.CancelArea),
            Key.Enter => Do(d.ApplyArea),
            Key.Left => d.NudgeArea(-step, 0),
            Key.Right => d.NudgeArea(step, 0),
            Key.Up => d.NudgeArea(0, -step),
            Key.Down => d.NudgeArea(0, step),
            _ => false,
        };

        static bool Do(Action action)
        {
            action();
            return true;
        }
    }

    private void ReportScroll() => _document?.OnScrolled(Scroller.Offset.Y, Scroller.Viewport, Scroller.Offset.X);

    private void OnScrollRequested(object? sender, ScrollRequest request)
    {
        if (sender is DocumentViewModel document) ScrollTo(document, request, attempt: 0);
    }

    private void ScrollTo(DocumentViewModel document, ScrollRequest request, int attempt)
    {
        // After a zoom the page heights change first: scroll once the layout has caught up. When the whole page list was
        // just replaced (a book laid out again), the scroll extent may still be the old (or an empty) one and the offset
        // gets cut short: try again after the next layout pass, a few times.
        Dispatcher.UIThread.Post(() =>
        {
            if (_document != document || request.PageIndex >= document.Pages.Count)
            {
                document.OnScrollSettled();
                return;
            }
            var page = document.Pages[request.PageIndex];
            var y = document.PageTop(request.PageIndex) + (request.PageY is { } py ? Math.Max(0, py - Scroller.Viewport.Height / 3) : request.Fraction * page.Height - request.Above * document.Zoom);
            var target = request.Offset ?? Math.Max(0, y - (request.PageY is null ? DocumentViewModel.PageGap / 2 : 0));
            if (request.OnlyIfHidden)
            {
                var (top, shown) = (document.PageTop(request.PageIndex), Scroller.Offset.Y);
                var room = Scroller.Viewport.Height - DocumentViewModel.PageGap; // half a gap above and below
                // Only as far as needed, so that the pages around it stay where they were.
                if (page.Height <= room) target = Math.Max(0, Math.Clamp(shown, top + page.Height + DocumentViewModel.PageGap / 2 - Scroller.Viewport.Height, target));
            }
            Scroller.Offset = new Vector(Scroller.Offset.X, target);
            if (Math.Abs(Scroller.Offset.Y - target) > 1 && attempt < 10)
            {
                ScrollTo(document, request, attempt + 1);
                return;
            }
            document.OnScrollSettled();
            ReportScroll();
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
            if (e.AddedItems.Count > 0) d.ChoosePastePosition(null);
            if (e.AddedItems.Count == 1 && e.AddedItems[0] is PageViewModel page)
            {
                SlidePagesIn(d.CurrentIndex, page.Index);
                d.GoToPage(page.Index);
            }
            // The page being read was taken out of the pages picked: go to one that still is.
            else if (e.AddedItems.Count == 0 && d.SelectedThumbnails.Count > 1 && d.CurrentPage is { } current && e.RemovedItems.Contains(current)
                     && d.Pages.Contains(current))
                d.GoToPage(d.SelectedThumbnails.MinBy(p => Math.Abs(p.Index - current.Index))!.Index);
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
        // Left or right: the page clicked is the one the commands and the menu are about.
        if (!InPopup(e.Source) && PageAt(e) is { } clicked) d.ChoosePage(clicked.Page);
        // A list opened from a format bar (font, colour) shows over the page in a popup. Its clicks come by here too, and
        // are not clicks on the page: taken as such they ended the edit or the selection before the choice was made.
        if (InEditor(e) || InPopup(e.Source)) return;
        // Where on which page, before anything typed is taken over: that replaces the page, and takes the control that was
        // clicked off it.
        (PageViewModel Page, Point At)? hit = PageAt(e) is { } under ? (under.Page, e.GetPosition(under.Surface)) : null;
        // A click elsewhere ends typing and keeps what was typed.
        d.FinishTyping();
        if (!point.Properties.IsLeftButtonPressed) return;
        // The objects tool's format bar and the text box being typed in take their own clicks.
        if (d.Tool == ViewerTool.Objects && (On(e, "ObjectToolbar") || On(e, "ObjectEditorBox"))) return;
        Scroller.Focus();
        if (d.Tool == ViewerTool.Hand)
        {
            _pan = (e.GetPosition(Scroller), Scroller.Offset);
            PressForTyping(d, e, hit);
            e.Pointer.Capture(PageList);
            e.Handled = true;
            return;
        }
        if (d.Tool == ViewerTool.Area)
        {
            if (On(e, "AreaToolbar")) return; // its buttons take the click
            e.Handled = true;
            if (PageAt(e) is { } spot)
            {
                _areaPage = spot.Page;
                e.Pointer.Capture(PageList);
                d.AreaPressed(spot.Page, e.GetPosition(spot.Surface), On(e, "AreaHandle"));
            }
            else
            {
                d.ApplyArea();
                d.CancelArea();
            }
            return;
        }
        if (d.Tool == ViewerTool.Objects)
        {
            e.Handled = true;
            if (PageAt(e) is { } spot)
            {
                _objectPage = spot.Page;
                e.Pointer.Capture(PageList);
                await d.ObjectPressedAsync(spot.Page, e.GetPosition(spot.Surface), e.ClickCount);
            }
            else d.CancelObject();
            return;
        }
        if (d.Tool == ViewerTool.EditText)
        {
            // A click elsewhere keeps what was typed (Finish); then this is a click on other text or the start of a drag
            // over it, which the release tells.
            d.Editor?.FinishCommand.Execute(null);
            e.Handled = true;
            if (hit is { } target && Now(target.Page) is { } page)
            {
                _editPage = page;
                e.Pointer.Capture(PageList);
                d.TextEditPressed(page, target.At);
            }
            return;
        }
        PressForTyping(d, e, hit);
        if (hit is not { } start)
        {
            d.ClearSelection();
            return;
        }
        if (Now(start.Page) is not { } selecting) return;
        _selectingPage = selecting;
        e.Pointer.Capture(PageList);
        await d.BeginSelectionAsync(selecting, start.At);

        // The page now in the place of one that was replaced: the position on it is the same.
        PageViewModel? Now(PageViewModel page) => d.Pages.Contains(page) ? page : d.Pages.ElementAtOrDefault(page.Index);
    }

    /// <summary>A press on a page with the hand or the select tool: when it stays a click, it is one into the text.</summary>
    private (int Page, Point OnPage, Point At)? _typingPress;

    private void PressForTyping(DocumentViewModel d, PointerPressedEventArgs e, (PageViewModel Page, Point At)? hit) =>
        _typingPress = d.TypesOnClick && e.KeyModifiers == KeyModifiers.None && e.ClickCount == 1 && hit is { } spot
            ? (spot.Page.Index, spot.At, e.GetPosition(Scroller)) : null;

    /// <summary>With the hand tool the pointer turns into a text cursor over text.</summary>
    private void UpdateTypingCursor(DocumentViewModel d, PointerEventArgs e)
    {
        if (d.Tool == ViewerTool.Hand && !InEditor(e) && !InPopup(e.Source))
            SetCursor(PageAt(e) is { } over && d.IsOverText(over.Page, e.GetPosition(over.Surface)) ? StandardCursorType.Ibeam : StandardCursorType.Hand);
    }

    private void OnPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_document is not { } d) return;
        if (_typingPress is { } press && e.GetPosition(Scroller) - press.At is var moved && Math.Max(Math.Abs(moved.X), Math.Abs(moved.Y)) >= ClickReach) _typingPress = null;
        if (_pan is { } pan)
        {
            if (_typingPress is not null) return; // still a click
            SetCursor(StandardCursorType.Hand);
            var delta = e.GetPosition(Scroller) - pan.Start;
            Scroller.Offset = new Vector(Math.Max(0, pan.Offset.X - delta.X), Math.Max(0, pan.Offset.Y - delta.Y));
            return;
        }
        if (_areaPage is { } areaPage)
        {
            if (SurfaceOf(areaPage) is { } areaSurface) d.AreaMoved(e.GetPosition(areaSurface));
            return;
        }
        if (_editPage is { } editPage)
        {
            if (SurfaceOf(editPage) is { } editSurface) d.TextEditMoved(e.GetPosition(editSurface));
            return;
        }
        if (_objectPage is { } objectPage)
        {
            if (SurfaceOf(objectPage) is { } objectSurface) d.ObjectMoved(e.GetPosition(objectSurface), e.KeyModifiers.HasFlag(KeyModifiers.Shift));
            return;
        }
        if (d.Tool == ViewerTool.Objects)
        {
            UpdateObjectCursor(e);
            return;
        }
        if (_selectingPage is not { } page)
        {
            UpdateTypingCursor(d, e);
            return;
        }
        var surface = PageList.GetVisualDescendants().OfType<Border>().FirstOrDefault(b => b.Name == "PageSurface" && b.DataContext == page);
        if (surface is not null) d.ExtendSelection(page, e.GetPosition(surface));
    }

    /// <summary>
    /// Ends a pan or a selection drag. The pointer is let go only when the viewer captured it: this handler runs (tunnel)
    /// before the control under the pointer, and taking the capture from a button in the editor's format bar made it
    /// drop its click, so Finish and ✕ did nothing.
    /// </summary>
    private Border? SurfaceOf(PageViewModel page) =>
        PageList.GetVisualDescendants().OfType<Border>().FirstOrDefault(b => b.Name == "PageSurface" && b.DataContext == page);

    private async void OnPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_pan is null && _selectingPage is null && _areaPage is null && _objectPage is null && _editPage is null) return;
        _pan = null;
        _selectingPage = null;
        if (_areaPage is not null)
        {
            _areaPage = null;
            _document?.AreaReleased();
        }
        if (_objectPage is not null)
        {
            _objectPage = null;
            _document?.ObjectReleased();
        }
        if (ReferenceEquals(e.Pointer.Captured, PageList)) e.Pointer.Capture(null);
        if (_typingPress is { } press && _document is { } typed)
        {
            _typingPress = null;
            if (typed.Pages.ElementAtOrDefault(press.Page) is { } target) await typed.BeginTypingAsync(target, press.OnPage);
            return;
        }
        if (_editPage is null) return;
        _editPage = null;
        if (_document is { } d) await d.TextEditReleasedAsync();
    }
}
