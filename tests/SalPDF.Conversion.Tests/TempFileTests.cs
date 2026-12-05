// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Collections.Concurrent;
using System.Reflection;
using SalPDF.Core;
using SalPDF.Core.Editing;
using SalPDF.Engine;
using SalPDF.Engine.MuPdf;
using Xunit;

namespace SalPDF.Conversion.Tests;

/// <summary>
/// Windows refuses to delete a file that is still open ("being used by another process"), Linux does not; so the
/// conversion must close every temporary PDF it opened before deleting it. The engine here records each document that
/// is still open when its file disappears, which catches the mistake on every OS.
/// </summary>
public sealed class TempFileTests : IDisposable
{
    private readonly string _temp = Directory.CreateTempSubdirectory("salpdf-conv-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_temp, recursive: true); }
        catch (IOException) { }
    }

    [Theory]
    [InlineData(OfficeFormat.Word, "invoice/invoice-01")]
    [InlineData(OfficeFormat.PowerPoint, "invoice/invoice-01")]
    [InlineData(OfficeFormat.Excel, "invoice/invoice-01")]
    [InlineData(OfficeFormat.Word, "table/table-01")]
    [InlineData(OfficeFormat.PowerPoint, "report/report-01")]
    public async Task Conversion_ClosesEveryTemporaryPdf_BeforeDeletingIt(OfficeFormat format, string id)
    {
        if (!MuPdfEngine.IsAvailable)
        {
            Assert.False(Environment.GetEnvironmentVariable("SALPDF_REQUIRE_MUPDF") == "1", "salpdf_mupdf missing");
            Assert.Skip("Native salpdf_mupdf library not found.");
        }
        using var engine = new TrackingEngine(new MuPdfEngine());
        var ct = TestContext.Current.CancellationToken;
        var pages = await PdfComposer.ReadPagesAsync(engine, new PdfSource(Corpus(id)), ct);
        var output = Path.Combine(_temp, "out" + format switch
        {
            OfficeFormat.Word => ".docx",
            OfficeFormat.PowerPoint => ".pptx",
            _ => ".xlsx",
        });

        await PdfConverter.ConvertAsync(engine, pages, format, output, cancellationToken: ct);

        Assert.True(File.Exists(output));
        Assert.Empty(engine.DeletedWhileOpen);
        Assert.Empty(engine.OpenButDeleted());
    }

    [Fact]
    public void Renderer_Release_ClosesARenderedTemporaryPdf()
    {
        if (!MuPdfEngine.IsAvailable) Assert.Skip("Native salpdf_mupdf library not found.");
        using var engine = new TrackingEngine(new MuPdfEngine());
        // What the native slide and Word page passes do: write a PDF of their own, render it, delete it.
        var path = Path.Combine(_temp, "SalPDF-slide-art-test.pdf");
        File.Copy(Corpus("report/report-01"), path);
        var files = new Exact.Support.PdfFileService();
        using var renderer = new Exact.Support.PdfRenderService(engine, files, TestContext.Current.CancellationToken);
        renderer.Render(new Exact.Support.PageReference(path, 0), 400);

        renderer.Release(path);
        File.Delete(path);

        Assert.Empty(engine.DeletedWhileOpen);
        Assert.Empty(engine.OpenButDeleted());
    }

    private static string Corpus(string id)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var path = Path.Combine(dir.FullName, "tests", "corpus", id, "source.pdf");
            if (File.Exists(path)) return path;
        }
        throw new FileNotFoundException($"Corpus document {id} not found.");
    }

    /// <summary>Passes everything to the real engine and notes which opened files vanish while still open.</summary>
    private sealed class TrackingEngine(IPdfEngine inner) : IPdfEngine
    {
        private readonly ConcurrentDictionary<IPdfDocument, string> _open = new();

        public ConcurrentBag<string> DeletedWhileOpen { get; } = [];

        public string Name => inner.Name;
        public string Version => inner.Version;
        public PdfEngineCapabilities Capabilities => inner.Capabilities;

        public IPdfDocument Open(string path, string? password = null)
        {
            var document = Tracked.Wrap(inner.Open(path, password), this, path);
            _open[document] = path;
            return document;
        }

        // Wrapped as well, so that a tracked source handed to its InsertPageFrom is unwrapped on the way in.
        public IPdfDocument CreateEmpty() => Tracked.Wrap(inner.CreateEmpty(), this, null);

        public IReadOnlyList<string> OpenButDeleted() =>
            [.. _open.Values.Where(path => path.StartsWith(Path.GetTempPath(), StringComparison.OrdinalIgnoreCase) && !File.Exists(path))];

        internal void Closed(IPdfDocument document, string? path)
        {
            if (path is null) return;
            _open.TryRemove(document, out _);
            if (!File.Exists(path)) DeletedWhileOpen.Add(path);
        }

        public void Dispose() => inner.Dispose();
    }

    /// <summary>A document proxy that reports when it is disposed.</summary>
#pragma warning disable CA1852 // DispatchProxy derives a type from it at run time.
    internal class Tracked : DispatchProxy
#pragma warning restore CA1852
    {
        private IPdfDocument _inner = null!;
        private TrackingEngine _engine = null!;
        private string? _path;
        private bool _closed;

        public static IPdfDocument Wrap(IPdfDocument inner, object engine, string? path)
        {
            var proxy = Create<IPdfDocument, Tracked>();
            var tracked = (Tracked)(object)proxy;
            tracked._inner = inner;
            tracked._engine = (TrackingEngine)engine;
            tracked._path = path;
            return proxy;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            ArgumentNullException.ThrowIfNull(targetMethod);
            if (targetMethod.Name == nameof(IDisposable.Dispose) && !_closed)
            {
                _closed = true;
                _engine.Closed((IPdfDocument)(object)this, _path);
            }
            // A proxy handed back to the engine (InsertPageFrom) must reach it as the real document.
            var unwrapped = args?.Select(arg => arg is Tracked tracked ? tracked._inner : arg).ToArray();
            try
            {
                return targetMethod.Invoke(_inner, unwrapped);
            }
            catch (TargetInvocationException ex) when (ex.InnerException is not null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(ex.InnerException);
                throw;
            }
        }
    }
}
