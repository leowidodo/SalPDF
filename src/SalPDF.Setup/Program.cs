// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using Avalonia;

namespace SalPDF.Setup;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        // Started again as administrator for an installation for all users: no window, the wizard waits for the exit code.
        if (OperatingSystem.IsWindows() && args is [Model.WindowsSetupSystem.ElevatedOption, var action, var work, var folder])
        {
            Environment.ExitCode = Model.WindowsSetupSystem.RunElevated(action, work, folder);
            return;
        }
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    // Also used by the XAML previewer.
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<SetupApp>()
            .UsePlatformDetect()
            // Drawn by the CPU: enough for this window, and the OpenGL library need not be in the installer.
            .With(new Win32PlatformOptions { RenderingMode = [Win32RenderingMode.Software] })
            .WithInterFont()
            .LogToTrace();
}
