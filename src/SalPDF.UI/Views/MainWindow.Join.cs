// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;
using SalPDF.UI.Services;

namespace SalPDF.UI.Views;

/// <summary>
/// Two windows become one: a window moved by its title bar onto the row of tabs of another SalPDF window and let go
/// there hands its documents over as tabs and closes.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>Every open main window, oldest first (UI thread only).</summary>
    private static readonly List<MainWindow> s_open = [];

    /// <summary>How far above and below the row of tabs a window may still be let go, in DIPs.</summary>
    private const double JoinMargin = 8;

    /// <summary>The window whose tabs this one is held over while it is moved.</summary>
    private MainWindow? _joinTarget;

    private void WatchForJoining()
    {
        Opened += (_, _) =>
        {
            s_open.Add(this);
            _viewModel.Services.WindowDrags.Watch(this, OnMoved, OnMoveEnded);
        };
        Closed += (_, _) =>
        {
            s_open.Remove(this);
            HoldOver(null);
            JoinHint.IsVisible = false;
        };
        Activated += (_, _) => _viewModel.HasOtherWindows = s_open.Any(w => w != this && CanJoin(w, this));
    }

    private void OnMoved(WindowDrag drag) =>
        HoldOver(s_open.FirstOrDefault(w => w != this && CanJoin(this, w) && w.IsOverTabs(drag.At) && drag.IsBeneath(w)));

    private void OnMoveEnded(bool dropped)
    {
        var target = _joinTarget;
        HoldOver(null);
        if (dropped && target is not null && CanJoin(this, target)) JoinInto(target);
    }

    /// <summary>Shows on both windows what letting go now does.</summary>
    private void HoldOver(MainWindow? target)
    {
        if (_joinTarget == target) return;
        if (_joinTarget is { } before) before.JoinHint.IsVisible = false;
        _joinTarget = target;
        JoinReleaseHint.IsVisible = target is not null;
        if (target is null || target.TabRow() is not { } row || target.JoinHint.GetVisualParent() is not Visual parent
            || target.TranslatePoint(row.Position, parent) is not { } at) return;
        target.JoinHint.Margin = new Thickness(at.X, at.Y, 0, 0);
        target.JoinHint.Width = row.Width;
        target.JoinHint.Height = row.Height;
        target.JoinHint.IsVisible = true;
    }

    /// <summary>
    /// A window without documents has nothing to hand over or no tabs to join; a running operation reports to the window
    /// it was started in; and a window with a dialog or a presentation open is not taken away from under it.
    /// </summary>
    private static bool CanJoin(MainWindow from, MainWindow into) =>
        from.IsFree() && into.IsFree() && into.WindowState != WindowState.Minimized;

    private bool IsFree() =>
        IsVisible && !_replaced && OwnedWindows.Count == 0 && _viewModel.Documents.Count > 0 && !_viewModel.Documents.Any(d => d.IsBusy);

    /// <summary>The whole row the tabs stand in, also right of the last tab, in this window's DIPs.</summary>
    private Rect? TabRow()
    {
        if (DocumentTabs.GetVisualDescendants().OfType<TabStripPanel>().FirstOrDefault() is not { } tabs
            || tabs.TranslatePoint(default, this) is not { } tabsAt || DocumentTabs.TranslatePoint(default, this) is not { } rowAt) return null;
        return new Rect(rowAt.X, tabsAt.Y, DocumentTabs.Bounds.Width, tabs.Bounds.Height);
    }

    private bool IsOverTabs(PixelPoint pointer) => TabRow() is { } row && row.Inflate(new Thickness(0, JoinMargin)).Contains(this.PointToClient(pointer));

    /// <summary>
    /// The same open documents go on as tabs of <paramref name="target"/>: unsaved changes, undo, page and zoom come
    /// along and nothing is asked. This window, empty then, closes.
    /// </summary>
    internal void JoinInto(MainWindow target)
    {
        var (documents, selected) = _viewModel.HandOver();
        Close();
        target._viewModel.AdoptAll(documents, selected);
        target.Activate();
    }

    public void JoinWindows()
    {
        foreach (var window in s_open.Where(w => w != this && CanJoin(w, this)).ToList()) window.JoinInto(this);
        _viewModel.HasOtherWindows = false;
    }
}
