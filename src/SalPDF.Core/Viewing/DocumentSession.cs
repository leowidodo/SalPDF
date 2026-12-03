// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using SalPDF.Engine;

namespace SalPDF.Core.Viewing;

/// <summary>
/// A document opened for viewing. Opening and rendering run off the caller's (UI) thread, engine calls are serialised
/// (documents are not required to be thread-safe), and a new render cancels a render that is still running, so fast
/// paging or zooming never queues stale work. Only the page being rendered is held in memory.
/// </summary>
public sealed class DocumentSession : IAsyncDisposable
{
    private readonly IPdfDocument _document;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private CancellationTokenSource? _currentRender;
    private bool _disposed;

    private DocumentSession(string path, IPdfDocument document)
    {
        FilePath = path;
        _document = document;
        PageCount = document.PageCount;
    }

    public string FilePath { get; }

    public int PageCount { get; }

    /// <summary>Opens <paramref name="path"/> on a worker thread. Throws <see cref="PdfPasswordException"/> when a
    /// password is required or wrong.</summary>
    public static Task<DocumentSession> OpenAsync(IPdfEngine engine, string path, string? password = null,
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
                return new DocumentSession(path, document);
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

    /// <summary>Renders one page. Starting another render cancels this one (<see cref="OperationCanceledException"/>).</summary>
    public async Task<PdfBitmap> RenderAsync(int pageIndex, double dpi, CancellationToken cancellationToken = default)
    {
        CheckPage(pageIndex);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(dpi);
        var render = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var previous = Interlocked.Exchange(ref _currentRender, render);
        CancelQuietly(previous);
        try
        {
            await _gate.WaitAsync(render.Token).ConfigureAwait(false);
            try
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                var token = render.Token;
                return await Task.Run(() => _document.Render(pageIndex, dpi, token), token).ConfigureAwait(false);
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

    public async ValueTask DisposeAsync()
    {
        CancelQuietly(Volatile.Read(ref _currentRender));
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed) return;
            _disposed = true;
            _document.Dispose();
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
