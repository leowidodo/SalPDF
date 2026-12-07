// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Microsoft.Win32;
using SalPDF.Core;
using SalPDF.Setup.Resources;
using SalPDF.UI.Services;

namespace SalPDF.Setup.Model;

/// <summary>
/// The real installation on Windows. SalPDF is installed per user by the Velopack Setup.exe embedded in this wizard
/// (<c>--silent --installto</c>), so automatic updates keep working; SalPDF 0.28 is removed with <c>msiexec /x</c>.
/// Steps are logged to %LocalAppData%\SalPDF-Setup\setup.log (no document data, nothing leaves the computer).
/// </summary>
[SupportedOSPlatform("windows")]
public sealed partial class WindowsSetupSystem : ISetupSystem
{
    /// <summary>UpgradeCode of the SalPDF 0.28 MSI (installer/Package.wxs of 0.28).</summary>
    internal const string LegacyUpgradeCode = "{DCEAC370-7B07-4CA0-8398-784E4A6D442A}";

    /// <summary>Velopack package id (packaging/pack.sh): the name of the uninstall entry and of the launcher.</summary>
    private const string PackId = "SalPDF";

    /// <summary>
    /// Longest wait for the Velopack Setup.exe or Update.exe. They normally finish within a minute; a hung one is stopped
    /// so the wizard reports an error instead of waiting forever.
    /// </summary>
    internal static readonly TimeSpan StepTimeout = TimeSpan.FromMinutes(10);

    private const string PayloadName = "SalPDF.Setup.Payload";

