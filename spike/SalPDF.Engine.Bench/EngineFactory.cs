// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using SalPDF.Engine.MuPdf;
using SalPDF.Engine.Pdfium;

namespace SalPDF.Engine.Bench;

internal static class EngineFactory
{
    public static IPdfEngine Create(string name) => name switch
    {
        "pdfium" => new PdfiumEngine(),
        "mupdf" => new MuPdfEngine(),
        "mupdf-mt" => new MuPdfMtEngine(),
        _ => throw new ArgumentException($"Unknown engine '{name}'.", nameof(name)),
    };
}
