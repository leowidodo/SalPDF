// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace SalPDF.UI.Views;

/// <summary>
/// A small flag for a UI language (<see cref="Code"/>: en, id, zh-Hans, ja, es, ru, ar, hi, th), drawn as simple
/// shapes so it looks the same everywhere (Windows shows flag emoji as letters). Simplified on purpose: at 20 pixels
/// emblems and lettering would only be noise.
/// </summary>
public sealed class Flag : Control
{
    public static readonly StyledProperty<string?> CodeProperty = AvaloniaProperty.Register<Flag, string?>(nameof(Code));

    static Flag() => AffectsRender<Flag>(CodeProperty);

    public string? Code { get => GetValue(CodeProperty); set => SetValue(CodeProperty, value); }

    private static Avalonia.Media.Immutable.ImmutableSolidColorBrush B(string hex) => new(Color.Parse(hex));

    public override void Render(DrawingContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var w = Bounds.Width;
        var h = Bounds.Height;
        if (w <= 0 || h <= 0) return;
        var frame = new RoundedRect(new Rect(0, 0, w, h), 2);
        using (context.PushClip(frame))
        {
            switch (Code)
            {
                case "id":
                    Stripes(context, w, h, ("#CE1126", 1), ("#FFFFFF", 1));
                    break;
                case "ru":
                    Stripes(context, w, h, ("#FFFFFF", 1), ("#0039A6", 1), ("#D52B1E", 1));
                    break;
                case "es":
                    Stripes(context, w, h, ("#AA151B", 1), ("#F1BF00", 2), ("#AA151B", 1));
                    break;
                case "th":
                    Stripes(context, w, h, ("#A51931", 1), ("#F4F5F8", 1), ("#2D2A4A", 2), ("#F4F5F8", 1), ("#A51931", 1));
                    break;
                case "hi":
                    Stripes(context, w, h, ("#FF9933", 1), ("#FFFFFF", 1), ("#138808", 1));
                    context.DrawEllipse(null, new Pen(B("#000080"), Math.Max(0.8, h / 14)), new Point(w / 2, h / 2), h / 7, h / 7);
                    break;
                case "ja":
                    context.FillRectangle(B("#FFFFFF"), new Rect(0, 0, w, h));
                    context.DrawEllipse(B("#BC002D"), null, new Point(w / 2, h / 2), h * 0.3, h * 0.3);
                    break;
                case "zh-Hans":
                    context.FillRectangle(B("#EE1C25"), new Rect(0, 0, w, h));
                    var u = h / 20;
                    Star(context, new Point(5 * u, 5 * u), 3 * u);
                    Star(context, new Point(10 * u, 2 * u), u);
                    Star(context, new Point(12 * u, 4 * u), u);
                    Star(context, new Point(12 * u, 7 * u), u);
                    Star(context, new Point(10 * u, 9 * u), u);
                    break;
                case "ar":
                    // Green field with a white line of "script" over a sword, as on the flag most used for Arabic.
                    context.FillRectangle(B("#006C35"), new Rect(0, 0, w, h));
                    var white = B("#FFFFFF");
                    context.FillRectangle(white, new Rect(w * 0.22, h * 0.3, w * 0.56, h * 0.12));
                    context.FillRectangle(white, new Rect(w * 0.3, h * 0.46, w * 0.4, h * 0.08));
                    context.FillRectangle(white, new Rect(w * 0.24, h * 0.68, w * 0.52, h * 0.06));
                    break;
                default: // en: the Union flag
                    context.FillRectangle(B("#012169"), new Rect(0, 0, w, h));
                    var thick = h * 0.2;
                    context.DrawLine(new Pen(Brushes.White, thick), new Point(0, 0), new Point(w, h));
                    context.DrawLine(new Pen(Brushes.White, thick), new Point(w, 0), new Point(0, h));
                    context.DrawLine(new Pen(B("#C8102E"), thick / 3), new Point(0, 0), new Point(w, h));
                    context.DrawLine(new Pen(B("#C8102E"), thick / 3), new Point(w, 0), new Point(0, h));
                    context.FillRectangle(Brushes.White, new Rect(w / 2 - h / 6, 0, h / 3, h));
                    context.FillRectangle(Brushes.White, new Rect(0, h / 2 - h / 6, w, h / 3));
                    context.FillRectangle(B("#C8102E"), new Rect(w / 2 - h / 10, 0, h / 5, h));
                    context.FillRectangle(B("#C8102E"), new Rect(0, h / 2 - h / 10, w, h / 5));
                    break;
            }
        }
        // A hairline keeps white stripes visible on a white menu.
        context.DrawRectangle(null, new Pen(B("#33000000"), 1), new RoundedRect(new Rect(0.5, 0.5, w - 1, h - 1), 2));
    }

    private static void Stripes(DrawingContext context, double w, double h, params (string Color, int Weight)[] stripes)
    {
        var total = stripes.Sum(s => s.Weight);
        var y = 0.0;
        foreach (var (color, weight) in stripes)
        {
            var height = h * weight / total;
            context.FillRectangle(B(color), new Rect(0, y, w, height + 0.5));
            y += height;
        }
    }

    private static void Star(DrawingContext context, Point centre, double radius)
    {
        var geometry = new StreamGeometry();
        using (var g = geometry.Open())
        {
            for (var i = 0; i < 10; i++)
            {
                var r = i % 2 == 0 ? radius : radius * 0.4;
                var a = -Math.PI / 2 + i * Math.PI / 5;
                var p = new Point(centre.X + r * Math.Cos(a), centre.Y + r * Math.Sin(a));
                if (i == 0) g.BeginFigure(p, true);
                else g.LineTo(p);
            }
            g.EndFigure(true);
        }
        context.DrawGeometry(B("#FFDE00"), null, geometry);
    }
}
