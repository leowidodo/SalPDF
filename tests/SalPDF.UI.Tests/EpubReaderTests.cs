// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SalPDF.Core.Reading;
using SalPDF.Core.Tests;
using SalPDF.Engine.MuPdf;
using SalPDF.UI.Resources;
using SalPDF.UI.Services;
using SalPDF.UI.ViewModels;
using Xunit;
using static SalPDF.UI.Tests.TestSupport;

namespace SalPDF.UI.Tests;

/// <summary>
/// Reading an e-book (EPUB, made here by <see cref="SyntheticEpub"/>) with the real engine: it opens for reading, its
/// text size and theme keep the place, its contents lead to the chapters, it saves as a PDF, and it opens where it was
/// left.
/// </summary>
public sealed class EpubReaderTests
{
    private static void SkipWithoutMuPdf()
    {
        if (MuPdfEngine.IsAvailable) return;
        Assert.False(Environment.GetEnvironmentVariable("SALPDF_REQUIRE_MUPDF") == "1", "salpdf_mupdf missing");
        Assert.Skip("Native salpdf_mupdf library not found.");
    }

    private static async Task<int> PageWithAsync(DocumentViewModel document, string word)
    {
        for (var i = 0; i < document.Pages.Count; i++)
            if ((await document.Renderer.GetTextAsync(document.Pages[i].Page)).GetText().Contains(word, StringComparison.Ordinal)) return i;
        return -1;
    }

    /// <summary>Waits until the view settled on the page with <paramref name="word"/> (it scrolls after the new layout).</summary>
    private static async Task AtPageAsync(DocumentViewModel document, string word)
    {
        var expected = await PageWithAsync(document, word);
        await WaitUntilAsync(() => document.CurrentIndex == expected, $"page {expected + 1} (with {word}); now {document.CurrentIndex + 1}", 5_000);
    }

