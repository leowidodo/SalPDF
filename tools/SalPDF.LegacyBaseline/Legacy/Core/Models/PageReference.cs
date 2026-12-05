// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later
// Frozen copy of SalPDF 0.28.0 (Core/Models/PageReference.cs); see tools/SalPDF.LegacyBaseline/README.md. Do not change behaviour.

namespace SalPDF.Legacy.Core.Models;

public sealed record PageReference(
    string SourcePath,
    int SourcePageIndex,
    int Rotation = 0,
    TextWatermark? Watermark = null,
    IReadOnlyList<PdfTextEdit>? TextEdits = null,
    string? SourcePassword = null)
{
    public Guid Id { get; } = Guid.NewGuid();
    public PageReference RotateClockwise() => this with { Rotation = Normalize(Rotation + 90) };
    public PageReference RotateCounterClockwise() => this with { Rotation = Normalize(Rotation - 90) };
    private static int Normalize(int rotation) => (rotation % 360 + 360) % 360;
}
