// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Diagnostics;
using SalPDF.Core.Tests.Editing;
using SalPDF.Core.Viewing;
using SalPDF.Engine.MuPdf;
using Xunit;

namespace SalPDF.Core.Tests;

public sealed class PriorityGateTests(ITestOutputHelper output)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task WaitingVisibleWork_GoesBeforeWaitingThumbnails()
    {
        var gate = new PriorityGate();
        await gate.WaitAsync(RenderPriority.Normal, Token);
        var order = new List<string>();
        var thumbnail1 = Take("thumbnail 1", RenderPriority.Background);
        var thumbnail2 = Take("thumbnail 2", RenderPriority.Background);
        var page = Take("page", RenderPriority.Normal);
        gate.Release();
        await Task.WhenAll(thumbnail1, thumbnail2, page);
        Assert.Equal(["page", "thumbnail 1", "thumbnail 2"], order);

        async Task Take(string name, RenderPriority priority)
        {
            await gate.WaitAsync(priority, Token);
            lock (order) order.Add(name);
            await Task.Yield();
            gate.Release();
        }
    }

    [Fact]
    public async Task ACancelledWaiter_LeavesTheQueue()
    {
        var gate = new PriorityGate();
        await gate.WaitAsync(RenderPriority.Normal, Token);
        using var cts = new CancellationTokenSource();
        var cancelled = gate.WaitAsync(RenderPriority.Normal, cts.Token);
        var next = gate.WaitAsync(RenderPriority.Background, Token);
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled);
        gate.Release();
        await next.WaitAsync(TimeSpan.FromSeconds(5), Token); // the gate went to the remaining waiter
        gate.Release();
        await gate.WaitAsync(RenderPriority.Normal, Token).WaitAsync(TimeSpan.FromSeconds(5), Token); // and is free again
    }

    /// <summary>A page that scrolled away stops rendering in MuPDF instead of holding the document until it is done.</summary>
    [Fact]
    public void RealEngine_CancelledRenderStopsEarly()
    {
        if (!MuPdfEngine.IsAvailable)
        {
            Assert.False(Environment.GetEnvironmentVariable("SALPDF_REQUIRE_MUPDF") == "1", "salpdf_mupdf missing");
            Assert.Skip("Native salpdf_mupdf library not found.");
        }
        var dir = Directory.CreateTempSubdirectory("salpdf-abort-").FullName;
        try
        {
            var pdf = new SyntheticPdf();
            var spec = pdf.AddPage();
            for (var i = 0; i < 2_000; i++) spec.Line(i % 595, 0, 595 - i % 595, 842); // slow to draw
            var path = pdf.Save(Path.Combine(dir, "heavy.pdf"));
            using var engine = new MuPdfEngine();
            using var document = engine.Open(path);

            var clock = Stopwatch.StartNew();
            document.Render(0, 150, Token);
            var full = clock.Elapsed;

            using var cts = new CancellationTokenSource(full / 5);
            clock.Restart();
            Assert.ThrowsAny<OperationCanceledException>(() => document.Render(0, 150, cts.Token));
            output.WriteLine($"full render {full.TotalMilliseconds:0} ms, cancelled render {clock.ElapsedMilliseconds} ms");
            Assert.True(clock.Elapsed < full * 0.7, $"cancelled after {clock.ElapsedMilliseconds} ms, a full render takes {full.TotalMilliseconds:0} ms");

            Assert.Equal(1240, document.Render(0, 150, Token).Width); // the next render is complete again
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
        }
    }
}
