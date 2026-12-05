// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later
// Frozen copy of SalPDF 0.28.0 (Core/NativePdfTextEditor.cs); see tools/SalPDF.LegacyBaseline/README.md. Do not change behaviour.

using PdfSharp.Pdf;
using PdfSharp.Pdf.Content;
using PdfSharp.Pdf.Content.Objects;
using PdfSharp.Pdf.IO;
using SalPDF.Legacy.Core.Models;
using UglyToad.PdfPig.Content;
using PigDocument = UglyToad.PdfPig.PdfDocument;

namespace SalPDF.Legacy.Core;

/// <summary>Replaces complete, independently positioned Latin text runs in standard Type 1 fonts.</summary>
internal static class NativePdfTextEditor
{
    private sealed record TextRun(CString Text, PdfDictionary Font, string Name, double Size, double XScale, int Index, Clip? Bounds);
    // An empty rectangle is also used for a clipping path we cannot bound safely.
    internal readonly record struct Clip(double Left, double Bottom, double Right, double Top)
    {
        internal Clip Intersect(Clip other) => new(Math.Max(Left, other.Left), Math.Max(Bottom, other.Bottom),
            Math.Min(Right, other.Right), Math.Min(Top, other.Top));

        internal bool Contains(double left, double bottom, double right, double top) =>
            Left < Right && Bottom < Top && left >= Left - .1 && bottom >= Bottom - .1 &&
            right <= Right + .1 && top <= Top + .1;
    }

    internal readonly record struct Transform(double X, double Y, double Left, double Bottom)
    {
        internal Transform Compose(Transform next) => new(X * next.X, Y * next.Y,
            Left + X * next.Left, Bottom + Y * next.Bottom);

        internal Clip Rectangle(double left, double bottom, double width, double height)
        {
            var x = Left + X * left;
            var y = Bottom + Y * bottom;
            var right = x + X * width;
            var top = y + Y * height;
            return new(Math.Min(x, right), Math.Min(y, top), Math.Max(x, right), Math.Max(y, top));
        }
    }
    private static readonly HashSet<string> Fonts = new(StringComparer.Ordinal)
    {
        "/Helvetica", "/Helvetica-Bold", "/Helvetica-Oblique", "/Helvetica-BoldOblique",
        "/Times-Roman", "/Times-Bold", "/Times-Italic", "/Times-BoldItalic",
        "/Courier", "/Courier-Bold", "/Courier-Oblique", "/Courier-BoldOblique"
    };

    private static readonly HashSet<string> Operators = new(StringComparer.Ordinal)
    {
        "q", "Q", "BT", "ET", "Tf", "Tm", "Td", "TD", "T*", "TL", "Tj",
        "Tc", "Tw", "Tz", "Ts", "Tr", "cm",
        "m", "l", "c", "v", "y", "h", "re", "S", "s", "f", "F", "f*", "B", "B*", "b", "b*", "n",
        "w", "J", "j", "M", "d", "ri", "i", "G", "g", "RG", "rg", "K", "k",
        "Do", "W", "W*", "BMC", "EMC", "TJ", "cs", "CS", "sc", "SC", "scn", "SCN"
    };

    internal static void Validate(PageReference reference)
    {
        using var document = PdfReader.Open(reference.SourcePath, reference.SourcePassword ?? "", PdfDocumentOpenMode.Import);
        Rewrite(document.Pages[reference.SourcePageIndex], reference);
    }

    internal static void Apply(PdfPage page, PageReference reference)
    {
        if (reference.TextEdits?.Any(edit => !edit.IsCommitted) != true) return;
        // The edit coordinates belong to the source page. Apply any later session rotation after rewriting.
        Rewrite(page, reference with { Rotation = 0 });
    }

    private static void Rewrite(PdfPage page, PageReference reference)
    {
        var edits = reference.TextEdits!.Where(edit => !edit.IsCommitted).ToArray();
        if (edits.Any(edit => edit.GlyphBlockOffset.HasValue))
        {
            if (edits.Any(edit => !edit.GlyphBlockOffset.HasValue))
                throw Unsupported("Save current changes before editing another kind of text on this page.");
            using var document = OpenText(reference);
            PositionedGlyphEditor.Rewrite(page, document.GetPage(reference.SourcePageIndex + 1), edits);
        }
        else page.Contents.ReplaceContent(Build(page, reference));
    }

