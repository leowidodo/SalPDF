// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Text.Json;
using Avalonia;
using Avalonia.Media.Imaging;

namespace SalPDF.UI.Guide;

/// <summary>A picture of the film with the places to look at; the mouse is at <see cref="Mouse"/> (null: not seen).</summary>
internal sealed record GuideStill(string Picture, IReadOnlyList<Rect> Marks, Point? Mouse);

/// <summary>From <see cref="Start"/> on (seconds), <see cref="Picture"/> (if any) lies over what was there, and the mouse goes to <see cref="Mouse"/>.</summary>
internal sealed record GuideFrame(int Step, double Start, double Length, Point? Mouse, bool Press, string? Picture, Point At);

/// <summary>
/// The film of a guide, recorded from the application (<c>tests/SalPDF.UI.Tests/GuideRecorder.cs</c>): whole pictures and
/// the parts that changed, with the way of the mouse. Every step is given the time to read its text.
/// </summary>
internal sealed class GuideFilm
{
    /// <summary>Seconds to look at a step before something happens, and at the end before the film starts again.</summary>
    private const double Before = 0.9, Ending = 2.5;

    private readonly string _folder;

    private GuideFilm(string folder, Size size, IReadOnlyList<GuideStill> stills, IReadOnlyList<GuideFrame> frames, IReadOnlyList<double> steps, double length)
    {
        (_folder, Size, Stills, Frames, StepStarts, Length) = (folder, size, stills, frames, steps, length);
    }

    public Size Size { get; }

    public IReadOnlyList<GuideStill> Stills { get; }

    public IReadOnlyList<GuideFrame> Frames { get; }

    /// <summary>When each step begins, in seconds.</summary>
    public IReadOnlyList<double> StepStarts { get; }

    public double Length { get; }

    /// <summary>Seconds it takes to read a step.</summary>
    internal static double ReadingTime(string text) => 1.2 + GuideBook.Plain(text).Length * 0.045;

    public static GuideFilm Load(string language, GuidePage page)
    {
        ArgumentNullException.ThrowIfNull(page);
        using var stream = GuideBook.Open($"images/{language}/{page.Id}.json");
        using var json = JsonDocument.Parse(stream);
        var root = json.RootElement;
        var stills = root.GetProperty("steps").EnumerateArray().Select(s => new GuideStill(s.GetProperty("i").GetString()!,
            [.. s.GetProperty("m").EnumerateArray().Select(m => new Rect(m[0].GetDouble(), m[1].GetDouble(), m[2].GetDouble(), m[3].GetDouble()))],
            Mouse(s.GetProperty("x").GetDouble(), s.GetProperty("y").GetDouble()))).ToList();
        var raw = root.GetProperty("frames").EnumerateArray().Select(f => (
            Step: f[0].GetInt32(), Length: f[1].GetInt32() / 1000.0, Mouse: Mouse(f[2].GetDouble(), f[3].GetDouble()), Press: f[4].GetInt32() == 1,
            Picture: f.GetArrayLength() > 5 ? f[5].GetString() : null, At: f.GetArrayLength() > 5 ? new Point(f[6].GetInt32(), f[7].GetInt32()) : default)).ToList();
        var (frames, steps, now) = (new List<GuideFrame>(), new List<double>(), 0.0);
        for (var step = 0; step < stills.Count; step++)
        {
            steps.Add(now);
            var start = now;
            var mine = raw.Where(f => f.Step == step).ToList();
            for (var i = 0; i < mine.Count; i++)
            {
                var (_, length, mouse, press, picture, at) = mine[i];
                if (i == 0) length += Before;
                if (i == mine.Count - 1) length += Math.Max(0, ReadingTime(page.Steps[step]) - (now + length - start));
                frames.Add(new(step, now, length, mouse, press, picture, at));
                now += length;
            }
        }
        frames[^1] = frames[^1] with { Length = frames[^1].Length + Ending };
        return new GuideFilm($"images/{language}/{page.Id}/", new Size(root.GetProperty("w").GetInt32(), root.GetProperty("h").GetInt32()), stills, frames, steps, now + Ending);

        static Point? Mouse(double x, double y) => x < 0 ? null : new Point(x, y);
    }

    public Bitmap Read(string picture)
    {
        using var stream = GuideBook.Open(_folder + picture);
        return new Bitmap(stream);
    }
}
