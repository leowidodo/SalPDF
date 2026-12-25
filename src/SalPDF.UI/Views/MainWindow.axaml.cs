// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SalPDF.UI.Resources;
using SalPDF.UI.Services;
using SalPDF.UI.ViewModels;

namespace SalPDF.UI.Views;

public sealed partial class MainWindow : Window, IMainWindowInteractions
{
    private readonly MainWindowViewModel _viewModel;
    private DocumentViewModel? _observed;
    private bool _closeConfirmed;
    private bool _replaced;
    private DateTime _ribbonShownAt;

    /// <summary>How far a document's own window opens from the window it came from, in DIPs.</summary>
    private const double DetachedOffset = 36;

    /// <summary>A window made for one document: its size is not the one the next start uses.</summary>
    private bool _detached;

    /// <summary>Room under the ribbon for its horizontal scroll bar, when it has one.</summary>
    internal const double RibbonScrollBarSpace = 12;

    // Required by the XAML designer/loader.
    public MainWindow() : this(new MainWindowViewModel(new AppServices(
        () => throw new PlatformNotSupportedException(), new NoUpdateService(), [], new Uri("https://example.invalid"))))
    {
    }

    public MainWindow(MainWindowViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        _viewModel = viewModel;
        viewModel.Interactions = this;
        DataContext = viewModel;
        InitializeComponent();
        Width = viewModel.Settings.Current.WindowWidth;
        Height = viewModel.Settings.Current.WindowHeight;
        if (viewModel.Settings.Current.WindowMaximized) WindowState = WindowState.Maximized;
        FitToScreen();

        Opened += async (_, _) =>
        {
            _viewModel.RenderScaling = RenderScaling;
            await _viewModel.StartAsync();
        };
        WatchForJoining();
        ScalingChanged += (_, _) => _viewModel.RenderScaling = RenderScaling;
        _viewModel.PropertyChanged += OnViewModelChanged;
        // Built again for another language: follow the document already open.
        if (_viewModel.SelectedDocument is not null) OnViewModelChanged(this, new PropertyChangedEventArgs(nameof(MainWindowViewModel.SelectedDocument)));
        // handledEventsToo: a control under the pointer that takes drags for itself (a text box, a list) must not stop
        // files from being opened, wherever in the window they are dropped.
        AddHandler(DragDrop.DragEnterEvent, OnDragOver, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(DragDrop.DragOverEvent, OnDragOver, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(DragDrop.DragLeaveEvent, (_, _) => DropHint.IsVisible = false, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(DragDrop.DropEvent, OnDrop, RoutingStrategies.Bubble, handledEventsToo: true);
        // While a text box has the keyboard, the window's shortcuts for keys a text box uses itself (Delete, Home,
        // Ctrl+A, Ctrl+Z, ...) are set aside: the window's key bindings come before the text box, so Ctrl+A selected the
        // page's text and Delete erased instead of editing what is typed.
        AddHandler(GotFocusEvent, (_, e) => SetTextKeysAside(e.Source is TextBox or ParagraphEditor), RoutingStrategies.Bubble);
        AddHandler(LostFocusEvent, (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(
            () => SetTextKeysAside(FocusManager?.GetFocusedElement() is TextBox or ParagraphEditor)), RoutingStrategies.Bubble);
        // Any other shortcut (save, print, a page command) is about the document with what is being typed in it.
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Source is ParagraphEditor && KeyBindings.Any(b => b.Gesture?.Matches(e) == true)) _viewModel.SelectedDocument?.FinishTyping();
        }, RoutingStrategies.Tunnel);
        PageBox.KeyDown += OnPageBoxKeyDown;
        PageBox.LostFocus += (_, _) => _observed?.GoToPageNumber(PageBox.Text?.Split('/')[0].Trim() ?? "");
        RecentList.DoubleTapped += async (_, _) =>
        {
            if (RecentList.SelectedItem is RecentItemViewModel item) await _viewModel.OpenRecentCommand.ExecuteAsync(item);
        };
        RecentList.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Enter && RecentList.SelectedItem is RecentItemViewModel item) await _viewModel.OpenRecentCommand.ExecuteAsync(item);
        };
        // A double click on a document's tab moves it to a window of its own (not on the tab's close button).
        DocumentTabs.DoubleTapped += (_, e) =>
        {
            if (e.Source is not Visual source || source.FindAncestorOfType<Button>(includeSelf: true) is not null
                || source.FindAncestorOfType<TabItem>(includeSelf: true) is not { DataContext: DocumentViewModel document }) return;
            e.Handled = true;
            // After the click is done with: the tab goes away.
            Avalonia.Threading.Dispatcher.UIThread.Post(() => _viewModel.MoveToNewWindowCommand.Execute(document));
        };
        RibbonTabs.SelectionChanged += (_, _) => ShowRibbonPage();
        Loaded += (_, _) => MeasureTopRow();
        ((Control)TopRow.Parent!).SizeChanged += (_, e) => FitTopRow(e.NewSize.Width);
        SearchBox.LostFocus += (_, _) => TopRow.Classes.Remove("searching");
        // A window too narrow for the commands scrolls them sideways; the scroll bar then gets a strip of its own under
        // the labels instead of covering them.
        RibbonScroll.PropertyChanged += (_, e) =>
        {
            if (e.Property != ScrollViewer.ExtentProperty && e.Property != ScrollViewer.ViewportProperty) return;
            Dispatcher.UIThread.Post(FitHome); // after this layout, which would not see the change
            var overflow = RibbonScroll.Extent.Width > RibbonScroll.Viewport.Width + 0.5;
            var margin = new Thickness(0, 0, 0, overflow ? RibbonScrollBarSpace : 0);
            if (Ribbon.Margin != margin) Ribbon.Margin = margin;
        };
        // With the ribbon hidden a click on a tab shows it again; a double click on a tab hides or shows it (as in Office).
        RibbonTabs.AddHandler(PointerReleasedEvent, (_, e) =>
        {
            if (e.InitialPressMouseButton != MouseButton.Left || _viewModel.IsRibbonExpanded || TabUnder(e) is null) return;
            _viewModel.IsRibbonExpanded = true;
            _ribbonShownAt = DateTime.UtcNow;
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        RibbonTabs.DoubleTapped += (_, e) =>
        {
            // The first click of this double click already showed the hidden ribbon: keep it.
            if (TabUnder(e) is null || DateTime.UtcNow - _ribbonShownAt < TimeSpan.FromSeconds(1)) return;
            _viewModel.IsRibbonExpanded = !_viewModel.IsRibbonExpanded;
            e.Handled = true;
        };
        ShowRibbonPage();
        UpdateStatus();
    }

    public MainWindowViewModel ViewModel => _viewModel;

    private static TabStripItem? TabUnder(RoutedEventArgs e) =>
        (e.Source as Visual)?.FindAncestorOfType<TabStripItem>(includeSelf: true);

    /// <summary>What the top row gives up, step by step, in a window too narrow for all its tabs (see its styles).</summary>
    private static readonly string[] s_narrowSteps = ["compact", "small", "tight"];

    /// <summary>The width the whole top row takes with none, one and more of the steps.</summary>
    private double[] _topRowWidths = [];

    private void MeasureTopRow()
    {
        var widths = new double[s_narrowSteps.Length + 1];
        foreach (var step in s_narrowSteps) TopRow.Classes.Remove(step);
        for (var i = 0; ; i++)
        {
            // A part that was hidden inside a button is measured again only when everything above it is.
            foreach (var part in TopRow.GetVisualDescendants().OfType<Layoutable>()) part.InvalidateMeasure();
            TopRow.InvalidateMeasure();
            TopRow.Measure(Size.Infinity);
            widths[i] = TopRow.DesiredSize.Width;
            if (i == s_narrowSteps.Length) break;
            TopRow.Classes.Add(s_narrowSteps[i]);
        }
        _topRowWidths = widths;
        // Measured without limits just now: the parent has to give it its real size again.
        TopRow.InvalidateMeasure();
        ((Control)TopRow.Parent!).InvalidateMeasure();
        FitTopRow(((Control)TopRow.Parent!).Bounds.Width);
    }

    private void FitTopRow(double width)
    {
        if (_topRowWidths.Length == 0 || width <= 0) return;
        for (var i = 0; i < s_narrowSteps.Length; i++) TopRow.Classes.Set(s_narrowSteps[i], _topRowWidths[i] > width);
    }

    /// <summary>The commands Home gives up, step by step (see its styles), and the width they took when they were last shown.</summary>
    private static readonly (string Step, string Commands)[] s_homeSteps = [("narrow1", "first"), ("narrow2", "second")];
    private readonly double[] _homeGains = new double[s_homeSteps.Length];

    private void FitHome()
    {
        if (!HomePage.IsVisible || HomePage.DesiredSize.Width <= 0) return;
        var room = RibbonScroll.Viewport.Width;
        var width = HomePage.DesiredSize.Width;
        var steps = s_homeSteps.Count(s => HomePage.Classes.Contains(s.Step));
        for (var i = steps; i < s_homeSteps.Length; i++)
            _homeGains[i] = HomePage.GetVisualDescendants().OfType<Control>().Where(c => c.Classes.Contains(s_homeSteps[i].Commands)).Sum(c => c.DesiredSize.Width);
        while (steps < s_homeSteps.Length && width > room + 0.5) width -= _homeGains[steps++];
        while (steps > 0 && width + _homeGains[steps - 1] + 8 <= room) width += _homeGains[--steps];
        for (var i = 0; i < s_homeSteps.Length; i++) HomePage.Classes.Set(s_homeSteps[i].Step, i < steps);
    }

    /// <summary>Ctrl+F and the search button of a narrow window.</summary>
    private void StartSearch()
    {
        if (TopRow.Classes.Contains("tight")) TopRow.Classes.Add("searching");
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    private void OnSearchButtonClick(object? sender, RoutedEventArgs e) => StartSearch();

    /// <summary>A theme picked from the list, which stays open so that others can be tried.</summary>
    private void OnThemeClick(object? sender, RoutedEventArgs e) => _viewModel.SetThemeCommand.Execute((sender as Control)?.DataContext);

    /// <summary>The ribbon shows the commands of the tab picked in the top row.</summary>
    private void ShowRibbonPage()
    {
        for (var i = 0; i < Ribbon.Children.Count; i++) Ribbon.Children[i].IsVisible = i == Math.Max(0, RibbonTabs.SelectedIndex);
    }

    /// <summary>
    /// A saved (or default) size larger than the screen's work area would put the right side and the bottom (status
    /// bar, page navigation) off screen, as on a 1366 × 768 laptop at 125 %: such a window opens maximized instead.
    /// </summary>
    private void FitToScreen()
    {
        if (WindowState != WindowState.Normal || (Screens.ScreenFromWindow(this) ?? Screens.Primary) is not { } screen) return;
        var area = new Size(screen.WorkingArea.Width / screen.Scaling, screen.WorkingArea.Height / screen.Scaling);
        if (WindowPlacement.Fit(new Size(Width, Height), area) is { } size) (Width, Height) = (size.Width, size.Height);
        else WindowState = WindowState.Maximized;
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainWindowViewModel.SelectedDocument))
        {
            if (_observed is not null) _observed.PropertyChanged -= OnDocumentChanged;
            _observed = _viewModel.SelectedDocument;
            if (_observed is not null) _observed.PropertyChanged += OnDocumentChanged;
        }
        if (e.PropertyName is nameof(MainWindowViewModel.Status) or nameof(MainWindowViewModel.SelectedDocument)) UpdateStatus();
    }

