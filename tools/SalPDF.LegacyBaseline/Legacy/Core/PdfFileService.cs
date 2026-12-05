// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later
// Frozen copy of SalPDF 0.28.0 (Core/PdfFileService.cs); see tools/SalPDF.LegacyBaseline/README.md. Do not change behaviour.

using SalPDF.Legacy.Core.Models;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using System.Text.Json;

namespace SalPDF.Legacy.Core;

public sealed class PdfFileService
{
    private const string TextEditsMetadataKey = "/SalPDFTextEdits";

    public bool IsPasswordProtected(string path)
    {
        ReadOnlySpan<byte> marker = "/Encrypt"u8;
        using var stream = File.OpenRead(path);
        var matched = 0;
        while (stream.ReadByte() is var value && value >= 0)
        {
            if (value == marker[matched])
            {
                matched++;
                if (matched == marker.Length) return true;
            }
            else
            {
                matched = value == marker[0] ? 1 : 0;
            }
        }
        return false;
    }

    public int GetPageCount(string path, string? password = null)
    {
        using var document = string.IsNullOrEmpty(password)
            ? PdfReader.Open(path, PdfDocumentOpenMode.Import)
            : PdfReader.Open(path, password, PdfDocumentOpenMode.Import);
        return document.PageCount;
    }

