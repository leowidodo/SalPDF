// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

namespace SalPDF.Core.Viewing;

/// <summary>Zoom steps and render resolution for the page viewer.</summary>
public static class ZoomMath
{
    /// <summary>Zoom levels offered by zoom in/out (1 = 100 %).</summary>
    public static IReadOnlyList<double> Steps { get; } = [0.25, 0.33, 0.5, 0.67, 0.75, 0.9, 1, 1.1, 1.25, 1.5, 1.75, 2, 2.5, 3, 4, 5, 6, 8];

    public static double Min => Steps[0];

    public static double Max => Steps[^1];

    /// <summary>Largest rendered edge in pixels; keeps one page bitmap well below ~400 MB even for huge pages.</summary>
    public const int MaxPixelEdge = 10_000;

    public static double ZoomIn(double zoom) => Steps.FirstOrDefault(step => step > zoom + 1e-9, Max);

    public static double ZoomOut(double zoom) => Steps.LastOrDefault(step => step < zoom - 1e-9, Min);

    /// <summary>
    /// Render DPI for a page shown at <paramref name="zoom"/> on a screen with <paramref name="renderScaling"/>
    /// (1 = 96 DPI), limited so that neither bitmap edge exceeds <see cref="MaxPixelEdge"/>.
    /// </summary>
    public static double RenderDpi(double pageWidthPoints, double pageHeightPoints, double zoom, double renderScaling)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pageWidthPoints);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pageHeightPoints);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(zoom);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(renderScaling);
        var dpi = 96 * zoom * renderScaling;
        var longestEdgeInches = Math.Max(pageWidthPoints, pageHeightPoints) / 72;
        return Math.Min(dpi, MaxPixelEdge / longestEdgeInches);
    }
}
