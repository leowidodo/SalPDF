// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Text.Json;
using SalPDF.Engine;

namespace SalPDF.Core.Tests.Editing;

/// <summary>
/// A file-backed stand-in for a PDF engine: a "PDF" is a small JSON file listing page labels and rotations, so the
/// editing logic is tested on every OS without the native engine. Behaviour that only a real engine can show
/// (rendering, real encryption) is covered by <see cref="MuPdfEditingTests"/>.
/// </summary>
internal sealed class FakeFileEngine : IPdfEngine
{
    private int _openDocuments;

    public int OpenDocuments => _openDocuments;
    public int RenderCalls => _renderCalls;
    private int _renderCalls;
    public bool FailOnSave { get; set; }
    public PdfSaveOptions? LastSaveOptions { get; private set; }

    public string Name => "fake";
    public string Version => "1";
    public PdfEngineCapabilities Capabilities => PdfEngineCapabilities.PageEditing | PdfEngineCapabilities.Encryption;

    public static string Write(string path, params string[] labels)
    {
        File.WriteAllText(path, JsonSerializer.Serialize(new FakeFile(null, [.. labels.Select(l => new FakePage(l, 0))])));
        return path;
    }

    public static FakeFile Read(string path) => JsonSerializer.Deserialize<FakeFile>(File.ReadAllText(path))!;

    public IPdfDocument Open(string path, string? password = null)
    {
        var file = Read(path);
        if (file.Password is not null && file.Password != password) throw new PdfPasswordException();
        return new Document(this, [.. file.Pages], file.Password is not null);
    }

    public IPdfDocument CreateEmpty() => new Document(this, [], false);

    public void Dispose() { }

    internal sealed record FakeFile(string? Password, List<FakePage> Pages);

    /// <summary><paramref name="AddedText"/> records AddText calls as "text@x,y,size,rotation", separated by ";".</summary>
    internal sealed record FakePage(string Label, int Rotation, string? AddedText = null, bool Flattened = false);

    /// <summary>Fake metric: every character is half an em wide.</summary>
    public static double TextWidth(string text, double fontSize) => text.Length * fontSize / 2;

    private sealed class Document : IPdfDocument
    {
        private readonly FakeFileEngine _engine;
        private readonly List<FakePage> _pages;
        private bool _disposed;

        public Document(FakeFileEngine engine, List<FakePage> pages, bool encrypted)
        {
            _engine = engine;
            _pages = pages;
            IsEncrypted = encrypted;
            Interlocked.Increment(ref engine._openDocuments);
        }

        public int PageCount => _pages.Count;
        public bool IsEncrypted { get; }
        public PdfSize GetPageSize(int pageIndex) => new(595, 842);
        public int GetPageRotation(int pageIndex) => _pages[pageIndex].Rotation;
        public void SetPageRotation(int pageIndex, int degrees) => _pages[pageIndex] = _pages[pageIndex] with { Rotation = degrees };
        public void DeletePage(int pageIndex) => _pages.RemoveAt(pageIndex);

        public void MovePage(int fromIndex, int toIndex)
        {
            var page = _pages[fromIndex];
            _pages.RemoveAt(fromIndex);
            _pages.Insert(toIndex, page);
        }

        public void InsertPageFrom(IPdfDocument source, int sourcePageIndex, int destinationIndex) =>
            _pages.Insert(destinationIndex, ((Document)source)._pages[sourcePageIndex]);

        public void Save(string path, PdfSaveOptions options)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _engine.LastSaveOptions = options;
            File.WriteAllText(path, "partial");
            if (_engine.FailOnSave) throw new PdfEngineException("disk full");
            File.WriteAllText(path, JsonSerializer.Serialize(new FakeFile(options.Encryption?.UserPassword, _pages)));
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Interlocked.Decrement(ref _engine._openDocuments);
        }

        /// <summary>A page-sized bitmap whose first pixel's blue channel is the page index.</summary>
        public PdfBitmap Render(int pageIndex, double dpi, CancellationToken cancellationToken = default)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            Interlocked.Increment(ref _engine._renderCalls);
            var (w, h) = ((int)Math.Ceiling(595 * dpi / 72), (int)Math.Ceiling(842 * dpi / 72));
            var pixels = new byte[w * h * 4];
            pixels[0] = (byte)pageIndex;
            return new PdfBitmap(w, h, w * 4, pixels);
        }

        /// <summary>One character: the page label's first letter at (10, 20), 5 × 8 pt.</summary>
        public StructuredTextPage ExtractText(int pageIndex)
        {
            var c = new TextChar(_pages[pageIndex].Label[..1], new PdfRect(10, 20, 5, 8), "Helvetica", 8, TextStyle.None, PdfColor.Black);
            return new StructuredTextPage(new PdfSize(595, 842), [new TextBlock(c.Bounds, [new TextLine(c.Bounds, [c])])]);
        }
        public IReadOnlyList<PdfImageInfo> ExtractImages(int pageIndex) => throw new NotSupportedException();
        public IReadOnlyList<PdfPathSegment> ExtractLines(int pageIndex) => throw new NotSupportedException();
        public void AddText(int pageIndex, string text, double x, double y, double fontSize, PdfColor color, double opacity = 1, double rotation = 0) =>
            _pages[pageIndex] = _pages[pageIndex] with
            {
                AddedText = (_pages[pageIndex].AddedText is { } before ? before + ";" : "") +
                    FormattableString.Invariant($"{text}@{x:0.##},{y:0.##},{fontSize:0.##},{rotation:0.##}"),
            };
        public double MeasureText(string text, double fontSize, TextStyle style = TextStyle.None) => TextWidth(text, fontSize);
        public void FlattenPage(int pageIndex, double dpi) => _pages[pageIndex] = _pages[pageIndex] with { Flattened = true };
        public void Redact(int pageIndex, PdfRect area) => throw new NotSupportedException();
        public string? GetMetadata(string key) => null;
        public void SetMetadata(string key, string value) => throw new NotSupportedException();
        public string? GetPageDictionaryString(int pageIndex, string key) => null;
    }
}
