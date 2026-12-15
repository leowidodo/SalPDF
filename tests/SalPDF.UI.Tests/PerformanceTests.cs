// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Diagnostics;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using SalPDF.Core.Editing;
using SalPDF.Engine;
using SalPDF.Engine.MuPdf;
using Xunit;
using static SalPDF.UI.Tests.TestSupport;

namespace SalPDF.UI.Tests;

/// <summary>
/// Paging through a heavy document must never block the UI thread (Windows marks a window "Not responding" after a
/// few seconds without messages). The UI thread's work is measured per dispatcher pump: rendering happens elsewhere.
/// </summary>
public sealed class PerformanceTests(ITestOutputHelper output)
{
    [AvaloniaFact]
    public async Task RealEngine_PagingAHeavyDocument_KeepsTheUiResponsive()
    {
        if (!MuPdfEngine.IsAvailable)
        {
            Assert.False(Environment.GetEnvironmentVariable("SALPDF_REQUIRE_MUPDF") == "1", "salpdf_mupdf missing");
            Assert.Skip("Native salpdf_mupdf library not found.");
        }
        using var temp = new TempFolder();
        var path = Environment.GetEnvironmentVariable("SALPDF_PERF_PDF") is { Length: > 0 } given ? given : await HeavyPdfAsync(temp, pages: 24);
        var (window, viewModel) = Show(() => new MuPdfEngine());
        int Surfaces() => Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(window).OfType<Avalonia.Controls.Border>().Count(b => b.Name == "PageSurface" && b.IsVisible);
        viewModel.RenderScaling = 1.5; // a typical Windows laptop (150 %): bigger bitmaps
        var clock = Stopwatch.StartNew();
        await viewModel.OpenPathAsync(path);
        var document = viewModel.SelectedDocument!;
        output.WriteLine($"open: {clock.ElapsedMilliseconds} ms, {document.Pages.Count} pages");

        var longest = TimeSpan.Zero;
        var (pumps, gc) = (0, GC.GetTotalPauseDuration());
        var phase = "open";
        var slow = new List<string>();
        var blocks = new Dictionary<string, List<double>>();
        void Note(TimeSpan pump)
        {
            if (!blocks.TryGetValue(phase, out var all)) blocks[phase] = all = [];
            all.Add(pump.TotalMilliseconds);
            if (pump > longest) longest = pump;
            pumps++;
            var paused = GC.GetTotalPauseDuration();
            if (pump.TotalMilliseconds > 100) slow.Add($"{phase} {pump.TotalMilliseconds:0} ms (pump {pumps}, GC {(paused - gc).TotalMilliseconds:0} ms)");
            gc = paused;
        }
        var perPage = new List<long>();
        async Task PumpUntil(Func<bool> done, int timeoutMs)
        {
            var wait = Stopwatch.StartNew();
            while (!done() && wait.ElapsedMilliseconds < timeoutMs)
            {
                var pump = Stopwatch.StartNew();
                Dispatcher.UIThread.RunJobs();
                Note(pump.Elapsed);
                await Task.Delay(5);
            }
        }
        await PumpUntil(() => document.Pages[0].Image is not null, 20_000);
        var opening = longest; // building the page templates once
        longest = TimeSpan.Zero;
        output.WriteLine($"page containers after open: {Surfaces()}");
        phase = "next page";
        var pagesToVisit = Math.Min(document.Pages.Count - 1, 15);
        for (var i = 0; i < pagesToVisit; i++)
        {
            var step = Stopwatch.StartNew();
            var pump = Stopwatch.StartNew();
            document.NextPageCommand.Execute(null);
            Dispatcher.UIThread.RunJobs();
            Note(pump.Elapsed);
            var target = document.Pages[Math.Min(i + 1, document.Pages.Count - 1)];
            await PumpUntil(() => target.Image is not null, 20_000);
            perPage.Add(step.ElapsedMilliseconds);
        }
        // Fast paging: many page changes before any render finishes.
        phase = "fast paging";
        for (var i = 0; i < pagesToVisit; i++)
        {
            var pump = Stopwatch.StartNew();
            document.PreviousPageCommand.Execute(null);
            Dispatcher.UIThread.RunJobs();
            Note(pump.Elapsed);
        }
        await PumpUntil(() => document.Pages[0].Image is not null, 20_000);

        // Zoomed in (400 %): big bitmaps per page.
        var before = longest;
        longest = TimeSpan.Zero;
        output.WriteLine($"page containers after paging: {Surfaces()} visible, {Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(window).OfType<Avalonia.Controls.Border>().Count(b => b.Name == "PageSurface")} total, images {document.Pages.Count(p => p.Image is not null)}, thumbnails {document.Pages.Count(p => p.Thumbnail is not null)}");
        phase = "zoom";
        // Zooming three times: what zooming itself costs the UI thread shows each time.
        void Zoom(System.Windows.Input.ICommand command)
        {
            var pump = Stopwatch.StartNew();
            for (var i = 0; i < 6; i++) command.Execute(null);
            Dispatcher.UIThread.RunJobs();
            Note(pump.Elapsed);
        }
        Zoom(document.ZoomInCommand);
        for (var i = 0; i < 2; i++)
        {
            Zoom(document.ZoomOutCommand);
            Zoom(document.ZoomInCommand);
        }
        output.WriteLine($"zoom: {document.ZoomLabel}");
        var zoomed = new List<long>();
        for (var i = 0; i < 3; i++)
        {
            var step = Stopwatch.StartNew();
            document.NextPageCommand.Execute(null);
            var target = document.Pages[document.CurrentIndex];
            // The bitmap has the pixels of the display: 1.5 per DIP here.
            bool Shown() => target.Image is not null && Math.Abs(target.Image.PixelSize.Width - target.Width * viewModel.RenderScaling) < 4;
            await PumpUntil(Shown, 30_000);
            Assert.True(Shown(), $"page {target.Number} was not shown at {document.ZoomLabel}: {target.Image?.PixelSize} for {target.Width} DIPs");
            zoomed.Add(step.ElapsedMilliseconds);
        }
        output.WriteLine($"zoomed page shown after: {string.Join(", ", zoomed)} ms; longest UI-thread block {longest.TotalMilliseconds:0} ms");
        if (before > longest) longest = before;

        output.WriteLine($"slow pumps: {string.Join("; ", slow)}");
        GC.Collect();
        GC.WaitForPendingFinalizers();
        var managed = GC.GetTotalMemory(forceFullCollection: true) / (1024 * 1024);
        var working = Process.GetCurrentProcess().WorkingSet64 / (1024 * 1024);
        output.WriteLine($"page shown after: median {perPage.Order().ElementAt(perPage.Count / 2)} ms, max {perPage.Max()} ms");
        output.WriteLine($"longest UI-thread block: {longest.TotalMilliseconds:0} ms; managed {managed} MB, working set {working} MB");
        // Work on the UI thread blocks it every time a page is turned or zoomed. One long pump in a phase is the machine
        // (a busy CI runner that gave the thread no CPU), so the second longest counts, and nothing may take a second.
        foreach (var (name, all) in blocks.Where(b => b.Key != "open"))
        {
            var again = all.OrderDescending().Skip(1).FirstOrDefault();
            Assert.True(again < 250, $"the UI thread was blocked for {again:0} ms more than once ({name}): {string.Join("; ", slow)}");
        }
        Assert.True(longest < TimeSpan.FromSeconds(1), $"the UI thread was blocked for {longest.TotalMilliseconds:0} ms while paging or zooming");
        Assert.True(opening < TimeSpan.FromMilliseconds(1500), $"opening blocked the UI thread for {opening.TotalMilliseconds:0} ms");
        Assert.True(document.Pages.Count(p => p.Image is not null) <= 3, "only the pages on screen keep a bitmap");
        await viewModel.DisposeAsync();
    }

