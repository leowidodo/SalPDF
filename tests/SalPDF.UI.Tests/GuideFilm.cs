// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Runtime.InteropServices;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SalPDF.UI.Views;
using SkiaSharp;
using Xunit;
using static SalPDF.UI.Tests.TestSupport;

namespace SalPDF.UI.Tests;

/// <summary>
/// Films the real application for the guide: for every step one still picture with the place to click marked, and between
/// them only the parts of the picture that changed, with the way of the mouse. A film is a few hundred kB, needs no video
/// player and is played by the application (<c>GuidePlayer</c>) and by the web pages alike.
/// </summary>
internal sealed class GuideFilm
{
    /// <summary>Size of the picture in pixels, and pixels per device-independent pixel of the window.</summary>
    public const int Width = 1240, Height = 775;
    public const double Scale = 1.25;

    private sealed record Frame(int S, int T, double X, double Y, int P, string? I, int L, int U);
    private sealed record Still(string I, List<int[]> Marks, double X, double Y);
    private sealed record Layer(Window Window, double X, double Y, double K);

    private readonly string _folder;
    private readonly List<Frame> _frames = [];
    private readonly List<Still> _stills = [];
    private readonly SKSurface _surface = SKSurface.Create(new SKImageInfo(Width, Height, SKColorType.Bgra8888, SKAlphaType.Premul));
    private SKBitmap? _last;
    private Window? _top;
    private int _step = -1, _pictures;
    private bool _down, _hidden;

    public GuideFilm(string folder, Window window)
    {
        _folder = folder;
        if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        Directory.CreateDirectory(folder);
        Windows.Add((window, null));
    }

    /// <summary>The windows on the picture, the lowest first, and where they are (null: filling it, or a dialog in the middle).</summary>
    public List<(Window Window, Rect? Place)> Windows { get; } = [];

    /// <summary>Draws the title bar the OS gives a window above every window that does not fill the picture.</summary>
    public bool TitleBars { get; set; }

    private const float TitleBar = 28;

    public Window Top => Layers()[^1].Window;

    /// <summary>The mouse, in pixels of the picture.</summary>
    public Point At { get; private set; } = new(Width * 0.62, Height * 0.9);

    /// <summary>The mouse goes along with something that is moved by hand here (a window by its title bar).</summary>
    public void Carry(Point to) => At = to;

    /// <summary>The next step of the guide: starts from a whole picture.</summary>
    public void Step() => _step++;

    /// <summary>The mouse is not seen (the laser pointer takes its place).</summary>
    public void HideMouse(bool hidden) => _hidden = hidden;

    private List<Layer> Layers()
    {
        var layers = new List<Layer>();
        foreach (var (window, place) in Windows)
        {
            if (!window.IsVisible) continue;
            layers.Add(place is { } at ? new(window, at.X, at.Y, window.RenderScaling) : Middle(window));
            foreach (var dialog in window.OwnedWindows.Where(w => w.IsVisible)) layers.Add(Middle(dialog));
        }
        return layers;
    }

    private static Layer Middle(Window window)
    {
        var size = window.Bounds.Size;
        if (window.Owner is null && size.Width * Scale >= Width - 2 && size.Height * Scale >= Height - 2) return new(window, 0, 0, Scale);
        var k = Math.Min(Scale, Math.Min((Width - 60) / size.Width, (Height - 36) / size.Height));
        if (Math.Abs(window.RenderScaling - k) > 0.001)
        {
            window.SetRenderScaling(k);
            Dispatcher.UIThread.RunJobs();
        }
        size = window.ClientSize; // measured again at that scale
        return new(window, (Width - size.Width * k) / 2, (Height - size.Height * k) / 2, k);
    }

    /// <summary>A place of a window in the picture.</summary>
    public Point Place(Window window, Point at)
    {
        var layer = Layers().First(l => l.Window == window);
        return new Point(layer.X + at.X * layer.K, layer.Y + at.Y * layer.K);
    }

    public Rect Place(Window window, Rect area) => new(Place(window, area.TopLeft), Place(window, area.BottomRight));

    public Rect Box(Control control)
    {
        var window = (Window)TopLevel.GetTopLevel(control)!;
        return Place(window, new Rect(control.TranslatePoint(default, window)!.Value, control.Bounds.Size));
    }

