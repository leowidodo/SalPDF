// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later
// Frozen copy of SalPDF 0.28.0 (Core/PositionedGlyphEditor.cs); see tools/SalPDF.LegacyBaseline/README.md. Do not change behaviour.

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Content;
using PdfSharp.Pdf.Content.Objects;
using SalPDF.Legacy.Core.Models;
using UglyToad.PdfPig.Content;

namespace SalPDF.Legacy.Core;

// Browser PDF writers often place each subset glyph with its own Td/Tj pair.
// Edit only the bytes of the selected BT/ET object. Marked content, paths and
// resources elsewhere on the page may use syntax that cannot be round-tripped.
internal static class PositionedGlyphEditor
{
    private const string Number = @"[+-]?(?:\d+(?:\.\d*)?|\.\d+)";
    private static readonly Regex Line = new(
        @"\ABT\s+/(?<font>[\w.-]+)\s+(?<size>" + Number + @")\s+Tf\s+" +
        @"(?<matrix>1\s+0\s+0\s+-?1\s+(?<x>" + Number + @")\s+(?<y>" + Number + @")\s+Tm)\s+" +
        @"<(?<code>(?:[0-9A-Fa-f]{2})+)>\s*Tj(?:\s+" + Number + @"\s+0\s+Td\s*<(?<code>[0-9A-Fa-f]{2})>\s*Tj)*" +
        @"(?:\s+(?<restore>/[\w.-]+\s+" + Number + @"\s+Tf))?\s+ET\z",
        RegexOptions.CultureInvariant);

    // PowerPoint places one TJ array in each independently positioned text object.
    private static readonly Regex OfficeLine = new(
        @"\ABT\s+/(?<font>[\w.-]+)\s+(?<size>" + Number + @")\s+Tf\s+" +
        @"(?<matrix>1\s+0\s+0\s+1\s+(?<x>" + Number + @")\s+(?<y>" + Number + @")\s+Tm)\s+" +
        @"(?<color>(?:(?:" + Number + @"\s+){1,4}(?:g|G|rg|RG|k|K)\s+)*)" +
        @"(?<show>\[.*\]\s*TJ|<[A-Fa-f0-9]*>\s*Tj)" +
        @"(?:\s+(?<restore>/[\w.-]+\s+" + Number + @"\s+Tf))?\s+ET\z",
        RegexOptions.CultureInvariant | RegexOptions.Singleline);
    private static readonly Regex StructureTag = new(
        @"\A\s*/[\w.-]+\s*<<\s*/MCID\s+\d+(?:\s*/Lang\s*\([a-zA-Z0-9-]+\))?\s*>>\s*\z",
        RegexOptions.CultureInvariant);

    private sealed record Run(int Start, int Length, Match Syntax, string Text, Dictionary<int,char> Map, string Face,
        double AnchorX, double AnchorY, Letter[]? OfficeGlyphs = null, NativePdfTextEditor.Clip? Bounds = null);

