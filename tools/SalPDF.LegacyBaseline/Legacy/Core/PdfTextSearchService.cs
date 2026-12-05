// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later
// Frozen copy of SalPDF 0.28.0 (Core/PdfTextSearchService.cs); see tools/SalPDF.LegacyBaseline/README.md. Do not change behaviour.

using System.Text.RegularExpressions;
using SalPDF.Legacy.Core.Models;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;

namespace SalPDF.Legacy.Core;

public sealed class PdfTextSearchService
{
    public PdfTextSelection? SelectForCopy(PageReference reference, double x, double y, double width, double height)
    {
        var previous = HitTestExistingEdit(reference, x, y, width, height);
        if (previous is not null)
            return new PdfTextSelection(previous.Text, [new(previous.X, previous.Y, previous.Width, previous.Height)]);
        using var document = OpenDocument(reference);
        var page = document.GetPage(reference.SourcePageIndex + 1);
        var click = width < .006 && height < .006;
        var words = page.GetWords().Select(word => CreateCopyHit(word, page.Width, page.Height))
            .Where(hit => click
                ? x >= hit.X && x <= hit.X + hit.Width && y >= hit.Y && y <= hit.Y + hit.Height
                : hit.X < x + width && hit.X + hit.Width > x && hit.Y < y + height && hit.Y + hit.Height > y)
            .ToArray();
        if (words.Length == 0) return null;
        var text = new System.Text.StringBuilder(words[0].Text);
        for (var i = 1; i < words.Length; i++)
        {
            var above = words[i - 1];
            var below = words[i];
            if (Math.Abs(below.Y + below.Height - above.Y - above.Height) > Math.Max(above.Height, below.Height) * .65)
                text.AppendLine();
            else
                text.Append(' ');
            text.Append(below.Text);
        }
        return new PdfTextSelection(text.ToString(), words.Select(hit => new PdfHighlight(hit.X, hit.Y, hit.Width, hit.Height)).ToArray());
    }

    private static PdfTextHit CreateCopyHit(Word word, double width, double height)
    {
        var hit = CreateTextHit(word, width, height);
        // A reflected Type 3 font can put PdfPig's entire word box below a horizontal baseline.
        // Mirror that box back to the visible line for pointer selection and highlighting.
        if (word.FontName != "Type3" || word.Letters.Count == 0) return hit;
        var baseline = word.Letters[0].StartBaseLine.Y;
        if (word.Letters.Any(g => Math.Abs(g.StartBaseLine.Y - baseline) > .2) ||
            word.BoundingBox.Bottom >= baseline || word.BoundingBox.Top > baseline + hit.FontSize * .25)
            return hit;
        return hit with { Y = Math.Clamp(1 - (2 * baseline - word.BoundingBox.Bottom) / height, 0, 1) };
    }

    public (double Width, double Height)? GetScanSize(PageReference reference)
    {
        using var document = OpenDocument(reference);
        var page = document.GetPage(reference.SourcePageIndex + 1);
        if (page.Letters.Any(letter => letter.RenderingMode != UglyToad.PdfPig.Core.TextRenderingMode.Neither) ||
            page.GetAnnotations().Any() ||
            !page.GetImages().Any(image => image.Bounds.Width * image.Bounds.Height >= page.Width * page.Height * .6))
            return null;
        return (page.Width, page.Height);
    }

    public PdfTextHit? HitTest(PageReference reference, double normalizedX, double normalizedY)
    {
        using var document = OpenDocument(reference);
        var page = document.GetPage(reference.SourcePageIndex + 1);
        var candidates = page.GetWords()
            .Where(word => !string.IsNullOrWhiteSpace(word.Text))
            .Select(word => CreateTextHit(word, page.Width, page.Height))
            .ToArray();

        var direct = candidates.FirstOrDefault(hit =>
            normalizedX >= hit.X - 0.004 && normalizedX <= hit.X + hit.Width + 0.004 &&
            normalizedY >= hit.Y - 0.004 && normalizedY <= hit.Y + hit.Height + 0.004);
        if (direct is not null) return direct;

        return candidates
            .Select(hit => new
            {
                Hit = hit,
                Distance = Math.Sqrt(Math.Pow(normalizedX - (hit.X + hit.Width / 2), 2) + Math.Pow(normalizedY - (hit.Y + hit.Height / 2), 2))
            })
            .Where(candidate => candidate.Distance <= 0.025)
            .OrderBy(candidate => candidate.Distance)
            .Select(candidate => candidate.Hit)
            .FirstOrDefault();
    }

