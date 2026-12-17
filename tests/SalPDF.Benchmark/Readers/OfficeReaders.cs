// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using SalPDF.Benchmark.Scoring;

namespace SalPDF.Benchmark.Readers;

/// <summary>
/// Reduces an Office file to the neutral <see cref="BenchDocument"/> form so it can be scored against the goldens
/// (docs/MIGRATION_PLAN.md §10.1). The readers parse the Open XML parts directly, without Office or LibreOffice, so they
/// are deterministic and run on every OS. What a format cannot express without rendering is left out (<c>null</c>):
/// flowing (unpositioned) docx text has no layout, and xlsx has neither layout nor detected tables yet.
/// </summary>
public static class OfficeReader
{
    /// <summary>Reads <paramref name="path"/> by its extension (.docx, .pptx, .xlsx).</summary>
    public static BenchDocument Read(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".docx" => DocxReader.Read(path),
        ".pptx" => PptxReader.Read(path),
        ".xlsx" => XlsxReader.Read(path),
        var other => throw new NotSupportedException($"No reader for '{other}' files."),
    };

    /// <summary>File extensions of the formats that have a reader, which is also their format key.</summary>
    public static IReadOnlyList<string> Formats { get; } = ["docx", "pptx", "xlsx"];

    internal const double EmuPerPoint = 12700;

    /// <summary>A picture covering at least this share of its page is a page background (0.28 puts the vector graphics
    /// of a page into one), not a content image, and gets no layout block.</summary>
    internal const double BackgroundCoverage = 0.9;

    internal static XDocument Part(ZipArchive zip, string name)
    {
        var entry = zip.GetEntry(name) ?? throw new FormatException($"Missing part {name}.");
        using var stream = entry.Open();
        return XDocument.Load(stream);
    }

    internal static XDocument? OptionalPart(ZipArchive zip, string name) => zip.GetEntry(name) is null ? null : Part(zip, name);

    internal static double Number(string? value) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? number : 0;

    internal static string Hex(string? value) =>
        value is { Length: >= 6 } v && !v.Equals("auto", StringComparison.OrdinalIgnoreCase) ? "#" + v[^6..].ToLowerInvariant() : "#000000";

    internal static bool IsBackground(LayoutBlock block, double pageWidth, double pageHeight) =>
        block.Width * block.Height >= BackgroundCoverage * pageWidth * pageHeight;

    /// <summary>Resolves a relationship target relative to the part that owns the relationships.</summary>
    internal static Dictionary<string, string> Relationships(ZipArchive zip, string partName)
    {
        var folder = Path.GetDirectoryName(partName)?.Replace('\\', '/') ?? "";
        var rels = OptionalPart(zip, $"{folder}/_rels/{Path.GetFileName(partName)}.rels".TrimStart('/'));
        XNamespace pr = "http://schemas.openxmlformats.org/package/2006/relationships";
        return rels?.Root?.Elements(pr + "Relationship").ToDictionary(
            r => (string)r.Attribute("Id")!,
            r => Normalise(folder, (string)r.Attribute("Target")!), StringComparer.Ordinal) ?? [];
    }

    private static string Normalise(string folder, string target)
    {
        if (target.StartsWith('/')) return target[1..];
        var parts = new List<string>(folder.Split('/', StringSplitOptions.RemoveEmptyEntries));
        foreach (var segment in target.Split('/'))
        {
            if (segment == "..") { if (parts.Count > 0) parts.RemoveAt(parts.Count - 1); }
            else if (segment != ".") parts.Add(segment);
        }
        return string.Join('/', parts);
    }
}

/// <summary>
/// Word: paragraphs and tables of the body in order, text boxes (VML <c>v:shape</c> or DrawingML <c>wps:txbx</c>) with
/// their page position as layout blocks, anchored pictures as image blocks, and run formatting as spans. A page ends at
/// a section break, an explicit page break or where Word last ended it; page sizes come from the sections. What Word shows
/// without it standing in the body is read where it shows: header and footer with the number of the page, list markers,
/// and footnotes at the foot of their page.
/// </summary>
public static class DocxReader
{
    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private static readonly XNamespace WP = "http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing";
    private static readonly XNamespace V = "urn:schemas-microsoft-com:vml";
    private static readonly XNamespace WPS = "http://schemas.microsoft.com/office/word/2010/wordprocessingShape";
    private static readonly XNamespace MC = "http://schemas.openxmlformats.org/markup-compatibility/2006";

