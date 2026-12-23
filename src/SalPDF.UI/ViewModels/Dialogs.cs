// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SalPDF.Conversion;
using SalPDF.Core;
using SalPDF.Core.Editing;
using SalPDF.Core.Imaging;
using SalPDF.Core.Reading;
using SalPDF.Engine;
using SalPDF.UI.Resources;
using SalPDF.UI.Services;

namespace SalPDF.UI.ViewModels;

/// <summary>Base of every dialog: a title, an accept rule and the texts of its buttons.</summary>
public abstract partial class DialogViewModel : ObservableObject
{
    public abstract string Title { get; }

    public virtual string AcceptText => Strings.Ok;

    public virtual string CancelText => Strings.Cancel;

    /// <summary>Why the dialog cannot be accepted yet, or <c>null</c> when it can.</summary>
    public virtual string? Problem => null;

    public bool CanAccept => Problem is null;

    /// <summary>Re-evaluates <see cref="Problem"/> and <see cref="CanAccept"/> after an input changed.</summary>
    protected void Revalidate()
    {
        OnPropertyChanged(nameof(Problem));
        OnPropertyChanged(nameof(CanAccept));
    }
}

/// <summary>Asks for the password of an encrypted file before opening it (or, with <paramref name="prompt"/>, another password of it).</summary>
public sealed partial class OpenPasswordDialogViewModel(string fileName, bool retry, string? prompt = null, string? title = null) : DialogViewModel
{
    public override string Title => title ?? Strings.PasswordTitle;

    public override string AcceptText => Strings.Unlock;

    public string Prompt { get; } = prompt ?? string.Format(CultureInfo.CurrentCulture, retry ? Strings.PasswordWrongFile : Strings.PasswordPromptFile, fileName);

    [ObservableProperty]
    public partial string Password { get; set; } = "";

    public override string? Problem => Password.Length == 0 ? "" : null;

    partial void OnPasswordChanged(string value) => Revalidate();
}

/// <summary>
/// Sets the AES-256 open password applied when saving (0.28 Password Security), or, with <c>restriction</c>, what the
/// saved file forbids (copying, printing) and the permissions password that lifts it.
/// </summary>
public sealed partial class PasswordSecurityDialogViewModel(bool restriction = false) : DialogViewModel
{
    public override string Title => IsRestriction ? Strings.RestrictTitle : Strings.PasswordSecurity;

    public bool IsRestriction { get; } = restriction;

    public string Explanation { get; } = string.Format(CultureInfo.CurrentCulture,
        restriction ? Strings.RestrictExplanation : Strings.PasswordSecurityExplanation, PasswordPolicy.MinimumLength);

    public string PasswordLabel => IsRestriction ? Strings.PermissionsPassword : Strings.NewPassword;

    [ObservableProperty]
    public partial bool ForbidCopy { get; set; } = true;

    [ObservableProperty]
    public partial bool ForbidPrint { get; set; } = true;

    /// <summary>What the saved file still allows: everything the boxes do not forbid.</summary>
    public PdfPermissions Allowed => PdfPermissions.All
        & ~(ForbidCopy ? PdfPermissions.Copy : PdfPermissions.None)
        & ~(ForbidPrint ? PdfPermissions.Print : PdfPermissions.None);

    partial void OnForbidCopyChanged(bool value) => Revalidate();

    partial void OnForbidPrintChanged(bool value) => Revalidate();

    [ObservableProperty]
    public partial string Password { get; set; } = "";

    [ObservableProperty]
    public partial string Confirmation { get; set; } = "";

    public override string? Problem => IsRestriction && !ForbidCopy && !ForbidPrint ? Strings.RestrictChooseOne : PasswordPolicy.Check(Password) switch
    {
        PasswordProblem.None when Password != Confirmation => Confirmation.Length == 0 ? "" : Strings.PasswordMismatch,
        PasswordProblem.None => null,
        PasswordProblem.TooShort => string.Format(CultureInfo.CurrentCulture, Strings.PasswordTooShort, PasswordPolicy.MinimumLength),
        PasswordProblem.TooLong => Strings.PasswordTooLong,
        _ => Password.Length == 0 ? "" : Strings.PasswordInvalid,
    };

    /// <summary>Shows the typed passwords in plain text (the eye button).</summary>
    [ObservableProperty]
    public partial bool RevealPassword { get; set; }

    public PasswordStrength Strength => PasswordPolicy.Estimate(Password);

    /// <summary>0–4 filled segments of the strength bar.</summary>
    public int StrengthLevel => (int)Strength;

    public bool Bar1 => StrengthLevel >= 1;
    public bool Bar2 => StrengthLevel >= 2;
    public bool Bar3 => StrengthLevel >= 3;
    public bool Bar4 => StrengthLevel >= 4;

    /// <summary>Red, amber, green, dark green.</summary>
    public IBrush StrengthBrush => Strength switch
    {
        PasswordStrength.Weak => s_weak,
        PasswordStrength.Fair => s_fair,
        PasswordStrength.Strong => s_strong,
        _ => s_veryStrong,
    };

    private static readonly IBrush s_weak = new ImmutableSolidColorBrush(Color.Parse("#D32F2F"));
    private static readonly IBrush s_fair = new ImmutableSolidColorBrush(Color.Parse("#E08600"));
    private static readonly IBrush s_strong = new ImmutableSolidColorBrush(Color.Parse("#22A06B"));
    private static readonly IBrush s_veryStrong = new ImmutableSolidColorBrush(Color.Parse("#16803C"));

    public string StrengthText => Strength switch
    {
        PasswordStrength.Weak => Strings.StrengthWeak,
        PasswordStrength.Fair => Strings.StrengthFair,
        PasswordStrength.Strong => Strings.StrengthStrong,
        PasswordStrength.VeryStrong => Strings.StrengthVeryStrong,
        _ => "",
    };

    partial void OnPasswordChanged(string value)
    {
        Revalidate();
        foreach (var name in (string[])[nameof(Strength), nameof(StrengthLevel), nameof(StrengthText), nameof(StrengthBrush),
                     nameof(Bar1), nameof(Bar2), nameof(Bar3), nameof(Bar4)])
            OnPropertyChanged(name);
    }

