// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Globalization;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SalPDF.UI.Resources;
using SalPDF.UI.Services;
using SalPDF.UI.ViewModels;
using SalPDF.UI.Views;
using Xunit;
using static SalPDF.UI.Tests.TestSupport;

namespace SalPDF.UI.Tests;

/// <summary>
/// New versions: the window at the start of SalPDF (update or not, and whether it comes again), the check from the Help
/// menu, and installing without losing anything that is open.
/// </summary>
public sealed class UpdateTests
{
    private static readonly UpdateCheckResult Newer = new(UpdateCheckStatus.Available, "9.9.9", "<!-- en -->\n- First\n- Second\n\n<!-- id -->\n- Pertama\n- Kedua\n");

    /// <summary>What App does for the first window of a start: the check runs when the window opens.</summary>
    private static async Task<MainWindowViewModel> StartAsync(FakeUpdates updates, FakeInteractions ui, SettingsStore settings, bool first = true)
    {
        var services = new AppServices(() => new FakeEngine(2), updates, [], Source);
        var viewModel = new MainWindowViewModel(services, settings) { Interactions = ui, OfferUpdateAtStart = first };
        await viewModel.StartAsync();
        return viewModel;
    }

    private static SettingsStore Settings(TempFolder temp)
    {
        var settings = new SettingsStore(temp.Path, NullLog.Instance);
        settings.Load();
        return settings;
    }

    [AvaloniaFact]
    public async Task AtStart_TheWindowComesUpEveryTime_UntilItsBoxIsCleared()
    {
        using var temp = new TempFolder();
        var updates = new FakeUpdates(Newer);
        for (var start = 0; start < 2; start++)
        {
            var ui = new FakeInteractions { Dialog = _ => false }; // Not now
            var viewModel = await StartAsync(updates, ui, Settings(temp));
            var dialog = Assert.IsType<UpdateDialogViewModel>(Assert.Single(ui.Dialogs));
            Assert.True(dialog.ShowAtStart);
            Assert.Equal(string.Format(CultureInfo.CurrentCulture, Strings.UpdateAvailableAsk, "9.9.9", MainWindowViewModel.AppVersion), dialog.Message);
            Assert.True(viewModel.IsUpdateAvailable); // still offered in the status bar
            Assert.Equal(0, updates.Downloads);
            await viewModel.DisposeAsync();
        }

        var last = new FakeInteractions
        {
            Dialog = d =>
            {
                ((UpdateDialogViewModel)d).ShowAtStart = false;
                return false;
            },
        };
        await (await StartAsync(updates, last, Settings(temp))).DisposeAsync();
        Assert.Equal(3, updates.Checks);

        // From now on nothing: no window, and the network is not touched either.
        var quiet = new FakeInteractions();
        var settings = Settings(temp);
        Assert.False(settings.Current.UpdateCheckAtStart);
        var silent = await StartAsync(updates, quiet, settings);
        Assert.Empty(quiet.Dialogs);
        Assert.Equal(3, updates.Checks);

        // Turned on again in the Help menu.
        silent.UpdateCheckAtStart = true;
        await silent.DisposeAsync();
        var again = new FakeInteractions { Dialog = _ => false };
        await (await StartAsync(updates, again, Settings(temp))).DisposeAsync();
        Assert.Single(again.Dialogs);
    }

    [AvaloniaFact]
    public async Task AtStart_NothingIsSaid_WhenUpToDateOfflineOrNotTheFirstWindow()
    {
        using var temp = new TempFolder();
        foreach (var (updates, first, checks) in new[]
                 {
                     (new FakeUpdates(new UpdateCheckResult(UpdateCheckStatus.UpToDate)), true, 1),
                     (new FakeUpdates(null), true, 1),
                     (new FakeUpdates(Newer), false, 0),
                     (new FakeUpdates(Newer) { IsInstalled = false }, true, 0),
                 })
        {
            var ui = new FakeInteractions();
            var viewModel = await StartAsync(updates, ui, Settings(temp), first);
            Assert.Empty(ui.Dialogs);
            Assert.Empty(ui.Messages);
            Assert.Equal("", viewModel.Status);
            Assert.False(viewModel.IsUpdateAvailable);
            Assert.Equal(checks, updates.Checks);
            await viewModel.DisposeAsync();
        }
    }

