// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using DocumentFormat.OpenXml.Packaging;
using SalPDF.Conversion.Exact.Excel;
using SalPDF.Conversion.Exact.Support;
using SalPDF.Core;
using SalPDF.Core.Editing;
using SalPDF.Engine.MuPdf;
using Xunit;
using S = DocumentFormat.OpenXml.Spreadsheet;

namespace SalPDF.Conversion.Tests;

/// <summary>Excel "data tables" (<see cref="ExcelLayout.DataTables"/>): every value of the page in a cell of its own.</summary>
public sealed class ExcelTableGridTests : IDisposable
{
    private const double PageWidth = 600, PageHeight = 800;
    private readonly string _temp = Directory.CreateTempSubdirectory("salpdf-xls-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_temp, recursive: true); }
        catch (IOException) { }
    }

    private static ExcelText Word(string text, double left, double top, double right, double bottom, double size = 8) =>
        new(text, left / PageWidth, top / PageHeight, (right - left) / PageWidth, (bottom - top) / PageHeight, "Arial", size, false, false, "000000");

    private static LineSegment Horizontal(double y, double x0, double x1) => new(true, y / PageHeight, x0 / PageWidth, x1 / PageWidth);
    private static LineSegment Vertical(double x, double y0, double y1) => new(false, x / PageWidth, y0 / PageHeight, y1 / PageHeight);

    private static ExcelPageLayout Page(IReadOnlyList<ExcelText> words, IReadOnlyList<LineSegment> rulings)
    {
        var pixels = new byte[60 * 80 * 4];
        Array.Fill(pixels, (byte)255);
        return new ExcelPageLayout(PageWidth, PageHeight, new RenderedPage(pixels, 60, 80, 240), words, [], []) { Rulings = rulings };
    }

    /// <summary>An invoice: a title, then a ruled table of a description column and an amount column.</summary>
    private static ExcelPageLayout Invoice() => Page(
        [
            Word("INVOICE", 270, 60, 330, 72, 12),
            Word("PRODUCT", 55, 105, 95, 113), Word("DESCRIPTION", 98, 105, 160, 113), Word("AMOUNT", 500, 105, 545, 113),
            Word("COMPONENT", 55, 125, 110, 133), Word("PART", 113, 125, 135, 133), Word("19,977.30", 505, 125, 545, 133),
            Word("ENGINE", 55, 145, 90, 153), Word("6.30", 528, 145, 545, 153),
        ],
        [
            Horizontal(100, 50, 550), Horizontal(120, 50, 550), Horizontal(160, 50, 550),
            Vertical(50, 100, 160), Vertical(300, 100, 160), Vertical(550, 100, 160),
        ]);

    private static ExcelGridCell Cell(ExcelTableGrid grid, string text) => Assert.Single(grid.Cells, cell => cell.Text == text);

    [Fact]
    public void EveryValue_IsOneCell_AndPhrasesStayWhole()
    {
        var grid = ExcelTableGrid.Build(Invoice());
        Assert.Equal(["INVOICE", "PRODUCT DESCRIPTION", "AMOUNT", "COMPONENT PART", "19,977.30", "ENGINE", "6.30"],
            grid.Cells.OrderBy(cell => cell.Row).ThenBy(cell => cell.Column).Select(cell => cell.Text));
        // One row per line of text.
        Assert.Equal(4, grid.Cells.Select(cell => cell.Row).Distinct().Count());
        // A column per start of a value, not a fine grid.
        Assert.True(grid.ColumnCount <= 4, $"{grid.ColumnCount} columns");
    }

    [Fact]
    public void ValuesInOneRuledColumn_ShareTheColumn()
    {
        var grid = ExcelTableGrid.Build(Invoice());
        Assert.Equal(Cell(grid, "PRODUCT DESCRIPTION").Column, Cell(grid, "COMPONENT PART").Column);
        var amount = Cell(grid, "AMOUNT");
        Assert.Equal(amount.Column, Cell(grid, "19,977.30").Column);
        Assert.Equal(amount.Column, Cell(grid, "6.30").Column);
        Assert.Equal(ExcelGridAlignment.Right, Cell(grid, "6.30").Alignment);
    }

