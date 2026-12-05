// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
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
            MinWidth = 360,
            MaxWidth = 560,
            CanResize = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        foreach (var (text, value, isDefault) in buttons)
        {
            var button = new Button { Content = text, MinWidth = 88, IsDefault = isDefault, IsCancel = Equals(value, whenClosed) };
            if (isDefault) button.Classes.Add("accent");
            button.Click += (_, _) =>
            {
                result = value;
                window.Close();
            };
            row.Children.Add(button);
        }
        window.Content = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 20,
            Children = { new SelectableTextBlock { Text = message, TextWrapping = Avalonia.Media.TextWrapping.Wrap }, row },
        };
        await window.ShowDialog(owner);
        return result;
    }
}
