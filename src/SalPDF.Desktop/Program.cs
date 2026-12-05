// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using Avalonia;
using SalPDF.Engine;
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

        var files = args.Where(File.Exists).Select(Path.GetFullPath).ToList();
        using var instance = SingleInstance.TryStart(files);
        if (instance is null) return; // handed to the running SalPDF

        Func<IPdfEngine> createEngine = () => new MuPdfEngine();
        App.Services = new AppServices(
            CreateEngine: createEngine,
            Updates: new VelopackUpdateService(RepositoryUrl),
            StartupFiles: files,
            SourceCodeUrl: RepositoryUrl)
        {
            DataDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.Create), "SalPDF"),
            LegacySettingsFile = OperatingSystem.IsWindows()
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SalPDF", "settings.json")
                : null,
            Printing = OperatingSystem.IsWindows() ? new WindowsPrintService(createEngine) : new CupsPrintService(),
            // Microsoft Office first (0.28 behaviour), LibreOffice otherwise.
            OfficeConverters = OperatingSystem.IsWindows()
                ? [new OfficeComConverter(), new LibreOfficeConverter()]
                : [new LibreOfficeConverter()],
            // Installed copies carry tessdata/ (packaging/fetch-tessdata.sh); a development run may point SALPDF_TESSDATA at it.
            OcrDataDirectory = Directory.Exists(Path.Combine(AppContext.BaseDirectory, "tessdata"))
                ? Path.Combine(AppContext.BaseDirectory, "tessdata")
                : Environment.GetEnvironmentVariable("SALPDF_TESSDATA"),
        };
        instance.Listen(App.OpenFromOtherInstance);
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    // Also used by the XAML previewer.
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
