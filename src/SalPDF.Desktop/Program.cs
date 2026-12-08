// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Runtime.InteropServices;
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
        App.LaunchTimestamp = System.Diagnostics.Stopwatch.GetTimestamp(); // the log says how long the window took to show
        // Must run first: handles install/update/uninstall hooks and exits early when Velopack invokes the app.
        var velopack = VelopackApp.Build();
        if (OperatingSystem.IsWindows()) AddWindowsHooks(velopack);
        velopack.Run();
        // "SalPDF register": the setup wizard makes sure the installed SalPDF can be found (Open with, search).
        if (OperatingSystem.IsWindows() && args is [WindowsRegistration.CommandName])
        {
            Environment.ExitCode = RegisterCommand();
            return;
        }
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
        if (OperatingSystem.IsWindows()) RepairRegistrationLater();
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    /// <summary>SalPDF in "Open with" and Settings > Default apps for PDF files; the setup wizard asks the user to choose it.</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void AddWindowsHooks(VelopackApp velopack) => velopack
        .OnAfterInstallFastCallback(_ => RegisterPdfFiles())
        .OnAfterUpdateFastCallback(_ => RegisterPdfFiles())
        .OnBeforeUninstallFastCallback(_ =>
        {
            PdfFileAssociation.Unregister(PdfFileAssociation.ExecutablePath());
            WindowsRegistration.Unregister();
        });

    /// <summary>The association and the App Paths entry; Velopack makes the Start menu shortcut itself after this hook.</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void RegisterPdfFiles()
    {
        var executable = PdfFileAssociation.ExecutablePath();
        PdfFileAssociation.Register(executable, SalPDF.UI.Resources.Strings.PdfDocumentType);
        WindowsRegistration.Repair(executable, SalPDF.UI.Resources.Strings.PdfDocumentType, shortcut: WindowsRegistration.StartMenuShortcut(), shortcutToo: false);
    }

    /// <summary><c>SalPDF register</c>: 0 when everything is in place afterwards, 1 when something could not be put back, 2 for a copy that is not installed.</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static int RegisterCommand()
    {
        try
        {
            var executable = PdfFileAssociation.ExecutablePath();
            if (!WindowsRegistration.IsInstalled(executable)) return 2; // a development build is never registered
            WindowsRegistration.Repair(executable, SalPDF.UI.Resources.Strings.PdfDocumentType, WindowsRegistration.StartMenuShortcut());
            return WindowsRegistration.Check(executable, WindowsRegistration.StartMenuShortcut()).Count == 0 ? 0 : 1;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or COMException)
        {
            return 1;
        }
    }

    /// <summary>
    /// An installed SalPDF checks, a few seconds after it starts (not to slow the start), that Windows can still find it:
    /// "Open with", Default apps, search. Whatever is missing is put back and written in the log.
    /// </summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void RepairRegistrationLater()
    {
        var executable = PdfFileAssociation.ExecutablePath();
        if (!WindowsRegistration.IsInstalled(executable)) return;
        _ = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            try
            {
                var repaired = WindowsRegistration.Repair(executable, SalPDF.UI.Resources.Strings.PdfDocumentType, WindowsRegistration.StartMenuShortcut());
                if (repaired.Count > 0) App.Log.Info($"Windows registration repaired: {string.Join(", ", repaired)}.");
                // After an install or update Velopack has written its package version ("0.29.0-ci.28") in Settings › Apps.
                if (WindowsRegistration.ShowVersion(SalPDF.UI.ViewModels.MainWindowViewModel.AppVersion))
                    App.Log.Info($"Settings > Apps shows version {SalPDF.UI.ViewModels.MainWindowViewModel.AppVersion}.");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or COMException)
            {
                App.Log.Fail("Windows registration could not be repaired", ex);
            }
        });
    }

    // Also used by the XAML previewer.
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
