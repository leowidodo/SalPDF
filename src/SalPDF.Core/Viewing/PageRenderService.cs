// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Runtime.InteropServices;
using SalPDF.Core.Editing;
using SalPDF.Engine;

namespace SalPDF.Core.Viewing;

/// <summary>
/// Renders and reads the pages of an edited document (<see cref="PageReference"/>s, which may come from several source
/// files): each source is opened once and used by one thread at a time, rendered pages are kept in a byte-bounded LRU
/// cache, and the page's own rotation in the edit (on top of the file's /Rotate) is applied to bitmaps, sizes and text
/// positions. Every call can be cancelled, so a view only renders what is still on screen. Thread-safe.
/// </summary>
public sealed class PageRenderService : IAsyncDisposable
{
    private readonly IPdfEngine _engine;
    private readonly object _lock = new();
    private readonly Dictionary<PdfSource, Source> _sources = [];
    private readonly BitmapCache<(PdfSource Source, int Page, double Dpi)> _cache;
    private bool _disposed;

    public PageRenderService(IPdfEngine engine, long cacheBytes = DocumentSession.DefaultRenderCacheBytes)
    {
        ArgumentNullException.ThrowIfNull(engine);
        _engine = engine;
        _cache = new(cacheBytes);
    }

    /// <summary>Size of the page as displayed in the edit, in points.</summary>
    public async Task<PdfSize> GetPageSizeAsync(PageReference page, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(page);
        var size = await GetSourceSizeAsync(page, cancellationToken).ConfigureAwait(false);
        return PageGeometry.Rotate(size, page.Rotation);
    }

    /// <summary>Renders the page as displayed in the edit. The bitmap may be shared through the cache: do not modify it.</summary>
    public async Task<PdfBitmap> RenderAsync(PageReference page, double dpi, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(dpi);
        var key = (page.Source, page.SourcePageIndex, Math.Round(dpi, 3));
        if (!_cache.TryGet(key, out var bitmap))
        {
            bitmap = await UseAsync(page.Source, (document, _, token) => document.Render(page.SourcePageIndex, key.Item3, token), cancellationToken)
                .ConfigureAwait(false);
            _cache.Add(key, bitmap);
        }
        return page.Rotation == 0 ? bitmap : PageGeometry.Rotate(bitmap, page.Rotation);
    }

    /// <summary>Characters with positions in the page as displayed in the edit (points, top-left origin).</summary>
    public async Task<StructuredTextPage> GetTextAsync(PageReference page, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(page);
        var text = await UseAsync(page.Source, (document, source, _) =>
        {
            if (!source.Text.TryGetValue(page.SourcePageIndex, out var cached))
                source.Text[page.SourcePageIndex] = cached = document.ExtractText(page.SourcePageIndex);
            return cached;
        }, cancellationToken).ConfigureAwait(false);
        return page.Rotation == 0 ? text : PageGeometry.Rotate(text, page.Rotation);
    }

    /// <summary>
    /// Closes every source file at <paramref name="path"/> (and drops its renders), for example before saving over
    /// it: on Windows an open file cannot be replaced. It reopens on the next call.
    /// </summary>
    public async Task ReleaseAsync(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        List<KeyValuePair<PdfSource, Source>> matches;
        lock (_lock)
        {
            matches = [.. _sources.Where(s => string.Equals(Path.GetFullPath(s.Key.Path), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase))];
            foreach (var match in matches) _sources.Remove(match.Key);
        }
        foreach (var (source, entry) in matches)
        {
            await entry.CloseAsync().ConfigureAwait(false);
            _cache.RemoveWhere(k => ReferenceEquals(k.Source, source));
        }
    }

    /// <summary>Closes the sources no page uses any more (after deleting pages, or after a save reloaded the document).</summary>
    public async Task RetainAsync(IEnumerable<PdfSource> inUse)
    {
        ArgumentNullException.ThrowIfNull(inUse);
        var keep = inUse.ToHashSet();
        List<KeyValuePair<PdfSource, Source>> unused;
        lock (_lock)
        {
            unused = [.. _sources.Where(s => !keep.Contains(s.Key))];
            foreach (var entry in unused) _sources.Remove(entry.Key);
        }
        foreach (var (source, entry) in unused)
        {
            await entry.CloseAsync().ConfigureAwait(false);
            _cache.RemoveWhere(k => ReferenceEquals(k.Source, source));
        }
    }