    [Fact]
    public void Numbers_AreNumbers_InTheFormatOfThePdf()
    {
        var grid = ExcelTableGrid.Build(Invoice());
        Assert.Equal(new ExcelNumber("19977.30", "#,##0.00"), Cell(grid, "19,977.30").Number);
        Assert.Equal(new ExcelNumber("6.30", "0.00"), Cell(grid, "6.30").Number);
        Assert.Null(Cell(grid, "COMPONENT PART").Number);
    }

    [Fact]
    public void RuledLines_AreBorders()
    {
        var grid = ExcelTableGrid.Build(Invoice());
        var value = Cell(grid, "COMPONENT PART");
        var edges = grid.Borders[(value.Row, value.Column)];
        Assert.True(edges.HasFlag(ExcelEdges.Left) && edges.HasFlag(ExcelEdges.Top), edges.ToString());
        // The text fills its ruled box: the merged range ends at the box's right line.
        Assert.True(grid.Borders[(value.Row, value.EndColumn)].HasFlag(ExcelEdges.Right));
        var title = Cell(grid, "INVOICE");
        Assert.False(grid.Borders.ContainsKey((title.Row, title.Column)));
    }

    [Fact]
    public void RowsFitTheirText()
    {
        var grid = ExcelTableGrid.Build(Invoice());
        foreach (var cell in grid.Cells)
            Assert.True(grid.RowHeights[cell.Row] >= cell.Style.FontSize * 1.15 - 1e-9, cell.Text);
    }

    [Fact]
    public void ARuledLine_SeparatesWordsThatAreClose()
    {
        var grid = ExcelTableGrid.Build(Page(
            [Word("LEFT", 270, 105, 297, 113), Word("RIGHT", 303, 105, 330, 113)],
            [Horizontal(100, 200, 400), Horizontal(120, 200, 400), Vertical(200, 100, 120), Vertical(300, 100, 120), Vertical(400, 100, 120)]));
        Assert.Equal(2, grid.Cells.Count);
        Assert.NotEqual(Cell(grid, "LEFT").Column, Cell(grid, "RIGHT").Column);
    }

    [Fact]
    public void TextWrappedInARuledBox_StaysOneCell()
    {
        var grid = ExcelTableGrid.Build(Page(
            [
                Word("Perubahan", 55, 104, 100, 112), Word("capaian", 103, 104, 135, 112), Word("591.33", 270, 109, 295, 117),
                Word("layanan", 55, 114, 90, 122),
                Word("Kebijakan", 55, 134, 95, 142), Word("139.50", 270, 134, 295, 142),
            ],
            [
                Horizontal(100, 50, 300), Horizontal(126, 50, 300), Horizontal(146, 50, 300),
                Vertical(50, 100, 146), Vertical(200, 100, 146), Vertical(300, 100, 146),
            ]));
        var wrapped = Cell(grid, "Perubahan capaian\nlayanan");
        Assert.True(wrapped.EndRow > wrapped.Row);
        Assert.InRange(Cell(grid, "591.33").Row, wrapped.Row, wrapped.EndRow);
        Assert.Equal("Kebijakan", Assert.Single(grid.Cells, cell => cell.Row > wrapped.EndRow && cell.Column == wrapped.Column).Text);
    }

    [Fact]
    public void WideGaps_SeparateValues_InOneLine()
    {
        var grid = ExcelTableGrid.Build(Page(
            [Word("GROM,", 50, 100, 80, 108), Word("DRAIN", 83, 100, 110, 108), Word("HOLE", 113, 100, 140, 108), Word("10", 230, 100, 240, 108)], []));
        Assert.Equal(["GROM, DRAIN HOLE", "10"], grid.Cells.OrderBy(cell => cell.Column).Select(cell => cell.Text));
    }

