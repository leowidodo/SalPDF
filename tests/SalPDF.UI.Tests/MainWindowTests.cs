// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Globalization;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using SalPDF.Engine;
using SalPDF.Engine.MuPdf;
using SalPDF.UI.Resources;
using SalPDF.UI.Services;
using SalPDF.UI.ViewModels;
using Xunit;
using static SalPDF.UI.Tests.TestSupport;

namespace SalPDF.UI.Tests;

public sealed class MainWindowTests
{
    [Fact]
    public void Strings_ExistInEnglishAndIndonesian()
    {
        Assert.Equal("Open…", Strings.ResourceManager.GetString(nameof(Strings.Open), CultureInfo.InvariantCulture));
        Assert.Equal("Buka…", Strings.ResourceManager.GetString(nameof(Strings.Open), new CultureInfo("id-ID")));
        var neutral = Strings.ResourceManager.GetResourceSet(CultureInfo.InvariantCulture, true, false)!;
        var indonesian = Strings.ResourceManager.GetResourceSet(new CultureInfo("id"), true, false)!;
        foreach (System.Collections.DictionaryEntry entry in neutral)
        {
            var key = (string)entry.Key;
            var translated = indonesian.GetString(key);
            Assert.False(string.IsNullOrWhiteSpace(translated), $"{key} has no Indonesian text");
            // Format strings must take the same placeholders in both languages.
            Assert.Equal(Placeholders((string)entry.Value!), Placeholders(translated!));
        }

        static string Placeholders(string text) =>
            string.Join(",", System.Text.RegularExpressions.Regex.Matches(text, @"\{\d+[^}]*\}").Select(m => m.Value).Order());
    }

    [AvaloniaFact]
    public async Task EmptyWindow_ShowsStartPage()
    {
        var (window, viewModel) = Show(() => new FakeEngine(1));
        Assert.True(viewModel.ShowStartPage);
        Assert.False(viewModel.HasDocument);
        Assert.Equal($"{Strings.AppTitle} {MainWindowViewModel.AppVersion}", viewModel.Title);
        Capture(window, "start-page");
        await viewModel.DisposeAsync();
    }

