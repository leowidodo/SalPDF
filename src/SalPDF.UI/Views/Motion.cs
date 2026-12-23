// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace SalPDF.UI.Views;

/// <summary>
/// Moves controls smoothly to where they belong: each is drawn beside its place in the layout and closes in on it frame by
/// frame. A new goal on the way is simply taken up from where the control is, so nothing jumps. Only the drawing moves;
/// layout and data are already final.
/// </summary>
internal sealed class Motion(Visual owner)
{
    /// <summary>The time in which two thirds of the way are covered.</summary>
    private const double Pace = 0.06;

    /// <summary>Where a control is drawn relative to its place.</summary>
    public readonly record struct Pose(double X, double Y, double Scale = 1, double Opacity = 1)
    {
        public static Pose Home { get; } = new(0, 0);

        public bool IsNear(Pose other) => Math.Abs(X - other.X) < 0.4 && Math.Abs(Y - other.Y) < 0.4 && Math.Abs(Scale - other.Scale) < 0.004 && Math.Abs(Opacity - other.Opacity) < 0.02;

        public Pose Towards(Pose goal, double part) =>
            new(X + (goal.X - X) * part, Y + (goal.Y - Y) * part, Scale + (goal.Scale - Scale) * part, Opacity + (goal.Opacity - Opacity) * part);
    }

    private sealed class Item
    {
        public Pose Now { get; set; } = Pose.Home;
        public Pose Goal { get; set; } = Pose.Home;
        public Action? Arrived { get; set; }
        public MatrixTransform Transform { get; } = new();
    }

    private readonly Dictionary<Control, Item> _items = [];
    private TimeSpan? _last;
    private bool _running;

    /// <summary>After every frame in which something moved.</summary>
    public event Action? Moved;

    /// <summary>Whether everything is where it should be.</summary>
    public bool IsStill => _items.Values.All(i => i.Now == i.Goal);

    public Pose Of(Control control) => _items.TryGetValue(control, out var item) ? item.Now : Pose.Home;

    /// <summary>Moves the control to <paramref name="goal"/> from where it is, or from <paramref name="start"/>.</summary>
    public void Go(Control control, Pose goal, Pose? start = null, Action? arrived = null)
    {
        if (!_items.TryGetValue(control, out var item))
        {
            if (goal == Pose.Home && start is null)
            {
                arrived?.Invoke();
                return;
            }
            _items[control] = item = new Item();
        }
        if (start is { } from) item.Now = from;
        (item.Goal, item.Arrived) = (goal, arrived);
        Show(control, item);
        Run();
    }

    /// <summary>Puts the control at a pose at once.</summary>
    public void Set(Control control, Pose pose)
    {
        if (!_items.TryGetValue(control, out var item)) _items[control] = item = new Item();
        item.Now = item.Goal = pose;
        Show(control, item);
    }

    /// <summary>Back to its place at once (a container used for another page, a view taken away).</summary>
    public void Reset(Control control)
    {
        if (_items.Remove(control, out _)) Clear(control);
    }

    public void ResetAll()
    {
        foreach (var control in _items.Keys.ToList()) Reset(control);
    }

    private static void Clear(Control control)
    {
        control.RenderTransform = null;
        control.ClearValue(Visual.OpacityProperty);
        control.ClearValue(Visual.ZIndexProperty);
    }

    private static void Show(Control control, Item item)
    {
        var p = item.Now;
        item.Transform.Matrix = Matrix.CreateScale(p.Scale, p.Scale) * Matrix.CreateTranslation(p.X, p.Y);
        if (!ReferenceEquals(control.RenderTransform, item.Transform)) control.RenderTransform = item.Transform;
        control.Opacity = p.Opacity;
    }

    private void Run()
    {
        if (_running || TopLevel.GetTopLevel(owner) is not { } top) return;
        _running = true;
        _last = null;
        top.RequestAnimationFrame(Frame);
    }

    private void Frame(TimeSpan time)
    {
        _running = false;
        // The first frame only tells the time; after a pause the way goes on where it was.
        var passed = _last is { } last ? Math.Clamp((time - last).TotalSeconds, 0, 0.05) : 0.008;
        _last = time;
        var part = 1 - Math.Exp(-passed / Pace);
        List<Action>? arrived = null;
        foreach (var (control, item) in _items.ToList())
        {
            if (item.Now != item.Goal)
            {
                item.Now = item.Now.Towards(item.Goal, part);
                if (item.Now.IsNear(item.Goal)) item.Now = item.Goal;
                Show(control, item);
            }
            if (item.Now != item.Goal) continue;
            if (item.Arrived is { } done) (arrived ??= []).Add(done);
            item.Arrived = null;
            if (item.Goal != Pose.Home) continue;
            _items.Remove(control);
            Clear(control);
        }
        Moved?.Invoke();
        arrived?.ForEach(a => a());
        if (IsStill || TopLevel.GetTopLevel(owner) is not { } top) return;
        _running = true;
        top.RequestAnimationFrame(Frame);
    }
}