    public static BenchDocument Read(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        var body = OfficeReader.Part(zip, "word/document.xml").Root?.Element(W + "body") ?? throw new FormatException("No w:body.");
        // A continuous section (Word columns in the middle of a page) starts no page.
        var sections = body.Descendants(W + "sectPr").ToList();
        static bool Continuous(XElement section) => (string?)section.Element(W + "type")?.Attribute(W + "val") == "continuous";
        var sizes = sections.Where((section, index) => index == 0 || !Continuous(section)).Select(s => s.Element(W + "pgSz"))
            .Select(s => (Width: OfficeReader.Number((string?)s?.Attribute(W + "w")) / 20, Height: OfficeReader.Number((string?)s?.Attribute(W + "h")) / 20))
            .Select(s => s.Width > 0 && s.Height > 0 ? s : (595.3, 841.9)).ToList();
        if (sizes.Count == 0) sizes.Add((595.3, 841.9));

        var state = new State(sizes)
        {
            Furniture = new DocxFurniture(zip, sections),
            EndsPage = section => sections.IndexOf(section) is var index && (index < 0 || index + 1 >= sections.Count || !Continuous(sections[index + 1])),
        };
        state.Furniture.Begin(Band(state));
        foreach (var element in body.Elements())
        {
            if (element.Name == W + "p") Paragraph(element, state);
            else if (element.Name == W + "tbl") Table(element, state);
        }
        state.Furniture.End(Band(state));
        return new BenchDocument
        {
            Paragraphs = state.Paragraphs,
            Layout = [.. state.Pages.Select((blocks, i) => new LayoutPage(state.Size(i).Width, state.Size(i).Height, blocks))],
            Tables = state.Tables,
            Spans = state.Spans,
        };
    }

    private static Action<XElement> Band(State state) => part =>
    {
        foreach (var element in part.Elements())
        {
            if (element.Name == W + "p") Paragraph(element, state);
            else if (element.Name == W + "tbl") Table(element, state);
        }
    };

    private static void NextPage(State state, bool section)
    {
        state.Furniture.End(Band(state));
        state.NextPage();
        state.Furniture.Next(section);
        state.Furniture.Begin(Band(state));
    }

    private static void Paragraph(XElement paragraph, State state)
    {
        // mc:AlternateContent carries the same shape twice (DrawingML choice, VML fallback): read the choice only.
        foreach (var shape in paragraph.Descendants(V + "shape").Where(s => Primary(s) && s.Descendants(W + "txbxContent").Any()))
            TextBox(shape.Descendants(W + "txbxContent").First(), VmlBox((string?)shape.Attribute("style")), state);
        foreach (var anchor in paragraph.Descendants(WP + "anchor").Where(Primary))
        {
            var box = AnchorBox(anchor);
            if (anchor.Descendants(WPS + "txbx").FirstOrDefault()?.Descendants(W + "txbxContent").FirstOrDefault() is { } content)
                TextBox(content, box, state);
            else if (box is { } b && !OfficeReader.IsBackground(b, state.Size(state.Page).Width, state.Size(state.Page).Height))
                state.Block(b with { Type = BlockType.Image });
        }

        // Text of the paragraph itself (outside text boxes) flows: text and spans, no position.
        var runs = state.Furniture.Runs(paragraph);
        // A paragraph that goes on over the end of a page is read page by page, as the pages show it.
        while (runs.FindIndex(run => run.Element(W + "lastRenderedPageBreak") is not null) is var cut and >= 0 && state.Furniture.HasBands)
        {
            Add(runs[..cut]);
            NextPage(state, section: false);
            var rest = new XElement(runs[cut]);
            rest.Elements(W + "lastRenderedPageBreak").Remove();
            runs = [rest, .. runs[(cut + 1)..]];
        }
        Add(runs);
        if (runs.Descendants(W + "br").Any(b => (string?)b.Attribute(W + "type") == "page")) NextPage(state, section: false);
        if (paragraph.Element(W + "pPr")?.Element(W + "sectPr") is { } section)
        {
            if (state.EndsPage(section)) NextPage(state, section: true);
            else state.Furniture.Continue();
        }

        void Add(List<XElement> part)
        {
            var text = Text(part);
            if (text.Length == 0) return;
            state.Paragraphs.Add(text);
            state.Spans.AddRange(Spans(part));
        }
    }