    public PdfTextHit? SelectText(PageReference reference, double x, double y, double width, double height)
    {
        var existingEdit = HitTestExistingEdit(reference, x, y, width, height);
        if (existingEdit is not null) return existingEdit;
        // A click means "edit the text at this position". Expanding it to a
        // Docstrum block loses the individual PDF coordinates and causes table
        // cells and form fields to be reflowed inside one large editor.
        if (width < 0.006 && height < 0.006) return HitTest(reference, x + width / 2, y + height / 2);
        using var document = OpenDocument(reference);
        var page = document.GetPage(reference.SourcePageIndex + 1);
        var selected = page.GetWords()
            .Where(word => !string.IsNullOrWhiteSpace(word.Text))
            .Select(word => CreateTextHit(word, page.Width, page.Height))
            .Where(hit => hit.X < x + width && hit.X + hit.Width > x && hit.Y < y + height && hit.Y + hit.Height > y)
            .ToArray();
        if (selected.Length == 0) return null;
        var left = selected.Min(hit => hit.X);
        var top = selected.Min(hit => hit.Y);
        var right = selected.Max(hit => hit.X + hit.Width);
        var bottom = selected.Max(hit => hit.Y + hit.Height);
        var dominant = selected.GroupBy(hit => new { hit.FontFamily, hit.FontSize, hit.Bold, hit.Italic })
            .OrderByDescending(group => group.Sum(hit => hit.Text.Length)).First().Key;
        var eraseLeft = selected.Min(hit => hit.EraseWidth > 0 ? hit.EraseX : hit.X);
        var eraseTop = selected.Min(hit => hit.EraseHeight > 0 ? hit.EraseY : hit.Y);
        var eraseRight = selected.Max(hit => (hit.EraseWidth > 0 ? hit.EraseX + hit.EraseWidth : hit.X + hit.Width));
        var eraseBottom = selected.Max(hit => (hit.EraseHeight > 0 ? hit.EraseY + hit.EraseHeight : hit.Y + hit.Height));
        var color = selected.GroupBy(hit => new { hit.TextRed, hit.TextGreen, hit.TextBlue })
            .OrderByDescending(group => group.Sum(hit => hit.Text.Length)).First().Key;
        return new PdfTextHit(string.Join(' ', selected.Select(hit => hit.Text)), left, top, right - left, bottom - top,
            page.Width, page.Height, dominant.FontFamily, dominant.FontSize, dominant.Bold, dominant.Italic, null,
            eraseRight - eraseLeft, eraseBottom - eraseTop, eraseLeft, eraseTop,
            color.TextRed, color.TextGreen, color.TextBlue);
    }

    public PdfTextHit? FindExistingEdit(PageReference reference, double x, double y, double width, double height) =>
        HitTestExistingEdit(reference, x, y, width, height);

    public PdfTextHit? SelectEditableRun(PageReference reference, double x, double y, double width = 0, double height = 0)
        => HitTestExistingEdit(reference, x, y, width, height) ??
            NativePdfTextEditor.SelectRun(reference, x, y, width, height);

    private static PdfTextHit? HitTestExistingEdit(PageReference reference, double x, double y, double width, double height)
    {
        if (reference.TextEdits is not { Count: > 0 } edits) return null;
        var isClick = width < 0.006 && height < 0.006;
        var pointX = x + width / 2;
        var pointY = y + height / 2;
        for (var index = edits.Count - 1; index >= 0; index--)
        {
            var edit = edits[index];
            var matches = isClick
                ? pointX >= edit.X && pointX <= edit.X + edit.Width && pointY >= edit.Y && pointY <= edit.Y + edit.Height
                : edit.X < x + width && edit.X + edit.Width > x && edit.Y < y + height && edit.Y + edit.Height > y;
            if (!matches) continue;
            return new PdfTextHit(edit.ReplacementText, edit.X, edit.Y, edit.Width, edit.Height,
                edit.PageWidth, edit.PageHeight, edit.FontFamily, edit.FontSize, edit.Bold, edit.Italic, index,
                edit.EraseWidth > 0 ? edit.EraseWidth : edit.Width,
                edit.EraseHeight > 0 ? edit.EraseHeight : edit.Height,
                edit.EraseWidth > 0 ? edit.EraseX : edit.X,
                edit.EraseHeight > 0 ? edit.EraseY : edit.Y,
                edit.TextRed, edit.TextGreen, edit.TextBlue, edit.IsScanned, edit.GlyphBlockOffset);
        }
        return null;
    }

