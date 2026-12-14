// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Globalization;
using System.Text;
using System.Text.Json;
using SalPDF.Engine;

namespace SalPDF.Core.Editing;

public enum PageObjectKind
{
    Text,
    Image,
    Shape,
}

/// <summary>The shapes a page can get, as in Word's Shapes menu.</summary>
public enum ShapeKind
{
    Rectangle,
    RoundedRectangle,
    Ellipse,
    Triangle,
    RightTriangle,
    Diamond,
    Pentagon,
    Hexagon,
    Octagon,
    Star,
    Line,
    Arrow,
}

/// <summary>
/// A text box, image or shape put on a page. It is saved as an annotation that keeps this description, so SalPDF can
/// select, move and change it again after the file is closed and opened; other PDF readers show (and print) how it
/// looked. Positions are points on the source page as displayed (origin top-left), like the other edits.
/// </summary>
public sealed record PageObject
{
    public const string DefaultFont = "Helvetica";

    /// <summary>Its annotation's unique name.</summary>
    public string Id { get; init; } = NewId();

    public required PageObjectKind Kind { get; init; }

    /// <summary>Where it is on the page. A line goes corner to corner of it (see <see cref="FlipX"/>); its width or
    /// height can be 0.</summary>
    public required PdfRect Bounds { get; init; }

    /// <summary>0 (invisible) to 1 (opaque); shapes and images.</summary>
    public double Opacity { get; init; } = 1;

    public ShapeKind Shape { get; init; }

    /// <summary>The outline (shapes, lines) or border (text boxes); null = none.</summary>
    public PdfColor? Stroke { get; init; }

    /// <summary>The inside (shapes) or background (text boxes); null = none.</summary>
    public PdfColor? Fill { get; init; }

    public double StrokeWidth { get; init; } = 1.5;

    /// <summary>A line goes from the top-left to the bottom-right corner of <see cref="Bounds"/>; flipped across, it
    /// starts at the right; flipped up, at the bottom. An arrow points at its end.</summary>
    public bool FlipX { get; init; }

    public bool FlipY { get; init; }

    public string Text { get; init; } = "";

    /// <summary>One of <see cref="Fonts.FontCatalog.Standard"/> or an installed family.</summary>
    public string FontFamily { get; init; } = DefaultFont;

    public double FontSize { get; init; } = 12;

    public bool Bold { get; init; }

    public bool Italic { get; init; }

    public bool Underline { get; init; }

    public bool Strikethrough { get; init; }

    public PdfColor TextColor { get; init; } = PdfColor.Black;

    public TextAlignment Alignment { get; init; }

    /// <summary>Line height as a multiple of the font size.</summary>
    public double LineSpacing { get; init; } = 1.15;

    /// <summary>The image file (PNG, JPEG, ...) of a new image; null when the image is the one the PDF already has for
    /// the object <see cref="ImageOf"/> on the same page.</summary>
#pragma warning disable CA1819 // An image file is passed on as it is.
    public byte[]? Image { get; init; }
#pragma warning restore CA1819

    public string? ImageOf { get; init; }

    public bool IsLine => Kind == PageObjectKind.Shape && Shape is ShapeKind.Line or ShapeKind.Arrow;

    /// <summary>Where a line starts and ends (see <see cref="FlipX"/>).</summary>
    public (PdfPoint Start, PdfPoint End) LineEnds()
    {
        var b = Bounds;
        double x0 = FlipX ? b.Right : b.X, x1 = FlipX ? b.X : b.Right;
        double y0 = FlipY ? b.Bottom : b.Y, y1 = FlipY ? b.Y : b.Bottom;
        return (new PdfPoint(x0, y0), new PdfPoint(x1, y1));
    }

    /// <summary>A line from <paramref name="start"/> to <paramref name="end"/>: its bounds and flips.</summary>
    public PageObject WithLineEnds(PdfPoint start, PdfPoint end) => this with
    {
        Bounds = new PdfRect(Math.Min(start.X, end.X), Math.Min(start.Y, end.Y), Math.Abs(end.X - start.X), Math.Abs(end.Y - start.Y)),
        FlipX = end.X < start.X,
        FlipY = end.Y < start.Y,
    };

    public static string NewId() => "salpdf-" + Guid.NewGuid().ToString("N");

    // --- the description kept in the annotation (JSON) --------------------------------------------------------------

    private const int Version = 1;

