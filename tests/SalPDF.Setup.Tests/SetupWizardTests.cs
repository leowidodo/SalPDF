// Copyright (C) 2026 Leo R Widodo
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
        var both = new SetupViewModel(new FakeSetupSystem { Legacy = Legacy028, Velopack = new VelopackInstall("1.0.0", oldFolder, null) });
        Assert.Equal(2, both.Found.Count);
        Assert.Contains("0.28.0", both.Found[0], StringComparison.Ordinal);
        Assert.Contains("1.0.0", both.Found[1], StringComparison.Ordinal);
        Assert.Contains("1.2.0", both.Found[1], StringComparison.Ordinal);
        Assert.Equal(oldFolder, both.Folder);

        var system = new FakeSetupSystem();
        var none = new SetupViewModel(system);
        Assert.Equal([SetupStrings.FoundNothing], none.Found);
        Assert.Equal(system.DefaultFolder, none.Folder);
        Assert.True(none.MakeDefault); // the default-app option starts selected
        Assert.True(none.IsWelcome);
    }

    [AvaloniaFact]
    public async Task Install_Removes028First_ThenInstalls_ThenOpensDefaultApps()
    {
        var system = new FakeSetupSystem { Legacy = Legacy028 };
        var wizard = new SetupViewModel(system);
        wizard.NextCommand.Execute(null);
        Assert.True(wizard.IsOptions);

        await wizard.InstallCommand.ExecuteAsync(null);

        Assert.Equal(["RemoveLegacy 0.28.0", $"Install {system.DefaultFolder}", "OpenDefaultApps"], system.Calls);
        Assert.True(wizard.IsDone);
        Assert.All(wizard.Steps, step => Assert.True(step.IsDone));
        Assert.Contains(system.DefaultFolder, wizard.DoneText, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task Install_ReplacesAVersionInTheSameFolder_AndUninstallsOneElsewhere()
    {
        var oldFolder = Path.Combine(FakeSetupSystem.Home, "Old", "SalPDF");
        var same = new FakeSetupSystem { Velopack = new VelopackInstall("1.0.0", oldFolder, null) };
        var wizard = new SetupViewModel(same) { MakeDefault = false };
        await wizard.InstallCommand.ExecuteAsync(null);
        Assert.Equal([$"Install {oldFolder}"], same.Calls); // Velopack replaces it in place

        var moved = new FakeSetupSystem { Velopack = new VelopackInstall("1.0.0", oldFolder, null) };
        var newFolder = Path.Combine(FakeSetupSystem.Home, "New", "SalPDF");
        wizard = new SetupViewModel(moved) { MakeDefault = false, Folder = newFolder };
        await wizard.InstallCommand.ExecuteAsync(null);
        Assert.Equal([$"RemoveVelopack {oldFolder}", $"Install {newFolder}"], moved.Calls);
    }

    [AvaloniaFact]
    public async Task Install_WaitsWhileSalPdfIsOpen_OrTheFolderCannotBeUsed()
    {
        var system = new FakeSetupSystem { Running = true };
        var wizard = new SetupViewModel(system);
        wizard.NextCommand.Execute(null);
        await wizard.InstallCommand.ExecuteAsync(null);
        Assert.Equal(SetupStrings.CloseSalPdf, wizard.Problem);
        Assert.True(wizard.IsOptions);
        Assert.Empty(system.Calls);

        system.Running = false;
        system.FolderProblem = SetupStrings.FolderNotEmpty;
        await wizard.InstallCommand.ExecuteAsync(null);
        Assert.Equal(SetupStrings.FolderNotEmpty, wizard.Problem);
        Assert.Empty(system.Calls);

        wizard.Folder = "SalPDF"; // not a full path
        Assert.Equal(SetupStrings.FolderNotFull, wizard.Problem);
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
        Assert.Equal(["RemoveLegacy 0.28.0"], system.Calls); // nothing installed over 0.28
        Assert.True(wizard.CanCancel);

        wizard.RetryCommand.Execute(null);
        Assert.True(wizard.IsOptions);
        Assert.Null(wizard.Error);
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
        Assert.Contains($"Launch {system.DefaultFolder}", system.Calls);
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
            Assert.Null(system.CheckFolder(fresh));
            Assert.False(Directory.Exists(fresh)); // the check leaves nothing behind

            var documents = Path.Combine(root, "Documents");
            Directory.CreateDirectory(documents);
            File.WriteAllText(Path.Combine(documents, "letter.txt"), "x");
            Assert.Equal(SetupStrings.FolderNotEmpty, system.CheckFolder(documents));

            var installed = Path.Combine(root, "SalPDF");
            Directory.CreateDirectory(Path.Combine(installed, "current"));
            File.WriteAllText(Path.Combine(installed, "Update.exe"), "");
            Assert.Null(system.CheckFolder(installed));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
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
        public string DefaultFolder => Path.Combine(FakeSetupSystem.Home, "SalPDF");
        public LegacyInstall? FindLegacy() => Legacy;
        public VelopackInstall? FindVelopack() => null;
        public bool IsSalPdfRunning() => false;
        public string? CheckFolder(string folder) => null;
        public Task RemoveLegacyAsync(LegacyInstall install, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task RemoveVelopackAsync(VelopackInstall install, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task InstallAsync(string folder, CancellationToken cancellationToken) => installing;
        public void OpenDefaultAppsSettings() { }
        public void Launch(string folder) { }
    }
}
