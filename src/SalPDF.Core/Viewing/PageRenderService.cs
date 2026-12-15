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
    private readonly BitmapCache<(PdfSource Source, int Page, double Dpi, (IReadOnlyList<TextEdit>, IReadOnlyList<AreaEdit>, IReadOnlyList<PageObject>?)? Edits)> _cache;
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

    /// <summary>
    /// Renders the page as displayed in the edit. The bitmap may be shared through the cache: do not modify it.
    /// <see cref="RenderPriority.Background"/> work (thumbnails) waits while visible pages are queued.
    /// </summary>
    public Task<PdfBitmap> RenderAsync(PageReference page, double dpi, CancellationToken cancellationToken = default) =>
        RenderAsync(page, dpi, RenderPriority.Normal, cancellationToken);

    /// <inheritdoc cref="RenderAsync(PageReference, double, CancellationToken)"/>
    public async Task<PdfBitmap> RenderAsync(PageReference page, double dpi, RenderPriority priority, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(dpi);
        var key = (page.Source, page.SourcePageIndex, Math.Round(dpi, 3), page.HasEdits ? ((IReadOnlyList<TextEdit>, IReadOnlyList<AreaEdit>, IReadOnlyList<PageObject>?)?)(page.TextEdits, page.AreaEdits, page.Objects) : null);
        if (!_cache.TryGet(key, out var bitmap))
        {
            bitmap = await UseAsync(page.Source, (document, source, token) =>
            {
                var (target, index) = Target(document, source, page);
                return target.Render(index, key.Item3, token);
            }, priority, cancellationToken).ConfigureAwait(false);
            _cache.Add(key, bitmap);
        }
        return page.Rotation == 0 ? bitmap : PageGeometry.Rotate(bitmap, page.Rotation);
    }

    /// <summary>The objects (text boxes, images, shapes) of the page as it is in the edit, bottom to top: the ones the
    /// edit gave it, or the ones its file has.</summary>
    public async Task<IReadOnlyList<PageObject>> GetObjectsAsync(PageReference page, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(page);
        if (page.Objects is { } objects) return objects;
        return await UseAsync(page.Source, (document, _, _) => PageObjectWriter.Read(document, page.SourcePageIndex), cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>The picture of the image object <paramref name="name"/> as its file keeps it (JPEG or PNG).</summary>
    public Task<byte[]> GetObjectImageAsync(PageReference page, string name, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(name);
        return UseAsync(page.Source, (document, _, _) => document.GetObjectImage(page.SourcePageIndex, name), cancellationToken);
    }

    /// <summary>Characters with positions in the page as displayed in the edit (points, top-left origin).</summary>
    public async Task<StructuredTextPage> GetTextAsync(PageReference page, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(page);
        var text = await UseAsync(page.Source, (document, source, _) =>
        {
            if (page.HasEdits)
            {
                var edited = Edited(document, source, page);
                return edited.Text ??= edited.Document.ExtractText(0);
            }
            if (!source.Text.TryGetValue(page.SourcePageIndex, out var cached))
                source.Text[page.SourcePageIndex] = cached = document.ExtractText(page.SourcePageIndex);
            return cached;
        }, cancellationToken).ConfigureAwait(false);
        return page.Rotation == 0 ? text : PageGeometry.Rotate(text, page.Rotation);
    }

    /// <summary>
    /// True for a scanned page: images but no text in the source page, so its words can only be read with OCR.
    /// </summary>
    public Task<bool> IsScannedAsync(PageReference page, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(page);
        return UseAsync(page.Source, (document, source, _) =>
        {
            if (!source.Text.TryGetValue(page.SourcePageIndex, out var text))
                source.Text[page.SourcePageIndex] = text = document.ExtractText(page.SourcePageIndex);
            return !text.Blocks.Any(b => b.Lines.Any(l => l.Chars.Any(c => !string.IsNullOrWhiteSpace(c.Text))))
                && document.ExtractImages(page.SourcePageIndex).Count > 0;
        }, cancellationToken);
    }

    /// <summary>
    /// Words of the source page read with OCR (cached per page), positioned like <see cref="GetTextAsync"/>. Slow the
    /// first time: seconds per page.
    /// </summary>
    public async Task<StructuredTextPage> RecognizeTextAsync(PageReference page, OcrOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(options);
        var text = await UseAsync(page.Source, (document, source, token) =>
        {
            if (!source.Ocr.TryGetValue(page.SourcePageIndex, out var cached))
                source.Ocr[page.SourcePageIndex] = cached = document.RecognizeText(page.SourcePageIndex, options, token);
            return cached;
        }, cancellationToken).ConfigureAwait(false);
        return page.Rotation == 0 ? text : PageGeometry.Rotate(text, page.Rotation);
    }

    /// <summary>A place in a reflowable source that survives another layout and reopening (see <see cref="IPdfDocument.MakeBookmark"/>).</summary>
    public Task<long> MakeBookmarkAsync(PageReference page, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(page);
        return UseAsync(page.Source, (document, _, _) => document.MakeBookmark(page.SourcePageIndex), cancellationToken);
    }

    /// <summary>The page of <paramref name="source"/> that holds <paramref name="bookmark"/> in its layout, or -1.</summary>
    public Task<int> LookupBookmarkAsync(PdfSource source, long bookmark, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        return UseAsync(source, (document, _, _) => document.LookupBookmark(bookmark), cancellationToken);
    }

    /// <summary>The table of contents of <paramref name="source"/> (pages of the source).</summary>
    public Task<IReadOnlyList<OutlineItem>> GetOutlineAsync(PdfSource source, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        return UseAsync(source, (document, _, _) => document.GetOutline(), cancellationToken);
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

    /// <summary>The document and page index that show <paramref name="page"/>: the source itself, or a one-page copy
    /// with the page's text and area edits applied (as vector text; saving flattens scan edits).</summary>
    private (IPdfDocument Document, int Index) Target(IPdfDocument document, Source source, PageReference page) =>
        page.HasEdits ? (Edited(document, source, page).Document, 0) : (document, page.SourcePageIndex);

    private EditedPage Edited(IPdfDocument document, Source source, PageReference page)
    {
        if (source.Edited.TryGetValue(page.SourcePageIndex, out var edited) && ReferenceEquals(edited.Edits, page.TextEdits) &&
            ReferenceEquals(edited.Areas, page.AreaEdits) && ReferenceEquals(edited.Objects, page.Objects))
            return edited;
        edited?.Document.Dispose();
        var copy = _engine.CreateEmpty();
        try
        {
            copy.InsertPageFrom(document, page.SourcePageIndex, 0);
            TextEditor.Apply(copy, 0, page.TextEdits, flatten: false);
            AreaEditor.Apply(copy, 0, page.AreaEdits, AreaEditor.PreviewDpi);
            if (page.Objects is { } objects) PageObjectWriter.Apply(copy, 0, objects);
        }
        catch
        {
            copy.Dispose();
            source.Edited.Remove(page.SourcePageIndex);
            throw;
        }
        return source.Edited[page.SourcePageIndex] = new EditedPage(page.TextEdits, page.AreaEdits, page.Objects, copy);
    }

    private Task<PdfSize> GetSourceSizeAsync(PageReference page, CancellationToken cancellationToken) =>
        UseAsync(page.Source, (document, source, _) =>
        {
            if (!source.Sizes.TryGetValue(page.SourcePageIndex, out var size))
                source.Sizes[page.SourcePageIndex] = size = document.GetPageSize(page.SourcePageIndex);
            return size;
        }, cancellationToken);

    private Task<T> UseAsync<T>(PdfSource key, Func<IPdfDocument, Source, CancellationToken, T> work, CancellationToken cancellationToken) =>
        UseAsync(key, work, RenderPriority.Normal, cancellationToken);

    private async Task<T> UseAsync<T>(PdfSource key, Func<IPdfDocument, Source, CancellationToken, T> work, RenderPriority priority,
        CancellationToken cancellationToken)
    {
        Source source;
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_sources.TryGetValue(key, out source!)) _sources[key] = source = new Source();
        }
        await source.Gate.WaitAsync(priority, cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(source.Closed, this);
            return await Task.Run(() =>
            {
                source.Document ??= _engine.Open(key);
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
        public PriorityGate Gate { get; } = new();
        public IPdfDocument? Document { get; set; }
        public Dictionary<int, PdfSize> Sizes { get; } = [];
        public Dictionary<int, StructuredTextPage> Text { get; } = [];
        public Dictionary<int, StructuredTextPage> Ocr { get; } = [];
        /// <summary>The latest edited copy per source page (a page and its duplicates share it).</summary>
        public Dictionary<int, EditedPage> Edited { get; } = [];
        public bool Closed { get; private set; }

        public async Task CloseAsync()
        {
            await Gate.WaitAsync(RenderPriority.Normal).ConfigureAwait(false);
            try
            {
                Closed = true;
                Document?.Dispose();
                Document = null;
                Text.Clear();
                Ocr.Clear();
                foreach (var edited in Edited.Values) edited.Document.Dispose();
                Edited.Clear();
            }
            finally
            {
                Gate.Release();
            }
        }
    }
}

/// <summary>A one-page copy of a source page with text edits applied, and its text once read.</summary>
internal sealed class EditedPage(IReadOnlyList<TextEdit> edits, IReadOnlyList<AreaEdit> areas, IReadOnlyList<PageObject>? objects,
    IPdfDocument document)
{
    public IReadOnlyList<TextEdit> Edits { get; } = edits;
    public IReadOnlyList<AreaEdit> Areas { get; } = areas;
    public IReadOnlyList<PageObject>? Objects { get; } = objects;
    public IPdfDocument Document { get; } = document;
    public StructuredTextPage? Text { get; set; }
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
            [.. b.Lines.Select(l => new TextLine(R(l.Bounds), [.. l.Chars.Select(c => c with { Bounds = R(c.Bounds), Baseline = double.NaN, OriginX = double.NaN })]))]))]);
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
