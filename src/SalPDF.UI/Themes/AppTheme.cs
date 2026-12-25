// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Styling;
using SalPDF.UI.Resources;

namespace SalPDF.UI.Themes;

/// <summary>How the plate behind an icon that stands out looks.</summary>
public enum IconPlate
{
    /// <summary>A pale wash of the icon's colour.</summary>
    Soft,

    /// <summary>Full colour, the icon light on it.</summary>
    Solid,

    /// <summary>Full colour running into a lighter one.</summary>
    Gradient,

    /// <summary>Only an outline.</summary>
    Outline,
}

/// <summary>How a theme draws every icon: the same shapes, another hand.</summary>
/// <param name="Stroke">Line width on the 24-unit grid.</param>
/// <param name="Round">Round or square line ends and corners.</param>
/// <param name="Fill">How strongly closed shapes are filled with the theme's colour (0: line drawing only).</param>
/// <param name="Plate">The plate of the icons that stand out.</param>
/// <param name="PlateCorner">Corner of that plate as a share of its size (0.5: a circle).</param>
public sealed record IconLook(double Stroke, bool Round, double Fill, IconPlate Plate, double PlateCorner)
{
    public static IconLook Standard { get; } = new(1.6, true, 0, IconPlate.Soft, 0.28);
}

/// <summary>What is drawn behind the welcome on the start page.</summary>
public enum ThemeArtwork { Pages, Waves, Hills, Sun, Bubbles, Night, Grid }

/// <summary>
/// A look of the whole application: colours, corners, the drawing of the icons and the start page. The pages of documents
/// are never coloured by it. Chosen beside the language and kept until another one is chosen.
/// </summary>
public sealed class AppTheme
{
    private AppTheme(string id, Func<string> name, IconLook icons, ThemeArtwork artwork)
    {
        Id = id;
        _name = name;
        Icons = icons;
        Artwork = artwork;
    }

    private readonly Func<string> _name;

    /// <summary>As saved in the settings.</summary>
    public string Id { get; }

    public string Name => _name();

    public IconLook Icons { get; }

    public ThemeArtwork Artwork { get; }

    /// <summary><c>null</c>: light or dark as the operating system.</summary>
    public ThemeVariant? Variant { get; private init; }

    /// <summary>Behind white text; its text form on surfaces is <see cref="AccentText"/>.</summary>
    public Color Accent { get; private init; } = Color.Parse("#D32F2F");
    public Color AccentText { get; private init; } = Color.Parse("#C62828");
    public Color HeroFrom { get; private init; } = Color.Parse("#D83A36");
    public Color HeroTo { get; private init; } = Color.Parse("#A31515");
    public Color TopRow { get; private init; } = Colors.White;
    public Color Chrome { get; private init; } = Colors.White;
    public Color Surface { get; private init; } = Colors.White;
    public Color Subtle { get; private init; } = Color.Parse("#F7F8FA");
    public Color Background { get; private init; } = Color.Parse("#F4F5F7");
    public Color Viewer { get; private init; } = Color.Parse("#E4E6EA");
    public Color Hairline { get; private init; } = Color.Parse("#E1E3E8");
    public Color Text { get; private init; } = Color.Parse("#1A1A1A");
    public Color MutedText { get; private init; } = Color.Parse("#5F6670");

    /// <summary>Corner of buttons and boxes; panels and cards are rounder.</summary>
    public double Corner { get; private init; } = 6;

    /// <summary>Whether the colours above are used at all, or the ones of Assets/Brand.axaml.</summary>
    internal bool HasOwnColors { get; private init; } = true;

    public bool IsDark => Variant == ThemeVariant.Dark;

    private static Color C(string hex) => Color.Parse(hex);

    public static AppTheme Default { get; } = new("salpdf", () => Strings.AppThemeSalPdf, IconLook.Standard, ThemeArtwork.Pages) { HasOwnColors = false };

