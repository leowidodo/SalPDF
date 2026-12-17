// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.IO.Compression;
using System.Text;
using SalPDF.Benchmark.Corpus;
using SalPDF.Benchmark.Gate;
using SalPDF.Benchmark.Readers;
using SalPDF.Benchmark.Scoring;
using Xunit;

namespace SalPDF.Benchmark.Tests;

public sealed class ReaderTests : IDisposable
{
    private const string Rels = "http://schemas.openxmlformats.org/package/2006/relationships";
    private const string WNs = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private readonly string _dir = Directory.CreateTempSubdirectory("salpdf-readers-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private string Zip(string name, params (string Part, string Xml)[] parts)
    {
        var path = Path.Combine(_dir, name);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (part, xml) in parts)
        {
            using var writer = new StreamWriter(zip.CreateEntry(part).Open(), new UTF8Encoding(false));
            writer.Write(xml);
        }
        return path;
    }

    private static string Run(string text, string extra = "") =>
        $"<w:r><w:rPr><w:rFonts w:ascii=\"Arial\"/>{extra}<w:sz w:val=\"20\"/></w:rPr><w:t xml:space=\"preserve\">{text}</w:t></w:r>";

    [Fact]
    public void DocxTextBoxesBecomePositionedParagraphs()
    {
        var shape = "<w:p><w:r><w:pict><v:shape xmlns:v=\"urn:schemas-microsoft-com:vml\" style=\"position:absolute;margin-left:56.00pt;margin-top:100pt;width:200pt;height:20pt\">" +
            $"<v:textbox><w:txbxContent><w:p>{Run("Hello ")}{Run("world", "<w:b/><w:color w:val=\"FF0000\"/>")}</w:p><w:p>{Run("again")}</w:p></w:txbxContent></v:textbox></v:shape></w:pict></w:r></w:p>";
        var path = Zip("a.docx", ("word/document.xml",
            $"<w:document xmlns:w=\"{WNs}\"><w:body>{shape}<w:p>{Run("Flowing text")}</w:p><w:sectPr><w:pgSz w:w=\"11900\" w:h=\"16840\"/></w:sectPr></w:body></w:document>"));

        var doc = OfficeReader.Read(path);
        Assert.Equal(["Hello world again", "Flowing text"], doc.Paragraphs);
        var page = Assert.Single(doc.Layout!);
        Assert.Equal(595, page.Width);
        Assert.Equal(new LayoutBlock(BlockType.Paragraph, 56, 100, 200, 20), Assert.Single(page.Blocks));
        Assert.Equal(new TextSpan("world", "Arial", 10, true, false, "#ff0000"), doc.Spans![1]);
    }

    [Fact]
    public void DocxIsReadAsWordShowsIt_WithHeadersNumbersListsAndNotes()
    {
        static string Paragraph(string content, string properties = "") => $"<w:p><w:pPr>{properties}</w:pPr>{content}</w:p>";
        static string Section(string content) => $"<w:sectPr>{content}<w:pgSz w:w=\"11900\" w:h=\"16840\"/><w:pgNumType w:start=\"5\"/></w:sectPr>";
        const string item = "<w:numPr><w:ilvl w:val=\"0\"/><w:numId w:val=\"1\"/></w:numPr>";
        const string nil = "<w:tblBorders><w:top w:val=\"nil\"/><w:insideV w:val=\"nil\"/></w:tblBorders>";
        var body = Paragraph(Run("First"), item) + Paragraph(Run("Second") + "<w:r><w:footnoteReference w:id=\"3\"/></w:r>", item) +
            $"<w:tbl><w:tblPr>{nil}</w:tblPr><w:tr><w:tc>{Paragraph(Run("left one"))}{Paragraph(Run("left two"))}</w:tc><w:tc>{Paragraph(Run("right"))}</w:tc></w:tr></w:tbl>" +
            Paragraph(Run("goes on and infor").Replace("</w:r>", "<w:softHyphen/><w:t>mation</w:t></w:r>", StringComparison.Ordinal) + Run("next").Replace("<w:t ", "<w:lastRenderedPageBreak/><w:t ", StringComparison.Ordinal)) +
            Section("<w:headerReference w:type=\"default\" r:id=\"h\"/><w:footerReference w:type=\"default\" r:id=\"f\"/>");
        const string r = "xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"";
        var path = Zip("w.docx",
            ("word/document.xml", $"<w:document xmlns:w=\"{WNs}\" {r}><w:body>{body}</w:body></w:document>"),
            ("word/_rels/document.xml.rels", "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"h\" Type=\"x\" Target=\"header1.xml\"/><Relationship Id=\"f\" Type=\"x\" Target=\"/word/footer1.xml\"/></Relationships>"),
            ("word/header1.xml", $"<w:hdr xmlns:w=\"{WNs}\">{Paragraph(Run("Report"))}</w:hdr>"),
            ("word/footer1.xml", $"<w:ftr xmlns:w=\"{WNs}\"><w:p>{Run("Page ")}<w:fldSimple w:instr=\" PAGE \">{Run("1")}</w:fldSimple></w:p></w:ftr>"),
            ("word/footnotes.xml", $"<w:footnotes xmlns:w=\"{WNs}\"><w:footnote w:type=\"separator\" w:id=\"-1\">{Paragraph("")}</w:footnote><w:footnote w:id=\"3\"><w:p><w:r><w:footnoteRef/></w:r>{Run(" The note")}</w:p></w:footnote></w:footnotes>"),
            ("word/numbering.xml", $"<w:numbering xmlns:w=\"{WNs}\"><w:abstractNum w:abstractNumId=\"0\"><w:lvl w:ilvl=\"0\"><w:start w:val=\"3\"/><w:numFmt w:val=\"decimal\"/><w:lvlText w:val=\"%1.\"/></w:lvl></w:abstractNum><w:num w:numId=\"1\"><w:abstractNumId w:val=\"0\"/></w:num></w:numbering>"));

        var doc = DocxReader.Read(path);
        Assert.Equal(["Report", "3. First", "4. Second1", "left one", "left two", "right", "goes on and information", "1 The note", "Page 5", "Report", "next", "Page 6"], doc.Paragraphs);
        Assert.Empty(doc.Tables!);
        Assert.Equal(2, doc.Layout!.Count);
    }

    [Fact]
    public void DocxCellsAreReadInTheOrderWordShowsThem()
    {
        static string P(string text) => $"<w:p>{Run(text)}</w:p>";
        static string Borders(string value) => $"<w:tblPr><w:tblBorders><w:top w:val=\"{value}\"/><w:insideV w:val=\"{value}\"/></w:tblBorders></w:tblPr>";
        // A box with lines inside the right part of a row that only puts two parts side by side; text around it.
        var box = $"<w:tbl>{Borders("single")}<w:tr><w:tc>{P("in")}</w:tc><w:tc>{P("box")}</w:tc></w:tr></w:tbl>";
        var layout = $"<w:tbl>{Borders("nil")}<w:tr><w:tc>{P("Left one")}{P("Left two")}</w:tc><w:tc>{P("Above")}{box}{P("Below")}</w:tc></w:tr></w:tbl>";
        // A real table (two rows) with a table in a cell: the text after the inner table comes after it.
        var grid = $"<w:tbl>{Borders("single")}<w:tr><w:tc>{P("Head")}{box}{P("Tail")}</w:tc></w:tr><w:tr><w:tc>{P("Next")}</w:tc></w:tr></w:tbl>";
        var path = Zip("c.docx", ("word/document.xml", $"<w:document xmlns:w=\"{WNs}\"><w:body>{layout}{grid}</w:body></w:document>"));

        var doc = DocxReader.Read(path);
        Assert.Equal(["Left one", "Left two", "Above", "in", "box", "Below", "Head", "in", "box", "Tail", "Next"], doc.Paragraphs);
    }

    [Fact]
    public void DocxTablesKeepSpans()
    {
        static string Cell(string text, string props = "") => $"<w:tc><w:tcPr>{props}</w:tcPr><w:p>{Run(text)}</w:p></w:tc>";
        var table = "<w:tbl>" +
            $"<w:tr>{Cell("Head", "<w:gridSpan w:val=\"2\"/>")}{Cell("Tall", "<w:vMerge w:val=\"restart\"/>")}</w:tr>" +
            $"<w:tr>{Cell("a")}{Cell("b")}{Cell("", "<w:vMerge/>")}</w:tr></w:tbl>";
        var path = Zip("t.docx", ("word/document.xml", $"<w:document xmlns:w=\"{WNs}\"><w:body>{table}</w:body></w:document>"));

        var doc = DocxReader.Read(path);
        var t = Assert.Single(doc.Tables!);
        Assert.Equal([new BenchCell("Head", 1, 2), new BenchCell("Tall", 2, 1)], t.Rows[0]);
        Assert.Equal([new BenchCell("a"), new BenchCell("b")], t.Rows[1]);
        Assert.Equal(["Head", "Tall", "a", "b"], doc.Paragraphs);
    }

    [Fact]
    public void DocxPageBackgroundIsNotAnImageBlock()
    {
        static string Anchor(long x, long y, long cx, long cy) =>
            "<w:p><w:r><w:drawing><wp:anchor xmlns:wp=\"http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing\">" +
            $"<wp:positionH><wp:posOffset>{x}</wp:posOffset></wp:positionH><wp:positionV><wp:posOffset>{y}</wp:posOffset></wp:positionV>" +
            $"<wp:extent cx=\"{cx}\" cy=\"{cy}\"/></wp:anchor></w:drawing></w:r></w:p>";
        var path = Zip("b.docx", ("word/document.xml",
            $"<w:document xmlns:w=\"{WNs}\"><w:body>{Anchor(0, 0, 7556500, 10693400)}{Anchor(127000, 254000, 1270000, 635000)}" +
            "<w:sectPr><w:pgSz w:w=\"11900\" w:h=\"16840\"/></w:sectPr></w:body></w:document>"));
        Assert.Equal(new LayoutBlock(BlockType.Image, 10, 20, 100, 50), Assert.Single(DocxReader.Read(path).Layout![0].Blocks));
    }

    [Fact]
    public void DocxSectionBreaksStartNewPages()
    {
        var path = Zip("p.docx", ("word/document.xml",
            $"<w:document xmlns:w=\"{WNs}\"><w:body><w:p><w:pPr><w:sectPr><w:pgSz w:w=\"12240\" w:h=\"15840\"/></w:sectPr></w:pPr>{Run("one")}</w:p>" +
            $"<w:p>{Run("two")}</w:p><w:sectPr><w:pgSz w:w=\"15840\" w:h=\"12240\"/></w:sectPr></w:body></w:document>"));
        var layout = DocxReader.Read(path).Layout!;
        Assert.Equal([(612.0, 792.0), (792.0, 612.0)], layout.Select(p => (p.Width, p.Height)));
    }

    [Fact]
    public void DocxContinuousSectionBreaksStayOnThePage()
    {
        // Page one ends in a section of two columns; the section after it is continuous, so its text is still on page one.
        var path = Zip("c.docx", ("word/document.xml",
            $"<w:document xmlns:w=\"{WNs}\"><w:body><w:p><w:pPr><w:sectPr><w:pgSz w:w=\"12240\" w:h=\"15840\"/></w:sectPr></w:pPr>{Run("title")}</w:p>" +
            $"<w:p><w:pPr><w:sectPr><w:type w:val=\"continuous\"/><w:pgSz w:w=\"12240\" w:h=\"15840\"/><w:cols w:num=\"2\"/></w:sectPr></w:pPr>{Run("left")}</w:p>" +
            $"<w:p>{Run("after")}</w:p><w:sectPr><w:type w:val=\"continuous\"/><w:pgSz w:w=\"12240\" w:h=\"15840\"/></w:sectPr></w:body></w:document>"));
        var layout = DocxReader.Read(path).Layout!;
        Assert.Equal((612.0, 792.0), (Assert.Single(layout).Width, layout[0].Height));
    }

    [Theory]
    [InlineData("position:absolute;margin-left:1in;margin-top:10pt;width:96px;height:2pt", 72, 10, 72, 2)]
    [InlineData("margin-left:5;margin-top:6;width:7;height:8", 5, 6, 7, 8)]
    public void VmlStylesAreReadInPoints(string style, double x, double y, double w, double h) =>
        Assert.Equal(new LayoutBlock(BlockType.Paragraph, x, y, w, h), DocxReader.VmlBox(style));

    [Fact]
    public void PptxReadsSlidesShapesAndTables()
    {
        const string a = "http://schemas.openxmlformats.org/drawingml/2006/main";
        const string p = "http://schemas.openxmlformats.org/presentationml/2006/main";
        const string r = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        var slide = $"<p:sld xmlns:p=\"{p}\" xmlns:a=\"{a}\"><p:cSld><p:spTree>" +
            "<p:sp><p:spPr><a:xfrm><a:off x=\"127000\" y=\"254000\"/><a:ext cx=\"1270000\" cy=\"381000\"/></a:xfrm></p:spPr>" +
            "<p:txBody><a:p><a:r><a:rPr sz=\"1400\" b=\"1\"><a:solidFill><a:srgbClr val=\"1F3A93\"/></a:solidFill><a:latin typeface=\"Arial\"/></a:rPr><a:t>Title</a:t></a:r></a:p></p:txBody></p:sp>" +
            "<p:graphicFrame><p:xfrm><a:off x=\"0\" y=\"1270000\"/><a:ext cx=\"2540000\" cy=\"1270000\"/></p:xfrm><a:graphic><a:graphicData><a:tbl>" +
            "<a:tr><a:tc gridSpan=\"2\"><a:txBody><a:p><a:r><a:t>H</a:t></a:r></a:p></a:txBody></a:tc><a:tc hMerge=\"1\"/></a:tr>" +
            "<a:tr><a:tc><a:txBody><a:p><a:r><a:t>x</a:t></a:r></a:p></a:txBody></a:tc><a:tc><a:txBody><a:p><a:r><a:t>y</a:t></a:r></a:p></a:txBody></a:tc></a:tr>" +
            "</a:tbl></a:graphicData></a:graphic></p:graphicFrame></p:spTree></p:cSld></p:sld>";
        var path = Zip("s.pptx",
            ("ppt/presentation.xml", $"<p:presentation xmlns:p=\"{p}\" xmlns:r=\"{r}\"><p:sldIdLst><p:sldId id=\"256\" r:id=\"rId1\"/></p:sldIdLst><p:sldSz cx=\"7556500\" cy=\"10693400\"/></p:presentation>"),
            ("ppt/_rels/presentation.xml.rels", $"<Relationships xmlns=\"{Rels}\"><Relationship Id=\"rId1\" Target=\"slides/slide1.xml\"/></Relationships>"),
            ("ppt/slides/slide1.xml", slide));

        var doc = PptxReader.Read(path);
        Assert.Equal(["Title", "H", "x", "y"], doc.Paragraphs);
        var page = Assert.Single(doc.Layout!);
        Assert.Equal(595, page.Width);
        Assert.Equal([new LayoutBlock(BlockType.Paragraph, 10, 20, 100, 30), new LayoutBlock(BlockType.Table, 0, 100, 200, 100)], page.Blocks);
        Assert.Equal([new BenchCell("H", 1, 2)], Assert.Single(doc.Tables!).Rows[0]);
        Assert.Equal(new TextSpan("Title", "Arial", 14, true, false, "#1f3a93"), doc.Spans![0]);
    }

    [Fact]
    public void XlsxOrdersCellsAndShapesByPosition()
    {
        const string s = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        const string r = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        const string xdr = "http://schemas.openxmlformats.org/drawingml/2006/spreadsheetDrawing";
        const string a = "http://schemas.openxmlformats.org/drawingml/2006/main";
        var path = Zip("w.xlsx",
            ("xl/workbook.xml", $"<workbook xmlns=\"{s}\" xmlns:r=\"{r}\"><sheets><sheet name=\"1\" sheetId=\"1\" r:id=\"rId1\"/></sheets></workbook>"),
            ("xl/_rels/workbook.xml.rels", $"<Relationships xmlns=\"{Rels}\"><Relationship Id=\"rId1\" Target=\"worksheets/sheet1.xml\"/></Relationships>"),
            ("xl/sharedStrings.xml", $"<sst xmlns=\"{s}\"><si><t>Second</t></si></sst>"),
            ("xl/styles.xml", $"<styleSheet xmlns=\"{s}\"><fonts><font><sz val=\"11\"/><name val=\"Calibri\"/></font><font><b/><sz val=\"12\"/><color rgb=\"FF102030\"/><name val=\"Arial\"/></font></fonts><cellXfs><xf fontId=\"0\"/><xf fontId=\"1\"/></cellXfs></styleSheet>"),
            ("xl/worksheets/sheet1.xml", $"<worksheet xmlns=\"{s}\" xmlns:r=\"{r}\"><sheetData><row r=\"5\"><c r=\"B5\" t=\"s\" s=\"1\"><v>0</v></c><c r=\"C5\"><v>42</v></c></row></sheetData><drawing r:id=\"rId9\"/></worksheet>"),
            ("xl/worksheets/_rels/sheet1.xml.rels", $"<Relationships xmlns=\"{Rels}\"><Relationship Id=\"rId9\" Target=\"../drawings/drawing1.xml\"/></Relationships>"),
            ("xl/drawings/drawing1.xml", $"<xdr:wsDr xmlns:xdr=\"{xdr}\" xmlns:a=\"{a}\"><xdr:twoCellAnchor><xdr:from><xdr:col>3</xdr:col><xdr:row>0</xdr:row></xdr:from><xdr:sp><xdr:txBody><a:p><a:r><a:rPr sz=\"1600\"/><a:t>First</a:t></a:r></a:p></xdr:txBody></xdr:sp></xdr:twoCellAnchor></xdr:wsDr>"));

        var doc = XlsxReader.Read(path);
        Assert.Equal(["First", "Second", "42"], doc.Paragraphs);
        Assert.Equal(new TextSpan("Second", "Arial", 12, true, false, "#102030"), doc.Spans![1]);
        Assert.Null(doc.Layout);
    }

    [Fact]
    public void XlsxTablesAreRunsOfRowsWithTwoOrMoreCells()
    {
        var cells = new Dictionary<(int Row, int Column), string>
        {
            [(0, 0)] = "Title",                                       // one cell: a heading, not a table row
            [(2, 0)] = "Head", [(2, 1)] = "",                          // merged A3:B3 → one cell spanning 2
            [(2, 2)] = "Qty",
            [(3, 0)] = "a", [(3, 1)] = "b", [(3, 2)] = "1",
            [(4, 0)] = "c", [(4, 2)] = "2",                            // gap at B5 stays an empty cell
            [(6, 0)] = "x", [(6, 1)] = "y",                            // lone row after an empty row: no table
        };
        var tables = XlsxReader.DetectTables(0, cells, [((2, 0), (2, 1))]);

        var table = Assert.Single(tables);
        Assert.Equal([new BenchCell("Head", 1, 2), new BenchCell("Qty")], table.Rows[0]);
        Assert.Equal(["a", "b", "1"], table.Rows[1].Select(c => c.Text));
        Assert.Equal(["c", "", "2"], table.Rows[2].Select(c => c.Text));
    }

    [Theory]
    [InlineData("A1", 0, 0)]
    [InlineData("AB12", 11, 27)]
    public void CellReferencesAreZeroBased(string reference, int row, int column) =>
        Assert.Equal((row, column), XlsxReader.CellReference(reference));

    [Fact]
    public void LegacyOutputIsScoredButNeverGatedOrAveraged()
    {
        var corpus = Path.Combine(_dir, "corpus");
        var document = Assert.Single(new CorpusGenerator((t, _, size) => t.Length * size * 0.5).Generate(corpus, 1), d => d.Category == "letter");
        var golden = CorpusStore.ReadGolden(document);
        var legacy = Directory.CreateDirectory(Path.Combine(document.Directory, "legacy")).FullName;
        // A docx with exactly the golden paragraphs as flowing text, and a recorded 0.28 failure for pptx.
        File.Copy(Zip("legacy.docx", ("word/document.xml", $"<w:document xmlns:w=\"{WNs}\"><w:body>" +
            string.Concat(golden.Paragraphs.Select(p => $"<w:p>{Run(System.Security.SecurityElement.Escape(p))}</w:p>")) + "</w:body></w:document>")),
            Path.Combine(legacy, "output.docx"));
        File.WriteAllText(Path.Combine(legacy, "legacy.json"), "{\"errors\":{\"pptx\":\"InvalidOperationException: x\"}}");

        var weights = new MetricWeights(new()
        {
            ["docx"] = new() { ["text"] = 1 },
            ["pptx"] = new() { ["text"] = 1 },
        });
        var results = new BenchmarkRunner([], weights).Run([document], Path.Combine(_dir, "out"), new Dictionary<string, string>(), TextWriter.Null,
            TestContext.Current.CancellationToken);

        Assert.Equal(new Dictionary<string, double> { [Metrics.Legacy] = 1 }, results.Documents[document.Id]["docx"]);
        Assert.Equal(0, results.Documents[document.Id]["pptx"][Metrics.Legacy]);
        Assert.Empty(results.Categories);
        var report = RegressionGate.Evaluate(Ratchet.Apply(new ScoreSheet(), results), results);
        Assert.True(report.Passed);
        Assert.Empty(report.Changes);
        var markdown = GateReportWriter.Write(report, results, results, []);
        Assert.Contains("| letter | docx | 1 | – | – |", markdown, StringComparison.Ordinal);
    }
}
