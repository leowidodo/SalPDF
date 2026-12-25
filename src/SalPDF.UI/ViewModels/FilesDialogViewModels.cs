// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SalPDF.Core;
using SalPDF.UI.Resources;

namespace SalPDF.UI.ViewModels;

/// <summary>
/// A dialog about several files in an order: picked together or dropped from Explorer, put in order by name ("2" before
/// "10"), and dragged to another place. <paramref name="pick"/> asks for files, <paramref name="accepts"/> tells which
/// dropped files belong here (without it: PDF files).
/// </summary>
public abstract partial class FilesDialogViewModel(Func<Task<IReadOnlyList<string>>> pick, Func<string, bool>? accepts = null) : DialogViewModel
{
    private readonly Func<string, bool> _accepts = accepts ?? IsPdf;

    public ObservableCollection<string> Files { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RemoveCommand), nameof(MoveUpCommand), nameof(MoveDownCommand))]
    public partial int SelectedIndex { get; set; } = -1;

    internal static bool IsPdf(string path) => string.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase);

    /// <summary>New files go after those that are there, in order of their names.</summary>
    public void Add(IEnumerable<string> files)
    {
        foreach (var file in FileNames.InOrder(files)) Files.Add(file);
        Changed();
    }

    /// <summary>Files dropped on the list; those that do not belong here are left out.</summary>
    public void Drop(IEnumerable<string> files) => Add(files.Where(_accepts));

    [RelayCommand]
    private async Task AddAsync() => Add(await pick());

    private bool HasSelection() => SelectedIndex >= 0 && SelectedIndex < Files.Count;

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void Remove()
    {
        var index = SelectedIndex;
        Files.RemoveAt(index);
        SelectedIndex = Math.Min(index, Files.Count - 1); // Delete again takes the next one
        Changed();
    }

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void MoveUp() => MoveSelected(-1);

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void MoveDown() => MoveSelected(1);

    private void MoveSelected(int offset)
    {
        var target = SelectedIndex + offset;
        if (target >= 0 && target < Files.Count) Move(SelectedIndex, target);
    }

    /// <summary>Puts the file at <paramref name="from"/> at <paramref name="to"/>, where it stays selected.</summary>
    public void Move(int from, int to)
    {
        if (from == to) return;
        Files.Move(from, to);
        SelectedIndex = to;
        Arranged();
    }

    private bool HasSeveral() => Files.Count > 1;

    /// <summary>The whole list in order of the names.</summary>
    [RelayCommand(CanExecute = nameof(HasSeveral))]
    private void SortByName()
    {
        var sorted = FileNames.InOrder(Files);
        for (var i = 0; i < sorted.Count; i++)
        {
            var from = i;
            while (Files[from] != sorted[i]) from++;
            if (from != i) Files.Move(from, i);
        }
    }

    /// <summary>The user put a file somewhere else than its name says.</summary>
    protected virtual void Arranged()
    {
    }

    private void Changed()
    {
        SortByNameCommand.NotifyCanExecuteChanged();
        RemoveCommand.NotifyCanExecuteChanged();
        Revalidate();
    }
}

/// <summary>Merge an ordered list of PDFs into one new file (0.28 Combine Files).</summary>
public sealed partial class MergeDialogViewModel : FilesDialogViewModel
{
    private bool _arranged;

    public MergeDialogViewModel(Func<Task<IReadOnlyList<string>>> pick, IEnumerable<string> initial, Func<string, bool>? accepts = null)
        : base(pick, accepts) => Add(initial);

    public override string Title => Strings.MergeTitle;

    public override string AcceptText => Strings.Merge;

    public override string? Problem => Files.Count < 2 ? Strings.MergeNeedsTwo : null;

    protected override void Arranged() => _arranged = true;

    /// <summary>
    /// Files of one selection in Explorer, which arrive one by one in any order: they are put in order of their names, as
    /// long as the user has not changed the order.
    /// </summary>
    public void Arrive(IEnumerable<string> files)
    {
        Drop(files);
        if (!_arranged) SortByNameCommand.Execute(null);
    }
}

public enum InsertPosition
{
    Before,
    After,
    End,
}

/// <summary>Insert other PDFs before or after the current page, or at the end (0.28 Insert PDF).</summary>
public sealed partial class InsertDialogViewModel : FilesDialogViewModel
{
    public InsertDialogViewModel(Func<Task<IReadOnlyList<string>>> pick, IEnumerable<string> initial) : base(pick) => Add(initial);

    public override string Title => Strings.InsertTitle;

    public override string AcceptText => Strings.Insert;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBefore), nameof(IsAfter), nameof(IsEnd))]
    public partial InsertPosition Position { get; set; } = InsertPosition.After;

    public bool IsBefore { get => Position == InsertPosition.Before; set { if (value) Position = InsertPosition.Before; } }
    public bool IsAfter { get => Position == InsertPosition.After; set { if (value) Position = InsertPosition.After; } }
    public bool IsEnd { get => Position == InsertPosition.End; set { if (value) Position = InsertPosition.End; } }

    public override string? Problem => Files.Count == 0 ? Strings.InsertChooseFile : null;
}