    /// <summary>The Microsoft Store does not remove a SalPDF from the installer: the copy from the Store does, once the user agrees.</summary>
    [AvaloniaFact]
    public async Task StoreCopy_RemovesAnOlderSalPdf_UntilToldNotToAsk()
    {
        using var temp = new TempFolder();
        var older = new FakeOlderCopy { Info = new OlderCopyInfo("0.29.3") };
        async Task<FakeInteractions> Start(int accept, bool doNotShow = false, bool first = true)
        {
            var ui = new FakeInteractions
            {
                Dialog = d =>
                {
                    ((OlderCopyDialogViewModel)d).DoNotShow = doNotShow;
                    return accept-- > 0;
                },
            };
            var services = new AppServices(() => new FakeEngine(2), new NoUpdateService(), [], Source) { UpdatesFromStore = true, OlderCopy = older };
            var viewModel = new MainWindowViewModel(services, Settings(temp)) { Interactions = ui, OfferUpdateAtStart = first };
            await viewModel.StartAsync();
            await viewModel.DisposeAsync();
            Assert.All(ui.ProgressWindows, p => Assert.False(p.Open));
            return ui;
        }
        static string Text(string format) => string.Format(CultureInfo.CurrentCulture, format, "0.29.3");

        var later = await Start(accept: 0);
        var dialog = Assert.IsType<OlderCopyDialogViewModel>(Assert.Single(later.Dialogs));
        Assert.Contains("0.29.3", dialog.Message, StringComparison.Ordinal);
        Assert.Contains("0.29.3", dialog.AcceptText, StringComparison.Ordinal);
        Assert.Equal(0, older.Removals);
        Assert.Empty((await Start(accept: 1, first: false)).Dialogs); // not in every window

        older.Results.Enqueue(OlderCopyRemoval.Refused);
        Assert.Equal([Text(Strings.OlderCopyRefused)], (await Start(accept: 1)).Messages);
        older.Results.Enqueue(OlderCopyRemoval.Failed);
        var failed = await Start(accept: 1);
        Assert.Equal([Text(Strings.OlderCopyFailed)], failed.Messages);
        Assert.Equal(1, failed.InstalledAppsOpened); // the user can still do it there

        // Still open: asked again once it is closed.
        older.Results.Enqueue(OlderCopyRemoval.StillOpen);
        older.Results.Enqueue(OlderCopyRemoval.Removed);
        var removed = await Start(accept: 2);
        Assert.Equal([Text(Strings.OlderCopyStillOpen), Text(Strings.OlderCopyRemoved)], removed.Messages);
        Assert.Equal(2, removed.Dialogs.Count);
        Assert.Equal(0, removed.InstalledAppsOpened);

        Assert.Single((await Start(accept: 0, doNotShow: true)).Dialogs);
        Assert.Empty((await Start(accept: 0)).Dialogs);
    }

    private sealed class FakeOlderCopy : IOlderCopy
    {
        public OlderCopyInfo? Info { get; set; }
        public Queue<OlderCopyRemoval> Results { get; } = [];
        public int Removals { get; private set; }

        public OlderCopyInfo? Find() => Info;

        public Task<OlderCopyRemoval> RemoveAsync()
        {
            Removals++;
            return Task.FromResult(Results.Dequeue());
        }
    }

    private sealed class FakeStoreMove(string? version) : IStoreMove
    {
        public bool ForAllUsers { get; init; }
        public Exception? Failure { get; set; }
        public int Asked { get; private set; }
        public int Moves { get; private set; }

        public Task<string?> FindAsync(CancellationToken cancellationToken = default)
        {
            Asked++;
            return Task.FromResult(version);
        }

        public void MoveAndExit()
        {
            Moves++;
            if (Failure is not null) throw Failure;
        }
    }

