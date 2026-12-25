// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace SalPDF.UI.Guide;

/// <summary>Draws a still of a guide with its marks, or plays its film, always in the proportions of the film.</summary>
internal sealed class GuidePicture : Control
{
    private static readonly IPen s_mark = new Pen(new SolidColorBrush(Color.Parse("#E03131")), 4).ToImmutable();
    private static readonly IPen s_edge = new Pen(Brushes.White, 1.6).ToImmutable();
    private static readonly IPen s_halo = new Pen(new SolidColorBrush(Color.Parse("#70FFFFFF")), 8).ToImmutable();
    private static readonly Geometry s_mouse = Geometry.Parse("M0,0 V26 L6.5,20 L11,30.5 L16,28.4 L11.5,18.2 H20 Z");

    private readonly GuideFilm _film;
    private readonly GuideStill? _still;
    private readonly List<(Rect Area, Bitmap Picture)> _layers = [];
    private readonly Dictionary<string, Bitmap> _read = [];
    private readonly DispatcherTimer? _timer;
    private long _last;
    private int _shown = -1;

    private GuidePicture(GuideFilm film, GuideStill? still)
    {
        (_film, _still) = (film, still);
        ClipToBounds = true;
        FlowDirection = FlowDirection.LeftToRight; // the pictures are not mirrored in Arabic
        RenderOptions.SetBitmapInterpolationMode(this, BitmapInterpolationMode.HighQuality);
        if (still is null)
        {
            _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(33), DispatcherPriority.Render, (_, _) => Tick());
            _timer.Stop();
        }
    }

    public static GuidePicture Still(GuideFilm film, int step) => new(film, film.Stills[step]);

    public static GuidePicture Film(GuideFilm film) => new(film, null);

    /// <summary>Seconds from the start of the film.</summary>
    public double Time { get; private set; }

    public bool IsPlaying => _timer?.IsEnabled == true;

    /// <summary>The step being shown.</summary>
    public int Step => _film.Frames[FrameAt(Time)].Step;

    /// <summary>The film went on, was moved to another place, started or stopped.</summary>
    public event Action? Changed;

    public void Play()
    {
        _last = System.Diagnostics.Stopwatch.GetTimestamp();
        _timer?.Start();
        Changed?.Invoke();
    }

    public void Pause()
    {
        _timer?.Stop();
        Changed?.Invoke();
    }

    public void Seek(double seconds)
    {
        Time = Math.Clamp(seconds, 0, _film.Length - 0.001);
        InvalidateVisual();
        Changed?.Invoke();
    }

    private void Tick()
    {
        var now = System.Diagnostics.Stopwatch.GetTimestamp();
        // After the computer was busy or asleep the film goes on where it was.
        var passed = Math.Min(0.25, System.Diagnostics.Stopwatch.GetElapsedTime(_last, now).TotalSeconds);
        _last = now;
        Seek(Time + passed >= _film.Length ? 0 : Time + passed);
    }

    private int FrameAt(double time)
    {
        var (low, high) = (0, _film.Frames.Count - 1);
        while (low < high)
        {
            var middle = (low + high + 1) / 2;
            if (_film.Frames[middle].Start <= time) low = middle;
            else high = middle - 1;
        }
        return low;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = double.IsInfinity(availableSize.Width) ? _film.Size.Width : availableSize.Width;
        return new Size(width, width * _film.Size.Height / _film.Size.Width);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _timer?.Stop();
        _layers.Clear();
        foreach (var picture in _read.Values) picture.Dispose();
        _read.Clear();
        _shown = -1;
    }

    private Bitmap Picture(string name)
    {
        if (!_read.TryGetValue(name, out var picture)) _read[name] = picture = _film.Read(name);
        return picture;
    }

    /// <summary>Puts the pictures up to <paramref name="frame"/> on each other, without those that are covered.</summary>
    private void Build(int frame)
    {
        if (frame == _shown) return;
        if (frame < _shown || _shown < 0) (_shown, _) = (-1, Clear());
        for (var i = _shown + 1; i <= frame; i++)
        {
            if (_film.Frames[i] is not { Picture: { } name } f) continue;
            var picture = Picture(name);
            var area = new Rect(f.At, picture.Size);
            foreach (var covered in _layers.Where(l => area.Contains(l.Area)).ToList())
            {
                _layers.Remove(covered);
                var key = _read.First(p => p.Value == covered.Picture).Key;
                _read.Remove(key);
                covered.Picture.Dispose();
            }
            _layers.Add((area, picture));
        }
        _shown = frame;

        bool Clear()
        {
            _layers.Clear();
            foreach (var picture in _read.Values) picture.Dispose();
            _read.Clear();
            return true;
        }
    }

    public override void Render(DrawingContext context)
    {
        var scale = Bounds.Width / _film.Size.Width;
        using var _ = context.PushTransform(Matrix.CreateScale(scale, scale));
        if (_still is not null)
        {
            var picture = Picture(_still.Picture);
            context.DrawImage(picture, new Rect(picture.Size));
            foreach (var mark in _still.Marks)
            {
                context.DrawRectangle(null, s_halo, mark.Inflate(4), 9, 9);
                context.DrawRectangle(null, s_mark, mark.Inflate(4), 9, 9);
            }
            if (_still.Mouse is { } at) Mouse(context, at);
            return;
        }
        var index = FrameAt(Time);
        Build(index);
        foreach (var (area, picture) in _layers) context.DrawImage(picture, area);
        var frame = _film.Frames[index];
        if (frame.Mouse is not { } to) return;
        var from = index > 0 ? _film.Frames[index - 1].Mouse ?? to : to;
        // The time added for reading comes after the move.
        var part = Math.Clamp((Time - frame.Start) / Math.Min(frame.Length, 0.7), 0, 1);
        var place = from + (to - from) * (frame.Picture is null ? part * part * (3 - 2 * part) : part);
        // A press: a ring that opens for a moment.
        for (var i = index; i >= 0 && Time - _film.Frames[i].Start < 0.55; i--)
        {
            if (!_film.Frames[i].Press) continue;
            var t = (Time - _film.Frames[i].Start) / 0.55;
            context.DrawEllipse(null, new Pen(new SolidColorBrush(Color.Parse("#E03131"), 1 - t), 5), _film.Frames[i].Mouse ?? place, 10 + 26 * t, 10 + 26 * t);
            break;
        }
        Mouse(context, place);
    }

    private static void Mouse(DrawingContext context, Point at)
    {
        using var _ = context.PushTransform(Matrix.CreateTranslation(at.X, at.Y));
        context.DrawGeometry(Brushes.Black, s_edge, s_mouse);
    }
}