    partial void OnConfirmationChanged(string value) => Revalidate();
}

public enum PageScope
{
    All,
    Current,
    Range,
}

/// <summary>Which pages an operation applies to: all, the current one, or a range such as <c>1-3, 7</c>.</summary>
public sealed partial class PageScopeViewModel : ObservableObject
{
    private readonly int _pageCount;
    private readonly int _current;

    public PageScopeViewModel(int pageCount, int current, PageScope initial = PageScope.All, IReadOnlyList<int>? selected = null)
    {
        _pageCount = pageCount;
        _current = current;
        Scope = initial;
        if (selected is { Count: > 1 })
        {
            Scope = PageScope.Range;
            RangeText = string.Join(", ", selected.Select(i => (i + 1).ToString(CultureInfo.InvariantCulture)));
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAll), nameof(IsCurrent), nameof(IsRange), nameof(Problem))]
    public partial PageScope Scope { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Problem))]
    public partial string RangeText { get; set; } = "";

    public bool IsAll { get => Scope == PageScope.All; set { if (value) Scope = PageScope.All; } }
    public bool IsCurrent { get => Scope == PageScope.Current; set { if (value) Scope = PageScope.Current; } }
    public bool IsRange { get => Scope == PageScope.Range; set { if (value) Scope = PageScope.Range; } }

    public string? Problem => Scope == PageScope.Range && TryIndices(out _) is false ? Strings.RangeInvalid : null;

    /// <summary>Zero-based page indices in document order.</summary>
    public IReadOnlyList<int> Indices() => TryIndices(out var indices) ? indices : throw new InvalidOperationException(Problem);

    private bool TryIndices(out IReadOnlyList<int> indices)
    {
        indices = Scope switch
        {
            PageScope.All => [.. Enumerable.Range(0, _pageCount)],
            PageScope.Current => [_current],
            _ => [],
        };
        if (Scope != PageScope.Range) return true;
        try
        {
            indices = [.. PageRangeParser.ParseGroups(RangeText, _pageCount).SelectMany(g => g).Distinct().Order()];
            return indices.Count > 0;
        }
        catch (FormatException)
        {
            return false;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }
}

public sealed record Choice<T>(T Value, string Label)
{
    public override string ToString() => Label;
}

/// <summary>A text watermark (0.28 Add Watermark): text, look, position and pages.</summary>
public sealed partial class WatermarkDialogViewModel : DialogViewModel
{
    public WatermarkDialogViewModel(int pageCount, int current)
    {
        Pages = new PageScopeViewModel(pageCount, current);
        Pages.PropertyChanged += (_, _) => Revalidate();
        Position = Positions[0];
        Color = Colors[0];
    }

    public override string Title => Strings.AddWatermark;

    public PageScopeViewModel Pages { get; }

    [ObservableProperty]
    public partial string Text { get; set; } = Strings.WatermarkDefaultText;

    [ObservableProperty]
    public partial double FontSize { get; set; } = 48;

    [ObservableProperty]
    public partial double OpacityPercent { get; set; } = 30;

    [ObservableProperty]
    public partial double Rotation { get; set; } = -45;

    [ObservableProperty]
    public partial Choice<WatermarkPosition> Position { get; set; }

    [ObservableProperty]
    public partial Choice<PdfColor> Color { get; set; }

    /// <summary>0.28 behaviour: the page becomes an image so the watermark cannot be removed as an object.</summary>
    [ObservableProperty]
    public partial bool Flatten { get; set; } = true;

    /// <summary>The text repeated over the whole page (the position is then not used).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UsesPosition))]
    public partial bool Tiled { get; set; }

    /// <summary>One copy at <see cref="Position"/>: the first choice of the layout, and the one chosen at the start.</summary>
    public bool UsesPosition { get => !Tiled; set => Tiled = !value; }

    public IReadOnlyList<Choice<WatermarkPosition>> Positions { get; } =
    [
        new(WatermarkPosition.Center, Strings.PositionCenter),
        new(WatermarkPosition.TopLeft, Strings.PositionTopLeft),
        new(WatermarkPosition.TopRight, Strings.PositionTopRight),
        new(WatermarkPosition.BottomLeft, Strings.PositionBottomLeft),
        new(WatermarkPosition.BottomRight, Strings.PositionBottomRight),
    ];

    public IReadOnlyList<Choice<PdfColor>> Colors { get; } =
    [
        new(new PdfColor(128, 128, 128), Strings.ColorGrey),
        new(new PdfColor(200, 30, 30), Strings.ColorRed),
        new(new PdfColor(30, 80, 200), Strings.ColorBlue),
        new(new PdfColor(0, 0, 0), Strings.ColorBlack),
    ];

    public override string? Problem => Text.Trim().Length == 0 ? Strings.WatermarkTextRequired : Pages.Problem;

    partial void OnTextChanged(string value) => Revalidate();

    public TextWatermark Build() => new(Text.Trim())
    {
        FontSize = Math.Clamp(FontSize, 6, 400),
        Opacity = Math.Clamp(OpacityPercent / 100, 0.05, 1),
        Rotation = Rotation,
        Position = Position.Value,
        Color = Color.Value,
        Flatten = Flatten,
        Tiled = Tiled,
    };
}

/// <summary>Merge an ordered list of PDFs into one new file (0.28 Combine Files).</summary>
public sealed partial class MergeDialogViewModel : DialogViewModel
{
    private readonly Func<Task<IReadOnlyList<string>>> _pick;

    public MergeDialogViewModel(Func<Task<IReadOnlyList<string>>> pick, IEnumerable<string> initial)
    {
        _pick = pick;
        foreach (var file in initial) Files.Add(file);
        Files.CollectionChanged += (_, _) => Revalidate();
    }

    public override string Title => Strings.MergeTitle;

    public override string AcceptText => Strings.Merge;