    internal static PdfTextHit CreateTextHit(Word word, double pageWidth, double pageHeight)
    {
        var box = word.BoundingBox;
        var rawFontName = word.FontName ?? word.Letters.FirstOrDefault()?.FontName ?? "Arial";
        var bold = rawFontName.Contains("Bold", StringComparison.OrdinalIgnoreCase) || rawFontName.Contains("Black", StringComparison.OrdinalIgnoreCase);
        var italic = rawFontName.Contains("Italic", StringComparison.OrdinalIgnoreCase) || rawFontName.Contains("Oblique", StringComparison.OrdinalIgnoreCase);
        var pointSizes = word.Letters.Select(letter => letter.PointSize).Where(size => size > 0).Order().ToArray();
        var pointSize = pointSizes.Length == 0 ? Math.Max(4, box.Height * 0.85) : pointSizes[pointSizes.Length / 2];
        var looseGlyphs = word.Letters.Select(letter => letter.GlyphRectangleLoose).ToArray();
        var eraseLeft = looseGlyphs.Length == 0 ? box.Left : looseGlyphs.Min(rectangle => rectangle.Left);
        var eraseRight = looseGlyphs.Length == 0 ? box.Right : looseGlyphs.Max(rectangle => rectangle.Right);
        var eraseBottom = looseGlyphs.Length == 0 ? box.Bottom : looseGlyphs.Min(rectangle => rectangle.Bottom);
        var eraseTop = looseGlyphs.Length == 0 ? box.Top : looseGlyphs.Max(rectangle => rectangle.Top);
        var antiAliasMargin = Math.Max(0.5, pointSize * 0.04);
        eraseLeft = Math.Max(0, eraseLeft - antiAliasMargin);
        eraseRight = Math.Min(pageWidth, eraseRight + antiAliasMargin);
        eraseBottom = Math.Max(0, eraseBottom - antiAliasMargin);
        eraseTop = Math.Min(pageHeight, eraseTop + antiAliasMargin);
        var color = GetDominantTextColor(word);
        return new PdfTextHit(word.Text, Math.Clamp(box.Left / pageWidth, 0, 1), Math.Clamp(1 - box.Top / pageHeight, 0, 1),
            Math.Clamp(box.Width / pageWidth, 0, 1), Math.Clamp(box.Height / pageHeight, 0, 1), pageWidth, pageHeight,
            NormalizeFontFamily(rawFontName), Math.Clamp(pointSize, 4, 144), bold, italic, null,
            Math.Clamp((eraseRight - eraseLeft) / pageWidth, 0, 1),
            Math.Clamp((eraseTop - eraseBottom) / pageHeight, 0, 1),
            Math.Clamp(eraseLeft / pageWidth, 0, 1),
            Math.Clamp(1 - eraseTop / pageHeight, 0, 1), color.R, color.G, color.B);
    }

    private static (byte R, byte G, byte B) GetDominantTextColor(Word word)
    {
        var colors = new List<(byte R, byte G, byte B)>();
        foreach (var letter in word.Letters)
        {
            try
            {
                var rgb = letter.Color.ToRGBValues();
                colors.Add(((byte)Math.Clamp(Math.Round(rgb.r * 255), 0, 255),
                    (byte)Math.Clamp(Math.Round(rgb.g * 255), 0, 255),
                    (byte)Math.Clamp(Math.Round(rgb.b * 255), 0, 255)));
            }
            catch (InvalidOperationException)
            {
                // Pattern colors without a direct RGB conversion fall back to black.
            }
        }
        if (colors.Count == 0) return (0, 0, 0);
        return colors.GroupBy(color => color).OrderByDescending(group => group.Count()).First().Key;
    }

    internal static string NormalizeFontFamily(string fontName)
    {
        var name = fontName.Trim().TrimStart('/');
        if (string.Equals(name, "Type3", StringComparison.OrdinalIgnoreCase)) return "Arial";
        var subsetSeparator = name.IndexOf('+');
        if (subsetSeparator >= 0 && subsetSeparator < name.Length - 1) name = name[(subsetSeparator + 1)..];
        if (name.Contains("TimesNewRoman", StringComparison.OrdinalIgnoreCase) || name.StartsWith("Times-", StringComparison.OrdinalIgnoreCase)) return "Times New Roman";
        if (name.Contains("Helvetica", StringComparison.OrdinalIgnoreCase) || name.Contains("Arial", StringComparison.OrdinalIgnoreCase)) return "Arial";
        if (name.Contains("Courier", StringComparison.OrdinalIgnoreCase)) return "Courier New";
        if (name.Contains("Calibri", StringComparison.OrdinalIgnoreCase)) return "Calibri";
        if (name.Contains("Cambria", StringComparison.OrdinalIgnoreCase)) return "Cambria";
        name = Regex.Replace(name, @"[-,]?(Bold|Black|Italic|Oblique|Regular|Roman|PSMT)+$", string.Empty, RegexOptions.IgnoreCase);
        return string.IsNullOrWhiteSpace(name) ? "Arial" : name;
    }

