// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SalPDF.Core.Printing;
using SalPDF.Engine;
using SalPDF.Engine.MuPdf;
using SalPDF.UI.Resources;
using SalPDF.UI.Services;
using SalPDF.UI.ViewModels;
using SalPDF.UI.Views;
using Xunit;
using static SalPDF.UI.Tests.TestSupport;

namespace SalPDF.UI.Tests;

/// <summary>Size, pages, sides and colour in the print dialog, its preview, and the print dialog of the OS.</summary>
public sealed class PrintOptionsTests
{
    private static readonly PdfSize s_a4 = new(595, 842), s_a3 = new(1191, 842);

    private static PrinterPaper Paper(double width, double height, bool duplex = true) =>
        new(new PaperInfo(width, height, new PdfRect(12, 12, width - 24, height - 24)),
            new PaperInfo(height, width, new PdfRect(12, 12, height - 24, width - 24))) { CanDuplex = duplex };

    private static PrintDialogViewModel Dialog(FakePrinting printing, params PdfSize[] pages) =>
        new([new PrinterInfo("Office", true), new PrinterInfo("Home", false)], pages.Length, 0, printing, null,
            new PrintPages(i => pages[i], (i, dpi, token) => Task.FromResult(new FakeDocument(pages.Length).Render(i, dpi, token))));

    [AvaloniaFact]
    public async Task Size_FollowsThePaper_UntilOneIsPicked()
    {
        var printing = new FakePrinting { Papers = { ["Office"] = Paper(595, 842), ["Home"] = Paper(612, 792, duplex: false) } };
        using var dialog = Dialog(printing, s_a4, s_a4, s_a3);
        await dialog.PaperTask;
        Assert.True(dialog.IsActualSize); // A4 on A4 keeps its margins
        Assert.Equal(new PdfRect(0, 0, 595, 842), dialog.PreviewArea);
        Assert.Contains("A4", dialog.PaperText, StringComparison.Ordinal);
        Assert.Contains("100", dialog.PaperText, StringComparison.Ordinal);
        Assert.EndsWith(" 3", dialog.CutOffWarning, StringComparison.Ordinal); // the A3 page

        dialog.Sides = dialog.SideChoices[2];
        dialog.Printer = dialog.Printers[1]; // Letter, one side
        await dialog.PaperTask;
        Assert.True(dialog.IsFit);
        Assert.Null(dialog.CutOffWarning);
        Assert.False(dialog.CanDuplex);
        Assert.Equal(PrintSides.Printer, dialog.Sides.Value);

        dialog.IsPercent = true;
        dialog.Percent = 80;
        dialog.Printer = dialog.Printers[0];
        await dialog.PaperTask;
        Assert.True(dialog.IsPercent); // picked: stays
        Assert.Equal(476, dialog.PreviewArea.Width, 6);
    }

    [AvaloniaFact]
    public async Task Pages_OddEvenAndReverse_AndThePreviewFollows()
    {
        using var dialog = Dialog(new FakePrinting(), s_a4, s_a4, s_a4, s_a4, s_a4);
        Assert.Equal([0, 1, 2, 3, 4], dialog.PagesToPrint);
        dialog.Subset = dialog.Subsets[1];
        dialog.Reverse = true;
        Assert.Equal([4, 2, 0], dialog.PagesToPrint);
        Assert.Equal("3 / 3", dialog.PreviewPosition); // still the page that was shown
        Assert.False(dialog.NextPreviewCommand.CanExecute(null));
        dialog.PreviousPreviewCommand.Execute(null);
        Assert.Contains("3", dialog.PreviewCaption, StringComparison.Ordinal);
        await dialog.PreviewTask;
        Assert.NotNull(dialog.PreviewImage);

        dialog.Pages.Scope = PageScope.Range;
        dialog.Pages.RangeText = "3";
        dialog.Subset = dialog.Subsets[2];
        Assert.Empty(dialog.PagesToPrint);
        Assert.Equal(Strings.PrintNoPages, dialog.Problem);
        dialog.Pages.RangeText = "2-4";
        Assert.True(dialog.CanAccept);
        Assert.Equal([3, 1], dialog.PagesToPrint);
    }