    private SKBitmap Picture()
    {
        var canvas = _surface.Canvas;
        canvas.Clear(new SKColor(0xDF, 0xE4, 0xEA));
        var layers = Layers();
        for (var i = 0; i < layers.Count; i++)
        {
            var (window, x, y, k) = layers[i];
            using var frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("nothing drawn");
            using var buffer = frame.Lock();
            var info = new SKImageInfo(buffer.Size.Width, buffer.Size.Height, buffer.Format == Avalonia.Platform.PixelFormat.Bgra8888 ? SKColorType.Bgra8888 : SKColorType.Rgba8888, SKAlphaType.Premul);
            using var image = SKImage.FromPixelCopy(info, buffer.Address, buffer.RowBytes);
            var full = window.Owner is null && info.Width >= Width - 2 && info.Height >= Height - 2;
            if (full)
            {
                canvas.DrawImage(image, 0, 0);
                continue;
            }
            // A dialog: what is behind it a little darker.
            if (window.Owner is not null)
            {
                using var dim = new SKPaint { Color = new SKColor(20, 26, 34, 90) };
                canvas.DrawRect(0, 0, Width, Height, dim);
            }
            var bar = TitleBars && window.Owner is null ? TitleBar : 0;
            var box = new SKRoundRect(new SKRect((float)x, (float)y - bar, (float)x + info.Width, (float)y + info.Height), 9);
            using (var shadow = new SKPaint { Color = SKColors.White, IsAntialias = true, ImageFilter = SKImageFilter.CreateDropShadow(0, 6, 14, 14, new SKColor(0, 0, 0, 90)) })
                canvas.DrawRoundRect(box, shadow);
            canvas.Save();
            canvas.ClipRoundRect(box, SKClipOperation.Intersect, true);
            canvas.DrawImage(image, (float)x, (float)y);
            if (bar > 0) DrawTitleBar(canvas, (float)x, (float)y - bar, info.Width, window.Title ?? "");
            canvas.Restore();
        }
        var picture = new SKBitmap(new SKImageInfo(Width, Height, SKColorType.Bgra8888, SKAlphaType.Premul));
        using var snapshot = _surface.Snapshot();
        snapshot.ReadPixels(picture.Info, picture.GetPixels(), picture.RowBytes, 0, 0);
        return picture;
    }

    private static void DrawTitleBar(SKCanvas canvas, float x, float y, float width, string title)
    {
        using var back = new SKPaint { Color = new SKColor(0xEE, 0xF1, 0xF5) };
        canvas.DrawRect(x, y, width, TitleBar, back);
        using var ink = new SKPaint { Color = new SKColor(0x33, 0x3B, 0x45), IsAntialias = true, StrokeWidth = 1.2f };
        using var font = new SKFont(SKTypeface.Default, 13);
        canvas.DrawText(title, x + 12, y + 19, font, ink);
        ink.Style = SKPaintStyle.Stroke;
        var (right, middle) = (x + width, y + TitleBar / 2);
        canvas.DrawLine(right - 108, middle, right - 98, middle, ink);
        canvas.DrawRect(right - 66, middle - 5, 10, 10, ink);
        canvas.DrawLine(right - 26, middle - 5, right - 16, middle + 5, ink);
        canvas.DrawLine(right - 26, middle + 5, right - 16, middle - 5, ink);
    }

    private string Write(SKBitmap picture, int quality)
    {
        var name = $"{_pictures++:000}.webp";
        using var pixels = picture.PeekPixels();
        // Screens of flat colours are often smaller, and sharper, without loss.
        using var lossy = pixels.Encode(new SKWebpEncoderOptions(SKWebpEncoderCompression.Lossy, quality)) ?? throw new InvalidOperationException("not encoded");
        using var exact = pixels.Encode(new SKWebpEncoderOptions(SKWebpEncoderCompression.Lossless, 90));
        var data = exact is not null && exact.Size < lossy.Size * 1.1 ? exact : lossy;
        using var file = File.Create(Path.Combine(_folder, name));
        data.SaveTo(file);
        return name;
    }

