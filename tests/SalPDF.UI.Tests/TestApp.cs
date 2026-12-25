// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using Avalonia;
using Avalonia.Headless;
using SalPDF.UI.Tests;

[assembly: AvaloniaTestApplication(typeof(TestApp))]

// The language is one setting for the whole process: a test that changes it must not run beside one that reads texts.
[assembly: Xunit.CollectionBehavior(DisableTestParallelization = true)]

namespace SalPDF.UI.Tests;

/// <summary>Headless Avalonia with real Skia rendering, so frames can be captured.</summary>
public static class TestApp
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<HeadlessApp>()
            .UseSkia()
            .WithInterFont() // as the application itself: what fits here fits there, on every system
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}

/// <summary>The real application styles without the desktop lifetime wiring.</summary>
public sealed class HeadlessApp : Application
{
    // The application's own theme (Fluent, brand accent, logo, shared styles), so captures look like the app.
    public override void Initialize() => Styles.Add(new Avalonia.Markup.Xaml.Styling.StyleInclude(new Uri("avares://SalPDF.UI/"))
    {
        Source = new Uri("avares://SalPDF.UI/Assets/Theme.axaml"),
    });
}