    public async ValueTask DisposeAsync()
    {
        List<Source> all;
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            all = [.. _sources.Values];
            _sources.Clear();
        }
        foreach (var source in all) await source.CloseAsync().ConfigureAwait(false);
        _cache.Clear();
    }

    private Task<PdfSize> GetSourceSizeAsync(PageReference page, CancellationToken cancellationToken) =>
        UseAsync(page.Source, (document, source, _) =>
        {
            if (!source.Sizes.TryGetValue(page.SourcePageIndex, out var size))
                source.Sizes[page.SourcePageIndex] = size = document.GetPageSize(page.SourcePageIndex);
            return size;
        }, cancellationToken);

    private async Task<T> UseAsync<T>(PdfSource key, Func<IPdfDocument, Source, CancellationToken, T> work, CancellationToken cancellationToken)
    {
        Source source;
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_sources.TryGetValue(key, out source!)) _sources[key] = source = new Source();
        }
        await source.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(source.Closed, this);
            return await Task.Run(() =>
            {
                source.Document ??= _engine.Open(key.Path, key.Password);
                return work(source.Document, source, cancellationToken);
            }, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            source.Gate.Release();
        }
    }

    /// <summary>One open source file and what was read from it. Only touched while <see cref="Gate"/> is held.</summary>
    private sealed class Source
    {
        public SemaphoreSlim Gate { get; } = new(1, 1);
        public IPdfDocument? Document { get; set; }
        public Dictionary<int, PdfSize> Sizes { get; } = [];
        public Dictionary<int, StructuredTextPage> Text { get; } = [];
        public bool Closed { get; private set; }

        public async Task CloseAsync()
        {
            await Gate.WaitAsync().ConfigureAwait(false);
            try
            {
                Closed = true;
                Document?.Dispose();
                Document = null;
                Text.Clear();
            }
            finally
            {
                Gate.Release();
            }
        }
    }
}

/// <summary>Turning sizes, bitmaps and text positions by multiples of 90° clockwise.</summary>
public static class PageGeometry
{
    public static PdfSize Rotate(PdfSize size, int degrees) =>
        PageReference.Normalize(degrees) is 90 or 270 ? new PdfSize(size.Height, size.Width) : size;

    /// <summary>A rectangle of a <paramref name="page"/>-sized page, after the page turned <paramref name="degrees"/> clockwise.</summary>
    public static PdfRect Rotate(PdfRect r, PdfSize page, int degrees) => PageReference.Normalize(degrees) switch
    {
        90 => new PdfRect(page.Height - r.Bottom, r.X, r.Height, r.Width),
        180 => new PdfRect(page.Width - r.Right, page.Height - r.Bottom, r.Width, r.Height),
        270 => new PdfRect(r.Y, page.Width - r.Right, r.Height, r.Width),
        _ => r,
    };

    public static StructuredTextPage Rotate(StructuredTextPage page, int degrees)
    {
        ArgumentNullException.ThrowIfNull(page);
        var size = page.PageSize;
        PdfRect R(PdfRect r) => Rotate(r, size, degrees);
        return new StructuredTextPage(Rotate(size, degrees), [.. page.Blocks.Select(b => new TextBlock(R(b.Bounds),
            [.. b.Lines.Select(l => new TextLine(R(l.Bounds), [.. l.Chars.Select(c => c with { Bounds = R(c.Bounds) })]))]))]);
    }

    /// <summary>A new bitmap turned <paramref name="degrees"/> clockwise (0 returns the same instance).</summary>
    public static PdfBitmap Rotate(PdfBitmap bitmap, int degrees)
    {
        ArgumentNullException.ThrowIfNull(bitmap);
        var turn = PageReference.Normalize(degrees);
        if (turn == 0) return bitmap;
        var (w, h) = (bitmap.Width, bitmap.Height);
        var (outW, outH) = turn == 180 ? (w, h) : (h, w);
        var pixels = new byte[outW * 4 * outH];
        var target = MemoryMarshal.Cast<byte, uint>(pixels.AsSpan());
        for (var y = 0; y < h; y++)
        {
            var row = MemoryMarshal.Cast<byte, uint>(bitmap.Pixels.AsSpan(y * bitmap.Stride, w * 4));
            for (var x = 0; x < w; x++)
            {
                var (dx, dy) = turn switch
                {
                    90 => (h - 1 - y, x),
                    180 => (w - 1 - x, h - 1 - y),
                    _ => (y, w - 1 - x),
                };
                target[dy * outW + dx] = row[x];
            }
        }
        return new PdfBitmap(outW, outH, outW * 4, pixels);
    }
}
