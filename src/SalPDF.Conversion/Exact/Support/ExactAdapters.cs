// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Text.Json;
using System.Text.Json.Serialization;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using SalPDF.Engine;

namespace SalPDF.Conversion.Exact.Support;

/// <summary>A page of the conversion snapshot, as the ported 0.28 code addresses it.</summary>
internal sealed record PageReference(string SourcePath, int SourcePageIndex, int Rotation = 0, string? SourcePassword = null);

internal sealed record PdfHighlight(double X, double Y, double Width, double Height);

/// <summary>
/// Stands in for 0.28's <c>PdfFileService</c>. The snapshot is written beforehand by <c>PdfComposer</c> (edits, rotation and
/// watermarks applied), so "saving the pages" is a copy of that file; reading the 0.28 text-edit metadata is ported as is
/// (decision Q12: read, never write).
/// </summary>
internal sealed class PdfFileService
{
    private const string TextEditsMetadataKey = "/SalPDFTextEdits";

    /// <summary>
    /// Copy → original. The renderer reads the original, so the engine never holds the copy open and the 0.28 code can
    /// delete it when it is done (Windows refuses to delete an open file).
    /// </summary>
    public Dictionary<string, string> Copies { get; } = new(StringComparer.Ordinal);

    public void SavePages(IEnumerable<PageReference> pages, string destination)
    {
        var list = pages.ToList();
        if (list.Count == 0) throw new InvalidOperationException("A PDF must contain at least one page.");
        var source = list[0].SourcePath;
        if (list.Any(p => p.SourcePath != source) || list.Select(p => p.SourcePageIndex).Where((page, i) => page != i).Any())
            throw new NotSupportedException("The conversion snapshot must hold every page in order.");
        File.Copy(source, destination, overwrite: true);
        Copies[destination] = Copies.GetValueOrDefault(source, source);
    }

    /// <summary>The text edits SalPDF 0.28 recorded per page (<c>/SalPDFTextEdits</c>), or null for pages without any.</summary>
    public IReadOnlyList<IReadOnlyList<PdfTextEdit>?> ReadTextEdits(string path)
    {
        using var document = PdfReader.Open(path, PdfDocumentOpenMode.Import);
        return Enumerable.Range(0, document.PageCount).Select(index => ReadTextEditMetadata(document.Pages[index])).ToArray();
    }

    private static IReadOnlyList<PdfTextEdit>? ReadTextEditMetadata(PdfPage page)
    {
        var json = page.Elements.GetString(TextEditsMetadataKey);
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            var metadata = JsonSerializer.Deserialize(json, TextEditJson.Default.ListTextEditMetadata);
            if (metadata is not { Count: > 0 }) return null;
            return metadata.Select(edit => new PdfTextEdit(edit.OriginalText, edit.ReplacementText,
                edit.X, edit.Y, edit.Width, edit.Height, edit.PageWidth, edit.PageHeight,
                edit.FontFamily, edit.OriginalFontSize, edit.FontSize, edit.Bold, edit.Italic,
                edit.Alignment, edit.OffsetX, edit.OffsetY, [], edit.BackgroundRed,
                edit.BackgroundGreen, edit.BackgroundBlue, true, edit.EraseWidth, edit.EraseHeight,
                edit.EraseX, edit.EraseY, edit.TextRed, edit.TextGreen, edit.TextBlue)).ToArray();
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

internal sealed record TextEditMetadata(string OriginalText, string ReplacementText, double X, double Y,
    double Width, double Height, double PageWidth, double PageHeight, string FontFamily,
    double OriginalFontSize, double FontSize, bool Bold, bool Italic, PdfTextAlignment Alignment,
    double OffsetX, double OffsetY, byte BackgroundRed, byte BackgroundGreen, byte BackgroundBlue,
    double EraseWidth = 0, double EraseHeight = 0, double EraseX = 0, double EraseY = 0,
    byte TextRed = 0, byte TextGreen = 0, byte TextBlue = 0);

[JsonSerializable(typeof(List<TextEditMetadata>))]
internal sealed partial class TextEditJson : JsonSerializerContext;

/// <summary>
/// Stands in for 0.28's Docnet/PDFium <c>PdfRenderService</c>: renders through <see cref="IPdfEngine"/> to the same
/// pixel layout (BGRA, white background). 0.28 asked for a target width in pixels; the page is scaled to that width
/// (its height may be at most twice the width, as PDFium's page box allowed).
/// </summary>
internal sealed class PdfRenderService(IPdfEngine engine, PdfFileService files, CancellationToken cancellationToken) : IDisposable
{
    private readonly Dictionary<string, IPdfDocument> _documents = new(StringComparer.Ordinal);

    public RenderedPage Render(PageReference page, int targetWidth)
    {
        if (targetWidth is < 32 or > 6000) throw new ArgumentOutOfRangeException(nameof(targetWidth));
        cancellationToken.ThrowIfCancellationRequested();
        var path = files.Copies.GetValueOrDefault(page.SourcePath, page.SourcePath);
        if (!_documents.TryGetValue(path, out var document))
            _documents[path] = document = engine.Open(path, page.SourcePassword);
        var size = document.GetPageSize(page.SourcePageIndex);
        var scale = Math.Min(targetWidth / size.Width, targetWidth * 2.0 / size.Height);
        var bitmap = document.Render(page.SourcePageIndex, scale * 72, cancellationToken);
        return new RenderedPage(bitmap.Pixels, bitmap.Width, bitmap.Height, bitmap.Stride);
    }

    /// <summary>
    /// Closes <paramref name="path"/> if a page of it was rendered. A temporary file must be released before it is
    /// deleted: Windows does not delete a file that is still open ("being used by another process"). A copy made by
    /// <see cref="PdfFileService.SavePages"/> is never opened (its original is rendered), so it has nothing to release.
    /// </summary>
    public void Release(string path)
    {
        if (_documents.Remove(path, out var document)) document.Dispose();
    }

    public void Dispose()
    {
        foreach (var document in _documents.Values) document.Dispose();
        _documents.Clear();
    }
}
