// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using DocumentFormat.OpenXml.Packaging;
using SalPDF.Core;
using SalPDF.Core.Editing;
using SalPDF.Engine.MuPdf;
using Xunit;
using S = DocumentFormat.OpenXml.Spreadsheet;
using Xdr = DocumentFormat.OpenXml.Drawing.Spreadsheet;

namespace SalPDF.Conversion.Tests;

/// <summary>The Excel rules of rules.json: the page's look behind the editable text, and pages stacked in one sheet.</summary>
public sealed partial class WordRulesTests
{
    [Fact]
    public async Task Excel_PageBackground_ThePageLooksLikeThePdf_AndTheTextStaysEditable()
    {
        using var engine = Engine();
        var plain = await ConvertSlideToExcelAsync(engine, ConversionRules.None, ExcelLayout.OneWorksheetPerPage, pages: 1);
        var shown = await ConvertSlideToExcelAsync(engine, ConversionRules.None with { ExcelPageBackground = true },
            ExcelLayout.OneWorksheetPerPage, pages: 1);
        Assert.Empty(plain.Single().Backgrounds);
        var sheet = shown.Single();
        Assert.NotEmpty(sheet.Backgrounds);
        // Under everything else, and the text is still text.
        Assert.Equal(sheet.Backgrounds.Count, sheet.Order.TakeWhile(name => name.StartsWith("PDF page background", StringComparison.Ordinal)).Count());
        Assert.Contains("Timeline Implementation", sheet.Text);
        Assert.Contains("Poster Competition", sheet.Text);
        // The photo covering the page is in the background, not a picture of its own over it.
        Assert.DoesNotContain(sheet.Pictures, picture => picture.Width >= 0.9 && picture.Height >= 0.9);
    }

    [Fact]
    public async Task Excel_PageBackground_LeavesTheCellsOfATableFree()
    {
        using var engine = Engine();
        var source = Corpus("table/table-01");
        var pages = await PdfComposer.ReadPagesAsync(engine, new PdfSource(source), TestContext.Current.CancellationToken);
        var output = Path.Combine(_temp, $"table-{Guid.NewGuid():N}.xlsx");
        await PdfConverter.ConvertAsync(engine, pages, OfficeFormat.Excel, output,
            rules: ConversionRules.None with { ExcelPageBackground = true }, cancellationToken: TestContext.Current.CancellationToken);
        using var document = SpreadsheetDocument.Open(output, false);
        var part = document.WorkbookPart!.WorksheetParts.First();
        var filled = part.Worksheet!.Descendants<S.Cell>().Where(cell => cell.InlineString is not null || cell.CellValue is not null)
            .Select(cell => Position(cell.CellReference!.Value!)).ToArray();
        Assert.NotEmpty(filled);
        var backgrounds = part.DrawingsPart!.WorksheetDrawing!.Elements<Xdr.TwoCellAnchor>()
            .Where(anchor => anchor.Descendants<Xdr.NonVisualDrawingProperties>().Single().Name!.Value!.StartsWith("PDF page background", StringComparison.Ordinal))
            .Select(anchor => (From: Marker(anchor.FromMarker!), To: Marker(anchor.ToMarker!))).ToArray();
        Assert.NotEmpty(backgrounds);
        foreach (var (column, row) in filled)
            Assert.DoesNotContain(backgrounds, piece => column > piece.From.Column && column < piece.To.Column &&
                                                        row > piece.From.Row && row < piece.To.Row);

        static (int Column, int Row) Marker(Xdr.MarkerType marker) =>
            (int.Parse(marker.ColumnId!.Text, System.Globalization.CultureInfo.InvariantCulture),
             int.Parse(marker.RowId!.Text, System.Globalization.CultureInfo.InvariantCulture));
        static (int Column, int Row) Position(string reference)
        {
            var column = 0;
            var index = 0;
            for (; index < reference.Length && char.IsLetter(reference[index]); index++) column = column * 26 + reference[index] - 'A' + 1;
            return (column - 1, int.Parse(reference[index..], System.Globalization.CultureInfo.InvariantCulture) - 1);
        }
    }

