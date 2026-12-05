// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Path = Avalonia.Controls.Shapes.Path;

namespace SalPDF.UI.Views;

/// <summary>
/// The content of a toolbar button: an <see cref="Icons"/> line drawing in the text colour, with an optional label
/// under it (<see cref="Orientation.Vertical"/>, the ribbon) or beside it.
/// </summary>
public sealed class IconLabel : StackPanel
{
    public static readonly StyledProperty<Geometry?> IconProperty = AvaloniaProperty.Register<IconLabel, Geometry?>(nameof(Icon));
    public static readonly StyledProperty<string?> TextProperty = AvaloniaProperty.Register<IconLabel, string?>(nameof(Text));
    public static readonly StyledProperty<double> IconSizeProperty = AvaloniaProperty.Register<IconLabel, double>(nameof(IconSize), 22);
    public static readonly StyledProperty<IBrush?> IconBrushProperty = AvaloniaProperty.Register<IconLabel, IBrush?>(nameof(IconBrush));

    private readonly Path _icon = new() { StrokeThickness = 1.6, StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round };
    // The geometry is on a 24-unit grid: a 24 × 24 canvas scaled as a whole keeps every icon's weight the same.
    private readonly Viewbox _frame = new() { Stretch = Stretch.Uniform };
    private readonly TextBlock _label = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Center };

    public IconLabel()
    {
        Spacing = 3;
        HorizontalAlignment = HorizontalAlignment.Center;
        _frame.HorizontalAlignment = HorizontalAlignment.Center;
        _frame.VerticalAlignment = VerticalAlignment.Center;
        _frame.Child = new Canvas { Width = 24, Height = 24, Children = { _icon } };
        Children.Add(_frame);
        Children.Add(_label);
        UpdateIcon();
        _label.IsVisible = false;
    }

    public Geometry? Icon { get => GetValue(IconProperty); set => SetValue(IconProperty, value); }
    public string? Text { get => GetValue(TextProperty); set => SetValue(TextProperty, value); }
    public double IconSize { get => GetValue(IconSizeProperty); set => SetValue(IconSizeProperty, value); }

    /// <summary>A colour of its own for the icon (file types); otherwise the text colour.</summary>
    public IBrush? IconBrush { get => GetValue(IconBrushProperty); set => SetValue(IconBrushProperty, value); }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IconProperty || change.Property == IconSizeProperty || change.Property == IconBrushProperty ||
            change.Property == TextElement.ForegroundProperty)
            UpdateIcon();
        else if (change.Property == TextProperty)
        {
            _label.Text = Text;
            _label.IsVisible = !string.IsNullOrEmpty(Text);
        }
        else if (change.Property == OrientationProperty)
            Spacing = Orientation == Orientation.Vertical ? 3 : 6;
    }

    private void UpdateIcon()
    {
        _icon.Data = Icon;
        _frame.Width = _frame.Height = IconSize;
        _icon.Stroke = IconBrush ?? GetValue(TextElement.ForegroundProperty);
        _frame.IsVisible = Icon is not null;
    }
}
