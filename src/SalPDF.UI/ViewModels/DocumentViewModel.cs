// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Collections.ObjectModel;
using System.Globalization;
using System.Runtime.InteropServices;
using Avalonia;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SalPDF.Conversion;
using SalPDF.Conversion.Text;
using SalPDF.Core.Editing;
using SalPDF.Core.Imaging;
using SalPDF.Core.Restructuring;
using SalPDF.Core.Viewing;
using SalPDF.Engine;
using SalPDF.UI.Resources;
using SalPDF.UI.Services;

namespace SalPDF.UI.ViewModels;

public enum ZoomMode
{
    Custom,
    FitWidth,
    FitPage,
}

public enum ViewerTool
{
    SelectText,
    Hand,
    EditText,

    /// <summary>Select an area to copy, cut, erase or move, as in a photo editor.</summary>
    Area,

    /// <summary>Put text boxes, pictures and shapes on a page; select, move and size them.</summary>
    Objects,
}

/// <summary>What the side panel beside the pages shows (0.28 navigation rail).</summary>
public enum SidePanel
{
    Pages,
    Search,
    Signatures,

    /// <summary>The table of contents (EPUB navigation, PDF bookmarks).</summary>
    Contents,
}

/// <summary>One page with search hits, in the search panel: its number, how many hits and the text around the first.</summary>
public sealed record SearchResultItem(int PageIndex, int HitIndex, int Count, string Snippet)
{
    public string PageText => string.Format(CultureInfo.CurrentCulture, Strings.SearchResultPage, PageIndex + 1);

    public string CountText => string.Format(CultureInfo.CurrentCulture, Strings.SearchResultCount, Count);
}

/// <summary>Asks the view to bring a page into view; <see cref="Fraction"/> is how far down the page the viewport's top goes.</summary>
public sealed record ScrollRequest(int PageIndex, double Fraction = 0, double? PageY = null)
{
    /// <summary>Stay at this offset of the page list (DIPs), whatever the pages that were replaced did to it.</summary>
    public double? Offset { get; init; }

    /// <summary>How far above the page the viewport's top goes instead (DIPs at 100 %): other pages show there, which do
    /// not change with this one's height.</summary>
    public double Above { get; init; }

    /// <summary>Scroll only when the page is not wholly on screen already.</summary>
    public bool OnlyIfHidden { get; init; }
}

/// <summary>
/// One open document (a tab): the edit session with its page list, the pages on screen, zoom, current page, text
/// selection, search and every page and file operation of SalPDF 0.28. Runs on the UI thread; slow work runs on the
/// thread pool through <see cref="EditSession"/> / <see cref="PageRenderService"/>.
/// </summary>
public sealed partial class DocumentViewModel : ObservableObject, IAsyncDisposable
{
    /// <summary>Gap between pages in the page list, in DIPs.</summary>
    public const double PageGap = 12;

    private MainWindowViewModel _owner;
    private readonly IPdfEngine _engine;
    private IPdfDocument? _measurer; // created on first watermark preview
    private (PageViewModel Page, int Anchor, int Focus)? _selection;
    private (PageViewModel Page, Point? Focus)? _selectionStart; // mouse down while the page's text is still read
    private List<(PageViewModel Page, TextRange Hit)> _hits = [];
    private int _hitIndex = -1;
    private CancellationTokenSource? _search;
    private CancellationTokenSource? _sizes;
    private Size _viewport;
    private Point _offset; // what the view is scrolled to
    private Size _fitted; // the viewport the fit zoom was computed for
    private bool _disposed;

    internal DocumentViewModel(MainWindowViewModel owner, IPdfEngine engine, EditSession session)
    {
        _owner = owner;
        _engine = engine;
        Session = session;
        Renderer = new PageRenderService(engine);
        ThumbnailWidth = owner.Settings.Current.ThumbnailWidth;
        ThumbnailsVisible = owner.Settings.Current.ThumbnailsVisible;
        ZoomMode = owner.Settings.Current.DefaultZoom switch
        {
            "page" => ZoomMode.FitPage,
            "width" => ZoomMode.FitWidth,
            var z when double.TryParse(z, NumberStyles.Float, CultureInfo.InvariantCulture, out var factor) => SetCustom(factor),
            _ => ZoomMode.FitWidth,
        };
        session.Changed += (_, _) => OnSessionChanged();
        Assistant = new AssistantViewModel(owner.Assistant, ReadForAssistantAsync, () => _owner.OpenAssistantSettingsAsync(),
            text => Ui?.SetClipboardTextAsync(text) ?? Task.CompletedTask);
        session.Changed += (_, _) => Assistant.DocumentChanged();
        SyncPages();
        _ = LoadSizesAsync();
        _ = LoadSignaturesAsync();
        _ = LoadOutlineAsync();
    }

    /// <summary>The window that shows this document.</summary>
    internal MainWindowViewModel Owner => _owner;

    /// <summary>Another window shows this document from now on: its dialogs, messages and settings are that window's.</summary>
    internal void MoveTo(MainWindowViewModel owner)
    {
        FinishTyping();
        _owner = owner;
        Assistant.MoveTo(owner.Assistant);
    }

    /// <summary>The AI assistant of this document (floating button and chat panel).</summary>
    public AssistantViewModel Assistant { get; }

    [RelayCommand]
    private Task ToggleAssistantAsync() => Assistant.ToggleCommand.ExecuteAsync(null);

    /// <summary>The document as shown, page by page in Markdown (tables, page markers), OCR for pages without text.</summary>
    private async Task<SalPDF.Assistant.DocumentContext> ReadForAssistantAsync(CancellationToken cancellationToken)
    {
        // Sending the text to a provider copies it: not for a file that forbids copying.
        if (!Session.Allows(PdfPermissions.Copy)) throw new UnauthorizedAccessException(Strings.CopyForbidden);
        var pages = Session.Pages.ToList();
        var options = new TextExtractOptions(OcrMode.Auto, OcrOptions);
        var extracted = await PdfConverter.ExtractPagesAsync(_engine, pages, options, null, cancellationToken);
        var markdown = new List<string>(extracted.Count);
        foreach (var page in extracted)
        {
            using var stream = new MemoryStream();
            using (var writer = TextExtractWriter.Create(TextExtractFormat.Markdown, stream, "SalPDF"))
            {
                writer.Begin(new TextExtractSource(FileName, extracted.Count));
                writer.WritePage(page);
                writer.End();
            }
            markdown.Add(System.Text.Encoding.UTF8.GetString(stream.ToArray()).TrimEnd());
        }
        return SalPDF.Assistant.AssistantPrompt.Document(FileName, markdown);
    }

    private ZoomMode SetCustom(double factor)
    {
        Zoom = Math.Clamp(factor, ZoomMath.Min, ZoomMath.Max);
        return ZoomMode.Custom;
    }

    public EditSession Session { get; }

    internal PageRenderService Renderer { get; }

    public ObservableCollection<PageViewModel> Pages { get; } = [];

    /// <summary>Pages picked in the thumbnail strip (for extract, delete, rotate of several pages).</summary>
    public ObservableCollection<PageViewModel> SelectedThumbnails { get; } = [];

    public string FilePath => Session.FilePath ?? "";

    public string FileName => Path.GetFileName(FilePath);

    public string Header => Session.IsModified ? FileName + " •" : FileName;