    /// <summary>A copy from the installer on Windows: with the Store at hand GitHub is not even asked.</summary>
    [AvaloniaFact]
    public async Task InstallerCopy_LeadsToTheStore_WhichComesBeforeGitHub()
    {
        using var temp = new TempFolder();
        var updates = new FakeUpdates(Newer);
        async Task<(MainWindowViewModel, FakeInteractions)> Start(IStoreMove move, bool accept, bool showAtStart = true, bool first = true)
        {
            var ui = new FakeInteractions
            {
                Dialog = d =>
                {
                    if (d is StoreMoveDialogViewModel store) store.ShowAtStart = showAtStart;
                    return accept;
                },
            };
            var services = new AppServices(() => new FakeEngine(2), updates, [], Source) { StoreMove = move };
            var viewModel = new MainWindowViewModel(services, Settings(temp)) { Interactions = ui, OfferUpdateAtStart = first };
            await viewModel.StartAsync();
            return (viewModel, ui);
        }

        var store = new FakeStoreMove("9.9.9");
        var (window, ui) = await Start(store, accept: false);
        var dialog = Assert.IsType<StoreMoveDialogViewModel>(Assert.Single(ui.Dialogs));
        Assert.Contains(Strings.StoreMoveStepRemove, dialog.Steps);
        Assert.Equal((0, 0), (store.Moves, updates.Checks));
        await window.DisposeAsync();

        (window, ui) = await Start(store, accept: true);
        Assert.Equal(1, store.Moves);
        Assert.Empty(ui.Messages);
        await window.DisposeAsync();

        // Refused or failed: said so, and SalPDF goes on.
        store.Failure = new OperationCanceledException();
        (window, ui) = await Start(store, accept: true);
        Assert.Equal([Strings.StoreMoveRefused], ui.Messages);
        await window.DisposeAsync();
        store.Failure = new InvalidOperationException("why");
        (window, ui) = await Start(store, accept: true, showAtStart: false);
        Assert.Contains("why", Assert.Single(ui.Messages), StringComparison.Ordinal);
        await window.DisposeAsync();

        // No longer at the start, but still from the Help menu.
        var asked = store.Asked;
        (window, ui) = await Start(store, accept: false, showAtStart: false);
        Assert.Empty(ui.Dialogs);
        Assert.Equal(asked, store.Asked);
        await window.CheckForUpdatesCommand.ExecuteAsync(null);
        Assert.IsType<StoreMoveDialogViewModel>(Assert.Single(ui.Dialogs));
        Assert.Equal(0, updates.Checks);
        window.UpdateCheckAtStart = true;
        await window.DisposeAsync();

        // Without the Store, or with an older version there, GitHub as before.
        (window, ui) = await Start(new FakeStoreMove(null), accept: false);
        Assert.IsType<UpdateDialogViewModel>(Assert.Single(ui.Dialogs));
        Assert.Equal(1, updates.Checks);
        await window.DisposeAsync();
    }

    /// <summary>Changes that are neither saved nor given up keep SalPDF as it is.</summary>
    [AvaloniaFact]
    public async Task MovingToTheStore_WaitsForUnsavedChanges()
    {
        using var temp = new TempFolder();
        var store = new FakeStoreMove("9.9.9");
        var ui = new FakeInteractions { SaveChoice = SaveChoice.Cancel };
        var services = new AppServices(() => new FakeEngine(3), new FakeUpdates(Newer), [], Source) { StoreMove = store };
        var viewModel = new MainWindowViewModel(services, Settings(temp)) { Interactions = ui };
        await viewModel.OpenPathAsync(temp.File("a.pdf"));
        viewModel.SelectedDocument!.RotateRightCommand.Execute(null);
        Assert.True(viewModel.SelectedDocument.Session.IsModified);
        await viewModel.CheckForUpdatesCommand.ExecuteAsync(null);
        Assert.Equal((1, 0), (ui.SaveQuestions, store.Moves));
        ui.SaveChoice = SaveChoice.DontSave;
        await viewModel.CheckForUpdatesCommand.ExecuteAsync(null);
        Assert.Equal((2, 1), (ui.SaveQuestions, store.Moves));
        await viewModel.DisposeAsync();
    }

