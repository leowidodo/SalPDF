// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using SalPDF.UI.Resources;
using SalPDF.UI.Services;
using SalPDF.UI.Themes;
using SalPDF.UI.ViewModels;
using SalPDF.UI.Views;

namespace SalPDF.UI;

public sealed partial class App : Application
{
    private static SettingsStore? s_settings;
    private static ILog s_log = NullLog.Instance;
    private static MainWindow? s_lastActive;

    /// <summary>Set by the entry point before the application starts.</summary>
    public static AppServices? Services { get; set; }

    public static ILog Log => s_log;

    /// <summary>When the process started (<see cref="System.Diagnostics.Stopwatch.GetTimestamp"/>), set by the entry point.</summary>
    public static long LaunchTimestamp { get; set; }

    /// <summary>Milliseconds since the launch, for the startup times in the log.</summary>
    internal static long SinceLaunch() =>
        LaunchTimestamp == 0 ? -1 : (long)System.Diagnostics.Stopwatch.GetElapsedTime(LaunchTimestamp).TotalMilliseconds;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        var services = Services ?? throw new InvalidOperationException("App.Services must be set by the entry point.");
        s_log = services.DataDirectory is { } data ? new FileLog(Path.Combine(data, "logs")) : NullLog.Instance;
        s_settings = new SettingsStore(services.DataDirectory, s_log);
        s_settings.Load(services.LegacySettingsFile, services.OlderData);
        // The menus are in English unless another language was chosen (top right of the window).
        MainWindowViewModel.UseLanguage(MainWindowViewModel.CurrentLanguageCode(s_settings.Current.Language));
        AppTheme.Apply(this, AppTheme.Find(s_settings.Current.Theme));
        s_log.Info($"SalPDF {SalPDF.Core.ProductVersion.FullOf(typeof(App).Assembly)} started ({Environment.OSVersion}, {CultureInfo.CurrentUICulture.Name}, {SinceLaunch()} ms after launch).");
        // An error that stops SalPDF is logged and marked: the next start offers to send a report (only if the user agrees).
        var crashedLastTime = services.StartupTask is null && ErrorReport.TakeCrashMark(services.DataDirectory);
        Dispatcher.UIThread.UnhandledException += (_, e) =>
        {
            s_log.Fail("Unhandled UI exception", e.Exception);
            ErrorReport.MarkCrash(services.DataDirectory);
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            s_log.Fail("Unhandled exception", e.ExceptionObject as Exception);
            ErrorReport.MarkCrash(services.DataDirectory);
        };
        TaskScheduler.UnobservedTaskException += (_, e) => s_log.Fail("Unobserved task exception", e.Exception);

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.ShutdownMode = ShutdownMode.OnLastWindowClose;
            if (services.StartupTask is { } task) StartTask(task);
            else
            {
                var first = CreateWindow(services.StartupFiles);
                if (crashedLastTime) first.ViewModel.OfferReportAfterCrash = true;
                first.ViewModel.OfferUpdateAtStart = true; // the first window only, once per start
                desktop.MainWindow = first;
            }
            desktop.Exit += (_, _) =>
            {
                MainWindowViewModel.ShutdownEngine();
                DocumentViewModel.PageClipboard.Dispose();
                s_log.Info("SalPDF stopped.");
            };
        }
        base.OnFrameworkInitializationCompleted();
        Ready();
    }

    private static MainWindow CreateWindow(IReadOnlyList<string> files)
    {
        var services = (Services ?? throw new InvalidOperationException("App.Services must be set by the entry point.")) with { StartupFiles = files };
        var window = new MainWindow(new MainWindowViewModel(services, s_settings, s_log));
        window.Opened += (_, _) => s_log.Info($"Window shown {SinceLaunch()} ms after launch.");
        Track(window);
        s_lastActive ??= window;
        return window;
    }

    internal static void Track(MainWindow window)
    {
        window.Activated += (_, _) => s_lastActive = window;
        window.Closed += (_, _) =>
        {
            if (s_lastActive == window) s_lastActive = null;
            // The guide alone does not keep the application running.
            if (Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop && !desktop.Windows.OfType<MainWindow>().Any(w => w != window))
                Guide.GuideWindow.Current?.Close();
        };
    }

    /// <summary>A window built again in another language takes the place of <paramref name="previous"/>.</summary>
    internal static void Adopt(MainWindow next, MainWindow previous)
    {
        if (Current is not App || Current.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop) return;
        Track(next);
        if (ReferenceEquals(desktop.MainWindow, previous)) desktop.MainWindow = next;
        if (ReferenceEquals(s_lastActive, previous)) s_lastActive = next;
    }

    /// <summary>The view models of every open window (only <paramref name="own"/> where there is no window list).</summary>
    internal static IReadOnlyList<MainWindowViewModel> AllWindows(MainWindowViewModel own)
    {
        var windows = Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop
            ? desktop.Windows.OfType<MainWindow>().Select(w => w.ViewModel).Distinct().ToList() : [];
        return windows.Contains(own) ? windows : [own];
    }

    /// <summary>Opens another main window (File → New Window).</summary>
    public static void OpenWindow(IReadOnlyList<string> files) => CreateWindow(files).Show();

    /// <summary>File → Exit: closes every window, each asking about unsaved changes.</summary>
    public static void ExitAll()
    {
        if (Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            foreach (var window in desktop.Windows.OfType<MainWindow>().ToList()) window.Close();
    }

    /// <summary>
    /// Files passed to a second start of SalPDF (single instance): a file that is open already is shown in its window,
    /// the others open as tabs of the window used last. Safe to call from any thread.
    /// </summary>
    public static void OpenFromOtherInstance(IReadOnlyList<string> files) => WhenReady(async () =>
    {
        var window = s_lastActive;
        if (window is null)
        {
            if (Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime { Windows.Count: 0 }) return;
            OpenWindow(files);
            return;
        }
        // A document moved to a window of its own must not open a second time in another window.
        var windows = (Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Windows.OfType<MainWindow>().ToList() ?? [];
        MainWindow WindowOf(string file) =>
            window.ViewModel.Shows(file) ? window : windows.FirstOrDefault(w => w.ViewModel.Shows(file)) ?? window;
        var targets = files.GroupBy(WindowOf).ToList();
        if (targets.Count == 0) BringToFront(window);
        foreach (var target in targets)
        {
            BringToFront(target.Key);
            await target.Key.ViewModel.OpenPathsAsync(target);
        }
    });

    /// <summary>
    /// Work on files picked in Explorer, passed on by another start of SalPDF: once for each file, in quick succession. Safe
    /// to call from any thread.
    /// </summary>
    public static void RunFromOtherInstance(QuickRequest request) => WhenReady(() => StartTask(request));

    private static QuickTaskWindows? s_tasks;
    private static int s_tasksStarting;

    private static async void StartTask(QuickRequest request)
    {
        s_tasks ??= new QuickTaskWindows(Services ?? throw new InvalidOperationException("App.Services must be set by the entry point."), s_log);
        // Between two windows of a task (a password, how to split, the list) there may be none for a moment: SalPDF must not end there.
        var desktop = Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime;
        s_tasksStarting++;
        if (desktop is not null) desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        try
        {
            await s_tasks.StartAsync(request);
        }
#pragma warning disable CA1031 // Not worth stopping SalPDF with the documents it has open.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            s_log.Fail("Task from Explorer failed", ex);
        }
        if (--s_tasksStarting > 0 || desktop is null) return;
        desktop.ShutdownMode = ShutdownMode.OnLastWindowClose;
        if (desktop.Windows.Count == 0) Dispatcher.UIThread.Post(() => { if (s_tasksStarting == 0 && desktop.Windows.Count == 0) desktop.Shutdown(); });
    }

    private static readonly Lock s_readyLock = new();
    private static List<Action>? s_waiting = [];

    /// <summary>
    /// Runs <paramref name="action"/> on the UI thread; what other starts of SalPDF pass on while this one is still starting
    /// waits until it can show windows, and so does what needs the language chosen in SalPDF.
    /// </summary>
    public static void WhenReady(Action action)
    {
        lock (s_readyLock)
            if (s_waiting is { } waiting)
            {
                waiting.Add(action);
                return;
            }
        Dispatcher.UIThread.Post(action);
    }

    private static void Ready()
    {
        List<Action> waited;
        lock (s_readyLock)
        {
            waited = s_waiting ?? [];
            s_waiting = null;
        }
        foreach (var action in waited) Dispatcher.UIThread.Post(action);
    }

    /// <summary>The window used last, or a new one when only the guide is open; null outside the application (tests).</summary>
    internal static MainWindow? FrontWindow()
    {
        if (Current is not App || Services is null) return null;
        if ((s_lastActive ?? (Current.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Windows.OfType<MainWindow>().FirstOrDefault()) is { } window) return window;
        window = CreateWindow([]);
        window.Show();
        return window;
    }

    private static void BringToFront(MainWindow window)
    {
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        window.Activate();
    }
}
