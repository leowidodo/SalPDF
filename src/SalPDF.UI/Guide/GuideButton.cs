// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using SalPDF.UI.Resources;
using SalPDF.UI.Views;

namespace SalPDF.UI.Guide;

/// <summary>The small "?" at a function: opens the guide that explains it. Not shown without a guide.</summary>
public sealed class GuideButton : Button
{
    public static readonly StyledProperty<string?> GuideProperty = AvaloniaProperty.Register<GuideButton, string?>(nameof(Guide));

    public GuideButton()
    {
        Classes.Add("small");
        Content = new IconLabel { Icon = Icons.Help, IconSize = 16 };
        Background = Brushes.Transparent;
        BorderThickness = default;
        Padding = new Thickness(6);
        IsVisible = false;
        ToolTip.SetTip(this, Strings.GuideTip);
        AutomationProperties.SetName(this, Strings.GuideTip);
    }

    /// <summary>The id of the guide.</summary>
    public string? Guide { get => GetValue(GuideProperty); set => SetValue(GuideProperty, value); }

    protected override Type StyleKeyOverride => typeof(Button);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        ArgumentNullException.ThrowIfNull(change);
        base.OnPropertyChanged(change);
        if (change.Property == GuideProperty) IsVisible = Guide is not null;
    }

    protected override void OnClick()
    {
        base.OnClick();
        Open();
    }

    internal void Open()
    {
        if (Guide is not { } id) return;
        var window = TopLevel.GetTopLevel(this) as Window;
        while (window is not (null or MainWindow)) window = window.Owner as Window;
        GuideWindow.Open(window as MainWindow, id);
    }
}
