// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using Avalonia;
using Avalonia.Headless;
using SalPDF.Setup;
using SalPDF.Setup.Tests;

[assembly: AvaloniaTestApplication(typeof(TestApp))]

namespace SalPDF.Setup.Tests;

/// <summary>The wizard's own application (theme, slide illustrations) on headless Avalonia with Skia, so frames can be captured.</summary>
public static class TestApp
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<SetupApp>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}
