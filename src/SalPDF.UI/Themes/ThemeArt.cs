// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace SalPDF.UI.Themes;

/// <summary>The picture behind the welcome on the start page, drawn in white over the theme's colours: another one for each theme.</summary>
public sealed class ThemeArt : Control
{
    public static readonly StyledProperty<ThemeArtwork> ArtworkProperty = AvaloniaProperty.Register<ThemeArt, ThemeArtwork>(nameof(Artwork));

    static ThemeArt()
    {
        AffectsRender<ThemeArt>(ArtworkProperty);
        IsHitTestVisibleProperty.OverrideDefaultValue<ThemeArt>(false);
        ClipToBoundsProperty.OverrideDefaultValue<ThemeArt>(true);
    }

    public ThemeArtwork Artwork { get => GetValue(ArtworkProperty); set => SetValue(ArtworkProperty, value); }

    private static ImmutableSolidColorBrush White(double opacity) => new(Colors.White, opacity);

    public override void Render(DrawingContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var (w, h) = (Bounds.Width, Bounds.Height);
        if (w < 1 || h < 1) return;
        switch (Artwork)
        {
            case ThemeArtwork.Pages:
                for (var i = 0; i < 3; i++)
                    using (context.PushTransform(Matrix.CreateRotation(0.16 + 0.16 * i) * Matrix.CreateTranslation(w - 92 + 26 * i, h - 112 + 8 * i)))
                    {
                        context.DrawRectangle(White(0.09), null, new RoundedRect(new Rect(0, 0, 96, 128), 8));
                        for (var line = 0; line < 5; line++) context.DrawRectangle(White(0.1), null, new RoundedRect(new Rect(14, 22 + 16 * line, line == 4 ? 40 : 68, 5), 2.5));
                    }
                break;
            case ThemeArtwork.Waves:
                for (var i = 0; i < 3; i++) context.DrawGeometry(White(0.09), null, Wave(w, h, h * (0.56 + 0.15 * i), 13 - 2 * i, w / 2.2, i * 1.9));
                context.DrawEllipse(White(0.12), null, new Point(w - 46, 40), 7, 7);
                context.DrawEllipse(White(0.09), null, new Point(w - 70, 58), 4, 4);
                break;
            case ThemeArtwork.Hills:
                context.DrawGeometry(White(0.08), null, Wave(w, h, h * 0.62, 20, w * 0.9, 0.6));
                context.DrawGeometry(White(0.1), null, Wave(w, h, h * 0.8, 14, w * 0.7, 2.6));
                foreach (var (x, y, size) in new[] { (w - 42, h * 0.66, 34d), (w - 78, h * 0.72, 26d), (w - 112, h * 0.7, 20d) })
                    for (var tier = 0; tier < 3; tier++)
                        context.DrawGeometry(White(0.13), null, Triangle(x, y - size * (0.45 * tier + 0.5), size * (1 - 0.22 * tier), size * 0.75));
                break;
            case ThemeArtwork.Sun:
                var sun = new Point(w - 66, h * 0.5);
                foreach (var radius in new[] { 88d, 64, 42 }) context.DrawEllipse(White(0.09), null, sun, radius, radius);
                context.DrawGeometry(White(0.1), null, Wave(w, h, h * 0.84, 7, w / 1.6, 1));
                break;
            case ThemeArtwork.Bubbles:
                foreach (var (x, y, radius, opacity) in new[] { (w - 40, h - 26, 52d, 0.1), (w - 116, h - 40, 26d, 0.12), (w - 92, 34, 18d, 0.1), (w - 30, 40, 11d, 0.16), (w - 160, h - 12, 14d, 0.1) })
                    context.DrawEllipse(White(opacity), new ImmutablePen(White(0.16), 1), new Point(x, y), radius, radius);
                break;
            case ThemeArtwork.Night:
                var random = 7;
                for (var i = 0; i < 46; i++)
                {
                    random = (random * 1103 + 12289) % 65536;
                    var (x, y) = (random % 997 / 997d * w, random / 997 % 61 / 61d * h);
                    context.DrawEllipse(White(0.18 + 0.1 * (i % 5)), null, new Point(x, y), i % 7 == 0 ? 1.7 : 1, i % 7 == 0 ? 1.7 : 1);
                }
                context.DrawGeometry(new ImmutableSolidColorBrush(Color.Parse("#FFF3C4"), 0.9), null, new CombinedGeometry(GeometryCombineMode.Exclude,
                    new EllipseGeometry(new Rect(w - 78, 22, 44, 44)), new EllipseGeometry(new Rect(w - 64, 14, 44, 44))));
                break;
            case ThemeArtwork.Grid:
                var line1 = new ImmutablePen(White(0.07), 1);
                for (var x = 0.5; x < w; x += 22) context.DrawLine(line1, new Point(x, 0), new Point(x, h));
                for (var y = 0.5; y < h; y += 22) context.DrawLine(line1, new Point(0, y), new Point(w, y));
                foreach (var (column, row, opacity) in new[] { (2, 1, 0.16), (3, 2, 0.1), (1, 3, 0.12), (4, 4, 0.08), (2, 5, 0.1) })
                    context.FillRectangle(White(opacity), new Rect(Math.Floor(w / 22) * 22 - column * 22 + 0.5, row * 22 + 0.5, 22, 22));
                break;
        }
    }

