// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SalPDF.Core;
using SalPDF.Setup.Model;
using SalPDF.Setup.Resources;
using SalPDF.UI.Services;

namespace SalPDF.Setup.ViewModels;

public enum SetupPage
{
    Welcome,
    Options,
    Blocked,
    Installing,
    Done,
    Failed,
}

public enum StepState
{
    Waiting,
    Running,
    Done,
}

/// <summary>One line of the installing page: removing 0.28, removing an old folder, installing.</summary>
public sealed partial class SetupStep(string text, Func<CancellationToken, Task> run) : ObservableObject
{
    public string Text { get; } = text;

    internal Func<CancellationToken, Task> Run { get; } = run;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRunning), nameof(IsDone))]
    public partial StepState State { get; set; }

    public bool IsRunning => State == StepState.Running;

    public bool IsDone => State == StepState.Done;
}

/// <summary>A feature shown while installing: an illustration (resource key in Assets/Slides.axaml), a title and one line.</summary>
public sealed record FeatureSlide(string Art, string Title, string Text);

/// <summary>
/// The wizard: welcome (what was found on the computer), options (only for me or all users, folder, default PDF app), blocked (programs to close
/// first, with "Force close"), installing (steps and feature slides), done or failed. All changes to the computer go through <see cref="ISetupSystem"/>.
/// </summary>
public sealed partial class SetupViewModel : ObservableObject
{
    private readonly ISetupSystem _system;

    public SetupViewModel(ISetupSystem system)
    {
        ArgumentNullException.ThrowIfNull(system);
        _system = system;
        Legacy = system.FindLegacy();
        Existing = system.FindVelopack();
        StoreVersion = system.FindStoreCopy();
        // An existing installation keeps its scope and folder; the other scope starts at its usual folder.
        _forAllUsers = Existing?.Scope == InstallScope.AllUsers;
        _folders = [system.DefaultFolder(InstallScope.CurrentUser), system.DefaultFolder(InstallScope.AllUsers)];
        if (Existing is { } existing) _folders[(int)existing.Scope] = existing.Folder;
        Folder = _folders[(int)Scope];
        var found = new List<string>();
        if (StoreVersion is not null) found.Add(string.Format(CultureInfo.CurrentCulture, SetupStrings.FoundStore, StoreVersion));
        if (Legacy is not null) found.Add(string.Format(CultureInfo.CurrentCulture, SetupStrings.FoundLegacy, ProductVersion.Display(Legacy.Version)));
        // "SalPDF 0.29 is installed. It will be replaced by version 0.29" reads like nothing changes: same number, no number.
        if (Existing is not null)
            found.Add(ProductVersion.Display(Existing.Version) == Version
                ? string.Format(CultureInfo.CurrentCulture, SetupStrings.FoundUpdateSame, Version)
                : string.Format(CultureInfo.CurrentCulture, SetupStrings.FoundUpdate, ProductVersion.Display(Existing.Version), Version));
        if (found.Count == 0) found.Add(SetupStrings.FoundNothing);
        Found = found;
    }

    /// <summary>Asks the user for a folder (the window's folder picker); <c>null</c> when cancelled.</summary>
    public Func<Task<string?>>? PickFolder { get; set; }

    /// <summary>Raised when the wizard should close.</summary>
    public event EventHandler? CloseRequested;

    /// <summary>The version being installed, as people read it ("0.29", test builds of 0.29 included).</summary>
    public string Version => ProductVersion.Display(_system.Version);

    public LegacyInstall? Legacy { get; }

    public VelopackInstall? Existing { get; }

    /// <summary>The SalPDF from the Microsoft Store on this computer: the wizard then opens that one rather than install a second.</summary>
    public string? StoreVersion { get; }

    public bool HasStoreCopy => StoreVersion is not null;

    public string NextText => HasStoreCopy ? SetupStrings.InstallAnyway : SetupStrings.Next;

