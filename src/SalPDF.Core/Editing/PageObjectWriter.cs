// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Globalization;
using System.Text;
using SalPDF.Core.Fonts;
using SalPDF.Engine;

namespace SalPDF.Core.Editing;

/// <summary>Reads the objects of a page and writes them back (see <see cref="PageObject"/>): each one an annotation
/// whose appearance SalPDF draws itself, so it looks the same in every PDF reader.</summary>
public static class PageObjectWriter
{
    /// <summary>Space between a text box's edge (or border) and its text, in points.</summary>
    public const double TextPadding = 4;

    /// <summary>The objects on a page of <paramref name="document"/>, bottom to top.</summary>
    public static IReadOnlyList<PageObject> Read(IPdfDocument document, int pageIndex)
    {
        ArgumentNullException.ThrowIfNull(document);
        var objects = new List<PageObject>();
        foreach (var stored in document.GetPageObjects(pageIndex))
        {
            if (PageObject.Parse(stored.Data) is not { } o) continue;
            // The annotation's rectangle is where the object is now (another reader may have moved it).
            var pad = Margin(o);
            var r = stored.Bounds;
            objects.Add(o with
            {
                Id = stored.Name,
                Bounds = new PdfRect(r.X + pad, r.Y + pad, Math.Max(0, r.Width - 2 * pad), Math.Max(0, r.Height - 2 * pad)),
                ImageOf = o.Kind == PageObjectKind.Image ? stored.Name : null,
            });
        }
        return objects;
    }

    /// <summary>Makes the objects of a page <paramref name="objects"/>, in that order (bottom to top): each one is written
    /// anew and any other object the page had is removed. The page's other annotations stay as they are.</summary>
    public static void Apply(IPdfDocument document, int pageIndex, IReadOnlyList<PageObject> objects, FontCatalog? fonts = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(objects);
        fonts ??= FontCatalog.Current;
        foreach (var o in objects)
            document.PutPageObject(pageIndex, Appearance(document, o, fonts));
        document.ArrangePageObjects(pageIndex, [.. objects.Select(o => o.Id)]);
    }

    /// <summary>The height a text box needs for its text at its width (at least its own height).</summary>
    public static double TextBoxHeight(IPdfDocument measure, PageObject o, FontCatalog? fonts = null)
    {
        ArgumentNullException.ThrowIfNull(measure);
        ArgumentNullException.ThrowIfNull(o);
        var inset = TextInset(o);
        var width = Math.Max(1, o.Bounds.Width - 2 * inset);
        var text = measure.MeasureTextLayout(TextLayout(o, fonts ?? FontCatalog.Current), width);
        return Math.Max(o.Bounds.Height, Math.Ceiling(text + 2 * inset));
    }

    /// <summary>How the object is written (see <see cref="IPdfDocument.PutPageObject"/>).</summary>
    public static PdfObjectAppearance Appearance(IPdfDocument measure, PageObject o, FontCatalog? fonts = null)
    {
        ArgumentNullException.ThrowIfNull(o);
        fonts ??= FontCatalog.Current;
        var pad = Margin(o);
        var bounds = o.Bounds;
        if (o.Kind == PageObjectKind.Text)
            bounds = bounds with { Width = Math.Max(bounds.Width, 2 * TextInset(o) + 1), Height = TextBoxHeight(measure, o, fonts) };
        var box = new PdfRect(bounds.X - pad, bounds.Y - pad, Math.Max(bounds.Width + 2 * pad, 1), Math.Max(bounds.Height + 2 * pad, 1));
        var ops = new StringBuilder();
        if (o.Opacity < 1 && o.Kind != PageObjectKind.Text) ops.Append("/GS0 gs\n");
        var appearance = new PdfObjectAppearance
        {
            Subtype = Subtype(o),
            Name = o.Id,
            Bounds = box,
            Data = (o with { Bounds = bounds }).Serialize(),
            Contents = o.Kind == PageObjectKind.Text ? o.Text : null,
            Stroke = o.Kind == PageObjectKind.Image ? null : o.Stroke,
            Fill = o.Kind == PageObjectKind.Image ? null : o.Fill,
            StrokeWidth = o.Kind == PageObjectKind.Image || o.Stroke is null ? 0 : o.StrokeWidth,
            Opacity = o.Kind == PageObjectKind.Text ? 1 : o.Opacity,
        };
        switch (o.Kind)
        {
            case PageObjectKind.Image:
                ops.Append(Format($"q {box.Width} 0 0 {box.Height} 0 0 cm /Im0 Do Q\n"));
                return appearance with { Operations = ops.ToString(), Image = o.Image, ImageOf = o.Image is null ? o.ImageOf ?? o.Id : null };
            case PageObjectKind.Text:
                {
                    var inset = TextInset(o);
                    if (o.Fill is not null || o.Stroke is not null) Rectangle(ops, o, box.Width, box.Height);
                    ops.Append("q /Text0 Do Q\n");
                    var c = o.TextColor;
                    return appearance with
                    {
                        Operations = ops.ToString(),
                        DefaultAppearance = Format($"/Helv {o.FontSize} Tf {c.R / 255.0} {c.G / 255.0} {c.B / 255.0} rg"),
                        Text = TextLayout(o, fonts),
                        TextArea = new PdfRect(inset, inset, box.Width - 2 * inset, box.Height - 2 * inset),
                    };
                }
            default:
                {
                    Shape(ops, o, box.Width, box.Height, pad, out var points);
                    return appearance with
                    {
                        Operations = ops.ToString(),
                        Points = points?.Select(p => new PdfPoint(box.X + p.X, box.Y + box.Height - p.Y)).ToArray(),
                    };
                }
        }
    }

