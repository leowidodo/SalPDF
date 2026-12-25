// Copyright (C) 2026 SalSoftware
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
/// The real installation on Windows. SalPDF is installed by the Velopack Setup.exe embedded in this wizard
/// (<c>--silent --installto</c>), so automatic updates keep working; SalPDF 0.28 is removed with <c>msiexec /x</c>.
/// <para>
/// For all users the wizard starts itself again as administrator (<see cref="ElevatedOption"/>, one UAC prompt): that copy
/// runs the Setup.exe into Program Files and <c>SalPDF register --all-users</c>, which registers SalPDF for the computer
/// (PDF association, common shortcuts, its own entry in Settings › Apps). No Windows Installer package (MSI) is used:
/// Velopack's MSI contains WiX UI dialogs under the MS-RL licence, which SalPDF does not ship (CLAUDE.md §2).
/// </para>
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

    /// <summary>SalPDF's entry in Settings › Apps: Velopack's (HKCU) or, for all users, SalPDF's own (HKLM).</summary>
    private const string UninstallKey = $@"Software\Microsoft\Windows\CurrentVersion\Uninstall\{PackId}";

    /// <summary>
    /// First argument of the wizard started again as administrator: <c>--elevated install|remove &lt;work folder&gt; &lt;folder&gt;</c>.
    /// </summary>
    public const string ElevatedOption = "--elevated";

    /// <summary>Exit code of the elevated copy when SalPDF was installed but could not be registered for all users.</summary>
    internal const int RegistrationFailedExit = 90;

    /// <summary>Exit code of the elevated copy after an unexpected error (its message is in setup.log).</summary>
    internal const int ElevatedErrorExit = 91;

    private readonly string _workDirectory;

    public WindowsSetupSystem()
        : this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create), "SalPDF-Setup"))
    {
    }

    /// <summary>With the work folder (logs, the extracted Setup.exe) of the wizard that started this copy as administrator.</summary>
    private WindowsSetupSystem(string workDirectory) => _workDirectory = workDirectory;

    public string Version { get; } = ReadVersion();

    public string DefaultFolder(InstallScope scope) => scope == InstallScope.AllUsers
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), InstallFolder.AppFolderName)
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", InstallFolder.AppFolderName);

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

    /// <summary>The installation for all users first: Velopack may also have left its own entry for the administrator's account.</summary>
    public VelopackInstall? FindVelopack() =>
        Find(Registry.LocalMachine, InstallScope.AllUsers) ?? Find(Registry.CurrentUser, InstallScope.CurrentUser);

    private static VelopackInstall? Find(RegistryKey hive, InstallScope scope)
    {
        using var key = hive.OpenSubKey(UninstallKey);
        if (key?.GetValue("InstallLocation") is not string folder || !Directory.Exists(folder)) return null;
        return new VelopackInstall(key.GetValue("DisplayVersion") as string ?? "?", Path.TrimEndingDirectorySeparator(folder),
            key.GetValue("QuietUninstallString") as string, scope);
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

    public string? CheckFolder(string folder, InstallScope scope)
    {
        if (scope == InstallScope.AllUsers && InstallFolder.IsInside(folder, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)))
            return SetupStrings.FolderInProfile;
        var existed = Directory.Exists(folder);
        if (existed && Directory.EnumerateFileSystemEntries(folder).Any() && !IsSalPdfFolder(folder))
            return SetupStrings.FolderNotEmpty;
        // For all users the folder is written as administrator; without those rights it usually cannot be now.
        if (scope == InstallScope.AllUsers) return null;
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
        if (install.Scope == InstallScope.AllUsers)
        {
            Log($"uninstalling SalPDF {install.Version} for all users from {install.Folder}");
            var code = await RunElevatedAsync("remove", install.Folder, SetupStrings.AllUsersRemoveRefused, cancellationToken).ConfigureAwait(false);
            Log($"elevated remove exit {code}");
            if (code != 0) throw new InvalidOperationException(string.Format(CultureInfo.CurrentCulture, SetupStrings.OldVersionRemoveFailed, code));
            return;
        }
        var updater = Path.Combine(install.Folder, "Update.exe");
        if (!File.Exists(updater)) return;
        Log($"uninstalling SalPDF {install.Version} from {install.Folder}");
        var exit = await RunAsync(updater, ["--uninstall", "--silent"], StepTimeout, cancellationToken).ConfigureAwait(false);
        if (exit != 0) throw new InvalidOperationException(string.Format(CultureInfo.CurrentCulture, SetupStrings.OldVersionRemoveFailed, exit));
    }

    public async Task InstallAsync(string folder, InstallScope scope, CancellationToken cancellationToken)
    {
        if (scope == InstallScope.AllUsers)
        {
            Log($"installing SalPDF {Version} for all users into {folder}");
            var code = await RunElevatedAsync("install", folder, SetupStrings.AllUsersElevationRefused, cancellationToken).ConfigureAwait(false);
            Log($"elevated install exit {code}");
            if (code == RegistrationFailedExit)
                throw new InvalidOperationException(string.Format(CultureInfo.CurrentCulture, SetupStrings.AllUsersRegisterFailed, LogPath));
            if (code != 0) throw new InvalidOperationException(string.Format(CultureInfo.CurrentCulture, SetupStrings.InstallFailed, code, LogPath));
            return;
        }
        // Not under %TEMP%: some organisations block programs started from there.
        var work = Path.Combine(_workDirectory, Guid.NewGuid().ToString("N"));
        try
        {
            Log($"installing SalPDF {Version} into {folder}");
            var exit = await RunSetupAsync(work, folder, cancellationToken).ConfigureAwait(false);
            if (exit != 0) throw new InvalidOperationException(string.Format(CultureInfo.CurrentCulture, SetupStrings.InstallFailed, exit, LogPath));
            await RegisterAsync(folder, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            DeleteQuietly(work);
        }
    }

    /// <summary>Writes the embedded Velopack Setup.exe into <paramref name="work"/> and runs it; returns its exit code.</summary>
    private async Task<int> RunSetupAsync(string work, string folder, CancellationToken cancellationToken)
    {
        var setup = Path.Combine(work, "SalPDF-Velopack-Setup.exe");
        await using (var payload = typeof(WindowsSetupSystem).Assembly.GetManifestResourceStream(PayloadName))
        {
            if (payload is null) throw new InvalidOperationException(SetupStrings.PayloadMissing);
            Directory.CreateDirectory(work);
            await using var file = File.Create(setup);
            await payload.CopyToAsync(file, cancellationToken).ConfigureAwait(false);
        }
        var velopackLog = Path.Combine(_workDirectory, "velopack-setup.log");
        var exit = await RunAsync(setup, InstallArguments(folder, velopackLog), StepTimeout, cancellationToken).ConfigureAwait(false);
        Log($"velopack setup exit {exit}");
        if (exit != 0) LogTail(velopackLog, 25);
        return exit;
    }

    private static void DeleteQuietly(string folder)
    {
        try { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    // ------------------------------------------------------------------------------------------------ all users

    /// <summary>
    /// Starts this wizard again as administrator for <paramref name="action"/> and waits for it; returns its exit code.
    /// Refusing the UAC prompt throws <see cref="OperationCanceledException"/> with <paramref name="refused"/>.
    /// </summary>
    private async Task<int> RunElevatedAsync(string action, string folder, string refused, CancellationToken cancellationToken)
    {
        var self = Environment.ProcessPath ?? throw new InvalidOperationException(SetupStrings.PayloadMissing);
        var start = new ProcessStartInfo(self) { UseShellExecute = true, Verb = "runas" };
        foreach (var argument in new[] { ElevatedOption, action, _workDirectory, folder }) start.ArgumentList.Add(argument);
        Process? process;
        try
        {
            process = Process.Start(start);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) // ERROR_CANCELLED: the UAC prompt was refused
        {
            Log("administrator permission refused");
            throw new OperationCanceledException(refused, ex);
        }
        if (process is null) throw new InvalidOperationException(string.Format(CultureInfo.CurrentCulture, SetupStrings.InstallFailed, -1, LogPath));
        using (process)
        {
            // The copy stops its own steps after StepTimeout; a process running as administrator cannot be ended from here.
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(StepTimeout * 2 + TimeSpan.FromMinutes(1));
            try
            {
                await process.WaitForExitAsync(limit.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new TimeoutException(string.Format(CultureInfo.CurrentCulture, SetupStrings.StepTimedOut,
                    Path.GetFileName(self), (int)(StepTimeout * 2).TotalMinutes));
            }
            return process.ExitCode;
        }
    }

    /// <summary>
    /// The wizard started again as administrator (<c>--elevated install|remove &lt;work folder&gt; &lt;folder&gt;</c>):
    /// installs SalPDF for all users into <paramref name="folder"/> or removes that installation. Writes to the setup.log
    /// of the wizard that started it; returns the exit code that wizard reads.
    /// </summary>
    public static int RunElevated(string action, string workDirectory, string folder)
    {
        var system = new WindowsSetupSystem(workDirectory);
        try
        {
            return action switch
            {
                "install" => system.InstallForAllUsersAsync(folder).GetAwaiter().GetResult(),
                "remove" => system.RemoveForAllUsersAsync(folder).GetAwaiter().GetResult(),
                _ => ElevatedErrorExit,
            };
        }
#pragma warning disable CA1031 // The wizard that started this copy reports the failure; it reads the message in setup.log.
        catch (Exception ex) when (ex is not OutOfMemoryException)
#pragma warning restore CA1031
        {
            system.Log($"as administrator: {ex.GetType().Name}: {ex.Message}");
            return ElevatedErrorExit;
        }
    }

    private async Task<int> InstallForAllUsersAsync(string folder)
    {
        Log($"as administrator: installing SalPDF {Version} into {folder}");
        // The Setup.exe is written where only administrators can change it, not in the user's folder: this copy runs it
        // with administrator rights. Program Files, as programs started from elsewhere may be blocked on managed computers.
        var work = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "SalPDF-Setup", Guid.NewGuid().ToString("N"));
        try
        {
            var exit = await RunSetupAsync(work, folder, CancellationToken.None).ConfigureAwait(false);
            if (exit != 0) return exit;
        }
        finally
        {
            DeleteQuietly(work);
            try { Directory.Delete(Path.GetDirectoryName(work)!); }
            catch (IOException) { } // not empty: another installation is running
            catch (UnauthorizedAccessException) { }
        }
        var program = Path.Combine(folder, "current", "SalPDF.exe");
        if (!File.Exists(program))
        {
            Log($"register skipped: {program} not found");
            return RegistrationFailedExit;
        }
        var registered = await RunAsync(program, ["register", "--all-users"], TimeSpan.FromMinutes(1), CancellationToken.None).ConfigureAwait(false);
        Log($"register --all-users exit {registered}");
        return registered == 0 ? 0 : RegistrationFailedExit;
    }

    private async Task<int> RemoveForAllUsersAsync(string folder)
    {
        var updater = Path.Combine(folder, "Update.exe");
        Log($"as administrator: uninstalling SalPDF from {folder}");
        var exit = File.Exists(updater)
            ? await RunAsync(updater, ["--uninstall", "--silent"], StepTimeout, CancellationToken.None).ConfigureAwait(false)
            : 0;
        Log($"velopack uninstall exit {exit}");
        // SalPDF's uninstall hook removes the entry in Settings › Apps; if it could not run, the entry would point nowhere.
        using (var key = Registry.LocalMachine.OpenSubKey(UninstallKey))
        {
            if (key?.GetValue("InstallLocation") is not string location || !InstallFolder.Same(location, folder)) return exit;
        }
        Registry.LocalMachine.DeleteSubKeyTree(UninstallKey, throwOnMissingSubKey: false);
        return exit;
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

    public void OpenDefaultAppsSettings(InstallScope scope)
    {
        // Windows 11 opens SalPDF's own page (registered for the user or, for all users, the computer); Windows 10 ignores
        // the parameter and shows Default apps.
        var page = scope == InstallScope.AllUsers ? "ms-settings:defaultapps?registeredAppMachine=SalPDF" : "ms-settings:defaultapps?registeredAppUser=SalPDF";
        foreach (var uri in new[] { page, "ms-settings:defaultapps" })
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

    /// <summary>The identity of SalPDF in the Microsoft Store (docs/MICROSOFT-STORE.md).</summary>
    private const string StoreFamily = "SalSoftware.SalPDF_0m63b2dp1cmyr";

    public string? FindStoreCopy() => PackageVersion(StoreFamily) is { } version
        ? ProductVersion.Display($"{version.Major - 1}.{version.Minor}.{version.Build}") // 0.29.4 is 1.29.4.0 there
        : null;

    /// <summary>The version of the package <paramref name="family"/> installed for this user, from its full name (name_version_architecture__publisher).</summary>
    internal static unsafe Version? PackageVersion(string family)
    {
        uint count = 0, length = 0;
        if (GetPackagesByPackageFamily(family, ref count, null, ref length, null) != ErrorInsufficientBuffer || count == 0) return null;
        var names = new nint[count];
        var buffer = new char[length];
        fixed (nint* first = names)
        fixed (char* text = buffer)
        {
            if (GetPackagesByPackageFamily(family, ref count, first, ref length, text) != 0 || count == 0) return null;
            return new string((char*)first[0]).Split('_') is [_, var version, ..] && System.Version.TryParse(version, out var parsed) ? parsed : null;
        }
    }

    private const int ErrorInsufficientBuffer = 122;

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static unsafe partial int GetPackagesByPackageFamily(string family, ref uint count, nint* names, ref uint length, char* buffer);

    public void LaunchStoreCopy()
    {
        using var _ = Process.Start(new ProcessStartInfo("explorer.exe", $@"shell:AppsFolder\{StoreFamily}!SalPDF") { UseShellExecute = true });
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
        ErrorReport.Compose("SalPDF setup error report", Version, // the exact build (0.29.0-ci.28)
            [LogPath, Path.Combine(_workDirectory, "velopack-setup.log")], DateTimeOffset.Now, errorMessage);

    public string SendReport(string report)
    {
        var zip = ErrorReport.Save(Path.Combine(_workDirectory, "reports"), report, DateTimeOffset.Now);
        Log($"error report saved ({new FileInfo(zip).Length} bytes)");
        try
        {
            using (Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { $"/select,{zip}" }, UseShellExecute = false })) { }
            using (Process.Start(new ProcessStartInfo(ErrorReport.MailTo(Version, Path.GetFileName(zip), null).OriginalString) { UseShellExecute = true })) { }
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
