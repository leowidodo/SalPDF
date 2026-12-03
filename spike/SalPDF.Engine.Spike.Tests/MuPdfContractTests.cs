// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using SalPDF.Engine.MuPdf;
using Xunit;

namespace SalPDF.Engine.Spike.Tests;

/// <summary>
/// Runs the contract suite against MuPDF. Skipped when no MuPDF build is present locally;
/// set SALPDF_REQUIRE_MUPDF=1 (the spike CI does) to turn a missing build into a failure.
/// </summary>
public sealed class MuPdfContractTests : PdfEngineContractTests
{
    protected override IPdfEngine CreateEngine()
    {
        var required = Environment.GetEnvironmentVariable("SALPDF_REQUIRE_MUPDF") == "1";
        if (!MuPdfNative.IsAvailable)
        {
            Assert.False(required, MuPdfNative.UnavailableReason);
            Assert.Skip(MuPdfNative.UnavailableReason);
        }
        return new MuPdfEngine();
    }
}
