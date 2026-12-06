// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using SalPDF.UI.ViewModels;

namespace SalPDF.UI.Views;

/// <summary>The AI assistant's floating button (dragged anywhere over the pages; a click opens the panel) and panel.</summary>
public sealed partial class DocumentView
{
    internal const double FabSize = 48;
    private const double FabMargin = 20;
    private const double FabDragThreshold = 4;

    private (Point Start, double Left, double Top)? _fabPress;
    private bool _fabDragged;
    private AssistantViewModel? _assistant;

    private void InitializeAssistant()
    {
        AssistantFab.PointerPressed += OnFabPressed;
        AssistantFab.PointerMoved += OnFabMoved;
        AssistantFab.PointerReleased += OnFabReleased;
        AssistantFab.PointerCaptureLost += (_, _) => _fabPress = null;
        AssistantLayer.SizeChanged += (_, _) => PlaceFab();
    }

    private void AttachAssistant(DocumentViewModel? document)
    {
        if (_assistant is not null)
        {
            _assistant.Messages.CollectionChanged -= OnAssistantMessages;
            _assistant.PropertyChanged -= OnAssistantPropertyChanged;
        }
        _assistant = document?.Assistant;
        if (_assistant is null) return;
        _assistant.Messages.CollectionChanged += OnAssistantMessages;
        _assistant.PropertyChanged += OnAssistantPropertyChanged;
        PlaceFab();
    }

    private void OnAssistantMessages(object? sender, NotifyCollectionChangedEventArgs e) =>
        Dispatcher.UIThread.Post(() => AssistantScroll.ScrollToEnd(), DispatcherPriority.Background);

    private void OnAssistantPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AssistantViewModel.IsOpen) && _assistant is { IsOpen: true })
            Dispatcher.UIThread.Post(() => AssistantInput.Focus(), DispatcherPriority.Loaded);
        if (e.PropertyName == nameof(AssistantViewModel.IsOpen) && _assistant is { IsOpen: false }) PlaceFab();
    }

    /// <summary>The button where it was left (a share of the area, so it stays in place when the window is resized), or top right.</summary>
    private void PlaceFab()
    {
        var (width, height) = (AssistantLayer.Bounds.Width, AssistantLayer.Bounds.Height);
        if (width <= 0 || height <= 0) return;
        var (x, y) = _assistant?.ButtonPosition ?? (-1, -1);
        double left, top;
        if (x < 0 || y < 0)
        {
            left = width - FabSize - FabMargin;
            top = FabMargin;
        }
        else
        {
            left = x * (width - FabSize);
            top = y * (height - FabSize);
        }
        Canvas.SetLeft(AssistantFab, Math.Clamp(left, 0, Math.Max(0, width - FabSize)));
        Canvas.SetTop(AssistantFab, Math.Clamp(top, 0, Math.Max(0, height - FabSize)));
    }

    private void OnFabPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(AssistantFab).Properties.IsLeftButtonPressed) return;
        _fabPress = (e.GetPosition(AssistantLayer), Canvas.GetLeft(AssistantFab), Canvas.GetTop(AssistantFab));
        _fabDragged = false;
        e.Pointer.Capture(AssistantFab);
        e.Handled = true;
    }

    private void OnFabMoved(object? sender, PointerEventArgs e)
    {
        if (_fabPress is not { } press) return;
        var delta = e.GetPosition(AssistantLayer) - press.Start;
        if (!_fabDragged && Math.Abs(delta.X) < FabDragThreshold && Math.Abs(delta.Y) < FabDragThreshold) return;
        _fabDragged = true;
        AssistantFab.Cursor = new Cursor(StandardCursorType.SizeAll);
        var (width, height) = (AssistantLayer.Bounds.Width, AssistantLayer.Bounds.Height);
        Canvas.SetLeft(AssistantFab, Math.Clamp(press.Left + delta.X, 0, Math.Max(0, width - FabSize)));
        Canvas.SetTop(AssistantFab, Math.Clamp(press.Top + delta.Y, 0, Math.Max(0, height - FabSize)));
        e.Handled = true;
    }

    private void OnFabReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_fabPress is null) return;
        _fabPress = null;
        e.Pointer.Capture(null);
        AssistantFab.Cursor = new Cursor(StandardCursorType.Hand);
        e.Handled = true;
        if (_assistant is not { } assistant) return;
        if (_fabDragged)
        {
            var (width, height) = (AssistantLayer.Bounds.Width, AssistantLayer.Bounds.Height);
            assistant.SaveButtonPosition(
                width > FabSize ? Canvas.GetLeft(AssistantFab) / (width - FabSize) : 1,
                height > FabSize ? Canvas.GetTop(AssistantFab) / (height - FabSize) : 0);
        }
        else
        {
            assistant.ToggleCommand.Execute(null);
        }
    }
}
