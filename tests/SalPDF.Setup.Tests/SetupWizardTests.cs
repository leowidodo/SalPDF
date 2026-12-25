// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Globalization;
using System.Resources;
using System.Xml.Linq;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SalPDF.Setup.Model;
using SalPDF.Setup.Resources;
using SalPDF.Setup.ViewModels;
using SalPDF.Setup.Views;
using Xunit;

namespace SalPDF.Setup.Tests;

/// <summary>
/// The setup wizard: what it finds, the order in which it removes old versions and installs, the folder rules, the
/// default-app option, failures, the feature slides and every page drawn. The computer is a fake.
/// </summary>
public sealed class SetupWizardTests
{
    private static readonly LegacyInstall Legacy028 = new("{11111111-2222-3333-4444-555555555555}", "0.28.0");

    [AvaloniaFact]
    public void Welcome_SaysWhatWasFound_AndKeepsTheFolderOfAnInstalledVersion()
    {
        var oldFolder = Path.Combine(FakeSetupSystem.Home, "Old", "SalPDF");
        var both = new SetupViewModel(new FakeSetupSystem { Legacy = Legacy028, Velopack = new VelopackInstall("1.0.0-ci.25", oldFolder, null) });
        Assert.Equal(2, both.Found.Count);
        // Versions as people read them, continuing 0.28: "SalPDF 0.28", "1.0" (a test build of 1.0), "1.2".
        Assert.Contains("SalPDF 0.28", both.Found[0], StringComparison.Ordinal);
        Assert.DoesNotContain("0.28.0", both.Found[0], StringComparison.Ordinal);
        Assert.Contains("SalPDF 1.0 ", both.Found[1], StringComparison.Ordinal);
        Assert.DoesNotContain("ci", both.Found[1], StringComparison.Ordinal);
        Assert.EndsWith(" 1.2.", both.Found[1], StringComparison.Ordinal);
        Assert.Equal("1.2", both.Version);

        // A newer build of the same release names its number once, not "1.2 will be replaced by 1.2".
        var same = new SetupViewModel(new FakeSetupSystem { Velopack = new VelopackInstall("1.2.0-ci.25", oldFolder, null) });
        Assert.Equal(string.Format(CultureInfo.CurrentCulture, SetupStrings.FoundUpdateSame, "1.2"), Assert.Single(same.Found));
        Assert.Equal(oldFolder, both.Folder);

        var system = new FakeSetupSystem();
        var none = new SetupViewModel(system);
        Assert.Equal([SetupStrings.FoundNothing], none.Found);
        Assert.Equal(system.UserFolder, none.Folder);
        Assert.True(none.MakeDefault); // the default-app option starts selected
        Assert.True(none.IsWelcome);
    }

    /// <summary>Not a second SalPDF by mistake: the one from the Store opens, unless the user goes on all the same.</summary>
    [AvaloniaFact]
    public void Welcome_WithTheCopyFromTheStore_OpensThatOne()
    {
        var system = new FakeSetupSystem { StoreCopy = "0.29.4" };
        var wizard = new SetupViewModel(system);
        Assert.Equal([string.Format(CultureInfo.CurrentCulture, SetupStrings.FoundStore, "0.29.4")], wizard.Found);
        var window = new SetupWindow { DataContext = wizard };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        Capture(window, "setup-1b-welcome-store");
        Button Named(string name) => window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == name);
        Assert.True(Named("StoreButton").IsVisible && Named("StoreButton").IsDefault);
        Assert.False(Named("NextButton").IsDefault);
        Assert.Equal(SetupStrings.InstallAnyway, Named("NextButton").Content);
        var closed = false;
        wizard.CloseRequested += (_, _) => closed = true;
        wizard.UseStoreCopyCommand.Execute(null);
        Assert.True(closed);
        Assert.Equal(["LaunchStoreCopy"], system.Steps);
        window.Close();