    [Fact]
    public void FailedCheck_SaysWhatIsWrong()
    {
        Assert.Equal(Strings.UpdateCheckBusy, MainWindowViewModel.CheckFailure(new HttpRequestException("rate limit exceeded", null, System.Net.HttpStatusCode.Forbidden)));
        Assert.Contains("503", MainWindowViewModel.CheckFailure(new HttpRequestException("x", null, System.Net.HttpStatusCode.ServiceUnavailable)), StringComparison.Ordinal);
        Assert.Contains("no such host", MainWindowViewModel.CheckFailure(new HttpRequestException("no such host")), StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task UpdateNow_DownloadsThenRestartsWithTheDocumentsOpen()
    {
        using var temp = new TempFolder();
        var updates = new FakeUpdates(Newer);
        var ui = new FakeInteractions();
        var viewModel = await StartAsync(updates, ui, Settings(temp), first: false);
        var path = temp.File("a.pdf");
        await viewModel.OpenPathAsync(path);
        await viewModel.CheckForUpdatesCommand.ExecuteAsync(null);
        Assert.Equal(1, updates.Downloads);
        Assert.False(Assert.Single(ui.ProgressWindows).Open);
        Assert.Equal([path], Assert.Single(updates.Restarts));
        await viewModel.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task UpdateNow_AsksAboutChangesMadeWhileDownloading_AndCancelKeepsSalPdfRunning()
    {
        using var temp = new TempFolder();
        var ui = new FakeInteractions { SaveChoice = SaveChoice.Cancel };
        var updates = new FakeUpdates(Newer);
        var viewModel = await StartAsync(updates, ui, Settings(temp), first: false);
        await viewModel.OpenPathAsync(temp.File("a.pdf"));
        updates.WhileDownloading = () => viewModel.SelectedDocument!.RotateRightCommand.Execute(null);
        await viewModel.CheckForUpdatesCommand.ExecuteAsync(null);
        Assert.Equal(1, ui.SaveQuestions);
        Assert.Empty(updates.Restarts);
        Assert.Single(viewModel.Documents);

        ui.SaveChoice = SaveChoice.DontSave;
        updates.WhileDownloading = null;
        await viewModel.InstallUpdateCommand.ExecuteAsync(null); // the button in the status bar
        Assert.Single(updates.Restarts);
        await viewModel.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task Download_CanBeCancelled_AndAFailureIsExplained()
    {
        using var temp = new TempFolder();
        var ui = new FakeInteractions();
        var updates = new FakeUpdates(Newer);
        var viewModel = await StartAsync(updates, ui, Settings(temp), first: false);
        updates.WhileDownloading = () => ui.ProgressWindows[^1].Progress.CancelCommand.Execute(null);
        await viewModel.CheckForUpdatesCommand.ExecuteAsync(null);
        Assert.Equal(Strings.StatusCancelled, viewModel.Status);
        Assert.Empty(ui.Messages);

        updates.WhileDownloading = () => throw new HttpRequestException("connection lost");
        await viewModel.InstallUpdateCommand.ExecuteAsync(null);
        Assert.Equal(string.Format(CultureInfo.CurrentCulture, Strings.UpdateFailed, "connection lost"), Assert.Single(ui.Messages));
        Assert.All(ui.ProgressWindows, p => Assert.False(p.Open));
        Assert.Empty(updates.Restarts);
        await viewModel.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task HelpMenuCheck_AnswersAlways()
    {
        var ui = new FakeInteractions();
        var (_, viewModel) = Show(() => new FakeEngine(1), ui,
            configure: s => s with { Updates = new FakeUpdates(new UpdateCheckResult(UpdateCheckStatus.UpToDate)) });
        await viewModel.CheckForUpdatesCommand.ExecuteAsync(null);
        Assert.Equal(string.Format(CultureInfo.CurrentCulture, Strings.UpdateUpToDateVersion, MainWindowViewModel.AppVersion), Assert.Single(ui.Messages));
        await viewModel.DisposeAsync();

        var offline = new FakeInteractions();
        (_, viewModel) = Show(() => new FakeEngine(1), offline, configure: s => s with { Updates = new FakeUpdates(null) });
        await viewModel.CheckForUpdatesCommand.ExecuteAsync(null);
        Assert.Equal(string.Format(CultureInfo.CurrentCulture, Strings.UpdateCheckFailed, "offline"), Assert.Single(offline.Messages));
        await viewModel.DisposeAsync();
    }

    /// <summary>The Microsoft Store updates its copy: nothing in SalPDF looks for new versions.</summary>
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HelpMenu_LooksForNewVersions_UnlessTheStoreDoes(bool fromStore)
    {
        var (window, viewModel) = Show(() => new FakeEngine(1), new FakeInteractions(), configure: s => s with { UpdatesFromStore = fromStore });
        window.FindControl<MenuItem>("HelpMenuItem")!.Open();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(!fromStore, window.FindControl<MenuItem>("CheckForUpdatesItem")!.IsVisible);
        Assert.Equal(!fromStore, window.FindControl<MenuItem>("UpdateAtStartItem")!.IsVisible);
        await viewModel.DisposeAsync();
    }

    [AvaloniaFact]
    public void UpdateMessage_NamesNoNumber_WhenBothReadTheSame()
    {
        // A newer test build of this release reads the same ("0.29"), so the message only says a new version is there.
        var sameRelease = MainWindowViewModel.AppFullVersion.Split('-')[0] + "-ci.99999";
        Assert.Equal(Strings.UpdateAvailableNewAsk, MainWindowViewModel.UpdateMessage(sameRelease, ask: true));
        Assert.Equal(Strings.UpdateAvailableNew, MainWindowViewModel.UpdateMessage(sameRelease, ask: false));
        Assert.Equal(string.Format(CultureInfo.CurrentCulture, Strings.UpdateAvailableAsk, "9.9", MainWindowViewModel.AppVersion),
            MainWindowViewModel.UpdateMessage("9.9.0-ci.3", ask: true));
        Assert.Equal(string.Format(CultureInfo.CurrentCulture, Strings.UpdateAvailable, "9.9"), MainWindowViewModel.UpdateMessage("9.9.0", ask: false));
    }

    /// <summary>The real windows: it waits for a dialog that is open, and its buttons and box do what they say.</summary>
    [AvaloniaFact]
    public async Task RealWindow_WaitsForAnOpenDialog_ThenAsks()
    {
        using var temp = new TempFolder();
        var settings = Settings(temp);
        var updates = new FakeUpdates(Newer) { Gate = new TaskCompletionSource() };
        var viewModel = new MainWindowViewModel(new AppServices(() => new FakeEngine(1), updates, [], Source), settings) { OfferUpdateAtStart = true };
        var window = new MainWindow(viewModel) { Width = 1000, Height = 700 };
        window.Show();
        await WaitUntilAsync(() => updates.Checks == 1, "the check at the start");
        var about = viewModel.AboutCommand.ExecuteAsync(null);
        await WaitUntilAsync(() => window.OwnedWindows.Count == 1, "the About window");
        updates.Gate.SetResult();
        await WaitUntilAsync(() => viewModel.IsUpdateAvailable, "the answer");
        await Task.Delay(700);
        Dispatcher.UIThread.RunJobs();
        Assert.IsType<AboutWindow>(Assert.Single(window.OwnedWindows));
        window.OwnedWindows[0].Close();
        await about;

        await WaitUntilAsync(() => window.OwnedWindows.OfType<DialogWindow>().Any(), "the update window");
        var dialog = window.OwnedWindows.OfType<DialogWindow>().Single();
        Capture(dialog, "update-window");
        var news = dialog.GetVisualDescendants().OfType<ItemsControl>().Single(i => i.Name == "UpdateNews");
        Assert.True(news.IsEffectivelyVisible);
        Assert.Equal(2, news.ItemCount);
        var box = dialog.GetVisualDescendants().OfType<CheckBox>().Single(c => c.Name == "UpdateShowAtStart");
        Assert.True(box.IsChecked);
        Assert.Contains(dialog.GetVisualDescendants().OfType<Button>(), b => Equals(b.Content, Strings.UpdateInstall));
        box.IsChecked = false;
        dialog.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, Strings.UpdateLater))
            .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await WaitUntilAsync(() => window.OwnedWindows.Count == 0 && !viewModel.UpdateCheckAtStart, "the window closed");
        Assert.False(Settings(temp).Current.UpdateCheckAtStart); // kept in the settings file
        Assert.Equal(0, updates.Downloads);
        window.Close();
        await viewModel.DisposeAsync();
    }

    [Fact]
    public void News_ComeInTheLanguageOfTheMenus_ElseInEnglish()
    {
        const string notes = "<!-- en -->\r\n- One\r\n- Two\r\n\r\n<!-- id -->\r\n- Satu\r\n\r\n<!-- zh-Hans -->\r\n- 一\r\n";
        IReadOnlyList<string> In(string language, string? text = notes) => ReleaseNotes.Points(text, CultureInfo.GetCultureInfo(language));
        Assert.Equal(["One", "Two"], In("en-US"));
        Assert.Equal(["Satu"], In("id-ID"));
        Assert.Equal(["一"], In("zh-CN"));
        Assert.Equal(["One", "Two"], In("ja"));
        Assert.Equal(["Plain"], In("id", "### Added\n* Plain\nother text")); // notes without languages
        Assert.Empty(In("en", null));
        Assert.Empty(In("en", "nothing listed"));
        Assert.Equal(8, In("en", string.Concat(Enumerable.Repeat("- x\n", 40))).Count);
        Assert.True(In("en", "- " + new string('x', 5000))[0].Length < 400);
    }

    /// <summary>A package without news (or a feed made before they were added) only leaves them out.</summary>
    [AvaloniaFact]
    public void WithoutNews_TheWindowHasNoListOfThem()
    {
        var window = new DialogWindow(new UpdateDialogViewModel("message", true));
        window.Show();
        Dispatcher.UIThread.RunJobs();
        Assert.DoesNotContain(window.GetVisualDescendants().OfType<ItemsControl>(), i => i.Name == "UpdateNews" && i.IsEffectivelyVisible);
        window.Close();
    }

    [Fact]
    public void Copyright_NamesSalSoftware()
    {
        var assembly = typeof(MainWindowViewModel).Assembly;
        Assert.Contains("SalSoftware", assembly.GetCustomAttribute<AssemblyCopyrightAttribute>()!.Copyright, StringComparison.Ordinal);
        Assert.Equal("SalSoftware", assembly.GetCustomAttribute<AssemblyCompanyAttribute>()!.Company);
        foreach (var language in new[] { "en", "id", "zh-Hans", "ja", "es", "ru", "ar", "hi", "th" })
            Assert.EndsWith("2026 SalSoftware", Strings.ResourceManager.GetString(nameof(Strings.AboutCopyright), CultureInfo.GetCultureInfo(language)), StringComparison.Ordinal);
    }

    private sealed class FakeUpdates(UpdateCheckResult? result) : IUpdateService
    {
        private int _checks;

        public int Checks => _checks;
        public int Downloads { get; private set; }
        public List<IReadOnlyList<string>> Restarts { get; } = [];
        public Action? WhileDownloading { get; set; }
        public TaskCompletionSource? Gate { get; init; }
        public bool IsInstalled { get; init; } = true;

        public async Task<UpdateCheckResult> CheckAsync(CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _checks);
            if (Gate is not null) await Gate.Task;
            return result ?? throw new HttpRequestException("offline");
        }

        public async Task DownloadAsync(IProgress<int> progress, CancellationToken cancellationToken = default)
        {
            Downloads++;
            await Task.Yield();
            progress.Report(50);
            WhileDownloading?.Invoke();
            cancellationToken.ThrowIfCancellationRequested();
        }

        public void InstallAndRestart(IReadOnlyList<string> files) => Restarts.Add(files);
    }
}