    [Fact]
    public async Task Excel_StackedPages_OneSheetHoldsEveryPageLaidOut()
    {
        using var engine = Engine();
        var list = await ConvertSlideToExcelAsync(engine, ConversionRules.None, ExcelLayout.SingleWorksheet, pages: 2);
        var stacked = await ConvertSlideToExcelAsync(engine, ConversionRules.None with { ExcelStackedPages = true, ExcelPageBackground = true },
            ExcelLayout.SingleWorksheet, pages: 2);
        Assert.Empty(list.Single().Order); // 0.28: only the text, as a list in cells
        var sheet = Assert.Single(stacked);
        Assert.Equal(2, sheet.Text.Count(text => text == "Poster Competition"));
        Assert.Equal(1, sheet.PageBreaks);
        // The second page starts below the first: its title is lower on the sheet.
        var titles = sheet.TextRows.Where(item => item.Text == "Poster Competition").Select(item => item.Row).Order().ToArray();
        Assert.True(titles[1] - titles[0] >= 842 / 6, $"rows {titles[0]} and {titles[1]}");
    }

    private sealed record ExcelPicture(string Name, double Width, double Height);

    private sealed record ExcelSheet(IReadOnlyList<string> Order, IReadOnlyList<string> Text, IReadOnlyList<(string Text, int Row)> TextRows,
        IReadOnlyList<ExcelPicture> Pictures, IReadOnlyList<ExcelPicture> Backgrounds, int PageBreaks);

    private async Task<IReadOnlyList<ExcelSheet>> ConvertSlideToExcelAsync(MuPdfEngine engine, ConversionRules rules,
        ExcelLayout layout, int pages)
    {
        var source = Path.Combine(_temp, $"slide-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(source, SlidePagePdf());
        var page = (await PdfComposer.ReadPagesAsync(engine, new PdfSource(source), TestContext.Current.CancellationToken))[0];
        IReadOnlyList<PageReference> list = [.. Enumerable.Range(0, pages).Select(_ => page with { Id = Guid.NewGuid() })];
        var output = Path.Combine(_temp, $"slide-{Guid.NewGuid():N}.xlsx");
        await PdfConverter.ConvertAsync(engine, list, OfficeFormat.Excel, output, layout, rules: rules,
            cancellationToken: TestContext.Current.CancellationToken);
        using var document = SpreadsheetDocument.Open(output, false);
        var sheets = new List<ExcelSheet>();
        foreach (var sheet in document.WorkbookPart!.Workbook!.Descendants<S.Sheet>())
        {
            var part = (WorksheetPart)document.WorkbookPart.GetPartById(sheet.Id!.Value!);
            var anchors = part.DrawingsPart?.WorksheetDrawing?.Elements<Xdr.TwoCellAnchor>().ToArray() ?? [];
            var order = anchors.Select(anchor => anchor.Descendants<Xdr.NonVisualDrawingProperties>().Single().Name!.Value!).ToArray();
            var columns = (double)part.Worksheet!.Descendants<S.Column>().Count();
            var rows = (double)part.Worksheet.Descendants<S.Row>().Count();
            var pictures = anchors.Where(anchor => anchor.Elements<Xdr.Picture>().Any())
                .Select(anchor => new ExcelPicture(anchor.Descendants<Xdr.NonVisualDrawingProperties>().Single().Name!.Value!,
                    (int.Parse(anchor.ToMarker!.ColumnId!.Text, System.Globalization.CultureInfo.InvariantCulture) -
                     int.Parse(anchor.FromMarker!.ColumnId!.Text, System.Globalization.CultureInfo.InvariantCulture)) / columns,
                    (int.Parse(anchor.ToMarker.RowId!.Text, System.Globalization.CultureInfo.InvariantCulture) -
                     int.Parse(anchor.FromMarker.RowId!.Text, System.Globalization.CultureInfo.InvariantCulture)) / (rows / pages)))
                .ToArray();
            var textRows = anchors.Where(anchor => anchor.Elements<Xdr.Shape>().Any())
                .Select(anchor => (string.Concat(anchor.Descendants<DocumentFormat.OpenXml.Drawing.Text>().Select(text => text.Text)),
                    int.Parse(anchor.FromMarker!.RowId!.Text, System.Globalization.CultureInfo.InvariantCulture)))
                .ToArray();
            sheets.Add(new ExcelSheet(order, [.. textRows.Select(item => item.Item1)], textRows,
                [.. pictures.Where(picture => !picture.Name.StartsWith("PDF page background", StringComparison.Ordinal))],
                [.. pictures.Where(picture => picture.Name.StartsWith("PDF page background", StringComparison.Ordinal))],
                part.Worksheet.Descendants<S.Break>().Count()));
        }
        return sheets;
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
}