    internal static PdfTextHit? SelectRun(PageReference reference, double x, double y, double width, double height)
    {
        using var source = PdfReader.Open(reference.SourcePath, reference.SourcePassword ?? "", PdfDocumentOpenMode.Import);
        using var document = OpenText(reference);
        var page = document.GetPage(reference.SourcePageIndex + 1);
        var sourcePage = source.Pages[reference.SourcePageIndex];
        if (reference.Rotation == 0 && reference.TextEdits?.Any(edit => edit.IsCommitted) != true)
        {
            var positioned = PositionedGlyphEditor.Select(sourcePage, page, x, y, width, height);
            if (positioned != null) return positioned;
        }
        if (ReadRuns(sourcePage, reference) is not { } parsed || MatchRuns(parsed.Runs, page) is not { } groups)
            return null;
        var runs = parsed.Runs;
        var click = width < .006 && height < .006;
        var hits = groups.Where((glyphs, index) => glyphs.Length > 0 && FitsOriginal(runs[index], glyphs))
            .Select(glyphs => PdfTextSearchService.CreateTextHit(new Word(glyphs), page.Width, page.Height))
            .Where(hit => click
                ? x >= hit.X - .003 && x <= hit.X + hit.Width + .003 && y >= hit.Y - .003 && y <= hit.Y + hit.Height + .003
                : x < hit.X + hit.Width && x + width > hit.X && y < hit.Y + hit.Height && y + height > hit.Y)
            .Take(2).ToArray();
        return hits.Length == 1 ? hits[0] : null;
    }

    private static (CSequence Content, List<TextRun> Runs, PdfDictionary? Fonts)? ReadRuns(PdfPage page, PageReference reference)
    {
        if (page.Rotate != 0 || reference.Rotation != 0 || page.Elements.ContainsKey("/Annots") ||
            page.Elements.ContainsKey("/SalPDFTextEdits") && page.Elements.GetString("/SalPDFTextEdits") is not ("" or "[]"))
            return null;

        CSequence content;
        try { content = ContentReader.ReadContent(page); }
        catch (Exception ex) when (ex is NotImplementedException or InvalidOperationException)
        {
            return null;
        }
        var runs = new List<TextRun>();
        var fontResources = page.Resources.Elements.GetDictionary("/Font");
        var graphicsStack = new Stack<(Transform Graphics, Clip? Bounds)>();
        var graphics = new Transform(1, 1, 0, 0);
        Clip? bounds = null, rectangle = null;
        var pathSegments = 0;
        var textX = 1d;
        string? fontName = null;
        double fontSize = 0;
        var inText = false;
        var shown = false;
        for (var index = 0; index < content.Count; index++)
        {
            var item = content[index];
            if (item is not COperator op || !Operators.Contains(op.OpCode.Name))
                return null;
            switch (op.OpCode.Name)
            {
                case "q":
                    if (inText) return null;
                    graphicsStack.Push((graphics, bounds));
                    break;
                case "Q":
                    if (inText || !graphicsStack.TryPop(out var restored))
                        return null;
                    (graphics, bounds) = restored;
                    break;
                case "W":
                case "W*":
                    var clip = pathSegments == 1 ? rectangle.GetValueOrDefault() : default;
                    bounds = bounds?.Intersect(clip) ?? clip;
                    break;
                case "re":
                    pathSegments++;
                    if (op.Operands.Count != 4) return null;
                    rectangle = graphics.Rectangle(Number(op.Operands[0]), Number(op.Operands[1]),
                        Number(op.Operands[2]), Number(op.Operands[3]));
                    break;
                case "m": case "l": case "c": case "v": case "y": case "h":
                    pathSegments++;
                    break;
                case "n": case "S": case "s": case "f": case "F": case "f*":
                case "B": case "B*": case "b": case "b*":
                    pathSegments = 0;
                    rectangle = null;
                    break;
                case "Do":
                    if (inText || op.Operands.Count != 1 || op.Operands[0] is not CName objectName ||
                        page.Resources.Elements.GetDictionary("/XObject")?.Elements.GetDictionary(objectName.Name)?
                            .Elements.GetName("/Subtype") is not ("/Image" or "/Form"))
                        return null;
                    break;
                case "BT":
                    if (inText) return null;
                    inText = true;
                    shown = false;
                    fontName = null;
                    textX = 1;
                    break;
                case "ET":
                    inText = false;
                    break;
                case "Tf":
                    if (op.Operands.Count != 2 || op.Operands[0] is not CName name)
                        return null;
                    fontName = name.Name;
                    fontSize = Number(op.Operands[1]);
                    if (!double.IsFinite(fontSize)) return null;
                    break;
                case "Tr":
                case "Tc":
                case "Tw":
                case "Ts":
                    if (op.Operands.Count != 1 || Number(op.Operands[0]) != 0) return null;
                    break;
                case "Tz":
                    if (op.Operands.Count != 1 || Number(op.Operands[0]) != 100) return null;
                    break;
                case "cm":
                    if (!double.IsFinite(AxisScale(op))) return null;
                    graphics = graphics.Compose(new Transform(Number(op.Operands[0]), Number(op.Operands[3]),
                        Number(op.Operands[4]), Number(op.Operands[5])));
                    break;
                case "Tm":
                    textX = AxisScale(op);
                    if (!double.IsFinite(textX)) return null;
                    break;
                case "Tj":
                case "TJ":
                    // A kerning array is one text-show operation. Keep the array intact for unedited runs.
                    var array = op.Operands.Count == 1 ? op.Operands[0] as CArray : null;
                    var strings = array?.OfType<CString>().ToArray();
                    var text = op.Operands.Count == 1 ? op.Operands[0] as CString : null;
                    if (op.OpCode.Name == "TJ" && strings is { Length: > 0 } && array![0] is CString &&
                        array.All(part => part is CString or CReal or CInteger))
                        text = new CString { Value = string.Concat(strings.Select(part => part.Value)) };
                    if (!inText || shown || fontName == null || fontSize <= 0 ||
                        text is null)
                        return null;
                    var font = fontResources?.Elements.GetDictionary(fontName);
                    if (font == null || graphics.X * textX <= 0 ||
                        !(IsStandardFont(font) ? IsAscii(text.Value) :
                            font.Elements.GetName("/Subtype") is "/Type3" or "/TrueType" or "/Type1" ||
                            IsIdentityFont(font)))
                        return null;
                    runs.Add(new TextRun(text, font, fontName, fontSize, graphics.X * textX, index, bounds));
                    shown = true;
                    break;
            }
        }
        if (inText || graphicsStack.Count != 0) return null;

        return (content, runs, fontResources);
    }