    /// <summary>A scan-like document: full A4 pages at 200 dpi with noise, the kind that is slow to decode and draw.</summary>
    private static async Task<string> HeavyPdfAsync(TempFolder temp, int pages)
    {
        const int width = 1654, height = 2339; // A4 at 200 dpi
        var stride = (width * 3 + 3) & ~3;
        var data = new byte[54 + stride * height];
        void I32(int at, int v) => BitConverter.TryWriteBytes(data.AsSpan(at, 4), v);
        data[0] = (byte)'B';
        data[1] = (byte)'M';
        I32(2, data.Length);
        I32(10, 54);
        I32(14, 40);
        I32(18, width);
        I32(22, height);
        BitConverter.TryWriteBytes(data.AsSpan(26, 2), (short)1);
        BitConverter.TryWriteBytes(data.AsSpan(28, 2), (short)24);
        I32(34, stride * height);
        I32(38, 7874);
        I32(42, 7874);
        var random = new Random(42);
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            var ink = (y / 40 % 2 == 0) && (x / 9 % 7 != 0) && x > 150 && x < width - 150;
            var v = (byte)(ink ? 40 + random.Next(30) : 225 + random.Next(30));
            data.AsSpan(54 + y * stride + x * 3, 3).Fill(v);
        }
        var image = Path.Combine(temp.Path, "scan.bmp");
        await File.WriteAllBytesAsync(image, data);
        var output = Path.Combine(temp.Path, "heavy.pdf");
        using var engine = new MuPdfEngine();
        await PdfComposer.MergeAsync(engine, [.. Enumerable.Repeat(new PdfSource(image), pages)], output);
        return output;
    }
}