    public double RenderScaling => _owner.RenderScaling;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ZoomLabel))]
    public partial double Zoom { get; private set; } = 1;

    [ObservableProperty]
    public partial ZoomMode ZoomMode { get; private set; }

    public string ZoomLabel => string.Format(CultureInfo.CurrentCulture, "{0:0} %", Zoom * 100);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PageLabel), nameof(CurrentPage))]
    [NotifyCanExecuteChangedFor(nameof(PreviousPageCommand), nameof(NextPageCommand), nameof(MoveUpCommand), nameof(MoveDownCommand))]
    public partial int CurrentIndex { get; private set; }

    public PageViewModel? CurrentPage => CurrentIndex >= 0 && CurrentIndex < Pages.Count ? Pages[CurrentIndex] : null;

    public string PageLabel => string.Format(CultureInfo.CurrentCulture, Strings.PageOf, CurrentIndex + 1, Pages.Count);

    /// <summary>Whether the side panel (pages or search) is open.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPagesPanel), nameof(IsSearchPanel), nameof(IsSignaturesPanel), nameof(IsContentsPanel), nameof(IsContentsEmpty))]
    public partial bool ThumbnailsVisible { get; set; }

    partial void OnThumbnailsVisibleChanged(bool value)
    {
        if (_owner.Settings.Current.ThumbnailsVisible == value) return;
        _owner.Settings.Current.ThumbnailsVisible = value;
        _owner.Settings.Save();
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPagesPanel), nameof(IsSearchPanel), nameof(IsSignaturesPanel), nameof(IsContentsPanel), nameof(IsContentsEmpty))]
    public partial SidePanel Panel { get; private set; } = SidePanel.Pages;

    public bool IsPagesPanel => ThumbnailsVisible && Panel == SidePanel.Pages;

    public bool IsSearchPanel => ThumbnailsVisible && Panel == SidePanel.Search;

    public bool IsSignaturesPanel => ThumbnailsVisible && Panel == SidePanel.Signatures;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ThumbnailPaneWidth))]
    public partial double ThumbnailWidth { get; private set; }

    /// <summary>Width of the side panel: the thumbnails with their margins. Dragging its edge sizes the thumbnails.</summary>
    public double ThumbnailPaneWidth => ThumbnailWidth + PanelMargin;

    /// <summary>Side panel width around a thumbnail (padding, selection frame, scroll bar).</summary>
    public const double PanelMargin = 56;

    public const double MinimumThumbnailWidth = 64, MaximumThumbnailWidth = 400;

    /// <summary>Pages with search hits, for the search panel (empty until a search ran).</summary>
    public ObservableCollection<SearchResultItem> SearchResults { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSelectTool), nameof(IsHandTool), nameof(IsEditTool), nameof(IsAreaTool), nameof(IsObjectTool))]
    public partial ViewerTool Tool { get; set; } = ViewerTool.Hand; // a document opens with the hand tool, like 0.28

    public bool IsSelectTool { get => Tool == ViewerTool.SelectText; set => PressTool(ViewerTool.SelectText, value); }

    public bool IsHandTool { get => Tool == ViewerTool.Hand; set => PressTool(ViewerTool.Hand, value); }

    public bool IsEditTool { get => Tool == ViewerTool.EditText; set => PressTool(ViewerTool.EditText, value && CanEdit); }

    /// <summary>The hand or the select tool, whichever was used last: a click on text types in it there.</summary>
    private ViewerTool _readingTool = ViewerTool.Hand;

    /// <summary>A tool's button went down or up. The button of the tool in use, pressed again, goes back to the hand or the
    /// select tool; those two have nothing to go back to (the window keeps their buttons down).</summary>
    private void PressTool(ViewerTool tool, bool down)
    {
        if (down) Tool = tool;
        else if (Tool == tool) Tool = _readingTool;
    }

    /// <summary>From the edit tool (or another one) back to how a document opens: the hand or the select tool, where a click
    /// on text types right in it. An edit still open is kept.</summary>
    [RelayCommand]
    private void LeaveTool() => Tool = _readingTool;

    partial void OnToolChanged(ViewerTool value)
    {
        if (value is ViewerTool.Hand or ViewerTool.SelectText) _readingTool = value;
        if (value == ViewerTool.EditText)
        {
            ClearSelection();
            Status = Strings.EditHint;
        }
        else
        {
            if (Status == Strings.EditHint) Status = "";
            // What was typed is kept, as by a click elsewhere.
            if (Editor is { } open) CommitTextEdit(open);
            CancelTextEdit();
        }
        FinishTyping();
        if (value == ViewerTool.Area)
        {
            ClearSelection();
            Status = Strings.AreaHint;
        }
        else
        {
            // A piece still floating is put down, as a click elsewhere would.
            ApplyArea();
            SetArea(null);
        }
        OnObjectToolChanged(value);
    }

    /// <summary>The inline text editor while one is open (edit tool).</summary>
    [ObservableProperty]
    public partial TextEditorViewModel? Editor { get; private set; }

    /// <summary>OCR settings for scanned pages, or null when the language files are missing.</summary>
    internal OcrOptions? OcrOptions => _owner.OcrOptions;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CopyTextCommand))]
    public partial string SelectedText { get; private set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSearchText))]
    public partial string SearchText { get; set; } = "";

    /// <summary>Shows the ✕ that empties the search box.</summary>
    public bool HasSearchText => SearchText.Length > 0;

    [ObservableProperty]
    public partial string SearchStatus { get; private set; } = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand), nameof(SaveAsCommand), nameof(PrintCommand), nameof(PrintWithSystemDialogCommand))]
    public partial bool IsBusy { get; private set; }

    [ObservableProperty]
    public partial string Status { get; private set; } = "";

    [ObservableProperty]
    public partial double Progress { get; private set; }

    /// <summary>Raised when the view should scroll (page navigation, search, zoom keeping the place).</summary>
    public event EventHandler<ScrollRequest>? ScrollRequested;

    private IMainWindowInteractions? Ui => _owner.Interactions;

    internal double MeasureWatermark(string text, double fontSize) => (_measurer ??= _engine.CreateEmpty()).MeasureText(text, fontSize);

    // ---------------------------------------------------------------- page list

    private void OnSessionChanged()
    {
        DropTyping();
        CancelTextEdit(); // the page it was editing may have been replaced (undo, delete, ...)
        PastePosition = null;
        // Pages above that got taller or shorter must not carry the page being read away.
        var place = Place();
        var heights = Pages.Select(p => p.Height).ToList();
        SyncPages();
        if (!Pages.Select(p => p.Height).SequenceEqual(heights))
        {
            if (ZoomMode != ZoomMode.Custom) ApplyZoomMode(); // a turned page may be wider than the window
            _chosenAt = double.NaN;
            RequestScroll(place);
        }
        if (AreaSelection is { } area && !Pages.Contains(area.Page)) SetArea(null);
        if (ObjectSelection is { } chosen && !Pages.Contains(chosen.Page)) ObjectSelection = null;
        OnPropertyChanged(nameof(Header));
        OnPropertyChanged(nameof(FilePath));
        OnPropertyChanged(nameof(FileName));
        UndoCommand.NotifyCanExecuteChanged();
        RedoCommand.NotifyCanExecuteChanged();
        RemoveWatermarkCommand.NotifyCanExecuteChanged();
        RemovePasswordCommand.NotifyCanExecuteChanged();
        RemoveRestrictionCommand.NotifyCanExecuteChanged();
        DeleteCommand.NotifyCanExecuteChanged();
        CutPagesCommand.NotifyCanExecuteChanged();
        RotatePagesCommand.NotifyCanExecuteChanged();
        OnReadingChanged();
        _owner.OnDocumentChanged(this);
        _ = Renderer.RetainAsync(Session.Pages.Select(p => p.Source).Distinct());
    }

    /// <summary>Brings <see cref="Pages"/> in line with the session, reusing the view model of every unchanged page.</summary>
    private void SyncPages()
    {
        TurnPages();
        var existing = Pages.ToDictionary(p => p.Page);
        var fallback = Pages.Count > 0 ? Pages[0].Size : new PdfSize(595, 842);
        var wanted = Session.Pages.Select((page, i) =>
        {
            if (existing.Remove(page, out var vm)) return vm;
            var known = Pages.FirstOrDefault(p => p.Page.Source == page.Source && p.Page.SourcePageIndex == page.SourcePageIndex);
            // Saved: the same pages from the new file, at the size they were shown.
            var guess = Pages.Count == Session.Pages.Count ? Pages[i].Size : fallback;
            var size = known is null ? guess : PageGeometry.Rotate(PageGeometry.Rotate(known.Size, -known.Page.Rotation), page.Rotation);
            return new PageViewModel(this, page, i, size) { SizeKnown = known?.SizeKnown == true };
        }).ToList();

        // A page that only changed takes its place in the list: removing it first would scroll to its neighbour.
        if (Pages.Count == wanted.Count)
            for (var i = 0; i < wanted.Count; i++)
                if (existing.ContainsKey(Pages[i].Page) && !Pages.Contains(wanted[i]))
                {
                    var old = Pages[i];
                    wanted[i].Index = i;
                    if (old.Page.Id == wanted[i].Page.Id) wanted[i].TakeOver(old, _settling);
                    Pages[i] = wanted[i];
                    existing.Remove(old.Page);
                    old.ReleaseAll();
                    SelectedThumbnails.Remove(old);
                    if (_selection?.Page == old) ClearSelection();
                }
        foreach (var gone in existing.Values)
        {
            gone.ReleaseAll();
            Pages.Remove(gone);
            SelectedThumbnails.Remove(gone);
            if (_selection?.Page == gone) ClearSelection();
        }
        for (var i = 0; i < wanted.Count; i++)
        {
            var vm = wanted[i];
            vm.Index = i;
            var at = Pages.IndexOf(vm);
            if (at == i) continue;
            if (at >= 0) Pages.Move(at, i);
            else Pages.Insert(i, vm);
        }
        while (Pages.Count > wanted.Count) Pages.RemoveAt(Pages.Count - 1);
        if (_hits.Count > 0) ClearSearch();
        CurrentIndex = Math.Clamp(CurrentIndex, 0, Math.Max(0, Pages.Count - 1));
        UpdateCurrentFlags();
        OnPropertyChanged(nameof(PageLabel));
        if (Pages.Any(p => !p.SizeKnown)) _ = LoadSizesAsync();
    }

    /// <summary>Pages that were only turned keep their view model: still picked in the thumbnails, at their place in the list.</summary>
    private void TurnPages()
    {
        var wanted = Session.Pages.ToDictionary(p => p.Id);
        foreach (var vm in Pages)
        {
            if (!wanted.TryGetValue(vm.Page.Id, out var page) || page == vm.Page || vm.Page with { Rotation = page.Rotation } != page) continue;
            vm.Turn(page);
            // What was marked on it lies elsewhere now.
            if (_selection?.Page == vm) ClearSelection();
            if (AreaSelection?.Page == vm) SetArea(null);
            if (ObjectSelection?.Page == vm) ObjectSelection = null;
        }
    }

    /// <summary>Reads every page's real size in the background (pages show at the first page's size until then).</summary>
    private async Task LoadSizesAsync()
    {
        _sizes?.Cancel();
        var cts = _sizes = new CancellationTokenSource();
        try
        {
            foreach (var page in Pages.Where(p => !p.SizeKnown).ToList())
            {
                var reference = page.Page;
                var size = await Renderer.GetPageSizeAsync(reference, cts.Token);
                // Turned while its size was read.
                size = PageGeometry.Rotate(size, page.Page.Rotation - reference.Rotation);
                if (size == page.Size)
                {
                    page.SizeKnown = true;
                    continue;
                }
                var place = Place();
                page.SetSize(size);
                if (page.Index < place.PageIndex) RequestScroll(place);
            }
            if (ZoomMode != ZoomMode.Custom) ApplyZoomMode();
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or PdfEngineException)
        {
        }
    }

    internal void ReportRenderError(PageViewModel page, PdfEngineException ex)
    {
        Status = string.Format(CultureInfo.CurrentCulture, Strings.ErrorRender, ex.Message);
        _owner.Log.Warn($"Render of page {page.Number} of {ErrorReport.LogName(FileName)} failed: {ex.Message}");
    }

    // ---------------------------------------------------------------- viewport, zoom, navigation

    /// <summary>The view reports its scroll position: the current page is the one at a third of the viewport's height.</summary>
    public void OnScrolled(double offsetY, Size viewport, double offsetX = 0)
    {
        if (_scrollsPending == 0) _offset = new Point(offsetX, offsetY);
        var refit = NeedsRefit(_fitted, viewport, ZoomMode);
        _viewport = viewport;
        if (refit && ZoomMode != ZoomMode.Custom) ApplyZoomMode();
        if (_scrollsPending > 0) return;
        // A page gone to or clicked stays the current one until the view is scrolled: at the end of the document, or
        // with several pages on screen, it is not always the one the position alone would tell.
        if (_chosenAt is { } chosen)
        {
            if (double.IsNaN(chosen)) _chosenAt = offsetY;
            if (double.IsNaN(chosen) || Math.Abs(offsetY - chosen) <= 1) return;
            _chosenAt = null;
        }
        var probe = offsetY + viewport.Height * ReadingLine(offsetY, viewport.Height);
        var y = PageGap;
        for (var i = 0; i < Pages.Count; i++)
        {
            y += Pages[i].Height + PageGap;
            if (probe < y || i == Pages.Count - 1)
            {
                if (CurrentIndex != i)
                {
                    CurrentIndex = i;
                    UpdateCurrentFlags();
                }
                return;
            }
        }
    }

    /// <summary>The scroll position at which the current page was chosen (gone to, clicked); NaN until the view got there.</summary>
    private double? _chosenAt;

    /// <summary>A click on a page makes it the current one, wherever it is on screen.</summary>
    public void ChoosePage(PageViewModel page)
    {
        ArgumentNullException.ThrowIfNull(page);
        if (page.Index >= Pages.Count || Pages[page.Index] != page) return;
        PastePosition = null;
        _chosenAt = _scrollsPending > 0 ? double.NaN : _offset.Y;
        if (CurrentIndex == page.Index) return;
        CurrentIndex = page.Index;
        UpdateCurrentFlags();
    }

    /// <summary>
    /// How far down the viewport the page being read is looked for: a third, but the top edge at the document's start and
    /// the bottom edge at its end, so that the first and the last page are reached however short they are.
    /// </summary>
    private double ReadingLine(double offsetY, double viewport)
    {
        var end = PageTop(Pages.Count) - viewport;
        if (end <= 0 || viewport <= 0) return 0;
        var near = Math.Min(end, viewport);
        return Math.Clamp(offsetY / near, 0, 1) / 3 + (1 - Math.Clamp((end - offsetY) / near, 0, 1)) * 2 / 3;
    }

    /// <summary>
    /// Whether a viewport change calls for a new fit zoom. A smaller viewport always does (else the page would be cut
    /// off); a slightly larger one does not, because a scroll bar that appears or hides changes the viewport by its own
    /// width, and refitting on that would change the zoom, which shows or hides the scroll bar again, endlessly (and
    /// re-renders every page each time).
    /// </summary>
    public static bool NeedsRefit(Size fitted, Size viewport, ZoomMode mode)
    {
        const double slack = 24; // more than a scroll bar
        if (fitted == default) return true;
        bool Changed(double before, double now) => now < before - 0.5 || now > before + slack;
        return Changed(fitted.Width, viewport.Width) || (mode == ZoomMode.FitPage && Changed(fitted.Height, viewport.Height));
    }

    /// <summary>Top of a page in the page list (DIPs), for scrolling.</summary>
    public double PageTop(int index)
    {
        var y = PageGap;
        for (var i = 0; i < index && i < Pages.Count; i++) y += Pages[i].Height + PageGap;
        return y;
    }

    /// <summary>The part of a page that is on screen (page DIPs); the whole page when nothing is known of the view.</summary>
    internal Rect VisiblePart(PageViewModel page)
    {
        var whole = new Rect(0, 0, page.Width, page.Height);
        if (_viewport.Width <= 0 || _viewport.Height <= 0) return whole;
        // Pages narrower than the widest one (or than the window) are centred.
        var widest = Math.Max(Pages.Max(p => p.Width), _viewport.Width - 2 * PageGap);
        var left = PageGap + (widest - page.Width) / 2;
        var part = whole.Intersect(new Rect(_offset.X - left, _offset.Y - PageTop(Pages.IndexOf(page)), _viewport.Width, _viewport.Height));
        return part.Width < 1 || part.Height < 1 ? whole : part;
    }

    private void UpdateCurrentFlags()
    {
        for (var i = 0; i < Pages.Count; i++) Pages[i].IsCurrent = i == CurrentIndex;
    }

    /// <summary>Scroll requests the view has not finished yet: until then the page scrolled to stays the current
    /// page, whatever offsets the view reports on the way (a page list laid out again starts at the top, and a zoom
    /// fitted meanwhile would otherwise keep that top page).</summary>
    private int _scrollsPending;

    private void RequestScroll(ScrollRequest request)
    {
        if (ScrollRequested is not { } handler) return;
        _scrollsPending++;
        handler(this, request);
    }

    /// <summary>
    /// A view shows this document (its tab was picked, or it moved to another window): back to where it was read. The
    /// tabs of a window share one view, which is still at the place of the document shown before.
    /// </summary>
    public void ResumeView()
    {
        if (Pages.Count == 0) return;
        _chosenAt = double.NaN;
        RequestScroll(Place());
    }

    /// <summary>The current page and how far down it the view is, to come back to after the pages changed.</summary>
    private ScrollRequest Place()
    {
        var index = Math.Clamp(CurrentIndex, 0, Math.Max(0, Pages.Count - 1));
        // The offset is only known once the view has finished scrolling; before that the page it was going to counts.
        var seen = index < Pages.Count && _scrollsPending == 0 && _viewport.Width > 0 && Pages[index].Height > 0;
        if (!seen) return new ScrollRequest(index);
        var down = _offset.Y + PageGap / 2 - PageTop(index);
        return down >= 0 ? new ScrollRequest(index, down / Pages[index].Height) : new ScrollRequest(index) { Above = -down / Zoom };
    }

    /// <summary>The view finished (or gave up) a scroll it was asked for.</summary>
    public void OnScrollSettled()
    {
        if (_scrollsPending > 0) _scrollsPending--;
    }

    public void GoToPage(int index, double fraction = 0)
    {
        if (Pages.Count == 0) return;
        CurrentIndex = Math.Clamp(index, 0, Pages.Count - 1);
        UpdateCurrentFlags();
        _chosenAt = double.NaN;
        RequestScroll(new ScrollRequest(CurrentIndex, fraction));
    }

    /// <summary>Page number typed in the toolbar box.</summary>
    public void GoToPageNumber(string text)
    {
        if (int.TryParse(text, NumberStyles.Integer, CultureInfo.CurrentCulture, out var number)) GoToPage(number - 1);
        else OnPropertyChanged(nameof(PageLabel));
    }

    private bool CanGoPrevious() => CurrentIndex > 0;

    [RelayCommand(CanExecute = nameof(CanGoPrevious))]
    private void PreviousPage() => GoToPage(CurrentIndex - 1);

    private bool CanGoNext() => CurrentIndex < Pages.Count - 1;

    [RelayCommand(CanExecute = nameof(CanGoNext))]
    private void NextPage() => GoToPage(CurrentIndex + 1);

    [RelayCommand]
    private void FirstPage() => GoToPage(0);

    [RelayCommand]
    private void LastPage() => GoToPage(Pages.Count - 1);

    [RelayCommand]
    private void ZoomIn() => SetZoom(ZoomMath.ZoomIn(Zoom), ZoomMode.Custom);

    [RelayCommand]
    private void ZoomOut() => SetZoom(ZoomMath.ZoomOut(Zoom), ZoomMode.Custom);

    [RelayCommand]
    private void ActualSize() => SetZoom(1, ZoomMode.Custom);

    [RelayCommand]
    private void FitWidth()
    {
        ZoomMode = ZoomMode.FitWidth;
        ApplyZoomMode();
    }

    [RelayCommand]
    private void FitPage()
    {
        ZoomMode = ZoomMode.FitPage;
        ApplyZoomMode();
    }

    /// <summary>Ctrl+wheel: one zoom step per notch.</summary>
    public void ZoomByWheel(double delta) => SetZoom(delta > 0 ? ZoomMath.ZoomIn(Zoom) : ZoomMath.ZoomOut(Zoom), ZoomMode.Custom);

    private void ApplyZoomMode()
    {
        if (Pages.Count == 0 || _viewport.Width <= 0) return;
        _fitted = _viewport;
        const double scrollbar = 18;
        var widest = Pages.Max(p => p.Size.Width) * 96 / 72;
        var fitWidth = (_viewport.Width - 2 * PageGap - scrollbar) / widest;
        var zoom = ZoomMode switch
        {
            // Like the width, for the largest page: every page fits, and turning one does not change the zoom of the page after it.
            ZoomMode.FitPage => Math.Min(fitWidth, (_viewport.Height - 2 * PageGap) / (Pages.Max(p => p.Size.Height) * 96 / 72)),
            _ => fitWidth,
        };
        SetZoom(zoom, ZoomMode);
    }

    internal void SetZoom(double zoom, ZoomMode mode)
    {
        zoom = Math.Clamp(zoom, ZoomMath.Min, ZoomMath.Max);
        ZoomMode = mode;
        if (Math.Abs(zoom - Zoom) < 1e-4) return;
        var index = CurrentIndex;
        Zoom = zoom;
        foreach (var page in Pages) page.UpdateLayout();
        _chosenAt = double.NaN;
        RequestScroll(new ScrollRequest(index));
    }

    [RelayCommand]
    private void ToggleThumbnails() => ThumbnailsVisible = !ThumbnailsVisible;

    // The tools of the Home tab, for their keyboard shortcuts.
    [RelayCommand]
    private void UseSelectTool() => Tool = ViewerTool.SelectText;

    [RelayCommand]
    private void UseHandTool() => Tool = ViewerTool.Hand;

    /// <summary>Ctrl+E: the edit tool, and with it in use, back again.</summary>
    [RelayCommand(CanExecute = nameof(CanEdit))]
    private void UseEditTool() => Tool = Tool == ViewerTool.EditText ? _readingTool : ViewerTool.EditText;

    /// <summary>A button of the navigation rail: opens its panel, or closes the panel when it already shows.</summary>
    [RelayCommand]
    private void ShowPanel(string? which)
    {
        var panel = Enum.TryParse<SidePanel>(which, out var named) ? named : SidePanel.Pages;
        if (ThumbnailsVisible && Panel == panel)
        {
            ThumbnailsVisible = false;
            return;
        }
        Panel = panel;
        ThumbnailsVisible = true;
    }

    [RelayCommand]
    private void ClosePanel() => ThumbnailsVisible = false;

    [RelayCommand]
    private void LargerThumbnails() => SetThumbnailWidth(ThumbnailWidth + 40);

    [RelayCommand]
    private void SmallerThumbnails() => SetThumbnailWidth(ThumbnailWidth - 40);

    /// <summary>The side panel's edge was dragged to <paramref name="width"/> DIPs: the thumbnails follow.</summary>
    public void SetPanelWidth(double width) => SetThumbnailWidth(width - PanelMargin);

    private void SetThumbnailWidth(double width)
    {
        width = Math.Round(Math.Clamp(width, MinimumThumbnailWidth, MaximumThumbnailWidth));
        if (Math.Abs(width - ThumbnailWidth) < 0.5) return;
        ThumbnailWidth = width;
        _owner.Settings.Current.ThumbnailWidth = ThumbnailWidth;
        _owner.Settings.Save();
        // The thumbnails on screen render again at the new size (dropping them alone left the panel blank).
        foreach (var page in Pages) page.RefreshThumbnail();
    }

    // ---------------------------------------------------------------- text selection

    /// <summary>
    /// Mouse down on a page with the select tool (point in page DIPs). A click on text selects the word; a click beside
    /// the text clears the selection, and a drag from there selects from the nearest character.
    /// </summary>
    public async Task BeginSelectionAsync(PageViewModel page, Point dip)
    {
        // The page's text may still be read while the mouse already moves: the drag is kept and applied once it is.
        _selectionStart = (page, null);
        var text = await TextOfAsync(page);
        var pending = _selectionStart is { } start && start.Page == page ? start.Focus : null;
        _selectionStart = null;
        if (text is null) return;
        ClearSelection();
        var (x, y) = (dip.X / page.PointsToDip, dip.Y / page.PointsToDip);
        var index = text.HitTest(x, y);
        if (index < 0) return;
        _selection = (page, index, index);
        if (pending is { } focus)
        {
            ExtendSelection(page, focus);
            return;
        }
        if (!text.IsOnText(x, y)) return;
        var word = text.Word(index);
        if (word.End >= word.Start) SetSelection(page, word);
    }

    public void ExtendSelection(PageViewModel page, Point dip)
    {
        if (_selectionStart is { } start && start.Page == page)
        {
            _selectionStart = start with { Focus = dip };
            return;
        }
        if (_selection is not { } s || s.Page != page || page.Text is not { } text) return;
        var focus = text.HitTest(dip.X / page.PointsToDip, dip.Y / page.PointsToDip);
        if (focus < 0) return;
        _selection = s with { Focus = focus };
        SetSelection(page, text.Range(s.Anchor, focus));
    }

    /// <summary>Ctrl+A: all text of the current page.</summary>
    [RelayCommand]
    private async Task SelectAllAsync()
    {
        if (CurrentPage is not { } page) return;
        var text = await TextOfAsync(page);
        if (text is null || text.Length == 0) return;
        ClearSelection();
        _selection = (page, 0, text.Length - 1);
        SetSelection(page, text.Range(0, text.Length - 1));
    }

    private void SetSelection(PageViewModel page, TextRange range)
    {
        SelectedText = range.Text;
        page.SelectionRects = [.. range.Rects.Select(r => ToDip(r, page))];
    }

    public void ClearSelection()
    {
        if (_selection is { } s) s.Page.SelectionRects = [];
        _selection = null;
        SelectedText = "";
    }

    private bool HasSelection() => SelectedText.Length > 0;

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private async Task CopyTextAsync()
    {
        if (Ui is not { } ui || SelectedText.Length == 0 || !await PermittedAsync(PdfPermissions.Copy)) return;
        var text = SelectedText;
        try
        {
            await ui.SetClipboardTextAsync(text);
            Status = string.Format(CultureInfo.CurrentCulture, Strings.StatusTextCopied, text.Length);
        }
        catch (ExternalException)
        {
            Status = Strings.CopyFailed;
        }
    }

    private async Task<PageText?> TextOfAsync(PageViewModel page)
    {
        if (page.Text is { } cached) return cached;
        try
        {
            page.Text = new PageText(await Renderer.GetTextAsync(page.Page));
            return page.Text;
        }
        catch (Exception ex) when (ex is ObjectDisposedException or PdfEngineException or OperationCanceledException)
        {
            return null;
        }
    }

    private static Rect ToDip(PdfRect r, PageViewModel page)
    {
        var k = page.PointsToDip;
        return new Rect(r.X * k, r.Y * k, r.Width * k, r.Height * k);
    }

    internal void RefreshOverlays(PageViewModel page)
    {
        if (_selection is { } s && s.Page == page && page.Text is { } text) SetSelection(page, text.Range(s.Anchor, s.Focus));
        page.SearchRects = [.. _hits.Where(h => h.Page == page).SelectMany(h => h.Hit.Rects).Select(r => ToDip(r, page))];
        page.CurrentSearchRects = _hitIndex >= 0 && _hitIndex < _hits.Count && _hits[_hitIndex].Page == page
            ? [.. _hits[_hitIndex].Hit.Rects.Select(r => ToDip(r, page))]
            : [];
    }

    // ---------------------------------------------------------------- text editing (see DocumentViewModel.EditText.cs)

    /// <summary>Finish in the editor: records the edit in the session (undoable), unless nothing changed.</summary>
    internal void CommitTextEdit(TextEditorViewModel editor)
    {
        if (Editor != editor) return;
        var edit = editor.Build();
        CancelTextEdit();
        if (editor.Replace is null && edit == editor.Start) return;
        var index = Pages.IndexOf(editor.Page);
        if (index < 0) return;
        try
        {
            Session.ApplyTextEdit(index, edit, editor.Replace);
            Status = edit.IsScan ? Strings.StatusScanEdited : Strings.StatusTextEdited;
        }
        catch (InvalidOperationException)
        {
            Status = Strings.EditRotatedPage;
        }
    }

    public void CancelTextEdit()
    {
        EndTextBlock();
        if (Editor is not { } editor) return;
        editor.Page.Editor = null;
        Editor = null;
    }

    // ---------------------------------------------------------------- search

    partial void OnSearchTextChanged(string value)
    {
        if (_hits.Count > 0 || SearchStatus.Length > 0) ClearSearch();
    }

    [RelayCommand]
    private Task FindNextAsync() => FindAsync(+1);

    [RelayCommand]
    private Task FindPreviousAsync() => FindAsync(-1);

    private async Task FindAsync(int direction)
    {
        if (SearchText.Trim().Length == 0) return;
        if (_hits.Count == 0 && !await SearchAllAsync()) return;
        if (_hits.Count == 0) return;
        _hitIndex = _hitIndex < 0
            ? (direction > 0 ? Math.Max(0, _hits.FindIndex(h => h.Page.Index >= CurrentIndex)) : _hits.Count - 1)
            : (_hitIndex + direction + _hits.Count) % _hits.Count;
        foreach (var page in _hits.Select(h => h.Page).Distinct()) RefreshOverlays(page);
        var (hitPage, hit) = _hits[_hitIndex];
        SearchStatus = string.Format(CultureInfo.CurrentCulture, Strings.SearchHitOf, _hitIndex + 1, _hits.Count);
        CurrentIndex = hitPage.Index;
        UpdateCurrentFlags();
        RequestScroll(new ScrollRequest(hitPage.Index, 0, hit.Rects[0].Y * hitPage.PointsToDip));
    }

    /// <summary>Reads every page's text (cached per page) and collects the hits; false when cancelled.</summary>
    private async Task<bool> SearchAllAsync()
    {
        _search?.Cancel();
        var cts = _search = new CancellationTokenSource();
        var query = SearchText;
        var hits = new List<(PageViewModel, TextRange)>();
        SearchStatus = Strings.Searching;
        foreach (var page in Pages.ToList())
        {
            if (cts.IsCancellationRequested) return false;
            var text = await TextOfAsync(page);
            if (text is null) continue;
            hits.AddRange(text.Find(query).Select(h => (page, h)));
        }
        if (cts.IsCancellationRequested || query != SearchText) return false;
        _hits = hits;
        _hitIndex = -1;
        SearchResults.Clear();
        var first = 0;
        foreach (var group in hits.GroupBy(h => h.Item1))
        {
            SearchResults.Add(new SearchResultItem(group.Key.Index, first, group.Count(), Snippet(group.Key, group.First().Item2)));
            first += group.Count();
        }
        SearchStatus = hits.Count == 0 ? Strings.SearchNoHits : string.Format(CultureInfo.CurrentCulture, Strings.SearchHits, hits.Count, SearchResults.Count);
        return true;
    }

    /// <summary>The hit with some words around it, on one line.</summary>
    private static string Snippet(PageViewModel page, TextRange hit)
    {
        if (page.Text is not { } text) return hit.Text;
        var around = text.Range(Math.Max(0, hit.Start - 40), Math.Min(text.Length - 1, hit.End + 60)).Text;
        return string.Join(' ', around.Split((char[])['\n', '\r', ' ', '\t'], StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>A result in the search panel was picked: show its first hit.</summary>
    public void ShowSearchResult(SearchResultItem result)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (result.HitIndex >= _hits.Count) return;
        _hitIndex = result.HitIndex - 1;
        _ = FindAsync(+1);
    }

    /// <summary>Search panel: the search runs at once and lists every page with hits.</summary>
    [RelayCommand]
    private async Task SearchAsync()
    {
        if (SearchText.Trim().Length == 0) return;
        ClearSearch();
        if (await SearchAllAsync() && _hits.Count > 0) await FindAsync(+1);
    }

    /// <summary>The ✕ in a search box: empties it and removes the hits and the result list.</summary>
    [RelayCommand]
    private void ClearSearchText()
    {
        SearchText = "";
        ClearSearch();
    }

    [RelayCommand]
    private void ClearSearch()
    {
        _search?.Cancel();
        var pages = _hits.Select(h => h.Page).Distinct().ToList();
        _hits = [];
        _hitIndex = -1;
        SearchResults.Clear();
        SearchStatus = "";
        foreach (var page in pages) RefreshOverlays(page);
    }

    // ---------------------------------------------------------------- page operations

    /// <summary>
    /// The pages an operation applies to: the thumbnails picked when there are several and the current page is one of
    /// them, otherwise the current page (after moving on in the document, pages picked before are not meant).
    /// </summary>
    private IReadOnlyList<int> TargetIndices() =>
        SelectedThumbnails.Count > 1 && CurrentPage is { } shown && SelectedThumbnails.Contains(shown) ? [.. SelectedThumbnails.Select(p => p.Index).Order()] : CurrentPage is null ? [] : [CurrentIndex];

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private void RotateLeft() => Rotate(clockwise: false);

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private void RotateRight() => Rotate(clockwise: true);

    private void Rotate(bool clockwise) => Rotate(TargetIndices(), clockwise ? 90 : -90);

    private void Rotate(IReadOnlyList<int> indices, int degrees)
    {
        if (indices.Count == 0) return;
        var current = CurrentIndex;
        Session.Rotate(indices, degrees);
        _chosenAt = double.NaN; // the page turned stays the current one, also when the pages below move up
        RequestScroll(new ScrollRequest(current) { OnlyIfHidden = true });
        Status = indices.Count == 1
            ? string.Format(CultureInfo.CurrentCulture, Strings.StatusRotatedPage, indices[0] + 1)
            : string.Format(CultureInfo.CurrentCulture, Strings.StatusRotatedPages, indices.Count);
    }

    private bool CanRotatePages() => CanEdit && Pages.Count > 1;

    /// <summary>Turns all pages, or the ones asked for, in one step.</summary>
    [RelayCommand(CanExecute = nameof(CanRotatePages))]
    private async Task RotatePagesAsync()
    {
        if (Ui is not { } ui) return;
        var picked = TargetIndices();
        var dialog = new RotatePagesDialogViewModel(Pages.Count, CurrentIndex, picked);
        if (await ui.ShowDialogAsync(dialog)) Rotate(dialog.Pages.Indices(), dialog.Direction.Value);
    }

    private bool CanDelete() => CanEdit && Pages.Count > 1;

    [RelayCommand(CanExecute = nameof(CanDelete))]
    private async Task DeleteAsync()
    {
        var targets = TargetIndices();
        if (targets.Count == 0) return;
        if (targets.Count >= Pages.Count)
        {
            if (Ui is { } ui) await ui.ShowMessageAsync(Strings.CannotDeleteAll);
            return;
        }
        if (targets.Count > 1 && Ui is { } confirm &&
            !await confirm.ConfirmAsync(string.Format(CultureInfo.CurrentCulture, Strings.ConfirmDeletePages, targets.Count)))
            return;
        Session.Delete(targets);
        GoToPage(Math.Min(targets[0], Pages.Count - 1));
    }

    private bool CanMoveUp() => CanEdit && CurrentIndex > 0;

    [RelayCommand(CanExecute = nameof(CanMoveUp))]
    private void MoveUp()
    {
        var index = CurrentIndex;
        if (Session.Move(index, -1)) GoToPage(index - 1);
    }

    private bool CanMoveDown() => CanEdit && CurrentIndex < Pages.Count - 1;

    [RelayCommand(CanExecute = nameof(CanMoveDown))]
    private void MoveDown()
    {
        var index = CurrentIndex;
        if (Session.Move(index, 1)) GoToPage(index + 1);
    }

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private void Duplicate()
    {
        var index = CurrentIndex;
        Session.Duplicate(index);
        GoToPage(index + 1);
    }

    private bool CanUndo() => CanEdit && Session.CanUndo;

    [RelayCommand(CanExecute = nameof(CanUndo))]
    private void Undo()
    {
        FinishTyping();
        Session.Undo();
    }

    private bool CanRedo() => CanEdit && Session.CanRedo;

    [RelayCommand(CanExecute = nameof(CanRedo))]
    private void Redo()
    {
        FinishTyping();
        Session.Redo();
    }

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private async Task InsertAsync()
    {
        if (Ui is not { } ui) return;
        var dialog = new InsertDialogViewModel(() => _owner.PickPdfsAsync(ui, multiple: false));
        if (!await ui.ShowDialogAsync(dialog) || dialog.FilePath is not { } path) return;
        var position = dialog.Position switch
        {
            InsertPosition.Before => CurrentIndex,
            InsertPosition.After => CurrentIndex + 1,
            _ => Pages.Count,
        };
        await RunAsync(Strings.StatusInserting, async (_, token) =>
        {
            var password = await _owner.WithPasswordAsync(path, pw => Session.InsertAsync(path, position, pw, token));
            if (password.Cancelled) return;
            GoToPage(position);
            Status = string.Format(CultureInfo.CurrentCulture, Strings.StatusInserted, password.Result, Path.GetFileName(path));
        });
    }

    [RelayCommand(CanExecute = nameof(MayWritePdf))]
    private async Task ExtractAsync()
    {
        if (Ui is not { } ui || !await PermittedAsync(PdfPermissions.Copy)) return;
        var dialog = new ExtractDialogViewModel(Pages.Count, CurrentIndex, [.. SelectedThumbnails.Select(p => p.Index).Order()]);
        if (!await ui.ShowDialogAsync(dialog)) return;
        var indices = dialog.Pages.Indices();
        var destination = await ui.PickSaveFileAsync(FileKind.Pdf, Path.GetFileNameWithoutExtension(FilePath) + "-" + Strings.ExtractSuffix + ".pdf");
        if (destination is null) return;
        await RunAsync(Strings.StatusExtracting, async (progress, token) =>
        {
            await PdfComposer.ExtractAsync(_engine, Session.Pages, indices, destination, progress, token);
            Status = string.Format(CultureInfo.CurrentCulture, Strings.StatusExtracted, indices.Count, Path.GetFileName(destination));
        });
    }

    [RelayCommand(CanExecute = nameof(MayWritePdf))]
    private async Task SplitAsync()
    {
        if (Ui is not { } ui || !await PermittedAsync(PdfPermissions.Copy)) return;
        var dialog = new SplitDialogViewModel(Pages.Count);
        if (!await ui.ShowDialogAsync(dialog)) return;
        var folder = await ui.PickFolderAsync();
        if (folder is null) return;
        var baseName = Path.GetFileNameWithoutExtension(FilePath);
        await RunAsync(Strings.StatusSplitting, async (progress, token) =>
        {
            var files = dialog.EveryPage
                ? await PdfComposer.SplitEveryPageAsync(_engine, Session.Pages, folder, baseName, progress, token)
                : await PdfComposer.SplitByRangesAsync(_engine, Session.Pages, dialog.RangesText, folder, baseName, progress, token);
            Status = string.Format(CultureInfo.CurrentCulture, Strings.StatusSplit, files.Count, folder);
            ui.Reveal(folder);
        });
    }

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private async Task CompressAsync()
    {
        if (Ui is not { } ui) return;
        var before = File.Exists(FilePath) ? new FileInfo(FilePath).Length : 0;
        var dialog = new CompressDialogViewModel(before);
        if (!await ui.ShowDialogAsync(dialog)) return;
        var options = dialog.Build();
        var destination = await ui.PickSaveFileAsync(FileKind.Pdf,
            Path.GetFileNameWithoutExtension(FilePath) + "-" + Strings.CompressSuffix + ".pdf");
        if (destination is null) return;
        await RunAsync(Strings.StatusCompressing, async (progress, token) =>
        {
            await PageClipboard.BeforeOverwriteAsync(_engine, destination, token);
            await Session.SaveCompressedAsync(destination, options, progress, token);
            var after = new FileInfo(destination).Length;
            var name = Path.GetFileName(destination);
            Status = before > 0 && after < before
                ? string.Format(CultureInfo.CurrentCulture, Strings.StatusCompressed, name,
                    CompressDialogViewModel.FormatBytes(before), CompressDialogViewModel.FormatBytes(after), 100.0 * (before - after) / before)
                : string.Format(CultureInfo.CurrentCulture, Strings.StatusCompressedNoGain, name, CompressDialogViewModel.FormatBytes(after));
        }, window: true);
    }

    /// <summary>
    /// Enhance scan: a new PDF with the chosen pages cleaned up (white paper, no specks, sharper and straighter text),
    /// which reads better and gives OCR much better input. The open document is not changed.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanEdit))]
    private async Task EnhanceScanAsync()
    {
        if (Ui is not { } ui || IsBusy) return;
        var previewIndex = CurrentIndex;
        var previewPage = Session.Pages[previewIndex];
        using var dialog = new EnhanceScanDialogViewModel(Pages.Count, CurrentIndex, [.. SelectedThumbnails.Select(p => p.Index).Order()],
            previewIndex, token => Task.Run(() =>
            {
                using var document = _engine.Open(previewPage.Source);
                return document.Render(previewPage.SourcePageIndex, EnhanceScanDialogViewModel.PreviewDpi, token);
            }, token));
        var accepted = await ui.ShowDialogAsync(dialog);
        dialog.Dispose();
        if (!accepted) return;
        var indices = dialog.Pages.Indices().ToList();
        var options = dialog.Build();
        var destination = await ui.PickSaveFileAsync(FileKind.Pdf,
            Path.GetFileNameWithoutExtension(FilePath) + "-" + Strings.EnhanceScanSuffix + ".pdf");
        if (destination is null) return;
        var pages = Session.Pages.ToList();
        var done = false;
        await RunAsync(Strings.StatusEnhancingScan, async (progress, token) =>
        {
            await ScanEnhancer.EnhanceAsync(_engine, pages, indices, options, destination, progress, token);
            Status = string.Format(CultureInfo.CurrentCulture, Strings.StatusEnhancedScan, indices.Count, Path.GetFileName(destination));
            _owner.Log.Info($"Enhanced {indices.Count} scanned page(s) of {ErrorReport.LogName(FileName)} ({options.ColorMode}, {options.Dpi} dpi).");
            done = true;
        }, window: true, detail: $"{FileName} → {Path.GetFileName(destination)}");
        if (done && dialog.OpenWhenDone) await _owner.OpenPathAsync(destination);
    }

    /// <summary>
    /// Rebuild scan: a new PDF in which the chosen scanned pages are native ones (real text, lines and pictures set where
    /// the scan has them), easy to edit and convert. The open document is not changed.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanEdit))]
    private async Task RestructureScanAsync()
    {
        if (Ui is not { } ui || IsBusy) return;
        if (OcrOptions is not { } ocr)
        {
            Status = Strings.RestructureOcrUnavailable;
            await ui.ShowMessageAsync(Status);
            return;
        }
        var pages = Session.Pages.ToList();
        using var dialog = new RestructureScanDialogViewModel(pages.Count, CurrentIndex, [.. SelectedThumbnails.Select(p => p.Index).Order()],
            (page, pictures, token) => ScanRestructurer.PreviewAsync(_engine, pages[page], new ScanRestructureOptions(ocr, pictures),
                RestructureScanDialogViewModel.PreviewDpi, token));
        var accepted = await ui.ShowDialogAsync(dialog);
        dialog.Dispose();
        if (!accepted) return;
        var indices = dialog.Pages.Indices().ToList();
        var options = new ScanRestructureOptions(ocr, dialog.KeepPictures, dialog.OnlyChosenPages);
        var destination = await ui.PickSaveFileAsync(FileKind.Pdf,
            Path.GetFileNameWithoutExtension(FilePath) + "-" + Strings.RestructureScanSuffix + ".pdf");
        if (destination is null) return;
        var done = false;
        await RunAsync(Strings.StatusRestructuring, async (progress, token) =>
        {
            var result = await ScanRestructurer.RestructureAsync(_engine, pages, indices, options, destination, progress, token);
            Status = string.Format(CultureInfo.CurrentCulture, result.Unchanged == 0 ? Strings.StatusRestructured : Strings.StatusRestructuredSome,
                result.Rebuilt, Path.GetFileName(destination), result.Unchanged);
            _owner.Log.Info($"Rebuilt {result.Rebuilt} scanned page(s) of {ErrorReport.LogName(FileName)}; {result.Unchanged} left as they were.");
            done = true;
        }, window: true, detail: $"{FileName} → {Path.GetFileName(destination)}");
        if (done && dialog.OpenWhenDone) await _owner.OpenPathAsync(destination);
    }

    // ---------------------------------------------------------------- convert

    [RelayCommand]
    private Task ConvertToWordAsync() => ConvertAsync(ConvertTarget.Word);

    [RelayCommand]
    private Task ConvertToPowerPointAsync() => ConvertAsync(ConvertTarget.PowerPoint);

    [RelayCommand]
    private Task ConvertToExcelAsync() => ConvertAsync(ConvertTarget.Excel);

    [RelayCommand]
    private Task ConvertToImagesAsync() => ConvertAsync(ConvertTarget.Png);

    /// <summary>Converts the chosen pages as they are shown (edits included, unsaved or not).</summary>
    private async Task ConvertAsync(ConvertTarget target)
    {
        if (Ui is not { } ui || IsBusy || !await PermittedAsync(PdfPermissions.Copy)) return;
        var dialog = new ConvertDialogViewModel(target, Pages.Count, CurrentIndex, [.. SelectedThumbnails.Select(p => p.Index).Order()]);
        if (!await ui.ShowDialogAsync(dialog)) return;
        var pages = dialog.Pages.Indices().Select(i => Session.Pages[i]).ToList();
        var baseName = Path.GetFileNameWithoutExtension(FilePath);
        if (target == ConvertTarget.Png)
        {
            var folder = await ui.PickFolderAsync();
            if (folder is null) return;
            await RunAsync(Strings.StatusConverting, async (progress, token) =>
            {
                var files = await PdfConverter.ConvertToImagesAsync(_engine, pages, folder, baseName, progress, token);
                Status = string.Format(CultureInfo.CurrentCulture, Strings.StatusConvertedImages, files.Count, folder);
                if (dialog.OpenWhenDone) ui.Reveal(folder);
            }, window: true, detail: $"{FileName} → {folder}");
            return;
        }
        var (format, kind, extension) = target switch
        {
            ConvertTarget.Word => (OfficeFormat.Word, FileKind.Word, ".docx"),
            ConvertTarget.PowerPoint => (OfficeFormat.PowerPoint, FileKind.PowerPoint, ".pptx"),
            _ => (OfficeFormat.Excel, FileKind.Excel, ".xlsx"),
        };
        var destination = await ui.PickSaveFileAsync(kind, baseName + extension);
        if (destination is null) return;
        await RunAsync(Strings.StatusConverting, async (progress, token) =>
        {
            await PdfConverter.ConvertAsync(_engine, pages, format, destination, dialog.ExcelLayout.Value, OcrOptions, progress,
                wordLayout: dialog.WordLayout.Value, cancellationToken: token);
            Status = string.Format(CultureInfo.CurrentCulture, Strings.StatusConverted, Path.GetFileName(destination));
            _owner.Log.Info($"Converted {pages.Count} page(s) of {ErrorReport.LogName(FileName)} to {format}.");
            if (dialog.OpenWhenDone) ui.Reveal(destination);
        }, window: true, detail: $"{FileName} → {Path.GetFileName(destination)}");
    }

    private bool CanMakeEpub() => !IsBook && _owner.CanConvertEbooks;

    /// <summary>The chosen pages as they are shown as an e-book (EPUB), which can open here when it is done.</summary>
    [RelayCommand(CanExecute = nameof(CanMakeEpub))]
    private async Task ConvertToEpubAsync()
    {
        if (Ui is not { } ui || IsBusy || !await PermittedAsync(PdfPermissions.Copy)) return;
        var (title, author) = await BookNameAsync();
        var dialog = new PdfToEpubDialogViewModel(Pages.Count, CurrentIndex, [.. SelectedThumbnails.Select(p => p.Index).Order()], title, author);
        if (!await ui.ShowDialogAsync(dialog)) return;
        var pages = dialog.Pages.Indices().Select(i => Session.Pages[i]).ToList();
        var destination = await ui.PickSaveFileAsync(FileKind.Epub, Path.GetFileNameWithoutExtension(FilePath) + ".epub");
        if (destination is null) return;
        Conversion.Epub.EpubSummary? made = null;
        await RunAsync(Strings.StatusMakingEpub, async (progress, token) =>
        {
            made = await PdfConverter.ConvertToEpubAsync(_engine, pages, destination, dialog.Options, OcrOptions, progress, token);
            Status = string.Format(CultureInfo.CurrentCulture, Strings.StatusEpubMade, Path.GetFileName(destination), made.Chapters);
            _owner.Log.Info($"Made an e-book of {made.Pages} page(s) of {ErrorReport.LogName(FileName)}; {made.OcrPages} read with OCR.");
        }, window: true, detail: $"{FileName} → {Path.GetFileName(destination)}");
        if (made is null) return;
        if (dialog.OpenWhenDone) await _owner.OpenPathAsync(destination);
        if (made.OcrPages > 0) await ui.ShowMessageAsync(string.Format(CultureInfo.CurrentCulture, Strings.EpubOcrWarning, made.OcrPages));
    }

    /// <summary>The title and author the PDF gives itself. Many programs put a file name there; the name of the file is
    /// better then.</summary>
    private async Task<(string Title, string? Author)> BookNameAsync()
    {
        var name = Path.GetFileNameWithoutExtension(FilePath);
        var source = Session.Pages.Count > 0 ? Session.Pages[0].Source : null;
        if (source is null) return (name, null);
        try
        {
            var (title, author) = await Task.Run(() =>
            {
                using var document = _engine.Open(source);
                return (document.GetMetadata("Title")?.Trim(), document.GetMetadata("Author")?.Trim());
            });
            var usable = title is { Length: > 2 } && !title.Contains("untitled", StringComparison.OrdinalIgnoreCase) &&
                !title.StartsWith("Microsoft ", StringComparison.OrdinalIgnoreCase) && Path.GetExtension(title) is not { Length: >= 3 and <= 5 };
            return (usable ? title! : name, string.IsNullOrEmpty(author) ? null : author);
        }
        catch (Exception ex) when (ex is IOException or PdfEngineException or NotSupportedException)
        {
            return (name, null);
        }
    }

    /// <summary>"Extract text" of the chosen pages as they are shown, for AI tools and automation.</summary>
    [RelayCommand]
    private async Task ExtractTextAsync()
    {
        if (Ui is not { } ui || IsBusy || !await PermittedAsync(PdfPermissions.Copy)) return;
        var dialog = new ExtractTextDialogViewModel(Pages.Count, CurrentIndex, [.. SelectedThumbnails.Select(p => p.Index).Order()], OcrOptions is not null);
        if (!await ui.ShowDialogAsync(dialog)) return;
        var pages = dialog.Pages.Indices().Select(i => Session.Pages[i]).ToList();
        var format = dialog.Format;
        var kind = format switch
        {
            TextExtractFormat.Json => FileKind.Json,
            TextExtractFormat.Markdown => FileKind.Markdown,
            _ => FileKind.Text,
        };
        var destination = await ui.PickSaveFileAsync(kind, Path.GetFileNameWithoutExtension(FilePath) + TextExtractWriter.Extension(format));
        if (destination is null) return;
        var options = new TextExtractOptions(dialog.Ocr.Value, OcrOptions);
        await RunAsync(Strings.StatusExtractingText, async (progress, token) =>
        {
            var sha = File.Exists(FilePath) ? await PdfConverter.Sha256Async(FilePath, token) : null;
            var summary = await PdfConverter.ExtractTextAsync(_engine, pages, destination, format, options,
                new TextExtractSource(FileName, pages.Count, sha), progress, token);
            Status = string.Format(CultureInfo.CurrentCulture, Strings.StatusExtractedText, Path.GetFileName(destination),
                summary.Pages, summary.OcrPages, summary.Tables, summary.KeyValues);
            _owner.Log.Info($"Extracted the text of {pages.Count} page(s) of {ErrorReport.LogName(FileName)} as {format}.");
            if (dialog.OpenWhenDone) ui.Reveal(destination);
        }, window: true, detail: $"{FileName} → {Path.GetFileName(destination)}");
    }

    // ---------------------------------------------------------------- protect

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private async Task WatermarkAsync()
    {
        if (Ui is not { } ui) return;
        var dialog = new WatermarkDialogViewModel(Pages.Count, CurrentIndex);
        if (!await ui.ShowDialogAsync(dialog)) return;
        Session.ApplyWatermark(dialog.Pages.Indices(), dialog.Build());
        Status = Strings.StatusWatermarkPending;
    }

    private bool CanRemoveWatermark() => CanEdit && Session.HasWatermark;

    [RelayCommand(CanExecute = nameof(CanRemoveWatermark))]
    private void RemoveWatermark() => Session.RemoveWatermarks();

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private async Task PasswordSecurityAsync()
    {
        if (Ui is not { } ui) return;
        var dialog = new PasswordSecurityDialogViewModel();
        if (!await ui.ShowDialogAsync(dialog)) return;
        Session.SetPasswordSecurity(dialog.Password);
        Status = Strings.StatusPasswordPending;
    }

    private bool CanRemovePassword() => CanEdit && Session.HasPasswordSecurity;

    [RelayCommand(CanExecute = nameof(CanRemovePassword))]
    private void RemovePassword()
    {
        if (Session.RemovePasswordSecurity()) Status = Strings.StatusPasswordRemovedPending;
    }

    /// <summary>Copy &amp; print restriction: what the saved file forbids, lifted only by the permissions password.</summary>
    [RelayCommand(CanExecute = nameof(CanEdit))]
    private async Task RestrictAsync()
    {
        if (Ui is not { } ui || !await UnlockedAsync()) return;
        var dialog = new PasswordSecurityDialogViewModel(restriction: true);
        if (!await ui.ShowDialogAsync(dialog)) return;
        Session.SetRestriction(dialog.Allowed, dialog.Password);
        Status = Strings.StatusRestrictPending;
    }

    private bool CanRemoveRestriction() => CanEdit && Session.IsRestricted;

    [RelayCommand(CanExecute = nameof(CanRemoveRestriction))]
    private async Task RemoveRestrictionAsync()
    {
        if (!await UnlockedAsync()) return;
        if (Session.RemoveRestriction()) Status = Strings.StatusRestrictRemovedPending;
    }

    /// <summary>A file that restricts something here asks for its permissions password first; true once it is lifted.</summary>
    private async Task<bool> UnlockedAsync()
    {
        if (Session.Allows(PdfPermissions.All)) return true;
        if (Ui is not { } ui) return false;
        for (var attempt = 0; ; attempt++)
        {
            var dialog = new OpenPasswordDialogViewModel(FileName, attempt > 0,
                attempt > 0 ? Strings.PermissionsPasswordWrong : Strings.PermissionsPasswordPrompt, Strings.RemoveRestriction);
            if (!await ui.ShowDialogAsync(dialog)) return false;
            if (await Session.UnlockAsync(dialog.Password))
            {
                Status = Strings.StatusUnlocked;
                return true;
            }
        }
    }

    /// <summary>False, with the reason shown, when the file forbids <paramref name="permission"/> (copying, printing).</summary>
    private async Task<bool> PermittedAsync(PdfPermissions permission)
    {
        if (Session.Allows(permission)) return true;
        var message = permission == PdfPermissions.Print ? Strings.PrintForbidden : Strings.CopyForbidden;
        Status = message;
        if (Ui is { } ui) await ui.ShowMessageAsync(message);
        return false;
    }

    /// <summary>What an opened file forbids, for the status bar; null when it allows everything.</summary>
    public string? RestrictionNotice => (Session.Allows(PdfPermissions.Copy), Session.Allows(PdfPermissions.Print)) switch
    {
        (false, false) => Strings.NoticeNoCopyNoPrint,
        (false, true) => Strings.NoticeNoCopy,
        (true, false) => Strings.NoticeNoPrint,
        _ => null,
    };

    // ---------------------------------------------------------------- save, print

    private bool NotBusy() => !IsBusy;

    /// <summary>Pages of an e-book become a PDF only when that conversion is offered.</summary>
    private bool MayWritePdf() => !IsBook || _owner.CanConvertEbooks;

    private bool CanSave() => NotBusy() && MayWritePdf();

    /// <summary>Saves over the file; an e-book is never overwritten: it is saved as a new PDF (Save as).</summary>
    [RelayCommand(CanExecute = nameof(CanSave))]
    public async Task<bool> SaveAsync() => IsBook ? await SaveAsPdfAsync() : await SaveToAsync(FilePath);

    [RelayCommand(CanExecute = nameof(CanSave))]
    private Task<bool> SaveAsAsync() => SaveAsPdfAsync();

    private async Task<bool> SaveAsPdfAsync()
    {
        if (Ui is not { } ui || !MayWritePdf()) return false;
        var path = await ui.PickSaveFileAsync(FileKind.Pdf, IsBook ? Path.ChangeExtension(FileName, ".pdf") : FileName);
        return path is not null && await SaveToAsync(path);
    }

    /// <summary>Safe save (temporary file, then replace) to <paramref name="path"/>; true when it worked.</summary>
    public async Task<bool> SaveToAsync(string path)
    {
        FinishObjectText();
        FinishTyping();
        if (!await MaySaveOverSignaturesAsync(path)) return false;
        var saved = false;
        await RunAsync(Strings.StatusSaving, async (progress, token) =>
        {
            ClearSelection();
            await PageClipboard.BeforeOverwriteAsync(_engine, path, token);
            // Our own open handles on the file would block replacing it on Windows.
            using var closed = await Renderer.HoldAsync(path);
            await Session.SaveAsync(path, progress, token);
            _owner.Settings.AddRecent(path);
            Status = string.Format(CultureInfo.CurrentCulture, Strings.StatusSaved, Path.GetFileName(path));
            saved = true;
        });
        if (saved) await LoadSignaturesAsync();
        return saved;
    }

    /// <summary>What was chosen in the printers' properties at the last print: kept until the document is closed.</summary>
    private IReadOnlyDictionary<string, PrinterSetup>? _printerSetups;

    [RelayCommand(CanExecute = nameof(NotBusy))]
    private Task PrintAsync() => PrintAsync(systemDialog: false);

    /// <summary>Straight to the print dialog of the OS, without SalPDF's own.</summary>
    [RelayCommand(CanExecute = nameof(NotBusy))]
    private Task PrintWithSystemDialogAsync() => PrintAsync(systemDialog: true);

    private async Task PrintAsync(bool systemDialog)
    {
        if (Ui is not { } ui || !await PermittedAsync(PdfPermissions.Print)) return;
        var printing = _owner.Services.Printing;
        if (!printing.IsSupported)
        {
            await ui.ShowMessageAsync(Strings.PrintNotSupported);
            return;
        }
        IReadOnlyList<PrinterInfo> printers;
        try { printers = await printing.GetPrintersAsync(); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or PlatformNotSupportedException or System.ComponentModel.Win32Exception)
        {
            await ui.ShowMessageAsync(string.Format(CultureInfo.CurrentCulture, Strings.PrintFailed, ex.Message));
            return;
        }
        FinishTyping(); // the preview shows what is printed
        using var dialog = new PrintDialogViewModel(printers, Pages.Count, CurrentIndex, printing, _printerSetups,
            new PrintPages(i => Pages[i].Size, (i, dpi, token) => Renderer.RenderAsync(Pages[i].Page, dpi, token)));
        if (systemDialog)
        {
            dialog.OwnerHandle = ui.WindowHandle;
            if (dialog.Printer is not null) await dialog.SystemDialogAsync();
            if (!dialog.IsAcceptedBySystem)
            {
                if ((dialog.PropertiesProblem ?? dialog.Problem) is { Length: > 0 } problem) await ui.ShowMessageAsync(problem);
                return;
            }
        }
        else if (!await ui.ShowDialogAsync(dialog))
        {
            return;
        }
        _printerSetups = dialog.Setups;
        var pages = dialog.PagesToPrint.Select(i => Session.Pages[i]).ToList();
        await RunAsync(Strings.StatusPrinting, async (progress, token) =>
        {
            await dialog.PaperTask.WaitAsync(token);
            // What is printed is what is shown, unsaved edits included: a private temporary copy, deleted afterwards.
            var temporary = Path.Combine(Path.GetTempPath(), $"salpdf-print-{Guid.NewGuid():N}.pdf");
            try
            {
                await PdfComposer.WriteAsync(_engine, pages, temporary, null, null, token);
                await printing.PrintAsync(new PrintRequest(temporary, dialog.Printer!.Name, (int)dialog.Copies, dialog.Setup)
                {
                    Sizing = dialog.Sizing,
                    Percent = (double)dialog.Percent,
                    Sides = dialog.Sides.Value,
                    Color = dialog.Color.Value,
                    Collate = dialog.Collate,
                }, progress, token);
                Status = string.Format(CultureInfo.CurrentCulture, Strings.StatusPrinted, pages.Count, dialog.Printer.Name);
            }
            finally
            {
                try { File.Delete(temporary); } catch (IOException) { }
            }
        });
    }

    [RelayCommand]
    private void Presentation() => Ui?.ShowPresentation(this);

    /// <summary>
    /// Runs a slow operation with busy state, progress and errors reported in the status bar and the log; with
    /// <paramref name="window"/> (conversions) also in a progress window with Cancel.
    /// </summary>
    internal async Task RunAsync(string status, Func<IProgress<double>, CancellationToken, Task> work, bool window = false, string? detail = null)
    {
        if (IsBusy) return;
        FinishTyping();
        IsBusy = true;
        Status = status;
        Progress = 0;
        using var operation = _operation = new CancellationTokenSource();
        var progressWindow = window ? new ProgressViewModel(status, detail ?? FileName, operation.Cancel) : null;
        using var shown = progressWindow is not null ? Ui?.ShowProgress(progressWindow) : null;
        try
        {
            await work(new Progress<double>(p =>
            {
                Progress = p;
                progressWindow?.Report(p);
            }), operation.Token);
        }
        catch (OperationCanceledException) when (operation.IsCancellationRequested)
        {
            Status = Strings.StatusCancelled;
        }
#pragma warning disable CA1031 // Any other failure of an operation (for example a malformed PDF in a converter) is reported, never fatal.
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
#pragma warning restore CA1031
        {
            _owner.Log.Fail($"{status} failed for {ErrorReport.LogName(FileName)}", ex);
            Status = string.Format(CultureInfo.CurrentCulture, Strings.OperationFailed, ex.Message);
            if (Ui is { } ui) await ui.ShowMessageAsync(Status);
        }
        finally
        {
            _operation = null;
            IsBusy = false;
            Progress = 0;
        }
    }

    private CancellationTokenSource? _operation;

    /// <summary>Stops the running operation (conversion, save, split, ...) at its next page.</summary>
    [RelayCommand]
    private void CancelOperation() => _operation?.Cancel();

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        await SaveReadingPositionAsync();
        _disposed = true;
        DropTyping();
        _search?.Cancel();
        _sizes?.Cancel();
        Assistant.Dispose();
        foreach (var page in Pages) page.ReleaseAll();
        await Renderer.DisposeAsync();
        _measurer?.Dispose();
    }
}
