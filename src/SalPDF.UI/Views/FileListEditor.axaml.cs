// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using Avalonia;
using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using SalPDF.UI.ViewModels;

namespace SalPDF.UI.Views;

/// <summary>
/// The files of a <see cref="FilesDialogViewModel"/>: dragged up and down into another order (or Alt+Up and Alt+Down),
/// Delete takes one out, and files dropped from Explorer are added.
/// </summary>
public sealed partial class FileListEditor : UserControl
{
    /// <summary>How far the pointer moves before a press becomes a drag, in DIPs.</summary>
    private const double DragStart = 5;

    /// <summary>Where the button went down on a file, and whether it is being dragged by now.</summary>
    private (Point At, bool Dragging)? _press;

    public static IValueConverter NameOf { get; } = new FuncValueConverter<string?, string?>(Path.GetFileName);

    /// <summary>The name of the folder a file is in: files of the same name can be told apart.</summary>
    public static IValueConverter FolderOf { get; } = new FuncValueConverter<string?, string?>(path => Path.GetFileName(Path.GetDirectoryName(path)));

    public FileListEditor()
    {
        InitializeComponent();
        const RoutingStrategies routes = RoutingStrategies.Tunnel | RoutingStrategies.Direct;
        FileList.AddHandler(PointerPressedEvent, OnPressed, RoutingStrategies.Bubble, handledEventsToo: true);
        FileList.AddHandler(PointerMovedEvent, OnMoved, routes, handledEventsToo: true);
        FileList.AddHandler(PointerReleasedEvent, OnReleased, routes, handledEventsToo: true);
        FileList.PointerCaptureLost += (_, _) => EndDrag();
        FileList.AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        FileList.AddHandler(DragDrop.DragOverEvent, OnFilesOver);
        FileList.AddHandler(DragDrop.DropEvent, OnFilesDropped);
    }

    private FilesDialogViewModel? Dialog => DataContext as FilesDialogViewModel;

    private void OnPressed(object? sender, PointerPressedEventArgs e)
    {
        // A finger scrolls the list.
        if (e.Pointer.Type == PointerType.Touch || !e.GetCurrentPoint(FileList).Properties.IsLeftButtonPressed ||
            (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true) is null) return;
        _press = (e.GetPosition(FileList), false);
    }

    /// <summary>The file in the hand changes places with those it passes.</summary>
    private void OnMoved(object? sender, PointerEventArgs e)
    {
        if (_press is not { } press || Dialog is not { SelectedIndex: >= 0 } dialog) return;
        var at = e.GetPosition(FileList);
        if (!press.Dragging)
        {
            if (Math.Abs(at.Y - press.At.Y) < DragStart) return;
            _press = press with { Dragging = true };
            e.Pointer.Capture(FileList);
            FileList.Cursor = new Cursor(StandardCursorType.SizeNorthSouth);
        }
        e.Handled = true;
        var target = Math.Clamp(PlaceAt(at.Y), 0, dialog.Files.Count - 1);
        if (target == dialog.SelectedIndex) return;
        dialog.Move(dialog.SelectedIndex, target);
        FileList.ScrollIntoView(target);
    }

    /// <summary>The place in the list at a height: above and below what is shown it is one further.</summary>
    private int PlaceAt(double y)
    {
        var shown = FileList.GetRealizedContainers()
            .Select(c => (Index: FileList.IndexFromContainer(c), Top: c.TranslatePoint(default, FileList)?.Y ?? 0, c.Bounds.Height))
            .Where(c => c.Index >= 0 && c.Top + c.Height > 0 && c.Top < FileList.Bounds.Height).OrderBy(c => c.Index).ToList();
        if (shown.Count == 0) return 0;
        if (y < shown[0].Top) return shown[0].Index - 1;
        foreach (var (index, top, height) in shown)
            if (y < top + height) return index;
        return shown[^1].Index + 1;
    }

    private void OnReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_press is { Dragging: true })
        {
            e.Pointer.Capture(null);
            e.Handled = true;
            FocusSelected(); // for the keys
        }
        EndDrag();
    }

    private void EndDrag()
    {
        if (_press is { Dragging: true }) FileList.Cursor = null;
        _press = null;
    }

    private void OnKey(object? sender, KeyEventArgs e)
    {
        if (Dialog is not { } dialog) return;
        var command = (e.Key, e.KeyModifiers) switch
        {
            (Key.Delete, KeyModifiers.None) => dialog.RemoveCommand,
            (Key.Up, KeyModifiers.Alt) => dialog.MoveUpCommand,
            (Key.Down, KeyModifiers.Alt) => dialog.MoveDownCommand,
            _ => null,
        };
        if (command is null) return;
        if (command.CanExecute(null)) command.Execute(null);
        FocusSelected();
        e.Handled = true;
    }

    /// <summary>A file that moved has a new row, which has not got the focus of the old one.</summary>
    private void FocusSelected()
    {
        FileList.UpdateLayout();
        (FileList.ContainerFromIndex(FileList.SelectedIndex) ?? FileList).Focus();
    }

    private static void OnFilesOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = e.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnFilesDropped(object? sender, DragEventArgs e)
    {
        e.Handled = true;
        Dialog?.Drop(e.DataTransfer.TryGetFiles()?.Select(f => f.TryGetLocalPath()).OfType<string>() ?? []);
    }
}