    [Theory]
    [InlineData("19,977.30", false, "19977.30", "#,##0.00")]
    [InlineData("3,300", false, "3300", "#,##0")]
    [InlineData("979.230", false, "979.230", "0.000")]
    [InlineData("30", false, "30", null)]
    [InlineData("-6.30", false, "-6.30", "0.00")]
    [InlineData("1.234.567,89", true, "1234567.89", "#,##0.00")]
    [InlineData("12,5", true, "12.5", "0.0")]
    public void ParseNumber_Reads(string text, bool decimalComma, string value, string? format) =>
        Assert.Equal(new ExcelNumber(value, format), ExcelTableGrid.ParseNumber(text, decimalComma));

    [Theory]
    [InlineData("007")]
    [InlineData("0523-063S")]
    [InlineData("- 1")]
    [InlineData("1234567890123456")]
    [InlineData("13 SEP 2026")]
    public void ParseNumber_LeavesCodesAsText(string text) => Assert.Null(ExcelTableGrid.ParseNumber(text, false));

    [Theory]
    [InlineData("0.125", true)]
    [InlineData("0,125", false)]
    public void ParseNumber_NeverTakesALeadingZeroForThousands(string text, bool decimalComma) =>
        Assert.Null(ExcelTableGrid.ParseNumber(text, decimalComma));

    /// <summary>A page with the values below each other, right-aligned, one line of text each.</summary>
    private static ExcelPageLayout List(params string[] values) => Page(
        [.. values.Select((value, index) => Word(value, 500 - 4 * value.Length, 100 + 14 * index, 500, 108 + 14 * index))], []);

    private static ExcelNumberStyle Style(params string[] values) => Style([List(values)]);

    private static ExcelNumberStyle Style(ExcelPageLayout[] pages)
    {
        var last = pages[^1].Text.Select(word => new ExcelNumberText(word.Text, 0, 0, 0, 0));
        return ExcelTableGrid.Evidence(pages).Of(last);
    }

    [Theory]
    [InlineData("1.250,00", "12,50", "Total")]              // the numbers say it
    [InlineData("110.000", "1.250.000")]                    // several groups
    [InlineData("110.000", "0,125")]                        // no thousands after a zero
    [InlineData("110.000", "Rp 1.250.000")]                 // inside text
    [InlineData("110.000", "Rp85.000")]
    [InlineData("110.000", "Diskon 10,5%")]
    [InlineData("110.000", "Harga (Rp)", "7.500")]          // rupiah has no decimals
    [InlineData("1.1", "1.2", "1.3", "Rp", "110.000")]      // item numbers of a bill of quantities
    [InlineData("Uraian", "Harga", "110.000", "85.000")]    // the language
    [InlineData("110.000", "7.500", "500")]                 // a number below a thousand has no dot
    public void NumberStyle_Indonesian(params string[] values) => Assert.Equal(ExcelNumberStyle.DecimalComma, Style(values));

    [Theory]
    [InlineData("1,250.00", "12.50", "Total")]
    [InlineData("12.500", "0.125")]
    [InlineData("12.500", "1234.567")]
    [InlineData("12.500", "0.0625")]
    [InlineData("12.500", "Total: 1,250.50")]
    [InlineData("12.500", "Moisture 2.5 %")]
    [InlineData("12.500", "IDR 110,000")]                   // rupiah, written the English way
    [InlineData("12.500", "Harga (Rp)", "110,000")]
    [InlineData("12.500", "Berat", "3,300")]                // the comma groups thousands, so the dot does not
    [InlineData("Weight", "12.500", "8.250")]
    [InlineData("12.500", "1250")]                          // a number above a thousand has no separator
    [InlineData("Harga", "12.50", "110.000")]               // the numbers count more than the language
    public void NumberStyle_English(params string[] values) => Assert.Equal(ExcelNumberStyle.DecimalPoint, Style(values));