    [Fact]
    public void Ranges_OfPages() => Assert.Equal([(1, 3), (5, 5), (8, 9)], PrintDialogViewModel.Ranges([0, 1, 2, 4, 7, 8]));

    [AvaloniaFact]
    public async Task Window_ShowsThePreview_AndTheSystemDialogTakesOver()
    {
        var printing = new FakePrinting
        {
            Papers = { ["Office"] = Paper(595, 842), ["Plotter"] = Paper(842, 1191) },
            System = new SystemPrintChoice("Plotter", new PrinterSetup([9], null), 4, false, false, [(2, 3), (5, 5)]),
        };
        using var dialog = Dialog(printing, s_a4, s_a4, s_a3, s_a4, s_a4);
        await dialog.PaperTask;
        dialog.Pages.Scope = PageScope.Range;
        dialog.Pages.RangeText = "1-2, 4";
        dialog.Color = dialog.ColorChoices[2];
        await dialog.PreviewTask;
        var window = new DialogWindow(dialog);
        window.Show();
        Dispatcher.UIThread.RunJobs();
        Capture(window, "dialog-print-options");
        var preview = window.GetVisualDescendants().OfType<PrintPreview>().Single();
        Assert.True(preview.Bounds.Width > 200 && preview.Bounds.Height > 280, $"{preview.Bounds}");
        Assert.True(window.Bounds.Height <= 720, $"{window.Bounds.Height} high: too high for a laptop");

        // Nothing chosen there: SalPDF's dialog stays.
        var choice = printing.System;
        printing.System = null;
        window.KeyPressQwerty(PhysicalKey.P, RawInputModifiers.Control | RawInputModifiers.Shift);
        await WaitUntilAsync(() => printing.Starts.Count == 1, "Ctrl+Shift+P");
        Assert.True(window.IsVisible);
        Assert.Equal([(1, 2), (4, 4)], printing.Starts[0].Ranges);
        Assert.Equal(5, printing.Starts[0].PageCount);

        printing.System = choice;
        await dialog.SystemDialogCommand.ExecuteAsync(null);
        Dispatcher.UIThread.RunJobs();
        Assert.False(window.IsVisible);
        Assert.True(dialog.IsAcceptedBySystem);
        Assert.Equal("Plotter", dialog.Printer!.Name);
        Assert.Equal([9], dialog.Setup!.Settings);
        Assert.Equal(4, dialog.Copies);
        Assert.False(dialog.Collate);
        Assert.Equal([1, 2, 4], dialog.PagesToPrint);
        Assert.Equal(PrintColor.Printer, dialog.Color.Value); // part of what was chosen there
    }