    public ObservableCollection<string> Files { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RemoveCommand), nameof(MoveUpCommand), nameof(MoveDownCommand))]
    public partial int SelectedIndex { get; set; } = -1;

    public override string? Problem => Files.Count < 2 ? Strings.MergeNeedsTwo : null;

    [RelayCommand]
    private async Task AddAsync()
    {
        foreach (var file in await _pick()) Files.Add(file);
    }

    private bool HasSelection() => SelectedIndex >= 0 && SelectedIndex < Files.Count;

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void Remove() => Files.RemoveAt(SelectedIndex);

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void MoveUp() => MoveSelected(-1);

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void MoveDown() => MoveSelected(1);

    private void MoveSelected(int offset)
    {
        var target = SelectedIndex + offset;
        if (target < 0 || target >= Files.Count) return;
        Files.Move(SelectedIndex, target);
        SelectedIndex = target;
    }
}

/// <summary>Split into one file per page or per range such as <c>1-3, 4-7</c> (0.28 Split PDF).</summary>
public sealed partial class SplitDialogViewModel(int pageCount) : DialogViewModel
{
    public override string Title => Strings.SplitTitle;

    public override string AcceptText => Strings.Split;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ByRanges))]
    public partial bool EveryPage { get; set; } = true;

    public bool ByRanges { get => !EveryPage; set => EveryPage = !value; }

    [ObservableProperty]
    public partial string RangesText { get; set; } = "";

    public override string? Problem => EveryPage ? null : Groups() is null ? Strings.RangeInvalid : null;

    partial void OnEveryPageChanged(bool value) => Revalidate();

    partial void OnRangesTextChanged(string value) => Revalidate();

    public IReadOnlyList<IReadOnlyList<int>>? Groups()
    {
        try
        {
            var groups = PageRangeParser.ParseGroups(RangesText, pageCount);
            return groups.Count > 0 ? groups : null;
        }
        catch (FormatException)
        {
            return null;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }
}

public enum InsertPosition
{
    Before,
    After,
    End,
}

/// <summary>Insert another PDF before or after the current page, or at the end (0.28 Insert PDF).</summary>
public sealed partial class InsertDialogViewModel(Func<Task<IReadOnlyList<string>>> pick) : DialogViewModel
{
    public override string Title => Strings.InsertTitle;

    public override string AcceptText => Strings.Insert;

    [ObservableProperty]
    public partial string? FilePath { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBefore), nameof(IsAfter), nameof(IsEnd))]
    public partial InsertPosition Position { get; set; } = InsertPosition.After;

    public bool IsBefore { get => Position == InsertPosition.Before; set { if (value) Position = InsertPosition.Before; } }
    public bool IsAfter { get => Position == InsertPosition.After; set { if (value) Position = InsertPosition.After; } }
    public bool IsEnd { get => Position == InsertPosition.End; set { if (value) Position = InsertPosition.End; } }

    public override string? Problem => FilePath is null ? Strings.InsertChooseFile : null;

    partial void OnFilePathChanged(string? value) => Revalidate();

    [RelayCommand]
    private async Task BrowseAsync()
    {
        var files = await pick();
        if (files.Count > 0) FilePath = files[0];
    }
}

/// <summary>Extract pages into a new file (0.28 Extract).</summary>
public sealed partial class ExtractDialogViewModel : DialogViewModel
{
    public ExtractDialogViewModel(int pageCount, int current, IReadOnlyList<int> selected)
    {
        Pages = new PageScopeViewModel(pageCount, current, PageScope.Current, selected);
        Pages.PropertyChanged += (_, _) => Revalidate();
    }

    public override string Title => Strings.ExtractTitle;

    public override string AcceptText => Strings.Extract;

    public PageScopeViewModel Pages { get; }

    public override string? Problem => Pages.Problem;
}

/// <summary>A new version is there: what is new in it, install it or not, and whether this window comes up by itself at every start.</summary>
public sealed partial class UpdateDialogViewModel(string message, bool showAtStart, IReadOnlyList<string>? news = null) : DialogViewModel
{
    public override string Title => Strings.UpdateTitle;

    public override string AcceptText => Strings.UpdateInstall;

    public override string CancelText => Strings.UpdateLater;

    public string Message { get; } = message;

    /// <summary>What is new, in a few short points; empty when the package says nothing.</summary>
    public IReadOnlyList<string> News { get; } = news ?? [];

    public bool HasNews => News.Count > 0;

    [ObservableProperty]
    public partial bool ShowAtStart { get; set; } = showAtStart;
}

/// <summary>Turn all pages or some of them, to the left, to the right or upside down.</summary>
public sealed partial class RotatePagesDialogViewModel : DialogViewModel
{
    public RotatePagesDialogViewModel(int pageCount, int current, IReadOnlyList<int> selected)
    {
        Pages = new PageScopeViewModel(pageCount, current, PageScope.All, selected);
        Pages.PropertyChanged += (_, _) => Revalidate();
        Direction = Directions[0];
    }

    public override string Title => Strings.RotatePagesTitle;

    public override string AcceptText => Strings.RotatePagesAccept;

    /// <summary>Degrees clockwise.</summary>
    public IReadOnlyList<Choice<int>> Directions { get; } =
        [new(90, $"{Strings.RotateRight} (90°)"), new(-90, $"{Strings.RotateLeft} (90°)"), new(180, Strings.RotateHalf)];

    [ObservableProperty]
    public partial Choice<int> Direction { get; set; }

    public PageScopeViewModel Pages { get; }

    public override string? Problem => Pages.Problem;
}

public enum ConvertTarget
{
    Word,
    PowerPoint,
    Excel,
    Png,
}

/// <summary>Pages and options of a conversion (0.28 Convert menu); Word also picks flowing or exact layout, Excel the
/// worksheet layout.</summary>
public sealed partial class ConvertDialogViewModel : DialogViewModel
{
    public ConvertDialogViewModel(ConvertTarget target, int pageCount, int current, IReadOnlyList<int> selected)
    {
        Target = target;
        Pages = new PageScopeViewModel(pageCount, current, PageScope.All, selected);
        Pages.PropertyChanged += (_, _) => Revalidate();
        ExcelLayout = ExcelLayouts[0];
        WordLayout = WordLayouts[0];
    }

    public ConvertTarget Target { get; }

