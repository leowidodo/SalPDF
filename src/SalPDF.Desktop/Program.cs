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

    /// <summary>
    /// Velopack starts the app with its install folder ("current") as the working directory, and every program SalPDF
    /// opens (Word for a converted file, Explorer, LibreOffice) inherits it. A program still open there keeps the folder
    /// in use, so an update or a reinstall cannot replace it ("Access is denied"). The user folder is used instead;
    /// file paths from the command line are made absolute before this.
    /// </summary>
    private static void LeaveInstallFolder()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        try
        {
            if (Directory.Exists(home)) Environment.CurrentDirectory = home;
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    [STAThread]
    public static void Main(string[] args)
    {
        // Must run first: handles install/update/uninstall hooks and exits early when Velopack invokes the app.
        var velopack = VelopackApp.Build();
        if (OperatingSystem.IsWindows()) AddWindowsHooks(velopack);
        velopack.Run();
        // "SalPDF extract-text …": a command for scripts, without the window or the single-instance hand-over.
        if (CommandLine.IsCommand(args))
        {
            Environment.ExitCode = CommandLine.Run(args);
            return;
        }

        var files = args.Where(File.Exists).Select(Path.GetFullPath).ToList();
        LeaveInstallFolder();
        using var instance = SingleInstance.TryStart(files);
        if (instance is null) return; // handed to the running SalPDF

        Func<IPdfEngine> createEngine = () => new MuPdfEngine();
        var dataDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.Create), "SalPDF");
        App.Services = new AppServices(
            CreateEngine: createEngine,
            Updates: new VelopackUpdateService(RepositoryUrl),
            StartupFiles: files,
            SourceCodeUrl: RepositoryUrl)
        {
            DataDirectory = dataDirectory,
            // The AI API key: DPAPI, Keychain or the Secret Service; memory only without one.
            Secrets = SecretStores.Create(dataDirectory),
            LegacySettingsFile = OperatingSystem.IsWindows()
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SalPDF", "settings.json")
                : null,
            Printing = OperatingSystem.IsWindows() ? new WindowsPrintService(createEngine) : new CupsPrintService(),
            // Microsoft Office first (0.28 behaviour), LibreOffice otherwise.
            OfficeConverters = OperatingSystem.IsWindows()
                ? [new OfficeComConverter(), new LibreOfficeConverter()]
                : [new LibreOfficeConverter()],
            // Installed copies carry tessdata/ (packaging/fetch-tessdata.sh); a development run may point SALPDF_TESSDATA at it.
            OcrDataDirectory = CommandLine.OcrDirectory(),
        };
        instance.Listen(App.OpenFromOtherInstance);
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    /// <summary>SalPDF in "Open with" and Settings > Default apps for PDF files; the setup wizard asks the user to choose it.</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void AddWindowsHooks(VelopackApp velopack) => velopack
        .OnAfterInstallFastCallback(_ => RegisterPdfFiles())
        .OnAfterUpdateFastCallback(_ => RegisterPdfFiles())
        .OnBeforeUninstallFastCallback(_ => PdfFileAssociation.Unregister(PdfFileAssociation.ExecutablePath()));

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void RegisterPdfFiles() =>
        PdfFileAssociation.Register(PdfFileAssociation.ExecutablePath(), SalPDF.UI.Resources.Strings.PdfDocumentType);

    // Also used by the XAML previewer.
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