    /// <summary>The part that differs from the last picture; null when nothing does.</summary>
    private static SKRectI? Changed(SKBitmap a, SKBitmap b)
    {
        int left = Width, top = Height, right = -1, bottom = -1;
        var before = MemoryMarshal.Cast<byte, uint>(a.GetPixelSpan());
        var after = MemoryMarshal.Cast<byte, uint>(b.GetPixelSpan());
        for (var y = 0; y < Height; y++)
        {
            var p = before.Slice(y * Width, Width);
            var q = after.Slice(y * Width, Width);
            var same = p.CommonPrefixLength(q);
            if (same == Width) continue;
            var end = Width - 1;
            while (p[end] == q[end]) end--;
            (left, right, top, bottom) = (Math.Min(left, same), Math.Max(right, end), Math.Min(top, y), y);
        }
        return right < 0 ? null : new SKRectI(left, top, right + 1, bottom + 1);
    }

    /// <summary>What is on the screen now, shown for <paramref name="ms"/>.</summary>
    public void Shot(int ms, bool press = false)
    {
        Dispatcher.UIThread.RunJobs();
        if (Top != _top)
        {
            _top = Top;
            Send((w, p) => w.MouseMove(p)); // the mouse is over another window now: a tip of the one before goes
        }
        var picture = Picture();
        string? name = null;
        var (x, y) = (0, 0);
        if (_last is null)
        {
            name = Write(picture, 62);
        }
        else if (Changed(_last, picture) is { } part)
        {
            using var cut = new SKBitmap(new SKImageInfo(part.Width, part.Height, SKColorType.Bgra8888, SKAlphaType.Premul));
            using (var canvas = new SKCanvas(cut)) canvas.DrawBitmap(picture, -part.Left, -part.Top);
            (name, x, y) = (Write(cut, 60), part.Left, part.Top);
        }
        _last?.Dispose();
        _last = picture;
        _frames.Add(new(_step, ms, Shown(At.X), Shown(At.Y), press ? 1 : 0, name, x, y));
    }

    private double Shown(double v) => _hidden ? -1 : Math.Round(v);

    /// <summary>The picture of this step in the guide, with the places to look at marked (nothing marked: none).</summary>
    public void Picture(params Rect[] marks)
    {
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(_step, _stills.Count);
        using var picture = Picture();
        _stills.Add(new(Write(picture, 62), [.. marks.Select(m => new[] { (int)m.X, (int)m.Y, (int)Math.Ceiling(m.Width), (int)Math.Ceiling(m.Height) })], Shown(At.X), Shown(At.Y)));
    }

    /// <summary>Moves the mouse to a place in the picture; a drag is filmed on its way.</summary>
    public async Task Move(Point to, int ms = 700, int pictures = 0, RawInputModifiers keys = RawInputModifiers.None)
    {
        var held = _down ? keys | RawInputModifiers.LeftMouseButton : keys;
        var from = At;
        if (pictures == 0)
        {
            At = to;
            if (_frames.Count > 0) _frames.Add(new(_step, ms, Shown(to.X), Shown(to.Y), 0, null, 0, 0));
            Send((w, p) => w.MouseMove(p, held));
            await Pump(20);
            return;
        }
        for (var i = 1; i <= pictures; i++)
        {
            var t = (double)i / pictures;
            At = from + (to - from) * (t * t * (3 - 2 * t));
            Send((w, p) => w.MouseMove(p, held));
            await Pump(30);
            Shot(ms / pictures);
        }
    }

    private void Send(Action<Window, Point> input)
    {
        var layers = Layers();
        var layer = layers.LastOrDefault(l => new Rect(l.X, l.Y, l.Window.Bounds.Width * l.K, l.Window.Bounds.Height * l.K).Contains(At)) ?? layers[^1];
        if (layers[^1].Window.Owner is not null) layer = layers[^1]; // a dialog has the mouse
        input(layer.Window, new Point((At.X - layer.X) / layer.K, (At.Y - layer.Y) / layer.K));
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>Lets the application work for a moment (animations, pages drawn in the background).</summary>
    public static async Task Pump(int ms)
    {
        for (var left = ms; left > 0; left -= 10)
        {
            await Task.Delay(10);
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }
        Dispatcher.UIThread.RunJobs();
    }

    public static Task Until(Func<bool> done, string what, int ms = 15_000, bool optional = false)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        return WaitUntilAsync(() =>
        {
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            return done() || optional && clock.ElapsedMilliseconds > ms - 200;
        }, what, ms);
    }