    private void OnDocumentChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DocumentViewModel.Status)) UpdateStatus();
    }

    /// <summary>The document's own message wins over the window's (open, merge, update).</summary>
    private void UpdateStatus() =>
        StatusText.Text = _observed is { Status.Length: > 0 } d ? d.Status : _viewModel.Status;

    protected override void OnKeyDown(KeyEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.F && _viewModel.HasDocument)
        {
            StartSearch();
            e.Handled = true;
        }
        else if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.F1)
        {
            _viewModel.IsRibbonExpanded = !_viewModel.IsRibbonExpanded;
            e.Handled = true;
        }
        // Esc with the edit tool, wherever the keyboard is (its button in the ribbon, the page): closes the editor, then goes
        // back to typing right in the page.
        else if (!e.Handled && e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None && e.Source is not TextBox &&
                 _viewModel.SelectedDocument is { Tool: ViewerTool.EditText } d)
        {
            if (d.Editor is not null) d.CancelTextEdit();
            else d.LeaveToolCommand.Execute(null);
            e.Handled = true;
        }
        base.OnKeyDown(e);
    }

    private readonly List<KeyBinding> _textKeys = [];

    private void SetTextKeysAside(bool typing)
    {
        if (typing && _textKeys.Count == 0)
        {
            foreach (var binding in KeyBindings.Where(b => IsTextKey(b.Gesture)).ToList())
            {
                KeyBindings.Remove(binding);
                _textKeys.Add(binding);
            }
        }
        else if (!typing && _textKeys.Count > 0)
        {
            KeyBindings.AddRange(_textKeys);
            _textKeys.Clear();
        }
    }

    /// <summary>Keys a text box handles itself: plain keys (but F1 to F24), and Ctrl with A, C, V, X, Z, Y, Home, End,
    /// the arrows, Backspace or Delete.</summary>
    internal static bool IsTextKey(KeyGesture? gesture)
    {
        if (gesture is null) return false;
        var modifiers = gesture.KeyModifiers & ~KeyModifiers.Shift;
        if (modifiers == KeyModifiers.None) return gesture.Key is not (>= Key.F1 and <= Key.F24);
        return modifiers == KeyModifiers.Control && gesture.Key is Key.A or Key.C or Key.V or Key.X or Key.Z or Key.Y or Key.Home or Key.End
            or Key.Left or Key.Right or Key.Up or Key.Down or Key.Back or Key.Delete;
    }

    /// <summary>The hand and the select tool stay in use when their button is pressed again, and so it stays down.</summary>
    private void OnReadingToolClick(object? sender, RoutedEventArgs e)
    {
        if (sender is ToggleButton { IsChecked: not true } button) button.SetCurrentValue(ToggleButton.IsCheckedProperty, true);
    }

    private void OnPageBoxKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || _observed is null) return;
        _observed.GoToPageNumber(PageBox.Text?.Split('/')[0].Trim() ?? "");
        PageBox.Text = _observed.PageLabel;
        e.Handled = true;
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        if (DocumentView.TakesFiles(e))
        {
            DropHint.IsVisible = false; // they go between the pages, at the red line
            return;
        }
        var files = e.DataTransfer.Contains(DataFormat.File);
        e.DragEffects = files ? DragDropEffects.Copy : DragDropEffects.None;
        DropHint.IsVisible = files;
        e.Handled = true;
    }

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        DropHint.IsVisible = false;
        if (DocumentView.TakesFiles(e))
        {
            Activate();
            return;
        }
        e.Handled = true;
        var paths = e.DataTransfer.TryGetFiles()?.Select(f => f.TryGetLocalPath()).OfType<string>().ToList() ?? [];
        if (paths.Count == 0) return;
        Activate(); // dropped from Explorer: the window comes to the front with the opened file
        await _viewModel.OpenPathsAsync(paths);
    }

    /// <summary>The window built again in the language just chosen; this one then closes without asking anything.</summary>
    public MainWindow? Replacement { get; private set; }

    /// <summary>
    /// After a change of language: a new window in it takes over this window's view model (documents, tabs, unsaved
    /// changes), size and place; this one closes quietly and leaves the view model alive.
    /// </summary>
    public void Relocalize()
    {
        if (_replaced) return;
        var next = new MainWindow(_viewModel)
        {
            WindowStartupLocation = WindowStartupLocation.Manual,
            Position = Position,
            Width = Width,
            Height = Height,
            WindowState = WindowState,
        };
        next.RibbonTabs.SelectedIndex = RibbonTabs.SelectedIndex;
        _replaced = true;
        Replacement = next;
        _viewModel.PropertyChanged -= OnViewModelChanged;
        if (_observed is not null) _observed.PropertyChanged -= OnDocumentChanged;
        _observed = null;
        DataContext = null; // the document views let go of their pages before the new window shows them
        App.Adopt(next, this);
        next.Show();
        Close();
        Guide.GuideWindow.Relocalize(next);
    }

    protected override async void OnClosing(WindowClosingEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnClosing(e);
        if (_closeConfirmed || _replaced) return;
        foreach (var document in _viewModel.Documents) document.FinishTyping();
        if (_viewModel.Documents.Any(d => d.Session.IsModified))
        {
            e.Cancel = true;
            if (!await _viewModel.CanCloseWindowAsync()) return;
            _closeConfirmed = true;
            Close();
            return;
        }
        if (!_detached && WindowState is (WindowState.Normal or WindowState.Maximized))
        {
            _viewModel.Settings.Current.WindowMaximized = WindowState == WindowState.Maximized;
            if (WindowState == WindowState.Normal)
            {
                _viewModel.Settings.Current.WindowWidth = Width;
                _viewModel.Settings.Current.WindowHeight = Height;
            }
            _viewModel.Settings.Save();
        }
    }

    protected override async void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        if (_replaced) return;
        await _viewModel.DisposeAsync();
    }

    private void OnExit(object? sender, RoutedEventArgs e) => App.ExitAll();

    // ------------------------------------------------------------ IMainWindowInteractions

    public async Task<IReadOnlyList<string>> PickFilesAsync(FileKind kind, bool multiple)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = kind is FileKind.Pdf or FileKind.Readable ? Strings.OpenDialogTitle : Strings.ChooseFiles,
            AllowMultiple = multiple,
            SuggestedStartLocation = await StartFolderAsync(),
            FileTypeFilter = kind == FileKind.Readable
                ? [FileTypes.For(FileKind.Readable), FileTypes.For(FileKind.Pdf), FileTypes.For(FileKind.Epub)]
                : [FileTypes.For(kind)],
        });
        return [.. files.Select(f => f.TryGetLocalPath()).OfType<string>()];
    }

    public async Task<string?> PickSaveFileAsync(FileKind kind, string suggestedName)
    {
        var type = FileTypes.For(kind);
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            SuggestedFileName = suggestedName,
            SuggestedStartLocation = await StartFolderAsync(),
            DefaultExtension = type.Patterns?[0].TrimStart('*', '.'),
            FileTypeChoices = [type],
            ShowOverwritePrompt = true,
        });
        return file?.TryGetLocalPath();
    }

    public async Task<string?> PickFolderAsync()
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = Strings.ChooseFolder,
            SuggestedStartLocation = await StartFolderAsync(),
        });
        return folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
    }

    private async Task<IStorageFolder?> StartFolderAsync()
    {
        var folder = _viewModel.SelectedDocument is { } d ? Path.GetDirectoryName(d.FilePath) : _viewModel.Settings.Current.LastFolder;
        return folder is not null && Directory.Exists(folder) ? await StorageProvider.TryGetFolderFromPathAsync(folder) : null;
    }

    public nint WindowHandle => TryGetPlatformHandle()?.Handle ?? 0;

    public Task<bool> ShowDialogAsync(DialogViewModel dialog) => new DialogWindow(dialog).ShowDialog<bool>(this);

    public async Task<SaveChoice> AskSaveChangesAsync(string documentName) =>
        await MessageWindow.AskAsync(this, string.Format(System.Globalization.CultureInfo.CurrentCulture, Strings.AskSaveChanges, documentName),
            [(Strings.Save, SaveChoice.Save, true), (Strings.DontSave, SaveChoice.DontSave, false), (Strings.Cancel, SaveChoice.Cancel, false)],
            SaveChoice.Cancel);

    public Task ShowMessageAsync(string message) =>
        MessageWindow.AskAsync(this, message, [(Strings.Ok, true, true)], true);

    public IDisposable ShowProgress(ProgressViewModel progress)
    {
        var window = new ProgressWindow(progress);
        _ = window.ShowDialog(this);
        return new ProgressHandle(window);
    }

    private sealed class ProgressHandle(ProgressWindow window) : IDisposable
    {
        public void Dispose() => window.Finish();
    }

    public async Task<bool> WhenFreeAsync()
    {
        while (IsVisible && (OwnedWindows.Count > 0 || WindowState == WindowState.Minimized)) await Task.Delay(500);
        return IsVisible;
    }

    public Task<bool> ConfirmAsync(string message) =>
        MessageWindow.AskAsync(this, message, [(Strings.Ok, true, true), (Strings.Cancel, false, false)], false);

    /// <summary>Puts text on the clipboard, trying again for a moment while another program holds it open.</summary>
    public async Task SetClipboardTextAsync(string text)
    {
        if (Clipboard is not { } clipboard) return;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await clipboard.SetTextAsync(text);
                return;
            }
            catch (System.Runtime.InteropServices.ExternalException) when (attempt < 4)
            {
                await Task.Delay(50 * attempt);
            }
        }
    }

    public Task ShowAboutAsync() => new AboutWindow(_viewModel.Services.SourceCodeUrl).ShowDialog(this);

    public void ShowGuide(string? id) => Guide.GuideWindow.Open(this, id);

    public void ShowPresentation(DocumentViewModel document) => new PresentationWindow(document).Show(this);

    public void OpenNewWindow() => App.OpenWindow([]);

    /// <summary>
    /// The window opens a little lower and to the right of this one, at the normal size even from a maximized window,
    /// so both can be seen.
    /// </summary>
    public void ShowInNewWindow(DocumentViewModel document)
    {
        var viewModel = new MainWindowViewModel(_viewModel.Services with { StartupFiles = [] }, _viewModel.Settings, _viewModel.Log)
        {
            RenderScaling = RenderScaling, // the first pages are drawn before the window reports its own
        };
        var next = new MainWindow(viewModel) { _detached = true };
        if (WindowState == WindowState.Normal) (next.Width, next.Height) = (Width, Height);
        next.WindowState = WindowState.Normal;
        next.FitToScreen();
        var step = (int)(DetachedOffset * RenderScaling);
        var corner = WindowState == WindowState.Normal ? Position : Screens.ScreenFromWindow(this)?.WorkingArea.Position ?? Position;
        next.WindowStartupLocation = WindowStartupLocation.Manual;
        next.Position = new PixelPoint(corner.X + step, corner.Y + step);
        next.RibbonTabs.SelectedIndex = RibbonTabs.SelectedIndex;
        App.Track(next);
        viewModel.Adopt(document);
        next.Show();
        next.Activate();
    }

    public void Reveal(string path)
    {
        if (Directory.Exists(path)) _ = Launcher.LaunchDirectoryInfoAsync(new DirectoryInfo(path));
        else if (File.Exists(path)) _ = Launcher.LaunchFileInfoAsync(new FileInfo(path));
    }

    public void OpenLink(Uri address)
    {
        ArgumentNullException.ThrowIfNull(address);
        // mailto: only for the error report's own address (ErrorReport.MailTo).
        if (address.Scheme is "https" or "http" || (address.Scheme == "mailto" && address.OriginalString.StartsWith($"mailto:{ErrorReport.Address}?", StringComparison.Ordinal)))
            _ = Launcher.LaunchUriAsync(address);
    }

    /// <summary>Settings › Apps › Installed apps of Windows, the only system with a store copy.</summary>
    public void OpenInstalledApps() => _ = Launcher.LaunchUriAsync(new Uri("ms-settings:appsfeatures"));
}

