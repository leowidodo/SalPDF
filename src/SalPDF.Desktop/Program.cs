// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Runtime.InteropServices;
using Avalonia;
using SalPDF.Core.Fonts;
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
        // The copy from the Microsoft Store: the Store installs and updates it, and it has its own folders.
        var storeFolder = OperatingSystem.IsWindows() ? StorePackage.DataFolder() : null;
        // "SalPDF quick combine …": the menu of Explorer, which starts SalPDF once for each file picked. All but the first
        // only pass their file on, before anything else, as there may be a hundred of them.
        var task = QuickRequest.Parse(args);
        if (task is { Files.Count: 0 }) return;
        using var taskInstance = task is null ? null : SingleInstance.TryStart(task.Files, task.Action, storeFolder is not null);
        if (task is not null && taskInstance is null) return;
        if (OperatingSystem.IsWindows() && storeFolder is not null)
        {
            StorePackage.UseTemporaryFolder(storeFolder);
        }
        else
        {
            // Must run first: handles install/update/uninstall hooks and exits early when Velopack invokes the app.
            var velopack = VelopackApp.Build();
            if (OperatingSystem.IsWindows()) AddWindowsHooks(velopack);
            velopack.Run();
        }
        // "SalPDF register": the setup wizard makes sure the installed SalPDF can be found (Open with, search);
        // "SalPDF register --all-users" (as administrator) registers an installation for all users.
        if (OperatingSystem.IsWindows() && args is [WindowsRegistration.CommandName] or [WindowsRegistration.CommandName, WindowsRegistration.AllUsersOption])
        {
            Environment.ExitCode = RegisterCommand(allUsers: args.Length == 2);
            return;
        }
        // "SalPDF uninstall": Settings › Apps removes an installation for all users.
        if (OperatingSystem.IsWindows() && args is [WindowsRegistration.UninstallCommandName] or [WindowsRegistration.UninstallCommandName, "--silent"])
        {
            Environment.ExitCode = UninstallCommand(silent: args.Length == 2);
            return;
        }
        // "SalPDF remove-older", in the copy from the Store: what its window offers, for scripts and for the test of the package.
        if (OperatingSystem.IsWindows() && storeFolder is not null && args is [OlderCopy.CommandName])
        {
            Environment.ExitCode = (int)new OlderCopy(new FileLog(Path.Combine(StorePackage.Settings(storeFolder), "logs"))).RemoveAsync().GetAwaiter().GetResult();
            return;
        }
        // "SalPDF extract-text …": a command for scripts, without the window or the single-instance hand-over.
        if (CommandLine.IsCommand(args))
        {
            Environment.ExitCode = CommandLine.Run(args);
            return;
        }

        var files = task is null ? args.Where(File.Exists).Select(Path.GetFullPath).ToList() : [];
        LeaveInstallFolder();
        using var fileInstance = task is null ? SingleInstance.TryStart(files, fromStore: storeFolder is not null) : null;
        if ((taskInstance ?? fileInstance) is not { } instance) return; // handed to the running SalPDF
        instance.Listen(App.OpenFromOtherInstance, App.RunFromOtherInstance); // kept until the windows can be shown

        Func<IPdfEngine> createEngine = () => new MuPdfEngine();
        var dataDirectory = OperatingSystem.IsWindows() && storeFolder is not null
            ? StorePackage.Settings(storeFolder)
            : InstallerDataFolder();
        IUpdateService updates = storeFolder is null ? new VelopackUpdateService(RepositoryUrl) : new NoUpdateService();
        App.Services = new AppServices(
            CreateEngine: createEngine,
            Updates: updates,
            StartupFiles: files,
            SourceCodeUrl: RepositoryUrl)
        {
            DataDirectory = dataDirectory,
            StartupTask = task,
            UpdatesFromStore = storeFolder is not null,
            OlderCopy = OperatingSystem.IsWindows() && storeFolder is not null ? new OlderCopy() : null,
            // Windows shows a packaged application the real %APPDATA% beneath its own.
            OlderData = OperatingSystem.IsWindows() && storeFolder is not null
                ? new OlderData(Path.Combine(InstallerDataFolder(), "settings.json"), () => SecretStores.TakeOver(InstallerDataFolder(), dataDirectory))
                : null,
            // Only an installed copy: a portable one (or a development build) is not in the way of the one from the Store.
            StoreMove = OperatingSystem.IsWindows() && updates is VelopackUpdateService { IsInstalled: true, IsPortable: false }
                ? new StoreMove(PdfFileAssociation.ExecutablePath())
                : null,
            // The AI API key: DPAPI, Keychain or the Secret Service; memory only without one.
            Secrets = SecretStores.Create(dataDirectory),
            LegacySettingsFile = OperatingSystem.IsWindows()
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SalPDF", "settings.json")
                : null,
            Printing = OperatingSystem.IsWindows() ? new WindowsPrintService(createEngine) : new CupsPrintService(createEngine),
            WindowDrags = OperatingSystem.IsWindows() ? new WindowsWindowDrags() : new NoWindowDrags(),
            // Microsoft Office first (0.28 behaviour), LibreOffice otherwise.
            OfficeConverters = OperatingSystem.IsWindows()
                ? [new OfficeComConverter(), new LibreOfficeConverter()]
                : [new LibreOfficeConverter()],
            // Installed copies carry tessdata/ (packaging/fetch-tessdata.sh); a development run may point SALPDF_TESSDATA at it.
            OcrDataDirectory = CommandLine.OcrDirectory(),
        };
        // Fonts for text boxes: the system's own folders, read in the background so the font list is ready.
        FontCatalog.Current = new FontCatalog(FontFolders());
        _ = Task.Run(() => FontCatalog.Current.Families);
        if (OperatingSystem.IsWindows()) RepairRegistrationLater();
        // The menu of Explorer in the language SalPDF starts with, and in the one chosen meanwhile.
        if (storeFolder is not null) App.WhenReady(() => WriteMenuTexts(dataDirectory));
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        if (storeFolder is not null) WriteMenuTexts(dataDirectory);
    }

    private static void WriteMenuTexts(string settings)
    {
        if (OperatingSystem.IsWindows()) StoreMenuTexts.Write(settings);
    }

    /// <summary>Settings and logs of every copy but the one from the Microsoft Store.</summary>
    private static string InstallerDataFolder() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.Create), "SalPDF");

    /// <summary>Where this system keeps installed fonts (for all users and for this user).</summary>
    private static IEnumerable<string> FontFolders()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (OperatingSystem.IsWindows())
        {
            yield return Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
            yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "Windows", "Fonts");
        }
        else if (OperatingSystem.IsMacOS())
        {
            yield return "/System/Library/Fonts";
            yield return "/Library/Fonts";
            yield return Path.Combine(home, "Library", "Fonts");
        }
        else
        {
            yield return "/usr/share/fonts";
            yield return "/usr/local/share/fonts";
            yield return Path.Combine(home, ".local", "share", "fonts");
            yield return Path.Combine(home, ".fonts");
        }
    }

    /// <summary>SalPDF in "Open with" and Settings > Default apps for PDF files; the setup wizard asks the user to choose it.</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void AddWindowsHooks(VelopackApp velopack) => velopack
        .OnAfterInstallFastCallback(_ => RegisterPdfFiles())
        .OnAfterUpdateFastCallback(_ => RegisterPdfFiles())
        .OnBeforeUninstallFastCallback(_ =>
        {
            var executable = PdfFileAssociation.ExecutablePath();
            // Update.exe runs as administrator for an installation for all users (SalPDF uninstall): the computer's entries go too.
            if (WindowsRegistration.IsForAllUsers(executable)) TryForAllUsers(() => WindowsRegistration.UnregisterForAllUsers(executable));
            PdfFileAssociation.Unregister(executable);
            WindowsRegistration.Unregister();
        });

    /// <summary>The association and the App Paths entry; Velopack makes the Start menu shortcut itself after this hook.</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void RegisterPdfFiles()
    {
        var executable = PdfFileAssociation.ExecutablePath();
        UseSavedLanguage();
        var description = SalPDF.UI.Resources.Strings.PdfDocumentType;
        // An update of an installation for all users runs as administrator (the folder is in Program Files).
        if (WindowsRegistration.IsForAllUsers(executable)
            && TryForAllUsers(() => WindowsRegistration.RegisterForAllUsers(executable, description, SalPDF.UI.ViewModels.MainWindowViewModel.AppVersion)))
            return;
        PdfFileAssociation.Register(executable, description);
        WindowsRegistration.Repair(executable, description, shortcut: WindowsRegistration.StartMenuShortcut(), shortcutToo: false);
    }

    /// <summary>
    /// What is registered (the menu of Explorer, the name of the file type) is in the language chosen in SalPDF. Before the
    /// first start there are no settings, and none are made here: that start takes over those of 0.28.
    /// </summary>
    private static void UseSavedLanguage()
    {
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SalPDF");
        var saved = File.Exists(Path.Combine(folder, "settings.json")) ? new SettingsStore(folder, NullLog.Instance).Load().Language : null;
        SalPDF.UI.ViewModels.MainWindowViewModel.UseLanguage(SalPDF.UI.ViewModels.MainWindowViewModel.CurrentLanguageCode(saved));
    }

    /// <summary>Runs a change to the computer's registration; <c>false</c> without administrator rights.</summary>
    private static bool TryForAllUsers(Action change)
    {
        try
        {
            change();
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException or COMException)
        {
            return false;
        }
    }

    /// <summary>
    /// <c>SalPDF register</c>: 0 when everything is in place afterwards, 1 when something could not be put back, 2 for a copy
    /// that is not installed. With <c>--all-users</c> (the setup wizard, as administrator): the installation for all users.
    /// </summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static int RegisterCommand(bool allUsers)
    {
        try
        {
            var executable = PdfFileAssociation.ExecutablePath();
            if (!WindowsRegistration.IsInstalled(executable)) return 2; // a development build is never registered
            UseSavedLanguage();
            var description = SalPDF.UI.Resources.Strings.PdfDocumentType;
            if (allUsers)
                return WindowsRegistration.RegisterForAllUsers(executable, description, SalPDF.UI.ViewModels.MainWindowViewModel.AppVersion).Count == 0 ? 0 : 1;
            WindowsRegistration.Repair(executable, description, WindowsRegistration.StartMenuShortcut());
            return WindowsRegistration.Check(executable, WindowsRegistration.StartMenuShortcut()).Count == 0 ? 0 : 1;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or COMException or InvalidOperationException)
        {
            return 1;
        }
    }

    /// <summary>
    /// <c>SalPDF uninstall</c> (Settings › Apps, installation for all users): starts Velopack's Update.exe as administrator,
    /// since the folder is in Program Files; it closes SalPDF, runs the uninstall hook and removes the folder. 0 when it
    /// started, 1 when administrator permission was refused, 2 for a copy that is not installed.
    /// </summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static int UninstallCommand(bool silent)
    {
        var executable = PdfFileAssociation.ExecutablePath();
        if (!WindowsRegistration.IsInstalled(executable)) return 2;
        var root = Path.GetDirectoryName(Path.GetDirectoryName(executable))!;
        try
        {
            using var _ = System.Diagnostics.Process.Start(StoreMove.Uninstaller(root, forAllUsers: true, silent));
            return 0;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return 1; // refused (ERROR_CANCELLED) or Update.exe is missing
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
                if (WindowsRegistration.IsForAllUsers(executable)) RepairForAllUsers(executable);
                else RepairForCurrentUser(executable);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or COMException)
            {
                App.Log.Fail("Windows registration could not be repaired", ex);
            }
        });
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void RepairForCurrentUser(string executable)
    {
        var repaired = WindowsRegistration.Repair(executable, SalPDF.UI.Resources.Strings.PdfDocumentType, WindowsRegistration.StartMenuShortcut());
        if (repaired.Count > 0) App.Log.Info($"Windows registration repaired: {string.Join(", ", repaired)}.");
        // After an install or update Velopack has written its package version ("0.29.0-ci.28") in Settings › Apps.
        if (WindowsRegistration.ShowVersion(SalPDF.UI.ViewModels.MainWindowViewModel.AppVersion))
            App.Log.Info($"Settings > Apps shows version {SalPDF.UI.ViewModels.MainWindowViewModel.AppVersion}.");
    }

    /// <summary>
    /// An installation for all users: its registration for the computer cannot be repaired without administrator rights,
    /// so what is missing there is registered for this user instead. What Velopack made for this account after an update
    /// (a second entry in Settings › Apps, shortcuts beside the common ones) is removed.
    /// </summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void RepairForAllUsers(string executable)
    {
        var missing = WindowsRegistration.Check(executable, WindowsRegistration.StartMenuShortcut(allUsers: true), allUsers: true);
        if (missing.Any(m => m is "association" or "open-with" or "default-apps" or "app-paths" or "explorer-menu"))
        {
            var repaired = WindowsRegistration.Repair(executable, SalPDF.UI.Resources.Strings.PdfDocumentType, WindowsRegistration.StartMenuShortcut(), shortcutToo: false);
            App.Log.Info($"Registration for all users incomplete ({string.Join(", ", missing)}); registered for this user: {string.Join(", ", repaired)}.");
        }
        var removed = WindowsRegistration.RemoveUserCopies(executable);
        if (removed.Count > 0) App.Log.Info($"Removed per-user copies of the installation for all users: {string.Join(", ", removed)}.");
    }

    // Also used by the XAML previewer.
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
