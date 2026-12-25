// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.Versioning;
using SalPDF.Conversion;
using SalPDF.Engine.MuPdf;
using Xunit;

namespace SalPDF.Desktop.Tests;

/// <summary>Office → PDF with the Microsoft Office of this computer; skipped where it is not installed (as on GitHub).</summary>
[SupportedOSPlatform("windows")]
public sealed class OfficeToPdfTests : IDisposable
{
    private const string Relationships = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private readonly string _temp = Directory.CreateTempSubdirectory("salpdf-office-test-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_temp, recursive: true); }
        catch (IOException) { }
    }

    [Fact]
    public async Task Workbook_KeepsItsColumnsTogether_ItsPaper_AndItsHiddenSheets()
    {
        var wide = Enumerable.Range(1, 40).Select(r => Enumerable.Range(1, 16).Select(c => $"K{c}R{r}").ToArray()).ToArray();
        const string A4 = """<pageSetup paperSize="9"/>""";
        var input = Workbook(("Lebar", wide, A4, ""), ("Kecil", [["Nama", "Nilai"]], A4, ""), ("Rahasia", [["TERSEMBUNYI"]], A4, """ state="hidden" """),
            ("Diatur", wide, """<pageSetup paperSize="9" scale="90"/>""", ""));

        var pages = await ConvertAsync(input, "EXCEL");

        // All 16 columns on one page turned sideways; the small sheet upright; the sheet with a scale of its own as it says.
        Assert.Contains("K1R1", pages[0].Text, StringComparison.Ordinal);
        Assert.Contains("K16R1", pages[0].Text, StringComparison.Ordinal);
        Assert.Equal((842, 595), (pages[0].Width, pages[0].Height));
        var small = Assert.Single(pages, p => p.Text.Contains("Nama", StringComparison.Ordinal));
        Assert.Equal((595, 842), (small.Width, small.Height));
        Assert.DoesNotContain(pages, p => p.Text.Contains("TERSEMBUNYI", StringComparison.Ordinal));
        Assert.Equal((595, 842), (pages[^1].Width, pages[^1].Height));
        Assert.DoesNotContain("K1R1", pages[^1].Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Document_KeepsItsPagesAndHeadings_WithoutComments()
    {
        const string Word = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        static string Paragraph(string text, string style = "") =>
            $"""<w:p>{(style.Length > 0 ? $"""<w:pPr><w:pStyle w:val="{style}"/></w:pPr>""" : "")}<w:r><w:t>{text}</w:t></w:r></w:p>""";
        var input = Package("letter.docx", "word/document.xml", "wordprocessingml.document.main",
            [("word/styles.xml", "wordprocessingml.styles", "styles",
                $"""<w:styles xmlns:w="{Word}"><w:style w:type="paragraph" w:styleId="Heading1"><w:name w:val="heading 1"/><w:pPr><w:outlineLvl w:val="0"/></w:pPr></w:style></w:styles>"""),
             ("word/comments.xml", "wordprocessingml.comments", "comments",
                $"""<w:comments xmlns:w="{Word}"><w:comment w:id="0" w:author="A">{Paragraph("KOMENTAR")}</w:comment></w:comments>""")],
            $"""
            <w:document xmlns:w="{Word}"><w:body>{Paragraph("Pendahuluan", "Heading1")}{Paragraph("Isi surat contoh.")}
            <w:p><w:r><w:t>Dengan catatan</w:t></w:r><w:r><w:commentReference w:id="0"/></w:r></w:p>
            <w:p><w:r><w:br w:type="page"/></w:r></w:p>{Paragraph("Penutup", "Heading1")}
            <w:sectPr><w:pgSz w:w="11906" w:h="16838"/></w:sectPr></w:body></w:document>
            """);

        var pages = await ConvertAsync(input, "WINWORD", pdf => Assert.Equal(["Pendahuluan", "Penutup"], pdf.GetOutline().Select(o => o.Title)));

        Assert.Equal(2, pages.Count);
        Assert.Equal((595, 842), (pages[0].Width, pages[0].Height));
        Assert.Contains("Isi surat contoh.", pages[0].Text, StringComparison.Ordinal);
        Assert.Contains("Penutup", pages[1].Text, StringComparison.Ordinal);
        Assert.DoesNotContain(pages, p => p.Text.Contains("KOMENTAR", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Slides_BecomePages()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "SalPDF.sln"))) root = root.Parent;
        var input = Path.Combine(root!.FullName, "tests", "corpus", "report", "report-01", "legacy", "output.pptx"); // synthetic

        var pages = await ConvertAsync(input, "POWERPNT");

        Assert.Contains("Pengujian laporan sistem program", Assert.Single(pages).Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task OfficeThatTakesTooLong_IsEnded_AndLeavesNothing()
    {
        Need(".xlsx");
        var before = Running("EXCEL");
        var output = Path.Combine(_temp, "late.pdf");
        using var engine = new MuPdfEngine();

        await Assert.ThrowsAsync<TimeoutException>(() => OfficeToPdf.ConvertAsync([new OfficeComConverter { Limit = TimeSpan.FromMilliseconds(300) }],
            engine, Workbook(("Satu", [["1"]], "", "")), output, TestContext.Current.CancellationToken));

        Assert.False(File.Exists(output));
        await AssertEndedAsync("EXCEL", before);
    }

    // ---------------------------------------------------------------- helpers

    private static void Need(string extension)
    {
        if (!OperatingSystem.IsWindows() || !new OfficeComConverter().CanConvert(extension)) Assert.Skip("Microsoft Office is not installed.");
        if (!MuPdfEngine.IsAvailable) Assert.Skip("MuPDF is not built.");
    }

    private async Task<IReadOnlyList<(string Text, int Width, int Height)>> ConvertAsync(string input, string process, Action<Engine.IPdfDocument>? check = null)
    {
        Need(Path.GetExtension(input));
        var before = Running(process);
        var output = Path.Combine(_temp, "out.pdf");
        using var engine = new MuPdfEngine();
        await OfficeToPdf.ConvertAsync([new OfficeComConverter()], engine, input, output, TestContext.Current.CancellationToken);
        await AssertEndedAsync(process, before);
        using var pdf = engine.Open(output);
        check?.Invoke(pdf);
        return [.. Enumerable.Range(0, pdf.PageCount).Select(i =>
            (pdf.ExtractText(i).GetText(), (int)Math.Round(pdf.GetPageSize(i).Width), (int)Math.Round(pdf.GetPageSize(i).Height)))];
    }

    private static HashSet<int> Running(string name) => [.. Process.GetProcessesByName(name).Select(p => p.Id)];

    /// <summary>The Office program that was started for the conversion ends, a few seconds later at most.</summary>
    private static async Task AssertEndedAsync(string name, HashSet<int> before)
    {
        for (var i = 0; i < 60 && !Running(name).IsSubsetOf(before); i++) await Task.Delay(250, TestContext.Current.CancellationToken);
        Assert.Subset(before, Running(name));
    }

    private string Workbook(params (string Name, string[][] Rows, string Tail, string State)[] sheets)
    {
        const string Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        var parts = sheets.Select((sheet, i) => ($"xl/worksheets/sheet{i + 1}.xml", "spreadsheetml.worksheet", "worksheet",
            $"""<worksheet xmlns="{Main}"><sheetData>{string.Concat(sheet.Rows.Select(row =>
                $"<row>{string.Concat(row.Select(text => $"""<c t="inlineStr"><is><t>{text}</t></is></c>"""))}</row>"))}</sheetData>{sheet.Tail}</worksheet>""")).ToArray();
        return Package("book.xlsx", "xl/workbook.xml", "spreadsheetml.sheet.main", parts,
            $"""<workbook xmlns="{Main}" xmlns:r="{Relationships}"><sheets>{string.Concat(sheets.Select((sheet, i) =>
                $"""<sheet name="{sheet.Name}" sheetId="{i + 1}" r:id="rId{i + 1}"{sheet.State}/>"""))}</sheets></workbook>""");
    }

    /// <summary>An Office file: its main part and the parts that one refers to.</summary>
    private string Package(string name, string mainPart, string mainType, (string Path, string Type, string Relation, string Xml)[] parts, string mainXml)
    {
        const string Types = "application/vnd.openxmlformats-officedocument.";
        const string Packages = "http://schemas.openxmlformats.org/package/2006/";
        var path = Path.Combine(_temp, name);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        void Write(string part, string xml)
        {
            using var writer = new StreamWriter(zip.CreateEntry(part).Open());
            writer.Write(xml);
        }
        var folder = Path.GetDirectoryName(mainPart)!;
        Write("[Content_Types].xml", $"""
            <Types xmlns="{Packages}content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
            <Override PartName="/{mainPart}" ContentType="{Types}{mainType}+xml"/>{string.Concat(parts.Select(p =>
                $"""<Override PartName="/{p.Path}" ContentType="{Types}{p.Type}+xml"/>"""))}</Types>
            """);
        Write("_rels/.rels", $"""<Relationships xmlns="{Packages}relationships"><Relationship Id="rId1" Type="{Relationships}/officeDocument" Target="{mainPart}"/></Relationships>""");
        Write($"{folder}/_rels/{Path.GetFileName(mainPart)}.rels", $"""
            <Relationships xmlns="{Packages}relationships">{string.Concat(parts.Select((p, i) =>
                $"""<Relationship Id="rId{i + 1}" Type="{Relationships}/{p.Relation}" Target="{p.Path[(folder.Length + 1)..]}"/>"""))}</Relationships>
            """);
        foreach (var part in parts) Write(part.Path, part.Xml);
        Write(mainPart, mainXml);
        return path;
    }
}