    /// <summary>The description an annotation keeps (JSON, without the image, which the PDF holds).</summary>
    public string Serialize()
    {
        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream))
        {
            json.WriteStartObject();
            json.WriteNumber("v", Version);
            json.WriteString("kind", Name(Kind));
            json.WriteNumber("x", Round(Bounds.X));
            json.WriteNumber("y", Round(Bounds.Y));
            json.WriteNumber("w", Round(Bounds.Width));
            json.WriteNumber("h", Round(Bounds.Height));
            if (Kind != PageObjectKind.Text) json.WriteNumber("opacity", Round(Opacity));
            if (Kind == PageObjectKind.Shape)
            {
                json.WriteString("shape", Name(Shape));
                if (FlipX) json.WriteBoolean("flipX", true);
                if (FlipY) json.WriteBoolean("flipY", true);
            }
            if (Kind != PageObjectKind.Image)
            {
                WriteColor(json, "stroke", Stroke);
                WriteColor(json, "fill", Fill);
                json.WriteNumber("strokeWidth", Round(StrokeWidth));
            }
            if (Kind == PageObjectKind.Text)
            {
                json.WriteString("text", Text);
                json.WriteString("font", FontFamily);
                json.WriteNumber("size", Round(FontSize));
                if (Bold) json.WriteBoolean("bold", true);
                if (Italic) json.WriteBoolean("italic", true);
                if (Underline) json.WriteBoolean("underline", true);
                if (Strikethrough) json.WriteBoolean("strikethrough", true);
                WriteColor(json, "color", TextColor);
                json.WriteString("align", Name(Alignment));
                json.WriteNumber("lineSpacing", Round(LineSpacing));
            }
            json.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>The object an annotation describes, or null when the description is not one this version reads.</summary>
    public static PageObject? Parse(string data)
    {
        ArgumentNullException.ThrowIfNull(data);
        try
        {
            using var document = JsonDocument.Parse(data);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || Number(root, "v", 0) is < 1 or > Version) return null;
            if (!TryParse<PageObjectKind>(String(root, "kind"), out var kind)) return null;
            var o = new PageObject
            {
                Kind = kind,
                Bounds = new PdfRect(Number(root, "x", 0), Number(root, "y", 0), Math.Max(0, Number(root, "w", 0)), Math.Max(0, Number(root, "h", 0))),
                Opacity = Math.Clamp(Number(root, "opacity", 1), 0, 1),
                Shape = TryParse<ShapeKind>(String(root, "shape"), out var shape) ? shape : ShapeKind.Rectangle,
                FlipX = Bool(root, "flipX"),
                FlipY = Bool(root, "flipY"),
                Stroke = Color(root, "stroke"),
                Fill = Color(root, "fill"),
                StrokeWidth = Math.Clamp(Number(root, "strokeWidth", 1.5), 0, 100),
                Text = String(root, "text") ?? "",
                FontFamily = String(root, "font") is { Length: > 0 } font ? font : DefaultFont,
                FontSize = Math.Clamp(Number(root, "size", 12), 1, 1000),
                Bold = Bool(root, "bold"),
                Italic = Bool(root, "italic"),
                Underline = Bool(root, "underline"),
                Strikethrough = Bool(root, "strikethrough"),
                TextColor = Color(root, "color") ?? PdfColor.Black,
                Alignment = TryParse<TextAlignment>(String(root, "align"), out var align) ? align : TextAlignment.Left,
                LineSpacing = Math.Clamp(Number(root, "lineSpacing", 1.15), 0.5, 5),
            };
            return o;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static double Round(double value) => Math.Round(value, 3);

    private static string Name<T>(T value) where T : struct, Enum
    {
        var name = value.ToString();
        return char.ToLowerInvariant(name[0]) + name[1..];
    }

    private static bool TryParse<T>(string? name, out T value) where T : struct, Enum =>
        Enum.TryParse(name, ignoreCase: true, out value) && Enum.IsDefined(value);

    private static void WriteColor(Utf8JsonWriter json, string name, PdfColor? color)
    {
        if (color is { } c) json.WriteString(name, string.Create(CultureInfo.InvariantCulture, $"#{c.R:x2}{c.G:x2}{c.B:x2}"));
        else json.WriteNull(name);
    }

    private static PdfColor? Color(JsonElement root, string name) =>
        String(root, name) is { Length: 7 } hex && hex[0] == '#' && int.TryParse(hex.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgb)
            ? new PdfColor((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb)
            : null;

    private static string? String(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static double Number(JsonElement root, string name, double fallback) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number) && double.IsFinite(number)
            ? number
            : fallback;

    private static bool Bool(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
}