    public void Down(RawInputModifiers keys = 0)
    {
        _down = true;
        Send((w, p) => w.MouseDown(p, MouseButton.Left, keys));
        if (_step >= 0) Shot(120, press: true);
    }

    public void Up(RawInputModifiers keys = 0)
    {
        _down = false;
        Send((w, p) => w.MouseUp(p, MouseButton.Left, keys));
    }

    public async Task Click(int after = 500, RawInputModifiers keys = 0)
    {
        Down(keys);
        Up(keys);
        await Pump(120);
        Shot(after);
    }

    public async Task DoubleClick(int after = 500)
    {
        Send((w, p) => w.MouseDown(p, MouseButton.Left));
        Shot(120, press: true);
        Send((w, p) => w.MouseUp(p, MouseButton.Left));
        Send((w, p) => w.MouseDown(p, MouseButton.Left));
        Shot(120, press: true);
        Send((w, p) => w.MouseUp(p, MouseButton.Left));
        await Pump(200);
        if (after > 0) Shot(after);
    }

    public async Task Type(string text, int each = 80)
    {
        foreach (var c in text)
        {
            Top.KeyTextInput(c.ToString());
            await Pump(20);
            Shot(each);
        }
    }

    public async Task Key(PhysicalKey key, RawInputModifiers keys = RawInputModifiers.None, int after = 200)
    {
        Top.KeyPressQwerty(key, keys);
        Top.KeyReleaseQwerty(key, keys);
        await Pump(80);
        if (after > 0) Shot(after);
    }

    /// <summary>A visible button, tab or choice with this text in the window on top.</summary>
    public Control Find(string text)
    {
        static string Plain(string? s) => string.Join(' ', (s ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).Trim('…', '.');
        var wanted = Plain(text);
        var found = Top.GetVisualDescendants().OfType<Control>()
            .Where(c => c is Button or ToggleButton or TabStripItem or MenuItem or ComboBoxItem or RadioButton or CheckBox && c.IsEffectivelyVisible)
            .FirstOrDefault(c => c.GetVisualDescendants().OfType<TextBlock>().Any(t => t.IsEffectivelyVisible && Plain(t.Text) == wanted));
        Assert.True(found is not null, $"no button with \"{text}\" in {Top.GetType().Name}: " + string.Join(" | ", Top.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible)
            .SelectMany(b => b.GetVisualDescendants().OfType<TextBlock>()).Select(t => t.Text)));
        return found!;
    }

    public T Named<T>(string name) where T : Control => Top.GetVisualDescendants().OfType<T>().First(c => c.Name == name && c.IsEffectivelyVisible);

    /// <summary>Goes to a control, takes the step's picture there with <paramref name="marks"/> (the control when none), and clicks.</summary>
    public async Task Press(Control control, bool picture = false, int after = 600, params Rect[] marks)
    {
        await Move(Box(control).Center);
        if (picture) Picture(marks.Length > 0 ? marks : [Box(control)]);
        await Click(after);
    }

    public void Done()
    {
        Assert.Equal(_step + 1, _stills.Count);
        using var stream = File.Create(_folder + ".json");
        using var json = new Utf8JsonWriter(stream);
        json.WriteStartObject();
        json.WriteNumber("w", Width);
        json.WriteNumber("h", Height);
        json.WriteStartArray("steps");
        foreach (var s in _stills)
        {
            json.WriteStartObject();
            json.WriteString("i", s.I);
            json.WriteNumber("x", s.X);
            json.WriteNumber("y", s.Y);
            json.WriteStartArray("m");
            foreach (var m in s.Marks)
            {
                json.WriteStartArray();
                foreach (var v in m) json.WriteNumberValue(v);
                json.WriteEndArray();
            }
            json.WriteEndArray();
            json.WriteEndObject();
        }
        json.WriteEndArray();
        // step, ms, mouse x, y, pressed [, picture, left, top]
        json.WriteStartArray("frames");
        foreach (var f in _frames)
        {
            json.WriteStartArray();
            foreach (var v in new[] { f.S, f.T, f.X, f.Y, f.P }) json.WriteNumberValue(v);
            if (f.I is not null)
            {
                json.WriteStringValue(f.I);
                json.WriteNumberValue(f.L);
                json.WriteNumberValue(f.U);
            }
            json.WriteEndArray();
        }
        json.WriteEndArray();
        json.WriteEndObject();
    }
}