    [Theory]
    [InlineData("110.000", "85.000", "7.500")]
    [InlineData("Item", "Price", "110.000", "85.000")]      // English headers are common in Indonesian price lists
    [InlineData("Description", "Price", "110.000")]
    [InlineData("2026", "110.000", "85.000")]               // a year above the column is not one of its values
    [InlineData("12.05.2026", "110.000")]
    public void NumberStyle_Unclear(params string[] values) => Assert.Equal(ExcelNumberStyle.Unclear, Style(values));

    [Fact]
    public void NumberStyle_IsTakenFromTheWholeDocument_UnlessThePageSaysItItself()
    {
        Assert.Equal(ExcelNumberStyle.DecimalComma, Style([List("1.250.000"), List("110.000", "85.000")]));
        Assert.Equal(ExcelNumberStyle.DecimalPoint, Style([List("12.50"), List("110.000", "85.000")]));
        Assert.Equal(ExcelNumberStyle.DecimalPoint, Style([List("1.250.000", "10,5"), List("110.000", "0.125")]));
    }

    [Fact]
    public void IndonesianPriceList_HasPricesInThousands()
    {
        var grid = ExcelTableGrid.Build(Page(
            [Word("Harga", 55, 100, 80, 108), Word("Rp", 480, 100, 500, 108), Word("Semen", 55, 114, 85, 122), Word("110.000", 470, 114, 500, 122),
                Word("Paku", 55, 128, 75, 136), Word("7.500", 478, 128, 500, 136)], []));
        Assert.Equal(new ExcelNumber("110000", "#,##0"), Cell(grid, "110.000").Number);
        Assert.Equal(new ExcelNumber("7500", "#,##0"), Cell(grid, "7.500").Number);
    }

    [Fact]
    public void EnglishWeights_KeepTheirThreeDecimals()
    {
        var grid = ExcelTableGrid.Build(List("Weight", "12.500", "0.125"));
        Assert.Equal(new ExcelNumber("12.500", "0.000"), Cell(grid, "12.500").Number);
        Assert.Equal(new ExcelNumber("0.125", "0.000"), Cell(grid, "0.125").Number);
    }

    [Fact]
    public void UnclearNumbers_StayTextOnTheRight_EachInItsCell()
    {
        // One ruled box around the column, without lines between its values: they are not one wrapped text.
        var grid = ExcelTableGrid.Build(Page(
            [Word("110.000", 260, 104, 296, 112), Word("85.000", 265, 114, 296, 122), Word("40", 286, 160, 296, 168)],
            [Horizontal(100, 200, 300), Horizontal(180, 200, 300), Vertical(200, 100, 180), Vertical(300, 100, 180)]));
        foreach (var text in new[] { "110.000", "85.000" })
        {
            Assert.Null(Cell(grid, text).Number);
            Assert.Equal(ExcelGridAlignment.Right, Cell(grid, text).Alignment);
        }
        Assert.Equal(new ExcelNumber("40", null), Cell(grid, "40").Number); // too far away to be a value of the column
    }

    [Fact]
    public void Workbook_ReadsTheNumbersOfAPage_WithTheWholeDocument()
    {
        var path = Path.Combine(_temp, "prices.xlsx");
        foreach (var singleSheet in new[] { false, true })
        {
            ExcelTableWorkbookWriter.Write([List("110.000", "85.000"), List("1.250.000")], path, singleSheet);
            using var workbook = SpreadsheetDocument.Open(path, false);
            var numbers = workbook.WorkbookPart!.WorksheetParts.SelectMany(part => part.Worksheet!.Descendants<S.Cell>())
                .Where(cell => cell.DataType?.Value == S.CellValues.Number).Select(cell => cell.CellValue!.Text).ToHashSet();
            Assert.Equal(["110000", "85000", "1250000"], numbers);
        }
    }