    private static bool Primary(XElement element) => !element.Ancestors(MC + "Fallback").Any();

    private static void TextBox(XElement content, LayoutBlock? box, State state)
    {
        var start = state.Paragraphs.Count;
        var lines = new List<string>();
        foreach (var element in content.Elements())
        {
            if (element.Name == W + "tbl") { Table(element, state); continue; }
            if (element.Name != W + "p") continue;
            var runs = element.Descendants(W + "r").ToList();
            var line = Text(runs);
            if (line.Length == 0) continue;
            lines.Add(line);
            state.Spans.AddRange(Spans(runs));
        }
        if (lines.Count == 0) return;
        state.Paragraphs.Insert(start, string.Join(' ', lines));
        if (box is { } b) state.Block(b);
    }

    /// <summary>One row without any line of its own only puts parts of the page beside each other (a table with lines
    /// inside one of them is read as a table of its own).</summary>
    private static bool IsLayout(XElement table) => table.Elements(W + "tr").Count() == 1 &&
        table.Elements(W + "tblPr").Elements(W + "tblBorders")
            .Concat(table.Elements(W + "tr").Elements(W + "tc").Elements(W + "tcPr").Elements(W + "tcBorders")).ToList() is { Count: > 0 } borders &&
        borders.Elements().All(border => (string?)border.Attribute(W + "val") is "nil" or "none");

    private static void Table(XElement table, State state)
    {
        if (IsLayout(table))
        {
            foreach (var cell in table.Elements(W + "tr").Elements(W + "tc")) Band(state)(cell);
            return;
        }
        var rows = new List<List<(BenchCell Cell, bool Continue, int Column)>>();
        foreach (var row in table.Elements(W + "tr"))
        {
            var cells = new List<(BenchCell, bool, int)>();
            var column = 0;
            foreach (var cell in row.Elements(W + "tc"))
            {
                var properties = cell.Element(W + "tcPr");
                var span = Math.Max(1, (int)OfficeReader.Number((string?)properties?.Element(W + "gridSpan")?.Attribute(W + "val")));
                var merge = properties?.Element(W + "vMerge");
                var continues = merge is not null && (string?)merge.Attribute(W + "val") != "restart";
                var text = string.Join(' ', cell.Elements(W + "p").Select(p => state.Furniture.Runs(p, nested: true)).Select(Text).Where(t => t.Length > 0));
                if (!continues)
                {
                    // In the order Word shows it: the cell's text before and after a table in it, whose cells are read one
                    // by one, as those of any table.
                    var before = new List<string>();
                    foreach (var element in cell.Elements())
                    {
                        if (element.Name == W + "p" && Text(state.Furniture.Runs(element, nested: true)) is { Length: > 0 } line) before.Add(line);
                        if (element.Name != W + "tbl") continue;
                        if (before.Count > 0) state.Paragraphs.Add(string.Join(' ', before));
                        before.Clear();
                        foreach (var inner in element.Descendants(W + "tc"))
                            state.Paragraphs.Add(string.Join(' ', inner.Elements(W + "p").Select(p => state.Furniture.Runs(p, nested: true)).Select(Text).Where(t => t.Length > 0)));
                    }
                    if (before.Count > 0 || !cell.Elements(W + "tbl").Any()) state.Paragraphs.Add(string.Join(' ', before));
                    state.Spans.AddRange(Spans(cell.Descendants(W + "r").ToList()));
                }
                cells.Add((new BenchCell(text, 1, span), continues, column));
                column += span;
            }
            rows.Add(cells);
        }
        state.Tables.Add(new BenchTable(state.Page, RowSpans(rows)));
    }

    /// <summary>Turns vMerge continuations into row spans of the cell that started the merge.</summary>
    internal static IReadOnlyList<IReadOnlyList<BenchCell>> RowSpans(List<List<(BenchCell Cell, bool Continue, int Column)>> rows)
    {
        var result = new List<List<BenchCell>>();
        for (var r = 0; r < rows.Count; r++)
        {
            var kept = new List<BenchCell>();
            foreach (var (cell, continues, column) in rows[r])
            {
                if (continues) continue;
                var span = 1;
                while (r + span < rows.Count && rows[r + span].Any(c => c.Continue && c.Column == column)) span++;
                kept.Add(cell with { RowSpan = span });
            }
            result.Add(kept);
        }
        return result;
    }

