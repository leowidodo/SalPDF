// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Globalization;
using System.Security.Cryptography;
using SalPDF.Engine;

namespace SalPDF.Core.Editing;

/// <summary>
/// Writes new PDF files from page references: save, merge, extract and split. Everything runs off the calling
/// thread and reports progress (0-1) per page. Output is written to a temporary file next to the destination
/// and moved over it only when complete, so a failed or cancelled save never leaves a damaged file, and a
/// document can be saved over one of its own sources.
/// </summary>
public static class PdfComposer
{
    /// <summary>Lists the pages of <paramref name="source"/>. Throws <see cref="PdfPasswordException"/> when its password is missing or wrong.</summary>
    public static async Task<IReadOnlyList<PageReference>> ReadPagesAsync(IPdfEngine engine, PdfSource source,
        CancellationToken cancellationToken = default) =>
        (await ReadAsync(engine, source, cancellationToken).ConfigureAwait(false)).Pages;

    /// <summary>The pages of <paramref name="source"/>, what the file allows whoever opened it, and whether its text flows
    /// into pages (EPUB: its pages depend on <see cref="PdfSource.Layout"/>).</summary>
    public static Task<(IReadOnlyList<PageReference> Pages, PdfPermissions Allowed, bool Reflowable)> ReadAsync(IPdfEngine engine,
        PdfSource source, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentNullException.ThrowIfNull(source);
        return Task.Run<(IReadOnlyList<PageReference>, PdfPermissions, bool)>(() =>
        {
            using var document = engine.Open(source);
            return ([.. Enumerable.Range(0, document.PageCount).Select(i => new PageReference(source, i))], document.Permissions,
                document.IsReflowable);
        }, cancellationToken);
    }

    /// <summary>Writes <paramref name="pages"/> to <paramref name="destination"/>, encrypted with AES-256 when
    /// <paramref name="openPassword"/> or <paramref name="restriction"/> is given.</summary>
    public static Task WriteAsync(IPdfEngine engine, IReadOnlyList<PageReference> pages, string destination,
        string? openPassword = null, IProgress<double>? progress = null, CancellationToken cancellationToken = default) =>
        WriteAsync(engine, pages, destination, openPassword, null, progress, cancellationToken);

    /// <inheritdoc cref="WriteAsync(IPdfEngine, IReadOnlyList{PageReference}, string, string?, IProgress{double}?, CancellationToken)"/>
    public static Task WriteAsync(IPdfEngine engine, IReadOnlyList<PageReference> pages, string destination,
        string? openPassword, PdfRestriction? restriction, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentNullException.ThrowIfNull(pages);
        ArgumentException.ThrowIfNullOrWhiteSpace(destination);
        var snapshot = pages.ToArray();
        return Task.Run(() =>
        {
            using var sources = new SourceCache(engine);
            Write(engine, sources, snapshot, destination, openPassword,
                progress is null ? null : done => progress.Report((double)done / snapshot.Length), cancellationToken, restriction: restriction);
        }, cancellationToken);
    }

    /// <summary>
    /// Writes <paramref name="pages"/> to <paramref name="destination"/> as a copy to read (conversion, text extraction):
    /// edits applied, and stamps, signatures, text boxes, drawings and filled form fields part of the pages' content.
    /// </summary>
    public static Task WriteForReadingAsync(IPdfEngine engine, IReadOnlyList<PageReference> pages, string destination,
        IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentNullException.ThrowIfNull(pages);
        ArgumentException.ThrowIfNullOrWhiteSpace(destination);
        var snapshot = pages.ToArray();
        return Task.Run(() =>
        {
            using var sources = new SourceCache(engine);
            Write(engine, sources, snapshot, destination, null,
                progress is null ? null : done => progress.Report((double)done / snapshot.Length), cancellationToken,
                annotations: PdfAnnotationCopy.Visible);
        }, cancellationToken);
    }

    /// <summary>
    /// Writes <paramref name="pages"/> to <paramref name="destination"/> made smaller as <paramref name="options"/> says
    /// (see <see cref="CompressionPresets"/>): images downsampled and re-encoded, fonts subset, duplicate streams merged.
    /// Encrypted with AES-256 when <paramref name="openPassword"/> is given.
    /// </summary>
    public static Task CompressAsync(IPdfEngine engine, IReadOnlyList<PageReference> pages, string destination,
        PdfCompressionOptions options, string? openPassword = null, IProgress<double>? progress = null,
        CancellationToken cancellationToken = default) =>
        CompressAsync(engine, pages, destination, options, openPassword, null, progress, cancellationToken);