    public override string Title => Target switch
    {
        ConvertTarget.Word => Strings.ConvertToWord,
        ConvertTarget.PowerPoint => Strings.ConvertToPowerPoint,
        ConvertTarget.Excel => Strings.ConvertToExcel,
        _ => Strings.ConvertToImages,
    };

    public override string AcceptText => Strings.Convert;

    public PageScopeViewModel Pages { get; }

    public bool IsExcel => Target == ConvertTarget.Excel;

    public bool IsWord => Target == ConvertTarget.Word;

    public IReadOnlyList<Choice<WordLayout>> WordLayouts { get; } =
    [
        new(Conversion.WordLayout.Flowing, Strings.WordFlowing),
        new(Conversion.WordLayout.Exact, Strings.WordExact),
    ];

    [ObservableProperty]
    public partial Choice<WordLayout> WordLayout { get; set; }

    public IReadOnlyList<Choice<ExcelLayout>> ExcelLayouts { get; } =
    [
        new(Conversion.ExcelLayout.DataTables, Strings.ExcelDataTables),
        new(Conversion.ExcelLayout.SingleWorksheet, Strings.ExcelSingleWorksheet),
        new(Conversion.ExcelLayout.OneWorksheetPerPage, Strings.ExcelOneWorksheetPerPage),
    ];

    [ObservableProperty]
    public partial Choice<ExcelLayout> ExcelLayout { get; set; }

    [ObservableProperty]
    public partial bool OpenWhenDone { get; set; } = true;

    public override string? Problem => Pages.Problem;
}

/// <summary>PDF → e-book: pages, what the book is called, and whether a cover and the pictures come along.</summary>
public sealed partial class PdfToEpubDialogViewModel : DialogViewModel
{
    public PdfToEpubDialogViewModel(int pageCount, int current, IReadOnlyList<int> selected, string bookTitle, string? author)
    {
        Pages = new PageScopeViewModel(pageCount, current, PageScope.All, selected);
        Pages.PropertyChanged += (_, _) => Revalidate();
        BookTitle = bookTitle;
        Author = author ?? "";
        Language = Languages[0];
    }

    public override string Title => Strings.PdfToEpubTitle;

    public override string AcceptText => Strings.Convert;

    public PageScopeViewModel Pages { get; }

    [ObservableProperty]
    public partial string BookTitle { get; set; }

    [ObservableProperty]
    public partial string Author { get; set; }

    /// <summary>The language e-book programs read aloud and cut words in; found from the text unless chosen.</summary>
    public IReadOnlyList<Choice<string?>> Languages { get; } =
        [new(null, Strings.EpubLanguageAuto), .. MainWindowViewModel.UiLanguages.Select(language => new Choice<string?>(language.Code, language.Name))];

    [ObservableProperty]
    public partial Choice<string?> Language { get; set; }

    [ObservableProperty]
    public partial bool Cover { get; set; } = true;

    [ObservableProperty]
    public partial bool Pictures { get; set; } = true;

    [ObservableProperty]
    public partial bool OpenWhenDone { get; set; } = true;

    public override string? Problem => Pages.Problem ?? (string.IsNullOrWhiteSpace(BookTitle) ? Strings.EpubTitleMissing : null);

    partial void OnBookTitleChanged(string value) => Revalidate();

    public Conversion.Epub.EpubOptions Options => new()
    {
        Title = BookTitle.Trim(),
        Author = string.IsNullOrWhiteSpace(Author) ? null : Author.Trim(),
        Language = Language.Value,
        Cover = Cover,
        Pictures = Pictures,
    };
}

/// <summary>E-book → PDF: paper, margins, text size, and whether the contents and links come along.</summary>
public sealed partial class EbookPdfDialogViewModel : DialogViewModel
{
    public EbookPdfDialogViewModel(string fileName, double fontSize)
    {
        FileName = fileName;
        PageSize = PageSizes[0];
        Margin = Margins[1];
        FontSize = FontSizes.FirstOrDefault(s => Math.Abs(s - fontSize) < 0.01, ReadingLayout.DefaultFontSize);
    }

    public string FileName { get; }

    public override string Title => Strings.EbookToPdfTitle;

    public override string AcceptText => Strings.Convert;

    public IReadOnlyList<Choice<EbookPageSize>> PageSizes { get; } =
    [
        new(EbookPageSize.A5, Strings.PaperA5),
        new(EbookPageSize.A4, Strings.PaperA4),
        new(EbookPageSize.Letter, Strings.PaperLetter),
        new(EbookPageSize.Book, Strings.PaperBook),
    ];

    [ObservableProperty]
    public partial Choice<EbookPageSize> PageSize { get; set; }

    public IReadOnlyList<Choice<EbookMargin>> Margins { get; } =
    [
        new(EbookMargin.Narrow, Strings.MarginNarrow),
        new(EbookMargin.Normal, Strings.MarginNormal),
        new(EbookMargin.Wide, Strings.MarginWide),
    ];

    [ObservableProperty]
    public partial Choice<EbookMargin> Margin { get; set; }

    public IReadOnlyList<double> FontSizes { get; } = ReadingLayout.FontSizes;

    [ObservableProperty]
    public partial double FontSize { get; set; }

    [ObservableProperty]
    public partial bool Bookmarks { get; set; } = true;

    [ObservableProperty]
    public partial bool Links { get; set; } = true;

    [ObservableProperty]
    public partial bool OpenWhenDone { get; set; } = true;

    public EbookPdfOptions Options => new()
    {
        PageSize = PageSize.Value,
        Margin = Margin.Value,
        FontSize = FontSize,
        Bookmarks = Bookmarks,
        Links = Links,
    };
}

/// <summary>"Extract text": pages, file format (JSON, Markdown, text) and how scanned pages are read.</summary>
public sealed partial class ExtractTextDialogViewModel : DialogViewModel
{
    public ExtractTextDialogViewModel(int pageCount, int current, IReadOnlyList<int> selected, bool ocrAvailable)
    {
        Pages = new PageScopeViewModel(pageCount, current, PageScope.All, selected);
        Pages.PropertyChanged += (_, _) => Revalidate();
        OcrAvailable = ocrAvailable;
        Ocr = OcrModes[ocrAvailable ? 0 : 2];
    }

    public override string Title => Strings.ExtractText;