    /// <summary>The text of a text box for the engine to lay out (HTML, a style sheet and the font files it names).</summary>
    public static PdfTextLayout TextLayout(PageObject o, FontCatalog? fonts = null)
    {
        ArgumentNullException.ThrowIfNull(o);
        fonts ??= FontCatalog.Current;
        var css = new StringBuilder();
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        string family;
        if (FontCatalog.IsStandard(o.FontFamily))
            family = Generic(o.FontFamily);
        else if (fonts.Find(o.FontFamily, o.Bold, o.Italic) is { } face && FontCatalog.Load(face) is { } file)
        {
            files["f0.ttf"] = file;
            // Declared with the weight and slant asked for, so this face is the one used.
            css.Append(Format($"@font-face{{font-family:\"SalPDFText\";font-weight:{(o.Bold ? "bold" : "normal")};font-style:{(o.Italic ? "italic" : "normal")};src:url(\"f0.ttf\")}}\n"));
            family = "\"SalPDFText\",sans-serif";
        }
        else
            family = "sans-serif"; // not installed here: the look the file had stays until the text changes
        var decoration = (o.Underline, o.Strikethrough) switch
        {
            (true, true) => "underline line-through",
            (true, false) => "underline",
            (false, true) => "line-through",
            _ => "none",
        };
        var c = o.TextColor;
        css.Append("html,body,div{margin:0;padding:0}\n");
        css.Append(Format($"div{{font-family:{family};font-size:{o.FontSize}pt;font-weight:{(o.Bold ? "bold" : "normal")};font-style:{(o.Italic ? "italic" : "normal")};"));
        css.Append(Format($"color:#{c.R:x2}{c.G:x2}{c.B:x2};text-align:{o.Alignment.ToString().ToLowerInvariant()};line-height:{o.LineSpacing};"));
        css.Append(Format($"text-decoration:{decoration};white-space:pre-wrap}}\n"));
        var html = "<html><head><meta charset=\"utf-8\"/></head><body><div>" + Escape(o.Text) + "</div></body></html>";
        return new PdfTextLayout(html, css.ToString(), files);
    }

    /// <summary>Text as HTML in plain ASCII: markup characters and everything beyond ASCII as character references.</summary>
    private static string Escape(string text)
    {
        var html = new StringBuilder(text.Length + 16);
        foreach (var rune in text.Replace("\r\n", "\n", StringComparison.Ordinal).EnumerateRunes())
        {
            switch (rune.Value)
            {
                case '&': html.Append("&amp;"); break;
                case '<': html.Append("&lt;"); break;
                case '>': html.Append("&gt;"); break;
                case '"': html.Append("&quot;"); break;
                case '\n' or '\t' or >= 0x20 and < 0x7F: html.Append((char)rune.Value); break;
                case < 0x20: break; // other control characters are not text
                default: html.Append(string.Create(CultureInfo.InvariantCulture, $"&#x{rune.Value:X};")); break;
            }
        }
        return html.ToString();
    }

    /// <summary>The room an object's annotation takes around its bounds: half the line, and a line's arrow head.</summary>
    public static double Margin(PageObject o)
    {
        ArgumentNullException.ThrowIfNull(o);
        if (!o.IsLine) return 0;
        return o.StrokeWidth / 2 + (o.Shape == ShapeKind.Arrow ? ArrowHead(o.StrokeWidth).Width : 0) + 1;
    }

    private static double TextInset(PageObject o) => TextPadding + (o.Stroke is null ? 0 : o.StrokeWidth);

    private static string Generic(string family) => family.ToLowerInvariant() switch
    {
        "times" => "serif",
        "courier" => "monospace",
        _ => "sans-serif",
    };

