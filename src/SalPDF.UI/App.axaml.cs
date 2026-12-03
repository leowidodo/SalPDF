// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using SalPDF.UI.Services;
using SalPDF.UI.ViewModels;
using SalPDF.UI.Views;

namespace SalPDF.UI;

public sealed partial class App : Application
{
    /// <summary>Set by the entry point before the application starts.</summary>
    public static AppServices? Services { get; set; }

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        var services = Services ?? throw new InvalidOperationException("App.Services must be set by the entry point.");
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var viewModel = new MainWindowViewModel(services);
            desktop.MainWindow = new MainWindow(viewModel, services.SourceCodeUrl);
            desktop.ShutdownRequested += async (_, _) => await viewModel.DisposeAsync();
        }
        base.OnFrameworkInitializationCompleted();
    }
}