    public bool CanOpenWithPassword(string path, string password)
    {
        if (string.IsNullOrEmpty(password)) return false;
        try
        {
            using var document = PdfReader.Open(path, password, PdfDocumentOpenMode.Import);
            return document.PageCount >= 0;
        }
        catch (PdfReaderException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    public (int PageCount, string? Password) GetPageCount(string path, Func<string?> passwordProvider)
    {
        string? suppliedPassword = null;
        PdfPasswordProvider provider = args =>
        {
            suppliedPassword = passwordProvider();
            if (suppliedPassword is null) args.Abort = true;
            else args.Password = suppliedPassword;
        };
        using var document = PdfReader.Open(path, PdfDocumentOpenMode.Import, provider, new PdfReaderOptions());
        if (document is null) throw new OperationCanceledException("Opening the protected PDF was cancelled.");
        return (document.PageCount, suppliedPassword);
    }

    public IReadOnlyList<IReadOnlyList<PdfTextEdit>?> ReadTextEdits(string path, string? password = null)
    {
        using var document = string.IsNullOrEmpty(password)
            ? PdfReader.Open(path, PdfDocumentOpenMode.Import)
            : PdfReader.Open(path, password, PdfDocumentOpenMode.Import);
        return Enumerable.Range(0, document.PageCount)
            .Select(index => ReadTextEditMetadata(document.Pages[index]))
            .ToArray();
    }

    internal (PageReference[] Pages, string? Password) ReadDocument(string path, string? password,
        Func<string?>? passwordProvider = null)
    {
        var suppliedPassword = password;
        PdfPasswordProvider provider = args =>
        {
            suppliedPassword = passwordProvider?.Invoke();
            if (suppliedPassword is null) args.Abort = true;
            else args.Password = suppliedPassword;
        };
        using var document = passwordProvider is null
            ? PdfReader.Open(path, password ?? string.Empty, PdfDocumentOpenMode.Import)
            : PdfReader.Open(path, PdfDocumentOpenMode.Import, provider, new PdfReaderOptions());
        if (document is null) throw new OperationCanceledException("Opening the protected PDF was cancelled.");
        var pages = new PageReference[document.PageCount];
        for (var index = 0; index < pages.Length; index++)
            pages[index] = new PageReference(path, index, TextEdits: ReadTextEditMetadata(document.Pages[index]),
                SourcePassword: suppliedPassword);
        return (pages, suppliedPassword);
    }

    public void SavePages(IEnumerable<PageReference> pages, string destination, string? openPassword = null)
    {
        var pageList = pages.ToList();
        if (pageList.Count == 0) throw new InvalidOperationException("A PDF must contain at least one page.");
        var fullDestination = Path.GetFullPath(destination);
        var directory = Path.GetDirectoryName(fullDestination) ?? throw new InvalidOperationException("Invalid output path.");
        Directory.CreateDirectory(directory);
        var temporary = Path.Combine(directory, $".{Path.GetFileName(fullDestination)}.{Guid.NewGuid():N}.tmp");
        try
        {
            using (var output = new PdfDocument())
            {
                var sources = new Dictionary<string, PdfDocument>(StringComparer.OrdinalIgnoreCase);
                try
                {
                    foreach (var page in pageList)
                    {
                        if (!sources.TryGetValue(page.SourcePath, out var source))
                        {
                            source = string.IsNullOrEmpty(page.SourcePassword)
                                ? PdfReader.Open(page.SourcePath, PdfDocumentOpenMode.Import)
                                : PdfReader.Open(page.SourcePath, page.SourcePassword, PdfDocumentOpenMode.Import);
                            sources.Add(page.SourcePath, source);
                        }
                        if (page.TextEdits?.Any(edit => edit.IsScanned && !edit.IsCommitted) == true)
                        {
                            AddEditedScan(output, source.Pages[page.SourcePageIndex], page);
                        }
                        else if (page.Watermark is not null)
                        {
                            AddFlattenedWatermarkedPage(output, source.Pages[page.SourcePageIndex], page);
                        }
                        else
                        {
                            var outputPage = output.AddPage(source.Pages[page.SourcePageIndex]);
                            NativePdfTextEditor.Apply(outputPage, page);
                            outputPage.Rotate = Normalize(outputPage.Rotate + page.Rotation);
                            WriteTextEditMetadata(outputPage, page.TextEdits);
                        }
                    }
                    if (!string.IsNullOrEmpty(openPassword))
                    {
                        // PDF 2.0 standard security handler: AES-256. Keep this explicit so a
                        // future PDFsharp default change cannot silently weaken new documents.
                        output.SecurityHandler.SetEncryptionToV5();
                        output.SecuritySettings.UserPassword = openPassword;
                        output.SecuritySettings.OwnerPassword = Guid.NewGuid().ToString("N");
                    }
                    output.Save(temporary);
                }
                finally
                {
                    foreach (var source in sources.Values) source.Dispose();
                }
            }
            File.Move(temporary, fullDestination, true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    public void Merge(IEnumerable<string> paths, string destination)
    {
        var pages = paths.SelectMany(path => Enumerable.Range(0, GetPageCount(path))
            .Select(index => new PageReference(Path.GetFullPath(path), index)));
        SavePages(pages, destination);
    }

    public void Extract(IReadOnlyList<PageReference> pages, IEnumerable<int> indices, string destination) =>
        SavePages(indices.Select(index => pages[index]), destination);

    public IReadOnlyList<string> SplitEveryPage(IReadOnlyList<PageReference> pages, string outputDirectory, string baseName)
    {
        Directory.CreateDirectory(outputDirectory);
        var outputs = new List<string>();
        for (var i = 0; i < pages.Count; i++)
        {
            var path = Path.Combine(outputDirectory, $"{baseName}-page-{i + 1:000}.pdf");
            SavePages([pages[i]], path);
            outputs.Add(path);
        }
        return outputs;
    }

    public IReadOnlyList<string> SplitByRanges(IReadOnlyList<PageReference> pages, string ranges, string outputDirectory, string baseName)
    {
        var groups = PdfPageRangeParser.ParseGroups(ranges, pages.Count);
        Directory.CreateDirectory(outputDirectory);
        var outputs = new List<string>();
        for (var i = 0; i < groups.Count; i++)
        {
            var path = Path.Combine(outputDirectory, $"{baseName}-part-{i + 1:00}.pdf");
            Extract(pages, groups[i], path);
            outputs.Add(path);
        }
        return outputs;
    }

    private static int Normalize(int rotation) => (rotation % 360 + 360) % 360;

    private static void AddEditedScan(PdfDocument output, PdfPage source, PageReference page)
    {
        var edits = page.TextEdits!;
        var size = new PdfTextSearchService().GetScanSize(page);
        if (edits.Any(edit => !edit.IsScanned || edit.IsCommitted) || size is null || source.Elements.ContainsKey("/Annots"))
            throw new NotSupportedException("Scan editing requires an image-only page without annotations.");
        var width = size.Value.Width;
        var height = size.Value.Height;
        using var staging = new PdfDocument();
        var composed = staging.AddPage();
        composed.Width = XUnit.FromPoint(width);
        composed.Height = XUnit.FromPoint(height);
        var renderWidth = (int)Math.Clamp(Math.Ceiling(width * 300 / 72), 1200, 4500);
        var renderer = new PdfRenderService();
        var scan = renderer.Render(page, renderWidth);
        using (var scanStream = new MemoryStream(PngEncoder.EncodeOpaque(scan, 0)))
        using (var image = XImage.FromStream(scanStream))
        using (var graphics = XGraphics.FromPdfPage(composed))
            graphics.DrawImage(image, 0, 0, width, height);

        foreach (var edit in edits)
        {
            using var pixels = new MemoryStream(edit.PngData);
            using var image = XImage.FromStream(pixels);
            using var graphics = XGraphics.FromPdfPage(composed, XGraphicsPdfPageOptions.Append);
            var background = new XSolidBrush(XColor.FromArgb(edit.BackgroundRed, edit.BackgroundGreen, edit.BackgroundBlue));
            graphics.DrawRectangle(background, edit.EraseX * width, edit.EraseY * height,
                edit.EraseWidth * width, edit.EraseHeight * height);
            graphics.DrawImage(image, edit.X * width + edit.OffsetX, edit.Y * height + edit.OffsetY,
                edit.Width * width, edit.Height * height);
        }
        if (page.Watermark is not null) DrawWatermark(composed, page.Watermark);

        // Bake edited pixels into a new scan. An old hidden OCR layer or original scan image
        // would otherwise still contain the original wording.
        var path = Path.Combine(Path.GetTempPath(), $"SalPDF-scan-{Guid.NewGuid():N}.pdf");
        try
        {
            staging.Save(path);
            var result = renderer.Render(new PageReference(path, 0), renderWidth);
            using var pixels = new MemoryStream(PngEncoder.EncodeOpaque(result, 0));
            using var image = XImage.FromStream(pixels);
            var resultPage = output.AddPage();
            resultPage.Width = XUnit.FromPoint(width);
            resultPage.Height = XUnit.FromPoint(height);
            resultPage.Rotate = Normalize(page.Rotation);
            using var graphics = XGraphics.FromPdfPage(resultPage);
            graphics.DrawImage(image, 0, 0, width, height);
        }
        finally { File.Delete(path); }
    }

    private static void AddFlattenedWatermarkedPage(PdfDocument output, PdfPage sourcePage, PageReference page)
    {
        var stagingPath = Path.Combine(Path.GetTempPath(), $"SalPDF-flatten-{Guid.NewGuid():N}.pdf");
        try
        {
            double widthPoints;
            double heightPoints;
            using (var staging = new PdfDocument())
            {
                var stagingPage = staging.AddPage(sourcePage);
                NativePdfTextEditor.Apply(stagingPage, page);
                stagingPage.Rotate = Normalize(stagingPage.Rotate + page.Rotation);
                DrawWatermark(stagingPage, page.Watermark!);

                var rotation = Normalize(stagingPage.Rotate);
                widthPoints = rotation is 90 or 270 ? stagingPage.Height.Point : stagingPage.Width.Point;
                heightPoints = rotation is 90 or 270 ? stagingPage.Width.Point : stagingPage.Height.Point;
                staging.Save(stagingPath);
            }

            // Approximately 300 DPI, bounded to prevent maliciously large page dimensions
            // from exhausting memory during a save operation.
            var targetWidth = Math.Clamp((int)Math.Ceiling(widthPoints * 300d / 72d), 1200, 6000);
            var rendered = new PdfRenderService().Render(new PageReference(stagingPath, 0), targetWidth);
            var png = PngEncoder.Encode(rendered, 0);

            var flattenedPage = output.AddPage();
            flattenedPage.Width = XUnit.FromPoint(widthPoints);
            flattenedPage.Height = XUnit.FromPoint(heightPoints);
            using var imageStream = new MemoryStream(png, false);
            using var image = XImage.FromStream(imageStream);
            using var graphics = XGraphics.FromPdfPage(flattenedPage);
            graphics.DrawImage(image, 0, 0, widthPoints, heightPoints);
        }
        finally
        {
            if (File.Exists(stagingPath)) File.Delete(stagingPath);
        }
    }

    private static IReadOnlyList<PdfTextEdit>? ReadTextEditMetadata(PdfPage page)
    {
        var json = page.Elements.GetString(TextEditsMetadataKey);
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            var metadata = JsonSerializer.Deserialize<List<TextEditMetadata>>(json);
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

    private static void WriteTextEditMetadata(PdfPage page, IReadOnlyList<PdfTextEdit>? edits)
    {
        var metadata = edits?.Where(edit => edit.IsCommitted).Select(edit => new TextEditMetadata(edit.OriginalText, edit.ReplacementText,
            edit.X, edit.Y, edit.Width, edit.Height, edit.PageWidth, edit.PageHeight,
            edit.FontFamily, edit.OriginalFontSize, edit.FontSize, edit.Bold, edit.Italic,
            edit.Alignment, edit.OffsetX, edit.OffsetY, edit.BackgroundRed, edit.BackgroundGreen,
            edit.BackgroundBlue, edit.EraseWidth, edit.EraseHeight, edit.EraseX, edit.EraseY,
            edit.TextRed, edit.TextGreen, edit.TextBlue)).ToArray() ?? [];
        if (metadata.Length == 0) page.Elements.Remove(TextEditsMetadataKey);
        else page.Elements.SetString(TextEditsMetadataKey, JsonSerializer.Serialize(metadata));
    }

    private static void DrawWatermark(PdfPage page, TextWatermark watermark)
    {
        const double bitmapPixelsPerPoint = 96d / 72d * 4;
        const double margin = 24;
        using var imageStream = new MemoryStream(watermark.PngData, false);
        using var image = XImage.FromStream(imageStream);
        using var graphics = XGraphics.FromPdfPage(page, XGraphicsPdfPageOptions.Append);
        var targetWidth = image.PixelWidth / bitmapPixelsPerPoint;
        var targetHeight = image.PixelHeight / bitmapPixelsPerPoint;
        var maximumWidth = Math.Max(10, page.Width.Point - margin * 2);
        if (targetWidth > maximumWidth)
        {
            var scale = maximumWidth / targetWidth;
            targetWidth *= scale;
            targetHeight *= scale;
        }
        var left = watermark.Position switch
        {
            WatermarkPosition.TopLeft or WatermarkPosition.CenterLeft or WatermarkPosition.BottomLeft => margin,
            WatermarkPosition.TopRight or WatermarkPosition.CenterRight or WatermarkPosition.BottomRight => page.Width.Point - targetWidth - margin,
            _ => (page.Width.Point - targetWidth) / 2
        };
        var top = watermark.Position switch
        {
            WatermarkPosition.TopLeft or WatermarkPosition.TopCenter or WatermarkPosition.TopRight => margin,
            WatermarkPosition.BottomLeft or WatermarkPosition.BottomCenter or WatermarkPosition.BottomRight => page.Height.Point - targetHeight - margin,
            _ => (page.Height.Point - targetHeight) / 2
        };
        graphics.TranslateTransform(left + targetWidth / 2, top + targetHeight / 2);
        graphics.RotateTransform(watermark.Rotation);
        graphics.DrawImage(image, -targetWidth / 2, -targetHeight / 2, targetWidth, targetHeight);
    }

    private sealed record TextEditMetadata(string OriginalText, string ReplacementText, double X, double Y,
        double Width, double Height, double PageWidth, double PageHeight, string FontFamily,
        double OriginalFontSize, double FontSize, bool Bold, bool Italic, PdfTextAlignment Alignment,
        double OffsetX, double OffsetY, byte BackgroundRed, byte BackgroundGreen, byte BackgroundBlue,
        double EraseWidth = 0, double EraseHeight = 0, double EraseX = 0, double EraseY = 0,
        byte TextRed = 0, byte TextGreen = 0, byte TextBlue = 0);
}
