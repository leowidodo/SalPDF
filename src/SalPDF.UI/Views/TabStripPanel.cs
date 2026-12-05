// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using Avalonia;
using Avalonia.Controls;

namespace SalPDF.UI.Views;

/// <summary>
/// Document tabs in one row that always fits the window, like a browser: every tab gets the same width, at most
/// <see cref="MaximumTabWidth"/>, and they narrow together as more documents open (the names end in "…"). Never wraps
/// to a second row and never needs a scroll bar; only below <see cref="MinimumTabWidth"/> each do the last ones run off.
/// </summary>
public sealed class TabStripPanel : Panel
{
    public static readonly StyledProperty<double> MaximumTabWidthProperty =
        AvaloniaProperty.Register<TabStripPanel, double>(nameof(MaximumTabWidth), 240);

    public static readonly StyledProperty<double> MinimumTabWidthProperty =
        AvaloniaProperty.Register<TabStripPanel, double>(nameof(MinimumTabWidth), 72);

    static TabStripPanel() => AffectsMeasure<TabStripPanel>(MaximumTabWidthProperty, MinimumTabWidthProperty);

    public double MaximumTabWidth { get => GetValue(MaximumTabWidthProperty); set => SetValue(MaximumTabWidthProperty, value); }

    public double MinimumTabWidth { get => GetValue(MinimumTabWidthProperty); set => SetValue(MinimumTabWidthProperty, value); }

    /// <summary>The width each of <paramref name="count"/> tabs gets in <paramref name="available"/> DIPs.</summary>
    public static double TabWidth(double available, int count, double minimum, double maximum) =>
        count == 0 ? 0 : Math.Max(minimum, Math.Min(maximum, double.IsInfinity(available) ? maximum : Math.Floor(available / count)));

    protected override Size MeasureOverride(Size availableSize)
    {
        var visible = Children.Where(c => c.IsVisible).ToList();
        var width = TabWidth(availableSize.Width, visible.Count, MinimumTabWidth, MaximumTabWidth);
        var height = 0.0;
        foreach (var child in visible)
        {
            child.Measure(new Size(width, availableSize.Height));
            height = Math.Max(height, child.DesiredSize.Height);
        }
        return new Size(double.IsInfinity(availableSize.Width) ? width * visible.Count : Math.Min(availableSize.Width, width * visible.Count), height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var visible = Children.Where(c => c.IsVisible).ToList();
        var width = TabWidth(finalSize.Width, visible.Count, MinimumTabWidth, MaximumTabWidth);
        var x = 0.0;
        foreach (var child in visible)
        {
            child.Arrange(new Rect(x, 0, width, finalSize.Height));
            x += width;
        }
        return finalSize;
    }
}
