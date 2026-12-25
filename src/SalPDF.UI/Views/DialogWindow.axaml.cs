// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.Input;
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
        HeaderIcon.Icon = IconFor(dialog);
        GuideHelp.Guide = Guide.GuideBook.For(dialog);
        if (GuideHelp.Guide is not null) KeyBindings.Add(new KeyBinding { Gesture = new KeyGesture(Key.F1), Command = new RelayCommand(GuideHelp.Open) });
        if (dialog is RestructureScanDialogViewModel) MaxWidth = 1040; // two pages side by side
        if (dialog is PrintDialogViewModel print)
        {
            MaxWidth = 780; // the options and the preview side by side
            Opened += (_, _) => print.OwnerHandle = TryGetPlatformHandle()?.Handle ?? 0;
            print.AcceptedBySystem += (_, _) => Close(true);
        }
        // Focus the first input of the dialog once its template is applied.
        Opened += (_, _) => Dispatcher.UIThread.Post(() =>
            this.GetVisualDescendants().OfType<TextBox>().FirstOrDefault(t => t.Name == "FirstInput")?.Focus(), DispatcherPriority.Loaded);
    }

    /// <summary>Whether it was accepted, for a dialog shown without an owner.</summary>
    public bool Accepted { get; private set; }

    /// <summary>The picture in the dialog's header.</summary>
    internal static Geometry IconFor(DialogViewModel dialog) => dialog switch
    {
        OpenPasswordDialogViewModel => Icons.Lock,
        PasswordSecurityDialogViewModel => Icons.Shield,
        WatermarkDialogViewModel => Icons.Watermark,
        MergeDialogViewModel => Icons.Combine,
        SplitDialogViewModel => Icons.Split,
        CompressDialogViewModel => Icons.Compress,
        ExtractTextDialogViewModel => Icons.ExtractText,
        EnhanceScanDialogViewModel => Icons.EnhanceScan,
        RestructureScanDialogViewModel => Icons.RestructureScan,
        AssistantSettingsDialogViewModel => Icons.Assistant,
        InsertDialogViewModel => Icons.Insert,
        RemoveBackgroundDialogViewModel => Icons.Images,
        ExtractDialogViewModel => Icons.Extract,
        RotatePagesDialogViewModel => Icons.RotatePages,
        UpdateDialogViewModel => Icons.Update,
        StoreMoveDialogViewModel => Icons.Update,
        OlderCopyDialogViewModel => Icons.Info,
        PrintDialogViewModel => Icons.Print,
        ConvertDialogViewModel { Target: ConvertTarget.Word } => Icons.Word,
        ConvertDialogViewModel { Target: ConvertTarget.PowerPoint } => Icons.PowerPoint,
        ConvertDialogViewModel { Target: ConvertTarget.Excel } => Icons.Excel,
        ConvertDialogViewModel => Icons.Images,
        EbookPdfDialogViewModel or PdfToEpubDialogViewModel => Icons.Ebook,
        _ => Icons.File,
    };

    private void OnAccept(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not DialogViewModel { CanAccept: true }) return;
        Accepted = true;
        Close(true);
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(false);
}