        var again = new SetupViewModel(system);
        again.NextCommand.Execute(null);
        Assert.True(again.IsOptions && !again.IsWelcomeWithStoreCopy);
        var none = new SetupViewModel(new FakeSetupSystem());
        Assert.True(none.IsWelcomeWithoutStoreCopy && none.NextText == SetupStrings.Next);
    }

    [Fact]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public void StoreCopy_IsLookedUpInWindows()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The Microsoft Store exists on Windows only.");
        Assert.Null(WindowsSetupSystem.PackageVersion("Nobody.Nothing_8wekyb3d8bbwe"));
        // Not on Windows Server; where the Store is, its version is not 0.
        Assert.NotEqual(0, WindowsSetupSystem.PackageVersion("Microsoft.WindowsStore_8wekyb3d8bbwe")?.Major);
    }

    [AvaloniaFact]
    public async Task Install_Removes028First_ThenInstalls_ThenOpensDefaultApps()
    {
        var system = new FakeSetupSystem { Legacy = Legacy028 };
        var wizard = new SetupViewModel(system);
        wizard.NextCommand.Execute(null);
        Assert.True(wizard.IsOptions);

        await wizard.InstallCommand.ExecuteAsync(null);

        Assert.Equal(["RemoveLegacy 0.28.0", $"Install {system.UserFolder}", "OpenDefaultApps"], system.Steps);
        Assert.True(wizard.IsDone);
        Assert.All(wizard.Steps, step => Assert.True(step.IsDone));
        Assert.Contains(system.UserFolder, wizard.DoneText, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task Install_ReplacesAVersionInTheSameFolder_AndUninstallsOneElsewhere()
    {
        var oldFolder = Path.Combine(FakeSetupSystem.Home, "Old", "SalPDF");
        var same = new FakeSetupSystem { Velopack = new VelopackInstall("1.0.0", oldFolder, null) };
        var wizard = new SetupViewModel(same) { MakeDefault = false };
        await wizard.InstallCommand.ExecuteAsync(null);
        Assert.Equal([$"Install {oldFolder}"], same.Steps); // Velopack replaces it in place

        var moved = new FakeSetupSystem { Velopack = new VelopackInstall("1.0.0", oldFolder, null) };
        var newFolder = Path.Combine(FakeSetupSystem.Home, "New", "SalPDF");
        wizard = new SetupViewModel(moved) { MakeDefault = false, Folder = newFolder };
        await wizard.InstallCommand.ExecuteAsync(null);
        Assert.Equal([$"RemoveVelopack {oldFolder}", $"Install {newFolder}"], moved.Steps);
    }

    [AvaloniaFact]
    public void Scope_StartsOnlyForMe_AndEachChoiceKeepsItsFolder()
    {
        var system = new FakeSetupSystem();
        var wizard = new SetupViewModel(system);
        Assert.True(wizard.ForMe);
        Assert.Equal(InstallScope.CurrentUser, wizard.Scope);
        Assert.Equal(system.UserFolder, wizard.Folder);

        wizard.ForAllUsers = true;
        Assert.False(wizard.ForMe);
        Assert.Equal(InstallScope.AllUsers, wizard.Scope);
        Assert.Equal(system.AllUsersFolder, wizard.Folder);

        var custom = Path.Combine(FakeSetupSystem.Home, "Apps", "SalPDF");
        wizard.Folder = custom;
        wizard.ForMe = true;
        Assert.Equal(system.UserFolder, wizard.Folder);
        wizard.ForAllUsers = true;
        Assert.Equal(custom, wizard.Folder); // what the user typed for all users is kept

        // An installation for all users is found: the wizard starts there.
        var allUsersFolder = Path.Combine(FakeSetupSystem.Home, "Shared", "SalPDF");
        var installed = new SetupViewModel(new FakeSetupSystem { Velopack = new VelopackInstall("1.0.0", allUsersFolder, null, InstallScope.AllUsers) });
        Assert.True(installed.ForAllUsers);
        Assert.Equal(allUsersFolder, installed.Folder);
        installed.ForMe = true;
        Assert.Equal(system.UserFolder, installed.Folder);
    }

    [AvaloniaFact]
    public async Task Install_ForAllUsers_InstallsForTheComputer_AndOpensItsDefaultApps()
    {
        var system = new FakeSetupSystem { Legacy = Legacy028 };
        var wizard = new SetupViewModel(system) { ForAllUsers = true };
        wizard.NextCommand.Execute(null);

        await wizard.InstallCommand.ExecuteAsync(null);

        Assert.Equal(InstallScope.AllUsers, system.CheckedScope);
        Assert.Equal(["RemoveLegacy 0.28.0", $"InstallAllUsers {system.AllUsersFolder}", "OpenDefaultApps AllUsers"], system.Steps);
        Assert.True(wizard.IsDone);
        Assert.Contains(system.AllUsersFolder, wizard.DoneText, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task Install_InTheOtherScope_RemovesTheInstallationOfTheFirst()
    {
        var mine = new FakeSetupSystem();
        var forMe = new VelopackInstall("1.0.0", mine.UserFolder, null);
        mine = new FakeSetupSystem { Velopack = forMe };
        var wizard = new SetupViewModel(mine) { MakeDefault = false, ForAllUsers = true };
        await wizard.InstallCommand.ExecuteAsync(null);
        Assert.Equal([$"RemoveVelopack {mine.UserFolder}", $"InstallAllUsers {mine.AllUsersFolder}"], mine.Steps);

        var shared = new FakeSetupSystem();
        shared = new FakeSetupSystem { Velopack = new VelopackInstall("1.0.0", shared.AllUsersFolder, null, InstallScope.AllUsers) };
        wizard = new SetupViewModel(shared) { MakeDefault = false };
        await wizard.InstallCommand.ExecuteAsync(null);
        Assert.Equal([$"InstallAllUsers {shared.AllUsersFolder}"], shared.Steps); // replaced in place, still for all users

        shared.Calls.Clear();
        wizard = new SetupViewModel(shared) { MakeDefault = false, ForMe = true };
        await wizard.InstallCommand.ExecuteAsync(null);
        Assert.Equal([$"RemoveVelopackAllUsers {shared.AllUsersFolder}", $"Install {shared.UserFolder}"], shared.Steps);
    }

    [AvaloniaFact]
    public async Task Install_ForAllUsers_WithoutAdministratorPermission_FailsAndCanBeTriedAgain()
    {
        var system = new FakeSetupSystem { Failure = ("InstallAllUsers", new OperationCanceledException(SetupStrings.AllUsersElevationRefused)) };
        var wizard = new SetupViewModel(system) { ForAllUsers = true };
        await wizard.InstallCommand.ExecuteAsync(null);
        Assert.True(wizard.IsFailed);
        Assert.Equal(SetupStrings.AllUsersElevationRefused, wizard.Error);

        wizard.RetryCommand.Execute(null);
        Assert.True(wizard.IsOptions);
        Assert.True(wizard.ForAllUsers);
        wizard.ForMe = true; // or installs for the user only
        system.Failure = null;
        await wizard.InstallCommand.ExecuteAsync(null);
        Assert.True(wizard.IsDone);
        Assert.Equal($"Install {system.UserFolder}", system.Steps[^2]);
    }

    private static readonly BlockingApp Word = new(4242, "Microsoft Word", "Poster.docx - Word");
    private static readonly BlockingApp OldSalPdf = new(4343, "SalPDF", null);

    [AvaloniaFact]
    public async Task Install_StopsForTheFolder_AndListsTheProgramsInTheWay()
    {
        var system = new FakeSetupSystem { FolderProblem = SetupStrings.FolderNotEmpty };
        var wizard = new SetupViewModel(system);
        wizard.NextCommand.Execute(null);
        await wizard.InstallCommand.ExecuteAsync(null);
        Assert.Equal(SetupStrings.FolderNotEmpty, wizard.Problem);
        Assert.Empty(system.Calls);

        wizard.Folder = "SalPDF"; // not a full path
        Assert.Equal(SetupStrings.FolderNotFull, wizard.Problem);

        system.FolderProblem = null;
        system.Blockers.AddRange([OldSalPdf, Word]);
        wizard.Folder = system.UserFolder;
        await wizard.InstallCommand.ExecuteAsync(null);
        Assert.True(wizard.IsBlocked);
        Assert.True(wizard.CanCancel);
        Assert.Equal([OldSalPdf, Word], wizard.BlockingApps);
        Assert.Null(wizard.BlockedProblem);
        Assert.Equal(["FindBlocking"], system.Calls); // nothing removed or installed while they are open

        // "Try again" while still open: it says so and stays.
        await wizard.RecheckCommand.ExecuteAsync(null);
        Assert.True(wizard.IsBlocked);
        Assert.Equal(SetupStrings.BlockedStill, wizard.BlockedProblem);

        // Closed by the user: "Try again" installs.
        system.Blockers.Clear();
        await wizard.RecheckCommand.ExecuteAsync(null);
        Assert.True(wizard.IsDone);
        Assert.Contains($"Install {system.UserFolder}", system.Calls);
    }

    [AvaloniaFact]
    public async Task ForceClose_EndsTheProgramsListed_ThenInstalls_OrSaysWhatStaysOpen()
    {
        var system = new FakeSetupSystem();
        system.Blockers.AddRange([OldSalPdf, Word]);
        system.Unkillable.Add(Word.ProcessId);
        var wizard = new SetupViewModel(system) { MakeDefault = false };
        await wizard.InstallCommand.ExecuteAsync(null);
        await wizard.ForceCloseCommand.ExecuteAsync(null);
        Assert.Contains("ForceClose 4343,4242", system.Calls);
        Assert.True(wizard.IsBlocked);
        Assert.Equal([Word], wizard.BlockingApps);
        Assert.Contains("Microsoft Word", wizard.BlockedProblem, StringComparison.Ordinal);
        Assert.False(wizard.IsBusy);

        system.Unkillable.Clear();
        await wizard.ForceCloseCommand.ExecuteAsync(null);
        Assert.True(wizard.IsDone);
        Assert.Equal($"Install {system.UserFolder}", system.Calls[^1]);
    }

    [AvaloniaFact]
    public async Task Install_FailingBecauseOfAProgram_ShowsItWithForceClose()
    {
        var system = new FakeSetupSystem { AppearsWhileInstalling = Word };
        var wizard = new SetupViewModel(system);
        await wizard.InstallCommand.ExecuteAsync(null);
        Assert.True(wizard.IsBlocked);
        Assert.Equal([Word], wizard.BlockingApps);
        Assert.Equal(SetupStrings.BlockedDuringInstall, wizard.BlockedProblem);
        Assert.Null(wizard.Error);
    }

    [AvaloniaFact]
    public async Task Install_Failure_ShowsTheReason_AndTryAgainGoesBack()
    {
        var system = new FakeSetupSystem
        {
            Legacy = Legacy028,
            Failure = ("RemoveLegacy", new OperationCanceledException(SetupStrings.LegacyElevationRefused)),
        };
        var wizard = new SetupViewModel(system);
        await wizard.InstallCommand.ExecuteAsync(null);
        Assert.True(wizard.IsFailed);
        Assert.Equal(SetupStrings.LegacyElevationRefused, wizard.Error);
        Assert.Equal(["RemoveLegacy 0.28.0"], system.Steps); // nothing installed over 0.28
        Assert.True(wizard.CanCancel);

        wizard.RetryCommand.Execute(null);
        Assert.True(wizard.IsOptions);
        Assert.Null(wizard.Error);
    }

    [AvaloniaFact]
    public async Task Install_Failure_CanBeReportedByEmail_OnlyWithConsent()
    {
        var system = new FakeSetupSystem { Failure = ("Install", new InvalidOperationException("boom")) };
        var wizard = new SetupViewModel(system);
        await wizard.InstallCommand.ExecuteAsync(null);
        Assert.True(wizard.IsFailed);

        wizard.StartReportCommand.Execute(null);
        Assert.True(wizard.IsReporting);
        Assert.Contains("Error: boom", wizard.ReportText, StringComparison.Ordinal);
        Assert.Contains(SalPDF.UI.Services.ErrorReport.Address, wizard.ReportExplanation, StringComparison.Ordinal);
        Assert.False(wizard.SendReportCommand.CanExecute(null)); // not without consent

        wizard.ReportText += Environment.NewLine + "edited by the user";
        wizard.ReportAgree = true;
        wizard.SendReportCommand.Execute(null);
        var sent = Assert.Single(system.Reports);
        Assert.StartsWith("What happened (written by the user):", sent, StringComparison.Ordinal);
        Assert.EndsWith("edited by the user", sent, StringComparison.Ordinal);
        Assert.Contains("SalPDF-report.zip", wizard.ReportResult, StringComparison.Ordinal);

        wizard.RetryCommand.Execute(null);
        Assert.False(wizard.IsReporting);
    }

    [AvaloniaFact]
    public async Task Finish_OpensSalPdfOnlyWhenChecked_AndCloses()
    {
        var system = new FakeSetupSystem();
        var wizard = new SetupViewModel(system) { MakeDefault = false };
        var closed = 0;
        wizard.CloseRequested += (_, _) => closed++;
        await wizard.InstallCommand.ExecuteAsync(null);
        Assert.DoesNotContain("OpenDefaultApps", system.Calls);
        wizard.FinishCommand.Execute(null);
        Assert.Contains($"Launch {system.UserFolder}", system.Calls);
        Assert.Equal(1, closed);

        var quiet = new FakeSetupSystem();
        wizard = new SetupViewModel(quiet) { LaunchWhenDone = false };
        await wizard.InstallCommand.ExecuteAsync(null);
        wizard.FinishCommand.Execute(null);
        Assert.DoesNotContain(quiet.Calls, call => call.StartsWith("Launch", StringComparison.Ordinal));
    }

    [AvaloniaFact]
    public async Task Browse_PutsSalPdfInItsOwnFolder()
    {
        var documents = Path.Combine(FakeSetupSystem.Home, "Documents");
        var wizard = new SetupViewModel(new FakeSetupSystem()) { PickFolder = () => Task.FromResult<string?>(documents) };
        await wizard.BrowseCommand.ExecuteAsync(null);
        Assert.Equal(Path.Combine(documents, "SalPDF"), wizard.Folder);

        wizard.PickFolder = () => Task.FromResult<string?>(Path.Combine(documents, "SalPDF"));
        await wizard.BrowseCommand.ExecuteAsync(null);
        Assert.Equal(Path.Combine(documents, "SalPDF"), wizard.Folder);

        wizard.PickFolder = () => Task.FromResult<string?>(null); // cancelled
        await wizard.BrowseCommand.ExecuteAsync(null);
        Assert.Equal(Path.Combine(documents, "SalPDF"), wizard.Folder);
    }

    [Fact]
    public void FolderRules()
    {
        var root = Path.GetPathRoot(Path.GetTempPath())!;
        Assert.Equal(SetupStrings.FolderRequired, InstallFolder.Problem(" "));
        Assert.Equal(SetupStrings.FolderNotFull, InstallFolder.Problem("Programs/SalPDF"));
        Assert.Equal(SetupStrings.FolderIsDrive, InstallFolder.Problem(root));
        Assert.Equal(SetupStrings.FolderInvalid, InstallFolder.Problem(Path.Combine(root, "Sal|PDF")));
        Assert.Null(InstallFolder.Problem(Path.Combine(root, "Apps", "SalPDF")));
        Assert.True(InstallFolder.Same(Path.Combine(root, "Apps", "SalPDF"), Path.Combine(root, "apps", "salpdf") + Path.DirectorySeparatorChar));
        Assert.Equal(Path.Combine(root, "SalPDF"), InstallFolder.FromPicked(root));
    }

    [AvaloniaFact]
    public void Slides_ShowEveryFeatureInTurn_WithAPicture()
    {
        var wizard = new SetupViewModel(new FakeSetupSystem());
        Assert.Equal(6, wizard.Slides.Count);
        var seen = new HashSet<string>();
        for (var i = 0; i < wizard.Slides.Count; i++)
        {
            seen.Add(wizard.Slide.Art);
            Assert.Equal(i, wizard.Dots.ToList().IndexOf(true));
            Assert.NotNull(ResourceConverter.Instance.Convert(wizard.Slide.Art, typeof(object), null, CultureInfo.InvariantCulture));
            wizard.NextSlide();
        }
        Assert.Equal(6, seen.Count);
        Assert.Equal(0, wizard.SlideIndex); // back to the first
    }

    [AvaloniaFact]
    public async Task Window_DrawsEveryPage_AndStaysOpenWhileInstalling()
    {
        var installing = new TaskCompletionSource();
        var system = new BlockingSystem(installing.Task) { Legacy = Legacy028 };
        var wizard = new SetupViewModel(system);
        var window = new SetupWindow(wizard);
        window.Show();
        Capture(window, "setup-1-welcome");
        Assert.True(Visible(window, "WelcomePage") && Visible(window, "NextButton") && !Visible(window, "BackButton"));

        wizard.NextCommand.Execute(null);
        Capture(window, "setup-2-options");
        Assert.True(Visible(window, "OptionsPage") && Visible(window, "InstallButton") && Visible(window, "BrowseButton"));
        Assert.True(window.FindControl<CheckBox>("DefaultCheck")!.IsChecked);
        // "Only for me" is the usual choice; "All users" switches the folder shown.
        Assert.True(window.FindControl<RadioButton>("ForMeRadio")!.IsChecked);
        window.FindControl<RadioButton>("ForAllUsersRadio")!.IsChecked = true;
        Dispatcher.UIThread.RunJobs();
        Assert.True(wizard.ForAllUsers);
        Assert.False(window.FindControl<RadioButton>("ForMeRadio")!.IsChecked);
        Assert.Equal(system.DefaultFolder(InstallScope.AllUsers), window.FindControl<TextBox>("FolderBox")!.Text);
        Capture(window, "setup-2b-options-all-users");
        window.FindControl<RadioButton>("ForMeRadio")!.IsChecked = true;
        Dispatcher.UIThread.RunJobs();
        Assert.False(wizard.ForAllUsers);
        Assert.Equal(system.DefaultFolder(InstallScope.CurrentUser), window.FindControl<TextBox>("FolderBox")!.Text);

        var install = wizard.InstallCommand.ExecuteAsync(null);
        Dispatcher.UIThread.RunJobs();
        Capture(window, "setup-3-installing");
        Assert.True(Visible(window, "InstallingPage"));
        Assert.False(Visible(window, "CancelButton"));
        window.Close();
        Dispatcher.UIThread.RunJobs();
        Assert.True(window.IsVisible); // cannot be closed halfway

        wizard.NextSlide();
        Capture(window, "setup-3b-installing");
        installing.SetResult();
        await install;
        Dispatcher.UIThread.RunJobs();
        Capture(window, "setup-4-done");
        Assert.True(Visible(window, "DonePage") && Visible(window, "FinishButton") && Visible(window, "LaunchCheck"));

        window.Close();
        Dispatcher.UIThread.RunJobs();
        Assert.False(window.IsVisible);
    }

    [AvaloniaFact]
    public async Task Window_FailedPage()
    {
        var system = new FakeSetupSystem { Failure = ("Install", new InvalidOperationException("Installation stopped with error 5.")) };
        var wizard = new SetupViewModel(system);
        var window = new SetupWindow(wizard);
        window.Show();
        await wizard.InstallCommand.ExecuteAsync(null);
        Capture(window, "setup-5-failed");
        Assert.True(Visible(window, "FailedPage") && Visible(window, "RetryButton") && Visible(window, "CancelButton"));
        window.Close();
    }

    [AvaloniaFact]
    public async Task Window_BlockedPage_ListsTheProgramsWithForceClose()
    {
        var system = new FakeSetupSystem();
        system.Blockers.AddRange([OldSalPdf, Word, new BlockingApp(77, "Windows Explorer", null)]);
        var wizard = new SetupViewModel(system);
        var window = new SetupWindow(wizard);
        window.Show();
        await wizard.InstallCommand.ExecuteAsync(null);
        await wizard.RecheckCommand.ExecuteAsync(null);
        Capture(window, "setup-6-blocked");
        Assert.True(Visible(window, "BlockedPage") && Visible(window, "RecheckButton") && Visible(window, "ForceCloseButton")
            && Visible(window, "CancelButton") && Visible(window, "BlockedProblemText"));
        Assert.False(Visible(window, "InstallButton"));
        Assert.Equal(3, window.FindControl<ItemsControl>("BlockingList")!.ItemCount);
        var text = string.Join("\n", window.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text));
        Assert.Contains("Poster.docx - Word", text, StringComparison.Ordinal);
        Assert.Contains(SetupStrings.ForceCloseWarning, text, StringComparison.Ordinal);
        window.Close();
    }

    [Fact]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")] // skipped elsewhere (first line)
    public async Task RealWindows_FindsProgramsUsingTheFolder_AndForceClosesThem()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The real installation only runs on Windows.");
        var ct = TestContext.Current.CancellationToken;
        var root = Directory.CreateTempSubdirectory("salpdf-setup-inuse-").FullName;
        var current = Directory.CreateDirectory(Path.Combine(root, "current")).FullName;
        var cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        System.Diagnostics.Process? inFolder = null, fileOpen = null;
        try
        {
            // Like Word opened from SalPDF: its working directory is in the folder (no file open there).
            inFolder = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(cmd, "/d /c ping -n 60 127.0.0.1 >nul")
                { WorkingDirectory = current, UseShellExecute = false, CreateNoWindow = true })!;
            // A program with a file of the folder open (the Restart Manager sees it).
            fileOpen = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(cmd, $"/d /c ping -n 60 127.0.0.1 > \"{Path.Combine(current, "log.txt")}\"")
                { WorkingDirectory = Path.GetTempPath(), UseShellExecute = false, CreateNoWindow = true })!;
            // Until the second program has its file open: starting one takes longer on a busy or guarded computer.
            for (var waited = 0; waited < 15_000 && !File.Exists(Path.Combine(current, "log.txt")); waited += 50) await Task.Delay(50, ct);
            await Task.Delay(300, ct);

            Assert.Equal(current + Path.DirectorySeparatorChar, FolderUsers.WorkingDirectory(inFolder.Id), ignoreCase: true);
            var system = new WindowsSetupSystem();
            var apps = await system.FindBlockingAppsAsync(root, ct);
            Assert.Contains(apps, a => a.ProcessId == inFolder.Id);
            Assert.Contains(apps, a => a.ProcessId == fileOpen.Id);
            Assert.DoesNotContain(apps, a => a.ProcessId == Environment.ProcessId);
            Assert.All(apps, a => Assert.False(string.IsNullOrWhiteSpace(a.Name)));

            var ours = apps.Where(a => a.ProcessId == inFolder.Id || a.ProcessId == fileOpen.Id).ToList();
            await system.ForceCloseAsync(ours, ct);
            Assert.True(inFolder.HasExited && fileOpen.HasExited);
            var after = await system.FindBlockingAppsAsync(root, ct);
            Assert.DoesNotContain(after, a => a.ProcessId == inFolder.Id || a.ProcessId == fileOpen.Id);

            Assert.Empty(FolderUsers.Find(Path.Combine(root, "missing"), ct));
        }
        finally
        {
            foreach (var process in new[] { inFolder, fileOpen })
            {
                if (process is null) continue;
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                process.Dispose();
            }
            for (var i = 0; i < 20; i++)
            {
                try { Directory.Delete(root, recursive: true); break; }
                catch (IOException) { await Task.Delay(100, ct); }
            }
        }
    }

    [Fact]
    public void IsInside_MatchesTheFolderAndBelow_Only()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows paths.");
        if (!OperatingSystem.IsWindows()) return;
        Assert.True(FolderUsers.IsInside(@"C:\Users\me\AppData\Local\SalPDF\current\", @"C:\Users\me\AppData\Local\SalPDF"));
        Assert.True(FolderUsers.IsInside(@"c:\users\ME\appdata\local\salpdf", @"C:\Users\me\AppData\Local\SalPDF"));
        Assert.False(FolderUsers.IsInside(@"C:\Users\me\AppData\Local\SalPDF-Setup\", @"C:\Users\me\AppData\Local\SalPDF"));
        Assert.False(FolderUsers.IsInside(@"C:\Users\me\AppData\Local\", @"C:\Users\me\AppData\Local\SalPDF"));
    }

    [Fact]
    public void Texts_ExistInEnglishAndIndonesian()
    {
        static HashSet<string> Keys(string file) =>
            [.. XDocument.Load(Path.Combine(SourceRoot(), "src", "SalPDF.Setup", "Resources", file)).Root!
                .Elements("data").Select(data => (string)data.Attribute("name")!)];
        var english = Keys("SetupStrings.resx");
        Assert.Equal(english, Keys("SetupStrings.id.resx"));
        var indonesian = new ResourceManager(typeof(SetupStrings)).GetResourceSet(new CultureInfo("id"), true, false);
        Assert.NotNull(indonesian);
        Assert.Equal("Pasang", indonesian.GetString(nameof(SetupStrings.Install)));
    }

    [Fact]
    public void CheckFolder_RefusesAFolderWithOtherFiles_AndAcceptsAnEmptyOrSalPdfFolder()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The real installation only runs on Windows.");
        if (!OperatingSystem.IsWindows()) return;
        var root = Directory.CreateTempSubdirectory("salpdf-setup-folder-").FullName;
        try
        {
            var system = new WindowsSetupSystem();
            var fresh = Path.Combine(root, "New", "SalPDF");
            Assert.Null(system.CheckFolder(fresh, InstallScope.CurrentUser));
            Assert.False(Directory.Exists(fresh)); // the check leaves nothing behind

            var documents = Path.Combine(root, "Documents");
            Directory.CreateDirectory(documents);
            File.WriteAllText(Path.Combine(documents, "letter.txt"), "x");
            Assert.Equal(SetupStrings.FolderNotEmpty, system.CheckFolder(documents, InstallScope.CurrentUser));

            var installed = Path.Combine(root, "SalPDF");
            Directory.CreateDirectory(Path.Combine(installed, "current"));
            File.WriteAllText(Path.Combine(installed, "Update.exe"), "");
            Assert.Null(system.CheckFolder(installed, InstallScope.CurrentUser));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void CheckFolder_ForAllUsers_RefusesTheUserProfile_AndCreatesNothing()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The real installation only runs on Windows.");
        if (!OperatingSystem.IsWindows()) return;
        var system = new WindowsSetupSystem();
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Assert.Equal(SetupStrings.FolderInProfile, system.CheckFolder(Path.Combine(profile, "Apps", "SalPDF"), InstallScope.AllUsers));
        var programFiles = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), $"SalPDF-test-{Guid.NewGuid():N}");
        Assert.Null(system.CheckFolder(programFiles, InstallScope.AllUsers)); // written later, as administrator
        Assert.False(Directory.Exists(programFiles));
        Assert.EndsWith(Path.Combine("Program Files", "SalPDF"), system.DefaultFolder(InstallScope.AllUsers), StringComparison.OrdinalIgnoreCase);

        Assert.True(InstallFolder.IsInside(@"C:\Users\me\Apps\SalPDF", @"C:\Users\me"));
        Assert.True(InstallFolder.IsInside(@"c:\users\ME\", @"C:\Users\me"));
        Assert.False(InstallFolder.IsInside(@"C:\Users\meg\SalPDF", @"C:\Users\me"));
        Assert.False(InstallFolder.IsInside(@"C:\Program Files\SalPDF", @"C:\Users\me"));
    }

    [Fact]
    public void VelopackSetup_GetsNoAppArguments()
    {
        // Velopack 1.2.161 hangs (a panic before logging) when app arguments follow "--" (velopack issue #1039).
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The real installation only runs on Windows.");
        if (!OperatingSystem.IsWindows()) return;
        var arguments = WindowsSetupSystem.InstallArguments(@"C:\Users\me\AppData\Local\SalPDF", @"C:\Logs\velopack-setup.log");
        Assert.Equal(["--silent", "--verbose", "--log", @"C:\Logs\velopack-setup.log", "--installto", @"C:\Users\me\AppData\Local\SalPDF"], arguments);
        Assert.DoesNotContain("--", arguments);
        Assert.True(WindowsSetupSystem.StepTimeout >= TimeSpan.FromMinutes(5));
    }

    [Fact]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")] // skipped elsewhere (first line)
    public async Task RunAsync_StopsAProgramThatDoesNotFinish()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The real installation only runs on Windows.");
        if (!OperatingSystem.IsWindows()) return;
        var ct = TestContext.Current.CancellationToken;
        var cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        Assert.Equal(3, await WindowsSetupSystem.RunAsync(cmd, ["/d", "/c", "exit 3"], TimeSpan.FromMinutes(1), ct));

        var clock = System.Diagnostics.Stopwatch.StartNew();
        var error = await Assert.ThrowsAsync<TimeoutException>(() =>
            WindowsSetupSystem.RunAsync(cmd, ["/d", "/c", "ping -n 30 127.0.0.1 >nul"], TimeSpan.FromSeconds(1), ct));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(15), $"took {clock.Elapsed}");
        Assert.Contains("cmd.exe", error.Message, StringComparison.Ordinal);
    }

    private static bool Visible(Window window, string name) =>
        window.GetVisualDescendants().OfType<Control>().FirstOrDefault(c => c.Name == name) is { } control
        && control.IsEffectivelyVisible;

    private static void Capture(Window window, string name)
    {
        Dispatcher.UIThread.RunJobs();
        var frame = window.CaptureRenderedFrame();
        var dir = Environment.GetEnvironmentVariable("SALPDF_UI_CAPTURE_DIR");
        if (frame is not null && !string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
            frame.Save(Path.Combine(dir, $"{name}.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
        }
    }

    private static string SourceRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "global.json"))) return directory.FullName;
        throw new DirectoryNotFoundException("global.json");
    }

    /// <summary>A fake whose installation step waits until the test lets it finish.</summary>
    private sealed class BlockingSystem(Task installing) : ISetupSystem
    {
        public LegacyInstall? Legacy { get; init; }
        public string Version => "1.2.0";
        public string DefaultFolder(InstallScope scope) => Path.Combine(FakeSetupSystem.Home, scope.ToString(), "SalPDF");
        public LegacyInstall? FindLegacy() => Legacy;
        public VelopackInstall? FindVelopack() => null;
        public string? FindStoreCopy() => null;
        public void LaunchStoreCopy() { }
        public Task<IReadOnlyList<BlockingApp>> FindBlockingAppsAsync(string folder, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<BlockingApp>>([]);
        public Task ForceCloseAsync(IReadOnlyList<BlockingApp> apps, CancellationToken cancellationToken) => Task.CompletedTask;
        public string? CheckFolder(string folder, InstallScope scope) => null;
        public Task RemoveLegacyAsync(LegacyInstall install, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task RemoveVelopackAsync(VelopackInstall install, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task InstallAsync(string folder, InstallScope scope, CancellationToken cancellationToken) => installing;
        public void OpenDefaultAppsSettings(InstallScope scope) { }
        public void Launch(string folder) { }
        public string ComposeReport(string? errorMessage) => "";
        public string SendReport(string report) => "";
    }
}
