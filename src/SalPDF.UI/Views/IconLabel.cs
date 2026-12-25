// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Media.TextFormatting;
using SalPDF.UI.Themes;
using Path = Avalonia.Controls.Shapes.Path;

namespace SalPDF.UI.Views;

/// <summary>
/// The content of a toolbar button: an <see cref="Icons"/> line drawing in the text colour, with an optional label
/// under it (<see cref="Orientation.Vertical"/>, the ribbon) or beside it. The theme says how it is drawn (<see cref="IconLook"/>).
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

    public static readonly StyledProperty<double> IconAreaProperty = AvaloniaProperty.Register<IconLabel, double>(nameof(IconArea));
    public static readonly StyledProperty<bool> PlateProperty = AvaloniaProperty.Register<IconLabel, bool>(nameof(Plate));
    internal static readonly StyledProperty<object?> LookProperty = AvaloniaProperty.Register<IconLabel, object?>("Look");
    internal static readonly StyledProperty<object?> AccentProperty = AvaloniaProperty.Register<IconLabel, object?>("Accent");
    internal static readonly StyledProperty<object?> AccentLineProperty = AvaloniaProperty.Register<IconLabel, object?>("AccentLine");

    private readonly Path _body = new() { IsVisible = false };
    private readonly Path _icon = new();
    // The geometry is on a 24-unit grid: a 24 × 24 canvas scaled as a whole keeps every icon's weight the same.
    private readonly Viewbox _frame = new() { Stretch = Stretch.Uniform };
    private readonly Border _plate = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _label = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Center };

    public IconLabel()
    {
        Spacing = 3;
        HorizontalAlignment = HorizontalAlignment.Center;
        _frame.HorizontalAlignment = HorizontalAlignment.Center;
        _frame.VerticalAlignment = VerticalAlignment.Center;
        _frame.Child = new Canvas { Width = 24, Height = 24, Children = { _body, _icon } };
        _plate.Child = _frame;
        Children.Add(_plate);
        Children.Add(_label);
        this.Bind(LookProperty, this.GetResourceObservable(AppTheme.IconLookKey));
        this.Bind(AccentProperty, this.GetResourceObservable("BrandBrush"));
        this.Bind(AccentLineProperty, this.GetResourceObservable("AccentTextBrush"));
        UpdateIcon();
        _label.IsVisible = false;
    }

    public Geometry? Icon { get => GetValue(IconProperty); set => SetValue(IconProperty, value); }
    public string? Text { get => GetValue(TextProperty); set => SetValue(TextProperty, value); }
    public double IconSize { get => GetValue(IconSizeProperty); set => SetValue(IconSizeProperty, value); }

    /// <summary>A colour of its own for the icon (file types); otherwise the text colour.</summary>
    public IBrush? IconBrush { get => GetValue(IconBrushProperty); set => SetValue(IconBrushProperty, value); }

    /// <summary>Puts the icon on a plate of its colour: the commands most people look for.</summary>
    public bool Plate { get => GetValue(PlateProperty); set => SetValue(PlateProperty, value); }

    /// <summary>The least height the icon takes, so icons with and without a plate stand in one line.</summary>
    public double IconArea { get => GetValue(IconAreaProperty); set => SetValue(IconAreaProperty, value); }

    /// <summary>Whether the label shows (a narrow window shows only the icon; the tooltip still names it).</summary>
    public bool ShowText { get => GetValue(ShowTextProperty); set => SetValue(ShowTextProperty, value); }

    /// <summary>The widest the label may be: a longer one wraps onto a second line (languages with long words, the
    /// ribbon), and what does not fit on two lines ends in an ellipsis.</summary>
    public double LabelMaxWidth { get => GetValue(LabelMaxWidthProperty); set => SetValue(LabelMaxWidthProperty, value); }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IconProperty || change.Property == IconSizeProperty || change.Property == IconBrushProperty ||
            change.Property == TextElement.ForegroundProperty || change.Property == PlateProperty || change.Property == IconAreaProperty || change.Property == LookProperty || change.Property == AccentProperty || change.Property == AccentLineProperty)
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
        var look = GetValue(LookProperty) as IconLook ?? IconLook.Standard;
        // The accent carries a white icon; drawn as a line it takes the shade that is meant for text (lighter in dark themes).
        var filled = Plate && look.Plate is (IconPlate.Solid or IconPlate.Gradient);
        var accent = GetValue(filled ? AccentProperty : AccentLineProperty) as IBrush;
        var own = IconBrush ?? (Plate ? accent : null);
        var stroke = own ?? GetValue(TextElement.ForegroundProperty);
        _icon.Data = Icon;
        _icon.StrokeThickness = look.Stroke;
        _icon.StrokeLineCap = look.Round ? PenLineCap.Round : PenLineCap.Flat;
        _icon.StrokeJoin = look.Round ? PenLineJoin.Round : PenLineJoin.Miter;
        _frame.Width = _frame.Height = IconSize;
        _plate.IsVisible = Icon is not null;
        if (Plate)
        {
            var side = IconSize + 10;
            _plate.Width = _plate.Height = side;
            _plate.CornerRadius = new CornerRadius(side * look.PlateCorner);
            var color = (own as ISolidColorBrush)?.Color ?? Colors.Gray;
            // Pale colours (dark themes) carry a dark icon, strong ones a white one.
            if (filled) stroke = Luminance(color) > 0.36 ? Brushes.Black : Brushes.White;
            _plate.Background = look.Plate switch
            {
                IconPlate.Solid => new ImmutableSolidColorBrush(color),
                IconPlate.Gradient => new LinearGradientBrush
                {
                    StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                    EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                    GradientStops = { new GradientStop(AppTheme.Mix(color, Colors.White, 0.16), 0), new GradientStop(AppTheme.Mix(color, Colors.Black, 0.12), 1) },
                }.ToImmutable(),
                IconPlate.Outline => null,
                _ => new ImmutableSolidColorBrush(color, 0.15),
            };
            _plate.BorderBrush = look.Plate == IconPlate.Outline ? own : null;
            _plate.BorderThickness = new Thickness(look.Plate == IconPlate.Outline ? 1.4 : 0);
        }
        else
        {
            _plate.Width = double.NaN;
            _plate.Height = IconArea > IconSize ? IconArea : double.NaN;
            _plate.Background = _plate.BorderBrush = null;
            _plate.BorderThickness = default;
        }
        _icon.Stroke = stroke;
        var body = look.Fill > 0 ? Icons.BodyOf(Icon) : null;
        _body.IsVisible = body is not null;
        _body.Data = body;
        // On a filled plate the shapes are the colour of the line; elsewhere of the theme, unless the icon has its own.
        _body.Fill = Plate ? stroke : IconBrush ?? accent;
        _body.Opacity = look.Fill;
    }

    private static double Luminance(Color color)
    {
        static double Part(byte value) => value / 255d is var v && v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
        return 0.2126 * Part(color.R) + 0.7152 * Part(color.G) + 0.0722 * Part(color.B);
    }
}