    private static PigDocument OpenText(PageReference reference) => PigDocument.Open(reference.SourcePath,
        new UglyToad.PdfPig.ParsingOptions { Password = reference.SourcePassword ?? "" });

    private static List<Letter[]>? MatchRuns(List<TextRun> runs, Page extractedPage)
    {
        var groups = new List<Letter[]>();
        var letterOffset = 0;
        foreach (var run in runs)
        {
            var bytes = run.Text.Value.Length;
            if (IsIdentityFont(run.Font) && bytes % 2 != 0) return null;
            var count = IsIdentityFont(run.Font) ? bytes / 2 : bytes;
            var glyphs = extractedPage.Letters.Skip(letterOffset).Take(count).ToArray();
            if (glyphs.Length != count || IsStandardFont(run.Font) &&
                    string.Concat(glyphs.Select(letter => letter.Value)) != run.Text.Value)
                return null;
            groups.Add(glyphs);
            letterOffset += glyphs.Length;
        }
        if (letterOffset != extractedPage.Letters.Count)
            return null;
        return groups;
    }

    private static CSequence Build(PdfPage page, PageReference reference)
    {
        var (content, runs, fontResources) = ReadRuns(page, reference) ??
            throw Unsupported("The page does not have independently editable text operations.");
        using var extracted = OpenText(reference);
        var extractedPage = extracted.GetPage(reference.SourcePageIndex + 1);
        var groups = MatchRuns(runs, extractedPage) ?? throw Unsupported("The text operations do not match the extracted letters.");
        var used = new HashSet<int>();
        var fontChanges = new List<(int Index, string NewFont, string OriginalFont, double NewSize, double OldSize)>();
        foreach (var edit in reference.TextEdits!.Where(edit => !edit.IsCommitted))
        {
            if (!IsAscii(edit.ReplacementText) || edit.Alignment != PdfTextAlignment.Left ||
                edit.OffsetX != 0 || edit.OffsetY != 0 || !ValidFontSize(edit.FontSize))
                throw Unsupported("Choose a font size between 4 and 144 pt and use printable Latin text.");

            var matches = Enumerable.Range(0, runs.Count).Where(index =>
            {
                var letters = groups[index].ToArray();
                var visible = letters.Where(letter => !string.IsNullOrWhiteSpace(letter.Value)).ToArray();
                return visible.Length > 0 &&
                    string.Concat(letters.Select(letter => letter.Value)) == edit.OriginalText &&
                    Math.Abs(visible.Min(letter => letter.GlyphRectangle.Left) - edit.X * edit.PageWidth) < 2 &&
                    Math.Abs(extractedPage.Height - visible.Max(letter => letter.GlyphRectangle.Top) - edit.Y * edit.PageHeight) < 3;
            }).ToArray();
            if (matches.Length != 1 || !used.Add(matches[0]))
                throw Unsupported("Select the entire original text run. Partial words, overlapping edits, and ambiguous runs require review.");
            var match = matches[0];
            var glyphs = groups[match].ToArray();
            var first = glyphs[0];
            var (red, green, blue) = first.Color.ToRGBValues();
            if (Math.Abs(edit.OriginalFontSize - first.PointSize) > .05 ||
                edit.TextRed != (byte)Math.Round(red * 255) ||
                edit.TextGreen != (byte)Math.Round(green * 255) ||
                edit.TextBlue != (byte)Math.Round(blue * 255))
                throw Unsupported("The source size or color no longer matches the selection.");
            var run = runs[match];
            if (!FitsOriginal(run, glyphs)) throw Unsupported("The original text is partly clipped.");
            var baseFont = ReplacementFont(edit);
            var substitute = !IsStandardFont(run.Font) || run.Font.Elements.GetName("/BaseFont") != baseFont;
            var size = run.Size * edit.FontSize / edit.OriginalFontSize;
            if (glyphs.Any(letter => letter.TextOrientation != TextOrientation.Horizontal))
                throw Unsupported("Non-horizontal text requires review.");

            var encoding = substitute ? "/WinAnsiEncoding" : run.Font.Elements.GetName("/Encoding");
            var replacement = MeasureReplacement(baseFont, encoding, edit.ReplacementText, edit.FontSize);
            var left = first.StartBaseLine.X + replacement.Left * run.XScale * size / edit.FontSize;
            var right = first.StartBaseLine.X + replacement.Right * run.XScale * size / edit.FontSize;
            var bottom = first.StartBaseLine.Y + replacement.Bottom;
            var top = first.StartBaseLine.Y + replacement.Top;
            if (edit.ReplacementText.Length > 0 && run.Bounds is { } clip && !clip.Contains(left, bottom, right, top))
                throw Unsupported("The replacement would be clipped. Shorten it or reduce the font size.");
            if (right > extractedPage.Width - 1)
                throw Unsupported("The replacement extends beyond the page.");
            if (groups.Where((_, index) => index != match).SelectMany(group => group).Any(letter =>
                    letter.GlyphRectangle.Left < right && letter.GlyphRectangle.Right > left &&
                    letter.GlyphRectangle.Bottom < top && letter.GlyphRectangle.Top > bottom))
                throw Unsupported("The replacement would overlap another text run.");
            run.Text.Value = edit.ReplacementText;
            run.Text.CStringType = CStringType.String;
            if (content[run.Index] is COperator { Operands: var operands } && operands[0] is CArray parts)
            {
                parts.Clear();
                parts.Add(run.Text);
            }
            if (substitute)
            {
                var fontKey = "/SalPDFReplacement" + run.Index;
                while (fontResources!.Elements.ContainsKey(fontKey)) fontKey += "X";
                var font = new PdfDictionary(page.Owner);
                font.Elements.SetName("/Type", "/Font");
                font.Elements.SetName("/Subtype", "/Type1");
                font.Elements.SetName("/BaseFont", baseFont);
                font.Elements.SetName("/Encoding", encoding);
                fontResources.Elements.SetObject(fontKey, font);
                fontChanges.Add((run.Index, fontKey, run.Name, size, run.Size));
            }
            else if (size != run.Size)
                fontChanges.Add((run.Index, run.Name, run.Name, size, run.Size));
        }
        foreach (var change in fontChanges.OrderByDescending(change => change.Index))
        {
            CObject SetFont(string name, double size) => ContentReader.ReadContent(System.Text.Encoding.ASCII.GetBytes(
                FormattableString.Invariant($"{name} {size:0.########} Tf")))[0];
            content.Insert(change.Index + 1, SetFont(change.OriginalFont, change.OldSize));
            content.Insert(change.Index, SetFont(change.NewFont, change.NewSize));
        }
        return content;
    }

