// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SalPDF.UI.Services;
using SalPDF.UI.Themes;
using SalPDF.UI.ViewModels;
using SalPDF.UI.Views;
using Xunit;
using static SalPDF.UI.Tests.TestSupport;

namespace SalPDF.UI.Tests;

/// <summary>The themes: every one readable, applied to the whole application at once and kept for the next start.</summary>
public sealed class ThemeTests
{
    [AvaloniaFact]
    public async Task ATheme_ChangesEveryWindowAtOnce_AndStaysForTheNextStart()
    {
        using var temp = new TempFolder();
        var settings = new SettingsStore(temp.Path, NullLog.Instance);
        settings.Load();
        try
        {
            var (window, viewModel) = Show(() => new FakeEngine(2), settings: settings);
            await viewModel.OpenPathAsync(temp.File("a.pdf"));
            Assert.Equal("salpdf", Assert.Single(viewModel.Themes, t => t.IsCurrent).Theme.Id);
            var chrome = window.FindControl<Border>("RibbonBody")!;
            var before = ((ISolidColorBrush)chrome.Background!).Color;
            var changed = false;
            viewModel.PropertyChanged += (_, e) => changed |= e.PropertyName == nameof(viewModel.Themes);

            var midnight = viewModel.Themes.First(t => t.Theme.Id == "midnight");
            viewModel.SetThemeCommand.Execute(midnight);
            Dispatcher.UIThread.RunJobs();

            Assert.True(changed);
            Assert.Equal(ThemeVariant.Dark, window.ActualThemeVariant);
            Assert.Equal(midnight.Theme.Chrome, ((ISolidColorBrush)chrome.Background!).Color);
            Assert.NotEqual(before, midnight.Theme.Chrome);
            // The open document and what Fluent draws itself follow too; the icons are drawn the theme's way.
            Assert.Single(viewModel.Documents);
            Assert.True(window.TryFindResource("SystemAccentColor", window.ActualThemeVariant, out var accent) && accent is Color color && color == midnight.Theme.Accent);
            var icon = window.GetVisualDescendants().OfType<IconLabel>().First(i => i.Icon == Icons.Print && i.IsEffectivelyVisible);
            Assert.Contains(icon.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>(), p => p.IsVisible && p.StrokeThickness == midnight.Theme.Icons.Stroke);

            var reloaded = new SettingsStore(temp.Path, NullLog.Instance);
            reloaded.Load();
            Assert.Equal("midnight", reloaded.Current.Theme);

            // Back to the first one: nothing of the other is left behind.
            viewModel.SetThemeCommand.Execute(viewModel.Themes[0]);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(before, ((ISolidColorBrush)chrome.Background!).Color);
            await viewModel.DisposeAsync();
        }
        finally
        {
            AppTheme.Apply(Application.Current!, AppTheme.Default);
        }
    }

