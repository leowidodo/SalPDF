// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using SalPDF.UI.Resources;
using SalPDF.UI.ViewModels;

namespace SalPDF.UI.Views;

/// <summary>
/// A small window over the main window while a conversion runs (0.28 showed one too): the operation, the file, a
/// progress bar with the percentage, and Cancel. Closing it with the title bar cancels; it closes itself when the
/// operation ends.
/// </summary>
internal sealed class ProgressWindow : Window
{
    private readonly ProgressViewModel _progress;
    private bool _done;

    public ProgressWindow(ProgressViewModel progress)
    {
        _progress = progress;
        DataContext = progress;
        Title = progress.Title;
        Width = 440;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        CanMinimize = false;
        CanMaximize = false;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Icon = new WindowIcon(Avalonia.Platform.AssetLoader.Open(new Uri("avares://SalPDF.UI/Assets/salpdf.ico")));

        var bar = new ProgressBar { Minimum = 0, Maximum = 100, Height = 8, CornerRadius = new CornerRadius(4) };
        var detail = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 12.5 };
        detail.Classes.Add("muted");
        var percent = new TextBlock { VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeight.SemiBold };
        var cancel = new Button { Content = Strings.Cancel, IsVisible = progress.CanCancel, Command = progress.CancelCommand };
        cancel.Classes.Add("dlg");
        // Set here rather than with bindings by name, which need reflection the trimmed application lacks.
        void Show()
        {
            bar.Value = progress.Percent;
            bar.IsIndeterminate = progress.IsIndeterminate;
            detail.Text = progress.Detail;
            percent.Text = progress.PercentText;
        }
        void Changed(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (Avalonia.Threading.Dispatcher.UIThread.CheckAccess()) Show();
            else Avalonia.Threading.Dispatcher.UIThread.Post(Show);
        }
        Show();
        progress.PropertyChanged += Changed;
        Closed += (_, _) => progress.PropertyChanged -= Changed;
        this[!BackgroundProperty] = new DynamicResourceExtension("SurfaceBrush");
        Content = new StackPanel
        {
            Margin = new Thickness(24, 20),
            Spacing = 12,
            Children =
            {
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 12,
                    Children =
                    {
                        new Image { Source = (IImage?)Application.Current?.FindResource("Logo"), Width = 32, Height = 32 },
                        new TextBlock { Text = progress.Title, FontSize = 17, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center },
                    },
                },
                detail,
                bar,
                new DockPanel { Children = { DockRight(cancel), percent } },
            },
        };
    }

    private static Control DockRight(Control control)
    {
        DockPanel.SetDock(control, Dock.Right);
        return control;
    }

    /// <summary>The operation ended: close for good.</summary>
    public void Finish()
    {
        _done = true;
        Close();
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnClosing(e);
        if (_done) return;
        // The title bar's close button stops the operation; the window goes when it has.
        e.Cancel = true;
        if (_progress.CancelCommand.CanExecute(null)) _progress.CancelCommand.Execute(null);
    }
}
