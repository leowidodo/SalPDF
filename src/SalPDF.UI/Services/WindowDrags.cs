// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using Avalonia;
using Avalonia.Controls;

namespace SalPDF.UI.Services;

/// <summary>A window on its way while the user moves it by its title bar.</summary>
/// <param name="At">The mouse pointer, in screen pixels.</param>
/// <param name="IsBeneath">Whether a window is the one seen at the pointer once the moved window is taken away; another
/// program's window lying between the two makes this <c>false</c>.</param>
public sealed record WindowDrag(PixelPoint At, Func<Window, bool> IsBeneath);

/// <summary>
/// Tells when the user moves a window by its title bar. The title bar belongs to the OS, so the shared UI sees neither
/// the pointer nor the release; the entry point knows them where the OS says so (Windows).
/// </summary>
public interface IWindowDrags
{
    /// <summary>
    /// Calls <paramref name="moved"/> while <paramref name="window"/> is being moved, and <paramref name="ended"/> once
    /// after it: <c>true</c> when it was let go, <c>false</c> when the move was cancelled (Esc). Both on the UI thread.
    /// </summary>
    void Watch(Window window, Action<WindowDrag> moved, Action<bool> ended);
}

/// <summary>Where the OS does not tell (Linux, macOS, tests): windows are joined from the File menu.</summary>
public sealed class NoWindowDrags : IWindowDrags
{
    public void Watch(Window window, Action<WindowDrag> moved, Action<bool> ended)
    {
    }
}
