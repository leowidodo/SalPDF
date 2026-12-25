// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using CommunityToolkit.Mvvm.Input;
using SalPDF.UI.Resources;
using SalPDF.UI.ViewModels;
using SalPDF.UI.Views;

namespace SalPDF.UI.Guide;

/// <summary>
/// The guide: how to do things with SalPDF, step by step with pictures and a film. One window beside the documents, so
/// the steps can be followed while reading; it closes with the last window of the application.
/// </summary>
public sealed partial class GuideWindow : Window
{
    private readonly GuideBook _book = GuideBook.Current;
    private GuidePicture? _player;

    public GuideWindow()
    {
        InitializeComponent();
        KeyBindings.Add(new KeyBinding { Gesture = new KeyGesture(Key.Escape), Command = new RelayCommand(Close) });
        Title = $"{_book.Title} - SalPDF";
        BookTitle.Text = _book.Title;
        FillList(null);
        SearchBox.TextChanged += (_, _) => FillList(SearchBox.Text);
        SearchBox.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            if (Pages.Items.OfType<ListBoxItem>().FirstOrDefault(i => i.Tag is GuidePage) is { } first) Pages.SelectedItem = first;
            e.Handled = true;
        };
        Pages.SelectionChanged += (_, _) =>
        {
            if ((Pages.SelectedItem as ListBoxItem)?.Tag is GuidePage page) Show(page);
        };
        Opened += (_, _) => SearchBox.Focus();
        Go(_book.Pages[0].Id);
    }

    /// <summary>The open guide, or null.</summary>
    public static GuideWindow? Current { get; private set; }

    internal GuidePage? Shown { get; private set; }

    internal GuidePicture? Player => _player;

    /// <summary>The window whose application opens the practice documents.</summary>
    private MainWindow? _main;

    /// <summary>
    /// Shows the guide <paramref name="id"/> (null: the one last read, or the first) beside <paramref name="main"/>.
    /// </summary>
    public static GuideWindow Open(MainWindow? main, string? id)
    {
        var window = Current;
        if (window is null)
        {
            window = Current = new GuideWindow { _main = main };
            window.Closed += (sender, _) => { if (Current == sender) Current = null; };
            if (main is not null) window.PlaceOver(main);
            window.Show();
        }
        if (main is not null) window._main = main;
        if (id is not null) window.Go(id);
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        window.Activate();
        return window;
    }

    /// <summary>Built again in the language chosen just now, at the same guide.</summary>
    internal static void Relocalize(MainWindow main)
    {
        if (Current is not { } old) return;
        var next = new GuideWindow { _main = main, WindowStartupLocation = WindowStartupLocation.Manual, Position = old.Position, Width = old.Width, Height = old.Height };
        next.Closed += (sender, _) => { if (Current == sender) Current = null; };
        if (old.Shown is { } page) next.Go(page.Id);
        Current = next;
        next.Show();
        old.Close();
        main.Activate();
    }

    /// <summary>In the middle of the window it was opened from (it has no owner, so that it can lie behind it).</summary>
    private void PlaceOver(MainWindow main)
    {
        WindowStartupLocation = WindowStartupLocation.Manual;
        var scale = main.RenderScaling;
        if (main.Screens.ScreenFromWindow(main)?.WorkingArea is { } area)
        {
            Width = Math.Min(Width, area.Width / scale - 40);
            Height = Math.Min(Height, area.Height / scale - 60);
            var x = main.Position.X + (int)((main.Bounds.Width - Width) / 2 * scale);
            var y = main.Position.Y + (int)((main.Bounds.Height - Height) / 2 * scale);
            Position = new PixelPoint(Math.Clamp(x, area.X, Math.Max(area.X, area.Right - (int)(Width * scale))), Math.Clamp(y, area.Y, Math.Max(area.Y, area.Bottom - (int)(Height * scale) - 40)));
        }
    }

    internal void Go(string id)
    {
        if (_book.Pages.FirstOrDefault(p => p.Id == id) is not { } page) return;
        if (Pages.Items.OfType<ListBoxItem>().All(i => (i.Tag as GuidePage)?.Id != id)) SearchBox.Text = "";
        if (Pages.Items.OfType<ListBoxItem>().FirstOrDefault(i => (i.Tag as GuidePage)?.Id == id) is { } item)
        {
            Pages.SelectedItem = item;
            Pages.ScrollIntoView(item);
        }
        Show(page);
    }

    private void FillList(string? search)
    {
        var found = _book.Find(search);
        var searching = !string.IsNullOrWhiteSpace(search);
        Pages.Items.Clear();
        if (searching)
        {
            foreach (var page in found) Pages.Items.Add(Item(page));
        }
        else
        {
            foreach (var (id, title) in _book.Chapters)
            {
                Pages.Items.Add(new ListBoxItem
                {
                    Content = new TextBlock { Text = title, Classes = { "section" } },
                    IsHitTestVisible = false,
                    Focusable = false,
                    Padding = new Thickness(10, 14, 10, 4),
                });
                foreach (var page in found.Where(p => p.Chapter == id)) Pages.Items.Add(Item(page));
            }
        }
        NoMatch.IsVisible = found.Count == 0;
        if (Shown is not null) Pages.SelectedItem = Pages.Items.OfType<ListBoxItem>().FirstOrDefault(i => ReferenceEquals(i.Tag, Shown));

        static ListBoxItem Item(GuidePage page) => new()
        {
            Tag = page,
            Content = new TextBlock { Text = page.Title, TextWrapping = TextWrapping.Wrap, FontSize = 13.5 },
            Padding = new Thickness(10, 7),
            CornerRadius = new CornerRadius(8),
        };
    }

    private void Show(GuidePage page)
    {
        if (page == Shown) return;
        Shown = page;
        var film = GuideFilm.Load(_book.Language, page);
        Page.Children.Clear();
        Page.Children.Add(new StackPanel
        {
            Spacing = 8,
            Children =
            {
                new TextBlock { Text = page.Title, FontSize = 26, FontWeight = FontWeight.Bold, TextWrapping = TextWrapping.Wrap },
                new TextBlock { Text = page.Problem, FontSize = 15, LineHeight = 23, TextWrapping = TextWrapping.Wrap, Classes = { "muted" } },
            },
        });
        Page.Children.Add(PlayerCard(page, film));
        if (page.Samples.Count > 0)
        {
            var practise = new Button { Classes = { "dlg", "accent" }, Content = Strings.GuideTry, HorizontalAlignment = HorizontalAlignment.Left };
            practise.Click += async (_, _) => await PractiseAsync(page);
            Page.Children.Add(practise);
        }
        for (var i = 0; i < page.Steps.Count; i++) Page.Children.Add(Step(i, page.Steps[i], film));
        Page.Children.Add(Notes(page));
        Page.Children.Add(Related(page));
        Scroller.Offset = default;
    }

    private Border PlayerCard(GuidePage page, GuideFilm film)
    {
        var player = _player = GuidePicture.Film(film);
        AutomationProperties.SetName(player, page.Title);
        var caption = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 13.5, LineHeight = 20, VerticalAlignment = VerticalAlignment.Center, MinHeight = 40 };
        var icon = new IconLabel { IconSize = 16 };
        var play = new Button { Classes = { "small" }, Background = Brushes.Transparent, Content = icon, Width = 34, Height = 34, VerticalAlignment = VerticalAlignment.Center };
        var steps = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        for (var i = 0; i < page.Steps.Count; i++)
        {
            var step = i;
            var button = new Button
            {
                Classes = { "small" },
                Content = (i + 1).ToString(CultureInfo.CurrentCulture),
                Width = 28,
                Height = 28,
                CornerRadius = new CornerRadius(14),
                FontSize = 12,
            };
            ToolTip.SetTip(button, new TextBlock { Text = GuideBook.Plain(page.Steps[i]), TextWrapping = TextWrapping.Wrap, MaxWidth = 320 });
            AutomationProperties.SetName(button, GuideBook.Plain(page.Steps[i]));
            button.Click += (_, _) => player.Seek(film.StepStarts[step]);
            steps.Children.Add(button);
        }
        void Toggle()
        {
            if (player.IsPlaying) player.Pause();
            else player.Play();
        }
        play.Click += (_, _) => Toggle();
        player.PointerPressed += (_, _) => Toggle();
        player.Cursor = new Cursor(StandardCursorType.Hand);
        var (shownStep, shownPlaying) = (-1, (bool?)null);
        void Update()
        {
            if (player.IsPlaying != shownPlaying)
            {
                shownPlaying = player.IsPlaying;
                icon.Icon = player.IsPlaying ? Icons.PauseFilm : Icons.PlayFilm;
                var name = player.IsPlaying ? Strings.GuidePause : Strings.GuidePlay;
                ToolTip.SetTip(play, name);
                AutomationProperties.SetName(play, name);
            }
            if (player.Step == shownStep) return;
            shownStep = player.Step;
            caption.Inlines = Inlines($"{shownStep + 1}. {page.Steps[shownStep]}");
            for (var i = 0; i < steps.Children.Count; i++)
            {
                var button = (Button)steps.Children[i];
                button.Background = i == shownStep ? this.TryFindResource("BrandRedBrush", out var red) ? red as IBrush : null : Brushes.Transparent;
                button.Foreground = i == shownStep ? Brushes.White : null;
                if (i != shownStep) button.ClearValue(ForegroundProperty);
            }
        }
        player.Changed += Update;
        player.AttachedToVisualTree += (_, _) => player.Play();
        Update();
        DockPanel.SetDock(play, Dock.Left);
        DockPanel.SetDock(steps, Dock.Right);
        return new Border
        {
            Classes = { "card" },
            ClipToBounds = true,
            Child = new StackPanel
            {
                Children =
                {
                    player,
                    new DockPanel { Margin = new Thickness(12, 8), HorizontalSpacing = 12, Children = { play, steps, caption } },
                },
            },
        };
    }

    private static Border Step(int index, string text, GuideFilm film)
    {
        var number = new Border
        {
            Width = 28,
            Height = 28,
            CornerRadius = new CornerRadius(14),
            VerticalAlignment = VerticalAlignment.Top,
            Child = new TextBlock
            {
                Text = (index + 1).ToString(CultureInfo.CurrentCulture),
                Foreground = Brushes.White,
                FontWeight = FontWeight.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        number.Bind(Border.BackgroundProperty, number.GetResourceObservable("BrandRedBrush"));
        DockPanel.SetDock(number, Dock.Left);
        var picture = GuidePicture.Still(film, index);
        AutomationProperties.SetName(picture, GuideBook.Plain(text));
        return new Border
        {
            Classes = { "card" },
            Padding = new Thickness(18),
            Child = new StackPanel
            {
                Spacing = 14,
                Children =
                {
                    new DockPanel { HorizontalSpacing = 12, Children = { number, Paragraph(text) } },
                    new Border { CornerRadius = new CornerRadius(8), ClipToBounds = true, Child = picture },
                },
            },
        };
    }

    private static Border Notes(GuidePage page)
    {
        var list = new StackPanel { Spacing = 8, Children = { new TextBlock { Text = Strings.GuideNotes, FontSize = 16, FontWeight = FontWeight.SemiBold } } };
        foreach (var note in page.Notes)
        {
            var dot = new TextBlock { Text = "•", FontSize = 14 };
            DockPanel.SetDock(dot, Dock.Left);
            list.Children.Add(new DockPanel { HorizontalSpacing = 10, Children = { dot, Paragraph(note) } });
        }
        return new Border { Classes = { "card" }, Padding = new Thickness(18), Child = list };
    }

    private StackPanel Related(GuidePage page)
    {
        var list = new StackPanel { Spacing = 6, Children = { new TextBlock { Text = Strings.GuideRelated, FontSize = 16, FontWeight = FontWeight.SemiBold } } };
        foreach (var other in page.Related.Select(id => _book.Pages.First(p => p.Id == id)))
        {
            var link = new Button { Classes = { "small" }, Background = Brushes.Transparent, Content = other.Title, Padding = new Thickness(8, 6), Cursor = new Cursor(StandardCursorType.Hand) };
            link.Bind(ForegroundProperty, link.GetResourceObservable("AccentTextBrush"));
            link.Click += (_, _) => Go(other.Id);
            list.Children.Add(link);
        }
        return list;
    }

    private static SelectableTextBlock Paragraph(string text) =>
        new() { Inlines = Inlines(text), TextWrapping = TextWrapping.Wrap, FontSize = 14, LineHeight = 22, VerticalAlignment = VerticalAlignment.Center };

    private static InlineCollection Inlines(string text)
    {
        var inlines = new InlineCollection();
        foreach (var (part, kind) in GuideBook.Parts(text))
            inlines.Add(new Run(part) { FontWeight = kind == GuideTextKind.Plain ? FontWeight.Normal : FontWeight.SemiBold });
        return inlines;
    }

    /// <summary>Opens fresh copies of the practice documents in the application.</summary>
    internal async Task PractiseAsync(GuidePage page)
    {
        if (_main is not { IsVisible: true })
            _main = App.FrontWindow();
        if (_main is null) return;
        await _main.ViewModel.OpenPracticeAsync(_book, page);
        _main.Activate();
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        _player?.Pause();
        _player = null;
    }
}
