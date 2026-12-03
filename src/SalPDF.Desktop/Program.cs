// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using Avalonia;
using SalPDF.Engine.MuPdf;
using SalPDF.UI;
using SalPDF.UI.Services;
using Velopack;

namespace SalPDF.Desktop;

internal static class Program
{
    /// <summary>Public repository: source offer (AGPL-3.0) and update feed (GitHub Releases).</summary>
    internal static readonly Uri RepositoryUrl = new("https://github.com/leowidodo/SalPDF");

    [STAThread]
    public static void Main(string[] args)
    {
        // Must run first: handles install/update/uninstall hooks and exits early when Velopack invokes the app.
        VelopackApp.Build().Run();

        App.Services = new AppServices(
            CreateEngine: () => new MuPdfEngine(),
            Updates: new VelopackUpdateService(RepositoryUrl),
            StartupFile: args.FirstOrDefault(File.Exists),
            SourceCodeUrl: RepositoryUrl);
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    // Also used by the XAML previewer.
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
