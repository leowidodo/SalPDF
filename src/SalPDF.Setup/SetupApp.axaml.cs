// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using SalPDF.Setup.Model;
using SalPDF.Setup.ViewModels;
using SalPDF.Setup.Views;

namespace SalPDF.Setup;

public sealed class SetupApp : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop && OperatingSystem.IsWindows())
            desktop.MainWindow = new SetupWindow(new SetupViewModel(new WindowsSetupSystem()));
        base.OnFrameworkInitializationCompleted();
    }
}
