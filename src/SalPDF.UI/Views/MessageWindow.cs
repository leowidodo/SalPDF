// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using SalPDF.UI.Resources;

namespace SalPDF.UI.Views;

/// <summary>A small message box with any set of buttons (messages, confirmations, "save changes?").</summary>
internal static class MessageWindow
{
    public static async Task<T> AskAsync<T>(Window owner, string message, IReadOnlyList<(string Text, T Value, bool IsDefault)> buttons, T whenClosed)
    {
        var result = whenClosed;
        var window = new Window
        {
            Title = Strings.AppTitle,
            SizeToContent = SizeToContent.WidthAndHeight,
            MinWidth = 400,
            MaxWidth = 560,
            CanResize = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        window[!Window.BackgroundProperty] = new DynamicResourceExtension("SurfaceBrush");
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        foreach (var (text, value, isDefault) in buttons)
        {
            var button = new Button { Content = text, IsDefault = isDefault, IsCancel = Equals(value, whenClosed) };
            button.Classes.Add("dlg");
            if (isDefault) button.Classes.Add("accent");
            button.Click += (_, _) =>
            {
                result = value;
                window.Close();
            };
            row.Children.Add(button);
        }
        // The message beside an icon tile, the buttons in a footer band (same look as the other dialogs).
        var tile = new Border
        {
            Width = 36,
            Height = 36,
            CornerRadius = new CornerRadius(9),
            Margin = new Thickness(0, 0, 14, 0),
            VerticalAlignment = VerticalAlignment.Top,
            Child = new IconLabel { Icon = Icons.Info, IconSize = 20, VerticalAlignment = VerticalAlignment.Center },
        };
        tile[!Border.BackgroundProperty] = new DynamicResourceExtension("BrandRedSoftBrush");
        tile.Child[!IconLabel.IconBrushProperty] = new DynamicResourceExtension("BrandRedBrush");
        DockPanel.SetDock(tile, Dock.Left);
        var footer = new Border
        {
            Padding = new Thickness(24, 14),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Child = row,
        };
        footer[!Border.BackgroundProperty] = new DynamicResourceExtension("SubtleBrush");
        footer[!Border.BorderBrushProperty] = new DynamicResourceExtension("HairlineBrush");
        DockPanel.SetDock(footer, Dock.Bottom);
        window.Content = new DockPanel
        {
            Children =
            {
                footer,
                new DockPanel
                {
                    Margin = new Thickness(24, 22, 24, 22),
                    Children =
                    {
                        tile,
                        new SelectableTextBlock { Text = message, TextWrapping = Avalonia.Media.TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center },
                    },
                },
            },
        };
        await window.ShowDialog(owner);
        return result;
    }
}