    [AvaloniaTheory]
    [InlineData("id")]
    [InlineData("ru")]
    [InlineData("ar")]
    [InlineData("hi")]
    public async Task Window_InOtherLanguages(string language)
    {
        var before = Strings.Culture;
        Strings.Culture = new System.Globalization.CultureInfo(language);
        try
        {
            using var dialog = Dialog(new FakePrinting { Papers = { ["Office"] = Paper(595, 842) } }, s_a4, s_a3);
            await dialog.PaperTask;
            await dialog.PreviewTask;
            var window = new DialogWindow(dialog);
            window.Show();
            Dispatcher.UIThread.RunJobs();
            Capture(window, $"dialog-print-options-{language}");
            var button = window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "SystemPrintDialog");
            Assert.True(button.IsEffectivelyVisible);
            Assert.True(button.Bounds.Left >= 0, "the button fits its row");
            window.Close();
        }
        finally
        {
            Strings.Culture = before;
        }
    }

    [AvaloniaFact]
    public async Task Printing_WritesOnlyTheChosenPages_InOrder_AndPassesTheChoices()
    {
        if (!MuPdfEngine.IsAvailable)
        {
            Assert.False(Environment.GetEnvironmentVariable("SALPDF_REQUIRE_MUPDF") == "1", "salpdf_mupdf missing");
            Assert.Skip("Native salpdf_mupdf library not found.");
        }
        using var temp = new TempFolder();
        var printing = new FakePrinting
        {
            Papers = { ["Office"] = Paper(612, 792) },
            System = new SystemPrintChoice("Office", new PrinterSetup([5], null), 1, true, true, []), // the current page
        };
        var ui = new FakeInteractions
        {
            Dialog = d =>
            {
                var print = (PrintDialogViewModel)d;
                print.Reverse = true;
                print.Sides = print.SideChoices[2];
                print.Color = print.ColorChoices[2];
                print.IsPercent = true;
                print.Percent = 90;
                return true;
            },
        };
        var (window, viewModel) = Show(() => new MuPdfEngine(), ui, configure: s => s with { Printing = printing });
        await viewModel.OpenPathAsync(temp.File("a.pdf", MainWindowTests.MinimalPdf));
        var document = viewModel.SelectedDocument!;
        document.RotateRightCommand.Execute(null); // told apart by being on its side
        Dispatcher.UIThread.RunJobs();
        var sizes = document.Pages.Select(p => p.Size).ToList();
        Assert.Equal(2, sizes.Count);
        Assert.NotEqual(sizes[0], sizes[1]);

        await document.PrintCommand.ExecuteAsync(null);
        var request = Assert.Single(printing.Requests);
        Assert.Equal((PrintSizing.Percent, 90.0, PrintSides.LongEdge, PrintColor.Grayscale), (request.Sizing, request.Percent, request.Sides, request.Color));
        Assert.Equal([sizes[1], sizes[0]], printing.PrintedSizes[0]); // the last page first
        Assert.False(File.Exists(request.PdfPath));

        // File → Print using system dialog: no dialog of SalPDF, only the page chosen there.
        Assert.True(viewModel.HasSystemPrintDialog);
        var dialogs = ui.Dialogs.Count;
        await document.PrintWithSystemDialogCommand.ExecuteAsync(null);
        Assert.Equal(dialogs, ui.Dialogs.Count);
        Assert.Equal([5], printing.Requests[1].Setup!.Settings);
        Assert.Equal([sizes[document.CurrentIndex]], printing.PrintedSizes[1]);
        Assert.Equal(PrintSizing.Fit, printing.Requests[1].Sizing); // not the size of the paper

        printing.System = null; // cancelled
        await document.PrintWithSystemDialogCommand.ExecuteAsync(null);
        Assert.Equal(2, printing.Requests.Count);
        Assert.Empty(ui.Messages);
        window.Close();
        await viewModel.DisposeAsync();
    }

    private sealed class FakePrinting : IPrintService
    {
        public Dictionary<string, PrinterPaper> Papers { get; } = [];
        public SystemPrintChoice? System { get; set; }
        public List<SystemPrintStart> Starts { get; } = [];
        public List<PrintRequest> Requests { get; } = [];
        public List<List<PdfSize>> PrintedSizes { get; } = [];
        public bool IsSupported => true;
        public bool HasProperties => true;
        public bool HasSystemDialog => true;

        public Task<IReadOnlyList<PrinterInfo>> GetPrintersAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<PrinterInfo>>([new PrinterInfo("Office", true)]);

        public Task PrintAsync(PrintRequest request, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            using var engine = new MuPdfEngine();
            using var printed = engine.Open(request.PdfPath);
            PrintedSizes.Add([.. Enumerable.Range(0, printed.PageCount).Select(printed.GetPageSize)]);
            return Task.CompletedTask;
        }

        public Task<PrinterPaper?> GetPaperAsync(string printerName, PrinterSetup? setup, CancellationToken cancellationToken = default) =>
            Task.FromResult(Papers.GetValueOrDefault(printerName));

        public Task<SystemPrintChoice?> ShowSystemDialogAsync(SystemPrintStart start, nint owner)
        {
            Starts.Add(start);
            return Task.FromResult(System);
        }
    }
}