    public override string AcceptText => Strings.ExtractTextAccept;

    public PageScopeViewModel Pages { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsJson), nameof(IsMarkdown), nameof(IsPlainText))]
    public partial Conversion.Text.TextExtractFormat Format { get; set; } = Conversion.Text.TextExtractFormat.Json;

    public bool IsJson { get => Format == Conversion.Text.TextExtractFormat.Json; set { if (value) Format = Conversion.Text.TextExtractFormat.Json; } }

    public bool IsMarkdown { get => Format == Conversion.Text.TextExtractFormat.Markdown; set { if (value) Format = Conversion.Text.TextExtractFormat.Markdown; } }

    public bool IsPlainText { get => Format == Conversion.Text.TextExtractFormat.PlainText; set { if (value) Format = Conversion.Text.TextExtractFormat.PlainText; } }

    public bool OcrAvailable { get; }

    public bool OcrMissing => !OcrAvailable;

    public IReadOnlyList<Choice<Conversion.Text.OcrMode>> OcrModes { get; } =
    [
        new(Conversion.Text.OcrMode.Auto, Strings.ExtractOcrAuto),
        new(Conversion.Text.OcrMode.Always, Strings.ExtractOcrAlways),
        new(Conversion.Text.OcrMode.Never, Strings.ExtractOcrNever),
    ];

    [ObservableProperty]
    public partial Choice<Conversion.Text.OcrMode> Ocr { get; set; }

    [ObservableProperty]
    public partial bool OpenWhenDone { get; set; } = true;

    public override string? Problem => Pages.Problem;
}

/// <summary>Printer, copies, pages and scaling (decision Q9: own dialog, OS spooler).</summary>
public sealed partial class PrintDialogViewModel : DialogViewModel
{
    private readonly IPrintService? _printing;
    private readonly Dictionary<string, PrinterSetup> _setups;

    /// <param name="printing">Shows the printer's own properties, where the OS has them.</param>
    /// <param name="setups">What was chosen in the printers' properties before (this document's last print).</param>
    public PrintDialogViewModel(IReadOnlyList<PrinterInfo> printers, int pageCount, int current,
        IPrintService? printing = null, IReadOnlyDictionary<string, PrinterSetup>? setups = null)
    {
        _printing = printing;
        _setups = setups is null ? [] : new Dictionary<string, PrinterSetup>(setups);
        Printers = printers;
        Printer = printers.FirstOrDefault(p => p.IsDefault) ?? (printers.Count > 0 ? printers[0] : null);
        Pages = new PageScopeViewModel(pageCount, current);
        Pages.PropertyChanged += (_, _) => Revalidate();
    }

    public override string Title => Strings.Print;

    public override string AcceptText => Strings.Print;

    public IReadOnlyList<PrinterInfo> Printers { get; }

    [ObservableProperty]
    public partial PrinterInfo? Printer { get; set; }

    [ObservableProperty]
    public partial decimal Copies { get; set; } = 1;

    [ObservableProperty]
    public partial bool FitToPage { get; set; } = true;

    public PageScopeViewModel Pages { get; }

    public override string? Problem => Printer is null ? Strings.PrintNoPrinter : Pages.Problem;

    partial void OnPrinterChanged(PrinterInfo? value)
    {
        PropertiesProblem = null;
        OnPropertyChanged(nameof(HasSetup));
        PropertiesCommand.NotifyCanExecuteChanged();
        Revalidate();
    }

    /// <summary>The dialog's window for the OS, set by the view: the printer's window opens over it.</summary>
    public nint OwnerHandle { get; set; }

    public bool HasProperties => _printing?.HasProperties == true;

    /// <summary>What was chosen in the properties of each printer; empty for printers left at their defaults.</summary>
    public IReadOnlyDictionary<string, PrinterSetup> Setups => _setups;

    /// <summary>The chosen printer's own settings for this print, or <c>null</c> for its defaults.</summary>
    public PrinterSetup? Setup => Printer is { } p ? _setups.GetValueOrDefault(p.Name) : null;

    public bool HasSetup => Setup is not null;

    /// <summary>Why the printer's properties could not be shown.</summary>
    [ObservableProperty]
    public partial string? PropertiesProblem { get; private set; }

    private bool CanShowProperties() => HasProperties && Printer is not null;

    /// <summary>The printer's own window: paper, tray, both sides, colour, quality. Counts for this document's prints only.</summary>
    [RelayCommand(CanExecute = nameof(CanShowProperties))]
    private async Task PropertiesAsync()
    {
        if (_printing is null || Printer is not { } printer) return;
        PropertiesProblem = null;
        try
        {
            if (await _printing.ShowPropertiesAsync(printer.Name, Setup, (int)Copies, OwnerHandle) is not { } setup) return;
            _setups[printer.Name] = setup;
            if (setup.Copies is { } copies) Copies = Math.Clamp(copies, 1, 999);
            OnPropertyChanged(nameof(HasSetup));
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or NotSupportedException or System.ComponentModel.Win32Exception)
        {
            PropertiesProblem = string.Format(CultureInfo.CurrentCulture, Strings.PrinterPropertiesFailed, ex.Message);
        }
    }
}

public enum CompressionLevel
{
    Lossless,
    HighQuality,
    Balanced,
    Smallest,
    Custom,
}

/// <summary>
/// Compress PDF: a ready-made level (like other PDF tools: from no visible change to the smallest file) or custom
/// settings for images, fonts and metadata. Choosing a level fills in the settings; changing a setting makes it custom.
/// </summary>
public sealed partial class CompressDialogViewModel : DialogViewModel
{
    private bool _loading;

    public CompressDialogViewModel(long currentBytes)
    {
        CurrentSize = currentBytes > 0
            ? string.Format(CultureInfo.CurrentCulture, Strings.CompressCurrentSize, FormatBytes(currentBytes))
            : null;
        Load(CompressionPresets.Balanced); // also sets Resolution
    }

    public override string Title => Strings.CompressTitle;

    public override string AcceptText => Strings.Compress;