    private static string Text(IReadOnlyList<XElement> runs)
    {
        var builder = new StringBuilder();
        foreach (var run in runs)
            foreach (var node in run.Elements())
            {
                if (node.Name == W + "t") builder.Append(node.Value);
                else if (node.Name == W + "tab" || node.Name == W + "br" || node.Name == W + "cr") builder.Append(' ');
            }
        return TextMetric.Normalize(builder.ToString());
    }

    private static IEnumerable<TextSpan> Spans(IReadOnlyList<XElement> runs)
    {
        foreach (var run in runs)
        {
            var text = string.Concat(run.Elements(W + "t").Select(t => t.Value));
            if (text.Length == 0) continue;
            var p = run.Element(W + "rPr");
            var fonts = p?.Element(W + "rFonts");
            yield return new TextSpan(
                text,
                (string?)fonts?.Attribute(W + "ascii") ?? (string?)fonts?.Attribute(W + "hAnsi") ?? "",
                p?.Element(W + "sz") is { } sz ? OfficeReader.Number((string?)sz.Attribute(W + "val")) / 2 : 11,
                On(p?.Element(W + "b")),
                On(p?.Element(W + "i")),
                OfficeReader.Hex((string?)p?.Element(W + "color")?.Attribute(W + "val")));
        }
    }

    private static bool On(XElement? toggle) =>
        toggle is not null && (string?)toggle.Attribute(W + "val") is null or "1" or "true" or "on";

    /// <summary>Position of a VML shape from its CSS style (page-relative points, as 0.28 writes them).</summary>
    internal static LayoutBlock? VmlBox(string? style)
    {
        if (style is null) return null;
        var values = Regex.Matches(style, @"([a-z-]+)\s*:\s*([-0-9.]+)(pt|in|px)?", RegexOptions.CultureInvariant)
            .ToDictionary(m => m.Groups[1].Value, m => OfficeReader.Number(m.Groups[2].Value) * (m.Groups[3].Value switch
            {
                "in" => 72,
                "px" => 0.75,
                _ => 1,
            }), StringComparer.Ordinal);
        return values.TryGetValue("width", out var width) && values.TryGetValue("height", out var height)
            ? new LayoutBlock(BlockType.Paragraph, values.GetValueOrDefault("margin-left"), values.GetValueOrDefault("margin-top"), width, height)
            : null;
    }

    private static LayoutBlock? AnchorBox(XElement anchor)
    {
        var extent = anchor.Element(WP + "extent");
        if (extent is null) return null;
        var x = OfficeReader.Number((string?)anchor.Element(WP + "positionH")?.Element(WP + "posOffset"));
        var y = OfficeReader.Number((string?)anchor.Element(WP + "positionV")?.Element(WP + "posOffset"));
        return new LayoutBlock(BlockType.Paragraph, x / OfficeReader.EmuPerPoint, y / OfficeReader.EmuPerPoint,
            OfficeReader.Number((string?)extent.Attribute("cx")) / OfficeReader.EmuPerPoint,
            OfficeReader.Number((string?)extent.Attribute("cy")) / OfficeReader.EmuPerPoint);
    }

    private sealed class State(List<(double Width, double Height)> sizes)
    {
        public List<string> Paragraphs { get; } = [];
        public List<TextSpan> Spans { get; } = [];
        public List<BenchTable> Tables { get; } = [];
        public List<List<LayoutBlock>> Pages { get; } = [[]];
        public int Page => Pages.Count - 1;

        public required DocxFurniture Furniture { get; init; }

        public (double Width, double Height) Size(int page) => sizes[Math.Min(page, sizes.Count - 1)];

        public void Block(LayoutBlock block) => Pages[Page].Add(block);

        public void NextPage() => Pages.Add([]);

        /// <summary>Whether the section that ends here is followed by one on a new page.</summary>
        public Func<XElement, bool> EndsPage { get; init; } = _ => true;
    }
}

/// <summary>PowerPoint: each slide is a page; text shapes, pictures and tables with their positions.</summary>
public static class PptxReader
{
    private static readonly XNamespace P = "http://schemas.openxmlformats.org/presentationml/2006/main";
    private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

