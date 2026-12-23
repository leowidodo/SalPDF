// Copyright (C) 2026 SalSoftware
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
using SalPDF.UI.Resources;
using SalPDF.UI.ViewModels;
using SalPDF.UI.Views;
using SkiaSharp;
using Xunit;
using static SalPDF.UI.Tests.TestSupport;

namespace SalPDF.UI.Tests;

/// <summary>Pages dragged to another place in the thumbnails, and copied, cut and pasted there.</summary>
public sealed class PageMovePasteTests
{
    private static string Order(DocumentViewModel document) => string.Concat(document.Session.Pages.Select(p => p.SourcePageIndex + 1));

    private static ListBox List(Window window) => window.GetVisualDescendants().OfType<ListBox>().First(l => l.Name == "Thumbnails");

    private static Border Line(Window window) => window.GetVisualDescendants().OfType<Border>().First(l => l.Name == "PageDropLine");

    /// <summary>A point on the thumbnail of a page, <paramref name="down"/> of its height from the top.</summary>
    private static Point On(Window window, int index, double down = 0.5)
    {
        var item = List(window).ContainerFromIndex(index)!;
        return item.TranslatePoint(new Point(item.Bounds.Width / 2, item.Bounds.Height * down), window)!.Value;
    }

    private static void Click(Window window, int index, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.MouseDown(On(window, index), MouseButton.Left, modifiers);
        window.MouseUp(On(window, index), MouseButton.Left, modifiers);
        Dispatcher.UIThread.RunJobs();
    }

    private static void Drag(Window window, int from, Point to, RawInputModifiers modifiers = RawInputModifiers.None, bool drop = true)
    {
        var start = On(window, from);
        window.MouseDown(start, MouseButton.Left);
        window.MouseMove(start + new Point(0, 8), RawInputModifiers.LeftMouseButton | modifiers);
        window.MouseMove(to, RawInputModifiers.LeftMouseButton | modifiers);
        Dispatcher.UIThread.RunJobs();
        if (!drop) return;
        window.MouseUp(to, MouseButton.Left, modifiers);
        Dispatcher.UIThread.RunJobs();
    }

    private static async Task<(MainWindow Window, MainWindowViewModel ViewModel, DocumentViewModel Document)> OpenAsync(TempFolder temp, int pages, FakeInteractions? ui = null)
    {
        var (window, viewModel) = Show(() => new FakeEngine(pages), ui);
        window.Height = 1000;
        await viewModel.OpenPathAsync(temp.File("pages.pdf"));
        var document = viewModel.SelectedDocument!;
        document.SmallerThumbnailsCommand.Execute(null);
        document.SmallerThumbnailsCommand.Execute(null);
        await WaitUntilAsync(() => document.Pages[0].Thumbnail is not null && List(window).ContainerFromIndex(Math.Min(pages, 4) - 1) is not null, "the thumbnails");
        return (window, viewModel, document);
    }

    private static int[] Picked(DocumentViewModel document) => [.. document.SelectedThumbnails.Select(p => p.Index).Order()];