    /// <summary>Everything below a wavy line.</summary>
    private static StreamGeometry Wave(double w, double h, double y, double height, double length, double phase)
    {
        var geometry = new StreamGeometry();
        using var draw = geometry.Open();
        draw.BeginFigure(new Point(0, h), true);
        for (var x = 0d; x <= w + 6; x += 6) draw.LineTo(new Point(x, y + height * Math.Sin(x / length * 2 * Math.PI + phase)));
        draw.LineTo(new Point(w + 6, h));
        draw.EndFigure(true);
        return geometry;
    }

    private static StreamGeometry Triangle(double x, double bottom, double width, double height)
    {
        var geometry = new StreamGeometry();
        using var draw = geometry.Open();
        draw.BeginFigure(new Point(x - width / 2, bottom), true);
        draw.LineTo(new Point(x, bottom - height));
        draw.LineTo(new Point(x + width / 2, bottom));
        draw.EndFigure(true);
        return geometry;
    }
}

/// <summary>A theme as a tiny SalPDF window, in the list to choose from.</summary>
public sealed class ThemeSwatch : Control
{
    public static readonly StyledProperty<AppTheme?> ThemeChoiceProperty = AvaloniaProperty.Register<ThemeSwatch, AppTheme?>(nameof(ThemeChoice));

    static ThemeSwatch() => AffectsRender<ThemeSwatch>(ThemeChoiceProperty);

    public AppTheme? ThemeChoice { get => GetValue(ThemeChoiceProperty); set => SetValue(ThemeChoiceProperty, value); }

    public override void Render(DrawingContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (ThemeChoice is not { } theme || Bounds.Width < 8 || Bounds.Height < 8) return;
        static ImmutableSolidColorBrush B(Color color) => new(color);
        var (w, h) = (Bounds.Width, Bounds.Height);
        var corner = Math.Min(theme.Corner * 0.6, 7);
        var frame = new RoundedRect(new Rect(0.5, 0.5, w - 1, h - 1), corner);
        using (context.PushClip(frame))
        {
            context.FillRectangle(B(theme.Background), new Rect(0, 0, w, h));
            context.FillRectangle(B(theme.TopRow), new Rect(0, 0, w, h * 0.16));
            context.FillRectangle(B(theme.Chrome), new Rect(0, h * 0.16, w, h * 0.2));
            for (var i = 0; i < 5; i++)
                context.DrawRectangle(B(i == 0 ? theme.Accent : theme.MutedText), null, new RoundedRect(new Rect(w * (0.07 + 0.13 * i), h * 0.21, h * 0.1, h * 0.1), Math.Min(corner, h * 0.05)));
            var hero = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                GradientStops = { new GradientStop(theme.HeroFrom, 0), new GradientStop(theme.HeroTo, 1) },
            };
            context.DrawRectangle(hero, null, new RoundedRect(new Rect(w * 0.07, h * 0.45, w * 0.38, h * 0.45), corner * 0.7));
            context.DrawRectangle(B(theme.Surface), new ImmutablePen(B(theme.Hairline)), new RoundedRect(new Rect(w * 0.5, h * 0.45, w * 0.43, h * 0.45), corner * 0.7));
            for (var i = 0; i < 3; i++)
                context.DrawRectangle(B(i == 0 ? theme.Text : theme.MutedText), null, new RoundedRect(new Rect(w * 0.55, h * (0.54 + 0.11 * i), w * (0.3 - 0.07 * i), h * 0.045), 1));
            if (theme.Variant is null)
            {
                // Follows the operating system: half light, half dark.
                var dark = new StreamGeometry();
                using (var draw = dark.Open())
                {
                    draw.BeginFigure(new Point(w, 0), true);
                    draw.LineTo(new Point(w, h));
                    draw.LineTo(new Point(w * 0.28, h));
                    draw.EndFigure(true);
                }
                context.DrawGeometry(new ImmutableSolidColorBrush(Color.Parse("#1B1B1D"), 0.72), null, dark);
            }
        }
        context.DrawRectangle(null, new ImmutablePen(new ImmutableSolidColorBrush(theme.MutedText, 0.45)), frame);
    }
}