    public static BenchDocument Read(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        var presentation = OfficeReader.Part(zip, "ppt/presentation.xml").Root!;
        var size = presentation.Element(P + "sldSz");
        var width = OfficeReader.Number((string?)size?.Attribute("cx")) / OfficeReader.EmuPerPoint;
        var height = OfficeReader.Number((string?)size?.Attribute("cy")) / OfficeReader.EmuPerPoint;
        var rels = OfficeReader.Relationships(zip, "ppt/presentation.xml");

        var paragraphs = new List<string>();
        var spans = new List<TextSpan>();
        var tables = new List<BenchTable>();
        var pages = new List<LayoutPage>();
        foreach (var id in presentation.Element(P + "sldIdLst")?.Elements(P + "sldId") ?? [])
        {
            var slide = OfficeReader.Part(zip, rels[(string)id.Attribute(R + "id")!]).Root!;
            var blocks = new List<LayoutBlock>();
            foreach (var shape in slide.Descendants().Where(e => e.Name == P + "sp" || e.Name == P + "pic" || e.Name == P + "graphicFrame"))
            {
                var box = Box(shape);
                if (shape.Name == P + "sp" && shape.Element(P + "txBody") is { } body)
                {
                    var lines = body.Elements(A + "p").Select(Text).Where(t => t.Length > 0).ToList();
                    if (lines.Count == 0) continue;
                    paragraphs.Add(string.Join(' ', lines));
                    spans.AddRange(body.Descendants(A + "r").Select(Span).OfType<TextSpan>());
                    if (box is { } b) blocks.Add(b);
                }
                else if (shape.Name == P + "pic" && box is { } picture && !OfficeReader.IsBackground(picture, width, height))
                    blocks.Add(picture with { Type = BlockType.Image });
                else if (shape.Descendants(A + "tbl").FirstOrDefault() is { } table)
                {
                    var rows = new List<IReadOnlyList<BenchCell>>();
                    foreach (var row in table.Elements(A + "tr"))
                    {
                        var cells = new List<BenchCell>();
                        foreach (var cell in row.Elements(A + "tc"))
                        {
                            if ((string?)cell.Attribute("hMerge") == "1" || (string?)cell.Attribute("vMerge") == "1") continue;
                            var text = string.Join(' ', cell.Descendants(A + "p").Select(Text).Where(t => t.Length > 0));
                            paragraphs.Add(text);
                            spans.AddRange(cell.Descendants(A + "r").Select(Span).OfType<TextSpan>());
                            cells.Add(new BenchCell(text, Math.Max(1, (int)OfficeReader.Number((string?)cell.Attribute("rowSpan"))),
                                Math.Max(1, (int)OfficeReader.Number((string?)cell.Attribute("gridSpan")))));
                        }
                        rows.Add(cells);
                    }
                    tables.Add(new BenchTable(pages.Count, rows));
                    if (box is { } b) blocks.Add(b with { Type = BlockType.Table });
                }
            }
            pages.Add(new LayoutPage(width, height, blocks));
        }
        return new BenchDocument { Paragraphs = paragraphs, Layout = pages, Tables = tables, Spans = spans };
    }

    internal static string Text(XElement paragraph) =>
        TextMetric.Normalize(string.Concat(paragraph.Elements().Select(e =>
            e.Name == A + "r" || e.Name == A + "fld" ? string.Concat(e.Elements(A + "t").Select(t => t.Value)) : e.Name == A + "br" ? " " : "")));

    internal static TextSpan? Span(XElement run)
    {
        var text = string.Concat(run.Elements(A + "t").Select(t => t.Value));
        if (text.Length == 0) return null;
        var p = run.Element(A + "rPr");
        return new TextSpan(
            text,
            (string?)p?.Element(A + "latin")?.Attribute("typeface") ?? "",
            p?.Attribute("sz") is { } sz ? OfficeReader.Number((string)sz) / 100 : 18,
            (string?)p?.Attribute("b") is "1" or "true",
            (string?)p?.Attribute("i") is "1" or "true",
            OfficeReader.Hex((string?)p?.Element(A + "solidFill")?.Element(A + "srgbClr")?.Attribute("val")));
    }

