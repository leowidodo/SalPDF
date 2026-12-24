// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Globalization;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SalPDF.Core.Printing;
using SalPDF.Engine;
using SalPDF.UI.Resources;
using SalPDF.UI.Services;

namespace SalPDF.UI.ViewModels;

public enum PageSubset
{
    All,
    Odd,
    Even,
}

/// <summary>The document's pages as the print dialog needs them.</summary>
/// <param name="Size">Size of a page (zero-based) as it is shown.</param>
/// <param name="Render">Draws a page at a resolution.</param>
public sealed record PrintPages(Func<int, PdfSize> Size, Func<int, double, CancellationToken, Task<PdfBitmap>> Render);

/// <summary>
/// Printer, copies, size, pages, sides and colour (decision Q9: own dialog, OS spooler), with a preview of where each page
/// lands on the paper. The OS's own print dialog can take over from here.
/// </summary>
public sealed partial class PrintDialogViewModel : DialogViewModel, IDisposable
{
    /// <summary>Resolution of the preview: the paper is shown at less than half its size.</summary>
    private const double PreviewDpi = 80;

    private readonly IPrintService? _printing;
    private readonly PrintPages? _document;
    private readonly int _pageCount;
    private readonly Dictionary<string, PrinterSetup> _setups;
    private PrinterPaper? _paper;
    private CancellationTokenSource? _paperRequest;
    private CancellationTokenSource? _render;
    private (int Page, bool Gray)? _shown;
    private IReadOnlyList<int> _chosen = [];
    private int _previewPage;
    private bool _sizingChosen;
    private bool _settingSizing;

    /// <param name="printing">Shows the printer's own properties and the system's print dialog, where the OS has them.</param>
    /// <param name="setups">What was chosen in the printers' properties before (this document's last print).</param>
    /// <param name="document">The pages, for the preview; without it there is none.</param>
    public PrintDialogViewModel(IReadOnlyList<PrinterInfo> printers, int pageCount, int current,
        IPrintService? printing = null, IReadOnlyDictionary<string, PrinterSetup>? setups = null, PrintPages? document = null)
    {
        _printing = printing;
        _document = document;
        _pageCount = pageCount;
        _previewPage = current;
        _setups = setups is null ? [] : new Dictionary<string, PrinterSetup>(setups);
        Subset = Subsets[0];
        Sides = SideChoices[0];
        Color = ColorChoices[0];
        Printers = printers;
        Pages = new PageScopeViewModel(pageCount, current);
        Pages.PropertyChanged += (_, _) => PagesChanged();
        Printer = printers.FirstOrDefault(p => p.IsDefault) ?? (printers.Count > 0 ? printers[0] : null);
        PagesChanged();
    }

    public override string Title => Strings.Print;

    public override string AcceptText => Strings.Print;

    public override string? Problem =>
        Printer is null ? Strings.PrintNoPrinter
        : Pages.Problem ?? (_chosen.Count == 0 ? Strings.PrintNoPages : null);

    /// <summary>Stops what is still being read or drawn (the dialog closed).</summary>
    public void Dispose()
    {
        _paperRequest?.Cancel();
        _render?.Cancel();
    }

    // ------------------------------------------------------------------------------------------------ printer

    [ObservableProperty]
    public partial IReadOnlyList<PrinterInfo> Printers { get; private set; }

    [ObservableProperty]
    public partial PrinterInfo? Printer { get; set; }

    [ObservableProperty]
    public partial decimal Copies { get; set; } = 1;

    /// <summary>Several copies come out one whole document after the other; only the system's dialog asks for it.</summary>
    public bool Collate { get; private set; } = true;

    partial void OnPrinterChanged(PrinterInfo? value)
    {
        PropertiesProblem = null;
        OnPropertyChanged(nameof(HasSetup));
        PropertiesCommand.NotifyCanExecuteChanged();
        SystemDialogCommand.NotifyCanExecuteChanged();
        Revalidate();
        ReadPaper();
    }

    /// <summary>The dialog's window for the OS, set by the view: the printer's window opens over it.</summary>
    public nint OwnerHandle { get; set; }

    public bool HasProperties => _printing?.HasProperties == true;