    /// <summary>"Current size: 4.2 MB", or <c>null</c> for a document not saved yet.</summary>
    public string? CurrentSize { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLossless), nameof(IsHighQuality), nameof(IsBalanced), nameof(IsSmallest), nameof(IsCustom))]
    public partial CompressionLevel Level { get; set; } = CompressionLevel.Balanced;

    public bool IsLossless { get => Level == CompressionLevel.Lossless; set { if (value) Level = CompressionLevel.Lossless; } }
    public bool IsHighQuality { get => Level == CompressionLevel.HighQuality; set { if (value) Level = CompressionLevel.HighQuality; } }
    public bool IsBalanced { get => Level == CompressionLevel.Balanced; set { if (value) Level = CompressionLevel.Balanced; } }
    public bool IsSmallest { get => Level == CompressionLevel.Smallest; set { if (value) Level = CompressionLevel.Smallest; } }
    public bool IsCustom { get => Level == CompressionLevel.Custom; set { if (value) Level = CompressionLevel.Custom; } }

    /// <summary>Highest image resolution (ppi); 0 keeps every image as it is.</summary>
    public IReadOnlyList<Choice<int>> Resolutions { get; } =
    [
        new(0, Strings.CompressKeepResolution),
        new(300, "300 ppi"),
        new(200, "200 ppi"),
        new(150, "150 ppi"),
        new(96, "96 ppi"),
        new(72, "72 ppi"),
    ];

    [ObservableProperty]
    public partial Choice<int> Resolution { get; set; }

    /// <summary>Re-encode JPEG images at <see cref="Quality"/>.</summary>
    [ObservableProperty]
    public partial bool ReencodeImages { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(QualityText))]
    public partial double Quality { get; set; } = 75;

    public string QualityText => Quality switch
    {
        >= 85 => string.Format(CultureInfo.CurrentCulture, Strings.CompressQualityHigh, Quality),
        >= 60 => string.Format(CultureInfo.CurrentCulture, Strings.CompressQualityMedium, Quality),
        _ => string.Format(CultureInfo.CurrentCulture, Strings.CompressQualityLow, Quality),
    };

    [ObservableProperty]
    public partial bool LosslessToJpeg { get; set; }

    [ObservableProperty]
    public partial bool SubsetFonts { get; set; }

    [ObservableProperty]
    public partial bool RemoveMetadata { get; set; }

    partial void OnLevelChanged(CompressionLevel value)
    {
        var preset = value switch
        {
            CompressionLevel.Lossless => CompressionPresets.Lossless,
            CompressionLevel.HighQuality => CompressionPresets.HighQuality,
            CompressionLevel.Balanced => CompressionPresets.Balanced,
            CompressionLevel.Smallest => CompressionPresets.Smallest,
            _ => null,
        };
        if (preset is not null) Load(preset);
    }

    partial void OnResolutionChanged(Choice<int> value) => MakeCustom();
    partial void OnReencodeImagesChanged(bool value) => MakeCustom();
    partial void OnQualityChanged(double value) => MakeCustom();
    partial void OnLosslessToJpegChanged(bool value) => MakeCustom();
    partial void OnSubsetFontsChanged(bool value) => MakeCustom();
    partial void OnRemoveMetadataChanged(bool value) => MakeCustom();

    private void MakeCustom()
    {
        if (!_loading) Level = CompressionLevel.Custom;
    }

    private void Load(PdfCompressionOptions options)
    {
        _loading = true;
        try
        {
            Resolution = Resolutions.FirstOrDefault(r => r.Value == options.ImageDpi) ?? Resolutions[0];
            ReencodeImages = options.JpegQuality > 0;
            if (options.JpegQuality > 0) Quality = options.JpegQuality;
            LosslessToJpeg = options.LosslessToJpeg;
            SubsetFonts = options.SubsetFonts;
            RemoveMetadata = options.RemoveMetadata;
        }
        finally
        {
            _loading = false;
        }
    }

    public PdfCompressionOptions Build() => new()
    {
        ImageDpi = Resolution.Value,
        JpegQuality = ReencodeImages ? (int)Math.Round(Quality) : 0,
        LosslessToJpeg = ReencodeImages && LosslessToJpeg,
        SubsetFonts = SubsetFonts,
        RemoveMetadata = RemoveMetadata,
    };

    /// <summary>"820 KB", "4.2 MB" in the user's culture.</summary>
    public static string FormatBytes(long bytes) => bytes switch
    {
        < 1024 => string.Format(CultureInfo.CurrentCulture, "{0} B", bytes),
        < 1024 * 1024 => string.Format(CultureInfo.CurrentCulture, "{0:0} KB", bytes / 1024.0),
        < 1024L * 1024 * 1024 => string.Format(CultureInfo.CurrentCulture, "{0:0.0} MB", bytes / (1024.0 * 1024)),
        _ => string.Format(CultureInfo.CurrentCulture, "{0:0.00} GB", bytes / (1024.0 * 1024 * 1024)),
    };
}

public enum ScanPreset
{
    Text,
    Gray,
    Color,
    Custom,
}

/// <summary>
/// Enhance scan: a ready-made preset (black-and-white text for OCR, grey, colour) or custom filters, with a live
/// preview of one page. Choosing a preset fills in the filters; changing a filter makes it custom.
/// </summary>
public sealed partial class EnhanceScanDialogViewModel : DialogViewModel, IDisposable
{
    /// <summary>Resolution of the preview: enough to judge the result, quick to filter.</summary>
    public const double PreviewDpi = 100;

    private readonly Func<CancellationToken, Task<PdfBitmap>>? _renderPage;
    private PdfBitmap? _original;
    private CancellationTokenSource? _preview;
    private bool _loading;

    /// <param name="renderPage">Renders the preview page at <see cref="PreviewDpi"/>; null shows no preview.</param>
    public EnhanceScanDialogViewModel(int pageCount, int current, IReadOnlyList<int> selected, int previewPage,
        Func<CancellationToken, Task<PdfBitmap>>? renderPage)
    {
        Pages = new PageScopeViewModel(pageCount, current, PageScope.All, selected);
        Pages.PropertyChanged += (_, _) => Revalidate();
        _renderPage = renderPage;
        PreviewCaption = string.Format(CultureInfo.CurrentCulture, Strings.EnhancePreviewCaption, previewPage + 1);
        Resolution = Resolutions[1];
        Load(ScanEnhanceOptions.Text);
    }

