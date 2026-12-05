// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SalPDF.UI.ViewModels;
using Xunit;
using static SalPDF.UI.Tests.TestSupport;

namespace SalPDF.UI.Tests;

/// <summary>The page viewer shows whole pages: nothing is cut off on the right, and fit-width settles at one zoom.</summary>
public sealed class ViewerLayoutTests
{
    [AvaloniaTheory]
    [InlineData(1280, 820)]
    [InlineData(1000, 700)]
    [InlineData(820, 600)]
    public async Task FitWidth_ShowsTheWholePage(double width, double height)
    {
        using var temp = new TempFolder();
        var (window, viewModel) = Show(() => new FakeEngine(3));
        window.Width = width;
        window.Height = height;
        await viewModel.OpenPathAsync(temp.File("a.pdf"));
        var document = viewModel.SelectedDocument!;
        Assert.True(document.ThumbnailsVisible);
        await WaitUntilAsync(() => document.Pages[0].Image is not null, "the first page");
        Capture(window, $"layout-{width}x{height}");

        AssertWholePageVisible(window, document);
        var zoom = document.Zoom;
        for (var i = 0; i < 5; i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(10);
        }
        Assert.Equal(zoom, document.Zoom); // no feedback loop between the zoom and the scroll bars

        // Narrower window: the page follows.
        window.Width = width - 200;
        await WaitUntilAsync(() => document.Zoom < zoom - 1e-3, "fit-width after the resize");
        AssertWholePageVisible(window, document);
        await viewModel.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task ZoomedIn_ThePageCanBeScrolledSideways()
    {
        using var temp = new TempFolder();
        var (window, viewModel) = Show(() => new FakeEngine(2));
        await viewModel.OpenPathAsync(temp.File("a.pdf"));
        var document = viewModel.SelectedDocument!;
        for (var i = 0; i < 4; i++) document.ZoomInCommand.Execute(null);
        await WaitUntilAsync(() => document.Pages[0].Image is not null, "the zoomed page");
        var scroller = window.GetVisualDescendants().OfType<ScrollViewer>().First(s => s.Name == "Scroller");
        Assert.True(scroller.Extent.Width >= document.Pages[0].Width + 2 * DocumentViewModel.PageGap - 1,
            $"extent {scroller.Extent.Width} covers the page {document.Pages[0].Width}");
        scroller.Offset = new Vector(scroller.Extent.Width, scroller.Offset.Y);
        Dispatcher.UIThread.RunJobs();
        var surface = Surface(window, document, 0);
        var right = surface.TranslatePoint(new Point(surface.Bounds.Width, 0), scroller)!.Value.X;
        Assert.InRange(right, 0, scroller.Viewport.Width + 0.5); // scrolled to the end, the right edge shows
        await viewModel.DisposeAsync();
    }

    /// <summary>Pages that scrolled away free their bitmaps (a recycled container used to keep every visited page's).</summary>
    [AvaloniaFact]
    public async Task PagingThroughALongDocument_KeepsOnlyTheVisiblePagesInMemory()
    {
        using var temp = new TempFolder();
        var (_, viewModel) = Show(() => new FakeEngine(30));
        await viewModel.OpenPathAsync(temp.File("long.pdf"));
        var document = viewModel.SelectedDocument!;
        for (var i = 0; i < 29; i++)
        {
            document.NextPageCommand.Execute(null);
            var target = document.Pages[i + 1];
            await WaitUntilAsync(() => target.Image is not null, $"page {i + 2}");
        }
        Assert.InRange(document.Pages.Count(p => p.Image is not null), 1, 3);
        Assert.True(document.Pages.Count(p => p.Thumbnail is not null) < 15, "thumbnails also follow the strip's scroll position");
        await viewModel.DisposeAsync();
    }

    private static Border Surface(Window window, DocumentViewModel document, int page) =>
        window.GetVisualDescendants().OfType<Border>().First(b => b.Name == "PageSurface" && b.DataContext == document.Pages[page]);

    private static void AssertWholePageVisible(Window window, DocumentViewModel document)
    {
        Dispatcher.UIThread.RunJobs();
        var scroller = window.GetVisualDescendants().OfType<ScrollViewer>().First(s => s.Name == "Scroller");
        var surface = Surface(window, document, 0);
        var left = surface.TranslatePoint(default, scroller)!.Value.X;
        var right = surface.TranslatePoint(new Point(surface.Bounds.Width, 0), scroller)!.Value.X;
        var windowRight = surface.TranslatePoint(new Point(surface.Bounds.Width, 0), window)!.Value.X;
        Assert.True(left >= 0, $"left edge {left} is visible");
        Assert.True(right <= scroller.Viewport.Width, $"right edge {right} inside the viewport {scroller.Viewport.Width}");
        Assert.True(windowRight <= window.Bounds.Width, $"right edge {windowRight} inside the window {window.Bounds.Width}");
        Assert.Equal(0, scroller.Offset.X);
    }
}

public sealed class WindowPlacementTests
{
    [Theory]
    [InlineData(1280, 820, 1920, 1040, true)]  // 1920 × 1080 at 100 %
    [InlineData(1280, 820, 1536, 824, false)]  // 1920 × 1080 at 125 %: too tall
    [InlineData(1280, 820, 1093, 590, false)]  // 1366 × 768 at 125 %: too wide and too tall
    [InlineData(1000, 640, 1093, 700, true)]
    [InlineData(1280, 820, 0, 0, true)]        // unknown screen: keep the size
    public void Fit_KeepsTheSizeOnlyWhenTheWholeWindowFits(double width, double height, double areaWidth, double areaHeight, bool keeps)
    {
        var result = SalPDF.UI.Services.WindowPlacement.Fit(new Size(width, height), new Size(areaWidth, areaHeight));
        Assert.Equal(keeps, result is not null);
        if (keeps) Assert.Equal(new Size(width, height), result!.Value);
    }
}

public sealed class FitZoomTests
{
    [Theory]
    [InlineData(1000, 700, 1000, 700, false)]
    [InlineData(1000, 700, 986, 700, true)]   // smaller: refit, or the page is cut off
    [InlineData(1000, 700, 1012, 700, false)] // a scroll bar hid: keep the zoom (no feedback loop)
    [InlineData(1000, 700, 1100, 700, true)]  // the window grew
    [InlineData(1000, 700, 1000, 600, false)] // fit width ignores the height
    public void FitWidth_RefitsOnlyOnRealChanges(double fw, double fh, double w, double h, bool refit) =>
        Assert.Equal(refit, DocumentViewModel.NeedsRefit(new Size(fw, fh), new Size(w, h), ZoomMode.FitWidth));

    [Fact]
    public void FitPage_AlsoFollowsTheHeight()
    {
        Assert.True(DocumentViewModel.NeedsRefit(new Size(1000, 700), new Size(1000, 600), ZoomMode.FitPage));
        Assert.True(DocumentViewModel.NeedsRefit(default, new Size(1000, 600), ZoomMode.FitWidth));
    }
}
