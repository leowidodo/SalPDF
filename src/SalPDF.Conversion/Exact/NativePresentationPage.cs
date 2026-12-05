// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later
// Ported from SalPDF 0.28.0 (Conversion/NativePresentationPage.cs): the "Exact" conversion. Parsing via PdfPig/PDFsharp, rendering via IPdfEngine (ADR-0002).

using PdfSharp.Pdf.IO;

using SalPDF.Conversion.Exact.Support;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Graphics.Operations;
using UglyToad.PdfPig.Graphics.Operations.MarkedContent;
using UglyToad.PdfPig.Graphics.Operations.TextState;

namespace SalPDF.Conversion.Exact;

internal sealed partial class PdfConversionService
{
    private ConversionPage? TryCreateNativePresentationPage(string snapshot, int index, Page page, IReadOnlyList<Word> words)
    {
        // Tagged slide exports generally paint one horizontal line at a time. Separate
        // that text from the drawing commands before rendering the artwork.
        if (words.Count == 0 || page.Rotation.Value != 0 || page.GetAnnotations().Any() ||
            !page.Operations.Any(op => op is BeginMarkedContentWithProperties) ||
            !page.Operations.Any(op => op.Operator == "TJ") ||
            page.Letters.Any(letter => (int)letter.RenderingMode > 2 ||
                Math.Abs(letter.EndBaseLine.Y - letter.StartBaseLine.Y) > .02 ||
                letter.EndBaseLine.X < letter.StartBaseLine.X))
            return null;

        using var input = PdfReader.Open(snapshot, PdfDocumentOpenMode.Import);
        var source = input.Pages[index];
        var fonts = source.Resources.Elements.GetDictionary("/Font");
        var objects = source.Resources.Elements.GetDictionary("/XObject");
        var groups = page.Letters.GroupBy(letter => letter.TextSequence).ToArray();
        var faces = new Dictionary<int, string>(groups.Length);
        var cursor = 0;
        var inText = false;
        string? face = null;
        using var stream = new MemoryStream();
        foreach (var op in page.Operations)
        {
            switch (op)
            {
                case BeginMarkedContent { Name.Data: "OC" }:
                case BeginMarkedContentWithProperties { Name.Data: "OC" }:
                    return null;
                case InvokeNamedXObject invoke when objects?.Elements.GetDictionary("/" + invoke.Name.Data)?
                    .Elements.GetName("/Subtype") != "/Image":
                    // Form XObjects can contain additional text that this pass does not remove.
                    return null;
                case SetFontAndSize select:
                    var font = fonts?.Elements.GetDictionary("/" + select.Font.Data);
                    if (font is null || font.Elements.GetName("/Subtype") is not ("/TrueType" or "/Type1" or "/Type0"))
                        return null;
                    face = font.Elements.GetName("/BaseFont");
                    break;
            }
            switch (op.Operator)
            {
                case "BT":
                    if (inText) return null;
                    inText = true;
                    face = null;
                    break;
                case "ET":
                    if (!inText) return null;
                    inText = false;
                    break;
                case "Tj":
                case "TJ":
                    if (!inText || face is null || cursor == groups.Length) return null;
                    faces.Add(groups[cursor++].Key, face);
                    continue;
                case "BMC":
                case "BDC":
                case "EMC":
                    // Only structural tags remain after the optional-content check.
                    continue;
                case "Tr":
                case "'":
                case "\"":
                case "BI":
                case "ID":
                case "EI":
                    return null;
            }
            op.Write(stream);
        }
        if (inText || cursor != groups.Length) return null;

        var text = words.Select(word =>
        {
            var first = word.Letters[0];
            var last = word.Letters[^1];
            var item = CreateConversionText(word, page.Width, page.Height);
            var fontName = faces[first.TextSequence];
            var size = Math.Clamp(first.PointSize, 1, 144);
            var baseline = 1 - first.StartBaseLine.Y / page.Height;
            return item with
            {
                X = first.StartBaseLine.X / page.Width,
                Y = baseline - .94 * size / page.Height,
                Width = (last.EndBaseLine.X - first.StartBaseLine.X) / page.Width,
                Height = size / page.Height,
                Baseline = baseline,
                FontSize = size,
                FontFamily = NormalizeFontFamily(fontName),
                Bold = fontName.Contains("Bold", StringComparison.OrdinalIgnoreCase) ||
                    fontName.Contains("Black", StringComparison.OrdinalIgnoreCase),
                Italic = fontName.Contains("Italic", StringComparison.OrdinalIgnoreCase) ||
                    fontName.Contains("Oblique", StringComparison.OrdinalIgnoreCase)
            };
        }).ToArray();

        using var artwork = new PdfSharp.Pdf.PdfDocument();
        var background = artwork.AddPage(source);
        background.Contents.Elements.Clear();
        background.Contents.AppendContent().CreateStream(stream.ToArray());
        var path = Path.Combine(Path.GetTempPath(), $"SalPDF-slide-art-{Guid.NewGuid():N}.pdf");
        try
        {
            artwork.Save(path);
            var render = _renderer.Render(new PageReference(path, 0), 1800);
            return new ConversionPage(page.Width, page.Height, PngEncoder.EncodeOpaque(render, 0), [],
                text, [], [], []);
        }
        finally
        {
            _renderer.Release(path);
            File.Delete(path);
        }
    }
}
