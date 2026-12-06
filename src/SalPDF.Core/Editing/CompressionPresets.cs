// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using SalPDF.Engine;

namespace SalPDF.Core.Editing;

/// <summary>The ready-made settings of "Compress PDF", from no visible change to the smallest file.</summary>
public static class CompressionPresets
{
    /// <summary>Nothing that can be seen changes: fonts are subset and duplicate data merged.</summary>
    public static PdfCompressionOptions Lossless { get; } = new() { SubsetFonts = true };

    /// <summary>For printing: images above 450 ppi go to 300, JPEG images are re-encoded at quality 90.</summary>
    public static PdfCompressionOptions HighQuality { get; } = new() { ImageDpi = 300, JpegQuality = 90, SubsetFonts = true };

    /// <summary>For screens and sharing (the default): images above 225 ppi go to 150, quality 75, PNG-like images become JPEG.</summary>
    public static PdfCompressionOptions Balanced { get; } =
        new() { ImageDpi = 150, JpegQuality = 75, LosslessToJpeg = true, SubsetFonts = true };

    /// <summary>For e-mail and upload limits: images above 144 ppi go to 96, quality 50, metadata removed.</summary>
    public static PdfCompressionOptions Smallest { get; } =
        new() { ImageDpi = 96, JpegQuality = 50, LosslessToJpeg = true, SubsetFonts = true, RemoveMetadata = true };
}
