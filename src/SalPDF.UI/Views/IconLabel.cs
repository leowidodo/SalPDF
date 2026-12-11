// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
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
    public static readonly StyledProperty<bool> ShowTextProperty = AvaloniaProperty.Register<IconLabel, bool>(nameof(ShowText), true);
    public static readonly StyledProperty<double> LabelMaxWidthProperty =
        AvaloniaProperty.Register<IconLabel, double>(nameof(LabelMaxWidth), double.PositiveInfinity);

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

    /// <summary>Whether the label shows (a narrow window shows only the icon; the tooltip still names it).</summary>
    public bool ShowText { get => GetValue(ShowTextProperty); set => SetValue(ShowTextProperty, value); }

    /// <summary>The widest the label may be: a longer one wraps onto a second line (languages with long words, the
    /// ribbon), and what does not fit on two lines ends in an ellipsis.</summary>
    public double LabelMaxWidth { get => GetValue(LabelMaxWidthProperty); set => SetValue(LabelMaxWidthProperty, value); }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IconProperty || change.Property == IconSizeProperty || change.Property == IconBrushProperty ||
            change.Property == TextElement.ForegroundProperty)
            UpdateIcon();
        else if (change.Property == TextProperty || change.Property == ShowTextProperty)
        {
            _label.Text = Text;
            _label.IsVisible = ShowText && !string.IsNullOrEmpty(Text);
        }
        else if (change.Property == OrientationProperty)
            Spacing = Orientation == Orientation.Vertical ? 3 : 6;
        else if (change.Property == LabelMaxWidthProperty)
        {
            var wrap = !double.IsInfinity(LabelMaxWidth);
            _label.TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap;
            _label.MaxLines = wrap ? 2 : 0;
            _label.TextTrimming = wrap ? TextTrimming.CharacterEllipsis : TextTrimming.None;
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        // Wrap between words only: the label is never narrower than its longest word (Chinese and Japanese, written
        // without spaces, may break between any two characters).
        _label.MaxWidth = double.IsInfinity(LabelMaxWidth) || string.IsNullOrEmpty(Text)
            ? double.PositiveInfinity
            : Math.Max(LabelMaxWidth, LongestWord(Text));
        // Two lines take the same height whatever font draws them: on macOS, Japanese falls back to a font with much
        // taller lines, and two of them no longer fitted the ribbon.
        _label.LineHeight = double.IsInfinity(LabelMaxWidth) ? double.NaN : Math.Ceiling(_label.FontSize * 1.25);
        return base.MeasureOverride(availableSize);
    }

    private double LongestWord(string text)
    {
        var typeface = new Typeface(_label.FontFamily, _label.FontStyle, _label.FontWeight);
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .SelectMany(word => word.Any(IsIdeographic) ? word.Select(character => character.ToString()) : [word]);
        return words.Select(word =>
        {
            using var layout = new TextLayout(word, typeface, _label.FontSize, null);
            return Math.Ceiling(layout.WidthIncludingTrailingWhitespace) + 1;
        }).DefaultIfEmpty(0).Max();

        static bool IsIdeographic(char character) =>
            character is >= '\u3040' and <= '\u30FF' or >= '\u3400' and <= '\u9FFF' or >= '\uF900' and <= '\uFAFF';
    }

    private void UpdateIcon()
    {
        _icon.Data = Icon;
        _frame.Width = _frame.Height = IconSize;
        _icon.Stroke = IconBrush ?? GetValue(TextElement.ForegroundProperty);
        _frame.IsVisible = Icon is not null;
    }
}