    [AvaloniaFact]
    public async Task DraggedPage_GoesWhereTheLineShows_AndOneUndoBringsItBack()
    {
        using var temp = new TempFolder();
        var (window, viewModel, document) = await OpenAsync(temp, 5);
        Drag(window, 0, On(window, 2, 0.8), drop: false);
        Assert.True(document.Pages[0].IsDragged);
        var line = Line(window);
        Assert.True(line.IsVisible);
        Assert.Equal(On(window, 3, 0).Y, line.TranslatePoint(new Point(0, 1.5), window)!.Value.Y, 3.0); // between pages 3 and 4
        Capture(window, "page-drag");
        window.MouseUp(On(window, 2, 0.8), MouseButton.Left);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal("23145", Order(document));
        Assert.Equal(2, document.CurrentIndex);
        Assert.Equal([2], Picked(document));
        Assert.False(line.IsVisible);
        Assert.DoesNotContain(document.Pages, p => p.IsDragged);
        Assert.Equal([1, 2, 3, 4, 5], document.Pages.Select(p => p.Number));
        Capture(window, "page-dropped");
        document.UndoCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("12345", Order(document));
        Assert.False(document.Session.IsModified);

        // Up, to the very top.
        Drag(window, 3, On(window, 0, 0.1));
        Assert.Equal("41235", Order(document));
        // A little shake is a click, not a move.
        window.MouseDown(On(window, 1), MouseButton.Left);
        window.MouseMove(On(window, 1) + new Point(2, 2), RawInputModifiers.LeftMouseButton);
        window.MouseUp(On(window, 1) + new Point(2, 2), MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("41235", Order(document));
        Assert.Equal(1, document.CurrentIndex);
        await viewModel.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task SeveralPagesPicked_AreDraggedTogether_AndCtrlDropsCopies()
    {
        using var temp = new TempFolder();
        var (window, viewModel, document) = await OpenAsync(temp, 5);
        Click(window, 0);
        Click(window, 2, RawInputModifiers.Control);
        Assert.Equal([0, 2], Picked(document));
        Drag(window, 0, On(window, 3, 0.9));
        Assert.Equal("24135", Order(document));
        Assert.Equal([2, 3], Picked(document));

        Drag(window, 3, On(window, 0, 0.1), RawInputModifiers.Control);
        Assert.Equal("1324135", Order(document));
        Assert.Equal([0, 1], Picked(document));
        document.UndoCommand.Execute(null);
        Assert.Equal("24135", Order(document));

        // A click without moving on one of the picked pages picks only that one.
        Click(window, 1);
        Click(window, 2, RawInputModifiers.Control);
        Assert.Equal(2, Picked(document).Length);
        Click(window, 1);
        Assert.Equal([1], Picked(document));
        Assert.Equal(1, document.CurrentIndex);
        await viewModel.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task EscOrLettingGoOutsideTheList_MovesNothing()
    {
        using var temp = new TempFolder();
        var (window, viewModel, document) = await OpenAsync(temp, 5);
        Drag(window, 0, On(window, 2, 0.8), drop: false);
        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Assert.False(Line(window).IsVisible);
        window.MouseUp(On(window, 2, 0.8), MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("12345", Order(document));

        Drag(window, 0, new Point(700, 500));
        Assert.Equal("12345", Order(document));
        Assert.False(document.Session.IsModified);
        await viewModel.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task DragAtTheBottom_ScrollsTheListOn()
    {
        using var temp = new TempFolder();
        var (window, viewModel, document) = await OpenAsync(temp, 40);
        var list = List(window);
        var bottom = list.TranslatePoint(new Point(list.Bounds.Width / 2, list.Bounds.Height - 4), window)!.Value;
        Drag(window, 0, bottom, drop: false);
        await WaitUntilAsync(() => list.Scroll!.Offset.Y > 1500, "the list to scroll");
        window.MouseUp(bottom, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.True(document.CurrentIndex > 10, $"dropped at {document.CurrentIndex}");
        Assert.Equal(0, document.Session.Pages[document.CurrentIndex].SourcePageIndex);
        await viewModel.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task CopyCutAndPaste_WithTheKeysOfTheThumbnails()
    {
        using var temp = new TempFolder();
        var ui = new FakeInteractions();
        var (window, viewModel, document) = await OpenAsync(temp, 5, ui);
        Click(window, 0);
        Click(window, 1, RawInputModifiers.Control);
        window.KeyPressQwerty(PhysicalKey.C, RawInputModifiers.Control);
        await WaitUntilAsync(() => document.Status.Contains("copied", StringComparison.Ordinal), "the copy");
        Click(window, 3);
        window.KeyPressQwerty(PhysicalKey.V, RawInputModifiers.Control);
        await WaitUntilAsync(() => document.Pages.Count == 7, "the pasted pages");
        Assert.Equal("1234125", Order(document));
        Assert.Equal([4, 5], Picked(document));
        Assert.Equal(4, document.CurrentIndex);
        Capture(window, "page-pasted");

        // Cut asks nothing (undo brings the pages back) and is one step.
        window.KeyPressQwerty(PhysicalKey.X, RawInputModifiers.Control);
        await WaitUntilAsync(() => document.Pages.Count == 5, "the cut");
        Assert.Equal("12345", Order(document));
        document.UndoCommand.Execute(null);
        Assert.Equal("1234125", Order(document));

        // Ctrl+V while the pages themselves have the keyboard pastes the pages too.
        document.GoToPageNumber("7");
        document.PasteCommand.Execute(null);
        await WaitUntilAsync(() => document.Pages.Count == 9, "the pages pasted from the page view");
        Assert.Equal("123412512", Order(document));

        // All pages cannot be cut.
        List(window).SelectAll();
        Dispatcher.UIThread.RunJobs();
        document.CutPagesCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(9, document.Pages.Count);
        Assert.Equal([Strings.CannotDeleteAll], ui.Messages);
        await viewModel.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task RightClickMenus_OfferCopyAndPaste()
    {
        using var temp = new TempFolder();
        var (window, viewModel, document) = await OpenAsync(temp, 3);
        var menus = new[] { List(window).ContextMenu!, window.GetVisualDescendants().OfType<ItemsControl>().First(c => c.Name == "PageList").ContextMenu! };
        foreach (var menu in menus)
        {
            var headers = menu.Items.OfType<MenuItem>().Select(i => i.Header).ToList();
            Assert.Contains(Strings.CopyPage, headers);
            Assert.Contains(Strings.CutPage, headers);
            Assert.Contains(Strings.PastePage, headers);
        }
        menus[0].Open();
        Dispatcher.UIThread.RunJobs();
        Capture(window, "page-menu");
        menus[0].Close();
        await viewModel.DisposeAsync();
    }

    private static string RealPdf(TempFolder temp, string name, params string[] pages)
    {
        var path = Path.Combine(temp.Path, name);
        using var stream = File.Create(path);
        using var document = SKDocument.CreatePdf(stream);
        using var font = new SKFont(SKTypeface.Default, 24);
        using var paint = new SKPaint { Color = SKColors.Black };
        foreach (var text in pages)
        {
            document.BeginPage(300, 400).DrawText(text, 40, 100, font, paint);
            document.EndPage();
        }
        document.Close();
        return path;
    }

    private static string[] Texts(string path)
    {
        using var engine = new MuPdfEngine();
        using var document = engine.Open(path);
        return [.. Enumerable.Range(0, document.PageCount).Select(i => document.ExtractText(i).GetText().Trim())];
    }

    /// <summary>Copied in one document and pasted in another, whose first file is saved over before the second is saved.</summary>
    [AvaloniaFact]
    public async Task RealEngine_PagesGoFromOneDocumentToAnother()
    {
        if (!MuPdfEngine.IsAvailable)
        {
            Assert.False(Environment.GetEnvironmentVariable("SALPDF_REQUIRE_MUPDF") == "1", "salpdf_mupdf missing");
            Assert.Skip("Native salpdf_mupdf library not found.");
        }
        using var temp = new TempFolder();
        var (first, second) = (RealPdf(temp, "first.pdf", "alpha", "beta", "gamma"), RealPdf(temp, "second.pdf", "one", "two"));
        var (window, viewModel) = Show(() => new MuPdfEngine());
        await viewModel.OpenPathAsync(first);
        await viewModel.OpenPathAsync(second);
        var (from, into) = (viewModel.Documents[0], viewModel.Documents[1]);
        from.GoToPage(1);
        await from.CopyPagesCommand.ExecuteAsync(null);
        into.GoToPage(0);
        await into.PastePagesCommand.ExecuteAsync(null);
        Assert.Equal(3, into.Pages.Count);
        await WaitUntilAsync(() => into.Pages[1].Image is not null, "the pasted page");
        Capture(window, "page-pasted-other");

        // The first document moves on and is saved over; the pasted page stays what it was.
        from.GoToPage(0);
        await from.CutPagesCommand.ExecuteAsync(null);
        Assert.True(await from.SaveToAsync(first));
        Assert.Equal(["beta", "gamma"], Texts(first));
        await into.PastePagesCommand.ExecuteAsync(null); // "alpha", cut before that save
        Assert.True(await into.SaveToAsync(second));
        Assert.Equal(["one", "beta", "alpha", "two"], Texts(second));
        Assert.Equal("", string.Join(',', ((FakeInteractions)viewModel.Interactions!).Messages));
        await viewModel.DisposeAsync();
    }
}
