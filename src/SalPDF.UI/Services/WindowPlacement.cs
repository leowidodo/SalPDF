// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using Avalonia;

namespace SalPDF.UI.Services;

/// <summary>Keeps the main window on screen.</summary>
public static class WindowPlacement
{
    /// <summary>Room left for the window frame and title bar around the client area (DIPs).</summary>
    public const double Frame = 40;

    /// <summary>
    /// The window size to use on a work area of <paramref name="area"/> DIPs: the wanted size when it fits with its
    /// frame, or <c>null</c> when it does not, meaning "maximize" (every part of the window stays visible).
    /// </summary>
    public static Size? Fit(Size wanted, Size area)
    {
        if (area.Width <= 0 || area.Height <= 0) return wanted;
        return wanted.Width + Frame <= area.Width && wanted.Height + Frame <= area.Height ? wanted : null;
    }
}
