// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using SalPDF.UI.Services;

namespace SalPDF.Desktop;

/// <summary>
/// Follows a window moved by its title bar through the messages Windows sends it: WM_ENTERSIZEMOVE, WM_MOVING for every
/// step (sizing sends WM_SIZING instead) and WM_EXITSIZEMOVE.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed partial class WindowsWindowDrags : IWindowDrags
{
    private const uint EnterSizeMove = 0x0231, ExitSizeMove = 0x0232, Moving = 0x0216;
    private const uint NextWindow = 2;
    private const int ExtendedStyle = -20;
    private const long Transparent = 0x20;
    private const uint Cloaked = 14;

    /// <summary>More windows than any desktop has; only so that a list changing underneath cannot go on for ever.</summary>
    private const int MostWindows = 5000;

    public void Watch(Window window, Action<WindowDrag> moved, Action<bool> ended)
    {
        ArgumentNullException.ThrowIfNull(window);
        var moving = false;
        Bounds start = default;
        Win32Properties.AddWndProcHookCallback(window, Hook);

        nint Hook(nint handle, uint message, nint wParam, nint lParam, ref bool handled)
        {
            switch (message)
            {
                case EnterSizeMove:
                    moving = false;
                    GetWindowRect(handle, out start);
                    break;
                case Moving when GetCursorPos(out var pointer):
                    moving = true;
                    moved(new WindowDrag(new PixelPoint(pointer.X, pointer.Y),
                        other => other.TryGetPlatformHandle()?.Handle is { } h && h == Beneath(handle, pointer)));
                    break;
                case ExitSizeMove when moving:
                    moving = false;
                    // Esc puts the window back where it was.
                    var dropped = !GetWindowRect(handle, out var end) || end != start;
                    // Not inside the message: the window may be closed by this.
                    Dispatcher.UIThread.Post(() => ended(dropped));
                    break;
            }
            return 0;
        }
    }

    /// <summary>The first window under <paramref name="window"/>, in front-to-back order, that can be seen at the point.</summary>
    private static nint Beneath(nint window, Point point)
    {
        var next = window;
        for (var i = 0; i < MostWindows && (next = GetWindow(next, NextWindow)) != 0; i++)
        {
            if (!IsWindowVisible(next) || IsIconic(next) || !GetWindowRect(next, out var bounds) || !bounds.Contains(point)) continue;
            if ((GetWindowLongPtr(next, ExtendedStyle) & Transparent) != 0) continue; // clicks fall through: an overlay
            // Windows of another virtual desktop, or of a suspended store app, are "visible" but not shown.
            if (DwmGetWindowAttribute(next, Cloaked, out var cloaked, sizeof(int)) == 0 && cloaked != 0) continue;
            return next;
        }
        return 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct Point(int X, int Y);

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct Bounds(int Left, int Top, int Right, int Bottom)
    {
        public bool Contains(Point p) => p.X >= Left && p.X < Right && p.Y >= Top && p.Y < Bottom;
    }

    [LibraryImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetCursorPos(out Point point);

    [LibraryImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetWindowRect(nint window, out Bounds bounds);

    [LibraryImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint GetWindow(nint window, uint relation);

    [LibraryImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsWindowVisible(nint window);

    [LibraryImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsIconic(nint window);

    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint GetWindowLongPtr(nint window, int index);

    [LibraryImport("dwmapi.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int DwmGetWindowAttribute(nint window, uint attribute, out int value, int size);
}