    public IReadOnlyList<PdfSearchResult> Search(IReadOnlyList<PageReference> pages, string query)
    {
        query = query.Trim();
        if (query.Length == 0) return [];

        var results = new List<PdfSearchResult>();
        var documents = new Dictionary<string, PdfDocument>(StringComparer.OrdinalIgnoreCase);
        try
        {
            for (var documentIndex = 0; documentIndex < pages.Count; documentIndex++)
            {
                var reference = pages[documentIndex];
                if (!documents.TryGetValue(reference.SourcePath, out var document))
                {
                    document = OpenDocument(reference);
                    documents.Add(reference.SourcePath, document);
                }

                var page = document.GetPage(reference.SourcePageIndex + 1);
                var words = page.GetWords().Where(word => !string.IsNullOrWhiteSpace(word.Text)).ToArray();
                var normalized = string.Join(' ', words.Select(word => Regex.Replace(word.Text, @"\s+", " ").Trim()));
                var firstMatch = normalized.IndexOf(query, StringComparison.OrdinalIgnoreCase);
                if (firstMatch < 0) continue;

                var matchCount = CountMatches(normalized, query);
                var highlights = CreateHighlights(words, normalized, query, page.Width, page.Height);
                results.Add(new PdfSearchResult(documentIndex, documentIndex + 1, CreateSnippet(normalized, firstMatch, query.Length), matchCount, highlights));
            }
        }
        finally
        {
            foreach (var document in documents.Values) document.Dispose();
        }
        return results;
    }

    private static PdfDocument OpenDocument(PageReference reference) => string.IsNullOrEmpty(reference.SourcePassword)
        ? PdfDocument.Open(reference.SourcePath)
        : PdfDocument.Open(reference.SourcePath, new ParsingOptions { Password = reference.SourcePassword });

    private static int CountMatches(string text, string query)
    {
        var count = 0;
        for (var index = 0; (index = text.IndexOf(query, index, StringComparison.OrdinalIgnoreCase)) >= 0; index += query.Length) count++;
        return count;
    }

    private static string CreateSnippet(string text, int matchIndex, int queryLength)
    {
        const int maximumLength = 150;
        var start = Math.Max(0, matchIndex - 48);
        var length = Math.Min(maximumLength, text.Length - start);
        if (matchIndex + queryLength > start + length) length = Math.Min(text.Length - start, matchIndex + queryLength - start + 48);
        var snippet = text.Substring(start, length).Trim();
        return $"{(start > 0 ? "…" : string.Empty)}{snippet}{(start + length < text.Length ? "…" : string.Empty)}";
    }

    private static IReadOnlyList<PdfHighlight> CreateHighlights(
        IReadOnlyList<UglyToad.PdfPig.Content.Word> words,
        string searchableText,
        string query,
        double pageWidth,
        double pageHeight)
    {
        var wordStarts = new int[words.Count];
        var position = 0;
        for (var index = 0; index < words.Count; index++)
        {
            wordStarts[index] = position;
            position += Regex.Replace(words[index].Text, @"\s+", " ").Trim().Length + 1;
        }

        var highlights = new List<PdfHighlight>();
        for (var matchStart = 0; (matchStart = searchableText.IndexOf(query, matchStart, StringComparison.OrdinalIgnoreCase)) >= 0; matchStart += query.Length)
        {
            var matchEnd = matchStart + query.Length;
            for (var wordIndex = 0; wordIndex < words.Count; wordIndex++)
            {
                var wordStart = wordStarts[wordIndex];
                var wordEnd = wordStart + Regex.Replace(words[wordIndex].Text, @"\s+", " ").Trim().Length;
                if (wordEnd <= matchStart || wordStart >= matchEnd) continue;

                var box = words[wordIndex].BoundingBox;
                var x = Math.Clamp(box.Left / pageWidth, 0, 1);
                var y = Math.Clamp(1 - box.Top / pageHeight, 0, 1);
                var width = Math.Clamp(box.Width / pageWidth, 0, 1 - x);
                var height = Math.Clamp(box.Height / pageHeight, 0, 1 - y);
                highlights.Add(new PdfHighlight(x, y, width, height));
            }
        }
        return highlights;
    }
}