    /// <inheritdoc cref="CompressAsync(IPdfEngine, IReadOnlyList{PageReference}, string, PdfCompressionOptions, string?, IProgress{double}?, CancellationToken)"/>
    public static Task CompressAsync(IPdfEngine engine, IReadOnlyList<PageReference> pages, string destination,
        PdfCompressionOptions options, string? openPassword, PdfRestriction? restriction, IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentNullException.ThrowIfNull(pages);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(destination);
        var snapshot = pages.ToArray();
        return Task.Run(() =>
        {
            using var sources = new SourceCache(engine);
            // Copying the pages is quick; rewriting the images takes most of the time.
            Write(engine, sources, snapshot, destination, openPassword,
                progress is null ? null : done => progress.Report(0.2 * done / snapshot.Length), cancellationToken, options, restriction);
            progress?.Report(1);
        }, cancellationToken);
    }

    /// <summary>Joins all pages of <paramref name="sources"/>, in order, into one file.</summary>
    public static async Task MergeAsync(IPdfEngine engine, IReadOnlyList<PdfSource> sources, string destination,
        IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sources);
        if (sources.Count == 0) throw new ArgumentException("Choose at least one file to merge.", nameof(sources));
        var pages = new List<PageReference>();
        foreach (var source in sources)
            pages.AddRange(await ReadPagesAsync(engine, source, cancellationToken).ConfigureAwait(false));
        await WriteAsync(engine, pages, destination, null, progress, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Writes the pages at <paramref name="indices"/> (zero-based, in the given order) to one file.</summary>
    public static Task ExtractAsync(IPdfEngine engine, IReadOnlyList<PageReference> pages, IEnumerable<int> indices,
        string destination, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(pages);
        ArgumentNullException.ThrowIfNull(indices);
        var selected = indices.Select(i => (uint)i < (uint)pages.Count ? pages[i]
            : throw new ArgumentOutOfRangeException(nameof(indices), i, "Page index is outside the document.")).ToArray();
        return WriteAsync(engine, selected, destination, null, progress, cancellationToken);
    }

    /// <summary>Writes every page to its own file <c>{baseName}-page-001.pdf</c>, ... in <paramref name="outputDirectory"/>.</summary>
    public static Task<IReadOnlyList<string>> SplitEveryPageAsync(IPdfEngine engine, IReadOnlyList<PageReference> pages,
        string outputDirectory, string baseName, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(pages);
        var groups = Enumerable.Range(0, pages.Count).Select(i => (IReadOnlyList<int>)[i]).ToArray();
        return SplitAsync(engine, pages, groups, outputDirectory,
            i => string.Create(CultureInfo.InvariantCulture, $"{baseName}-page-{i + 1:000}.pdf"), progress, cancellationToken);
    }

    /// <summary>Writes one file <c>{baseName}-part-01.pdf</c>, ... per range of <paramref name="ranges"/>
    /// (for example <c>"1-3, 5"</c>, see <see cref="PageRangeParser"/>).</summary>
    public static Task<IReadOnlyList<string>> SplitByRangesAsync(IPdfEngine engine, IReadOnlyList<PageReference> pages,
        string ranges, string outputDirectory, string baseName, IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(pages);
        var groups = PageRangeParser.ParseGroups(ranges, pages.Count);
        return SplitAsync(engine, pages, groups, outputDirectory,
            i => string.Create(CultureInfo.InvariantCulture, $"{baseName}-part-{i + 1:00}.pdf"), progress, cancellationToken);
    }

    private static Task<IReadOnlyList<string>> SplitAsync(IPdfEngine engine, IReadOnlyList<PageReference> pages,
        IReadOnlyList<IReadOnlyList<int>> groups, string outputDirectory, Func<int, string> fileName,
        IProgress<double>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        if (pages.Count == 0) throw new InvalidOperationException("The document has no pages.");
        var snapshot = pages.ToArray();
        return Task.Run<IReadOnlyList<string>>(() =>
        {
            Directory.CreateDirectory(outputDirectory);
            var total = groups.Sum(g => g.Count);
            var written = 0;
            var outputs = new List<string>(groups.Count);
            using var sources = new SourceCache(engine); // each source is opened once for all parts
            for (var i = 0; i < groups.Count; i++)
            {
                var path = Path.Combine(outputDirectory, fileName(i));
                var before = written;
                Write(engine, sources, [.. groups[i].Select(index => snapshot[index])], path, null,
                    progress is null ? null : done => progress.Report((double)(before + done) / total), cancellationToken);
                written += groups[i].Count;
                outputs.Add(path);
            }
            return outputs;
        }, cancellationToken);
    }

    private static void Write(IPdfEngine engine, SourceCache sources, PageReference[] pages, string destination,
        string? openPassword, Action<int>? pageWritten, CancellationToken cancellationToken,
        PdfCompressionOptions? compression = null, PdfRestriction? restriction = null, PdfAnnotationCopy annotations = PdfAnnotationCopy.All)
    {
        if (pages.Length == 0) throw new InvalidOperationException("A PDF must contain at least one page.");
        var fullDestination = Path.GetFullPath(destination);
        var directory = Path.GetDirectoryName(fullDestination) ?? throw new ArgumentException("Invalid output path.", nameof(destination));
        Directory.CreateDirectory(directory);
        var temporary = Path.Combine(directory, $".{Path.GetFileName(fullDestination)}.{Guid.NewGuid():N}.tmp");
        try
        {
            using (var output = engine.CreateEmpty())
            {
                for (var i = 0; i < pages.Length; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var page = pages[i];
                    var source = sources.Get(page.Source);
                    if ((uint)page.SourcePageIndex >= (uint)source.PageCount)
                        throw new PdfEngineException($"{page.Source.Path} no longer has page {page.SourcePageIndex + 1}.");
                    output.InsertPageFrom(source, page.SourcePageIndex, i, annotations);
                    // Edit positions belong to the source page, so they are applied before the edit's rotation.
                    TextEditor.Apply(output, i, page.TextEdits, flatten: true);
                    if (page.AreaEdits.Count > 0)
                        AreaEditor.Apply(output, i, page.AreaEdits, AreaEditor.SaveDpi(output.GetPageSize(i)), cancellationToken);
                    if (page.Objects is { } objects) PageObjectWriter.Apply(output, i, objects);
                    if (page.Rotation != 0)
                        output.SetPageRotation(i, PageReference.Normalize(output.GetPageRotation(i) + page.Rotation));
                    if (page.Watermark is { } watermark) AddWatermark(output, i, watermark);
                    pageWritten?.Invoke(i + 1);
                }
                cancellationToken.ThrowIfCancellationRequested();
                if (annotations == PdfAnnotationCopy.Visible)
                    output.FlattenAnnotations();
                if (compression is not null)
                {
                    output.Compress(compression);
                    cancellationToken.ThrowIfCancellationRequested();
                }
                output.Save(temporary, new PdfSaveOptions
                {
                    DeduplicateStreams = compression is not null,
                    // AES-256 (PDF 2.0 security handler). Without a restriction the owner password is random: nothing to lift.
                    // A restriction without an open password leaves the user password empty: anyone opens the file.
                    Encryption = string.IsNullOrEmpty(openPassword) && restriction is null ? null
                        : new PdfEncryption(openPassword ?? "", restriction?.PermissionsPassword ?? RandomNumberGenerator.GetHexString(32),
                            restriction?.Allowed ?? PdfPermissions.All),
                });
            }
            // A source that is being replaced is closed first: on Windows an open file cannot be overwritten.
            sources.Close(fullDestination);
            File.Move(temporary, fullDestination, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    private static void AddWatermark(IPdfDocument output, int pageIndex, TextWatermark watermark)
    {
        var size = output.GetPageSize(pageIndex);
        var textWidth = output.MeasureText(watermark.Text, watermark.FontSize);
        if (watermark.Tiled)
        {
            var (fontSize, starts) = WatermarkLayout.Tile(size, textWidth, watermark);
            foreach (var (x, y) in starts)
                output.AddText(pageIndex, watermark.Text, x, y, fontSize, watermark.Color, watermark.Opacity, watermark.Rotation);
        }
        else
        {
            var (fontSize, x, y) = WatermarkLayout.Place(size, textWidth, watermark);
            output.AddText(pageIndex, watermark.Text, x, y, fontSize, watermark.Color, watermark.Opacity, watermark.Rotation);
        }
        if (watermark.Flatten) output.FlattenPage(pageIndex, WatermarkLayout.FlattenDpi(size));
    }

    /// <summary>Open source documents, keyed by <see cref="PdfSource"/> instance.</summary>
    private sealed class SourceCache(IPdfEngine engine) : IDisposable
    {
        private readonly Dictionary<PdfSource, IPdfDocument> _open = [];

        public IPdfDocument Get(PdfSource source)
        {
            if (!_open.TryGetValue(source, out var document))
            {
                document = engine.Open(source);
                _open.Add(source, document);
            }
            return document;
        }

        /// <summary>Closes every source stored at <paramref name="path"/> (case-insensitive, to be safe on every file system).</summary>
        public void Close(string path)
        {
            foreach (var source in _open.Keys.Where(s => string.Equals(s.Path, path, StringComparison.OrdinalIgnoreCase)).ToArray())
            {
                _open[source].Dispose();
                _open.Remove(source);
            }
        }

        public void Clear()
        {
            foreach (var document in _open.Values) document.Dispose();
            _open.Clear();
        }

        public void Dispose() => Clear();
    }
}
