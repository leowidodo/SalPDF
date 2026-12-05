// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later
// Frozen copy of SalPDF 0.28.0 (Core/Models/TextWatermark.cs); see tools/SalPDF.LegacyBaseline/README.md. Do not change behaviour.

namespace SalPDF.Legacy.Core.Models;

public enum WatermarkPosition
{
    TopLeft, TopCenter, TopRight,
    CenterLeft, Center, CenterRight,
    BottomLeft, BottomCenter, BottomRight
}

public sealed record TextWatermark(
    string Text,
    double Opacity,
    double Rotation,
    byte[] PngData,
    string FontFamily = "Segoe UI",
    double FontSize = 48,
    WatermarkPosition Position = WatermarkPosition.Center);
