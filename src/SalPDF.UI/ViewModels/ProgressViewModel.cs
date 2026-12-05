// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SalPDF.UI.Resources;

namespace SalPDF.UI.ViewModels;

/// <summary>
/// The progress window of a long operation (conversion, Create PDF): what is being done, to which file, how far it is
/// (or a moving bar while that is not known) and a Cancel button when the operation can stop.
/// </summary>
public sealed partial class ProgressViewModel : ObservableObject
{
    private readonly Action? _cancel;

    public ProgressViewModel(string title, string detail, Action? cancel)
    {
        Title = title;
        Detail = detail;
        _cancel = cancel;
    }

    public string Title { get; }

    [ObservableProperty]
    public partial string Detail { get; set; }

    /// <summary>0 … 1.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Percent), nameof(PercentText), nameof(IsIndeterminate))]
    public partial double Value { get; private set; }

    public double Percent => Value * 100;

    public string PercentText => IsIndeterminate ? "" : string.Format(CultureInfo.CurrentCulture, "{0:0} %", Percent);

    /// <summary>Nothing reported yet: the bar moves without a percentage.</summary>
    public bool IsIndeterminate => Value <= 0;

    public bool CanCancel => _cancel is not null;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CancelCommand))]
    public partial bool IsCancelling { get; private set; }

    public void Report(double value) => Value = Math.Clamp(value, 0, 1);

    private bool CanStop() => CanCancel && !IsCancelling;

    [RelayCommand(CanExecute = nameof(CanStop))]
    private void Cancel()
    {
        IsCancelling = true;
        Detail = Strings.Cancelling;
        _cancel?.Invoke();
    }
}