    /// <summary>Pictures of every tab, of a narrow window and of the list of themes; a click in the list changes the theme.</summary>
    [AvaloniaFact]
    public async Task TheListOfThemes_ShowsEveryThemeAsAWindow_AndAClickChoosesIt()
    {
        using var temp = new TempFolder();
        var settings = new SettingsStore(temp.Path, NullLog.Instance);
        settings.Load();
        try
        {
            var (window, viewModel) = Show(() => new FakeEngine(3), settings: settings);
            (window.Width, window.Height) = (1280, 760);
            await viewModel.OpenPathAsync(temp.File("Laporan.pdf"));
            var tabs = window.FindControl<TabStrip>("RibbonTabs")!;
            for (var tab = 0; tab < 6; tab++)
            {
                tabs.SelectedIndex = tab;
                Dispatcher.UIThread.RunJobs();
                Capture(window, $"ribbon-tab-{tab}");
            }
            window.Width = 1000; // the buttons lose their names, the lists they open keep them
            Dispatcher.UIThread.RunJobs();
            Assert.Contains("compact", window.FindControl<DockPanel>("TopRow")!.Classes);
            Capture(window, "window-1000");
            var languages = window.FindControl<Button>("LanguageButton")!;
            languages.Flyout!.ShowAt(languages);
            Dispatcher.UIThread.RunJobs();
            Capture(window, "language-list");
            languages.Flyout.Hide();
            var button = window.FindControl<Button>("ThemeButton")!;
            button.Flyout!.ShowAt(button);
            Dispatcher.UIThread.RunJobs();
            Capture(window, "theme-list");
            var list = (ItemsControl)((Flyout)button.Flyout).Content!;
            var choices = list.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("theme")).ToList();
            Assert.Equal(AppTheme.All.Count, choices.Count);
            Assert.All(choices, c => Assert.True(c.Bounds.Width > 100 && c.Bounds.Height > 80));
            Assert.All(choices.Zip(viewModel.Themes), c => Assert.Contains(c.First.GetVisualDescendants().OfType<TextBlock>(), t => t.IsVisible && t.Text == c.Second.Name));
            Assert.Equal(0, choices.FindIndex(c => c.Classes.Contains("current")));

            choices[3].RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(AppTheme.All[3].Id, settings.Current.Theme);
            var ground = list.GetVisualAncestors().OfType<FlyoutPresenter>().First().Background;
            Assert.Equal(AppTheme.All[3].Surface, Assert.IsAssignableFrom<ISolidColorBrush>(ground).Color);
            Assert.True(button.Flyout.IsOpen); // so that another one can be tried
            choices = list.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("theme")).ToList();
            Assert.Equal(3, choices.FindIndex(c => c.Classes.Contains("current")));
            Capture(window, "theme-list-chosen");
            await viewModel.DisposeAsync();
        }
        finally
        {
            AppTheme.Apply(Application.Current!, AppTheme.Default);
        }
    }

    [Fact]
    public void EveryTheme_CanBeRead()
    {
        Assert.Equal(AppTheme.All.Count, AppTheme.All.Select(t => t.Id).Distinct().Count());
        Assert.Same(AppTheme.Default, AppTheme.Find(null));
        Assert.Same(AppTheme.Default, AppTheme.Find("one that is gone"));
        foreach (var theme in AppTheme.All)
        {
            foreach (var ground in new[] { theme.TopRow, theme.Chrome, theme.Surface, theme.Subtle, theme.Background })
            {
                AtLeast(7, theme.Text, ground, $"{theme.Id}: text on {ground}");
                AtLeast(4.5, theme.MutedText, ground, $"{theme.Id}: muted text on {ground}");
                AtLeast(4.5, theme.AccentText, ground, $"{theme.Id}: accent text on {ground}");
            }
            AtLeast(4.5, Colors.White, theme.Accent, $"{theme.Id}: white on the accent");
            AtLeast(4.5, Colors.White, theme.HeroFrom, $"{theme.Id}: the welcome");
            AtLeast(4, Colors.White, theme.HeroTo, $"{theme.Id}: the welcome");
        }

        static void AtLeast(double least, Color a, Color b, string what)
        {
            var (x, y) = (Luminance(a) + 0.05, Luminance(b) + 0.05);
            Assert.True(Math.Max(x, y) / Math.Min(x, y) >= least, $"{what}: {Math.Max(x, y) / Math.Min(x, y):0.0}");
        }

        static double Luminance(Color color)
        {
            static double Part(byte value) => value / 255d is var v && v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
            return 0.2126 * Part(color.R) + 0.7152 * Part(color.G) + 0.0722 * Part(color.B);
        }
    }

    /// <summary>Pictures of every theme (artifacts/ui); that each draws its own start page and icons.</summary>
    [AvaloniaFact]
    public async Task EveryTheme_DrawsTheStartPage_TheWindowAndADialog()
    {
        using var temp = new TempFolder();
        var settings = new SettingsStore(temp.Path, NullLog.Instance);
        settings.Load();
        settings.AddRecent(temp.File("Laporan tahunan.pdf"));
        settings.AddRecent(temp.File("Kontrak kerja sama.pdf"));
        try
        {
            foreach (var theme in AppTheme.All)
            {
                AppTheme.Apply(Application.Current!, theme);
                var (window, viewModel) = Show(() => new FakeEngine(3), settings: settings);
                (window.Width, window.Height) = (1280, 820);
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(theme.Artwork, window.GetVisualDescendants().OfType<ThemeArt>().Single().Artwork);
                Capture(window, $"theme-{theme.Id}-start");
                await viewModel.OpenPathAsync(temp.File("Laporan tahunan.pdf"));
                Dispatcher.UIThread.RunJobs();
                Capture(window, $"theme-{theme.Id}-window");
                await viewModel.DisposeAsync();
                window.Close();
                var dialog = new DialogWindow(new WatermarkDialogViewModel(5, 0));
                dialog.Show();
                Dispatcher.UIThread.RunJobs();
                Capture(dialog, $"theme-{theme.Id}-dialog");
                dialog.Close();
            }
        }
        finally
        {
            AppTheme.Apply(Application.Current!, AppTheme.Default);
        }
    }
}