    /// <summary>What was chosen in the properties of each printer; empty for printers left at their defaults.</summary>
    public IReadOnlyDictionary<string, PrinterSetup> Setups => _setups;

    /// <summary>The chosen printer's own settings for this print, or <c>null</c> for its defaults.</summary>
    public PrinterSetup? Setup => Printer is { } p ? _setups.GetValueOrDefault(p.Name) : null;

    public bool HasSetup => Setup is not null;

    /// <summary>Why the printer's properties, or the system's print dialog, could not be shown.</summary>
    [ObservableProperty]
    public partial string? PropertiesProblem { get; private set; }

    private bool CanShowProperties() => HasProperties && Printer is not null;

    /// <summary>The printer's own window: paper, tray, both sides, colour, quality. Counts for this document's prints only.</summary>
    [RelayCommand(CanExecute = nameof(CanShowProperties))]
    private async Task PropertiesAsync()
    {
        if (_printing is null || Printer is not { } printer) return;
        PropertiesProblem = null;
        try
        {
            if (await _printing.ShowPropertiesAsync(printer.Name, Setup, (int)Copies, OwnerHandle) is not { } setup) return;
            _setups[printer.Name] = setup;
            if (setup.Copies is { } copies) Copies = Math.Clamp(copies, 1, 999);
            OnPropertyChanged(nameof(HasSetup));
            ReadPaper();
        }
        catch (Exception ex) when (IsPrinterFailure(ex))
        {
            PropertiesProblem = string.Format(CultureInfo.CurrentCulture, Strings.PrinterPropertiesFailed, ex.Message);
        }
    }

    private static bool IsPrinterFailure(Exception ex) =>
        ex is IOException or InvalidOperationException or NotSupportedException or System.ComponentModel.Win32Exception;

    // ------------------------------------------------------------------------------------------------ the system's own dialog

    public bool HasSystemDialog => _printing?.HasSystemDialog == true;

    /// <summary>The system's dialog was answered with "Print": nothing is left to ask.</summary>
    public bool IsAcceptedBySystem { get; private set; }

    /// <summary>Raised when <see cref="IsAcceptedBySystem"/> becomes true; the view closes the dialog.</summary>
    public event EventHandler? AcceptedBySystem;

    private bool CanShowSystemDialog() => HasSystemDialog && Printer is not null;