    /// <summary>The first is the one SalPDF starts with.</summary>
    public static IReadOnlyList<AppTheme> All { get; } =
    [
        Default,
        new("salpdf-dark", () => Strings.AppThemeSalPdfDark, IconLook.Standard, ThemeArtwork.Pages)
        {
            HasOwnColors = false, Variant = ThemeVariant.Dark, Accent = C("#D32F2F"), AccentText = C("#EF9A9A"), TopRow = C("#232326"), Chrome = C("#232326"),
            Surface = C("#2A2A2E"), Subtle = C("#202023"), Background = C("#1B1B1D"), Viewer = C("#2B2B2E"), Hairline = C("#3A3A3F"),
            Text = Colors.White, MutedText = C("#A0A4AB"),
        },
        new("ocean", () => Strings.AppThemeOcean, new IconLook(1.6, true, 0.22, IconPlate.Gradient, 0.32), ThemeArtwork.Waves)
        {
            Variant = ThemeVariant.Light, Accent = C("#0B68C4"), AccentText = C("#0A5CAD"), HeroFrom = C("#0B68C4"), HeroTo = C("#0A7F96"),
            TopRow = C("#DDEBFA"), Chrome = C("#F7FBFF"), Subtle = C("#F1F7FD"), Background = C("#EAF2FB"), Viewer = C("#D6E2EF"), Hairline = C("#CFDEEE"),
            Text = C("#10233A"), MutedText = C("#4B6075"), Corner = 10,
        },
        new("forest", () => Strings.AppThemeForest, new IconLook(2.1, true, 0, IconPlate.Solid, 0.24), ThemeArtwork.Hills)
        {
            Variant = ThemeVariant.Light, Accent = C("#1F7A4D"), AccentText = C("#1A6B43"), HeroFrom = C("#1F7A4D"), HeroTo = C("#4B7A1C"),
            TopRow = C("#DDEBDD"), Chrome = C("#FAFCF8"), Subtle = C("#F3F7F0"), Background = C("#EDF3EA"), Viewer = C("#DAE3D7"), Hairline = C("#D3DFCF"),
            Text = C("#16281D"), MutedText = C("#52665A"), Corner = 8,
        },
        new("sunset", () => Strings.AppThemeSunset, new IconLook(1.7, true, 0.26, IconPlate.Gradient, 0.5), ThemeArtwork.Sun)
        {
            Variant = ThemeVariant.Light, Accent = C("#C2410C"), AccentText = C("#B23A0A"), HeroFrom = C("#C2410C"), HeroTo = C("#B02A5B"),
            TopRow = C("#FFE6D1"), Chrome = C("#FFFBF6"), Surface = C("#FFFEFC"), Subtle = C("#FFF6EC"), Background = C("#FFF1E3"), Viewer = C("#EFE0D0"),
            Hairline = C("#F0DAC4"), Text = C("#3A2115"), MutedText = C("#785E4E"), Corner = 14,
        },
        new("lavender", () => Strings.AppThemeLavender, new IconLook(1.4, true, 0.2, IconPlate.Soft, 0.5), ThemeArtwork.Bubbles)
        {
            Variant = ThemeVariant.Light, Accent = C("#6941C6"), AccentText = C("#5B35B5"), HeroFrom = C("#6941C6"), HeroTo = C("#A8449B"),
            TopRow = C("#E9E1FB"), Chrome = C("#FCFAFF"), Subtle = C("#F7F3FE"), Background = C("#F2ECFD"), Viewer = C("#E1DAEE"), Hairline = C("#DED3F2"),
            Text = C("#261A3F"), MutedText = C("#635878"), Corner = 14,
        },
        new("midnight", () => Strings.AppThemeMidnight, new IconLook(1.5, true, 0.24, IconPlate.Gradient, 0.3), ThemeArtwork.Night)
        {
            Variant = ThemeVariant.Dark, Accent = C("#2F6BE0"), AccentText = C("#8FBAFF"), HeroFrom = C("#1B3A8A"), HeroTo = C("#0E1C46"),
            TopRow = C("#0D1526"), Chrome = C("#121C31"), Surface = C("#18243C"), Subtle = C("#131E34"), Background = C("#0A1120"), Viewer = C("#1D2942"),
            Hairline = C("#2A3A5A"), Text = C("#EAF1FF"), MutedText = C("#9FB0CE"), Corner = 10,
        },
        new("graphite", () => Strings.AppThemeGraphite, new IconLook(1.9, false, 0, IconPlate.Outline, 0.06), ThemeArtwork.Grid)
        {
            Variant = ThemeVariant.Dark, Accent = C("#C2255C"), AccentText = C("#FF8FB8"), HeroFrom = C("#2B2F36"), HeroTo = C("#5C1836"),
            TopRow = C("#15171A"), Chrome = C("#1C1F23"), Surface = C("#24282D"), Subtle = C("#1E2126"), Background = C("#121417"), Viewer = C("#2A2E34"),
            Hairline = C("#3A4048"), Text = C("#F1F3F5"), MutedText = C("#A6AEB8"), Corner = 2,
        },
    ];