    internal static bool ValidFontSize(double size) => double.IsFinite(size) && size is >= 4 and <= 144;

    internal static string ReplacementFont(PdfTextEdit edit)
    {
        if (edit.FontFamily == "Times New Roman")
            return (edit.Bold, edit.Italic) switch
            {
                (true, true) => "/Times-BoldItalic", (true, false) => "/Times-Bold",
                (false, true) => "/Times-Italic", _ => "/Times-Roman"
            };
        var family = edit.FontFamily == "Courier New" ? "/Courier" : "/Helvetica";
        return family + ((edit.Bold, edit.Italic) switch
        {
            (true, true) => "-BoldOblique", (true, false) => "-Bold", (false, true) => "-Oblique", _ => ""
        });
    }

    private static bool IsStandardFont(PdfDictionary font) =>
        font.Elements.GetName("/Subtype") == "/Type1" && Fonts.Contains(font.Elements.GetName("/BaseFont")) &&
        !font.Elements.ContainsKey("/FontDescriptor") && !font.Elements.ContainsKey("/ToUnicode") &&
        !font.Elements.ContainsKey("/Widths") &&
        font.Elements.GetName("/Encoding") is "" or "/WinAnsiEncoding" or "/StandardEncoding";

    private static bool IsIdentityFont(PdfDictionary font) =>
        font.Elements.GetName("/Subtype") == "/Type0" && font.Elements.GetName("/Encoding") == "/Identity-H";

