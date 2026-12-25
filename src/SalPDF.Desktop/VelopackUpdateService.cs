// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using SalPDF.UI.Services;
using Velopack;
using Velopack.Sources;

namespace SalPDF.Desktop;

/// <summary>
/// Updates from the GitHub Releases of the public repository. It is contacted when the user asks, and once at the start
/// of SalPDF unless the user turned that off; no data other than the HTTP request itself is sent.
/// </summary>
internal sealed class VelopackUpdateService : IUpdateService
{
    private readonly UpdateManager _manager;
    private UpdateInfo? _pending;

    public VelopackUpdateService(Uri repositoryUrl)
    {
        ArgumentNullException.ThrowIfNull(repositoryUrl);
        var stable = new UpdateManager(new GithubSource(repositoryUrl.ToString(), accessToken: null, prerelease: false));
        // A test build (0.1.0-ci.17) follows the test builds; a release only the releases.
        _manager = stable.CurrentVersion?.IsPrerelease == true
            ? new UpdateManager(new GithubSource(repositoryUrl.ToString(), accessToken: null, prerelease: true))
            : stable;
    }

    public bool IsInstalled => _manager.IsInstalled;

    /// <summary>Unpacked from the ZIP: Windows does not know it, so there is nothing to uninstall.</summary>
    public bool IsPortable => _manager.IsPortable;

    public async Task<UpdateCheckResult> CheckAsync(CancellationToken cancellationToken = default)
    {
        if (!_manager.IsInstalled) return new UpdateCheckResult(UpdateCheckStatus.NotInstalled);
        _pending = await _manager.CheckForUpdatesAsync().WaitAsync(cancellationToken).ConfigureAwait(false);
        return _pending is null
            ? new UpdateCheckResult(UpdateCheckStatus.UpToDate)
            : new UpdateCheckResult(UpdateCheckStatus.Available, _pending.TargetFullRelease.Version.ToString(), _pending.TargetFullRelease.NotesMarkdown);
    }

    public async Task DownloadAsync(IProgress<int> progress, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(progress);
        var update = _pending ?? throw new InvalidOperationException("Check for updates first.");
        await _manager.DownloadUpdatesAsync(update, progress.Report, cancellationToken).ConfigureAwait(false);
    }

    public void InstallAndRestart(IReadOnlyList<string> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        var update = _pending ?? throw new InvalidOperationException("Check for updates first.");
        _manager.ApplyUpdatesAndRestart(update, [.. files]);
    }
}
