// Copyright (C) 2026 SalSoftware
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
        var culture = (Strings.Culture, CultureInfo.CurrentUICulture, CultureInfo.DefaultThreadCurrentUICulture);
        try
        {
            using var temp = new TempFolder();
            var settings = new SettingsStore(temp.Path, NullLog.Instance);
            settings.Load();
            MainWindowViewModel.UseLanguage(MainWindowViewModel.CurrentLanguageCode(settings.Current.Language));
            var (window, viewModel) = Show(() => new FakeEngine(3), settings: settings);
            viewModel.Interactions = window;
            window.Width = 1500; // wide enough for the names in the top row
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
            (Strings.Culture, CultureInfo.CurrentUICulture, CultureInfo.DefaultThreadCurrentUICulture) = culture; // the last one too, or later tests run in Thai
        }
    }

    /// <summary>
    /// In every language the ribbon's labels show whole: a long label wraps onto a second line between words and stays
    /// inside its button, the Home tab fits a 1280-pixel window in most languages, and where the window is too narrow the
    /// scroll bar gets a strip under the labels instead of covering them.
    /// </summary>
    [AvaloniaFact]
    public void Ribbon_LabelsShowWhole_InEveryLanguage()
    {
        var culture = (Strings.Culture, CultureInfo.CurrentUICulture, CultureInfo.DefaultThreadCurrentUICulture);
        try
        {
            var fits = 0;
            var wholeSearch = 0;
            var fitsNarrower = 0;
            foreach (var (code, _) in MainWindowViewModel.UiLanguages)
            {
                MainWindowViewModel.UseLanguage(code);
                var (window, _) = Show(() => new FakeEngine(1));
                window.Width = 1280;
                Dispatcher.UIThread.RunJobs();
                var tabs = window.FindControl<TabStrip>("RibbonTabs")!;
                var scroll = window.FindControl<ScrollViewer>("RibbonScroll")!;
                var ribbon = window.FindControl<Panel>("Ribbon")!;
                for (var tab = 0; tab < tabs.ItemCount; tab++)
                {
                    tabs.SelectedIndex = tab;
                    Dispatcher.UIThread.RunJobs();
                    foreach (var button in ribbon.Children[tab].GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("rb")))
                    {
                        var labels = button.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && !string.IsNullOrEmpty(t.Text));
                        foreach (var label in labels)
                        {
                            var at = label.TranslatePoint(default, button)!.Value;
                            Assert.True(at.Y + label.Bounds.Height <= button.Bounds.Height + 0.5, $"{code}: '{label.Text}' fits its button");
                            Assert.True(label.TextLayout.TextLines.Count <= 2, $"{code}: '{label.Text}' on two lines at most");
                            // Wrapped between words: no line ends inside a word (Chinese and Japanese excepted).
                            if (code is not ("zh-Hans" or "ja" or "th"))
                                Assert.All(label.TextLayout.TextLines.Take(label.TextLayout.TextLines.Count - 1), line =>
                                    Assert.True(line.FirstTextSourceIndex + line.Length >= label.Text!.Length ||
                                                label.Text![line.FirstTextSourceIndex + line.Length - 1] == ' ' ||
                                                label.Text![line.FirstTextSourceIndex + line.Length] == ' ', $"{code}: '{label.Text}' broken in a word"));
                        }
                    }
                    var overflow = scroll.Extent.Width > scroll.Viewport.Width + 0.5;
                    if (tab == 0 && !overflow) fits++;
                    Assert.Equal(overflow ? MainWindow.RibbonScrollBarSpace : 0, ribbon.Margin.Bottom);
                }
                // A little narrower: Home gives up what other tabs have too before anything has to be scrolled, and takes it back.
                tabs.SelectedIndex = 0;
                var home = window.FindControl<StackPanel>("HomePage")!;
                Dispatcher.UIThread.RunJobs();
                var whole = home.Classes.Contains("narrow1");
                window.Width = 1100;
                Dispatcher.UIThread.RunJobs();
                Assert.Contains("narrow1", home.Classes);
                if (scroll.Extent.Width <= scroll.Viewport.Width + 0.5) fitsNarrower++;
                Capture(window, $"ribbon-1100-{code}");
                window.Width = 1280;
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(whole, home.Classes.Contains("narrow1"));
                // Narrow: the commands scroll, above the bar.
                window.Width = 800;
                tabs.SelectedIndex = 0;
                Dispatcher.UIThread.RunJobs();
                Assert.True(scroll.Extent.Width > scroll.Viewport.Width);
                Assert.Equal(MainWindow.RibbonScrollBarSpace, ribbon.Margin.Bottom);
                // The top row keeps every tab whole: the theme, language and Show/Hide buttons give up their labels first, then
                // the search box its place for an icon.
                Dispatcher.UIThread.RunJobs();
                var row = window.FindControl<DockPanel>("TopRow")!;
                foreach (var item in tabs.GetVisualDescendants().OfType<TabStripItem>())
                {
                    var left = item.TranslatePoint(default, tabs)!.Value.X;
                    Assert.True(left >= -0.5 && left + item.Bounds.Width <= tabs.Bounds.Width + 0.5, $"{code}: tab '{item.Content}' whole");
                }
                Assert.Contains("compact", row.Classes);
                Assert.DoesNotContain(window.FindControl<Button>("LanguageButton")!.GetVisualDescendants().OfType<TextBlock>(), t => t.IsEffectivelyVisible);
                var searchBox = window.FindControl<TextBox>("SearchBox")!;
                Assert.NotEqual(searchBox.IsEffectivelyVisible, window.FindControl<Button>("SearchButton")!.IsEffectivelyVisible);
                if (searchBox.IsEffectivelyVisible) wholeSearch++;
                Capture(window, $"ribbon-narrow-{code}");
                window.Width = 1500; // the names of the longest languages need more than 1280
                Dispatcher.UIThread.RunJobs();
                Dispatcher.UIThread.RunJobs();
                Assert.DoesNotContain("compact", row.Classes);
                window.Close();
            }
            Assert.True(fits >= 6, $"Home fits 1280 pixels in {fits} of 9 languages");
            Assert.True(fitsNarrower >= 6, $"Home fits 1100 pixels in {fitsNarrower} of 9 languages");
            Assert.InRange(wholeSearch, 0, 8); // at 800 pixels most languages have only the search button
        }
        finally
        {
            (Strings.Culture, CultureInfo.CurrentUICulture, CultureInfo.DefaultThreadCurrentUICulture) = culture; // the last one too, or later tests run in Thai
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