    internal static PdfTextHit? Select(PdfPage source, Page page, double x, double y, double width, double height)
    {
        if (source.Rotate != 0 || source.Elements.ContainsKey("/SalPDFTextEdits")) return null;
        var content = ReadContent(source);
        var runs = Runs(source, content, page);
        if (runs.Count == 0) return null;
        var letters = page.Letters;
        var candidates = new List<PdfTextHit>();
        foreach (var run in runs)
        {
            // Bind a subset's character codes to an independently extracted, unambiguous line.
            var groups = new List<Letter[]>();
            if (run.OfficeGlyphs != null) groups.Add(run.OfficeGlyphs);
            for (var i = 0; run.OfficeGlyphs == null && i + run.Text.Length <= letters.Count; i++)
            {
                if (letters[i].Value != run.Text[..1] ||
                    Math.Abs(letters[i].StartBaseLine.X - run.AnchorX) > 1 ||
                    Math.Abs(letters[i].StartBaseLine.Y - run.AnchorY) > 1) continue;
                var group = letters.Skip(i).Take(run.Text.Length).ToArray();
                if (string.Concat(group.Select(g => g.Value)) == run.Text &&
                    group.All(g => Math.Abs(g.StartBaseLine.Y - group[0].StartBaseLine.Y) < .2))
                    groups.Add(group);
            }
            if (groups.Count != 1) continue;
            var glyphs = groups[0];
            var first = glyphs[0];
            var size = first.PointSize;
            var left = first.StartBaseLine.X / page.Width;
            var top = run.OfficeGlyphs != null
                ? 1 - glyphs.Max(g => g.GlyphRectangle.Top) / page.Height
                : 1 - (first.StartBaseLine.Y + size * .82) / page.Height;
            var right = glyphs[^1].EndBaseLine.X / page.Width;
            var h = run.OfficeGlyphs != null
                ? 1 - glyphs.Min(g => g.GlyphRectangle.Bottom) / page.Height - top
                : size / page.Height;
            if (x + Math.Max(width,.003) < left || x > right + .003 || y + Math.Max(height,.003) < top || y > top + h + .003)
                continue;
            var hit = PdfTextSearchService.CreateTextHit(new Word(glyphs), page.Width, page.Height);
            candidates.Add(hit with { X = left, Y = top, Width = right - left, Height = h,
                Bold = run.Face.Contains("Bold", StringComparison.OrdinalIgnoreCase),
                Italic = IsItalic(run.Face),
                FontFamily = PdfTextSearchService.NormalizeFontFamily(run.Face),
                GlyphBlockOffset = run.Start });
        }
        return candidates.Count == 1 ? candidates[0] : null;
    }

    internal static void Rewrite(PdfPage page, Page extracted, IReadOnlyList<PdfTextEdit> edits)
    {
        var content = ReadContent(page);
        var runs = Runs(page, content, extracted).ToDictionary(run => run.Start);
        var fonts = page.Resources.Elements.GetDictionary("/Font")!;
        foreach (var edit in edits.OrderByDescending(edit => edit.GlyphBlockOffset))
        {
            if (edit.GlyphBlockOffset is not int offset || !runs.Remove(offset, out var run) ||
                run.Text != edit.OriginalText || edit.ReplacementText.Any(c => c is < ' ' or > '~') ||
                edit.OffsetX != 0 || edit.OffsetY != 0 || edit.Alignment != PdfTextAlignment.Left ||
                !NativePdfTextEditor.ValidFontSize(edit.FontSize) || !(edit.OriginalFontSize > 0))
                throw new NotSupportedException("This text no longer matches the selected PDF operation.");
            if (run.OfficeGlyphs is { } officeGlyphs && edit.ReplacementText.Length > 0)
                ValidateOfficeReplacement(edit, run, officeGlyphs, extracted);
            var originalFont = "/" + run.Syntax.Groups["font"].Value;
            var size = run.Syntax.Groups["size"].Value;
            var fontKey = originalFont;
            var reverse = run.Map.GroupBy(pair => pair.Value).ToDictionary(group => group.Key, group => (byte)group.First().Key);
            byte[] encoded;
            var retainTypeface = edit.FontFamily == PdfTextSearchService.NormalizeFontFamily(run.Face) &&
                edit.Bold == run.Face.Contains("Bold", StringComparison.OrdinalIgnoreCase) && edit.Italic == IsItalic(run.Face);
            if ((retainTypeface || edit.ReplacementText.Length == 0) && edit.ReplacementText.All(reverse.ContainsKey))
                encoded = edit.ReplacementText.Select(c => reverse[c]).ToArray();
            else
            {
                fontKey = "/SalPDFEdit" + offset;
                while (fonts.Elements.ContainsKey(fontKey)) fontKey += "X";
                var font = new PdfDictionary(page.Owner);
                font.Elements.SetName("/Type", "/Font");
                font.Elements.SetName("/Subtype", "/Type1");
                font.Elements.SetName("/BaseFont", NativePdfTextEditor.ReplacementFont(edit));
                font.Elements.SetName("/Encoding", "/WinAnsiEncoding");
                fonts.Elements.SetObject(fontKey, font);
                encoded = Encoding.ASCII.GetBytes(edit.ReplacementText);
            }
            var restore = run.Syntax.Groups["restore"].Success ? run.Syntax.Groups["restore"].Value : $"{originalFont} {size} Tf";
            var newSize = (double.Parse(size, CultureInfo.InvariantCulture) * edit.FontSize / edit.OriginalFontSize)
                .ToString("0.########", CultureInfo.InvariantCulture);
            var block = $"BT\n{fontKey} {newSize} Tf\n{run.Syntax.Groups["matrix"].Value}\n{run.Syntax.Groups["color"].Value}<{Convert.ToHexString(encoded)}> Tj\n{restore}\nET";
            content = content.Remove(offset, run.Length).Insert(offset, block);
        }
        page.Contents.Elements.Clear();
        page.Contents.AppendContent().CreateStream(Encoding.Latin1.GetBytes(content));
    }