    [Fact]
    public void Workbook_HasCellsNotTextBoxes()
    {
        var path = Path.Combine(_temp, "table.xlsx");
        ExcelTableWorkbookWriter.Write([Invoice(), Invoice()], path);
        using var workbook = SpreadsheetDocument.Open(path, false);
        var sheets = workbook.WorkbookPart!.WorksheetParts.ToArray();
        Assert.Equal(2, sheets.Length);
        var cells = sheets[0].Worksheet!.Descendants<S.Cell>().ToArray();
        var amount = Assert.Single(cells, cell => cell.CellValue?.Text == "19977.30");
        Assert.Equal(S.CellValues.Number, amount.DataType!.Value);
        Assert.Contains(cells, cell => cell.InlineString?.InnerText == "COMPONENT PART");
        Assert.Null(sheets[0].DrawingsPart); // no text boxes
        var format = workbook.WorkbookPart.WorkbookStylesPart!.Stylesheet!.CellFormats!.Elements<S.CellFormat>().ElementAt((int)amount.StyleIndex!.Value);
        Assert.Equal(4U, format.NumberFormatId!.Value); // #,##0.00
    }

    private static ExcelTableGrid Grid(double[] columns, params ExcelGridCell[] cells) => new()
    {
        Rows = [0, 10, 20], Columns = columns, Cells = cells, Pictures = [], RowHeights = [10, 10],
        Borders = new Dictionary<(int, int), ExcelEdges> { [(0, 1)] = ExcelEdges.Left | ExcelEdges.Right | ExcelEdges.Top },
        Fills = new Dictionary<(int, int), string>(),
    };

    private static ExcelGridCell Value(int row, int column, string text, ExcelNumber? number = null) =>
        new(row, column, column, text, Word(text, 0, 0, 10, 10), number is null ? ExcelGridAlignment.Left : ExcelGridAlignment.Right, number);

    [Fact]
    public void Stack_PutsThePagesBelowEachOther_OnSharedColumns()
    {
        var first = Grid([0, 100, 200], Value(0, 0, "Item"), Value(1, 1, "12", new ExcelNumber("12", null)));
        var second = Grid([0, 101, 250], Value(0, 0, "Note"), Value(1, 1, "34", new ExcelNumber("34", null)), Value(1, 0, "Total"));

        var grid = ExcelTableGrid.Stack([first, second], out var pageRows);

        Assert.Equal([0, 2], pageRows);
        Assert.Equal([0, 100, 200, 250], grid.Columns); // 100 and 101 are one column
        Assert.Equal([0, 10, 20, 30, 40], grid.Rows);
        Assert.Equal(4, grid.RowHeights.Count);
        Assert.Equal((0, 0, 0), Place(grid, "Item"));
        Assert.Equal((1, 1, 1), Place(grid, "12"));
        Assert.Equal((2, 0, 0), Place(grid, "Note"));
        Assert.Equal((3, 1, 2), Place(grid, "34")); // the second page's column runs to 250: two shared columns
        Assert.Equal((3, 0, 0), Place(grid, "Total"));
        // The ruled box of the second page spans both shared columns, closed on the outer sides only.
        Assert.Equal(ExcelEdges.Left | ExcelEdges.Top, grid.Borders[(2, 1)]);
        Assert.Equal(ExcelEdges.Right | ExcelEdges.Top, grid.Borders[(2, 2)]);

        static (int Row, int Column, int EndColumn) Place(ExcelTableGrid grid, string text) =>
            grid.Cells.Where(cell => cell.Text == text).Select(cell => (cell.Row, cell.Column, cell.EndColumn)).Single();
    }

