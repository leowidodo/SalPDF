// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Globalization;
using System.Reflection;
using SalPDF.Core;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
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
        VersionText.Text = string.Format(CultureInfo.CurrentCulture, Strings.AboutVersion, ProductVersion.Of(typeof(AboutWindow).Assembly));
        var full = ProductVersion.FullOf(typeof(AboutWindow).Assembly);
        if (ProductVersion.IsPrerelease(full))
        {
            BuildText.Text = string.Format(CultureInfo.CurrentCulture, Strings.AboutFullVersion, full);
            BuildText.IsVisible = true;
        }
        Features.ItemsSource = Strings.AboutFeatures.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        SourceButton.Click += async (_, _) => await Launcher.LaunchUriAsync(sourceCodeUrl);
        // The notices of the libraries and fonts SalPDF uses ship next to the program (THIRD-PARTY-NOTICES.md).
        LicensesButton.Click += async (_, _) =>
        {
            var notices = new FileInfo(Path.Combine(AppContext.BaseDirectory, NoticesFile));
            if (notices.Exists) await Launcher.LaunchFileInfoAsync(notices);
            else await Launcher.LaunchUriAsync(new Uri(sourceCodeUrl.AbsoluteUri.TrimEnd('/') + "/blob/main/" + NoticesFile));
        };
        CloseButton.Click += (_, _) => Close();
    }

    internal const string NoticesFile = "THIRD-PARTY-NOTICES.md";
}