    private readonly string _workDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create), "SalPDF-Setup");

    public string Version { get; } = ReadVersion();

    public string DefaultFolder => FindVelopack()?.Folder ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", InstallFolder.AppFolderName);

    public LegacyInstall? FindLegacy()
    {
        var product = new char[39];
        try
        {
            if (MsiEnumRelatedProducts(LegacyUpgradeCode, 0, 0, product) != 0) return null;
        }
        catch (DllNotFoundException)
        {
            return null;
        }
        var code = new string(product).TrimEnd('\0');
        var version = new char[64];
        var length = (uint)version.Length;
        var versionText = MsiGetProductInfo(code, "VersionString", version, ref length) == 0
            ? new string(version, 0, (int)length)
            : "0.28";
        return new LegacyInstall(code, versionText);
    }

    public VelopackInstall? FindVelopack()
    {
        using var key = Registry.CurrentUser.OpenSubKey($@"Software\Microsoft\Windows\CurrentVersion\Uninstall\{PackId}");
        if (key?.GetValue("InstallLocation") is not string folder || !Directory.Exists(folder)) return null;
        return new VelopackInstall(key.GetValue("DisplayVersion") as string ?? "?", folder, key.GetValue("QuietUninstallString") as string);
    }

    public Task<IReadOnlyList<BlockingApp>> FindBlockingAppsAsync(string folder, CancellationToken cancellationToken) =>
        Task.Run<IReadOnlyList<BlockingApp>>(() =>
        {
            var ids = new HashSet<int>();
            foreach (var process in Process.GetProcessesByName("SalPDF"))
                using (process) ids.Add(process.Id);
            ids.UnionWith(FolderUsers.Find(folder, cancellationToken));
            ids.Remove(Environment.ProcessId);
            var apps = new List<BlockingApp>();
            foreach (var id in ids)
                if (Describe(id) is { } app) apps.Add(app);
            apps.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name));
            // Names only: window titles can name the user's documents.
            if (apps.Count > 0) Log($"in use: {string.Join(", ", apps.Select(a => $"{a.Name} ({a.ProcessId})"))}");
            return apps;
        }, cancellationToken);

    /// <summary>The name users know (the file description, e.g. "Microsoft Word") and the main window title.</summary>
    private static BlockingApp? Describe(int id)
    {
        try
        {
            using var process = Process.GetProcessById(id);
            string name = process.ProcessName;
            DateTime? started = null;
            try
            {
                var description = process.MainModule?.FileVersionInfo.FileDescription;
                if (!string.IsNullOrWhiteSpace(description)) name = description.Trim();
                started = process.StartTime;
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException)
            {
                // protected or another user's program: the process name will do
            }
            var title = process.MainWindowTitle;
            return new BlockingApp(id, name, string.IsNullOrWhiteSpace(title) ? null : title.Trim(), started);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return null; // it has exited
        }
    }

    public async Task ForceCloseAsync(IReadOnlyList<BlockingApp> apps, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(apps);
        Log($"force closing: {string.Join(", ", apps.Select(a => $"{a.Name} ({a.ProcessId})"))}");
        var failed = await ProcessCloser.KillAsync(apps, cancellationToken).ConfigureAwait(false);
        if (failed.Count > 0)
        {
            Log($"could not close: {string.Join(", ", failed)}");
            throw new InvalidOperationException(string.Format(CultureInfo.CurrentCulture, SetupStrings.ForceCloseFailed, string.Join(", ", failed)));
        }
    }

    public string? CheckFolder(string folder)
    {
        var existed = Directory.Exists(folder);
        if (existed && Directory.EnumerateFileSystemEntries(folder).Any() && !IsSalPdfFolder(folder))
            return SetupStrings.FolderNotEmpty;
        try
        {
            Directory.CreateDirectory(folder);
            var probe = Path.Combine(folder, $".salpdf-setup-{Guid.NewGuid():N}");
            File.WriteAllBytes(probe, []);
            File.Delete(probe);
            if (!existed) Directory.Delete(folder);
            return null;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            Log($"folder {folder} not writable: {ex.Message}");
            return SetupStrings.FolderNotWritable;
        }
    }

    /// <summary>A folder Velopack installed SalPDF into (its updater and launcher are there).</summary>
    private static bool IsSalPdfFolder(string folder) =>
        File.Exists(Path.Combine(folder, "Update.exe")) || Directory.Exists(Path.Combine(folder, "current"));

    public async Task RemoveLegacyAsync(LegacyInstall install, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(install);
        Log($"removing SalPDF {install.Version} ({install.ProductCode})");
        var start = new ProcessStartInfo("msiexec.exe")
        {
            UseShellExecute = true, // needed for "runas": Windows asks for administrator rights
            Verb = "runas",
            Arguments = $"/x {install.ProductCode} /qn /norestart",
        };
        Process? process;
        try
        {
            process = Process.Start(start);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) // ERROR_CANCELLED: the UAC prompt was refused
        {
            throw new OperationCanceledException(SetupStrings.LegacyElevationRefused, ex);
        }
        if (process is null) throw new InvalidOperationException(string.Format(CultureInfo.CurrentCulture, SetupStrings.LegacyRemoveFailed, -1));
        using (process)
        {
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            Log($"msiexec exit {process.ExitCode}");
            switch (process.ExitCode)
            {
                case 0 or 1605 or 1614 or 1641 or 3010: return; // done, not installed, or done after a restart
                case 1602: throw new OperationCanceledException(SetupStrings.LegacyElevationRefused);
                default: throw new InvalidOperationException(string.Format(CultureInfo.CurrentCulture, SetupStrings.LegacyRemoveFailed, process.ExitCode));
            }
        }
    }

    public async Task RemoveVelopackAsync(VelopackInstall install, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(install);
        var updater = Path.Combine(install.Folder, "Update.exe");
        if (!File.Exists(updater)) return;
        Log($"uninstalling SalPDF {install.Version} from {install.Folder}");
        var exit = await RunAsync(updater, ["--uninstall", "--silent"], StepTimeout, cancellationToken).ConfigureAwait(false);
        if (exit != 0) throw new InvalidOperationException(string.Format(CultureInfo.CurrentCulture, SetupStrings.OldVersionRemoveFailed, exit));
    }

    public async Task InstallAsync(string folder, CancellationToken cancellationToken)
    {
        // Not under %TEMP%: some organisations block programs started from there.
        var work = Path.Combine(_workDirectory, Guid.NewGuid().ToString("N"));
        var setup = Path.Combine(work, "SalPDF-Velopack-Setup.exe");
        try
        {
            await using (var payload = typeof(WindowsSetupSystem).Assembly.GetManifestResourceStream(PayloadName))
            {
                if (payload is null) throw new InvalidOperationException(SetupStrings.PayloadMissing);
                Directory.CreateDirectory(work);
                await using var file = File.Create(setup);
                await payload.CopyToAsync(file, cancellationToken).ConfigureAwait(false);
            }
            Log($"installing SalPDF {Version} into {folder}");
            var velopackLog = Path.Combine(_workDirectory, "velopack-setup.log");
            var exit = await RunAsync(setup, InstallArguments(folder, velopackLog), StepTimeout, cancellationToken).ConfigureAwait(false);
            Log($"velopack setup exit {exit}");
            if (exit != 0) LogTail(velopackLog, 25);
            if (exit != 0) throw new InvalidOperationException(string.Format(CultureInfo.CurrentCulture, SetupStrings.InstallFailed, exit, LogPath));
            await RegisterAsync(folder, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            try { if (Directory.Exists(work)) Directory.Delete(work, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>
    /// "SalPDF register" in the installed copy: puts back the PDF association, App Paths and the Start menu shortcut if
    /// Velopack's install hook left any of them out (SalPDF then seemed not to be installed: missing from "Open with" and
    /// search). Not being able to does not fail the installation; the app checks again when it starts.
    /// </summary>
    private async Task RegisterAsync(string folder, CancellationToken cancellationToken)
    {
        var program = Path.Combine(folder, "current", "SalPDF.exe");
        if (!File.Exists(program))
        {
            Log($"register skipped: {program} not found");
            return;
        }
        try
        {
            var exit = await RunAsync(program, ["register"], TimeSpan.FromMinutes(1), cancellationToken).ConfigureAwait(false);
            Log($"register exit {exit}");
        }
        catch (Exception ex) when (ex is Win32Exception or TimeoutException or InvalidOperationException)
        {
            Log($"register failed: {ex.Message}");
        }
    }

    public void OpenDefaultAppsSettings()
    {
        // Windows 11 opens SalPDF's own page; Windows 10 ignores the parameter and shows Default apps.
        foreach (var uri in new[] { "ms-settings:defaultapps?registeredAppUser=SalPDF", "ms-settings:defaultapps" })
        {
            try
            {
                using var _ = Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true });
                return;
            }
            catch (Win32Exception ex)
            {
                Log($"cannot open {uri}: {ex.Message}");
            }
        }
    }

    public void Launch(string folder)
    {
        // The program in "current", as the Start menu shortcut does: managed computers may block Velopack's small
        // launcher beside it ("This app has been blocked by your administrator").
        var program = Path.Combine(folder, "current", "SalPDF.exe");
        if (!File.Exists(program)) program = Path.Combine(folder, "SalPDF.exe");
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        using var _ = Process.Start(new ProcessStartInfo(program) { UseShellExecute = true, WorkingDirectory = home });
    }

    public string ComposeReport(string? errorMessage) =>
        ErrorReport.Compose("SalPDF setup error report", ProductVersion.Display(Version),
            [LogPath, Path.Combine(_workDirectory, "velopack-setup.log")], DateTimeOffset.Now, errorMessage);

    public string SendReport(string report)
    {
        var zip = ErrorReport.Save(Path.Combine(_workDirectory, "reports"), report, DateTimeOffset.Now);
        Log($"error report saved ({new FileInfo(zip).Length} bytes)");
        try
        {
            using (Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { $"/select,{zip}" }, UseShellExecute = false })) { }
            using (Process.Start(new ProcessStartInfo(ErrorReport.MailTo(ProductVersion.Display(Version), Path.GetFileName(zip), null).OriginalString) { UseShellExecute = true })) { }
        }
        catch (Win32Exception ex)
        {
            Log($"cannot open the folder or the email program: {ex.Message}");
        }
        return zip;
    }

    private string LogPath => Path.Combine(_workDirectory, "setup.log");

    private void Log(string message)
    {
        try
        {
            Directory.CreateDirectory(_workDirectory);
            File.AppendAllText(LogPath, string.Create(CultureInfo.InvariantCulture, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {message}{Environment.NewLine}"),
                Encoding.UTF8);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>
    /// Arguments for the Velopack Setup.exe. Nothing after "--": Velopack 1.2.161 panics before it logs anything when
    /// app arguments follow "--" (velopack issue #1039) and then hangs without a window. A silent Setup.exe does not
    /// start the app afterwards anyway; the wizard offers "Open SalPDF" itself.
    /// Its own log (<paramref name="logFile"/>, verbose) makes a failure readable next to setup.log.
    /// </summary>
    internal static string[] InstallArguments(string folder, string logFile) =>
        ["--silent", "--verbose", "--log", logFile, "--installto", folder];

    /// <summary>Copies the end of another log (Velopack's) into setup.log, so one file explains a failure.</summary>
    private void LogTail(string file, int lines)
    {
        try
        {
            if (!File.Exists(file))
            {
                Log($"(no log at {file}: another SalPDF installer may still be running)");
                return;
            }
            foreach (var line in File.ReadLines(file).TakeLast(lines)) Log("  velopack: " + line);
        }
        catch (IOException ex)
        {
            Log($"(cannot read {file}: {ex.Message})");
        }
        catch (UnauthorizedAccessException ex)
        {
            Log($"(cannot read {file}: {ex.Message})");
        }
    }

    /// <summary>Runs a program and returns its exit code; one still running after <paramref name="timeout"/> is stopped.</summary>
    internal static async Task<int> RunAsync(string program, IEnumerable<string> arguments, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(program) { UseShellExecute = false, CreateNoWindow = true };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new InvalidOperationException($"Cannot start {program}.");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(timeout);
        try
        {
            await process.WaitForExitAsync(limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { } // it has just exited
            catch (Win32Exception) { }
            cancellationToken.ThrowIfCancellationRequested();
            throw new TimeoutException(string.Format(CultureInfo.CurrentCulture, SetupStrings.StepTimedOut,
                Path.GetFileName(program), (int)timeout.TotalMinutes));
        }
        return process.ExitCode;
    }

    private static string ReadVersion()
    {
        var informational = typeof(WindowsSetupSystem).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        return informational is null ? "0.0.0" : informational.Split('+')[0];
    }

    // Windows Installer (msi.dll): the products of an upgrade code, and one property of a product.
    [LibraryImport("msi.dll", EntryPoint = "MsiEnumRelatedProductsW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint MsiEnumRelatedProducts(string upgradeCode, uint reserved, uint index, [Out] char[] productCode);

    [LibraryImport("msi.dll", EntryPoint = "MsiGetProductInfoW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint MsiGetProductInfo(string product, string property, [Out] char[] value, ref uint length);
}