    private static LayoutBlock? Box(XElement shape)
    {
        var transform = shape.Descendants().FirstOrDefault(e => e.Name == A + "xfrm" || e.Name == P + "xfrm");
        var offset = transform?.Element(A + "off");
        var extent = transform?.Element(A + "ext");
        if (offset is null || extent is null) return null;
        return new LayoutBlock(BlockType.Paragraph,
            OfficeReader.Number((string?)offset.Attribute("x")) / OfficeReader.EmuPerPoint,
            OfficeReader.Number((string?)offset.Attribute("y")) / OfficeReader.EmuPerPoint,
            OfficeReader.Number((string?)extent.Attribute("cx")) / OfficeReader.EmuPerPoint,
            OfficeReader.Number((string?)extent.Attribute("cy")) / OfficeReader.EmuPerPoint);
    }
}

/// <summary>
/// Excel: the text of every non-empty cell and of every text shape in the sheet drawings, sheet by sheet, ordered by
/// the row and column where it starts (shapes by their top-left anchor). Each is a paragraph, with the cell font or the
/// shape run formatting as spans. Tables are not detected yet, so an xlsx is not weighted on tables or layout until that
/// reader exists (phase 5).
/// </summary>
public static class XlsxReader
{
    private static readonly XNamespace S = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace X = "http://schemas.openxmlformats.org/drawingml/2006/spreadsheetDrawing";
    private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";

    public static BenchDocument Read(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        var shared = OfficeReader.OptionalPart(zip, "xl/sharedStrings.xml")?.Root?.Elements(S + "si")
            .Select(si => string.Concat(si.Descendants(S + "t").Select(t => t.Value))).ToList() ?? [];
        var styles = OfficeReader.OptionalPart(zip, "xl/styles.xml")?.Root;
        var fonts = styles?.Element(S + "fonts")?.Elements(S + "font").ToList() ?? [];
        var formats = styles?.Element(S + "cellXfs")?.Elements(S + "xf").ToList() ?? [];
        var rels = OfficeReader.Relationships(zip, "xl/workbook.xml");

        var paragraphs = new List<string>();
        var spans = new List<TextSpan>();
        var tables = new List<BenchTable>();
        var workbook = OfficeReader.Part(zip, "xl/workbook.xml").Root!;
        var sheetIndex = -1;
        foreach (var sheet in workbook.Element(S + "sheets")?.Elements(S + "sheet") ?? [])
        {
            sheetIndex++;
            var sheetPart = rels[(string)sheet.Attribute(R + "id")!];
            var worksheet = OfficeReader.Part(zip, sheetPart).Root!;
            var items = new List<(int Row, int Column, string Text, IReadOnlyList<TextSpan> Spans, bool IsCell)>();
            foreach (var cell in worksheet.Element(S + "sheetData")?.Elements(S + "row").SelectMany(r => r.Elements(S + "c")) ?? [])
            {
                var text = TextMetric.Normalize((string?)cell.Attribute("t") switch
                {
                    "s" => shared.ElementAtOrDefault((int)OfficeReader.Number((string?)cell.Element(S + "v"))) ?? "",
                    "inlineStr" => string.Concat(cell.Descendants(S + "t").Select(t => t.Value)),
                    _ => (string?)cell.Element(S + "v") ?? "",
                });
                if (text.Length == 0) continue;
                var xf = formats.ElementAtOrDefault((int)OfficeReader.Number((string?)cell.Attribute("s")));
                var font = fonts.ElementAtOrDefault((int)OfficeReader.Number((string?)xf?.Attribute("fontId")));
                var (row, column) = CellReference((string?)cell.Attribute("r"));
                items.Add((row, column, text, [new TextSpan(
                    text,
                    (string?)font?.Element(S + "name")?.Attribute("val") ?? "",
                    font?.Element(S + "sz") is { } sz ? OfficeReader.Number((string?)sz.Attribute("val")) : 11,
                    font?.Element(S + "b") is { } b && (string?)b.Attribute("val") is null or "1" or "true",
                    font?.Element(S + "i") is { } i && (string?)i.Attribute("val") is null or "1" or "true",
                    OfficeReader.Hex((string?)font?.Element(S + "color")?.Attribute("rgb")))], true));
            }

            var sheetRels = OfficeReader.Relationships(zip, sheetPart);
            foreach (var drawing in worksheet.Elements(S + "drawing"))
            {
                if (!sheetRels.TryGetValue((string?)drawing.Attribute(R + "id") ?? "", out var drawingPart)) continue;
                foreach (var anchor in OfficeReader.Part(zip, drawingPart).Root?.Elements() ?? [])
                {
                    var body = anchor.Descendants(X + "txBody").FirstOrDefault();
                    if (body is null) continue;
                    var text = string.Join(' ', body.Elements(A + "p").Select(PptxReader.Text).Where(t => t.Length > 0));
                    if (text.Length == 0) continue;
                    var from = anchor.Element(X + "from");
                    items.Add(((int)OfficeReader.Number((string?)from?.Element(X + "row")), (int)OfficeReader.Number((string?)from?.Element(X + "col")),
                        text, [.. body.Descendants(A + "r").Select(PptxReader.Span).OfType<TextSpan>()], false));
                }
            }

            var cells = items.Where(i => i.IsCell)
                .ToDictionary(i => (i.Row, i.Column), i => i.Text);
            var merges = (worksheet.Element(S + "mergeCells")?.Elements(S + "mergeCell") ?? [])
                .Select(m => ((string?)m.Attribute("ref") ?? "").Split(':'))
                .Where(r => r.Length == 2)
                .Select(r => (From: CellReference(r[0]), To: CellReference(r[1])))
                .ToList();
            tables.AddRange(DetectTables(sheetIndex, cells, merges));

            foreach (var item in items.OrderBy(i => i.Row).ThenBy(i => i.Column))
            {
                paragraphs.Add(item.Text);
                spans.AddRange(item.Spans);
            }
        }
        return new BenchDocument { Paragraphs = paragraphs, Spans = spans, Tables = tables };
    }