    [Fact]
    public async Task Conversion_SingleWorksheet_StacksThePagesAsTables()
    {
        if (!MuPdfEngine.IsAvailable)
        {
            Assert.False(Environment.GetEnvironmentVariable("SALPDF_REQUIRE_MUPDF") == "1", "salpdf_mupdf missing");
            Assert.Skip("Native salpdf_mupdf library not found.");
        }
        using var engine = new MuPdfEngine();
        var ct = TestContext.Current.CancellationToken;
        var page = (await PdfComposer.ReadPagesAsync(engine, new PdfSource(Corpus("invoice/invoice-01")), ct))[0];
        var output = Path.Combine(_temp, "invoice-single.xlsx");
        await PdfConverter.ConvertAsync(engine, [page, page with { Id = Guid.NewGuid() }], OfficeFormat.Excel, output,
            ExcelLayout.SingleWorksheet, cancellationToken: ct);

        using var workbook = SpreadsheetDocument.Open(output, false);
        var sheet = Assert.Single(workbook.WorkbookPart!.WorksheetParts);
        var worksheet = sheet.Worksheet!;
        Assert.Empty(sheet.DrawingsPart?.WorksheetDrawing?.Descendants<DocumentFormat.OpenXml.Drawing.Spreadsheet.Shape>() ?? []);
        // The second page starts on a new printed page, right below the first.
        var pageBreak = Assert.Single(worksheet.Descendants<S.Break>());
        var cells = worksheet.Descendants<S.Cell>().Where(cell => cell.CellValue is not null || cell.InlineString is not null).ToArray();
        var headers = cells.Where(cell => cell.InlineString?.InnerText == "Uraian").Select(cell => cell.CellReference!.Value!).ToArray();
        Assert.Equal(2, headers.Length);
        Assert.Equal(Column(headers[0]), Column(headers[1])); // the same column on both pages
        Assert.True(Row(headers[0]) <= pageBreak.Id!.Value && Row(headers[1]) > pageBreak.Id.Value, $"{string.Join(",", headers)} / {pageBreak.Id}");
        var amounts = cells.Where(cell => cell.DataType?.Value == S.CellValues.Number).ToArray();
        Assert.True(amounts.Length >= 8, $"{amounts.Length} numbers");
        Assert.Equal(2, amounts.Count(cell => cell.CellValue!.Text == "6"));
        Assert.Empty(Directory.EnumerateFiles(_temp, "*.tmp"));

        static string Column(string reference) => new([.. reference.TakeWhile(char.IsLetter)]);
        static uint Row(string reference) => uint.Parse(reference[Column(reference).Length..], System.Globalization.CultureInfo.InvariantCulture);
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

    [Fact]
    public async Task Conversion_DataTables_WritesAWorksheetPerPage()
    {
        if (!MuPdfEngine.IsAvailable)
        {
            Assert.False(Environment.GetEnvironmentVariable("SALPDF_REQUIRE_MUPDF") == "1", "salpdf_mupdf missing");
            Assert.Skip("Native salpdf_mupdf library not found.");
        }
        using var engine = new MuPdfEngine();
        string? source = null;
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null && source is null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "tests", "corpus", "invoice", "invoice-01", "source.pdf")))
                source = Path.Combine(dir.FullName, "tests", "corpus", "invoice", "invoice-01", "source.pdf");
        Assert.NotNull(source);
        var ct = TestContext.Current.CancellationToken;
        var page = (await PdfComposer.ReadPagesAsync(engine, new PdfSource(source), ct))[0];
        var output = Path.Combine(_temp, "invoice.xlsx");
        await PdfConverter.ConvertAsync(engine, [page, page with { Id = Guid.NewGuid() }], OfficeFormat.Excel, output, ExcelLayout.DataTables, cancellationToken: ct);

        using var workbook = SpreadsheetDocument.Open(output, false);
        var sheets = workbook.WorkbookPart!.WorksheetParts.ToArray();
        Assert.Equal(2, sheets.Length);
        var cells = sheets[0].Worksheet!.Descendants<S.Cell>().ToArray();
        Assert.Contains(cells, cell => cell.DataType?.Value == S.CellValues.Number);
        Assert.Contains(cells, cell => cell.DataType?.Value == S.CellValues.InlineString);
        Assert.Empty(sheets[0].DrawingsPart?.WorksheetDrawing?.Descendants<DocumentFormat.OpenXml.Drawing.Spreadsheet.Shape>() ?? []);
        Assert.Empty(Directory.EnumerateFiles(_temp, "*.tmp"));
    }
}