    /// <summary>What the welcome page says was found (0.28 to remove, a version to replace, or nothing).</summary>
    public IReadOnlyList<string> Found { get; }

    public string WelcomeTitle => string.Format(CultureInfo.CurrentCulture, SetupStrings.WelcomeTitle, Version);

    public string InstallingTitle => string.Format(CultureInfo.CurrentCulture, SetupStrings.InstallingTitle, Version);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsWelcome), nameof(IsWelcomeWithStoreCopy), nameof(IsWelcomeWithoutStoreCopy), nameof(IsOptions), nameof(IsBlocked), nameof(IsInstalling), nameof(IsDone), nameof(IsFailed), nameof(CanCancel))]
    public partial SetupPage Page { get; set; } = SetupPage.Welcome;

    public bool IsWelcome => Page == SetupPage.Welcome;
    public bool IsWelcomeWithStoreCopy => IsWelcome && HasStoreCopy;
    public bool IsWelcomeWithoutStoreCopy => IsWelcome && !HasStoreCopy;
    public bool IsOptions => Page == SetupPage.Options;
    public bool IsBlocked => Page == SetupPage.Blocked;
    public bool IsInstalling => Page == SetupPage.Installing;
    public bool IsDone => Page == SetupPage.Done;
    public bool IsFailed => Page == SetupPage.Failed;

    /// <summary>Nothing can be cancelled once the installation runs.</summary>
    public bool CanCancel => Page is SetupPage.Welcome or SetupPage.Options or SetupPage.Blocked or SetupPage.Failed;

    [ObservableProperty]
    public partial string Folder { get; set; }

    /// <summary>The folder chosen for each scope, so switching back and forth keeps what the user typed.</summary>
    private readonly string[] _folders;

    private bool _forAllUsers;

    /// <summary>"For all users of this computer": Program Files, administrator permission now and at every update.</summary>
    public bool ForAllUsers
    {
        get => _forAllUsers;
        set
        {
            if (_forAllUsers == value) return;
            _folders[(int)Scope] = Folder;
            _forAllUsers = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ForMe));
            OnPropertyChanged(nameof(Scope));
            Folder = _folders[(int)Scope];
        }
    }

    /// <summary>"Only for me" (the usual choice): the other radio button of <see cref="ForAllUsers"/>.</summary>
    public bool ForMe
    {
        get => !ForAllUsers;
        set => ForAllUsers = !value;
    }

    public InstallScope Scope => ForAllUsers ? InstallScope.AllUsers : InstallScope.CurrentUser;

    /// <summary>Why the wizard cannot install yet (the folder, or SalPDF is open), shown under the folder.</summary>
    [ObservableProperty]
    public partial string? Problem { get; set; }

    partial void OnFolderChanged(string value) => Problem = InstallFolder.Problem(value);

    [ObservableProperty]
    public partial bool MakeDefault { get; set; } = true;

    [ObservableProperty]
    public partial bool LaunchWhenDone { get; set; } = true;

    public ObservableCollection<SetupStep> Steps { get; } = [];

    /// <summary>The programs to close before installing (the blocked page).</summary>
    public ObservableCollection<BlockingApp> BlockingApps { get; } = [];

    /// <summary>Under the list: still open after "Try again", or what "Force close" could not end.</summary>
    [ObservableProperty]
    public partial string? BlockedProblem { get; set; }

    /// <summary>While checking again or force closing: the buttons wait.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RecheckCommand), nameof(ForceCloseCommand))]
    public partial bool IsBusy { get; set; }

    private bool CanAct() => !IsBusy;

    [ObservableProperty]
    public partial string? Error { get; set; }

    // ------------------------------------------------------------------------------------------- error report

    /// <summary>The failed page shows the report to review (after "Send error report").</summary>
    [ObservableProperty]
    public partial bool IsReporting { get; set; }

    /// <summary>The report as it will be sent; the user may change it.</summary>
    [ObservableProperty]
    public partial string ReportText { get; set; } = "";

    /// <summary>The explicit consent; nothing is saved or sent without it.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SendReportCommand))]
    public partial bool ReportAgree { get; set; }

    /// <summary>Where the report was saved and what to do with it.</summary>
    [ObservableProperty]
    public partial string? ReportResult { get; set; }

    public string ReportExplanation { get; } = string.Format(CultureInfo.CurrentCulture, SetupStrings.ReportExplanation, ErrorReport.Address);

    [RelayCommand]
    private void StartReport()
    {
        ReportText = _system.ComposeReport(Error);
        ReportAgree = false;
        ReportResult = null;
        IsReporting = true;
    }

    [RelayCommand(CanExecute = nameof(ReportAgree))]
    private void SendReport()
    {
        try
        {
            var zip = _system.SendReport(ErrorReport.Final(null, ReportText));
            ReportResult = string.Format(CultureInfo.CurrentCulture, SetupStrings.ReportSaved, zip, ErrorReport.Address);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ReportResult = ex.Message;
        }
    }

    public string DoneText => string.Format(CultureInfo.CurrentCulture, SetupStrings.DoneText, Version, Folder);

    // ------------------------------------------------------------------------------------------------- slides

    public IReadOnlyList<FeatureSlide> Slides { get; } =
    [
        new("SlideRead", SetupStrings.SlideReadTitle, SetupStrings.SlideReadText),
        new("SlideEdit", SetupStrings.SlideEditTitle, SetupStrings.SlideEditText),
        new("SlideConvert", SetupStrings.SlideConvertTitle, SetupStrings.SlideConvertText),
        new("SlideCompress", SetupStrings.SlideCompressTitle, SetupStrings.SlideCompressText),
        new("SlidePages", SetupStrings.SlidePagesTitle, SetupStrings.SlidePagesText),
        new("SlideProtect", SetupStrings.SlideProtectTitle, SetupStrings.SlideProtectText),
    ];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Slide), nameof(Dots))]
    public partial int SlideIndex { get; set; }

    public FeatureSlide Slide => Slides[SlideIndex];

    /// <summary>One dot per slide, <c>true</c> for the one shown.</summary>
    public IReadOnlyList<bool> Dots => [.. Slides.Select((_, i) => i == SlideIndex)];

    /// <summary>Shows the next feature (the window's timer calls this every few seconds while installing).</summary>
    public void NextSlide() => SlideIndex = (SlideIndex + 1) % Slides.Count;

    // ------------------------------------------------------------------------------------------------ commands

    [RelayCommand]
    private void Next() => Page = SetupPage.Options;

    /// <summary>"Open SalPDF": the one from the Store, and nothing is installed.</summary>
    [RelayCommand]
    private void UseStoreCopy()
    {
        _system.LaunchStoreCopy();
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void Back() => Page = SetupPage.Welcome;

    [RelayCommand]
    private void Cancel()
    {
        if (CanCancel) CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private async Task BrowseAsync()
    {
        if (PickFolder is null || await PickFolder() is not { } picked) return;
        Folder = InstallFolder.FromPicked(picked);
    }

    [RelayCommand]
    private void Retry()
    {
        Error = null;
        IsReporting = false;
        Page = SetupPage.Options;
    }

    [RelayCommand]
    private void Finish()
    {
        if (LaunchWhenDone) _system.Launch(Folder);
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private async Task InstallAsync()
    {
        var folder = Folder.Trim();
        Problem = InstallFolder.Problem(folder);
        if (Problem is not null) return;
        Problem = _system.CheckFolder(folder, Scope);
        if (Problem is not null) return;
        Folder = folder;
        // Programs in the way are shown first, so nothing is removed or half-installed while they are open.
        if (await ShowBlockersAsync(folder, problem: null).ConfigureAwait(true)) return;
        await RunStepsAsync(folder).ConfigureAwait(true);
    }

    /// <summary>The blocked page's "Try again": installs when nothing is in the way any more.</summary>
    [RelayCommand(CanExecute = nameof(CanAct))]
    private async Task RecheckAsync()
    {
        IsBusy = true;
        try
        {
            if (await ShowBlockersAsync(Folder, SetupStrings.BlockedStill).ConfigureAwait(true)) return;
        }
        finally
        {
            IsBusy = false;
        }
        await RunStepsAsync(Folder).ConfigureAwait(true);
    }

    /// <summary>The blocked page's "Force close": ends the programs listed, then installs.</summary>
    [RelayCommand(CanExecute = nameof(CanAct))]
    private async Task ForceCloseAsync()
    {
        IsBusy = true;
        string? problem = SetupStrings.BlockedStill;
        try
        {
            await _system.ForceCloseAsync([.. BlockingApps], CancellationToken.None).ConfigureAwait(true);
        }
        catch (InvalidOperationException ex)
        {
            problem = ex.Message;
        }
        try
        {
            if (await ShowBlockersAsync(Folder, problem).ConfigureAwait(true)) return;
        }
        finally
        {
            IsBusy = false;
        }
        await RunStepsAsync(Folder).ConfigureAwait(true);
    }

    /// <summary>Shows the blocked page when programs are in the way; false when there are none.</summary>
    private async Task<bool> ShowBlockersAsync(string folder, string? problem)
    {
        IReadOnlyList<BlockingApp> apps;
        try
        {
            apps = await _system.FindBlockingAppsAsync(folder, CancellationToken.None).ConfigureAwait(true);
        }
#pragma warning disable CA1031 // The check only helps: when it fails, Velopack's own check still protects the installation.
        catch (Exception ex) when (ex is not OutOfMemoryException)
#pragma warning restore CA1031
        {
            apps = [];
        }
        BlockingApps.Clear();
        foreach (var app in apps) BlockingApps.Add(app);
        if (apps.Count == 0)
        {
            BlockedProblem = null;
            return false;
        }
        BlockedProblem = problem;
        Page = SetupPage.Blocked;
        return true;
    }

    private async Task RunStepsAsync(string folder)
    {
        var scope = Scope;
        Steps.Clear();
        if (Legacy is { } legacy)
            Steps.Add(new SetupStep(string.Format(CultureInfo.CurrentCulture, SetupStrings.StepRemoveLegacy, ProductVersion.Display(legacy.Version)),
                token => _system.RemoveLegacyAsync(legacy, token)));
        // An installation in the chosen folder is replaced by Velopack itself; one elsewhere, or for the other scope
        // (its registration and Settings entry belong to that scope), is uninstalled first.
        if (Existing is { } existing && (!InstallFolder.Same(existing.Folder, folder) || existing.Scope != scope))
            Steps.Add(new SetupStep(string.Format(CultureInfo.CurrentCulture, SetupStrings.StepRemoveOld, ProductVersion.Display(existing.Version)),
                token => _system.RemoveVelopackAsync(existing, token)));
        Steps.Add(new SetupStep(string.Format(CultureInfo.CurrentCulture, SetupStrings.StepInstall, Version),
            token => _system.InstallAsync(folder, scope, token)));

        Page = SetupPage.Installing;
        try
        {
            foreach (var step in Steps)
            {
                step.State = StepState.Running;
                await step.Run(CancellationToken.None).ConfigureAwait(true);
                step.State = StepState.Done;
            }
        }
#pragma warning disable CA1031 // Any failure ends on the failed page with its message; the wizard never crashes.
        catch (Exception ex) when (ex is not OutOfMemoryException)
#pragma warning restore CA1031
        {
            // A program opened meanwhile (or missed before) is shown with "Force close" instead of a bare error.
            if (await ShowBlockersAsync(folder, SetupStrings.BlockedDuringInstall).ConfigureAwait(true)) return;
            Error = ex.Message;
            Page = SetupPage.Failed;
            return;
        }
        OnPropertyChanged(nameof(DoneText));
        Page = SetupPage.Done;
        if (MakeDefault) _system.OpenDefaultAppsSettings(scope);
    }
}