    public override string Title => Strings.EnhanceScanTitle;

    public override string AcceptText => Strings.EnhanceScanAccept;

    public PageScopeViewModel Pages { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsText), nameof(IsGray), nameof(IsColor), nameof(IsCustom))]
    public partial ScanPreset Preset { get; set; } = ScanPreset.Text;

    public bool IsText { get => Preset == ScanPreset.Text; set { if (value) Preset = ScanPreset.Text; } }
    public bool IsGray { get => Preset == ScanPreset.Gray; set { if (value) Preset = ScanPreset.Gray; } }
    public bool IsColor { get => Preset == ScanPreset.Color; set { if (value) Preset = ScanPreset.Color; } }
    public bool IsCustom { get => Preset == ScanPreset.Custom; set { if (value) Preset = ScanPreset.Custom; } }

    public IReadOnlyList<Choice<ScanColorMode>> ColorModes { get; } =
    [
        new(ScanColorMode.BlackAndWhite, Strings.EnhanceModeBlackWhite),
        new(ScanColorMode.Grayscale, Strings.EnhanceModeGray),
        new(ScanColorMode.Color, Strings.EnhanceModeColor),
    ];

    [ObservableProperty]
    public partial Choice<ScanColorMode> ColorMode { get; set; }

    public IReadOnlyList<Choice<ScanContrast>> Contrasts { get; } =
    [
        new(ScanContrast.Off, Strings.EnhanceContrastOff),
        new(ScanContrast.Normal, Strings.EnhanceContrastNormal),
        new(ScanContrast.Strong, Strings.EnhanceContrastStrong),
    ];

    [ObservableProperty]
    public partial Choice<ScanContrast> Contrast { get; set; }

    public IReadOnlyList<Choice<int>> Resolutions { get; } =
    [
        new(200, "200 dpi"),
        new(300, Strings.EnhanceResolutionRecommended),
        new(400, "400 dpi"),
    ];

    [ObservableProperty]
    public partial Choice<int> Resolution { get; set; }

    [ObservableProperty]
    public partial bool Deskew { get; set; }

    [ObservableProperty]
    public partial bool CleanBackground { get; set; }

    [ObservableProperty]
    public partial bool Despeckle { get; set; }

    [ObservableProperty]
    public partial bool Sharpen { get; set; }

    [ObservableProperty]
    public partial bool OpenWhenDone { get; set; } = true;

    // ------------------------------------------------------------------------------------------------ preview

    public string PreviewCaption { get; }

    public bool HasPreview => _renderPage is not null;

    /// <summary>The preview page after the filters (or as it is, while <see cref="ShowOriginal"/> is on).</summary>
    [ObservableProperty]
    public partial Avalonia.Media.Imaging.Bitmap? PreviewImage { get; private set; }

    [ObservableProperty]
    public partial bool PreviewBusy { get; private set; }

    /// <summary>Shows the page as it was, to compare.</summary>
    [ObservableProperty]
    public partial bool ShowOriginal { get; set; }

    partial void OnShowOriginalChanged(bool value) => _ = RefreshPreviewAsync();

    /// <summary>Stops a preview still being computed (the dialog closed).</summary>
    public void Dispose()
    {
        _preview?.Cancel();
        _preview?.Dispose();
        _preview = null;
    }

    /// <summary>The latest preview computation, for tests.</summary>
    internal Task PreviewTask { get; private set; } = Task.CompletedTask;

    private Task RefreshPreviewAsync()
    {
        if (_renderPage is null) return Task.CompletedTask;
        // A superseded source is only cancelled: its preview may still be using the token.
        _preview?.Cancel();
        var cts = _preview = new CancellationTokenSource();
        return PreviewTask = UpdateAsync(Build(), ShowOriginal, cts.Token);
    }

    private async Task UpdateAsync(ScanEnhanceOptions options, bool original, CancellationToken token)
    {
        PreviewBusy = true;
        try
        {
            // A short pause, so ticking several boxes quickly filters once.
            await Task.Delay(120, token);
            _original ??= await _renderPage!(token);
            var page = _original;
            var image = await Task.Run(() =>
            {
                var shown = original ? page : ScanFilter.Enhance(page, options, PreviewDpi, token).ToBitmap();
                return Services.BitmapConvert.ToAvalonia(shown);
            }, token);
            if (token.IsCancellationRequested) return;
            PreviewImage = image;
            PreviewBusy = false;
        }
        catch (OperationCanceledException)
        {
        }
#pragma warning disable CA1031 // A failed preview leaves the preview empty; the dialog still works.
        catch (Exception) when (!token.IsCancellationRequested)
#pragma warning restore CA1031
        {
            PreviewBusy = false;
        }
    }

    // ------------------------------------------------------------------------------------------------ presets

    partial void OnPresetChanged(ScanPreset value)
    {
        var preset = value switch
        {
            ScanPreset.Text => ScanEnhanceOptions.Text,
            ScanPreset.Gray => ScanEnhanceOptions.Gray,
            ScanPreset.Color => ScanEnhanceOptions.Color,
            _ => null,
        };
        if (preset is not null) Load(preset);
    }

    partial void OnColorModeChanged(Choice<ScanColorMode> value) => Changed();
    partial void OnContrastChanged(Choice<ScanContrast> value) => Changed();
    partial void OnDeskewChanged(bool value) => Changed();
    partial void OnCleanBackgroundChanged(bool value) => Changed();
    partial void OnDespeckleChanged(bool value) => Changed();
    partial void OnSharpenChanged(bool value) => Changed();

    private void Changed()
    {
        if (_loading) return;
        Preset = ScanPreset.Custom;
        _ = RefreshPreviewAsync();
    }

    private void Load(ScanEnhanceOptions options)
    {
        _loading = true;
        try
        {
            ColorMode = ColorModes.First(c => c.Value == options.ColorMode);
            Contrast = Contrasts.First(c => c.Value == options.Contrast);
            Deskew = options.Deskew;
            CleanBackground = options.CleanBackground;
            Despeckle = options.Despeckle;
            Sharpen = options.Sharpen;
        }
        finally
        {
            _loading = false;
        }
        _ = RefreshPreviewAsync();
    }

    public ScanEnhanceOptions Build() => new(ColorMode.Value, Deskew, CleanBackground, Despeckle, Sharpen, Contrast.Value,
        Resolution?.Value ?? 300);

    public override string? Problem => Pages.Problem;
}