    private static double AxisScale(COperator op)
    {
        if (op.Operands.Count != 6 || Number(op.Operands[1]) != 0 || Number(op.Operands[2]) != 0 ||
            Number(op.Operands[0]) == 0 || Number(op.Operands[3]) == 0)
            return double.NaN;
        return Number(op.Operands[0]);
    }

    internal static Clip MeasureReplacement(string baseFont, string encoding, string text, double size)
    {
        if (text.Length == 0) return default;
        using var sample = new PdfDocument();
        var samplePage = sample.AddPage();
        var font = new PdfDictionary(sample);
        font.Elements.SetName("/Type", "/Font");
        font.Elements.SetName("/Subtype", "/Type1");
        font.Elements.SetName("/BaseFont", baseFont);
        if (encoding.Length > 0) font.Elements.SetName("/Encoding", encoding);
        var fonts = new PdfDictionary(sample);
        fonts.Elements.SetObject("/F1", font);
        samplePage.Resources.Elements.SetObject("/Font", fonts);
        var escaped = text.Replace("\\", "\\\\").Replace("(", "\\(").Replace(")", "\\)");
        var content = FormattableString.Invariant($"BT /F1 {size} Tf 0 0 Td ({escaped}) Tj ET");
        samplePage.Contents.AppendContent().CreateStream(System.Text.Encoding.ASCII.GetBytes(content));
        using var stream = new MemoryStream();
        sample.Save(stream, false);
        using var extracted = PigDocument.Open(stream.ToArray());
        var letters = extracted.GetPage(1).Letters;
        if (string.Concat(letters.Select(letter => letter.Value)) != text)
            throw Unsupported("The original font encoding cannot represent this replacement exactly.");
        return GlyphBounds(letters);
    }

    internal static Clip GlyphBounds(IReadOnlyList<Letter> letters) => new(
        letters.Min(letter => letter.GlyphRectangle.Left), letters.Min(letter => letter.GlyphRectangle.Bottom),
        letters.Max(letter => letter.GlyphRectangle.Right), letters.Max(letter => letter.GlyphRectangle.Top));

    private static bool FitsOriginal(TextRun run, IReadOnlyList<Letter> glyphs)
    {
        if (run.Bounds is not { } clip) return true;
        var box = GlyphBounds(glyphs);
        return clip.Contains(box.Left, box.Bottom, box.Right, box.Top);
    }

    private static bool IsAscii(string text) => text.All(character => character is >= ' ' and <= '~');
    private static double Number(CObject value) => value switch
    {
        CInteger integer => integer.Value,
        CReal real => real.Value,
        _ => double.NaN
    };
    private static NotSupportedException Unsupported(string reason) =>
        new("Native text replacement is unsupported for this selection. " + reason);
}

