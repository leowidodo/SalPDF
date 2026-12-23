// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SalPDF.UI.Services;
using SalPDF.UI.ViewModels;
using SalPDF.UI.Views;
using Xunit;
using static SalPDF.UI.Tests.TestSupport;

namespace SalPDF.UI.Tests;

/// <summary>Two windows become one: a window let go over the tabs of another one, or File › Join all windows.</summary>
public sealed class JoinWindowsTests
{
    /// <summary>Plays the OS: says where the user holds a window.</summary>
    private sealed class FakeDrags : IWindowDrags
    {
        private readonly Dictionary<Window, (Action<WindowDrag> Moved, Action<bool> Ended)> _watched = [];

        public void Watch(Window window, Action<WindowDrag> moved, Action<bool> ended) => _watched.Add(window, (moved, ended));

        public void Hold(Window window, PixelPoint at, Window? beneath) => _watched[window].Moved(new WindowDrag(at, w => w == beneath));

        public void LetGo(Window window, bool dropped = true)
        {
            _watched[window].Ended(dropped);
            Dispatcher.UIThread.RunJobs();
        }
    }

    private static async Task<(MainWindow Window, MainWindowViewModel ViewModel)> OpenAsync(TempFolder temp, FakeDrags drags, string name, int count,
        FakeInteractions? ui = null)
    {
        var (window, viewModel) = Show(() => new FakeEngine(6), ui, configure: s => s with { WindowDrags = drags });
        if (ui is null) viewModel.Interactions = window;
        for (var i = 0; i < count; i++) await viewModel.OpenPathAsync(temp.File($"{name}-{i}.pdf"));
        Dispatcher.UIThread.RunJobs();
        return (window, viewModel);
    }

    /// <summary>A screen point in the row of tabs, right of the last tab.</summary>
    private static PixelPoint OverTabs(MainWindow window, double down = 0.5)
    {
        var tabs = window.GetVisualDescendants().OfType<TabStripPanel>().Single();
        return window.PointToScreen(tabs.TranslatePoint(new Point(600, tabs.Bounds.Height * down), window)!.Value);
    }

    private static Border Hint(MainWindow window, string name) => window.GetVisualDescendants().OfType<Border>().Single(b => b.Name == name);

    [AvaloniaFact]
    public async Task WindowLetGoOverTheTabsOfAnother_BecomesTabsThere()
    {
        using var temp = new TempFolder();
        var drags = new FakeDrags();
        var (target, targetModel) = await OpenAsync(temp, drags, "left", 1);
        var (moved, movedModel) = await OpenAsync(temp, drags, "right", 2);
        var (left, right) = (targetModel.Documents[0], movedModel.Documents.ToArray());
        movedModel.SelectedDocument = right[0];
        await WaitUntilAsync(() => right[0].Pages[0].Image is not null, "the first page");
        right[0].RotateRightCommand.Execute(null);
        right[0].GoToPageNumber("4");
        await WaitUntilAsync(() => right[0].CurrentIndex == 3, "the fourth page");

        drags.Hold(moved, OverTabs(target), target);
        Assert.True(Hint(target, "JoinHint").IsVisible);
        Assert.True(Hint(moved, "JoinReleaseHint").IsVisible);
        Dispatcher.UIThread.RunJobs();
        Capture(target, "join-target");
        Capture(moved, "join-moved");
        drags.LetGo(moved);

        Assert.Equal([left, .. right], targetModel.Documents);
        Assert.Same(right[0], targetModel.SelectedDocument);
        Assert.All(right, d => Assert.Same(targetModel, d.Owner));
        Assert.False(moved.IsVisible);
        Assert.False(Hint(target, "JoinHint").IsVisible);
        // The same open document: its change, its undo and its place came along, and closing asked nothing.
        Assert.True(right[0].Session.IsModified);
        await WaitUntilAsync(() => right[0].Pages[3].Image is not null, "the page in the other window");
        Assert.Equal(3, right[0].CurrentIndex);
        Capture(target, "join-done");
        right[0].UndoCommand.Execute(null);
        Assert.False(right[0].Session.IsModified);
        right[0].GoToPageNumber("6");
        await WaitUntilAsync(() => right[0].Pages[5].Image is not null, "a page after the window it came from closed");
        target.Close();
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public async Task NothingIsJoined_UnlessLetGoOverTheTabs()
    {
        using var temp = new TempFolder();
        var drags = new FakeDrags();
        var (target, targetModel) = await OpenAsync(temp, drags, "left", 1);
        var (moved, movedModel) = await OpenAsync(temp, drags, "right", 1);
        void Unchanged()
        {
            Assert.Single(targetModel.Documents);
            Assert.Single(movedModel.Documents);
            Assert.True(moved.IsVisible);
            Assert.False(Hint(target, "JoinHint").IsVisible);
            Assert.False(Hint(moved, "JoinReleaseHint").IsVisible);
        }

        // Over the pages, not the tabs.
        drags.Hold(moved, OverTabs(target) + new PixelVector(0, 200), target);
        drags.LetGo(moved);
        Unchanged();
        // Over the tabs, and away again.
        drags.Hold(moved, OverTabs(target), target);
        drags.Hold(moved, OverTabs(target) + new PixelVector(0, 200), target);
        drags.LetGo(moved);
        Unchanged();
        // Another program's window lies over those tabs.
        drags.Hold(moved, OverTabs(target), null);
        drags.LetGo(moved);
        Unchanged();
        // Esc.
        drags.Hold(moved, OverTabs(target), target);
        drags.LetGo(moved, dropped: false);
        Unchanged();
        // The other window has a dialog open.
        var dialog = new Window();
        dialog.Show(target);
        drags.Hold(moved, OverTabs(target), target);
        drags.LetGo(moved);
        Unchanged();
        dialog.Close();
        target.Close();
        moved.Close();
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public async Task WindowWithoutDocuments_IsNotJoined()
    {
        using var temp = new TempFolder();
        var drags = new FakeDrags();
        var (target, targetModel) = await OpenAsync(temp, drags, "left", 1);
        var (empty, _) = await OpenAsync(temp, drags, "right", 0);
        drags.Hold(empty, OverTabs(target), target);
        Assert.False(Hint(empty, "JoinReleaseHint").IsVisible);
        drags.LetGo(empty);
        Assert.True(empty.IsVisible);
        Assert.Single(targetModel.Documents);
        target.Close();
        empty.Close();
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public async Task JoinAllWindows_BringsEveryDocumentToThisOne()
    {
        using var temp = new TempFolder();
        var drags = new FakeDrags();
        var (first, firstModel) = await OpenAsync(temp, drags, "a", 2);
        var (second, secondModel) = await OpenAsync(temp, drags, "b", 1);
        var (third, thirdModel) = await OpenAsync(temp, drags, "c", 1);
        var all = firstModel.Documents.Concat(secondModel.Documents).Concat(thirdModel.Documents).ToList();
        first.Activate();
        Dispatcher.UIThread.RunJobs();
        Assert.True(firstModel.JoinWindowsCommand.CanExecute(null));
        firstModel.JoinWindowsCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        // Windows that other tests left open in this process are joined too: they are none of this test's.
        Assert.Equal(all, firstModel.Documents.Where(d => d.FilePath.StartsWith(temp.Path, StringComparison.OrdinalIgnoreCase)));
        Assert.All(all, d => Assert.Same(firstModel, d.Owner));
        Assert.False(second.IsVisible);
        Assert.False(third.IsVisible);
        Assert.False(firstModel.JoinWindowsCommand.CanExecute(null));
        first.Close();
        Dispatcher.UIThread.RunJobs();
    }
}
