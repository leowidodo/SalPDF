// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using SalPDF.Setup.Model;

namespace SalPDF.Setup.Tests;

/// <summary>Records what the wizard asks of the computer; changes nothing.</summary>
internal sealed class FakeSetupSystem : ISetupSystem
{
    public static readonly string Home = Path.Combine(Path.GetTempPath(), "salpdf-setup-tests");

    public string Version { get; init; } = "1.2.0";

    /// <summary>The usual folder for the current user (%LocalAppData%\Programs\SalPDF).</summary>
    public string UserFolder { get; init; } = Path.Combine(Home, "Programs", "SalPDF");

    /// <summary>The usual folder for all users (Program Files\SalPDF).</summary>
    public string AllUsersFolder { get; init; } = Path.Combine(Home, "Program Files", "SalPDF");

    public string DefaultFolder(InstallScope scope) => scope == InstallScope.AllUsers ? AllUsersFolder : UserFolder;

    public LegacyInstall? Legacy { get; init; }

    public VelopackInstall? Velopack { get; init; }

    /// <summary>Programs in the way, as FindBlockingAppsAsync reports them.</summary>
    public List<BlockingApp> Blockers { get; } = [];

    /// <summary>Programs "Force close" cannot end (they stay in <see cref="Blockers"/>).</summary>
    public HashSet<int> Unkillable { get; } = [];

    /// <summary>Added to <see cref="Blockers"/> when the installation step runs (a program opened meanwhile).</summary>
    public BlockingApp? AppearsWhileInstalling { get; set; }

    public string? FolderProblem { get; set; }

    /// <summary>Thrown by the step whose name starts with this text ("RemoveLegacy", "Install", ...).</summary>
    public (string Step, Exception Error)? Failure { get; set; }

    public List<string> Calls { get; } = [];

    /// <summary>The calls that change something (the checks for programs in the way left out).</summary>
    public List<string> Steps => [.. Calls.Where(call => call != "FindBlocking")];

    public LegacyInstall? FindLegacy() => Legacy;

    public VelopackInstall? FindVelopack() => Velopack;

    /// <summary>The SalPDF from the Microsoft Store on the computer.</summary>
    public string? StoreCopy { get; init; }

    public string? FindStoreCopy() => StoreCopy;

    public void LaunchStoreCopy() => Calls.Add("LaunchStoreCopy");

    public Task<IReadOnlyList<BlockingApp>> FindBlockingAppsAsync(string folder, CancellationToken cancellationToken)
    {
        Calls.Add("FindBlocking");
        return Task.FromResult<IReadOnlyList<BlockingApp>>([.. Blockers]);
    }

    public Task ForceCloseAsync(IReadOnlyList<BlockingApp> apps, CancellationToken cancellationToken)
    {
        Calls.Add($"ForceClose {string.Join(",", apps.Select(a => a.ProcessId))}");
        Blockers.RemoveAll(a => apps.Any(x => x.ProcessId == a.ProcessId) && !Unkillable.Contains(a.ProcessId));
        var failed = apps.Where(a => Unkillable.Contains(a.ProcessId)).Select(a => a.Name).ToList();
        return failed.Count == 0
            ? Task.CompletedTask
            : Task.FromException(new InvalidOperationException(string.Format(System.Globalization.CultureInfo.CurrentCulture,
                Resources.SetupStrings.ForceCloseFailed, string.Join(", ", failed))));
    }

    /// <summary>The scope of the last folder check.</summary>
    public InstallScope? CheckedScope { get; private set; }

    public string? CheckFolder(string folder, InstallScope scope)
    {
        CheckedScope = scope;
        return FolderProblem;
    }

    public Task RemoveLegacyAsync(LegacyInstall install, CancellationToken cancellationToken) => Step($"RemoveLegacy {install.Version}");

    public Task RemoveVelopackAsync(VelopackInstall install, CancellationToken cancellationToken) =>
        Step(install.Scope == InstallScope.AllUsers ? $"RemoveVelopackAllUsers {install.Folder}" : $"RemoveVelopack {install.Folder}");

    /// <summary>"Install &lt;folder&gt;" for the current user, "InstallAllUsers &lt;folder&gt;" for all users.</summary>
    public Task InstallAsync(string folder, InstallScope scope, CancellationToken cancellationToken)
    {
        if (scope == InstallScope.AllUsers) return Step($"InstallAllUsers {folder}");
        if (AppearsWhileInstalling is { } app)
        {
            Blockers.Add(app);
            Calls.Add($"Install {folder}");
            return Task.FromException(new InvalidOperationException("Velopack: Access is denied."));
        }
        return Step($"Install {folder}");
    }

    public void OpenDefaultAppsSettings(InstallScope scope) =>
        Calls.Add(scope == InstallScope.AllUsers ? "OpenDefaultApps AllUsers" : "OpenDefaultApps");

    public void Launch(string folder) => Calls.Add($"Launch {folder}");

    /// <summary>The reports sent (the reviewed text).</summary>
    public List<string> Reports { get; } = [];

    public string ComposeReport(string? errorMessage) => $"SalPDF setup error report{Environment.NewLine}Error: {errorMessage}";

    public string SendReport(string report)
    {
        Reports.Add(report);
        return Path.Combine(Home, "SalPDF-report.zip");
    }

    private Task Step(string call)
    {
        Calls.Add(call);
        return Failure is { } failure && call.StartsWith(failure.Step, StringComparison.Ordinal)
            ? Task.FromException(failure.Error)
            : Task.CompletedTask;
    }
}
