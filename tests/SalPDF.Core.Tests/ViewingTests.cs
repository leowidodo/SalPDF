// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using SalPDF.Core.Viewing;
using SalPDF.Engine;
using Xunit;

namespace SalPDF.Core.Tests;

public sealed class ZoomMathTests
{
    [Theory]
    [InlineData(1, 1.1)]
    [InlineData(0.8, 0.9)]
    [InlineData(8, 8)]
    public void ZoomIn_GoesToNextStep(double zoom, double expected) => Assert.Equal(expected, ZoomMath.ZoomIn(zoom));

    [Theory]
    [InlineData(1, 0.9)]
    [InlineData(1.2, 1.1)]
    [InlineData(0.25, 0.25)]
    public void ZoomOut_GoesToPreviousStep(double zoom, double expected) => Assert.Equal(expected, ZoomMath.ZoomOut(zoom));

    [Fact]
    public void RenderDpi_FollowsZoomAndScreenScaling() =>
        Assert.Equal(96 * 1.5 * 2, ZoomMath.RenderDpi(595, 842, 1.5, 2), 6);

    [Fact]
    public void RenderDpi_IsCappedForHugePages()
    {
        // A0 at 800 % on a 2x screen would be ~50,000 px tall.
        var dpi = ZoomMath.RenderDpi(2384, 3370, 8, 2);
        Assert.True(3370 / 72.0 * dpi <= ZoomMath.MaxPixelEdge + 1e-6);
    }
}

public sealed class RenderCacheTests
{
    private static PdfBitmap Bitmap(int bytes) => new(bytes / 4, 1, bytes, new byte[bytes]);

    [Fact]
    public void EvictsTheLeastRecentlyUsedPage_WhenOverBudget()
    {
        var cache = new RenderCache(300);
        cache.Add(0, 96, Bitmap(100));
        cache.Add(1, 96, Bitmap(100));
        cache.Add(2, 96, Bitmap(100));
        Assert.True(cache.TryGet(0, 96, out _)); // page 0 is now the most recently used

        cache.Add(3, 96, Bitmap(100));

        Assert.False(cache.Contains(1, 96));
        Assert.True(cache.Contains(0, 96));
        Assert.True(cache.Contains(3, 96));
        Assert.Equal(300, cache.SizeBytes);
    }

    [Fact]
    public void ReplacesAnEntry_AndIgnoresBitmapsLargerThanTheBudget()
    {
        var cache = new RenderCache(300);
        cache.Add(0, 96, Bitmap(100));
        cache.Add(0, 96, Bitmap(200));
        Assert.Equal(1, cache.Count);
        Assert.Equal(200, cache.SizeBytes);

        cache.Add(1, 96, Bitmap(400));
        Assert.False(cache.Contains(1, 96));
        Assert.True(cache.Contains(0, 96));

        cache.Clear();
        Assert.Equal(0, cache.Count);
        Assert.Equal(0, cache.SizeBytes);
    }
}