    /// <summary>
    /// Hands over to the print dialog of the OS. Printer, its settings, copies and pages are what was chosen there; the
    /// size, and odd or even pages, which it does not ask for, stay as they are here.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanShowSystemDialog))]
    internal async Task SystemDialogAsync()
    {
        if (_printing is null || Printer is not { } printer) return;
        PropertiesProblem = null;
        SystemPrintChoice? choice;
        try
        {
            choice = await _printing.ShowSystemDialogAsync(
                new SystemPrintStart(printer.Name, Setup, (int)Copies, _pageCount, Pages.Problem is null && !Pages.IsAll ? Ranges(Pages.Indices()) : []), OwnerHandle);
        }
        catch (Exception ex) when (IsPrinterFailure(ex))
        {
            PropertiesProblem = string.Format(CultureInfo.CurrentCulture, Strings.PrintSystemDialogFailed, ex.Message);
            return;
        }
        if (choice is null) return;
        _setups[choice.PrinterName] = choice.Setup;
        if (Printers.All(p => p.Name != choice.PrinterName)) Printers = [.. Printers, new PrinterInfo(choice.PrinterName, false)];
        var chosen = Printers.First(p => p.Name == choice.PrinterName);
        if (Printer == chosen) ReadPaper();
        else Printer = chosen;
        OnPropertyChanged(nameof(HasSetup));
        Copies = Math.Clamp(choice.Copies, 1, 999);
        Collate = choice.Collate;
        // Both are part of the settings chosen there.
        Sides = SideChoices[0];
        Color = ColorChoices[0];
        if (choice.CurrentPage) Pages.Scope = PageScope.Current;
        else if (choice.Ranges.Count == 0) Pages.Scope = PageScope.All;
        else
        {
            Pages.RangeText = string.Join(", ", choice.Ranges.Select(r => r.First == r.Last
                ? r.First.ToString(CultureInfo.InvariantCulture)
                : string.Create(CultureInfo.InvariantCulture, $"{Math.Min(r.First, r.Last)}-{Math.Max(r.First, r.Last)}")));
            Pages.Scope = PageScope.Range;
        }
        if (!CanAccept) return;
        IsAcceptedBySystem = true;
        AcceptedBySystem?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Zero-based pages in document order as one-based ranges: 0, 1, 2, 4 → 1-3 and 5-5.</summary>
    internal static List<(int First, int Last)> Ranges(IReadOnlyList<int> pages)
    {
        List<(int First, int Last)> ranges = [];
        foreach (var page in pages)
        {
            if (ranges.Count > 0 && ranges[^1].Last == page) ranges[^1] = (ranges[^1].First, page + 1);
            else ranges.Add((page + 1, page + 1));
        }
        return ranges;
    }

    // ------------------------------------------------------------------------------------------------ size

    /// <summary>
    /// Until one is picked it follows the paper: pages as large as the paper keep their size, so margins stay as measured;
    /// others are fitted.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsActualSize), nameof(IsFit), nameof(IsPercent))]
    public partial PrintSizing Sizing { get; set; } = PrintSizing.Fit;

    public bool IsActualSize { get => Sizing == PrintSizing.ActualSize; set { if (value) Sizing = PrintSizing.ActualSize; } }
    public bool IsFit { get => Sizing == PrintSizing.Fit; set { if (value) Sizing = PrintSizing.Fit; } }
    public bool IsPercent { get => Sizing == PrintSizing.Percent; set { if (value) Sizing = PrintSizing.Percent; } }

    [ObservableProperty]
    public partial decimal Percent { get; set; } = 100;

    partial void OnSizingChanged(PrintSizing value)
    {
        if (!_settingSizing) _sizingChosen = true;
        RefreshPreview();
    }

    partial void OnPercentChanged(decimal value) => RefreshPreview();

    // ------------------------------------------------------------------------------------------------ pages

    public PageScopeViewModel Pages { get; }

    public IReadOnlyList<Choice<PageSubset>> Subsets { get; } =
    [
        new(PageSubset.All, Strings.PrintOddAndEven),
        new(PageSubset.Odd, Strings.PrintOddPages),
        new(PageSubset.Even, Strings.PrintEvenPages),
    ];

    /// <summary>By the page's number in the document, for printing both sides by hand.</summary>
    [ObservableProperty]
    public partial Choice<PageSubset> Subset { get; set; }

    /// <summary>The last page first.</summary>
    [ObservableProperty]
    public partial bool Reverse { get; set; }

    partial void OnSubsetChanged(Choice<PageSubset> value) => PagesChanged();

    partial void OnReverseChanged(bool value) => PagesChanged();

    /// <summary>Zero-based pages in the order they are printed; empty while <see cref="DialogViewModel.Problem"/> says why.</summary>
    public IReadOnlyList<int> PagesToPrint => _chosen;

    private void PagesChanged()
    {
        if (Pages is null) return; // the constructor
        var pages = Pages.Problem is null ? Pages.Indices() : [];
        pages = Subset.Value switch
        {
            PageSubset.Odd => [.. pages.Where(i => i % 2 == 0)],
            PageSubset.Even => [.. pages.Where(i => i % 2 == 1)],
            _ => pages,
        };
        _chosen = Reverse ? [.. pages.Reverse()] : pages;
        Revalidate();
        if (_chosen.Count > 0 && !_chosen.Contains(_previewPage)) _previewPage = _chosen[0];
        FollowPaper();
        RefreshPreview();
    }

    // ------------------------------------------------------------------------------------------------ sides and colour

    public IReadOnlyList<Choice<PrintSides>> SideChoices { get; } =
    [
        new(PrintSides.Printer, Strings.PrintAsPrinter),
        new(PrintSides.OneSided, Strings.PrintOneSide),
        new(PrintSides.LongEdge, Strings.PrintLongEdge),
        new(PrintSides.ShortEdge, Strings.PrintShortEdge),
    ];

    [ObservableProperty]
    public partial Choice<PrintSides> Sides { get; set; }

    /// <summary>The printer turns the paper itself (assumed until it was asked).</summary>
    [ObservableProperty]
    public partial bool CanDuplex { get; private set; } = true;

    public IReadOnlyList<Choice<PrintColor>> ColorChoices { get; } =
    [
        new(PrintColor.Printer, Strings.PrintAsPrinter),
        new(PrintColor.Color, Strings.PrintInColor),
        new(PrintColor.Grayscale, Strings.PrintGrayscale),
    ];

    [ObservableProperty]
    public partial Choice<PrintColor> Color { get; set; }

    partial void OnColorChanged(Choice<PrintColor> value) => RefreshPreview();

    // ------------------------------------------------------------------------------------------------ paper

    /// <summary>Reading the chosen printer's paper; awaited before printing, since the size may follow it.</summary>
    public Task PaperTask { get; private set; } = Task.CompletedTask;

    private void ReadPaper()
    {
        _paperRequest?.Cancel();
        _paperRequest = null;
        if (_printing is null || Printer is not { } printer) return;
        var request = _paperRequest = new CancellationTokenSource();
        PaperTask = ReadPaperAsync(_printing, printer.Name, Setup, request.Token);
    }

    private async Task ReadPaperAsync(IPrintService printing, string printer, PrinterSetup? setup, CancellationToken token)
    {
        PrinterPaper? paper;
        try { paper = await printing.GetPaperAsync(printer, setup, token); }
        catch (OperationCanceledException) { return; }
#pragma warning disable CA1031 // Without the paper the page is previewed as if on paper of its own size; printing still works.
        catch (Exception) { paper = null; }
#pragma warning restore CA1031
        if (token.IsCancellationRequested) return;
        _paper = paper;
        CanDuplex = paper?.CanDuplex ?? true;
        if (!CanDuplex) Sides = SideChoices[0];
        FollowPaper();
        RefreshPreview();
    }

    private void FollowPaper()
    {
        if (_sizingChosen) return;
        // Most pages decide: one wide table among them must not shrink all the others.
        var same = _paper is { } paper && _document is { } document && _chosen.Count > 0
            && _chosen.Count(i => PrintLayout.IsSameSize(document.Size(i), paper.Portrait)) * 2 > _chosen.Count;
        _settingSizing = true;
        try { Sizing = same ? PrintSizing.ActualSize : PrintSizing.Fit; }
        finally { _settingSizing = false; }
    }

    // ------------------------------------------------------------------------------------------------ preview

    public bool HasPreview => _document is not null;

    [ObservableProperty]
    public partial PaperInfo? PreviewPaper { get; private set; }

    /// <summary>Where the page lands on <see cref="PreviewPaper"/>, in points.</summary>
    [ObservableProperty]
    public partial PdfRect PreviewArea { get; private set; }

    [ObservableProperty]
    public partial Bitmap? PreviewImage { get; private set; }

    /// <summary>The preview shows which part of the paper the printer can print on.</summary>
    [ObservableProperty]
    public partial bool ShowPrintable { get; private set; }

    /// <summary>"Preview of page 12".</summary>
    [ObservableProperty]
    public partial string PreviewCaption { get; private set; } = "";

    /// <summary>"3 / 20" among the pages to print.</summary>
    [ObservableProperty]
    public partial string PreviewPosition { get; private set; } = "";

    /// <summary>"A4 · 210 × 297 mm · 100 %".</summary>
    [ObservableProperty]
    public partial string PaperText { get; private set; } = "";

    /// <summary>Which pages lose their edges with these settings, or <c>null</c>.</summary>
    [ObservableProperty]
    public partial string? CutOffWarning { get; private set; }

    /// <summary>The latest drawing of the preview page, for tests.</summary>
    internal Task PreviewTask { get; private set; } = Task.CompletedTask;

    private int PreviewPlace => Math.Max(0, _chosen.ToList().IndexOf(_previewPage));

    private bool CanGoBack() => _chosen.Count > 0 && PreviewPlace > 0;

    private bool CanGoOn() => _chosen.Count > 0 && PreviewPlace < _chosen.Count - 1;

    [RelayCommand(CanExecute = nameof(CanGoBack))]
    private void PreviousPreview() => ShowPreview(PreviewPlace - 1);

    [RelayCommand(CanExecute = nameof(CanGoOn))]
    private void NextPreview() => ShowPreview(PreviewPlace + 1);

    private void ShowPreview(int place)
    {
        _previewPage = _chosen[Math.Clamp(place, 0, _chosen.Count - 1)];
        RefreshPreview();
    }

    private void RefreshPreview()
    {
        if (_document is not { } document || Color is null) return;
        PreviousPreviewCommand.NotifyCanExecuteChanged();
        NextPreviewCommand.NotifyCanExecuteChanged();
        if (_chosen.Count == 0)
        {
            PreviewPosition = "";
            CutOffWarning = null;
            return; // the last page stays on show while a range is being typed
        }
        PaperInfo PaperOf(PdfSize size) => _paper?.For(size) ?? new PaperInfo(size.Width, size.Height, new PdfRect(0, 0, size.Width, size.Height));
        var page = document.Size(_previewPage);
        var paper = PaperOf(page);
        PreviewPaper = paper;
        PreviewArea = PrintLayout.Place(page, paper, Sizing, (double)Percent);
        ShowPrintable = _paper is { MarginsKnown: true };
        PreviewCaption = string.Format(CultureInfo.CurrentCulture, Strings.EnhancePreviewCaption, _previewPage + 1);
        PreviewPosition = string.Format(CultureInfo.CurrentCulture, Strings.PageOf, PreviewPlace + 1, _chosen.Count);
        var scale = Math.Round(PrintLayout.Scale(page, paper, Sizing, (double)Percent) * 100);
        PaperText = _paper is null ? Strings.PrintPaperUnknown : string.Format(CultureInfo.CurrentCulture, "{0} · {1:0} %", PaperName(paper), scale);

        var cut = _paper is null ? [] : _chosen.Where(i => document.Size(i) is var s && PrintLayout.IsCutOff(s, PaperOf(s), Sizing, (double)Percent)).Order().ToList();
        CutOffWarning = cut.Count == 0 ? null
            : string.Format(CultureInfo.CurrentCulture, Strings.PrintCutOff, string.Join(", ", cut.Take(5).Select(i => i + 1)) + (cut.Count > 5 ? ", …" : ""));

        var wanted = (_previewPage, Color.Value == PrintColor.Grayscale);
        if (_shown == wanted) return;
        _shown = wanted;
        _render?.Cancel();
        var render = _render = new CancellationTokenSource();
        PreviewTask = DrawAsync(document, wanted, render.Token);
    }

    private async Task DrawAsync(PrintPages document, (int Page, bool Gray) wanted, CancellationToken token)
    {
        try
        {
            var bitmap = await document.Render(wanted.Page, PreviewDpi, token);
            var image = await Task.Run(() => BitmapConvert.ToAvalonia(wanted.Gray ? PrintLayout.ToGray(bitmap) : bitmap), token);
            if (!token.IsCancellationRequested) PreviewImage = image;
        }
        catch (OperationCanceledException)
        {
        }
#pragma warning disable CA1031 // A failed preview shows empty paper; the dialog still works.
        catch (Exception) when (!token.IsCancellationRequested)
#pragma warning restore CA1031
        {
            PreviewImage = null;
        }
    }

    /// <summary>"A4 · 210 × 297 mm", or only the measures of a size without a common name.</summary>
    internal static string PaperName(PaperInfo paper)
    {
        double width = paper.Width / PrintLayout.PointsPerMillimetre, height = paper.Height / PrintLayout.PointsPerMillimetre;
        double shortSide = Math.Min(width, height), longSide = Math.Max(width, height);
        var name = s_papers.FirstOrDefault(p => Math.Abs(p.Short - shortSide) <= 1 && Math.Abs(p.Long - longSide) <= 1).Name;
        var measures = string.Format(CultureInfo.CurrentCulture, "{0:0} × {1:0} mm", width, height);
        return name is null ? measures : $"{name} · {measures}";
    }

    private static readonly (string Name, double Short, double Long)[] s_papers =
    [
        ("A3", 297, 420), ("A4", 210, 297), ("A5", 148, 210), ("A6", 105, 148),
        ("Letter", 215.9, 279.4), ("Legal", 215.9, 355.6), ("F4", 215, 330), ("Tabloid", 279.4, 431.8),
    ];
}