    /// <summary>Regression: opening File → Recent documents threw (the item got the open-recent command itself).</summary>
    [AvaloniaFact]
    public async Task FileMenu_RecentDocuments_OpensWithoutError()
    {
        using var temp = new TempFolder();
        var (window, viewModel) = Show(() => new FakeEngine(1));
        await viewModel.OpenPathAsync(temp.File("recent.pdf"));
        var file = window.GetVisualDescendants().OfType<Avalonia.Controls.MenuItem>().First();
        file.Open();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        var recent = file.Items.OfType<Avalonia.Controls.MenuItem>().Single(m => m.Classes.Contains("recent"));
        recent.Open(); // threw ArgumentException before the fix
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.True(recent.IsSubMenuOpen);
        Assert.Null(recent.Command);
        file.Close();
        await viewModel.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task OpenNavigateAndZoom_RendersPages()
    {
        using var temp = new TempFolder();
        var (window, viewModel) = Show(() => new FakeEngine(3));
        await viewModel.OpenPathAsync(temp.File("sample.pdf"));
        var document = Assert.IsType<DocumentViewModel>(viewModel.SelectedDocument);
        Assert.Equal(3, document.Pages.Count);
        Assert.Equal("1 / 3", document.PageLabel);
        Assert.Equal($"sample.pdf - {MainWindowViewModel.ProductName}", viewModel.Title);
        await WaitUntilAsync(() => document.Pages[0].Image is not null, "the first page image");
        Assert.Equal(ZoomMode.FitWidth, document.ZoomMode);

        document.NextPageCommand.Execute(null);
        Assert.Equal(1, document.CurrentIndex);
        Assert.Equal("2 / 3", document.PageLabel);
        await WaitUntilAsync(() => document.Pages[1].Image is not null, "the second page image");

        var zoom = document.Zoom;
        document.ZoomInCommand.Execute(null);
        Assert.True(document.Zoom > zoom);
        Assert.Equal(ZoomMode.Custom, document.ZoomMode);
        document.ActualSizeCommand.Execute(null);
        Assert.Equal(1, document.Zoom);
        Assert.Equal(595 * 96 / 72.0, document.Pages[0].Width, 1);
        Capture(window, "fake-document");
        await viewModel.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task Tabs_OneFileOpensOnce()
    {
        using var temp = new TempFolder();
        var (_, viewModel) = Show(() => new FakeEngine(2));
        var a = temp.File("a.pdf");
        await viewModel.OpenPathsAsync([a, temp.File("b.pdf"), temp.File("notes.txt")]);
        Assert.Equal(2, viewModel.Documents.Count);
        Assert.Equal(string.Format(CultureInfo.CurrentCulture, Strings.NotAPdf, "notes.txt"), viewModel.Status);
        Assert.Equal("b.pdf", viewModel.SelectedDocument!.FileName);

        await viewModel.OpenPathAsync(a);
        Assert.Equal(2, viewModel.Documents.Count);
        Assert.Equal("a.pdf", viewModel.SelectedDocument!.FileName);
        Assert.Equal(["b.pdf", "a.pdf"], viewModel.Recent.Select(r => r.Name).Take(2));
        await viewModel.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task MissingFile_IsReportedAndLeavesRecent()
    {
        using var temp = new TempFolder();
        var settings = new SettingsStore(null, NullLog.Instance);
        var gone = Path.Combine(temp.Path, "gone.pdf");
        settings.AddRecent(gone);
        var (_, viewModel) = Show(() => new FakeEngine(1), settings: settings);
        Assert.Single(viewModel.Recent);
        await viewModel.OpenRecentCommand.ExecuteAsync(viewModel.Recent[0]);
        Assert.Equal(string.Format(CultureInfo.CurrentCulture, Strings.FileNotFound, gone), viewModel.Status);
        Assert.Empty(viewModel.Recent);
        await viewModel.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task ProtectedDocument_AsksForPasswordUntilCorrect()
    {
        using var temp = new TempFolder();
        var ui = new FakeInteractions();
        ui.Passwords.Enqueue("wrong");
        ui.Passwords.Enqueue("secret");
        var (_, viewModel) = Show(() => new FakeEngine(1) { Password = "secret" }, ui);
        await viewModel.OpenPathAsync(temp.File("locked.pdf"));
        Assert.Equal(2, ui.Dialogs.Count);
        var retry = Assert.IsType<OpenPasswordDialogViewModel>(ui.Dialogs[1]);
        Assert.Equal(string.Format(CultureInfo.CurrentCulture, Strings.PasswordWrongFile, "locked.pdf"), retry.Prompt);
        Assert.Single(viewModel.Documents);

        // Cancelling the prompt opens nothing.
        await viewModel.CloseAsync(viewModel.Documents[0]);
        await viewModel.OpenPathAsync(temp.File("locked2.pdf"));
        Assert.Empty(viewModel.Documents);
        await viewModel.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task PageOperations_UndoRedoAndModifiedMark()
    {
        using var temp = new TempFolder();
        var ui = new FakeInteractions();
        var (_, viewModel) = Show(() => new FakeEngine(3), ui);
        await viewModel.OpenPathAsync(temp.File("doc.pdf"));
        var document = viewModel.SelectedDocument!;

        document.RotateRightCommand.Execute(null);
        Assert.Equal(90, document.Pages[0].Page.Rotation);
        Assert.Equal(842 * 96 / 72.0 * document.Zoom, document.Pages[0].Width, 1);
        Assert.Equal("doc.pdf •", document.Header);
        Assert.Equal($"doc.pdf • - {MainWindowViewModel.ProductName}", viewModel.Title);

        document.UndoCommand.Execute(null);
        Assert.Equal(0, document.Pages[0].Page.Rotation);
        Assert.Equal("doc.pdf", document.Header);
        document.RedoCommand.Execute(null);
        Assert.Equal(90, document.Pages[0].Page.Rotation);

        document.GoToPage(2);
        await document.DeleteCommand.ExecuteAsync(null);
        Assert.Equal(2, document.Pages.Count);
        Assert.Equal(1, document.CurrentIndex);

        document.DuplicateCommand.Execute(null);
        Assert.Equal(3, document.Pages.Count);
        Assert.Equal(2, document.CurrentIndex);
        Assert.Equal(document.Pages[1].Page.SourcePageIndex, document.Pages[2].Page.SourcePageIndex);

        document.GoToPage(0);
        document.MoveDownCommand.Execute(null);
        Assert.Equal(1, document.CurrentIndex);
        Assert.Equal(0, document.Pages[1].Page.SourcePageIndex);

        // Deleting several thumbnails asks first; deleting every page is refused.
        foreach (var page in document.Pages) document.SelectedThumbnails.Add(page);
        await document.DeleteCommand.ExecuteAsync(null);
        Assert.Equal(3, document.Pages.Count);
        Assert.Equal(Strings.CannotDeleteAll, ui.Messages[^1]);
        document.SelectedThumbnails.Remove(document.Pages[0]);
        ui.Confirm = false;
        await document.DeleteCommand.ExecuteAsync(null);
        Assert.Equal(3, document.Pages.Count);
        ui.Confirm = true;
        await document.DeleteCommand.ExecuteAsync(null);
        Assert.Single(document.Pages);
        await viewModel.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task Close_AsksAboutUnsavedChanges()
    {
        using var temp = new TempFolder();
        var ui = new FakeInteractions { SaveChoice = SaveChoice.Cancel };
        var (_, viewModel) = Show(() => new FakeEngine(2), ui);
        await viewModel.OpenPathAsync(temp.File("doc.pdf"));
        var document = viewModel.SelectedDocument!;
        Assert.True(await viewModel.CanCloseWindowAsync()); // nothing changed: no question
        Assert.Equal(0, ui.SaveQuestions);

        document.RotateLeftCommand.Execute(null);
        Assert.False(await viewModel.CanCloseWindowAsync());
        Assert.Equal(1, ui.SaveQuestions);
        Assert.Single(viewModel.Documents);

        ui.SaveChoice = SaveChoice.DontSave;
        await viewModel.CloseDocumentCommand.ExecuteAsync(null);
        Assert.Empty(viewModel.Documents);
        Assert.True(viewModel.ShowStartPage);
        await viewModel.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task SearchAndSelect_FindsTextAndCopiesIt()
    {
        using var temp = new TempFolder();
        var ui = new FakeInteractions();
        var (window, viewModel) = Show(() => new FakeEngine(3), ui);
        await viewModel.OpenPathAsync(temp.File("doc.pdf"));
        var document = viewModel.SelectedDocument!;

        document.SearchText = "HELLO";
        await document.FindNextCommand.ExecuteAsync(null);
        Assert.Equal(string.Format(CultureInfo.CurrentCulture, Strings.SearchHitOf, 1, 3), document.SearchStatus);
        Assert.Single(document.Pages[0].CurrentSearchRects);
        await document.FindNextCommand.ExecuteAsync(null);
        await document.FindNextCommand.ExecuteAsync(null);
        Assert.Equal(2, document.CurrentIndex);
        Assert.Single(document.Pages[2].CurrentSearchRects);
        Assert.Empty(document.Pages[0].CurrentSearchRects);
        await document.FindNextCommand.ExecuteAsync(null); // wraps around
        Assert.Equal(0, document.CurrentIndex);
        Capture(window, "search");

        document.SearchText = "absent";
        await document.FindNextCommand.ExecuteAsync(null);
        Assert.Equal(Strings.SearchNoHits, document.SearchStatus);
        Assert.Empty(document.Pages[0].SearchRects);

        await document.SelectAllCommand.ExecuteAsync(null);
        Assert.Equal(FakeDocument.TextOf(0), document.SelectedText);
        Assert.Single(document.Pages[0].SelectionRects);
        await document.CopyTextCommand.ExecuteAsync(null);
        Assert.Equal(FakeDocument.TextOf(0), ui.Clipboard);
        await viewModel.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task ConversionFailure_IsReportedAndLeavesNoFile()
    {
        using var temp = new TempFolder();
        var ui = new FakeInteractions { SaveFile = Path.Combine(temp.Path, "out.xlsx") };
        ui.Dialog = dialog =>
        {
            var convert = Assert.IsType<ConvertDialogViewModel>(dialog);
            Assert.True(convert.IsExcel);
            Assert.False(convert.IsWord);
            // The table layouts (one value per cell) come first, a worksheet per page and all pages on one; the exact
            // layout stays available.
            Assert.Equal(SalPDF.Conversion.ExcelLayout.DataTables, convert.ExcelLayout.Value);
            Assert.Equal([SalPDF.Conversion.ExcelLayout.DataTables, SalPDF.Conversion.ExcelLayout.SingleWorksheet,
                SalPDF.Conversion.ExcelLayout.OneWorksheetPerPage], convert.ExcelLayouts.Select(choice => choice.Value));
            convert.ExcelLayout = convert.ExcelLayouts[2];
            return true;
        };
        var (_, viewModel) = Show(() => new FakeEngine(2), ui);
        await viewModel.OpenPathAsync(temp.File("doc.pdf"));
        var document = viewModel.SelectedDocument!;
        await document.ConvertToExcelCommand.ExecuteAsync(null); // the fake engine cannot write the snapshot
        Assert.False(document.IsBusy);
        Assert.StartsWith(Strings.OperationFailed[..Strings.OperationFailed.IndexOf('{', StringComparison.Ordinal)], ui.Messages[^1], StringComparison.Ordinal);
        Assert.False(File.Exists(ui.SaveFile));
        await viewModel.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task MissingEngine_IsReportedNotThrown()
    {
        using var temp = new TempFolder();
        var (_, viewModel) = Show(() => throw new PlatformNotSupportedException());
        await viewModel.OpenPathAsync(temp.File("sample.pdf"));
        Assert.Equal(Strings.EngineMissing, viewModel.Status);
        Assert.Empty(viewModel.Documents);
        await viewModel.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task UpdateCheck_WhenNotInstalled_SaysSo()
    {
        var (_, viewModel) = Show(() => new FakeEngine(1));
        await viewModel.CheckForUpdatesCommand.ExecuteAsync(null);
        Assert.Equal(Strings.UpdateNotInstalled, viewModel.Status);
        Assert.False(viewModel.IsUpdateAvailable);
        Assert.Equal([Strings.UpdateNotInstalled], ((FakeInteractions)viewModel.Interactions!).Messages); // said in a message too
        await viewModel.DisposeAsync();
    }

    /// <summary>End to end with the real MuPDF engine when the native library is present (CI builds it).</summary>
    [AvaloniaFact]
    public async Task RealEngine_RendersSearchesRotatesAndSaves()
    {
        if (!MuPdfEngine.IsAvailable)
        {
            Assert.False(Environment.GetEnvironmentVariable("SALPDF_REQUIRE_MUPDF") == "1", "salpdf_mupdf missing");
            Assert.Skip("Native salpdf_mupdf library not found.");
        }
        using var temp = new TempFolder();
        var path = temp.File("real.pdf", MinimalPdf);
        var ui = new FakeInteractions();
        var (window, viewModel) = Show(() => new MuPdfEngine(), ui);
        await viewModel.OpenPathAsync(path);
        var document = viewModel.SelectedDocument!;
        Assert.Equal(2, document.Pages.Count);
        await WaitUntilAsync(() => document.Pages[0].Image is not null, "the first page image");
        Capture(window, "mupdf-document");

        document.SearchText = "hello world";
        await document.FindNextCommand.ExecuteAsync(null);
        Assert.Equal(string.Format(CultureInfo.CurrentCulture, Strings.SearchHitOf, 1, 2), document.SearchStatus);

        // Convert tab: the dialog is accepted as is (all pages), the file goes where the picker says.
        ui.SaveFile = Path.Combine(temp.Path, "real.docx");
        await document.ConvertToWordCommand.ExecuteAsync(null);
        Assert.True(File.Exists(ui.SaveFile), document.Status);
        Assert.Equal(string.Format(CultureInfo.CurrentCulture, Strings.StatusConverted, "real.docx"), document.Status);
        var convert = Assert.IsType<ConvertDialogViewModel>(ui.Dialogs[^1]);
        Assert.False(convert.IsExcel);
        // Word: flowing paragraphs in reading order by default, the exact layout still available.
        Assert.True(convert.IsWord);
        Assert.Equal(SalPDF.Conversion.WordLayout.Flowing, convert.WordLayout.Value);
        Assert.Equal(2, convert.WordLayouts.Count);
        ui.Folder = Path.Combine(temp.Path, "png");
        await document.ConvertToImagesCommand.ExecuteAsync(null);
        Assert.Equal(2, Directory.GetFiles(ui.Folder, "*.png").Length);

        document.GoToPage(0);
        document.RotateRightCommand.Execute(null);
        var copy = Path.Combine(temp.Path, "rotated.pdf");
        Assert.True(await document.SaveToAsync(copy));
        Assert.False(document.Session.IsModified);
        await viewModel.DisposeAsync();

        using var engine = new MuPdfEngine();
        using var saved = engine.Open(copy);
        Assert.Equal(2, saved.PageCount);
        var size = saved.GetPageSize(0);
        Assert.True(saved.GetPageRotation(0) == 90 || size.Width > size.Height, "page 1 is turned");
    }

    // Two A4 pages with text and a filled rectangle; the xref offsets are left to MuPDF's repair on purpose.
    internal const string MinimalPdf = """
        %PDF-1.7
        1 0 obj << /Type /Catalog /Pages 2 0 R >> endobj
        2 0 obj << /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 >> endobj
        3 0 obj << /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Contents 5 0 R /Resources << /Font << /F1 6 0 R >> >> >> endobj
        4 0 obj << /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Contents 5 0 R /Resources << /Font << /F1 6 0 R >> >> >> endobj
        5 0 obj << /Length 120 >> stream
        0.2 0.4 0.8 rg 60 700 475 60 re f
        BT /F1 32 Tf 1 1 1 rg 80 718 Td (SalPDF - MuPDF) Tj ET
        BT /F1 14 Tf 0 0 0 rg 60 660 Td (Halo dunia / Hello world) Tj ET
        endstream endobj
        6 0 obj << /Type /Font /Subtype /Type1 /BaseFont /Helvetica >> endobj
        trailer << /Root 1 0 R /Size 7 >>
        %%EOF
        """;
}
