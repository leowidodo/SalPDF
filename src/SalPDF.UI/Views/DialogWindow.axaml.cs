// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SalPDF.UI.ViewModels;

namespace SalPDF.UI.Views;

/// <summary>Hosts any <see cref="DialogViewModel"/>; the content comes from the window's data templates.</summary>
public sealed partial class DialogWindow : Window
{
    public DialogWindow() : this(new SplitDialogViewModel(1))
    {
    }

    public DialogWindow(DialogViewModel dialog)
    {
        DataContext = dialog;
        InitializeComponent();
        // Focus the first input of the dialog once its template is applied.
        Opened += (_, _) => Dispatcher.UIThread.Post(() =>
            this.GetVisualDescendants().OfType<TextBox>().FirstOrDefault(t => t.Name == "FirstInput")?.Focus(), DispatcherPriority.Loaded);
    }

    private void OnAccept(object? sender, RoutedEventArgs e)
    {
        if (DataContext is DialogViewModel { CanAccept: true }) Close(true);
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(false);
}
