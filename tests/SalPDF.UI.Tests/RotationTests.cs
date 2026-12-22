// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SalPDF.Engine;
using SalPDF.Engine.MuPdf;
using SalPDF.UI.ViewModels;
using SalPDF.UI.Views;
using Xunit;
using static SalPDF.UI.Tests.TestSupport;

namespace SalPDF.UI.Tests;

/// <summary>
/// Turning pages: the page looked at (or clicked, or picked in the thumbnails) is the one that turns, however often,
/// at every zoom and wherever it stands in the document; and the pages stand exactly where the viewer believes.
/// </summary>
public sealed class RotationTests
{
    private static async Task<(MainWindow Window, MainWindowViewModel ViewModel, DocumentViewModel Document)> OpenAsync(TempFolder temp, int pages)
    {
        var (window, viewModel) = Show(() => new FakeEngine(pages));
        await viewModel.OpenPathAsync(temp.File("a.pdf"));
        var document = viewModel.SelectedDocument!;
        await WaitUntilAsync(() => document.Pages[0].Image is not null, "the first page");
        return (window, viewModel, document);
    }

    private static ScrollViewer Scroller(Window window) => window.GetVisualDescendants().OfType<ScrollViewer>().First(s => s.Name == "Scroller");

    private static List<Border> Surfaces(Window window) =>
        [.. window.GetVisualDescendants().OfType<Border>().Where(b => b.Name == "PageSurface" && b.IsEffectivelyVisible && b.DataContext is PageViewModel)];

    private static async Task SettleAsync()
    {
        for (var i = 0; i < 8; i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(5);
        }
        Dispatcher.UIThread.RunJobs();
    }

    private static string Rotations(DocumentViewModel d) => string.Join(",", d.Session.Pages.Select(p => p.Rotation));

    /// <summary>Every page on screen stands where the view model counts it (the current page is worked out from that).</summary>
    private static void AssertPagesStandWhereTheyAreCounted(Window window, DocumentViewModel d, string when)
    {
        var scroller = Scroller(window);
        var surfaces = Surfaces(window);
        Assert.NotEmpty(surfaces);
        foreach (var surface in surfaces)
        {
            var page = (PageViewModel)surface.DataContext!;
            var y = surface.TranslatePoint(default, scroller)!.Value.Y + scroller.Offset.Y;
            Assert.True(Math.Abs(y - d.PageTop(page.Index)) < 2, $"{when}: page {page.Number} stands at {y:F0}, counted at {d.PageTop(page.Index):F0}");
            Assert.Equal(page.Width, surface.Bounds.Width, 1.5);
            Assert.Equal(page.Height, surface.Bounds.Height, 1.5);
        }
    }

