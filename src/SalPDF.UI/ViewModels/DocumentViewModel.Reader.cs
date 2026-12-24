// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SalPDF.Core.Editing;
using SalPDF.Core.Reading;
using SalPDF.Core.Viewing;
using SalPDF.Engine;
using SalPDF.UI.Resources;
using SalPDF.UI.Services;

namespace SalPDF.UI.ViewModels;

/// <summary>An entry of the table of contents; <see cref="SourcePageIndex"/> is a page of the opened file (-1: none).</summary>
public sealed record OutlineEntryViewModel(string Title, int Level, int SourcePageIndex, double Y)
{
    public Thickness Indent => new(Math.Min(Level, 6) * 14, 0, 0, 0);

    public bool HasPage => SourcePageIndex >= 0;
}

/// <summary>
/// Reading an e-book (EPUB): it opens for reading (its text flows into pages, so page edits make no sense until it is
/// saved as a PDF), with a text size and a theme that lay it out again at the same place, a table of contents, and
/// the place where it was left remembered for next time. The table of contents works for PDF bookmarks too.
/// </summary>
public sealed partial class DocumentViewModel
{
    private PdfSource? _outlineSource;

    /// <summary>An e-book opened for reading (EPUB): its pages come from its text size and theme.</summary>
    public bool IsBook => Session.IsReflowable;

    /// <summary>False for an e-book: only saving it as a PDF makes its pages editable.</summary>
    public bool CanEdit => !Session.IsReflowable;

    public double ReaderFontSize => Session.Layout?.FontSize ?? ReadingLayout.DefaultFontSize;

    public string ReaderFontSizeLabel => string.Format(CultureInfo.CurrentCulture, Strings.TextSizeLabel, ReaderFontSize);

    public ReaderTheme ReaderTheme => ThemeOf(_owner.Settings.Current.Reader.Theme);

    public bool IsLightTheme => ReaderTheme == ReaderTheme.Light;

    public bool IsSepiaTheme => ReaderTheme == ReaderTheme.Sepia;

    public bool IsDarkTheme => ReaderTheme == ReaderTheme.Dark;

