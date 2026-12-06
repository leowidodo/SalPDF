// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using SalPDF.Setup.Model;

namespace SalPDF.Setup.Tests;

/// <summary>Records what the wizard asks of the computer; changes nothing.</summary>
internal sealed class FakeSetupSystem : ISetupSystem
{
    public static readonly string Home = Path.Combine(Path.GetTempPath(), "salpdf-setup-tests");

    public string Version { get; init; } = "1.2.0";

    public string DefaultFolder { get; init; } = Path.Combine(Home, "Programs", "SalPDF");

    public LegacyInstall? Legacy { get; init; }

    public VelopackInstall? Velopack { get; init; }

    public bool Running { get; set; }

    public string? FolderProblem { get; set; }

    /// <summary>Thrown by the step whose name starts with this text ("RemoveLegacy", "Install", ...).</summary>
    public (string Step, Exception Error)? Failure { get; set; }

    public List<string> Calls { get; } = [];

    public LegacyInstall? FindLegacy() => Legacy;

    public VelopackInstall? FindVelopack() => Velopack;

    public bool IsSalPdfRunning() => Running;

    public string? CheckFolder(string folder) => FolderProblem;

    public Task RemoveLegacyAsync(LegacyInstall install, CancellationToken cancellationToken) => Step($"RemoveLegacy {install.Version}");

    public Task RemoveVelopackAsync(VelopackInstall install, CancellationToken cancellationToken) => Step($"RemoveVelopack {install.Folder}");

    public Task InstallAsync(string folder, CancellationToken cancellationToken) => Step($"Install {folder}");

    public void OpenDefaultAppsSettings() => Calls.Add("OpenDefaultApps");

    public void Launch(string folder) => Calls.Add($"Launch {folder}");

    private Task Step(string call)
    {
        Calls.Add(call);
        return Failure is { } failure && call.StartsWith(failure.Step, StringComparison.Ordinal)
            ? Task.FromException(failure.Error)
            : Task.CompletedTask;
    }
}
