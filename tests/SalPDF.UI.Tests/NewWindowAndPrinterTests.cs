// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SalPDF.Engine.MuPdf;
using SalPDF.UI.Resources;
using SalPDF.UI.Services;
using SalPDF.UI.ViewModels;
using SalPDF.UI.Views;
using Xunit;
using static SalPDF.UI.Tests.TestSupport;

namespace SalPDF.UI.Tests;

/// <summary>A document tab moved to a window of its own, and the printer's own properties in the print dialog.</summary>
public sealed class NewWindowAndPrinterTests
{
    private static List<TabItem> Tabs(Window window) =>
        [.. window.GetVisualDescendants().OfType<TabControl>().First(t => t.Name == "DocumentTabs").GetVisualDescendants().OfType<TabItem>()];

    private static void DoubleClick(Window window, Visual target, double x)
    {
        var at = target.TranslatePoint(new Point(x, target.Bounds.Height / 2), window)!.Value;
        for (var i = 0; i < 2; i++)
        {
            window.MouseDown(at, MouseButton.Left);
            window.MouseUp(at, MouseButton.Left);
        }
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>A window whose own code opens the new windows; dialogs are not used.</summary>
    private static async Task<(MainWindow Window, MainWindowViewModel ViewModel, DocumentViewModel[] Documents)> OpenAsync(TempFolder temp, int count)
    {
        var (window, viewModel) = Show(() => new FakeEngine(6));
        viewModel.Interactions = window;
        for (var i = 0; i < count; i++) await viewModel.OpenPathAsync(temp.File($"document-{i}.pdf"));
        Dispatcher.UIThread.RunJobs();
        return (window, viewModel, [.. viewModel.Documents]);
    }

    [AvaloniaFact]
    public async Task DoubleClickOnATab_MovesTheDocumentWithItsChangesToItsOwnWindow()
    {
        using var temp = new TempFolder();
        var (window, viewModel, documents) = await OpenAsync(temp, 3);
        var moved = documents[1];
        viewModel.SelectedDocument = moved;
        await WaitUntilAsync(() => moved.Pages[0].Image is not null, "the first page");
        moved.RotateRightCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        moved.GoToPageNumber("4");
        await WaitUntilAsync(() => moved.CurrentIndex == 3 && moved.Pages[3].Image is not null, "the fourth page");
        var zoom = moved.Zoom;

        DoubleClick(window, Tabs(window)[1], 40);
        await WaitUntilAsync(() => !ReferenceEquals(moved.Owner, viewModel), "the new window");

        Assert.Equal([documents[0], documents[2]], viewModel.Documents);
        Assert.Equal(documents[2], viewModel.SelectedDocument);
        var next = Assert.IsType<MainWindow>(moved.Owner.Interactions);
        Assert.NotSame(window, next);
        Assert.True(next.IsVisible);
        Assert.Equal([moved], next.ViewModel.Documents);
        Assert.Contains("document-1", next.Title, StringComparison.Ordinal);
        await WaitUntilAsync(() => moved.Pages[3].Image is not null && documents[2].Pages[0].Image is not null, "the pages in both windows");
        Assert.Equal(3, moved.CurrentIndex);
        Assert.True(moved.Session.IsModified);
        Capture(next, "new-window");
        Capture(window, "new-window-left");

        // Undo still works there, and the first window's end does not take the document with it.
        moved.UndoCommand.Execute(null);
        Assert.False(moved.Session.IsModified);
        Assert.True(moved.Zoom > zoom, "no wide page any more: the width fits the upright pages again");
        window.Close();
        Dispatcher.UIThread.RunJobs();
        moved.GoToPageNumber("6");
        await WaitUntilAsync(() => moved.Pages[5].Image is not null, "a page after the first window closed");
        next.Close();
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>The panel of the window left lets go of the thumbnails only after the new window shows them.</summary>
    [AvaloniaFact]
    public async Task TheThumbnails_ComeAlongToAnotherWindow_AndBack()
    {
        using var temp = new TempFolder();
        var (window, viewModel, documents) = await OpenAsync(temp, 2);
        var moved = documents[1];
        viewModel.SelectedDocument = moved;
        await WaitUntilAsync(() => moved.Pages[0].Thumbnail is not null && moved.Pages[1].Thumbnail is not null, "the thumbnails");

        viewModel.MoveToNewWindowCommand.Execute(moved);
        var next = Assert.IsType<MainWindow>(moved.Owner.Interactions);
        Assert.NotSame(window, next);
        await ShowsThumbnailsAsync(next, moved);
        await ShowsThumbnailsAsync(window, documents[0]);
        Capture(next, "new-window-thumbnails");

        next.JoinInto(window);
        Assert.Same(viewModel, moved.Owner);
        await ShowsThumbnailsAsync(window, moved);
        Capture(window, "joined-window-thumbnails");

        // And the other tab, there and back.
        viewModel.SelectedDocument = documents[0];
        await ShowsThumbnailsAsync(window, documents[0]);
        viewModel.SelectedDocument = moved;
        await ShowsThumbnailsAsync(window, moved);
        window.Close();
        Dispatcher.UIThread.RunJobs();
    }

    private static async Task ShowsThumbnailsAsync(Window window, DocumentViewModel document)
    {
        // Long enough for whatever the other panel still does.
        for (var i = 0; i < 10; i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }
        var list = window.GetVisualDescendants().OfType<ListBox>().First(l => l.Name == "Thumbnails" && l.IsEffectivelyVisible);
        var pages = list.GetRealizedContainers().Select(c => c.DataContext).OfType<PageViewModel>().ToList();
        Assert.NotEmpty(pages);
        Assert.All(pages, p => Assert.Contains(p, document.Pages));
        await WaitUntilAsync(() => pages.All(p => p.Thumbnail is not null), $"the thumbnails of {document.Header}", 3000);
    }

    [AvaloniaFact]
    public async Task SwitchingTabs_ComesBackToThePageThatWasShown()
    {
        using var temp = new TempFolder();
        var (window, viewModel, documents) = await OpenAsync(temp, 2);
        var first = documents[0];
        viewModel.SelectedDocument = first;
        await WaitUntilAsync(() => first.Pages[0].Image is not null, "the first page");
        first.GoToPageNumber("4");
        await WaitUntilAsync(() => first.Pages[3].Image is not null, "the fourth page");
        viewModel.SelectedDocument = documents[1];
        await WaitUntilAsync(() => documents[1].Pages[0].Image is not null, "the other document");
        Assert.Equal(0, documents[1].CurrentIndex);
        viewModel.SelectedDocument = first;
        await WaitUntilAsync(() => first.Pages[3].Image is not null, "the fourth page again");
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(3, first.CurrentIndex);
        Assert.NotNull(first.Pages[3].Image);
        window.Close();
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public async Task RightClickMenuAndShortcut_MoveTheDocument_ButNotTheOnlyOne()
    {
        using var temp = new TempFolder();
        var (window, viewModel, documents) = await OpenAsync(temp, 3);

        // The menu of a tab that is not the selected one acts on that tab.
        var menu = Tabs(window)[0].GetVisualDescendants().OfType<DockPanel>().First(p => p.ContextMenu is not null).ContextMenu!;
        menu.Open();
        Dispatcher.UIThread.RunJobs();
        var item = menu.Items.OfType<MenuItem>().First(m => Equals(m.Header, Strings.MoveToNewWindow));
        Assert.True(item.IsEffectivelyEnabled);
        item.Command!.Execute(item.CommandParameter);
        menu.Close();
        await WaitUntilAsync(() => !ReferenceEquals(documents[0].Owner, viewModel), "the document of the menu");
        Assert.Equal(documents[2], viewModel.SelectedDocument); // still the one that was shown

        window.KeyPressQwerty(PhysicalKey.M, RawInputModifiers.Control);
        await WaitUntilAsync(() => !ReferenceEquals(documents[2].Owner, viewModel), "the document of the shortcut");
        Assert.Equal([documents[1]], viewModel.Documents);

        // A window with one document has nothing to take out.
        Assert.False(viewModel.MoveToNewWindowCommand.CanExecute(documents[1]));
        DoubleClick(window, Tabs(window)[0], 40);
        await Task.Delay(50, TestContext.Current.CancellationToken);
        Dispatcher.UIThread.RunJobs();
        Assert.Same(viewModel, documents[1].Owner);
        foreach (var w in documents.Select(d => (MainWindow)d.Owner.Interactions!)) w.Close();
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public async Task DoubleClickOnTheCloseButton_OpensNoWindow()
    {
        using var temp = new TempFolder();
        var ui = new FakeInteractions();
        var (window, viewModel) = Show(() => new FakeEngine(1), ui);
        for (var i = 0; i < 4; i++) await viewModel.OpenPathAsync(temp.File($"document-{i}.pdf"));
        Dispatcher.UIThread.RunJobs();
        var close = Tabs(window)[0].GetVisualDescendants().OfType<Button>().First();
        DoubleClick(window, close, close.Bounds.Width / 2);
        await WaitUntilAsync(() => viewModel.Documents.Count < 4, "a tab closed");
        Assert.Empty(ui.NewWindows);
        await viewModel.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task Print_UsesWhatWasChosenInThePrintersProperties()
    {
        if (!MuPdfEngine.IsAvailable)
        {
            Assert.False(Environment.GetEnvironmentVariable("SALPDF_REQUIRE_MUPDF") == "1", "salpdf_mupdf missing");
            Assert.Skip("Native salpdf_mupdf library not found.");
        }
        using var temp = new TempFolder();
        var printing = new FakePrinting();
        var dialogs = 0;
        var ui = new FakeInteractions
        {
            Dialog = d =>
            {
                var print = (PrintDialogViewModel)d;
                if (dialogs++ == 0) print.PropertiesCommand.ExecuteAsync(null).GetAwaiter().GetResult();
                return true;
            },
        };
        var (_, viewModel) = Show(() => new MuPdfEngine(), ui, configure: s => s with { Printing = printing });
        await viewModel.OpenPathAsync(temp.File("a.pdf", MainWindowTests.MinimalPdf));
        var document = viewModel.SelectedDocument!;

        await document.PrintCommand.ExecuteAsync(null);
        var request = Assert.Single(printing.Requests);
        Assert.Equal([7], request.Setup!.Settings);
        Assert.Equal(3, request.Copies); // set in the driver's window

        // The next print of the document starts with the same choices.
        await document.PrintCommand.ExecuteAsync(null);
        Assert.Equal([7], printing.Requests[1].Setup!.Settings);
        await viewModel.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task PrintDialog_PropertiesPerPrinter_CancelAndErrors()
    {
        var printing = new FakePrinting();
        var dialog = new PrintDialogViewModel([new PrinterInfo("Office", true), new PrinterInfo("Home", false)], 4, 0, printing);
        var window = new DialogWindow(dialog);
        window.Show();
        Dispatcher.UIThread.RunJobs();
        var button = window.GetVisualDescendants().OfType<Button>().First(b => b.Name == "PrinterProperties");
        Assert.True(button.IsEffectivelyVisible);

        printing.Answer = null; // cancelled
        await dialog.PropertiesCommand.ExecuteAsync(null);
        Assert.False(dialog.HasSetup);

        printing.Answer = new PrinterSetup([1], null);
        window.KeyPressQwerty(PhysicalKey.P, RawInputModifiers.Alt);
        await WaitUntilAsync(() => dialog.HasSetup, "Alt+P");
        Assert.Equal(1, dialog.Copies);
        Capture(window, "dialog-print-properties");

        dialog.Printer = dialog.Printers[1];
        Assert.False(dialog.HasSetup); // the other printer keeps its defaults
        printing.Error = new InvalidOperationException("offline");
        await dialog.PropertiesCommand.ExecuteAsync(null);
        Assert.Contains("offline", dialog.PropertiesProblem, StringComparison.Ordinal);
        Assert.True(dialog.CanAccept); // printing with the defaults still works
        dialog.Printer = dialog.Printers[0];
        Assert.Null(dialog.PropertiesProblem);
        Assert.True(dialog.HasSetup);
        window.Close();

        Assert.False(new PrintDialogViewModel([new PrinterInfo("Office", true)], 4, 0, new NoPrintService()).HasProperties);
    }

    private sealed class FakePrinting : IPrintService
    {
        public List<PrintRequest> Requests { get; } = [];
        public PrinterSetup? Answer { get; set; } = new([7], 3);
        public Exception? Error { get; set; }
        public bool IsSupported => true;
        public bool HasProperties => true;

        public Task<IReadOnlyList<PrinterInfo>> GetPrintersAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<PrinterInfo>>([new PrinterInfo("Office", true)]);

        public Task PrintAsync(PrintRequest request, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            return Task.CompletedTask;
        }

        public Task<PrinterSetup?> ShowPropertiesAsync(string printerName, PrinterSetup? current, int copies, nint owner) =>
            Error is null ? Task.FromResult(Answer) : Task.FromException<PrinterSetup?>(Error);
    }
}