    /// <summary>
    /// A spreadsheet has no table objects, so tables are found the way a reader sees them: a run of at least two
    /// consecutive rows that each hold two or more filled cells (a merged cell counts once) becomes one table over the
    /// columns those rows use. Merged cells become row/column spans; cells covered by a merge are left out.
    /// </summary>
    internal static IReadOnlyList<BenchTable> DetectTables(int page, IReadOnlyDictionary<(int Row, int Column), string> cells,
        IReadOnlyList<((int Row, int Column) From, (int Row, int Column) To)> merges)
    {
        var covered = new HashSet<(int, int)>();
        var spanOf = new Dictionary<(int, int), (int Rows, int Columns)>();
        foreach (var (from, to) in merges)
        {
            spanOf[from] = (to.Row - from.Row + 1, to.Column - from.Column + 1);
            for (var r = from.Row; r <= to.Row; r++)
                for (var c = from.Column; c <= to.Column; c++)
                    if ((r, c) != from) covered.Add((r, c));
        }
        var rows = cells.Keys.Where(k => !covered.Contains(k)).GroupBy(k => k.Row)
            .Where(g => g.Count() >= 2).Select(g => g.Key).Order().ToList();

        var tables = new List<BenchTable>();
        for (var start = 0; start < rows.Count;)
        {
            var end = start;
            while (end + 1 < rows.Count && rows[end + 1] == rows[end] + 1) end++;
            if (end > start)
            {
                var keys = cells.Keys.Where(k => k.Row >= rows[start] && k.Row <= rows[end] && !covered.Contains(k)).ToList();
                var (first, last) = (keys.Min(k => k.Column), keys.Max(k => k.Column));
                var table = new List<IReadOnlyList<BenchCell>>();
                for (var r = rows[start]; r <= rows[end]; r++)
                {
                    var row = new List<BenchCell>();
                    for (var c = first; c <= last; c++)
                    {
                        if (covered.Contains((r, c))) continue;
                        var (rowSpan, colSpan) = spanOf.GetValueOrDefault((r, c), (1, 1));
                        row.Add(new BenchCell(cells.GetValueOrDefault((r, c), ""), Math.Min(rowSpan, rows[end] - r + 1), Math.Min(colSpan, last - c + 1)));
                    }
                    table.Add(row);
                }
                tables.Add(new BenchTable(page, table));
            }
            start = end + 1;
        }
        return tables;
    }

    /// <summary>"C12" → (11, 2), zero-based like the drawing anchors.</summary>
    internal static (int Row, int Column) CellReference(string? reference)
    {
        if (string.IsNullOrEmpty(reference)) return (0, 0);
        var column = 0;
        var i = 0;
        for (; i < reference.Length && char.IsAsciiLetter(reference[i]); i++) column = column * 26 + (char.ToUpperInvariant(reference[i]) - 'A' + 1);
        return ((int)OfficeReader.Number(reference[i..]) - 1, column - 1);
    }
}
