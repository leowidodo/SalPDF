// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later
// Ported from SalPDF 0.28.0 (Excel/ExcelWorksheetMode.cs): the "Exact" conversion. Parsing via PdfPig/PDFsharp, rendering via IPdfEngine (ADR-0002).

namespace SalPDF.Conversion.Exact.Excel;

internal enum ExcelWorksheetMode
{
    SingleWorksheet,
    OneWorksheetPerPage,

    /// <summary>One worksheet per page, each value of the page in a cell of its own (<see cref="ExcelTableGrid"/>).</summary>
    DataTables
}