public sealed class DocumentSessionTests
{
    [Fact]
    public async Task Open_ExposesPageCount_AndDisposeClosesDocument()
    {
        var document = new FakeDocument(3);
        var session = await DocumentSession.OpenAsync(new FakeEngine(document), "a.pdf", cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(3, session.PageCount);
        Assert.Equal("a.pdf", session.FilePath);
        await session.DisposeAsync();
        Assert.True(document.Disposed);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => session.RenderAsync(0, 72, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Open_PropagatesPasswordException()
    {
        var engine = new FakeEngine(new FakeDocument(1)) { RequirePassword = "secret" };
        await Assert.ThrowsAsync<PdfPasswordException>(() => DocumentSession.OpenAsync(engine, "a.pdf", "wrong", TestContext.Current.CancellationToken));
        await using var session = await DocumentSession.OpenAsync(engine, "a.pdf", "secret", TestContext.Current.CancellationToken);
        Assert.Equal(1, session.PageCount);
    }

    [Fact]
    public async Task Render_ReturnsBitmap_AndRejectsInvalidPage()
    {
        await using var session = await DocumentSession.OpenAsync(new FakeEngine(new FakeDocument(2)), "a.pdf", cancellationToken: TestContext.Current.CancellationToken);
        var bitmap = await session.RenderAsync(1, 144, TestContext.Current.CancellationToken);
        Assert.Equal(2, bitmap.Width);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => session.RenderAsync(2, 72, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task NewRender_CancelsTheRenderStillRunning()
    {
        var document = new FakeDocument(2) { BlockFirstRender = true };
        await using var session = await DocumentSession.OpenAsync(new FakeEngine(document), "a.pdf", cancellationToken: TestContext.Current.CancellationToken);
        var first = session.RenderAsync(0, 72, TestContext.Current.CancellationToken);
        await document.FirstRenderStarted.Task.WaitAsync(TestContext.Current.CancellationToken);
        var second = session.RenderAsync(1, 72, TestContext.Current.CancellationToken);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        Assert.Equal(2, (await second).Width);
    }

    [Fact]
    public async Task RenderingTheSamePageAgain_ComesFromTheCache()
    {
        var document = new FakeDocument(3);
        await using var session = await DocumentSession.OpenAsync(new FakeEngine(document), "a.pdf", cancellationToken: TestContext.Current.CancellationToken);
        var first = await session.RenderAsync(1, 96, TestContext.Current.CancellationToken);
        var again = await session.RenderAsync(1, 96, TestContext.Current.CancellationToken);
        Assert.Same(first, again);
        await session.RenderAsync(1, 144, TestContext.Current.CancellationToken); // another zoom is another entry
        Assert.Equal(2, document.RenderCount);
    }

    [Fact]
    public async Task Prefetch_FillsTheCache_SoTheNextPageNeedsNoRender()
    {
        var document = new FakeDocument(3);
        await using var session = await DocumentSession.OpenAsync(new FakeEngine(document), "a.pdf", cancellationToken: TestContext.Current.CancellationToken);
        await session.PrefetchAsync([1, 2, 7, -1], _ => 96, TestContext.Current.CancellationToken); // out-of-range pages are ignored
        Assert.Equal(2, document.RenderCount);
        Assert.Equal(3, (await session.RenderAsync(2, 96, TestContext.Current.CancellationToken)).Width);
        Assert.Equal(2, document.RenderCount);
    }

    [Fact]
    public async Task Render_StopsARunningPrefetch()
    {
        var document = new FakeDocument(3) { BlockFirstRender = true };
        await using var session = await DocumentSession.OpenAsync(new FakeEngine(document), "a.pdf", cancellationToken: TestContext.Current.CancellationToken);
        var prefetch = session.PrefetchAsync([1, 2], _ => 96, TestContext.Current.CancellationToken);
        await document.FirstRenderStarted.Task.WaitAsync(TestContext.Current.CancellationToken);

        Assert.Equal(1, (await session.RenderAsync(0, 96, TestContext.Current.CancellationToken)).Width);
        await prefetch; // completes quietly
        Assert.False(session.Cache.Contains(1, 96));
        Assert.False(session.Cache.Contains(2, 96));
    }

    private sealed class FakeEngine(FakeDocument document) : IPdfEngine
    {
        public string? RequirePassword { get; init; }
        public string Name => "fake";
        public string Version => "1";
        public PdfEngineCapabilities Capabilities => PdfEngineCapabilities.Render;
        public IPdfDocument CreateEmpty() => throw new NotSupportedException();
        public void Dispose() { }

        public IPdfDocument Open(string path, string? password = null) =>
            RequirePassword is null || RequirePassword == password ? document : throw new PdfPasswordException();
    }

    private sealed class FakeDocument(int pageCount) : IPdfDocument
    {
        private int _renders;
        public bool Disposed { get; private set; }
        public int RenderCount => Volatile.Read(ref _renders);
        public bool BlockFirstRender { get; init; }
        public TaskCompletionSource FirstRenderStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int PageCount => pageCount;
        public bool IsEncrypted => false;
        public void Dispose() => Disposed = true;
        public PdfSize GetPageSize(int pageIndex) => new(595, 842);
        public int GetPageRotation(int pageIndex) => 0;

        public PdfBitmap Render(int pageIndex, double dpi, CancellationToken cancellationToken = default)
        {
            if (Interlocked.Increment(ref _renders) == 1 && BlockFirstRender)
            {
                FirstRenderStarted.SetResult();
                Task.Delay(Timeout.Infinite, cancellationToken).GetAwaiter().GetResult();
            }
            return new PdfBitmap(pageIndex + 1, 1, 4 * (pageIndex + 1), new byte[4 * (pageIndex + 1)]);
        }

        public StructuredTextPage ExtractText(int pageIndex) => throw new NotSupportedException();
        public IReadOnlyList<PdfImageInfo> ExtractImages(int pageIndex) => throw new NotSupportedException();
        public IReadOnlyList<PdfPathSegment> ExtractLines(int pageIndex) => throw new NotSupportedException();
        public void SetPageRotation(int pageIndex, int degrees) => throw new NotSupportedException();
        public void DeletePage(int pageIndex) => throw new NotSupportedException();
        public void MovePage(int fromIndex, int toIndex) => throw new NotSupportedException();
        public void InsertPageFrom(IPdfDocument source, int sourcePageIndex, int destinationIndex) => throw new NotSupportedException();
        public void AddText(int pageIndex, string text, double x, double y, double fontSize, PdfColor color, double opacity = 1, double rotation = 0) => throw new NotSupportedException();
        public double MeasureText(string text, double fontSize, TextStyle style = TextStyle.None) => throw new NotSupportedException();
        public void FlattenPage(int pageIndex, double dpi) => throw new NotSupportedException();
        public void Redact(int pageIndex, PdfRect area) => throw new NotSupportedException();
        public string? GetMetadata(string key) => null;
        public void SetMetadata(string key, string value) => throw new NotSupportedException();
        public string? GetPageDictionaryString(int pageIndex, string key) => null;
        public void Save(string path, PdfSaveOptions options) => throw new NotSupportedException();
    }
}