    private static string Subtype(PageObject o) => o.Kind switch
    {
        PageObjectKind.Text => "FreeText",
        PageObjectKind.Image => "Stamp",
        _ => o.Shape switch
        {
            ShapeKind.Rectangle or ShapeKind.RoundedRectangle => "Square",
            ShapeKind.Ellipse => "Circle",
            ShapeKind.Line or ShapeKind.Arrow => "Line",
            _ => "Polygon",
        },
    };

    private static (double Length, double Width) ArrowHead(double strokeWidth) => (3 * strokeWidth + 6, 1.5 * strokeWidth + 3);

    // --- drawing (box coordinates: origin bottom-left, y up) -----------------------------------------------------------

    private static void Paint(StringBuilder ops, PageObject o, bool close)
    {
        bool fill = o.Fill is not null && close, stroke = o.Stroke is not null && o.StrokeWidth > 0;
        ops.Append(fill && stroke ? "B\n" : fill ? "f\n" : stroke ? (close ? "s\n" : "S\n") : "n\n");
    }

    private static void Style(StringBuilder ops, PageObject o)
    {
        if (o.Stroke is { } s) ops.Append(Format($"{s.R / 255.0} {s.G / 255.0} {s.B / 255.0} RG {o.StrokeWidth} w 1 j 1 J\n"));
        if (o.Fill is { } f) ops.Append(Format($"{f.R / 255.0} {f.G / 255.0} {f.B / 255.0} rg\n"));
    }

    private static void Rectangle(StringBuilder ops, PageObject o, double w, double h)
    {
        var inset = o.Stroke is null ? 0 : o.StrokeWidth / 2;
        Style(ops, o);
        ops.Append(Format($"{inset} {inset} {Math.Max(0, w - 2 * inset)} {Math.Max(0, h - 2 * inset)} re\n"));
        Paint(ops, o, close: true);
    }

    private static void Shape(StringBuilder ops, PageObject o, double w, double h, double pad, out (double X, double Y)[]? points)
    {
        points = null;
        var inset = o.Stroke is null ? 0 : o.StrokeWidth / 2;
        double x0 = inset, y0 = inset, x1 = Math.Max(inset, w - inset), y1 = Math.Max(inset, h - inset);
        switch (o.Shape)
        {
            case ShapeKind.Rectangle:
                Rectangle(ops, o, w, h);
                return;
            case ShapeKind.RoundedRectangle:
                {
                    Style(ops, o);
                    var r = Math.Min(x1 - x0, y1 - y0) * 0.16;
                    var k = r * 0.4477; // r * (1 - 0.5523): the Bézier handles of a quarter circle
                    ops.Append(Format($"{x0 + r} {y0} m {x1 - r} {y0} l {x1 - k} {y0} {x1} {y0 + k} {x1} {y0 + r} c "));
                    ops.Append(Format($"{x1} {y1 - r} l {x1} {y1 - k} {x1 - k} {y1} {x1 - r} {y1} c {x0 + r} {y1} l "));
                    ops.Append(Format($"{x0 + k} {y1} {x0} {y1 - k} {x0} {y1 - r} c {x0} {y0 + r} l {x0} {y0 + k} {x0 + k} {y0} {x0 + r} {y0} c h\n"));
                    Paint(ops, o, close: true);
                    return;
                }
            case ShapeKind.Ellipse:
                {
                    Style(ops, o);
                    double cx = (x0 + x1) / 2, cy = (y0 + y1) / 2, rx = (x1 - x0) / 2, ry = (y1 - y0) / 2, kx = rx * 0.5523, ky = ry * 0.5523;
                    ops.Append(Format($"{cx + rx} {cy} m {cx + rx} {cy + ky} {cx + kx} {cy + ry} {cx} {cy + ry} c "));
                    ops.Append(Format($"{cx - kx} {cy + ry} {cx - rx} {cy + ky} {cx - rx} {cy} c "));
                    ops.Append(Format($"{cx - rx} {cy - ky} {cx - kx} {cy - ry} {cx} {cy - ry} c "));
                    ops.Append(Format($"{cx + kx} {cy - ry} {cx + rx} {cy - ky} {cx + rx} {cy} c h\n"));
                    Paint(ops, o, close: true);
                    return;
                }
            case ShapeKind.Line:
            case ShapeKind.Arrow:
                {
                    // The ends in the box: the bounds sit `pad` inside it on every side.
                    double sx = o.FlipX ? w - pad : pad, ex = o.FlipX ? pad : w - pad;
                    double sy = o.FlipY ? pad : h - pad, ey = o.FlipY ? h - pad : pad;
                    points = [(sx, sy), (ex, ey)];
                    var stroke = o.Stroke ?? PdfColor.Black;
                    ops.Append(Format($"{stroke.R / 255.0} {stroke.G / 255.0} {stroke.B / 255.0} RG {stroke.R / 255.0} {stroke.G / 255.0} {stroke.B / 255.0} rg {o.StrokeWidth} w 1 J 1 j\n"));
                    if (o.Shape == ShapeKind.Arrow)
                    {
                        var (length, half) = ArrowHead(o.StrokeWidth);
                        double dx = ex - sx, dy = ey - sy, d = Math.Sqrt(dx * dx + dy * dy);
                        if (d > 0.01)
                        {
                            double ux = dx / d, uy = dy / d, head = Math.Min(length, d);
                            double bx = ex - ux * head, by = ey - uy * head;
                            ops.Append(Format($"{sx} {sy} m {bx + ux * 0.5} {by + uy * 0.5} l S\n"));
                            ops.Append(Format($"{ex} {ey} m {bx - uy * half} {by + ux * half} l {bx + uy * half} {by - ux * half} l h f\n"));
                            return;
                        }
                    }
                    ops.Append(Format($"{sx} {sy} m {ex} {ey} l S\n"));
                    return;
                }
            default:
                {
                    Style(ops, o);
                    var unit = Polygon(o.Shape);
                    points = [.. unit.Select(p => (x0 + p.X * (x1 - x0), y1 - p.Y * (y1 - y0)))];
                    for (var i = 0; i < points.Length; i++)
                        ops.Append(Format($"{points[i].X} {points[i].Y} {(i == 0 ? "m" : "l")} "));
                    ops.Append("h\n");
                    Paint(ops, o, close: true);
                    return;
                }
        }
    }