    [AvaloniaTheory]
    [InlineData(2, "width")]
    [InlineData(2, "page")]
    [InlineData(2, "small")]
    [InlineData(2, "large")]
    [InlineData(5, "width")]
    [InlineData(5, "page")]
    [InlineData(5, "small")]
    [InlineData(5, "large")]
    public async Task ThePageGoneTo_IsTheOneThatTurns_HoweverOften(int pages, string zoom)
    {
        using var temp = new TempFolder();
        var (window, viewModel, document) = await OpenAsync(temp, pages);
        switch (zoom)
        {
            case "page": document.FitPageCommand.Execute(null); break;
            case "small": document.SetZoom(0.25, ZoomMode.Custom); break;
            case "large": document.SetZoom(2, ZoomMode.Custom); break;
        }
        await SettleAsync();
        var expected = new int[pages];
        for (var i = pages - 1; i >= 0; i--)
        {
            document.GoToPageNumber((i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture));
            await SettleAsync();
            foreach (var clockwise in new[] { false, false, false, true, true, true, true })
            {
                (clockwise ? document.RotateRightCommand : document.RotateLeftCommand).Execute(null);
                await SettleAsync();
                expected[i] = (expected[i] + (clockwise ? 90 : 270)) % 360;
                Assert.Equal(string.Join(",", expected), Rotations(document));
                Assert.Equal(i, document.CurrentIndex);
                AssertPagesStandWhereTheyAreCounted(window, document, $"page {i + 1} at {expected[i]}°");
                Assert.True(Surfaces(window).Any(s => s.DataContext == document.Pages[i]), $"page {i + 1} is on screen");
            }
        }
        Assert.Contains(document.Pages, p => p.Size.Width > p.Size.Height);
        await WaitUntilAsync(() => Surfaces(window).All(s => ((PageViewModel)s.DataContext!).Image is not null), "every page on screen drawn");
        window.Close();
        await viewModel.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task UndoOfARotation_KeepsThePageNumberRight()
    {
        using var temp = new TempFolder();
        var (window, viewModel, document) = await OpenAsync(temp, 6);
        document.RotateRightCommand.Execute(null);
        await SettleAsync();
        document.GoToPageNumber("4");
        await SettleAsync();
        document.UndoCommand.Execute(null);
        await SettleAsync();
        Assert.Equal(3, document.CurrentIndex);
        document.GoToPageNumber("6");
        await SettleAsync();
        Assert.Equal(5, document.CurrentIndex);
        AssertPagesStandWhereTheyAreCounted(window, document, "after undo");
        window.Close();
        await viewModel.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task ScrollingThroughMixedPages_CountsThePageShown()
    {
        using var temp = new TempFolder();
        var (window, viewModel, document) = await OpenAsync(temp, 9);
        foreach (var i in new[] { 0, 3, 4, 8 })
        {
            document.GoToPage(i);
            document.RotateRightCommand.Execute(null);
            await SettleAsync();
        }
        var scroller = Scroller(window);
        var last = -1;
        for (double y = 0; ; y += 90)
        {
            scroller.Offset = new Vector(0, y);
            await SettleAsync();
            AssertPagesStandWhereTheyAreCounted(window, document, $"scrolled to {y}");
            Assert.True(document.CurrentIndex >= last, "scrolling down never goes back a page");
            var current = Surfaces(window).Single(s => s.DataContext == document.Pages[document.CurrentIndex]);
            var top = current.TranslatePoint(default, scroller)!.Value.Y;
            Assert.True(top < scroller.Viewport.Height && top + current.Bounds.Height > 0, "the current page is on screen");
            last = document.CurrentIndex;
            if (scroller.Offset.Y < y) break; // the end
        }
        Assert.Equal(8, last);
        window.Close();
        await viewModel.DisposeAsync();
    }

    [AvaloniaTheory]
    [InlineData(MouseButton.Left)]
    [InlineData(MouseButton.Right)]
    public async Task AClickedPage_IsTheOneThatTurns(MouseButton button)
    {
        using var temp = new TempFolder();
        var (window, viewModel, document) = await OpenAsync(temp, 4);
        document.SetZoom(0.25, ZoomMode.Custom); // several pages on screen
        await SettleAsync();
        foreach (var i in new[] { 1, 0, 2 })
        {
            var surface = Surfaces(window).Single(s => s.DataContext == document.Pages[i]);
            var at = surface.TranslatePoint(new Point(surface.Bounds.Width / 2, 20), window)!.Value;
            window.MouseDown(at, button);
            window.MouseUp(at, button);
            await SettleAsync();
            Assert.Equal(i, document.CurrentIndex);
            if (button == MouseButton.Right) window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None); // its menu
            document.RotateRightCommand.Execute(null);
            await SettleAsync();
            Assert.Equal(90, document.Session.Pages[i].Rotation);
        }
        Assert.Equal("90,90,90,0", Rotations(document));
        window.Close();
        await viewModel.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task ThumbnailsPicked_StayPicked_SoEveryClickTurnsThem()
    {
        using var temp = new TempFolder();
        var (window, viewModel, document) = await OpenAsync(temp, 5);
        var list = window.GetVisualDescendants().OfType<ListBox>().First(l => l.Name == "Thumbnails");
        list.SelectedItems!.Add(document.Pages[1]);
        list.SelectedItems!.Add(document.Pages[2]);
        await SettleAsync();
        document.RotateLeftCommand.Execute(null);
        document.RotateLeftCommand.Execute(null);
        await SettleAsync();
        Assert.Equal("0,180,180,0,0", Rotations(document));
        document.RotateRightCommand.Execute(null);
        await SettleAsync();
        Assert.Equal("0,270,270,0,0", Rotations(document));
        document.UndoCommand.Execute(null); // one click is one step
        Assert.Equal("0,180,180,0,0", Rotations(document));
        await SettleAsync();

        // Elsewhere in the document, the page looked at turns, not the ones picked before.
        document.GoToPageNumber("5");
        await SettleAsync();
        document.RotateRightCommand.Execute(null);
        Assert.Equal("0,180,180,0,90", Rotations(document));
        window.Close();
        await viewModel.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task RotatePagesDialog_TurnsAllOrTheOnesAskedFor_InOneStep()
    {
        using var temp = new TempFolder();
        var ui = new FakeInteractions();
        var (window, viewModel) = Show(() => new FakeEngine(6), ui);
        await viewModel.OpenPathAsync(temp.File("a.pdf"));
        var document = viewModel.SelectedDocument!;
        document.GoToPageNumber("3");
        await SettleAsync();

        async Task AskAsync(int degrees, PageScope scope, string range = "")
        {
            ui.Dialog = d =>
            {
                var dialog = (RotatePagesDialogViewModel)d;
                dialog.Direction = dialog.Directions.Single(c => c.Value == degrees);
                dialog.Pages.Scope = scope;
                dialog.Pages.RangeText = range;
                return dialog.CanAccept;
            };
            await document.RotatePagesCommand.ExecuteAsync(null);
            await SettleAsync();
            Assert.Equal(2, document.CurrentIndex);
            AssertPagesStandWhereTheyAreCounted(window, document, $"{degrees} {scope} {range}");
        }

        await AskAsync(90, PageScope.All);
        Assert.Equal("90,90,90,90,90,90", Rotations(document));
        await AskAsync(-90, PageScope.Range, "1, 4-6");
        Assert.Equal("0,90,90,0,0,0", Rotations(document));
        await AskAsync(180, PageScope.Current);
        Assert.Equal("0,90,270,0,0,0", Rotations(document));
        await AskAsync(90, PageScope.Range, "7-9"); // not in the document: nothing turns
        Assert.Equal("0,90,270,0,0,0", Rotations(document));
        document.UndoCommand.Execute(null);
        document.UndoCommand.Execute(null);
        Assert.Equal("90,90,90,90,90,90", Rotations(document));
        document.UndoCommand.Execute(null);
        Assert.Equal("0,0,0,0,0,0", Rotations(document));
        document.RedoCommand.Execute(null);
        Assert.Equal("90,90,90,90,90,90", Rotations(document));

        // Pages picked in the thumbnails are filled in.
        document.SelectedThumbnails.Add(document.Pages[2]);
        document.SelectedThumbnails.Add(document.Pages[4]);
        ui.Dialog = d => ((RotatePagesDialogViewModel)d).Pages is { Scope: PageScope.Range, RangeText: "3, 5" };
        await document.RotatePagesCommand.ExecuteAsync(null);
        Assert.Equal("90,90,180,90,180,90", Rotations(document));
        window.Close();
        await viewModel.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task RotatePages_IsOnlyForSeveralPages()
    {
        using var temp = new TempFolder();
        var (window, viewModel, document) = await OpenAsync(temp, 1);
        Assert.False(document.RotatePagesCommand.CanExecute(null));
        document.RotateLeftCommand.Execute(null);
        document.RotateRightCommand.Execute(null);
        Assert.Equal("0", Rotations(document));
        window.Close();
        await viewModel.DisposeAsync();
    }

    /// <summary>Pages of different paper, some turned in the file itself, each with one black corner.</summary>
    private static string MixedPdf()
    {
        (string Box, int Rotate)[] pages = [("0 0 595 842", 0), ("0 0 595 420", 0), ("0 0 595 842", 90), ("0 0 612 792", 180), ("0 0 842 1191", 270), ("0 0 420 595", 0)];
        var objects = new List<string>
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            $"<< /Type /Pages /Count {pages.Length} /Kids [{string.Join(" ", pages.Select((_, i) => $"{4 + i} 0 R"))}] >>",
            "<< /Length 38 >>\nstream\n0 0 0 rg 0 0 90 160 re f              \nendstream",
        };
        objects.AddRange(pages.Select(p => $"<< /Type /Page /Parent 2 0 R /MediaBox [{p.Box}] /Rotate {p.Rotate} /Contents 3 0 R /Resources << >> >>"));
        return "%PDF-1.4\n" + string.Concat(objects.Select((o, i) => $"{i + 1} 0 obj\n{o}\nendobj\n")) + "trailer << /Root 1 0 R /Size 20 >>\n%%EOF\n";
    }

    /// <summary>Quarter turns to the right that make <paramref name="before"/> into <paramref name="after"/>, from the black corner.</summary>
    private static int Turns(PdfBitmap before, PdfBitmap after)
    {
        static int Corner(PdfBitmap b)
        {
            (int X, int Y)[] corners = [(5, 5), (b.Width - 6, 5), (b.Width - 6, b.Height - 6), (5, b.Height - 6)]; // clockwise
            return Array.FindIndex(corners, c => b.Pixels[c.Y * b.Stride + c.X * 4] < 100);
        }
        Assert.True(Corner(before) >= 0 && Corner(after) >= 0, "a black corner on each");
        return (Corner(after) - Corner(before) + 4) % 4;
    }

    [AvaloniaFact]
    public async Task RealEngine_MixedPages_TurnAndSaveAsShown()
    {
        if (!MuPdfEngine.IsAvailable)
        {
            Assert.False(Environment.GetEnvironmentVariable("SALPDF_REQUIRE_MUPDF") == "1", "salpdf_mupdf missing");
            Assert.Skip("Native salpdf_mupdf library not found.");
        }
        using var temp = new TempFolder();
        var source = temp.File("mixed.pdf", MixedPdf());
        var ui = new FakeInteractions { SaveFile = Path.Combine(temp.Path, "turned.pdf") };
        var (window, viewModel) = Show(() => new MuPdfEngine(), ui);
        await viewModel.OpenPathAsync(source);
        var document = viewModel.SelectedDocument!;
        await WaitUntilAsync(() => document.Pages.Count == 6 && document.Pages.All(p => p.SizeKnown), "the page sizes");
        await SettleAsync();
        var turns = new[] { 1, 3, 2, 1, 3, 0 }; // to the right
        for (var i = 0; i < 6; i++)
        {
            document.GoToPage(i);
            await SettleAsync();
            // Left past the start and back: ends at the same turn.
            for (var n = 0; n < 5; n++) document.RotateLeftCommand.Execute(null);
            for (var n = 0; n < 5 + turns[i]; n++) document.RotateRightCommand.Execute(null);
            await SettleAsync();
            Assert.Equal(i, document.CurrentIndex);
            AssertPagesStandWhereTheyAreCounted(window, document, $"page {i + 1}");
        }
        Assert.Equal(string.Join(",", turns.Select(t => t * 90)), Rotations(document));
        await WaitUntilAsync(() => Surfaces(window).All(s => ((PageViewModel)s.DataContext!).Image is not null), "the pages drawn");
        Capture(window, "rotated-mixed");

        using var engine = new MuPdfEngine();
        using (var original = engine.Open(source))
            for (var i = 0; i < 6; i++)
            {
                var shown = await document.Renderer.RenderAsync(document.Session.Pages[i], 36, CancellationToken.None);
                Assert.Equal(turns[i], Turns(original.Render(i, 36), shown));
                Assert.Equal(shown.Width > shown.Height, document.Pages[i].Width > document.Pages[i].Height);
            }

        var sizes = document.Pages.Select(p => p.Size).ToList();
        await document.SaveAsCommand.ExecuteAsync(null);
        await WaitUntilAsync(() => !document.Session.IsModified && document.Pages.All(p => p.SizeKnown), "the file saved");
        Assert.Equal(5, document.CurrentIndex);
        Assert.Equal(sizes, document.Pages.Select(p => p.Size));
        using (var original = engine.Open(source))
        using (var saved = engine.Open(ui.SaveFile))
            for (var i = 0; i < 6; i++)
            {
                var size = saved.GetPageSize(i);
                Assert.Equal(sizes[i].Width, size.Width, 0.5);
                Assert.Equal(sizes[i].Height, size.Height, 0.5);
                Assert.Equal(turns[i], Turns(original.Render(i, 36), saved.Render(i, 36)));
            }
        window.Close();
        await viewModel.DisposeAsync();
    }
}