    public static AppTheme Find(string? id) => All.FirstOrDefault(theme => theme.Id == id) ?? Default;

    /// <summary>The theme shown now.</summary>
    public static AppTheme Current { get; private set; } = Default;

    /// <summary>Shows <paramref name="theme"/> in every window at once.</summary>
    public static void Apply(Application application, AppTheme theme)
    {
        ArgumentNullException.ThrowIfNull(application);
        ArgumentNullException.ThrowIfNull(theme);
        foreach (var key in s_applied) application.Resources.Remove(key);
        s_applied.Clear();
        Current = theme;
        application.RequestedThemeVariant = theme.Variant ?? ThemeVariant.Default;
        void Set(string key, object value)
        {
            application.Resources[key] = value;
            s_applied.Add(key);
        }
        Set(IconLookKey, theme.Icons);
        Set(ArtworkKey, theme.Artwork);
        if (!theme.HasOwnColors) return;

        void Paint(string key, Color color) => Set(key, new ImmutableSolidColorBrush(color));
        var dark = theme.IsDark;
        Paint("BrandBrush", theme.Accent);
        Paint("BrandHoverBrush", Mix(theme.Accent, Colors.White, 0.14));
        Paint("BrandPressedBrush", Mix(theme.Accent, Colors.Black, 0.18));
        Paint("BrandSoftBrush", new Color((byte)(dark ? 0x52 : 0x26), theme.Accent.R, theme.Accent.G, theme.Accent.B));
        Paint("AccentTextBrush", theme.AccentText);
        Paint("TopRowBrush", theme.TopRow);
        Paint("ChromeBrush", theme.Chrome);
        Paint("SurfaceBrush", theme.Surface);
        Paint("SubtleBrush", theme.Subtle);
        Paint("AppBackgroundBrush", theme.Background);
        Paint("ViewerBackgroundBrush", theme.Viewer);
        Paint("CodeBackgroundBrush", Mix(theme.Surface, theme.Text, 0.07));
        Paint("HairlineBrush", theme.Hairline);
        Paint("MutedTextBrush", theme.MutedText);
        Set("HeroBrush", new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
            GradientStops = { new GradientStop(theme.HeroFrom, 0), new GradientStop(theme.HeroTo, 1) },
        }.ToImmutable());
        Set("ButtonCorner", new CornerRadius(theme.Corner));
        Set("PanelCorner", new CornerRadius(theme.Corner * 1.3));
        Set("CardCorner", new CornerRadius(theme.Corner * 1.8));
        // Fluent's own: the check marks (a round one would look like a choice of one), menus and lists.
        Set("ControlCornerRadius", new CornerRadius(Math.Min(theme.Corner, 5)));
        Set("OverlayCornerRadius", new CornerRadius(Math.Min(theme.Corner * 1.3, 12)));
        Set("SystemAccentColor", theme.Accent);
        for (var step = 1; step <= 3; step++)
        {
            Set($"SystemAccentColorLight{step}", Mix(theme.Accent, Colors.White, 0.15 * step));
            Set($"SystemAccentColorDark{step}", Mix(theme.Accent, Colors.Black, 0.15 * step));
        }
        Set("SystemRegionColor", theme.Background);
        Set("SystemAltHighColor", theme.Surface);
        Set("SystemBaseHighColor", theme.Text);
        Set("SystemChromeLowColor", theme.Subtle);
        Set("SystemChromeMediumLowColor", theme.Surface);
        Set("SystemChromeMediumColor", theme.Chrome);
        // These Fluent has already made of its own colours.
        foreach (var key in (string[])["FlyoutPresenterBackground", "MenuFlyoutPresenterBackground", "ComboBoxDropDownBackground",
                     "ToolTipBackground", "AutoCompleteBoxDropDownBackground", "SystemControlBackgroundChromeMediumLowBrush"])
            Paint(key, theme.Surface);
    }

    internal const string IconLookKey = "IconLook";
    internal const string ArtworkKey = "ThemeArtwork";

    private static readonly List<string> s_applied = [];

    internal static Color Mix(Color a, Color b, double share)
    {
        byte Part(byte x, byte y) => (byte)Math.Round(x + (y - x) * share);
        return new Color(a.A, Part(a.R, b.R), Part(a.G, b.G), Part(a.B, b.B));
    }
}
