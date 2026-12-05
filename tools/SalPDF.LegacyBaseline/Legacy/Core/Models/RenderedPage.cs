// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later
// Frozen copy of SalPDF 0.28.0 (Core/Models/RenderedPage.cs); see tools/SalPDF.LegacyBaseline/README.md. Do not change behaviour.

namespace SalPDF.Legacy.Core.Models;

public sealed record RenderedPage(byte[] Pixels, int Width, int Height, int Stride);
