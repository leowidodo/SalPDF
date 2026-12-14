// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using SalPDF.UI.Resources;

namespace SalPDF.UI.Views;

/// <summary>
/// The hover hint of a toolbar button: its name (the label under the icon, or the tooltip), a description when the
/// tooltip says more than the name, and the keyboard shortcut as key caps, e.g. Presentation · F5. Set
/// <c>v:Hint.Keys="F5"</c> on a button with a shortcut; <c>v:Hint.Enabled</c> (set by style on every icon button) gives the
/// others the same hint without keys.
/// </summary>
public static class Hint
{
    public static readonly AttachedProperty<string?> KeysProperty =
        AvaloniaProperty.RegisterAttached<Control, string?>("Keys", typeof(Hint));

    public static readonly AttachedProperty<bool> EnabledProperty =
        AvaloniaProperty.RegisterAttached<Control, bool>("Enabled", typeof(Hint));

    // The tooltip text the button had before the hint replaced it (kept so the hint can be built again).
    private static readonly AttachedProperty<string?> DescriptionProperty =
        AvaloniaProperty.RegisterAttached<Control, string?>("Description", typeof(Hint));

    static Hint()
    {
        KeysProperty.Changed.AddClassHandler<Control>((control, _) => Watch(control));
        EnabledProperty.Changed.AddClassHandler<Control>((control, _) => Watch(control));
    }

    public static string? GetKeys(Control control) => control.GetValue(KeysProperty);

    public static void SetKeys(Control control, string? value) => control.SetValue(KeysProperty, value);

    public static bool GetEnabled(Control control) => control.GetValue(EnabledProperty);

    public static void SetEnabled(Control control, bool value) => control.SetValue(EnabledProperty, value);

    /// <summary>The shortcut as people read it: "Ctrl+OemPlus" → "Ctrl + +", "Ctrl+D0" → "Ctrl + 0".</summary>
    public static IReadOnlyList<string> KeyCaps(string keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        // "Ctrl++" cannot be split on '+'; gestures here are written with key names (OemPlus), so '+' only separates.
        return [.. keys.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(KeyName)];
    }

    private static string KeyName(string key) => key switch
    {
        "Ctrl" or "Control" => OperatingSystem.IsMacOS() ? "⌃" : "Ctrl",
        "OemPlus" or "Add" => "+",
        "OemMinus" or "Subtract" => "−",
        "OemComma" => ",",
        "OemPeriod" => ".",
        "OemOpenBrackets" => "[",
        "OemCloseBrackets" => "]",
        "Up" => "↑",
        "Down" => "↓",
        "PageDown" => "Page Down",
        "PageUp" => "Page Up",
        "Back" => "Backspace",
        "Escape" => "Esc",
        _ when key.Length == 2 && key[0] == 'D' && char.IsDigit(key[1]) => key[1..],
        _ => key,
    };

    private static void Watch(Control control)
    {
        control.AttachedToVisualTree -= OnAttached;
        control.AttachedToVisualTree += OnAttached;
        if (control.IsAttachedToVisualTree()) Build(control);
    }

    private static void OnAttached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (sender is Control control) Build(control);
    }

    /// <summary>Builds the hint now (all properties of the button are set once it is in the visual tree).</summary>
    internal static void Build(Control control)
    {
        if (!GetEnabled(control) && GetKeys(control) is null) return;
        var description = control.GetValue(DescriptionProperty);
        if (description is null && ToolTip.GetTip(control) is string tip)
        {
            description = tip;
            control.SetValue(DescriptionProperty, tip);
        }
        var title = Label(control) ?? description;
        if (description == title) description = null;
        var keys = GetKeys(control);
        if (title is null && keys is null) return;

        var panel = new StackPanel { Spacing = 4, MaxWidth = 320 };
        if (title is not null)
            panel.Children.Add(new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap });
        if (description is not null)
            panel.Children.Add(new TextBlock { Text = description, TextWrapping = TextWrapping.Wrap, Opacity = 0.85 });
        if (!string.IsNullOrWhiteSpace(keys))
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Margin = new Thickness(0, 2, 0, 0) };
            row.Children.Add(new TextBlock { Text = Strings.ShortcutLabel, Opacity = 0.75, VerticalAlignment = VerticalAlignment.Center });
            // Several gestures for one command are written "Ctrl+OemPlus|Ctrl+Add" and shown as "Ctrl + + or …"; only the first.
            foreach (var cap in KeyCaps(keys.Split('|')[0]))
                row.Children.Add(new Border
                {
                    Classes = { "keycap" },
                    Padding = new Thickness(6, 1),
                    CornerRadius = new CornerRadius(4),
                    BorderThickness = new Thickness(1),
                    BorderBrush = new SolidColorBrush(Color.FromArgb(0x55, 0x80, 0x80, 0x80)),
                    Background = new SolidColorBrush(Color.FromArgb(0x22, 0x80, 0x80, 0x80)),
                    Child = new TextBlock { Text = cap, FontWeight = FontWeight.SemiBold, FontSize = 11.5 },
                });
            panel.Children.Add(row);
        }
        ToolTip.SetTip(control, panel);
        ToolTip.SetShowOnDisabled(control, true);
    }

    /// <summary>The label of the button: the text of its <see cref="IconLabel"/>, or its text content.</summary>
    private static string? Label(Control control) => control switch
    {
        ContentControl { Content: IconLabel { Text: { Length: > 0 } text } } => text,
        ContentControl { Content: string { Length: > 0 } text } => text,
        _ => control.GetVisualDescendants().OfType<IconLabel>().FirstOrDefault()?.Text is { Length: > 0 } inner ? inner : null,
    };

    /// <summary>The text of the hint, for tests: title, description and keys on separate lines.</summary>
    internal static string? Text(Control control) => ToolTip.GetTip(control) switch
    {
        string text => text,
        Panel panel => string.Join("\n", panel.Children.Select(child => child switch
        {
            TextBlock block => block.Text,
            Panel row => string.Join(" ", row.Children.Select(c => c is Border { Child: TextBlock cap } ? cap.Text : (c as TextBlock)?.Text)),
            _ => null,
        })),
        _ => null,
    };
}
