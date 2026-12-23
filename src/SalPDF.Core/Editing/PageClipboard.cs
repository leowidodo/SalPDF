// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Security.Cryptography;
using SalPDF.Engine;

namespace SalPDF.Core.Editing;

/// <summary>
/// Pages copied from a document, to be pasted into the same or another one, as they were when copied (rotation, edits
/// and watermark included). Copying only keeps references, so it is quick for any number of pages. The pages get a file
/// of their own (temporary, encrypted with a random password) when they go to a document that does not use their file
/// yet, or when their file is about to be overwritten: afterwards the original may change or go.
/// Call it from one thread (the UI thread); the slow parts run on the thread pool.
/// </summary>
public sealed class PageClipboard : IDisposable
{
    private const string FolderPrefix = "salpdf-pages-";

    private readonly SemaphoreSlim _writing = new(1, 1);
    private readonly string _parent;
    private IReadOnlyList<PageReference> _pages = [];
    private Dictionary<string, (long Length, DateTime Written)?> _stamps = [];
    private string? _folder;

    /// <param name="folder">Where the temporary files go; the system's temporary folder by default.</param>
    public PageClipboard(string? folder = null) => _parent = folder ?? Path.GetTempPath();

    public int Count => _pages.Count;

    public void Copy(EditSession from, IEnumerable<int> indices)
    {
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(indices);
        Set([.. indices.Distinct().Order().Select(i => from.Pages[i])]);
    }

    public void Clear() => Set([]);

    /// <summary>
    /// The pages for <paramref name="into"/>, each with an identity of its own; none when there is nothing to paste or
    /// the file they came from has changed since.
    /// </summary>
    public async Task<IReadOnlyList<PageReference>> TakeAsync(IPdfEngine engine, EditSession into, IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentNullException.ThrowIfNull(into);
        await _writing.WaitAsync(cancellationToken).ConfigureAwait(true);
        try
        {
            if (_pages.Count == 0 || !Unchanged()) return [];
            var known = into.Pages.Select(p => p.Source).ToHashSet();
            var pages = _pages;
            if (!pages.All(p => known.Contains(p.Source) || IsOwn(p.Source.Path)))
                pages = await KeepAsync(engine, progress, cancellationToken).ConfigureAwait(true);
            return [.. pages.Select(p => p.Duplicate())];
        }
        finally
        {
            _writing.Release();
        }
    }

    /// <summary>Call before <paramref name="path"/> is overwritten: copied pages that are read from it get their own file first.</summary>
    public async Task BeforeOverwriteAsync(IPdfEngine engine, string path, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(engine);
        var full = Path.GetFullPath(path);
        await _writing.WaitAsync(cancellationToken).ConfigureAwait(true);
        try
        {
            if (!_pages.Any(p => string.Equals(p.Source.Path, full, StringComparison.OrdinalIgnoreCase)) || !Unchanged()) return;
            await KeepAsync(engine, null, cancellationToken).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is PdfEngineException or IOException or UnauthorizedAccessException)
        {
            Clear(); // saving matters more than what was copied
        }
        finally
        {
            _writing.Release();
        }
    }

    /// <summary>Writes the pages to a file of their own and refers to that from now on.</summary>
    private async Task<IReadOnlyList<PageReference>> KeepAsync(IPdfEngine engine, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        var pages = _pages;
        var source = new PdfSource(Path.Combine(Folder(), $"{Guid.NewGuid():N}.pdf"), Convert.ToHexString(RandomNumberGenerator.GetBytes(24)));
        await PdfComposer.WriteAsync(engine, pages, source.Path, source.Password, progress, cancellationToken).ConfigureAwait(true);
        PageReference[] kept = [.. Enumerable.Range(0, pages.Count).Select(i => new PageReference(source, i))];
        if (ReferenceEquals(_pages, pages)) Set(kept); // otherwise other pages were copied meanwhile
        return kept;
    }

    private void Set(IReadOnlyList<PageReference> pages)
    {
        _pages = pages;
        _stamps = pages.Select(p => p.Source.Path).Distinct(StringComparer.OrdinalIgnoreCase)
            .ToDictionary(path => path, Stamp, StringComparer.OrdinalIgnoreCase);
    }

    private bool Unchanged() => _stamps.All(s => s.Value is not null && Stamp(s.Key) == s.Value);

    private static (long, DateTime)? Stamp(string path)
    {
        var file = new FileInfo(path);
        return file.Exists ? (file.Length, file.LastWriteTimeUtc) : null;
    }

    private bool IsOwn(string path) => _folder is not null && string.Equals(Path.GetDirectoryName(path), _folder, StringComparison.OrdinalIgnoreCase);

    private string Folder()
    {
        if (_folder is not null) return _folder;
        // Left behind by a SalPDF that did not end properly; nothing can read them, their passwords are gone.
        foreach (var left in Directory.EnumerateDirectories(_parent, FolderPrefix + "*"))
            if (DateTime.UtcNow - Directory.GetLastWriteTimeUtc(left) > TimeSpan.FromDays(7)) Delete(left);
        return _folder = Directory.CreateDirectory(Path.Combine(Path.GetFullPath(_parent), $"{FolderPrefix}{Guid.NewGuid():N}")).FullName;
    }

    private static void Delete(string folder)
    {
        try { Directory.Delete(folder, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>Removes the temporary files: only when no document uses the pasted pages any more (SalPDF ends).</summary>
    public void Dispose()
    {
        Clear();
        if (_folder is { } folder) Delete(folder);
        _folder = null;
        _writing.Dispose();
    }
}
