// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SalPDF.UI.Resources;
using SalPDF.UI.Services;
using SalPDF.UI.ViewModels;
using SalPDF.UI.Views;
using Xunit;
using static SalPDF.UI.Tests.TestSupport;

namespace SalPDF.UI.Tests;

public sealed class LanguageTests
{
    [Fact]
    public void English_IsTheDefault_AndEveryLanguageHasItsOwnName()
    {
        Assert.Equal("en", MainWindowViewModel.CurrentLanguageCode(null));
        Assert.Equal("en", MainWindowViewModel.CurrentLanguageCode("xx"));
        Assert.Equal("id", MainWindowViewModel.CurrentLanguageCode("id"));
        Assert.Equal(["en", "id", "zh-Hans", "ja", "es", "ru", "ar", "hi", "th"], MainWindowViewModel.UiLanguages.Select(l => l.Code));
        Assert.Equal(9, MainWindowViewModel.UiLanguages.Select(l => l.Name).Distinct().Count());
    }

    [AvaloniaFact]
    public async Task ChoosingALanguage_RebuildsTheWindowInIt_AndKeepsTheDocuments()
    {
        var culture = (Strings.Culture, CultureInfo.CurrentUICulture);
        try
        {
            using var temp = new TempFolder();
            var settings = new SettingsStore(temp.Path, NullLog.Instance);
            settings.Load();
            MainWindowViewModel.UseLanguage(MainWindowViewModel.CurrentLanguageCode(settings.Current.Language));
            var (window, viewModel) = Show(() => new FakeEngine(3), settings: settings);
            viewModel.Interactions = window;
            await viewModel.OpenPathAsync(temp.File("report.pdf"));
            var document = viewModel.SelectedDocument!;
            document.Session.Rotate(1, clockwise: true); // an unsaved change survives the switch
            Assert.Equal("English", viewModel.Language.Name);
            Assert.Equal(9, viewModel.Languages.Count);
            Assert.Single(viewModel.Languages, l => l.IsCurrent);
            var button = window.FindControl<Button>("LanguageButton")!;
            Assert.Contains(button.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "English");
            Assert.Contains(window.FindControl<Button>("RibbonToggle")!.GetVisualDescendants().OfType<TextBlock>(),
                t => t.Text == "Show/Hide" && t.IsEffectivelyVisible);
            Capture(window, "language-en");

            viewModel.SetLanguageCommand.Execute(viewModel.Languages.First(l => l.Code == "id"));
            var next = window.Replacement!;
            Dispatcher.UIThread.RunJobs();
            Assert.False(window.IsVisible);
            Assert.True(next.IsVisible);
            Assert.Equal("id", settings.Current.Language);
            Assert.Same(viewModel, next.DataContext);
            Assert.Same(next, viewModel.Interactions);
            Assert.Same(document, Assert.Single(viewModel.Documents));
            Assert.True(document.Session.IsModified);
            Assert.Equal("Bahasa Indonesia", viewModel.Language.Name);
            var tabs = next.FindControl<TabStrip>("RibbonTabs")!;
            Assert.Equal("Beranda", tabs.GetVisualDescendants().OfType<TabStripItem>().First().Content);
            Assert.Contains(next.FindControl<Button>("RibbonToggle")!.GetVisualDescendants().OfType<TextBlock>(),
                t => t.Text == "Tampil/Sembunyi" && t.IsEffectivelyVisible);
            await WaitUntilAsync(() => document.Pages[0].Image is not null, "the page shown again");
            Capture(next, "language-id");

            // Every language can be chosen.
            var current = next;
            foreach (var (code, name) in MainWindowViewModel.UiLanguages.Reverse())
            {
                viewModel.SetLanguageCommand.Execute(viewModel.Languages.First(l => l.Code == code));
                current = current.Replacement ?? current;
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(name, viewModel.Language.Name);
                Assert.Equal(code, Strings.Culture!.Name);
                Capture(current, $"language-{code}");
            }
            await viewModel.DisposeAsync();
        }
        finally
        {
            (Strings.Culture, CultureInfo.CurrentUICulture) = culture;
        }
    }

    [AvaloniaFact]
    public void Flags_AreDrawn_ForEveryLanguage()
    {
        var list = new StackPanel { Spacing = 6, Margin = new Thickness(12) };
        foreach (var (code, name) in MainWindowViewModel.UiLanguages)
            list.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 10,
                Children =
                {
                    new Flag { Code = code, Width = 44, Height = 30 },
                    new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center, FontSize = 16 },
                },
            });
        var window = new Window { Width = 320, Height = 380, Content = list };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        Capture(window, "language-flags");
        Assert.All(list.GetVisualDescendants().OfType<Flag>(), f => Assert.True(f.Bounds.Width > 0));
        window.Close();
    }
}