/// <summary>
/// Sends an error report by email, only with the user's consent: they see the whole report (system, log of the last days
/// without file names or folders, no document content) and may change it before SalPDF saves it as a zip and opens their
/// email program (<see cref="ErrorReport"/>).
/// </summary>
public sealed partial class ErrorReportDialogViewModel(string preview, bool afterCrash = false) : DialogViewModel
{
    public override string Title => Strings.ReportTitle;

    public override string AcceptText => Strings.ReportCreate;

    public string Explanation { get; } = string.Format(CultureInfo.CurrentCulture,
        afterCrash ? Strings.ReportExplanationCrash : Strings.ReportExplanation, ErrorReport.Address);

    /// <summary>What the user writes about what happened (optional).</summary>
    [ObservableProperty]
    public partial string Description { get; set; } = "";

    /// <summary>The report as it will be sent; the user may remove anything from it.</summary>
    [ObservableProperty]
    public partial string Preview { get; set; } = preview;

    /// <summary>The explicit consent; nothing is saved or sent without it.</summary>
    [ObservableProperty]
    public partial bool Agree { get; set; }

    public override string? Problem => Agree ? null : "";

    partial void OnAgreeChanged(bool value) => Revalidate();
}

/// <summary>
/// Remove background of a picture: how close a colour must be to the background's (tolerance) and whether the
/// background colour goes everywhere or only from the edges inwards, with a preview over a checkerboard.
/// </summary>
public sealed partial class RemoveBackgroundDialogViewModel : DialogViewModel, IDisposable
{
    private const int PreviewSize = 480;
    private readonly PdfBitmap _source;
    private readonly PdfBitmap _small;
    private CancellationTokenSource? _preview;

    public RemoveBackgroundDialogViewModel(PdfBitmap image)
    {
        ArgumentNullException.ThrowIfNull(image);
        _source = image;
        _small = Shrink(image, PreviewSize);
        HasBackground = BackgroundRemover.FindBackground(image) is not null;
        _ = UpdatePreviewAsync();
    }

    public override string Title => Strings.RemoveBackgroundTitle;

    public override string AcceptText => Strings.RemoveBackground;

    public override string? Problem => HasBackground ? null : Strings.RemoveBackgroundNone;

    public bool HasBackground { get; }

    /// <summary>How far a colour may be from the background's and still go, in percent (0 to 50).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ToleranceLabel))]
    public partial double Tolerance { get; set; } = BackgroundRemover.DefaultTolerance * 100;

    public string ToleranceLabel => string.Format(CultureInfo.CurrentCulture, "{0:0} %", Tolerance);

    /// <summary>Also the background colour that does not touch the edge (inside letters, between the parts of a logo).</summary>
    [ObservableProperty]
    public partial bool Everywhere { get; set; }

    [ObservableProperty]
    public partial Avalonia.Media.Imaging.Bitmap? Preview { get; private set; }

    partial void OnToleranceChanged(double value) => _ = UpdatePreviewAsync();

    partial void OnEverywhereChanged(bool value) => _ = UpdatePreviewAsync();

    /// <summary>The picture at full size without its background.</summary>
    internal PdfBitmap Remove() => BackgroundRemover.Remove(_source, Tolerance / 100, Everywhere);

    internal Task PreviewReady { get; private set; } = Task.CompletedTask;

    private Task UpdatePreviewAsync()
    {
        _preview?.Cancel();
        var cancel = _preview = new CancellationTokenSource();
        var (tolerance, everywhere) = (Tolerance / 100, Everywhere);
        return PreviewReady = Run();

        async Task Run()
        {
            var shown = await Task.Run(() => OverChecks(BackgroundRemover.Remove(_small, tolerance, everywhere)), cancel.Token).ConfigureAwait(true);
            if (!cancel.IsCancellationRequested) Preview = Services.BitmapConvert.ToAvalonia(shown);
        }
    }

    /// <summary>The picture made at most <paramref name="size"/> pixels wide and high (nearest pixel), for the preview.</summary>
    private static PdfBitmap Shrink(PdfBitmap image, int size)
    {
        var scale = Math.Min(1.0, (double)size / Math.Max(image.Width, image.Height));
        if (scale >= 1) return image;
        int w = Math.Max(1, (int)(image.Width * scale)), h = Math.Max(1, (int)(image.Height * scale));
        var pixels = new byte[w * h * 4];
        for (var y = 0; y < h; y++)
        {
            var sy = Math.Min(image.Height - 1, (int)(y / scale));
            for (var x = 0; x < w; x++)
            {
                var sx = Math.Min(image.Width - 1, (int)(x / scale));
                Array.Copy(image.Pixels, sy * image.Stride + sx * 4, pixels, (y * w + x) * 4, 4);
            }
        }
        return new PdfBitmap(w, h, w * 4, pixels);
    }

    /// <summary>The picture over a grey checkerboard, so what became transparent shows.</summary>
    private static PdfBitmap OverChecks(PdfBitmap image)
    {
        var pixels = new byte[image.Width * image.Height * 4];
        for (var y = 0; y < image.Height; y++)
            for (var x = 0; x < image.Width; x++)
            {
                var i = y * image.Stride + x * 4;
                var o = (y * image.Width + x) * 4;
                var check = ((x / 8) + (y / 8)) % 2 == 0 ? 255 : 214;
                var a = image.Pixels[i + 3] / 255.0;
                for (var c = 0; c < 3; c++) pixels[o + c] = (byte)Math.Round(image.Pixels[i + c] * a + check * (1 - a));
                pixels[o + 3] = 255;
            }
        return new PdfBitmap(image.Width, image.Height, image.Width * 4, pixels);
    }

    public void Dispose()
    {
        _preview?.Cancel();
        _preview?.Dispose();
    }
}
