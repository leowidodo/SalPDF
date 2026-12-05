// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using SalPDF.UI.Resources;
using SalPDF.UI.Services;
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

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        var services = Services ?? throw new InvalidOperationException("App.Services must be set by the entry point.");
        s_log = services.DataDirectory is { } data ? new FileLog(Path.Combine(data, "logs")) : NullLog.Instance;
        s_settings = new SettingsStore(services.DataDirectory, s_log);
        s_settings.Load(services.LegacySettingsFile);
        if (s_settings.Current.Language is { Length: > 0 } language)
        {
            var culture = CultureInfo.GetCultureInfo(language);
            CultureInfo.CurrentUICulture = CultureInfo.DefaultThreadCurrentUICulture = culture;
            Strings.Culture = culture;
        }
        s_log.Info($"SalPDF started ({typeof(App).Assembly.GetName().Version}, {Environment.OSVersion}, {CultureInfo.CurrentUICulture.Name}).");
        Dispatcher.UIThread.UnhandledException += (_, e) => s_log.Fail("Unhandled UI exception", e.Exception);
        TaskScheduler.UnobservedTaskException += (_, e) => s_log.Fail("Unobserved task exception", e.Exception);

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.ShutdownMode = ShutdownMode.OnLastWindowClose;
            desktop.MainWindow = CreateWindow(services.StartupFiles);
            desktop.Exit += (_, _) =>
            {
                MainWindowViewModel.ShutdownEngine();
                s_log.Info("SalPDF stopped.");
            };
        }
        base.OnFrameworkInitializationCompleted();
    }

    private static MainWindow CreateWindow(IReadOnlyList<string> files)
    {
        var services = (Services ?? throw new InvalidOperationException("App.Services must be set by the entry point.")) with { StartupFiles = files };
        var window = new MainWindow(new MainWindowViewModel(services, s_settings, s_log));
        window.Activated += (_, _) => s_lastActive = window;
        window.Closed += (_, _) => { if (s_lastActive == window) s_lastActive = null; };
        s_lastActive ??= window;
        return window;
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
    /// Files passed to a second start of SalPDF (single instance): they open as tabs of the window used last, which is
    /// brought to the front. Safe to call from any thread.
    /// </summary>
    public static void OpenFromOtherInstance(IReadOnlyList<string> files) => Dispatcher.UIThread.Post(async () =>
    {
        var window = s_lastActive;
        if (window is null)
        {
            if (Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime { Windows.Count: 0 }) return;
            OpenWindow(files);
            return;
        }
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        window.Activate();
        await window.ViewModel.OpenPathsAsync(files);
    });
}