    /// <summary>The corners of a polygon shape in a unit box (y down, as displayed), filling it.</summary>
    internal static (double X, double Y)[] Polygon(ShapeKind shape) => shape switch
    {
        ShapeKind.Triangle => [(0.5, 0), (1, 1), (0, 1)],
        ShapeKind.RightTriangle => [(0, 0), (1, 1), (0, 1)],
        ShapeKind.Diamond => [(0.5, 0), (1, 0.5), (0.5, 1), (0, 0.5)],
        ShapeKind.Pentagon => Fit(Regular(5, 1, 1)),
        ShapeKind.Hexagon => [(0.25, 0), (0.75, 0), (1, 0.5), (0.75, 1), (0.25, 1), (0, 0.5)],
        ShapeKind.Octagon => [(0.293, 0), (0.707, 0), (1, 0.293), (1, 0.707), (0.707, 1), (0.293, 1), (0, 0.707), (0, 0.293)],
        ShapeKind.Star => Fit(Regular(5, 1, 0.382)),
        _ => [(0, 0), (1, 0), (1, 1), (0, 1)],
    };

    /// <summary>A regular polygon (or star, with a smaller inner radius) with a corner at the top.</summary>
    private static (double X, double Y)[] Regular(int corners, double outer, double inner)
    {
        var star = inner < outer;
        var count = star ? corners * 2 : corners;
        var result = new (double X, double Y)[count];
        for (var i = 0; i < count; i++)
        {
            var angle = -Math.PI / 2 + i * 2 * Math.PI / count;
            var r = star && i % 2 == 1 ? inner : outer;
            result[i] = (r * Math.Cos(angle), r * Math.Sin(angle));
        }
        return result;
    }

    private static (double X, double Y)[] Fit((double X, double Y)[] points)
    {
        double minX = points.Min(p => p.X), maxX = points.Max(p => p.X), minY = points.Min(p => p.Y), maxY = points.Max(p => p.Y);
        return [.. points.Select(p => ((p.X - minX) / (maxX - minX), (p.Y - minY) / (maxY - minY)))];
    }

    private static string Format(FormattableString text) => text.ToString(Numbers.Instance);

    /// <summary>Numbers as PDF writes them: invariant, at most three decimals.</summary>
    private sealed class Numbers : IFormatProvider, ICustomFormatter
    {
        public static readonly Numbers Instance = new();

        public object? GetFormat(Type? formatType) => formatType == typeof(ICustomFormatter) ? this : null;

        public string Format(string? format, object? arg, IFormatProvider? formatProvider) => arg switch
        {
            double d => Math.Round(d, 3).ToString(format is null ? "0.###" : format, CultureInfo.InvariantCulture),
            float f => Math.Round(f, 3).ToString(format is null ? "0.###" : format, CultureInfo.InvariantCulture),
            IFormattable x => x.ToString(format, CultureInfo.InvariantCulture),
            _ => arg?.ToString() ?? "",
        };
    }
}