internal static class FileTypes
{
    public static FilePickerFileType For(FileKind kind) => kind switch
    {
        FileKind.Image => new(Strings.ImageFiles) { Patterns = ["*.png", "*.jpg", "*.jpeg", "*.bmp", "*.tif", "*.tiff", "*.gif"], MimeTypes = ["image/*"] },
        FileKind.Combinable => new($"{Strings.PdfDocuments}, {Strings.ImageFiles}") { Patterns = ["*.pdf", .. QuickRequest.ImageExtensions.Select(e => "*" + e)], MimeTypes = ["application/pdf", "image/*"] },
        FileKind.Office => new(Strings.OfficeOrImages)
        {
            Patterns = ["*.docx", "*.pptx", "*.xlsx", "*.png", "*.jpg", "*.jpeg", "*.bmp", "*.tif", "*.tiff", "*.gif"],
        },
        FileKind.Word => new(Strings.WordFiles) { Patterns = ["*.docx"] },
        FileKind.PowerPoint => new(Strings.PowerPointFiles) { Patterns = ["*.pptx"] },
        FileKind.Excel => new(Strings.ExcelFiles) { Patterns = ["*.xlsx"] },
        FileKind.Png => new(Strings.PngFiles) { Patterns = ["*.png"], MimeTypes = ["image/png"] },
        FileKind.Json => new(Strings.JsonFiles) { Patterns = ["*.json"], MimeTypes = ["application/json"] },
        FileKind.Markdown => new(Strings.MarkdownFiles) { Patterns = ["*.md"], MimeTypes = ["text/markdown"] },
        FileKind.Text => new(Strings.TextFiles) { Patterns = ["*.txt"], MimeTypes = ["text/plain"] },
        FileKind.Epub => new(Strings.EpubFiles) { Patterns = ["*.epub"], MimeTypes = ["application/epub+zip"], AppleUniformTypeIdentifiers = ["org.idpf.epub-container"] },
        FileKind.Readable => new(Strings.ReadableFiles)
        {
            Patterns = ["*.pdf", "*.epub"],
            MimeTypes = ["application/pdf", "application/epub+zip"],
            AppleUniformTypeIdentifiers = ["com.adobe.pdf", "org.idpf.epub-container"],
        },
        _ => new(Strings.PdfDocuments) { Patterns = ["*.pdf"], MimeTypes = ["application/pdf"], AppleUniformTypeIdentifiers = ["com.adobe.pdf"] },
    };
}
