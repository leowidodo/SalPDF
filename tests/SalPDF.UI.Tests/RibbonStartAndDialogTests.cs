// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SalPDF.Core.Editing;
using SalPDF.UI.Resources;
using SalPDF.UI.Services;
using SalPDF.UI.ViewModels;
using SalPDF.UI.Views;
using Xunit;
using static SalPDF.UI.Tests.TestSupport;

namespace SalPDF.UI.Tests;

/// <summary>
/// The window's top row (File, the ribbon tabs and, rightmost, Help in one line, the ribbon hidden or shown), clearing a search,
/// the quick page actions moving to the rail, the side-by-side start page, the dialogs and About.
/// </summary>
public sealed class RibbonStartAndDialogTests
{
    [AvaloniaFact]
    public async Task Ribbon_TabsShareTheMenuRow_AndTheRibbonHidesAndShows()
    {
        using var temp = new TempFolder();
        var settings = new SettingsStore(temp.Path, NullLog.Instance);
        settings.Load();
        var (window, viewModel) = Show(() => new FakeEngine(1), settings: settings);
        var tabs = window.FindControl<TabStrip>("RibbonTabs")!;
        var menu = window.GetVisualDescendants().OfType<Menu>().First();
        var body = window.FindControl<Border>("RibbonBody")!;
        var pages = window.FindControl<Panel>("Ribbon")!;

        // One row: the tabs sit right of File, at the same height; Help is the rightmost item of the row.
        var tabsAt = tabs.TranslatePoint(default, window)!.Value;
        var menuAt = menu.TranslatePoint(default, window)!.Value;
        Assert.True(tabsAt.X > menuAt.X + menu.Bounds.Width - 1, "the tabs follow the menu");
        Assert.InRange(tabsAt.Y + tabs.Bounds.Height / 2 - (menuAt.Y + menu.Bounds.Height / 2), -3, 3);
        Assert.Equal(6, tabs.ItemCount);
        var help = window.FindControl<Menu>("HelpMenu")!;
        var helpAt = help.TranslatePoint(default, window)!.Value;
        foreach (var other in new Control[] { window.FindControl<Button>("RibbonToggle")!, window.FindControl<Button>("LanguageButton")!, tabs })
            Assert.True(helpAt.X >= other.TranslatePoint(default, window)!.Value.X + other.Bounds.Width - 1, $"Help right of {other.Name}");
        Assert.InRange(window.Bounds.Width - (helpAt.X + help.Bounds.Width), 0, 16);
        Assert.InRange(helpAt.Y + help.Bounds.Height / 2 - (menuAt.Y + menu.Bounds.Height / 2), -3, 3);

        // A tab shows its own commands.
        tabs.SelectedIndex = 3;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal([false, false, false, true, false, false], pages.Children.Select(c => c.IsVisible));
        Capture(window, "ribbon-convert");

        // The chevron hides the commands (remembered); a click on a tab shows them again.
        var toggle = window.FindControl<Button>("RibbonToggle")!;
        Click(window, Center(window, toggle));
        Assert.False(viewModel.IsRibbonExpanded);
        Assert.False(body.IsVisible);
        Assert.True(settings.Current.RibbonCollapsed);
        Capture(window, "ribbon-hidden");
        var home = tabs.GetVisualDescendants().OfType<TabStripItem>().First();
        Click(window, Center(window, home));
        Assert.True(viewModel.IsRibbonExpanded);
        Assert.True(body.IsVisible);
        Assert.Equal(0, tabs.SelectedIndex);
        Assert.False(settings.Current.RibbonCollapsed);

        // Ctrl+F1 hides and shows it too.
        window.KeyPressQwerty(PhysicalKey.F1, RawInputModifiers.Control);
        Assert.False(body.IsVisible);
        window.KeyPressQwerty(PhysicalKey.F1, RawInputModifiers.Control);
        Assert.True(body.IsVisible);

        // The next window starts the way the last one was left.
        viewModel.IsRibbonExpanded = false;
        await viewModel.DisposeAsync();
        var reloaded = new SettingsStore(temp.Path, NullLog.Instance);
        reloaded.Load();
        var (_, next) = Show(() => new FakeEngine(1), settings: reloaded);
        Assert.False(next.IsRibbonExpanded);
        await next.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task Search_TheClearButtonEmptiesTheBoxAndTheHits()
    {
        using var temp = new TempFolder();
        var (window, viewModel) = Show(() => new FakeEngine(3));
        await viewModel.OpenPathAsync(temp.File("a.pdf"));
        var document = viewModel.SelectedDocument!;
        var box = window.FindControl<TextBox>("SearchBox")!;
        var clear = window.FindControl<Button>("SearchClear")!;
        Assert.False(clear.IsVisible);

        document.SearchText = "hello";
        await document.FindNextCommand.ExecuteAsync(null);
        await WaitUntilAsync(() => document.SearchStatus.Length > 0 && document.Pages[0].SearchRects.Count > 0, "the hits");
        Dispatcher.UIThread.RunJobs();
        Assert.True(clear.IsVisible);
        Capture(window, "search-clear");

        clear.Command!.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("", document.SearchText);
        Assert.Equal("", document.SearchStatus);
        Assert.Empty(document.SearchResults);
        Assert.All(document.Pages, p => Assert.Empty(p.SearchRects));
        Assert.False(clear.IsVisible);

        // A narrow window has only a search button: the box then takes the place of the tabs until it is left.
        var tabs = window.FindControl<TabStrip>("RibbonTabs")!;
        window.Width = 660;
        Dispatcher.UIThread.RunJobs();
        Assert.False(box.IsEffectivelyVisible);
        Click(window, Center(window, window.FindControl<Button>("SearchButton")!));
        Dispatcher.UIThread.RunJobs();
        Assert.True(box.IsEffectivelyVisible && box.IsFocused);
        Assert.False(tabs.IsVisible);
        Capture(window, "search-narrow");
        window.FindControl<TextBox>("PageBox")!.Focus();
        Dispatcher.UIThread.RunJobs();
        Assert.True(tabs.IsVisible);
        window.Width = 1000;
        Dispatcher.UIThread.RunJobs();
        Assert.True(box.IsEffectivelyVisible);

        // Escape in the box clears it too.
        document.SearchText = "Page";
        box.Focus();
        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Assert.Equal("", document.SearchText);
        await viewModel.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task StartPage_ATaskAsksForThePdf_OpensIt_AndStarts()
    {
        using var temp = new TempFolder();
        var ui = new FakeInteractions();
        var (window, viewModel) = Show(() => new FakeEngine(2), ui);
        var tasks = window.FindControl<Avalonia.Controls.Primitives.UniformGrid>("StartTasks")!;
        Assert.Equal(8, tasks.Children.Count);
        Assert.All(tasks.Children, t => Assert.True(((Button)t).Command?.CanExecute(((Button)t).CommandParameter)));

        // Nothing picked: nothing happens.
        await viewModel.StartTaskCommand.ExecuteAsync("edit");
        Assert.Empty(viewModel.Documents);

        ui.PickedFiles.Enqueue([temp.File("a.pdf")]);
        await viewModel.StartTaskCommand.ExecuteAsync("edit");
        Assert.True(Assert.Single(viewModel.Documents).IsEditTool);

        // The dialog of the task opens for the document that was picked.
        ui.PickedFiles.Enqueue([temp.File("b.pdf")]);
        await viewModel.StartTaskCommand.ExecuteAsync("protect");
        Assert.Equal(2, viewModel.Documents.Count);
        await WaitUntilAsync(() => ui.Dialogs.Any(d => d is PasswordSecurityDialogViewModel), "the password dialog");
        await viewModel.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task SidePanel_QuickActionsMoveToTheRail_WhenThePanelIsNarrowOrClosed()
    {
        using var temp = new TempFolder();
        var (window, viewModel) = Show(() => new FakeEngine(2));
        await viewModel.OpenPathAsync(temp.File("a.pdf"));
        var document = viewModel.SelectedDocument!;
        await WaitUntilAsync(() => window.GetVisualDescendants().Any(b => b.Name == "PanelQuickActions"), "the side panel");
        var inPanel = window.GetVisualDescendants().OfType<Border>().First(b => b.Name == "PanelQuickActions");
        var inRail = window.GetVisualDescendants().OfType<StackPanel>().First(b => b.Name == "RailQuickActions");

        document.SetPanelWidth(DocumentView.QuickActionsPanelWidth + 60);
        Dispatcher.UIThread.RunJobs();
        Assert.True(inPanel.IsVisible);
        Assert.False(inRail.IsVisible);

        document.SetPanelWidth(DocumentViewModel.MinimumThumbnailWidth + DocumentViewModel.PanelMargin);
        Dispatcher.UIThread.RunJobs();
        Assert.False(inPanel.IsVisible);
        Assert.True(inRail.IsVisible);
        Capture(window, "panel-narrow");

        document.ThumbnailsVisible = false;
        Dispatcher.UIThread.RunJobs();
        Assert.True(inRail.IsVisible);
        var rotate = inRail.Children.OfType<Button>().First(b => b.Command == document.RotateRightCommand);
        Assert.True(rotate.IsEffectivelyEnabled);
        Capture(window, "panel-closed");
        Assert.True(DocumentView.ClosePanelWidth < DocumentViewModel.MinimumThumbnailWidth + DocumentViewModel.PanelMargin);
        await viewModel.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task StartPage_WelcomeLeft_RecentDocumentsRight()
    {
        using var temp = new TempFolder();
        var settings = new SettingsStore(temp.Path, NullLog.Instance);
        settings.Load();
        settings.AddRecent(temp.File("Laporan tahunan.pdf"));
        settings.AddRecent(temp.File("Kontrak.pdf"));
        var (window, viewModel) = Show(() => new FakeEngine(1), settings: settings);
        var grid = window.FindControl<Grid>("StartPage")!;
        var (left, right) = (grid.Children[0], grid.Children[1]);
        var leftAt = left.TranslatePoint(default, window)!.Value;
        var rightAt = right.TranslatePoint(default, window)!.Value;
        Assert.True(rightAt.X >= leftAt.X + left.Bounds.Width, "recent documents are beside the welcome");
        Assert.Equal(leftAt.Y, rightAt.Y, 1);
        Assert.True(right.Bounds.Width > left.Bounds.Width);
        Assert.Equal(2, viewModel.Recent.Count);
        Capture(window, "start-page-recent");

        // The search box filters and its ✕ clears the filter.
        viewModel.RecentFilter = "kontrak";
        Assert.Single(viewModel.Recent);
        viewModel.RecentFilter = "nothing like it";
        Assert.False(viewModel.HasRecent);
        Assert.False(viewModel.NoRecentAtAll);
        viewModel.ClearRecentFilterCommand.Execute(null);
        Assert.Equal(2, viewModel.Recent.Count);
        await viewModel.DisposeAsync();
    }

    [AvaloniaFact]
    public void Dialogs_HaveAHeaderIconAndCentredButtonsOfOneSize()
    {
        var dialogs = new (string Name, DialogViewModel Dialog)[]
        {
            ("password", new PasswordSecurityDialogViewModel { Password = "Kucing makan 3 ikan!", Confirmation = "Kucing" }),
            ("watermark", new WatermarkDialogViewModel(5, 0)),
            ("print", new PrintDialogViewModel([new PrinterInfo("Kantor", true)], 5, 0)),
            ("convert", new ConvertDialogViewModel(ConvertTarget.Excel, 5, 0, [])),
            ("split", new SplitDialogViewModel(5)),
            ("rotate-pages", new RotatePagesDialogViewModel(5, 1, [])),
            ("update", new UpdateDialogViewModel(MainWindowViewModel.UpdateMessage("9.9.0", ask: true), true,
                ["Rotate all pages or only the ones you choose", "Open a document in a window of its own", "Read e-books (EPUB)",
                 "Insert text, pictures and shapes that stay editable after the file was saved and opened again"])),
            ("older-copy", new OlderCopyDialogViewModel(new OlderCopyInfo("0.29.3", ForAllUsers: true))),
                ("store-move", new StoreMoveDialogViewModel(forAllUsers: true, showAtStart: true)),
            ("compress", new CompressDialogViewModel(4_404_019)),
            ("extract-text", new ExtractTextDialogViewModel(5, 0, [], ocrAvailable: false)),
            ("ebook", new EbookPdfDialogViewModel("Buku contoh.epub", 12)),
            ("to-epub", new PdfToEpubDialogViewModel(5, 0, [], "Buku contoh", "A. Penulis")),
        };
        foreach (var (name, dialog) in dialogs)
        {
            var window = new DialogWindow(dialog);
            window.Show();
            Dispatcher.UIThread.RunJobs();
            Capture(window, $"dialog-{name}");
            var icon = window.FindControl<IconLabel>("HeaderIcon")!;
            Assert.Same(DialogWindow.IconFor(dialog), icon.Icon);
            var buttons = window.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("dlg") && b.IsVisible).ToList();
            Assert.NotEmpty(buttons);
            foreach (var button in buttons)
            {
                Assert.Equal(Avalonia.Layout.HorizontalAlignment.Center, button.HorizontalContentAlignment);
                Assert.True(button.Bounds.Height >= 34, $"{name}: {button.Content} is {button.Bounds.Height} high");
            }
            window.Close();
        }
    }

    private static bool HasLetters(string text) => text.EnumerateRunes().Where(r => !r.IsAscii && System.Text.Rune.IsLetter(r)).All(r =>
        Avalonia.Media.FontManager.Current.TryMatchCharacter(r.Value, Avalonia.Media.FontStyle.Normal, Avalonia.Media.FontWeight.Normal,
            Avalonia.Media.FontStretch.Normal, null, null, out _));

    [AvaloniaTheory]
    [InlineData("en")]
    [InlineData("id")]
    [InlineData("zh-Hans")]
    [InlineData("ja")]
    [InlineData("es")]
    [InlineData("ru")]
    [InlineData("ar")]
    [InlineData("hi")]
    [InlineData("th")]
    public void DialogButtons_ShowTheirWholeLabel_InEachLanguage(string language)
    {
        var before = Strings.Culture;
        Strings.Culture = new System.Globalization.CultureInfo(language);
        try
        {
            var dialogs = new (string Name, DialogViewModel Dialog)[]
            {
                ("merge", new MergeDialogViewModel(() => Task.FromResult<IReadOnlyList<string>>([]), ["a.pdf", "b.pdf"])),
                ("split", new SplitDialogViewModel(5)),
                ("convert", new ConvertDialogViewModel(ConvertTarget.Word, 5, 0, [])),
                ("compress", new CompressDialogViewModel(4_404_019)),
                ("older-copy", new OlderCopyDialogViewModel(new OlderCopyInfo("0.29.3", ForAllUsers: true))),
                ("store-move", new StoreMoveDialogViewModel(forAllUsers: true, showAtStart: true)),
                ("ebook", new EbookPdfDialogViewModel("book.epub", 12)),
                ("to-epub", new PdfToEpubDialogViewModel(5, 0, [], "A book", null)),
            };
            foreach (var (name, dialog) in dialogs)
            {
                var window = new DialogWindow(dialog);
                window.Show();
                Dispatcher.UIThread.RunJobs();
                Capture(window, $"dialog-{name}-{language}");
                var labels = window.GetVisualDescendants().OfType<Button>().Where(b => b.IsVisible)
                    .SelectMany(b => b.GetVisualDescendants().OfType<TextBlock>()).Where(t => !string.IsNullOrEmpty(t.Text) && t.TextWrapping == Avalonia.Media.TextWrapping.NoWrap).ToList(); // descriptions wrap
                Assert.NotEmpty(labels);
                if (OperatingSystem.IsWindows()) Assert.All(labels, l => Assert.True(HasLetters(l.Text!))); // it has them all
                // A computer without a font for the language (Hindi on the build server) draws wide boxes: nothing to measure.
                foreach (var label in labels.Where(l => HasLetters(l.Text!)))
                {
                    var whole = new TextBlock { Text = label.Text, FontFamily = label.FontFamily, FontSize = label.FontSize, FontWeight = label.FontWeight };
                    whole.Measure(Size.Infinity);
                    Assert.True(label.Bounds.Width + 0.5 >= whole.DesiredSize.Width,
                        $"{name} ({language}): \"{label.Text}\" needs {whole.DesiredSize.Width:0.#} but has {label.Bounds.Width:0.#}");
                }
                window.Close();
            }
        }
        finally
        {
            Strings.Culture = before;
        }
    }

    [AvaloniaFact]
    public void PasswordDialog_ShowsTheStrength()
    {
        var dialog = new PasswordSecurityDialogViewModel { Password = "aaaaaaaaaaaa" };
        Assert.Equal(PasswordStrength.Weak, dialog.Strength);
        Assert.Equal(Strings.StrengthWeak, dialog.StrengthText);
        Assert.True(dialog.Bar1);
        Assert.False(dialog.Bar2);
        dialog.Password = "k8#Vq2!mZ7@pL4";
        Assert.Equal(PasswordStrength.VeryStrong, dialog.Strength);
        Assert.True(dialog.Bar4);
        Assert.Contains("AES-256", dialog.Explanation, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public void CompressDialog_LevelsFillTheSettings_AndAChangedSettingIsCustom()
    {
        var dialog = new CompressDialogViewModel(4_404_019);
        Assert.Contains("4", dialog.CurrentSize, StringComparison.Ordinal);
        Assert.True(dialog.IsBalanced);
        Assert.Equal(CompressionPresets.Balanced, dialog.Build());

        dialog.IsSmallest = true;
        Assert.Equal(CompressionPresets.Smallest, dialog.Build());
        dialog.IsLossless = true;
        Assert.Equal(CompressionPresets.Lossless, dialog.Build());
        Assert.False(dialog.ReencodeImages);

        dialog.IsHighQuality = true;
        dialog.Quality = 60;
        Assert.True(dialog.IsCustom);
        Assert.Equal(CompressionPresets.HighQuality with { JpegQuality = 60 }, dialog.Build());
        // PNG-like images only become JPEG while images are re-encoded.
        dialog.LosslessToJpeg = true;
        dialog.ReencodeImages = false;
        Assert.Equal(new SalPDF.Engine.PdfCompressionOptions { ImageDpi = 300, SubsetFonts = true }, dialog.Build());
        Assert.Null(new CompressDialogViewModel(0).CurrentSize);
    }

    [AvaloniaFact]
    public async Task ExtractText_AsksFormatAndOcr_ThenSavesNextToTheDocument()
    {
        var dialog = new ExtractTextDialogViewModel(5, 0, [], ocrAvailable: true);
        Assert.True(dialog.IsJson);
        Assert.Equal(SalPDF.Conversion.Text.OcrMode.Auto, dialog.Ocr.Value);
        dialog.IsMarkdown = true;
        Assert.Equal(SalPDF.Conversion.Text.TextExtractFormat.Markdown, dialog.Format);
        Assert.False(dialog.IsJson);
        // Without the OCR language files the choice is off and explained.
        var noOcr = new ExtractTextDialogViewModel(5, 0, [], ocrAvailable: false);
        Assert.Equal(SalPDF.Conversion.Text.OcrMode.Never, noOcr.Ocr.Value);
        Assert.True(noOcr.OcrMissing);

        using var temp = new TempFolder();
        var ui = new FakeInteractions { SaveFile = null };
        var (window, viewModel) = Show(() => new FakeEngine(2), ui);
        await viewModel.OpenPathAsync(temp.File("faktur.pdf"));
        Assert.NotNull(window.FindControl<Button>("ExtractTextButton"));
        await viewModel.SelectedDocument!.ExtractTextCommand.ExecuteAsync(null);
        Assert.IsType<ExtractTextDialogViewModel>(ui.Dialogs[^1]); // cancelled at the file picker: nothing written
        Assert.Empty(Directory.EnumerateFiles(temp.Path, "*.json"));
        await viewModel.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task EnhanceScanDialog_PresetsFillTheFilters_AndThePreviewShowsTheResult()
    {
        var renders = 0;
        using var dialog = new EnhanceScanDialogViewModel(5, 1, [], 1, _ =>
        {
            renders++;
            return Task.FromResult(YellowedPage());
        });
        Assert.True(dialog.IsText);
        Assert.Equal(SalPDF.Core.Imaging.ScanColorMode.BlackAndWhite, dialog.Build().ColorMode);
        Assert.Equal(300, dialog.Build().Dpi);
        Assert.True(dialog.HasPreview);
        dialog.IsColor = true;
        Assert.Equal(SalPDF.Core.Imaging.ScanColorMode.Color, dialog.ColorMode.Value);
        Assert.False(dialog.Despeckle);
        dialog.Sharpen = false;
        Assert.True(dialog.IsCustom);
        Assert.False(dialog.Build().Sharpen);
        dialog.IsText = true;
        Assert.True(dialog.Build().Sharpen);

        await dialog.PreviewTask;
        Assert.NotNull(dialog.PreviewImage);
        Assert.False(dialog.PreviewBusy);
        Assert.Equal(1, renders); // the page is rendered once and filtered again for every change

        var window = new DialogWindow(dialog);
        window.Show();
        Dispatcher.UIThread.RunJobs();
        Capture(window, "dialog-enhance-scan");
        Assert.Same(Icons.EnhanceScan, window.FindControl<IconLabel>("HeaderIcon")!.Icon);
        Assert.True(window.GetVisualDescendants().OfType<Image>().Single(i => i.Name == "EnhancePreview").Bounds.Height > 300);
        window.Close();

        using var noPreview = new EnhanceScanDialogViewModel(1, 0, [], 0, null);
        Assert.False(noPreview.HasPreview);
    }

    [AvaloniaFact]
    public async Task RestructureScanDialog_ShowsTheOriginalNextToTheResult_PageByPage()
    {
        var asked = new List<(int Page, bool Pictures)>();
        using var dialog = new RestructureScanDialogViewModel(3, 1, [], (page, pictures, _) =>
        {
            asked.Add((page, pictures));
            return page == 2 ? throw new InvalidOperationException("broken page")
                : Task.FromResult(new SalPDF.Core.Restructuring.ScanRestructurePreview(YellowedPage(), page == 0 ? null : YellowedPage()));
        });
        await dialog.PreviewTask;
        Assert.Equal([(1, true)], asked);
        Assert.NotNull(dialog.Original);
        Assert.NotNull(dialog.Result);
        Assert.Null(dialog.PreviewNote);
        Assert.False(dialog.PreviewBusy);

        var window = new DialogWindow(dialog);
        window.Show();
        Dispatcher.UIThread.RunJobs();
        Capture(window, "dialog-restructure-scan");
        Assert.Same(Icons.RestructureScan, window.FindControl<IconLabel>("HeaderIcon")!.Icon);
        var images = window.GetVisualDescendants().OfType<Image>().Where(i => i.Name?.StartsWith("Restructure", StringComparison.Ordinal) == true).ToList();
        Assert.Equal(2, images.Count);
        Assert.All(images, i => Assert.True(i.Bounds.Height > 300));
        window.Close();

        dialog.KeepPictures = false;
        await dialog.PreviewTask;
        Assert.Equal((1, false), asked[^1]);

        dialog.PreviousPageCommand.Execute(null);
        await dialog.PreviewTask;
        Assert.Null(dialog.Result); // a page that stays as it is says so
        Assert.Equal(SalPDF.UI.Resources.Strings.RestructureUnchangedPage, dialog.PreviewNote);
        Assert.False(dialog.PreviousPageCommand.CanExecute(null));

        dialog.NextPageCommand.Execute(null);
        dialog.NextPageCommand.Execute(null);
        await dialog.PreviewTask;
        Assert.Equal(SalPDF.UI.Resources.Strings.RestructurePreviewFailed, dialog.PreviewNote);
        Assert.False(dialog.PreviewBusy);
        Assert.False(dialog.NextPageCommand.CanExecute(null));

        dialog.Pages.IsRange = true;
        Assert.False(dialog.CanAccept);
        dialog.Pages.RangeText = "1, 3";
        Assert.True(dialog.CanAccept);
        Assert.Equal([0, 2], dialog.Pages.Indices());
    }

    [AvaloniaFact]
    public async Task RestructureScan_WithoutOcrFiles_SaysSo_AndWritesNothing()
    {
        using var temp = new TempFolder();
        var ui = new FakeInteractions { SaveFile = temp.File("out.pdf") };
        var (window, viewModel) = Show(() => new FakeEngine(2), ui);
        await viewModel.OpenPathAsync(temp.File("scan.pdf"));
        Assert.NotNull(window.FindControl<Button>("RestructureScanButton"));
        await viewModel.SelectedDocument!.RestructureScanCommand.ExecuteAsync(null);
        Assert.Equal(SalPDF.UI.Resources.Strings.RestructureOcrUnavailable, viewModel.SelectedDocument.Status);
        Assert.DoesNotContain(ui.Dialogs, d => d is RestructureScanDialogViewModel);
        Assert.False(viewModel.SelectedDocument.Session.IsModified);
        await viewModel.DisposeAsync();
    }

    /// <summary>A page as a cheap scanner delivers it: yellowed paper with grey lines of text.</summary>
    private static SalPDF.Engine.PdfBitmap YellowedPage()
    {
        const int w = 400, h = 560;
        var pixels = new byte[w * h * 4];
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                var ink = x is > 40 and < 360 && y % 24 < 5 && (x - 40) % 36 < 28;
                var p = (y * w + x) * 4;
                (pixels[p], pixels[p + 1], pixels[p + 2], pixels[p + 3]) = ink ? ((byte)70, (byte)80, (byte)90, (byte)255) : ((byte)170, (byte)205, (byte)215, (byte)255);
            }
        return new SalPDF.Engine.PdfBitmap(w, h, w * 4, pixels);
    }

    [AvaloniaFact]
    public async Task EnhanceScan_AsksForFiltersAndAFile_AndLeavesTheDocumentAlone()
    {
        using var temp = new TempFolder();
        var ui = new FakeInteractions { SaveFile = null };
        var (window, viewModel) = Show(() => new FakeEngine(2), ui);
        await viewModel.OpenPathAsync(temp.File("scan.pdf"));
        Assert.NotNull(window.FindControl<Button>("EnhanceScanButton"));
        await viewModel.SelectedDocument!.EnhanceScanCommand.ExecuteAsync(null);
        Assert.IsType<EnhanceScanDialogViewModel>(ui.Dialogs[^1]); // cancelled at the file picker: nothing written
        Assert.Single(Directory.EnumerateFiles(temp.Path, "*.pdf"));
        Assert.False(viewModel.SelectedDocument.Session.IsModified);
        await viewModel.DisposeAsync();
    }

    [AvaloniaFact]
    public void WatermarkDialog_StandsOnceInTheMiddleAndFlattensByDefault()
    {
        var dialog = new WatermarkDialogViewModel(3, 0);
        var watermark = dialog.Build();
        Assert.False(watermark.Tiled);
        Assert.Equal(WatermarkPosition.Center, watermark.Position);
        Assert.True(watermark.Flatten);

        // "Once" comes first and is chosen, with its position ready to be picked.
        var window = new DialogWindow(dialog);
        window.Show();
        Dispatcher.UIThread.RunJobs();
        Capture(window, "watermark");
        var layout = window.GetVisualDescendants().OfType<RadioButton>().Where(r => r.GroupName == "layout")
            .OrderBy(r => r.TranslatePoint(default, window)!.Value.Y).ToList();
        Assert.Equal(Strings.WatermarkSingle, layout[0].Content);
        Assert.Equal([true, false], layout.Select(r => r.IsChecked));
        Assert.True(((DockPanel)layout[0].Parent!).Children.OfType<ComboBox>().Single().IsEnabled);

        layout[1].IsChecked = true;
        Assert.True(dialog.Build().Tiled);
        window.Close();
    }

    [AvaloniaFact]
    public void About_ListsTheFeatures_NotTheLibraries()
    {
        var window = new AboutWindow(Source);
        window.Show();
        Dispatcher.UIThread.RunJobs();
        Capture(window, "about");
        var features = window.FindControl<ItemsControl>("Features")!;
        Assert.Equal(8, features.ItemCount);
        var text = string.Join("\n", window.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text));
        Assert.DoesNotContain("Avalonia", text, StringComparison.Ordinal);
        Assert.Contains(Strings.AboutLicense, text, StringComparison.Ordinal); // the AGPL notice and "no warranty" stay
        // "SalPDF 0.29" in large; the exact build only in small, for a test build.
        Assert.Equal($"{Strings.AppTitle} {MainWindowViewModel.AppVersion}", window.FindControl<TextBlock>("VersionText")!.Text);
        var build = window.FindControl<TextBlock>("BuildText")!;
        Assert.Equal(SalPDF.Core.ProductVersion.IsPrerelease(MainWindowViewModel.AppFullVersion), build.IsVisible);
        Assert.NotNull(window.FindControl<Button>("LicensesButton"));
        Assert.NotNull(window.FindControl<Button>("SourceButton"));
        window.Close();
    }

    private static Point Center(Window window, Control control) =>
        control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;

    private static void Click(Window window, Point at)
    {
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }
}
