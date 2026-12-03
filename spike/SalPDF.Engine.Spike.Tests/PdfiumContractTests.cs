// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using SalPDF.Engine.Pdfium;

namespace SalPDF.Engine.Spike.Tests;

public sealed class PdfiumContractTests : PdfEngineContractTests
{
    protected override IPdfEngine CreateEngine() => new PdfiumEngine();
}