    private static T Named<T>(Window window, string name) where T : Control =>
        window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    [AvaloniaFact]
    public async Task AnEpub_OpensForReading_WithItsContents()
    {
        SkipWithoutMuPdf();
        using var temp = new TempFolder();
        var path = SyntheticEpub.Write(temp.Path);
        var (window, viewModel) = Show(() => new MuPdfEngine());
        await viewModel.OpenPathAsync(path);
        var document = Assert.IsType<DocumentViewModel>(viewModel.SelectedDocument);
        await WaitUntilAsync(() => document.HasOutline && document.Pages[0].Image is not null, "the book's first page and contents");

        Assert.True(document.IsBook);
        Assert.False(document.CanEdit);
        Assert.Equal(string.Format(System.Globalization.CultureInfo.CurrentCulture, Strings.StatusBookReading, document.Pages.Count), viewModel.Status);
        Assert.Equal(12, document.ReaderFontSize);
        // Page edits wait until the book is saved as a PDF.
        Assert.False(document.RotateRightCommand.CanExecute(null));
        Assert.False(document.DeleteCommand.CanExecute(null));
        Assert.False(document.UseEditToolCommand.CanExecute(null));
        Assert.False(document.WatermarkCommand.CanExecute(null));
        document.IsEditTool = true;
        Assert.False(document.IsEditTool);
        Dispatcher.UIThread.RunJobs();
        Assert.True(Named<Border>(window, "ReadingGroup").IsEffectivelyVisible);
        Assert.True(Named<Button>(window, "ContentsRailButton").IsEffectivelyVisible);
        Assert.False(Named<Border>(window, "PanelQuickActions").IsVisible);

        // Ctrl+Shift+O: the contents; a chapter goes to its page.
        window.KeyPressQwerty(PhysicalKey.O, RawInputModifiers.Control | RawInputModifiers.Shift);
        await WaitUntilAsync(() => document.IsContentsPanel, "the contents panel");
        Assert.Equal(["Chapter 1", "Chapter 2", "Chapter 3"], document.Outline.Select(o => o.Title));
        Dispatcher.UIThread.RunJobs();
        var list = Named<ListBox>(window, "ContentsList");
        Assert.True(list.IsEffectivelyVisible);
        list.SelectedIndex = 2;
        Assert.Equal(await PageWithAsync(document, "Marker3"), document.CurrentIndex);
        Capture(window, "epub-reader");
        await viewModel.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task TextSizeAndTheme_LayTheBookOutAgain_AtTheSamePlace()
    {
        SkipWithoutMuPdf();
        using var temp = new TempFolder();
        var settings = new SettingsStore(null, NullLog.Instance);
        var (window, viewModel) = Show(() => new MuPdfEngine(), settings: settings);
        await viewModel.OpenPathAsync(SyntheticEpub.Write(temp.Path));
        var document = viewModel.SelectedDocument!;
        var target = await PageWithAsync(document, "Marker2");
        document.GoToPage(target);
        var pages = document.Pages.Count;

        // Ctrl+] : larger text, more pages, still at chapter 2.
        window.KeyPressQwerty(PhysicalKey.BracketRight, RawInputModifiers.Control);
        await WaitUntilAsync(() => document.Pages.Count > pages && !document.IsBusy, "the new layout");
        Assert.Equal(13, document.ReaderFontSize);
        Assert.Equal(13, settings.Current.Reader.FontSize);
        await AtPageAsync(document, "Marker2");
        Assert.False(document.IsBook && document.CanEdit);

        // Ctrl+Shift+Y: the next theme (sepia), kept for the next book; the page itself turns sepia.
        window.KeyPressQwerty(PhysicalKey.Y, RawInputModifiers.Control | RawInputModifiers.Shift);
        await WaitUntilAsync(() => document.IsSepiaTheme && !document.IsBusy, "the sepia theme");
        Assert.Equal("Sepia", settings.Current.Reader.Theme);
        await AtPageAsync(document, "Marker2");
        var bitmap = await document.Renderer.RenderAsync(document.Pages[0].Page, 36);
        Assert.Equal((0xd8, 0xec, 0xf4), (bitmap.Pixels[0], bitmap.Pixels[1], bitmap.Pixels[2])); // BGRA of #f4ecd8

        // Ctrl+[ twice: back below where it started.
        window.KeyPressQwerty(PhysicalKey.BracketLeft, RawInputModifiers.Control);
        await WaitUntilAsync(() => document.ReaderFontSize == 12 && !document.IsBusy, "12 pt");
        window.KeyPressQwerty(PhysicalKey.BracketLeft, RawInputModifiers.Control);
        await WaitUntilAsync(() => document.ReaderFontSize == 11 && !document.IsBusy, "11 pt");
        await AtPageAsync(document, "Marker2");
        Capture(window, "epub-reader-sepia");
        await viewModel.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task SavingABook_WritesANewPdf_ThatCanBeEdited()
    {
        SkipWithoutMuPdf();
        using var temp = new TempFolder();
        var path = SyntheticEpub.Write(temp.Path);
        var ui = new FakeInteractions { SaveFile = Path.Combine(temp.Path, "book.pdf") };
        var (_, viewModel) = Show(() => new MuPdfEngine(), ui, configure: s => s with { EbookConversion = true });
        await viewModel.OpenPathAsync(path);
        var document = viewModel.SelectedDocument!;
        var pages = document.Pages.Count;

        Assert.True(await document.SaveAsync()); // Ctrl+S on a book: Save as PDF

        Assert.True(File.Exists(ui.SaveFile));
        Assert.Equal(ui.SaveFile, document.FilePath);
        Assert.False(document.IsBook);
        Assert.True(document.CanEdit);
        Assert.True(document.RotateRightCommand.CanExecute(null));
        Assert.Equal(pages, document.Pages.Count);
        Assert.True(File.Exists(path)); // the EPUB itself is untouched
        await viewModel.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task ABook_OpensWhereItWasLeft()
    {
        SkipWithoutMuPdf();
        using var temp = new TempFolder();
        var path = SyntheticEpub.Write(temp.Path);
        var settings = new SettingsStore(null, NullLog.Instance);
        int target;
        {
            var (_, viewModel) = Show(() => new MuPdfEngine(), settings: settings);
            await viewModel.OpenPathAsync(path);
            var document = viewModel.SelectedDocument!;
            target = await PageWithAsync(document, "Marker3");
            document.GoToPage(target);
            await viewModel.DisposeAsync(); // closing remembers the place
        }
        Assert.True(settings.Current.Reader.Positions.ContainsKey(Path.GetFullPath(path)));

        var (_, again) = Show(() => new MuPdfEngine(), settings: settings);
        await again.OpenPathAsync(path);
        Assert.Equal(target, again.SelectedDocument!.CurrentIndex);
        await again.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task ABookLockedWithDrm_SaysSo_AndDoesNotOpen()
    {
        using var temp = new TempFolder();
        var path = SyntheticEpub.Write(temp.Path, "locked.epub", drm: true);
        var ui = new FakeInteractions();
        var (_, viewModel) = Show(() => new FakeEngine(1), ui);

        await viewModel.OpenPathAsync(path);

        Assert.Null(viewModel.SelectedDocument);
        Assert.Contains(string.Format(System.Globalization.CultureInfo.CurrentCulture, Strings.EpubDrm, "locked.epub"), ui.Messages);
        await viewModel.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task EbookToPdf_AsksForThePaper_AndOpensThePdfWithItsBookmarks()
    {
        SkipWithoutMuPdf();
        using var temp = new TempFolder();
        var book = SyntheticEpub.Write(temp.Path, links: true);
        var ui = new FakeInteractions { SaveFile = Path.Combine(temp.Path, "book.pdf") };
        ui.Dialog = dialog =>
        {
            var ebook = Assert.IsType<EbookPdfDialogViewModel>(dialog);
            Assert.Equal("book.epub", ebook.FileName);
            Assert.Equal(EbookPageSize.A5, ebook.PageSize.Value); // the defaults
            Assert.Equal(EbookMargin.Normal, ebook.Margin.Value);
            Assert.True(ebook.Bookmarks && ebook.Links);
            ebook.PageSize = ebook.PageSizes.Single(p => p.Value == EbookPageSize.A4);
            return true;
        };
        var (window, viewModel) = Show(() => new MuPdfEngine(), ui, configure: s => s with { EbookConversion = true });

        // Convert tab: Ctrl+Shift+0 with no book open asks for one.
        Assert.NotNull(window.FindControl<Button>("EbookToPdfButton"));
        ui.PickedFiles.Enqueue([book]);
        window.KeyPressQwerty(PhysicalKey.Digit0, RawInputModifiers.Control | RawInputModifiers.Shift);
        await WaitUntilAsync(() => viewModel.SelectedDocument?.FilePath == ui.SaveFile && !viewModel.SelectedDocument.IsBusy, "the PDF opened");

        var document = viewModel.SelectedDocument!;
        Assert.False(document.IsBook);
        Assert.Equal(595, document.Pages[0].Size.Width, 0);
        using (var pdf = new MuPdfEngine().Open(ui.SaveFile!, null))
        {
            Assert.Equal(["Chapter 1", "Chapter 2", "Chapter 3"], pdf.GetOutline().Select(o => o.Title));
            Assert.Equal("SalPDF Test Book", pdf.GetMetadata("Title"));
        }

        // With the book open, it is the one converted: nothing to pick.
        await viewModel.OpenPathAsync(book);
        Assert.True(viewModel.SelectedDocument!.IsBook);
        ui.SaveFile = Path.Combine(temp.Path, "again.pdf");
        await viewModel.EbookToPdfCommand.ExecuteAsync(null);
        Assert.True(File.Exists(ui.SaveFile));
        Assert.Equal(2, ui.Dialogs.OfType<EbookPdfDialogViewModel>().Count());
        await viewModel.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task PdfToEpub_AsksWhatTheBookIsCalled_AndOpensItForReading()
    {
        SkipWithoutMuPdf();
        using var temp = new TempFolder();
        var pdf = Path.Combine(temp.Path, "made.pdf");
        await EbookToPdf.ConvertAsync(new MuPdfEngine(), SyntheticEpub.Write(temp.Path, links: true), pdf, new EbookPdfOptions(), null, TestContext.Current.CancellationToken);
        var ui = new FakeInteractions { SaveFile = Path.Combine(temp.Path, "made.epub") };
        ui.Dialog = dialog =>
        {
            var book = Assert.IsType<PdfToEpubDialogViewModel>(dialog);
            Assert.Equal("SalPDF Test Book", book.BookTitle); // what the PDF says
            Assert.True(book.Cover && book.Pictures && book.OpenWhenDone);
            book.BookTitle = " ";
            Assert.False(book.CanAccept);
            book.BookTitle = "My book";
            Assert.True(book.CanAccept);
            return true;
        };
        var (window, viewModel) = Show(() => new MuPdfEngine(), ui, configure: s => s with { EbookConversion = true });
        await viewModel.OpenPathAsync(pdf);
        Assert.NotNull(window.FindControl<Button>("ConvertToEpubButton"));
        window.KeyPressQwerty(PhysicalKey.V, RawInputModifiers.Control | RawInputModifiers.Shift);
        await WaitUntilAsync(() => viewModel.SelectedDocument?.FilePath == ui.SaveFile && !viewModel.SelectedDocument.IsBusy, "the book opened", 45_000);

        var document = viewModel.SelectedDocument!;
        Assert.True(document.IsBook);
        Assert.False(document.ConvertToEpubCommand.CanExecute(null)); // it is one already
        using var made = new MuPdfEngine().Open(ui.SaveFile!, null);
        Assert.Equal(["Chapter 1", "Chapter 2", "Chapter 3"], made.GetOutline().Select(o => o.Title));
        Assert.Equal("My book", made.GetMetadata("Title"));
        Assert.Empty(ui.Messages);
        await viewModel.DisposeAsync();
    }

    /// <summary>As released (owner's decision 2026-12-22): e-books are for reading, no way turns one into a PDF or back.</summary>
    [AvaloniaFact]
    public async Task ConvertingBetweenPdfAndEpub_IsHidden_AndCannotBeUsed()
    {
        SkipWithoutMuPdf();
        using var temp = new TempFolder();
        var book = SyntheticEpub.Write(temp.Path);
        var pdf = Path.Combine(temp.Path, "made.pdf");
        await EbookToPdf.ConvertAsync(new MuPdfEngine(), book, pdf, new EbookPdfOptions(), null, TestContext.Current.CancellationToken);
        var made = Path.Combine(temp.Path, "new.pdf");
        var ui = new FakeInteractions { SaveFile = made, Dialog = _ => true };
        var (window, viewModel) = Show(() => new MuPdfEngine(), ui);
        Assert.False(new AppServices(() => new MuPdfEngine(), new NoUpdateService(), [], Source).EbookConversion);
        Assert.False(window.FindControl<Button>("ConvertToEpubButton")!.IsVisible);
        Assert.False(window.FindControl<Button>("EbookToPdfButton")!.IsVisible);
        // The Create PDF menu: what it shows is known once it is open.
        var create = window.GetLogicalDescendants().OfType<DropDownButton>()
            .Single(b => b.Flyout is MenuFlyout f && f.Items.OfType<MenuItem>().Any(i => Equals(i.Header, Strings.FromEbook)));
        create.Flyout!.ShowAt(create);
        Dispatcher.UIThread.RunJobs();
        var items = ((MenuFlyout)create.Flyout).Items.OfType<MenuItem>().ToList();
        Assert.False(items.Single(i => Equals(i.Header, Strings.FromEbook)).IsVisible);
        Assert.True(items.Single(i => Equals(i.Header, Strings.FromImages)).IsVisible);
        create.Flyout.Hide();
        const RawInputModifiers keys = RawInputModifiers.Control | RawInputModifiers.Shift;

        await viewModel.OpenPathAsync(pdf);
        Assert.True(viewModel.SelectedDocument!.SaveCommand.CanExecute(null)); // a PDF is saved as always
        Assert.True(viewModel.SelectedDocument.ExtractCommand.CanExecute(null));
        Assert.False(viewModel.SelectedDocument.ConvertToEpubCommand.CanExecute(null));
        window.KeyPressQwerty(PhysicalKey.V, keys);
        window.KeyPressQwerty(PhysicalKey.Digit0, keys);

        await viewModel.OpenPathAsync(book);
        var document = viewModel.SelectedDocument!;
        Assert.True(document.IsBook);
        foreach (var command in new System.Windows.Input.ICommand[] { document.SaveCommand, document.SaveAsCommand, document.ExtractCommand, document.SplitCommand, viewModel.EbookToPdfCommand })
            Assert.False(command.CanExecute(null));
        foreach (var key in new[] { PhysicalKey.V, PhysicalKey.Digit0, PhysicalKey.S, PhysicalKey.E, PhysicalKey.X }) window.KeyPressQwerty(key, keys);
        window.KeyPressQwerty(PhysicalKey.S, RawInputModifiers.Control);
        Assert.False(await document.SaveAsync());
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(ui.Dialogs);

        // Merge neither starts with the open book nor takes one that is picked.
        ui.Dialog = dialog =>
        {
            var merge = Assert.IsType<MergeDialogViewModel>(dialog);
            Assert.Empty(merge.Files);
            ui.PickedFiles.Enqueue([book, pdf]);
            merge.AddCommand.Execute(null);
            Assert.Equal([pdf], merge.Files);
            return false;
        };
        await viewModel.MergeCommand.ExecuteAsync(null);
        Assert.Single(ui.Dialogs);
        Assert.False(File.Exists(made));
        Assert.True(document.PrintCommand.CanExecute(null));
        await viewModel.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task EbookToPdf_ExplainsABookLockedWithDrm()
    {
        SkipWithoutMuPdf();
        using var temp = new TempFolder();
        var ui = new FakeInteractions { SaveFile = Path.Combine(temp.Path, "drm.pdf") };
        var (_, viewModel) = Show(() => new MuPdfEngine(), ui, configure: s => s with { EbookConversion = true });
        ui.PickedFiles.Enqueue([SyntheticEpub.Write(temp.Path, "drm.epub", drm: true)]);
        await viewModel.EbookToPdfCommand.ExecuteAsync(null);

        Assert.Equal(string.Format(System.Globalization.CultureInfo.CurrentCulture, Strings.EpubDrm, "drm.epub"), ui.Messages[^1]);
        Assert.Empty(ui.Dialogs);
        Assert.False(File.Exists(ui.SaveFile));
        await viewModel.DisposeAsync();
    }
}
