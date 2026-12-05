// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using SalPDF.Engine;

namespace SalPDF.Core.Viewing;

/// <summary>
/// A document opened for viewing. Opening and rendering run off the caller's (UI) thread, engine calls are serialised
/// (documents are not required to be thread-safe), and a new render cancels a render that is still running, so fast
/// paging or zooming never queues stale work. Rendered pages are kept in a <see cref="RenderCache"/> with a byte budget,
/// and neighbouring pages can be rendered ahead (<see cref="PrefetchAsync"/>) while the user reads.
/// </summary>
public sealed class DocumentSession : IAsyncDisposable
{
    /// <summary>Default memory for rendered pages: about four A4 pages at 300 DPI.</summary>
    public const long DefaultRenderCacheBytes = 160L * 1024 * 1024;

    private readonly IPdfDocument _document;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private CancellationTokenSource? _currentRender;
    private CancellationTokenSource? _currentPrefetch;
    private bool _disposed;

    private DocumentSession(string path, IPdfDocument document, long renderCacheBytes)
    {
        FilePath = path;
        _document = document;
        PageCount = document.PageCount;
        Cache = new RenderCache(renderCacheBytes);
    }

    public RenderCache Cache { get; }

    public string FilePath { get; }

    public int PageCount { get; }

    /// <summary>Opens <paramref name="path"/> on a worker thread. Throws <see cref="PdfPasswordException"/> when a
    /// password is required or wrong.</summary>
    public static Task<DocumentSession> OpenAsync(IPdfEngine engine, string path, string? password = null,
        CancellationToken cancellationToken = default) =>
        OpenAsync(engine, path, password, DefaultRenderCacheBytes, cancellationToken);

    /// <inheritdoc cref="OpenAsync(IPdfEngine, string, string?, CancellationToken)"/>
    public static Task<DocumentSession> OpenAsync(IPdfEngine engine, string path, string? password, long renderCacheBytes,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentException.ThrowIfNullOrEmpty(path);
        return Task.Run(() =>
        {
            var document = engine.Open(path, password);
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                return new DocumentSession(path, document, renderCacheBytes);
            }
            catch
            {
                document.Dispose();
                throw;
            }
        }, cancellationToken);
    }

    public async Task<PdfSize> GetPageSizeAsync(int pageIndex, CancellationToken cancellationToken = default)
    {
        CheckPage(pageIndex);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _document.GetPageSize(pageIndex);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Renders one page, or returns it from the cache. Starting another render cancels this one
    /// (<see cref="OperationCanceledException"/>) and any prefetch. The bitmap may be shared: do not modify it.</summary>
    public async Task<PdfBitmap> RenderAsync(int pageIndex, double dpi, CancellationToken cancellationToken = default)
    {
        CheckPage(pageIndex);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(dpi);
        CancelQuietly(Interlocked.Exchange(ref _currentPrefetch, null));
        var render = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var previous = Interlocked.Exchange(ref _currentRender, render);
        CancelQuietly(previous);
        try
        {
            if (Cache.TryGet(pageIndex, dpi, out var cached)) return cached;
            await _gate.WaitAsync(render.Token).ConfigureAwait(false);
            try
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                var token = render.Token;
                var bitmap = await Task.Run(() => _document.Render(pageIndex, dpi, token), token).ConfigureAwait(false);
                Cache.Add(pageIndex, dpi, bitmap);
                return bitmap;
            }
            finally
            {
                _gate.Release();
            }
        }
        finally
        {
            Interlocked.CompareExchange(ref _currentRender, null, render);
            render.Dispose();
        }
    }

    /// <summary>
    /// Renders pages that are likely to be shown next into the cache, one at a time between foreground renders.
    /// The next <see cref="RenderAsync"/> or <see cref="PrefetchAsync"/> call stops it; that is not an error.
    /// </summary>
    /// <param name="dpiForPage">Resolution for a page of the given size (the same rule the foreground render uses).</param>
    public async Task PrefetchAsync(IEnumerable<int> pageIndices, Func<PdfSize, double> dpiForPage,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(pageIndices);
        ArgumentNullException.ThrowIfNull(dpiForPage);
        var prefetch = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        CancelQuietly(Interlocked.Exchange(ref _currentPrefetch, prefetch));
        var token = prefetch.Token;
        try
        {
            foreach (var pageIndex in pageIndices.Where(i => i >= 0 && i < PageCount).ToArray())
            {
                await _gate.WaitAsync(token).ConfigureAwait(false);
                try
                {
                    if (_disposed) return;
                    var dpi = dpiForPage(_document.GetPageSize(pageIndex));
                    if (Cache.Contains(pageIndex, dpi)) continue;
                    var bitmap = await Task.Run(() => _document.Render(pageIndex, dpi, token), token).ConfigureAwait(false);
                    Cache.Add(pageIndex, dpi, bitmap);
                }
                finally
                {
                    _gate.Release();
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Superseded by the page the user actually went to.
        }
        finally
        {
            Interlocked.CompareExchange(ref _currentPrefetch, null, prefetch);
            prefetch.Dispose();
        }
    }

    public async ValueTask DisposeAsync()
    {
        CancelQuietly(Volatile.Read(ref _currentPrefetch));
        CancelQuietly(Volatile.Read(ref _currentRender));
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed) return;
            _disposed = true;
            _document.Dispose();
            Cache.Clear();
        }
        finally
        {
            _gate.Release();
        }
    }

    private void CheckPage(int pageIndex)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentOutOfRangeException.ThrowIfNegative(pageIndex);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(pageIndex, PageCount);
    }

    private static void CancelQuietly(CancellationTokenSource? source)
    {
        try
        {
            source?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // The render already finished and released its token source.
        }
    }
}
