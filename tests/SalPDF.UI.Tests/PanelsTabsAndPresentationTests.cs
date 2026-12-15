// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SalPDF.UI.Resources;
using SalPDF.UI.Services;
using SalPDF.UI.ViewModels;
using SalPDF.UI.Views;
using Xunit;
using static SalPDF.UI.Tests.TestSupport;

namespace SalPDF.UI.Tests;

/// <summary>
/// The side panel (0.28 navigation rail with pages and search), document tabs that fit the window, the hand tool by
/// default, the presentation's keys and Ctrl+wheel, the conversion progress window and the update check.
/// </summary>
public sealed class PanelsTabsAndPresentationTests
{
    [AvaloniaFact]
    public async Task Thumbnails_SmallerAndLarger_RenderAgainAndSizeThePanel()
    {
        using var temp = new TempFolder();
        var (window, viewModel) = Show(() => new FakeEngine(3));
        await viewModel.OpenPathAsync(temp.File("a.pdf"));
        var document = viewModel.SelectedDocument!;
        Assert.True(document.IsHandTool, "a document opens with the hand tool");
        await WaitUntilAsync(() => document.Pages[0].Thumbnail is not null, "the first thumbnail");
        var width = document.ThumbnailWidth;

        document.SmallerThumbnailsCommand.Execute(null);
        Assert.Equal(width - 40, document.ThumbnailWidth);
        await WaitUntilAsync(() => document.Pages[0].Thumbnail is { } t && Math.Abs(t.Size.Width - document.ThumbnailWidth) < 2,
            "the thumbnail at the smaller size (the panel used to stay blank)");
        Assert.Equal(document.ThumbnailWidth, document.Pages[0].ThumbnailWidth);
        Assert.Equal(document.ThumbnailPaneWidth, Panel(window).Bounds.Width, 0);

        document.LargerThumbnailsCommand.Execute(null);
        document.LargerThumbnailsCommand.Execute(null);
        await WaitUntilAsync(() => document.Pages[0].Thumbnail is { } t && Math.Abs(t.Size.Width - (width + 40)) < 2, "the larger thumbnail");
        Capture(window, "panel-larger");

        // Dragging the panel's edge: the thumbnails follow the panel's width, within limits.
        document.SetPanelWidth(300);
        Assert.Equal(300 - DocumentViewModel.PanelMargin, document.ThumbnailWidth);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(300, Panel(window).Bounds.Width, 0);
        document.SetPanelWidth(5000);
        Assert.Equal(DocumentViewModel.MaximumThumbnailWidth, document.ThumbnailWidth);
        await viewModel.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task SidePanel_RailShowsPagesOrSearch_AndClosesAgain()
    {
        using var temp = new TempFolder();
        var (window, viewModel) = Show(() => new FakeEngine(3));
        await viewModel.OpenPathAsync(temp.File("a.pdf"));
        var document = viewModel.SelectedDocument!;
        Assert.True(document.IsPagesPanel);

        // The quick actions act on the current page, like the ribbon's.
        await WaitUntilAsync(() => window.GetVisualDescendants().OfType<Button>().Any(b => b.Classes.Contains("quick")), "the side panel");
        var quick = window.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("quick")).ToList();
        Assert.Equal(7, quick.Count);
        quick.First(b => b.Command == document.RotateRightCommand).Command!.Execute(null);
        Assert.Equal(90, document.Session.Pages[0].Rotation);

        document.ShowPanelCommand.Execute("Search");
        Assert.True(document.IsSearchPanel);
        Assert.False(document.IsPagesPanel);
        document.SearchText = "hello";
        await document.SearchCommand.ExecuteAsync(null);
        Assert.Equal(3, document.SearchResults.Count);
        Assert.Equal(string.Format(CultureInfo.CurrentCulture, Strings.SearchResultPage, 3), document.SearchResults[2].PageText);
        Assert.Contains("hello", document.SearchResults[0].Snippet, StringComparison.Ordinal);
        Capture(window, "panel-search");

        var list = window.GetVisualDescendants().OfType<ListBox>().First(l => l.Name == "SearchList");
        list.SelectedIndex = 2;
        await WaitUntilAsync(() => document.CurrentIndex == 2, "the third page");

        document.ShowPanelCommand.Execute("Search"); // the open panel's button closes it
        Assert.False(document.ThumbnailsVisible);
        Dispatcher.UIThread.RunJobs();
        Assert.False(Panel(window).IsVisible);
        document.ShowPanelCommand.Execute("Pages");
        Assert.True(document.IsPagesPanel);
        document.ClosePanelCommand.Execute(null);
        Assert.False(document.ThumbnailsVisible);
        Assert.False(viewModel.Settings.Current.ThumbnailsVisible); // remembered for the next document
        await viewModel.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task Tabs_ManyDocumentsFitOneRowWithoutScrolling()
    {
        using var temp = new TempFolder();
        var (window, viewModel) = Show(() => new FakeEngine(1));
        for (var i = 0; i < 9; i++) await viewModel.OpenPathAsync(temp.File($"a-rather-long-document-name-number-{i}.pdf"));
        Dispatcher.UIThread.RunJobs();
        Capture(window, "tabs-nine");
        var tabs = window.GetVisualDescendants().OfType<TabControl>().First(t => t.Name == "DocumentTabs");
        var items = tabs.GetVisualDescendants().OfType<TabItem>().ToList();
        Assert.Equal(9, items.Count);
        var tops = items.Select(t => t.TranslatePoint(default, tabs)!.Value.Y).Distinct().ToList();
        Assert.Single(tops); // one row
        var right = items.Max(t => t.TranslatePoint(new Point(t.Bounds.Width, 0), tabs)!.Value.X);
        Assert.InRange(right, 0, tabs.Bounds.Width + 0.5); // all inside the window
        Assert.DoesNotContain(tabs.GetVisualDescendants().OfType<ScrollViewer>(), s => s.Extent.Width > s.Viewport.Width + 1 &&
            s.GetVisualAncestors().OfType<TabItem>().Any());
        await viewModel.DisposeAsync();
    }

    [Theory]
    [InlineData(1000, 3, 240)]  // few tabs: the widest
    [InlineData(1000, 8, 125)]  // more: they share the row
    [InlineData(1000, 30, 72)]  // too many: the narrowest
    public void TabWidth_SharesTheRow(double available, int count, double expected) =>
        Assert.Equal(expected, TabStripPanel.TabWidth(available, count, 72, 240));

    [AvaloniaFact]
    public async Task Presentation_KeysAndCtrlWheel()
    {
        using var temp = new TempFolder();
        var (_, viewModel) = Show(() => new FakeEngine(5));
        await viewModel.OpenPathAsync(temp.File("slides.pdf"));
        var document = viewModel.SelectedDocument!;
        var show = new PresentationWindow(document) { Width = 800, Height = 600 };
        show.Show();
        Dispatcher.UIThread.RunJobs();
        // The scroll viewer having the focus used to take the arrows for itself.
        show.GetVisualDescendants().OfType<ScrollViewer>().First().Focus();

        Press(show, PhysicalKey.ArrowRight);
        Assert.Equal(1, show.PageIndex);
        Press(show, PhysicalKey.ArrowDown);
        Assert.Equal(2, show.PageIndex);
        Press(show, PhysicalKey.ArrowLeft);
        Press(show, PhysicalKey.ArrowUp);
        Assert.Equal(0, show.PageIndex);
        Press(show, PhysicalKey.End);
        Assert.Equal(4, show.PageIndex);
        Press(show, PhysicalKey.Home);
        Assert.Equal(0, show.PageIndex);

        var middle = new Point(400, 300);
        show.MouseWheel(middle, new Vector(0, 1), RawInputModifiers.Control);
        Dispatcher.UIThread.RunJobs();
        Assert.True(show.Zoom > 1, "Ctrl+wheel up zooms in");
        show.MouseWheel(middle, new Vector(0, -1), RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(0, show.PageIndex); // zoomed in, the wheel scrolls instead of turning the page
        show.MouseWheel(middle, new Vector(0, -1), RawInputModifiers.Control);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(1, show.Zoom);
        show.MouseWheel(middle, new Vector(0, -1), RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(1, show.PageIndex);

        show.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.False(show.IsVisible);
        Assert.Equal(1, document.CurrentIndex); // the viewer goes to the page shown last
        await viewModel.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task Presentation_ZoomedPage_IsDraggedLikeTheHandTool_AndAClickStillTurnsThePage()
    {
        using var temp = new TempFolder();
        var (_, viewModel) = Show(() => new FakeEngine(3));
        await viewModel.OpenPathAsync(temp.File("slides.pdf"));
        var document = viewModel.SelectedDocument!;
        var show = new PresentationWindow(document) { Width = 800, Height = 600 };
        show.Show();
        Dispatcher.UIThread.RunJobs();
        var middle = new Point(400, 300);
        for (var i = 0; i < 4; i++) show.MouseWheel(middle, new Vector(0, 1), RawInputModifiers.Control);
        await WaitUntilAsync(() =>
        {
            Dispatcher.UIThread.RunJobs();
            var scroller = show.GetVisualDescendants().OfType<ScrollViewer>().First();
            return scroller.Extent.Height > scroller.Viewport.Height + 10;
        }, "the zoomed page is taller than the screen");
        var before = show.Offset;

        // Drag up and left: the page follows the hand, so the view moves down and right.
        show.MouseDown(middle, MouseButton.Left);
        show.MouseMove(new Point(380, 280));
        show.MouseMove(new Point(300, 200));
        show.MouseUp(new Point(300, 200), MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(0, show.PageIndex); // a drag does not turn the page
        Assert.True(show.Offset.Y > before.Y + 50, $"dragged down: {before} -> {show.Offset}");

        // The page never leaves the screen: dragging far beyond the edge stops at the edge.
        show.PanTo(new Vector(-500, -500));
        Assert.Equal(new Vector(0, 0), show.Offset);

        // A click without moving still turns the page (and resets the zoom).
        show.MouseDown(middle, MouseButton.Left);
        show.MouseUp(middle, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(1, show.PageIndex);
        Assert.Equal(1, show.Zoom);
        show.Close();
        await viewModel.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task Presentation_RightClickMenu_TurnsTheMouseIntoARedLaserDot()
    {
        using var temp = new TempFolder();
        var (_, viewModel) = Show(() => new FakeEngine(3));
        await viewModel.OpenPathAsync(temp.File("slides.pdf"));
        var document = viewModel.SelectedDocument!;
        var show = new PresentationWindow(document) { Width = 800, Height = 600 };
        show.Show();
        Dispatcher.UIThread.RunJobs();

        // The right button opens the menu (it no longer turns the page back).
        show.MouseDown(new Point(400, 300), MouseButton.Right);
        show.MouseUp(new Point(400, 300), MouseButton.Right);
        Dispatcher.UIThread.RunJobs();
        Assert.True(show.Menu.IsOpen, "the right button opens the menu");
        Assert.Equal(0, show.PageIndex);
        var laser = show.Menu.Items.OfType<MenuItem>().First(i => Equals(i.Header, Strings.LaserPointer));
        laser.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        show.Menu.Close();
        Dispatcher.UIThread.RunJobs();
        Assert.True(show.IsLaser);
        Assert.True(laser.IsChecked);

        // The dot follows the pointer, centred on it.
        show.MouseMove(new Point(250, 120));
        Dispatcher.UIThread.RunJobs();
        Assert.True(show.LaserDot.IsVisible);
        Assert.Equal(250 - PresentationWindow.LaserSize / 2, Canvas.GetLeft(show.LaserDot));
        Assert.Equal(120 - PresentationWindow.LaserSize / 2, Canvas.GetTop(show.LaserDot));
        Assert.True(show.LaserDot.BoxShadow[0].Color.R > 200, "a red glow");

        // A click still turns the page with the laser on.
        show.MouseDown(new Point(250, 120), MouseButton.Left);
        show.MouseUp(new Point(250, 120), MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(1, show.PageIndex);

        // Esc puts the arrow back first, then ends the show; Ctrl+L switches the laser on and off.
        show.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.False(show.IsLaser);
        Assert.False(show.LaserDot.IsVisible);
        Assert.True(show.IsVisible);
        show.KeyPressQwerty(PhysicalKey.L, RawInputModifiers.Control);
        Assert.True(show.IsLaser);
        show.KeyPressQwerty(PhysicalKey.A, RawInputModifiers.Control);
        Assert.False(show.IsLaser);
        show.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.False(show.IsVisible);
        await viewModel.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task DroppedFiles_OpenAsTabs_FromAnywhereInTheWindow()
    {
        using var temp = new TempFolder();
        var (window, viewModel) = Show(() => new FakeEngine(2));
        Dispatcher.UIThread.RunJobs();
        var files = new Avalonia.Input.DataTransfer();
        files.Add(await DroppedFile(window, temp.File("a.pdf")));
        files.Add(await DroppedFile(window, temp.File("notes.txt", "x")));
        // Over the welcome page: the hint shows, and the drop opens the PDF.
        var at = new Point(500, 400);
        window.DragDrop(at, Avalonia.Input.Raw.RawDragEventType.DragEnter, files, DragDropEffects.Copy);
        Dispatcher.UIThread.RunJobs();
        Assert.True(window.GetVisualDescendants().OfType<Border>().First(b => b.Name == "DropHint").IsVisible, "the drop hint");
        window.DragDrop(at, Avalonia.Input.Raw.RawDragEventType.Drop, files, DragDropEffects.Copy);
        await WaitUntilAsync(() => viewModel.Documents.Count == 1, "the dropped PDF to open");
        Assert.False(window.GetVisualDescendants().OfType<Border>().First(b => b.Name == "DropHint").IsVisible);
        Assert.Equal(string.Format(CultureInfo.CurrentCulture, Strings.NotAPdf, "notes.txt"), viewModel.Status);

        // Over an open document too.
        var second = new Avalonia.Input.DataTransfer();
        second.Add(await DroppedFile(window, temp.File("b.pdf")));
        window.DragDrop(at, Avalonia.Input.Raw.RawDragEventType.DragEnter, second, DragDropEffects.Copy);
        window.DragDrop(at, Avalonia.Input.Raw.RawDragEventType.Drop, second, DragDropEffects.Copy);
        await WaitUntilAsync(() => viewModel.Documents.Count == 2, "the second dropped PDF to open");
        await viewModel.DisposeAsync();
    }

    /// <summary>A file on disk as drag-and-drop hands it over.</summary>
    private static async Task<Avalonia.Input.DataTransferItem> DroppedFile(TopLevel top, string path) =>
        Avalonia.Input.DataTransferItem.CreateFile(await top.StorageProvider.TryGetFileFromPathAsync(new Uri(path))
            ?? throw new InvalidOperationException("no storage provider"));

    [AvaloniaFact]
    public async Task IconButtons_ShowTheirNameAndShortcutOnHover()
    {
        var (window, viewModel) = Show(() => new FakeEngine(1));
        Dispatcher.UIThread.RunJobs();
        // Button covers ToggleButton and DropDownButton.
        var buttons = window.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("rb") || b.Classes.Contains("small")).ToList();
        var present = buttons.First(b => b.Classes.Contains("present"));
        var hint = Hint.Text(present)!;
        Assert.Contains(Strings.Presentation, hint, StringComparison.Ordinal);
        Assert.Contains(Strings.PresentationTip, hint, StringComparison.Ordinal);
        Assert.EndsWith("F5", hint, StringComparison.Ordinal);
        // Every visible icon button has a hint, on itself or on the icon shown (the ribbon chevron).
        Assert.All(buttons.Where(b => b.IsEffectivelyVisible), b => Assert.False(string.IsNullOrWhiteSpace(
            Hint.Text(b) ?? b.GetVisualDescendants().OfType<Control>().Where(c => c.IsEffectivelyVisible).Select(Hint.Text).FirstOrDefault(t => t is not null)),
            $"{b.Name} {b.Command} has a hint"));
        var chevron = window.FindControl<Button>("RibbonToggle")!.GetVisualDescendants().OfType<IconLabel>().First(c => c.IsEffectivelyVisible);
        Assert.EndsWith("Ctrl F1", Hint.Text(chevron)!.Replace("⌃", "Ctrl", StringComparison.Ordinal), StringComparison.Ordinal);
        var save = buttons.First(b => Hint.GetKeys(b) == "Ctrl+S");
        Assert.Contains("Ctrl S", Hint.Text(save)!.Replace("⌃", "Ctrl", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Equal(["Ctrl", "+"], Hint.KeyCaps("Ctrl+OemPlus").Select(k => k.Replace("⌃", "Ctrl", StringComparison.Ordinal)));
        Assert.Equal(["Ctrl", "0"], Hint.KeyCaps("Ctrl+D0").Select(k => k.Replace("⌃", "Ctrl", StringComparison.Ordinal)));
        await viewModel.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task Ribbon_PresentationStandsOut_AndConvertCreatesPdfsWithoutADocument()
    {
        var (window, viewModel) = Show(() => new FakeEngine(1));
        var present = Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants(window).OfType<Button>().Where(b => b.Classes.Contains("present")).Distinct().ToList();
        Assert.Equal(2, present.Count); // Home and View
        var createFrom = window.FindControl<StackPanel>("CreateFromPanel")!;
        var buttons = createFrom.Children.OfType<Button>().ToList();
        Assert.Equal(["word", "powerpoint", "excel", "images", null], buttons.Select(b => (string?)b.CommandParameter));
        Assert.All(buttons[..^1], b => Assert.Same(viewModel.CreatePdfCommand, b.Command));
        Assert.Same(viewModel.EbookToPdfCommand, buttons[^1].Command); // From EPUB has options of its own
        Assert.True(createFrom.IsEffectivelyEnabled, "Create PDF works without an open document");
        await viewModel.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task Conversion_ProgressWindowClosesEvenWhenItFails()
    {
        using var temp = new TempFolder();
        var ui = new FakeInteractions { Folder = temp.Path };
        var (_, viewModel) = Show(() => new FakeEngine(2), ui); // the fake engine cannot build the conversion snapshot
        await viewModel.OpenPathAsync(temp.File("report.pdf"));
        await viewModel.SelectedDocument!.ConvertToImagesCommand.ExecuteAsync(null);
        var (progress, open) = Assert.Single(ui.ProgressWindows);
        Assert.False(open);
        Assert.Equal(Strings.StatusConverting, progress.Title);
        Assert.Single(ui.Messages); // the failure is explained
        Assert.False(viewModel.SelectedDocument.IsBusy);
        await viewModel.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task RealEngine_Conversion_ShowsAProgressWindowUntilItEnds()
    {
        if (!SalPDF.Engine.MuPdf.MuPdfEngine.IsAvailable)
        {
            Assert.False(Environment.GetEnvironmentVariable("SALPDF_REQUIRE_MUPDF") == "1", "salpdf_mupdf missing");
            Assert.Skip("Native salpdf_mupdf library not found.");
        }
        using var temp = new TempFolder();
        var output = Directory.CreateDirectory(Path.Combine(temp.Path, "out")).FullName;
        var ui = new FakeInteractions { Folder = output };
        var (_, viewModel) = Show(() => new SalPDF.Engine.MuPdf.MuPdfEngine(), ui);
        await viewModel.OpenPathAsync(temp.File("report.pdf", MainWindowTests.MinimalPdf));
        var document = viewModel.SelectedDocument!;
        await document.ConvertToImagesCommand.ExecuteAsync(null);
        var (progress, open) = Assert.Single(ui.ProgressWindows);
        Assert.False(open);
        Assert.Equal($"report.pdf → {output}", progress.Detail);
        await WaitUntilAsync(() => progress.Value > 0.99, $"the last progress report ({string.Join(" / ", ui.Messages)})");
        Assert.True(progress.CanCancel);
        Assert.Equal(document.Pages.Count, Directory.GetFiles(output, "*.png").Length);
        await viewModel.DisposeAsync();
    }

    [AvaloniaFact]
    public void ProgressWindow_CancelStopsOnce()
    {
        var cancelled = 0;
        var progress = new ProgressViewModel("Converting…", "a.pdf", () => cancelled++);
        Assert.True(progress.IsIndeterminate);
        progress.Report(0.42);
        Assert.False(progress.IsIndeterminate);
        Assert.Equal(string.Format(CultureInfo.CurrentCulture, "{0:0} %", 42), progress.PercentText);
        progress.CancelCommand.Execute(null);
        Assert.False(progress.CancelCommand.CanExecute(null));
        Assert.Equal(1, cancelled);
        Assert.Equal(Strings.Cancelling, progress.Detail);
    }

    [AvaloniaTheory]
    [InlineData(UpdateCheckStatus.UpToDate, false)]
    [InlineData(UpdateCheckStatus.Available, true)]
    public async Task UpdateCheck_AnswersInAMessage(UpdateCheckStatus status, bool asks)
    {
        var ui = new FakeInteractions { Confirm = false };
        var updates = new FakeUpdates(new UpdateCheckResult(status, status == UpdateCheckStatus.Available ? "9.9.9" : null));
        var (_, viewModel) = Show(() => new FakeEngine(1), ui, configure: s => s with { Updates = updates });
        await viewModel.CheckForUpdatesCommand.ExecuteAsync(null);
        var message = Assert.Single(ui.Messages);
        if (asks)
        {
            Assert.Equal(string.Format(CultureInfo.CurrentCulture, Strings.UpdateAvailableAsk, "9.9.9", MainWindowViewModel.AppVersion), message);
            Assert.True(viewModel.IsUpdateAvailable);
            Assert.Equal(0, updates.Installs); // declined
        }
        else Assert.Equal(string.Format(CultureInfo.CurrentCulture, Strings.UpdateUpToDateVersion, MainWindowViewModel.AppVersion), message);
        await viewModel.DisposeAsync();
    }

    [AvaloniaFact]
    public void UpdateMessage_NamesNoNumber_WhenBothReadTheSame()
    {
        // A newer test build of this release reads the same ("0.29"), so the message only says a new version is there.
        var sameRelease = MainWindowViewModel.AppFullVersion.Split('-')[0] + "-ci.99999";
        Assert.Equal(Strings.UpdateAvailableNewAsk, MainWindowViewModel.UpdateMessage(sameRelease, ask: true));
        Assert.Equal(Strings.UpdateAvailableNew, MainWindowViewModel.UpdateMessage(sameRelease, ask: false));
        Assert.Equal(string.Format(CultureInfo.CurrentCulture, Strings.UpdateAvailableAsk, "9.9", MainWindowViewModel.AppVersion),
            MainWindowViewModel.UpdateMessage("9.9.0-ci.3", ask: true));
        Assert.Equal(string.Format(CultureInfo.CurrentCulture, Strings.UpdateAvailable, "9.9"), MainWindowViewModel.UpdateMessage("9.9.0", ask: false));
    }

    [AvaloniaFact]
    public async Task UpdateCheck_FailureIsExplained()
    {
        var ui = new FakeInteractions();
        var (_, viewModel) = Show(() => new FakeEngine(1), ui, configure: s => s with { Updates = new FakeUpdates(null) });
        await viewModel.CheckForUpdatesCommand.ExecuteAsync(null);
        Assert.Equal(string.Format(CultureInfo.CurrentCulture, Strings.UpdateCheckFailed, "offline"), Assert.Single(ui.Messages));
        await viewModel.DisposeAsync();
    }

    private sealed class FakeUpdates(UpdateCheckResult? result) : IUpdateService
    {
        public int Installs { get; private set; }
        public bool IsInstalled => true;

        public Task<UpdateCheckResult> CheckAsync(CancellationToken cancellationToken = default) =>
            result is null ? throw new HttpRequestException("offline") : Task.FromResult(result);

        public Task DownloadAndRestartAsync(IProgress<int> progress, CancellationToken cancellationToken = default)
        {
            Installs++;
            return Task.CompletedTask;
        }
    }

    private static DockPanel Panel(Window window) =>
        window.GetVisualDescendants().OfType<DockPanel>().First(p => p.Name == "SidePanelHost");

    private static void Press(Window window, PhysicalKey key)
    {
        window.KeyPressQwerty(key, RawInputModifiers.None);
        window.KeyReleaseQwerty(key, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
    }
}