    private static bool IsItalic(string face) => face.Contains("Italic", StringComparison.OrdinalIgnoreCase) ||
        face.Contains("Oblique", StringComparison.OrdinalIgnoreCase);

    private static string ReadContent(PdfPage page) =>
        Encoding.Latin1.GetString(page.Contents.CreateSingleContent().Stream?.UnfilteredValue ?? []);

    private static List<Run> Runs(PdfPage page, string content, Page extracted)
    {
        var result = new List<Run>();
        var fonts = page.Resources.Elements.GetDictionary("/Font");
        if (fonts == null) return result;
        var maps = new Dictionary<string, Dictionary<int,char>>();
        int begin = -1, operatorEnd = 0, pathSegments = 0;
        // Selection geometry and width verification assume normal text spacing.
        var officeTextState = true;
        var tags = new Stack<bool>();
        NativePdfTextEditor.Clip? clip = null, rectangle = null;
        var matrix = new NativePdfTextEditor.Transform(1, 1, 0, 0);
        var stack = new Stack<(NativePdfTextEditor.Transform Matrix, NativePdfTextEditor.Clip? Clip, bool OfficeTextState)>();
        var operands = new List<double>(6);
        foreach (var (start, end) in Tokens(content))
        {
            var token = content.AsSpan(start, end - start);
            if (double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out var operand))
            {
                operands.Add(operand);
                continue;
            }
            if (token.SequenceEqual("q"))
            {
                stack.Push((matrix, clip, officeTextState));
            }
            if (token.SequenceEqual("Q"))
            {
                if (!stack.TryPop(out var previous)) return [];
                (matrix, clip, officeTextState) = previous;
            }
            if (token.SequenceEqual("cm"))
            {
                if (operands.Count != 6 || operands[1] != 0 || operands[2] != 0) matrix = new(double.NaN, double.NaN, 0, 0);
                else matrix = matrix.Compose(new(operands[0], operands[3], operands[4], operands[5]));
            }
            if (token.SequenceEqual("re") && operands.Count == 4)
            {
                pathSegments++;
                rectangle = matrix.Rectangle(operands[0], operands[1], operands[2], operands[3]);
            }
            else if (token is "m" or "l" or "c" or "v" or "y" or "h") pathSegments += 2;
            else if (token is "W" or "W*")
            {
                var next = pathSegments == 1 ? rectangle.GetValueOrDefault() : default;
                clip = clip?.Intersect(next) ?? next;
            }
            else if (token is "n" or "S" or "s" or "f" or "f*" or "F" or "B" or "B*" or "b" or "b*")
            {
                pathSegments = 0;
                rectangle = null;
            }
            if (token is "Tc" or "Tw" or "Ts" or "Tz" or "Tr") officeTextState = false;
            operands.Clear();
            if (token.SequenceEqual("BI")) return []; // Inline image data has its own token boundaries.
            if (token.SequenceEqual("BDC") || token.SequenceEqual("BMC"))
            {
                tags.Push(StructureTag.IsMatch(content.Substring(operatorEnd, start - operatorEnd)));
            }
            if (token.SequenceEqual("EMC"))
            {
                if (!tags.TryPop(out _)) return [];
            }
            // Numeric operands inside a property dictionary are not operators.
            if (token is not ("true" or "false" or "null")) operatorEnd = end;
            if (token.SequenceEqual("BT")) begin = start;
            if (!token.SequenceEqual("ET") || begin < 0) continue;
            var block = content.Substring(begin, end - begin);
            var match = tags.Count == 0 ? Line.Match(block) : Match.Empty;
            if (!match.Success && officeTextState && tags.All(tag => tag) && OfficeLine.Match(block) is { Success: true } office)
            {
                var font = fonts.Elements.GetDictionary("/" + office.Groups["font"].Value);
                if (font != null && matrix.X > 0 && matrix.Y > 0)
                {
                    var x = matrix.Left + matrix.X * double.Parse(office.Groups["x"].Value, CultureInfo.InvariantCulture);
                    var y = matrix.Bottom + matrix.Y * double.Parse(office.Groups["y"].Value, CultureInfo.InvariantCulture);
                    if (GetOfficeRun(office, font, extracted, begin, end - begin, x, y, clip) is { } run)
                        result.Add(run);
                }
            }
            if (match.Success)
            {
                var name = "/" + match.Groups["font"].Value;
                var font = fonts.Elements.GetDictionary(name);
                var generatedFont = name.StartsWith("/SalPDFEdit", StringComparison.Ordinal) &&
                    font?.Elements.GetName("/Subtype") == "/Type1" && font.Elements.GetName("/Encoding") == "/WinAnsiEncoding";
                if (double.IsFinite(matrix.X) && font != null && (font.Elements.GetName("/Subtype") == "/Type3" || generatedFont))
                {
                    if (!maps.TryGetValue(name, out var map))
                        maps[name] = map = generatedFont ? Enumerable.Range(32, 95).ToDictionary(i => i, i => (char)i) : ReadMap(font);
                    var codes = match.Groups["code"].Captures.SelectMany(c => Convert.FromHexString(c.Value)).ToArray();
                    if (codes.All(code => map.ContainsKey(code)))
                    {
                        var face = font.Elements.GetDictionary("/FontDescriptor")?.Elements.GetName("/FontName") ?? font.Elements.GetName("/BaseFont");
                        result.Add(new Run(begin, end - begin, match, new string(codes.Select(code => map[code]).ToArray()), map, face,
                            matrix.Left + matrix.X * double.Parse(match.Groups["x"].Value, CultureInfo.InvariantCulture),
                            matrix.Bottom + matrix.Y * double.Parse(match.Groups["y"].Value, CultureInfo.InvariantCulture)));
                    }
                }
            }
            begin = -1;
        }
        return result;
    }

    private static Run? GetOfficeRun(Match syntax, PdfDictionary font, Page page, int start, int length,
        double x, double y, NativePdfTextEditor.Clip? clip)
    {
        var isTwoByte = font.Elements.GetName("/Subtype") == "/Type0" &&
            font.Elements.GetName("/Encoding") == "/Identity-H";
        if (!isTwoByte && (font.Elements.GetName("/Subtype") is not ("/TrueType" or "/Type1") ||
            font.Elements.GetName("/Encoding") != "/WinAnsiEncoding")) return null;
        CSequence content;
        try { content = ContentReader.ReadContent(Encoding.Latin1.GetBytes(syntax.Groups["show"].Value)); }
        catch (Exception ex) when (ex is NotImplementedException or InvalidOperationException or FormatException)
        {
            return null;
        }
        if (content.Count != 1 || content[0] is not COperator { Operands.Count: 1 } show) return null;
        var byteCount = show.Operands[0] switch
        {
            CArray parts => parts.OfType<CString>().Sum(part => part.Value.Length),
            CString text => text.Value.Length,
            _ => 0
        };
        if (byteCount == 0 || isTwoByte && byteCount % 2 != 0) return null;
        var count = isTwoByte ? byteCount / 2 : byteCount;
        var letters = page.Letters;
        var index = -1;
        for (int i = 0; i + count <= letters.Count; i++)
        {
            if (Math.Abs(letters[i].StartBaseLine.X - x) > .2 || Math.Abs(letters[i].StartBaseLine.Y - y) > .2) continue;
            if (index >= 0) return null;
            index = i;
        }
        if (index < 0) return null;
        var glyphs = letters.Skip(index).Take(count).ToArray();
        if (glyphs.Any(g => g.TextOrientation != TextOrientation.Horizontal ||
            Math.Abs(g.StartBaseLine.Y - y) > .2 || (int)g.RenderingMode > 2)) return null;
        // Reject ambiguous mappings, including text split differently by the extraction engine.
        if (glyphs.Any(g => g.TextSequence != glyphs[0].TextSequence) ||
            index + count < letters.Count && letters[index + count].TextSequence == glyphs[^1].TextSequence)
            return null;
        var box = NativePdfTextEditor.GlyphBounds(glyphs);
        if (clip is { } bounds && !bounds.Contains(box.Left, box.Bottom, box.Right, box.Top)) return null;
        return new Run(start, length, syntax, string.Concat(glyphs.Select(g => g.Value)), [],
            font.Elements.GetName("/BaseFont"), x, y, glyphs, clip);
    }

    private static void ValidateOfficeReplacement(PdfTextEdit edit, Run run, Letter[] source, Page page)
    {
        var measured = NativePdfTextEditor.MeasureReplacement(NativePdfTextEditor.ReplacementFont(edit),
            "/WinAnsiEncoding", edit.ReplacementText, edit.FontSize);
        var left = run.AnchorX + measured.Left;
        var right = run.AnchorX + measured.Right;
        var bottom = run.AnchorY + measured.Bottom;
        var top = run.AnchorY + measured.Top;
        var bounds = run.Bounds ?? new NativePdfTextEditor.Clip(0, 0, page.Width, page.Height);
        if (!bounds.Contains(left, bottom, right, top) ||
            page.Letters.Except<Letter>(source, ReferenceEqualityComparer.Instance).Any(letter =>
                !string.IsNullOrWhiteSpace(letter.Value) &&
                letter.GlyphRectangle.Left < right && letter.GlyphRectangle.Right > left &&
                letter.GlyphRectangle.Bottom < top && letter.GlyphRectangle.Top > bottom))
            throw new NotSupportedException("The replacement would be clipped or overlap nearby text. Shorten it or reduce the font size.");
    }

    private static Dictionary<int,char> ReadMap(PdfDictionary font)
    {
        var map = new Dictionary<int,char>();
        var stream = font.Elements.GetDictionary("/ToUnicode")?.Stream;
        if (stream == null) return map;
        var source = Encoding.ASCII.GetString(stream.UnfilteredValue);
        foreach (Match block in Regex.Matches(source, @"beginbf(char|range)\b(.*?)endbf\1", RegexOptions.Singleline))
        {
            bool range = block.Groups[1].Value == "range";
            var pattern = range ? @"^\s*<([\da-fA-F]{2})>\s*<([\da-fA-F]{2})>\s*<([\da-fA-F]{4})>\s*$" :
                @"^\s*<([\da-fA-F]{2})>\s*<([\da-fA-F]{4})>\s*$";
            foreach (Match entry in Regex.Matches(block.Groups[2].Value, pattern, RegexOptions.Multiline))
            {
                int first = Hex(entry.Groups[1].Value), last = range ? Hex(entry.Groups[2].Value) : first;
                int value = Hex(entry.Groups[range ? 3 : 2].Value);
                for (var i = first; i <= last; i++) map[i] = (char)(value + i - first);
            }
        }
        return map;
    }

    private static int Hex(string value) => int.Parse(value, NumberStyles.HexNumber, CultureInfo.InvariantCulture);

    // Locate operators without interpreting bytes inside comments, names or strings as PDF instructions.
    private static IEnumerable<(int Start,int End)> Tokens(string text)
    {
        static bool Delimiter(char c) => char.IsWhiteSpace(c) || "()<>[]{}/%\0".Contains(c);
        for (var i = 0; i < text.Length;)
        {
            var start = i;
            var c = text[i++];
            if (c == '%') { while (i < text.Length && text[i] is not ('\n' or '\r')) i++; }
            else if (c == '(')
            {
                int depth = 1;
                while (depth > 0 && i < text.Length)
                {
                    c = text[i++];
                    if (c == '\\') i = Math.Min(i + 1, text.Length);
                    else if (c == '(') depth++;
                    else if (c == ')') depth--;
                }
            }
            else if (c == '<')
            {
                if (i < text.Length && text[i] == '<') i++;
                else { while (i < text.Length && text[i] != '>') i++; if (i < text.Length) i++; }
            }
            else if (c == '/' || !Delimiter(c))
            {
                while (i < text.Length && !Delimiter(text[i])) i++;
                if (c != '/') yield return (start,i);
            }
        }
    }
}
