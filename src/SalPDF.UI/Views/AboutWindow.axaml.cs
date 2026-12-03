// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Globalization;
using System.Reflection;
using Avalonia.Controls;
using SalPDF.UI.Resources;

namespace SalPDF.UI.Views;

public sealed partial class AboutWindow : Window
{
    // Required by the XAML designer/loader.
    public AboutWindow() : this(new Uri("https://example.invalid"))
    {
    }

    public AboutWindow(Uri sourceCodeUrl)
    {
        InitializeComponent();
        var version = typeof(AboutWindow).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "?";
        VersionText.Text = string.Format(CultureInfo.CurrentCulture, Strings.AboutVersion, version.Split('+')[0]);
        SourceButton.Click += async (_, _) => await Launcher.LaunchUriAsync(sourceCodeUrl);
        CloseButton.Click += (_, _) => Close();
    }
}