    /// <summary>The table of contents of the opened file.</summary>
    public ObservableCollection<OutlineEntryViewModel> Outline { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsContentsEmpty))]
    public partial bool HasOutline { get; private set; }

    public bool IsContentsPanel => ThumbnailsVisible && Panel == SidePanel.Contents;

    /// <summary>The contents panel shows, but the document has none: says so.</summary>
    public bool IsContentsEmpty => IsContentsPanel && !HasOutline;

    private static ReaderTheme ThemeOf(string? name) => Enum.TryParse<ReaderTheme>(name, out var theme) ? theme : ReaderTheme.Light;

    /// <summary>The session changed: an e-book saved as a PDF becomes editable, and its table of contents is the PDF's.</summary>
    private void OnReadingChanged()
    {
        OnPropertyChanged(nameof(IsBook));
        OnPropertyChanged(nameof(CanEdit));
        OnPropertyChanged(nameof(ReaderFontSize));
        OnPropertyChanged(nameof(ReaderFontSizeLabel));
        foreach (var command in new IRelayCommand[]
        {
            UseEditToolCommand, UseAreaToolCommand, RotateLeftCommand, RotateRightCommand, RotatePagesCommand, DuplicateCommand, InsertCommand, CopyPagesCommand, PastePagesCommand,
            CompressCommand, EnhanceScanCommand, RestructureScanCommand, WatermarkCommand, PasswordSecurityCommand, RestrictCommand, MoveUpCommand,
            MoveDownCommand, LargerTextCommand, SmallerTextCommand, SetReaderThemeCommand, NextReaderThemeCommand,
            SaveCommand, SaveAsCommand, ExtractCommand, SplitCommand, ConvertToEpubCommand,
        })
            command.NotifyCanExecuteChanged();
        if (MainSource() != _outlineSource) _ = LoadOutlineAsync();
    }

    /// <summary>The opened file as a source of pages (the outline's page numbers are its pages).</summary>
    private PdfSource? MainSource() =>
        Session.Pages.Select(p => p.Source).FirstOrDefault(s => SettingsStore.SamePath(s.Path, FilePath));

    private async Task LoadOutlineAsync()
    {
        var source = _outlineSource = MainSource();
        IReadOnlyList<OutlineItem> items = [];
        if (source is not null)
        {
            try { items = await Renderer.GetOutlineAsync(source); }
            catch (Exception ex) when (ex is PdfEngineException or ObjectDisposedException or IOException)
            {
                _owner.Log.Warn($"Table of contents of {ErrorReport.LogName(FileName)} could not be read: {ex.Message}");
            }
        }
        if (source != _outlineSource) return; // a newer load is on its way
        Outline.Clear();
        foreach (var item in items) Outline.Add(new OutlineEntryViewModel(item.Title, item.Level, item.PageIndex, item.Y));
        HasOutline = Outline.Count > 0;
    }

    /// <summary>Goes to an entry of the table of contents (where that page of the file is now, after page edits).</summary>
    public void ShowOutlineEntry(OutlineEntryViewModel entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (!entry.HasPage || _outlineSource is not { } source) return;
        var index = Pages.ToList().FindIndex(p => p.Page.Source == source && p.Page.SourcePageIndex == entry.SourcePageIndex);
        if (index < 0) return;
        var height = PageGeometry.Rotate(Pages[index].Size, -Pages[index].Page.Rotation).Height;
        GoToPage(index, height > 0 ? Math.Clamp(entry.Y / height, 0, 1) : 0);
    }

    [RelayCommand]
    private void ShowContents() => ShowPanel(nameof(SidePanel.Contents));

    private bool CanLargerText() => IsBook && ReadingLayout.Step(ReaderFontSize, +1) > ReaderFontSize;

    private bool CanSmallerText() => IsBook && ReadingLayout.Step(ReaderFontSize, -1) < ReaderFontSize;

    [RelayCommand(CanExecute = nameof(CanLargerText))]
    private Task LargerTextAsync() => LayOutAsync(ReadingLayout.Step(ReaderFontSize, +1), ReaderTheme);

    [RelayCommand(CanExecute = nameof(CanSmallerText))]
    private Task SmallerTextAsync() => LayOutAsync(ReadingLayout.Step(ReaderFontSize, -1), ReaderTheme);

    [RelayCommand(CanExecute = nameof(IsBook))]
    private Task SetReaderThemeAsync(string? theme) => LayOutAsync(ReaderFontSize, ThemeOf(theme));

    /// <summary>Light, sepia, dark, light, ...</summary>
    [RelayCommand(CanExecute = nameof(IsBook))]
    private Task NextReaderThemeAsync() => LayOutAsync(ReaderFontSize, (ReaderTheme)(((int)ReaderTheme + 1) % 3));

    /// <summary>Lays the book out with another text size or theme, at the same place, and keeps both for the next book.</summary>
    private async Task LayOutAsync(double fontSize, ReaderTheme theme)
    {
        if (!IsBook) return;
        var reader = _owner.Settings.Current.Reader;
        reader.FontSize = fontSize;
        reader.Theme = theme.ToString();
        _owner.Settings.Save();
        OnPropertyChanged(nameof(ReaderTheme));
        OnPropertyChanged(nameof(IsLightTheme));
        OnPropertyChanged(nameof(IsSepiaTheme));
        OnPropertyChanged(nameof(IsDarkTheme));
        var layout = ReadingLayout.Create(fontSize, theme);
        if (Session.Layout == layout) return;
        await RunAsync(Strings.StatusLayingOut, async (_, token) =>
        {
            long? place = CurrentPage is { } page ? await Renderer.MakeBookmarkAsync(page.Page, token) : null;
            await Session.RelayoutAsync(layout, token);
            if (place is { } mark && MainSource() is { } source)
            {
                var found = await Renderer.LookupBookmarkAsync(source, mark, token);
                if (found >= 0) GoToPage(found);
            }
            Status = string.Format(CultureInfo.CurrentCulture, Strings.StatusBookOpened, Pages.Count);
        });
    }

    /// <summary>Opens the book where it was left last time.</summary>
    internal async Task RestoreReadingPositionAsync()
    {
        if (!IsBook || MainSource() is not { } source
            || !_owner.Settings.Current.Reader.Positions.TryGetValue(Path.GetFullPath(FilePath), out var mark))
            return;
        try
        {
            var found = await Renderer.LookupBookmarkAsync(source, mark);
            if (found > 0) GoToPage(found);
        }
        catch (Exception ex) when (ex is PdfEngineException or ObjectDisposedException)
        {
        }
    }

    /// <summary>Remembers where the book is (closing it, closing SalPDF).</summary>
    private async Task SaveReadingPositionAsync()
    {
        if (!IsBook || CurrentPage is not { } page || string.IsNullOrEmpty(FilePath)) return;
        long mark;
        try { mark = await Renderer.MakeBookmarkAsync(page.Page); }
        catch (Exception ex) when (ex is PdfEngineException or ObjectDisposedException or IOException)
        {
            return;
        }
        var positions = _owner.Settings.Current.Reader.Positions;
        var key = Path.GetFullPath(FilePath);
        positions.Remove(key);
        positions[key] = mark;
        // The oldest places go first (a dictionary keeps the order things were added in, as long as nothing is removed
        // in between; close enough for a list of the last hundred books).
        foreach (var old in positions.Keys.Take(Math.Max(0, positions.Count - ReaderSettings.MaxPositions)).ToList()) positions.Remove(old);
        _owner.Settings.Save();
    }
}
