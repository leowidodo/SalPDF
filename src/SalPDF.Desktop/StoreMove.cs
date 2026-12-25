// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using SalPDF.UI;
using SalPDF.UI.Services;
using SalPDF.UI.ViewModels;

namespace SalPDF.Desktop;

/// <summary>
/// Leads a SalPDF from the installer to the Microsoft Store: is the Store there and allowed, does it have this version or a
/// newer one, and the move itself. The Store cannot remove this copy, so it goes before the Store installs its own.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed partial class StoreMove(string executable) : IStoreMove
{
    private const string ProductId = "9P0ZZR8ZTCX1";

    /// <summary>The Store's public catalogue: what is for sale now. Nothing about the user or the computer is sent.</summary>
    private static readonly Uri Catalog =
        new($"https://displaycatalog.mp.microsoft.com/v7.0/products?bigIds={ProductId}&market=US&languages=en-US&fieldsTemplate=Details");

    private const string StoreFamily = "Microsoft.WindowsStore_8wekyb3d8bbwe";

    /// <summary>MinVersion in packaging/msix/AppxManifest.xml.</summary>
    private const int OldestWindowsBuild = 17763;

    private static readonly TimeSpan CatalogTimeout = TimeSpan.FromSeconds(8);

    public bool ForAllUsers => WindowsRegistration.IsForAllUsers(executable);

    public async Task<string?> FindAsync(CancellationToken cancellationToken = default)
    {
        if (!StoreCanInstall()) return null;
        try
        {
            var own = MainWindowViewModel.AppFullVersion;
            // Lets a test build try the move before its version is in the Store (docs/MICROSOFT-STORE.md).
            if (own.Contains('-', StringComparison.Ordinal) && Environment.GetEnvironmentVariable("SALPDF_STORE_VERSION") is { Length: > 0 } pretended)
                return NotOlder(Version.TryParse(pretended, out var version) ? version : null, own);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(CatalogTimeout);
            using var http = new HttpClient();
            return NotOlder(Newest(await http.GetStringAsync(Catalog, timeout.Token).ConfigureAwait(false), RuntimeInformation.OSArchitecture), own);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
        {
            App.Log.Warn($"The Microsoft Store could not be asked for its version: {ex.Message}");
            return null;
        }
    }

    /// <summary>The newest SalPDF for this kind of computer in the catalogue's answer, as SalPDF counts its versions.</summary>
    internal static Version? Newest(string catalog, Architecture architecture)
    {
        var kind = architecture == Architecture.Arm64 ? "arm64" : "x64";
        return PackageName().Matches(catalog)
            .Where(m => m.Groups[4].Value == kind)
            // The Store wants the first number above 0: 0.29.4 is 1.29.4.0 there (packaging/msix.sh).
            .Select(m => new Version(Number(m, 1) - 1, Number(m, 2), Number(m, 3)))
            .Max();
    }

    private static int Number(Match match, int group) => int.Parse(match.Groups[group].Value, CultureInfo.InvariantCulture);

    /// <summary><paramref name="store"/> when it is not older than this copy; a test build counts as its release.</summary>
    internal static string? NotOlder(Version? store, string own) =>
        store is not null && Version.TryParse(own.Split('-', '+')[0], out var mine) && store >= mine ? store.ToString() : null;

    [GeneratedRegex("""
        "PackageFullName"\s*:\s*"SalSoftware\.SalPDF_([1-9]\d{0,5})\.(\d{1,6})\.(\d{1,6})\.\d{1,6}_(x64|arm64)_
        """, RegexOptions.CultureInvariant)]
    private static partial Regex PackageName();

    /// <summary>The Store is on this computer for this user, and the organisation that manages it has not blocked it.</summary>
    private static bool StoreCanInstall()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, OldestWindowsBuild)) return false;
        return !IsBlocked(Registry.LocalMachine) && !IsBlocked(Registry.CurrentUser) && StorePackage.IsInstalled(StoreFamily);
    }

    private static readonly string[] Policies = ["RemoveWindowsStore", "DisableStoreApps", "RequirePrivateStoreOnly"];

    internal static bool IsBlocked(RegistryKey hive)
    {
        try
        {
            using var policy = hive.OpenSubKey(@"Software\Policies\Microsoft\WindowsStore");
            return policy is not null && Policies.Any(name => policy.GetValue(name) is 1);
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException)
        {
            return true; // cannot be told: better to stay
        }
    }

    public void MoveAndExit()
    {
        try
        {
            using var uninstaller = Process.Start(Uninstaller(Path.GetDirectoryName(Path.GetDirectoryName(executable))!, ForAllUsers, silent: true))
                ?? throw new InvalidOperationException("The uninstaller did not start.");
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) // ERROR_CANCELLED: refused
        {
            throw new OperationCanceledException(ex.Message, ex);
        }
        // Opened now, as this process is about to end; the uninstaller is done long before anyone has chosen Install.
        try
        {
            using var _ = Process.Start(new ProcessStartInfo($"ms-windows-store://pdp/?ProductId={ProductId}") { UseShellExecute = true });
        }
        catch (Win32Exception ex)
        {
            App.Log.Warn($"The Microsoft Store did not open: {ex.Message}");
        }
        Environment.Exit(0);
    }

    /// <summary>
    /// Velopack's uninstaller in <paramref name="root"/>: it closes SalPDF, runs the uninstall hook and removes the folder;
    /// as administrator for an installation for all users, since that is in Program Files. Settings are not touched.
    /// </summary>
    internal static ProcessStartInfo Uninstaller(string root, bool forAllUsers, bool silent)
    {
        var start = new ProcessStartInfo(Path.Combine(root, "Update.exe"))
        {
            UseShellExecute = forAllUsers, // needed for "runas"
            Verb = forAllUsers ? "runas" : "",
            // Not in the folder being removed.
            WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        };
        start.ArgumentList.Add("--uninstall");
        if (silent) start.ArgumentList.Add("--silent");
        return start;
    }
}
