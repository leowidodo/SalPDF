// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using SalPDF.Conversion;
using SalPDF.Core.Printing;
using SalPDF.Engine;

namespace SalPDF.UI.Services;

/// <summary>
/// Platform services handed to the shared UI by the entry point (Desktop, later Android/iOS). The UI never references a
/// concrete engine, updater or OS API itself.
/// </summary>
/// <param name="CreateEngine">Creates the PDF engine; may throw when the native library is missing.</param>
/// <param name="Updates">Update service (Velopack on desktop).</param>
/// <param name="StartupFiles">Documents to open at start (command line, file association).</param>
/// <param name="SourceCodeUrl">Where the corresponding source is offered (AGPL-3.0 §6/§13).</param>
public sealed record AppServices(Func<IPdfEngine> CreateEngine, IUpdateService Updates, IReadOnlyList<string> StartupFiles, Uri SourceCodeUrl)
{
    /// <summary>The start was for work on files picked in Explorer, not for a main window.</summary>
    public QuickRequest? StartupTask { get; init; }

    /// <summary>Folder for settings and logs; <c>null</c> keeps everything in memory (tests, previewer).</summary>
    public string? DataDirectory { get; init; }

    /// <summary>
    /// Converting between PDF and e-books (EPUB), both ways, including saving, extracting, splitting and merging an open
    /// e-book into a PDF. Off: hidden and unusable in the released application (owner's decision 2026-12-22, until it is
    /// good enough); reading e-books stays. Turn it on here to bring it back.
    /// </summary>
    public bool EbookConversion { get; init; }

    /// <summary>
    /// The copy from an app store (Microsoft Store): the store updates it, so SalPDF neither looks for new versions nor
    /// offers to.
    /// </summary>
    public bool UpdatesFromStore { get; init; }

    /// <summary>A copy from the installer beside this one from the Store; only given for the copy from the Store.</summary>
    public IOlderCopy? OlderCopy { get; init; }

    /// <summary>The settings and the AI key of a copy from the installer; only given for the copy from the Store.</summary>
    public OlderData? OlderData { get; init; }

    /// <summary>Leads a copy from the installer to the Microsoft Store; only given on Windows, for an installed copy.</summary>
    public IStoreMove? StoreMove { get; init; }

    /// <summary>Settings file of SalPDF 0.28, imported once and never written (decision Q12); <c>null</c> when none.</summary>
    public string? LegacySettingsFile { get; init; }

    public IPrintService Printing { get; init; } = new NoPrintService();

    /// <summary>Tells when a window is moved by its title bar, so it can be joined to another one.</summary>
    public IWindowDrags WindowDrags { get; init; } = new NoWindowDrags();

    /// <summary>Installed applications that turn Office documents into PDF, in order of preference (decision Q5).</summary>
    public IReadOnlyList<IOfficeToPdfConverter> OfficeConverters { get; init; } = [];

    /// <summary>Folder with the Tesseract language files (<c>ind</c>, <c>eng</c>); <c>null</c> when OCR is not shipped.</summary>
    public string? OcrDataDirectory { get; init; }

    /// <summary>The OS key store for the AI API key (DPAPI, Keychain, Secret Service); memory only when there is none.</summary>
    public Assistant.ISecretStore Secrets { get; init; } = new Assistant.MemorySecretStore();

    /// <summary>Sends the AI assistant's requests; replaced in tests so no real provider is ever called.</summary>
    public HttpMessageHandler? AssistantHttpHandler { get; init; }
}

public interface IUpdateService
{
    /// <summary>Whether this copy was installed by the updater (a build run from the IDE is not).</summary>
    bool IsInstalled { get; }

    /// <summary>
    /// Asks the update feed for a newer version: when the user asks, and once at the start of SalPDF unless that was
    /// turned off (<see cref="AppSettings.UpdateCheckAtStart"/>).
    /// </summary>
    Task<UpdateCheckResult> CheckAsync(CancellationToken cancellationToken = default);

    /// <summary>Downloads the version found by the last check. SalPDF keeps running.</summary>
    Task DownloadAsync(IProgress<int> progress, CancellationToken cancellationToken = default);

    /// <summary>Ends SalPDF at once, installs what was downloaded and starts it again with <paramref name="files"/> open.</summary>
    void InstallAndRestart(IReadOnlyList<string> files);
}

public enum UpdateCheckStatus
{
    NotInstalled,
    UpToDate,
    Available,
}

/// <param name="Notes">What is new in that version, as its package carries it (see <see cref="ReleaseNotes"/>).</param>
public sealed record UpdateCheckResult(UpdateCheckStatus Status, string? Version = null, string? Notes = null);

/// <summary>Used where no updater exists (tests, IDE runs, platforms updated by their store).</summary>
public sealed class NoUpdateService : IUpdateService
{
    public bool IsInstalled => false;

    public Task<UpdateCheckResult> CheckAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(new UpdateCheckResult(UpdateCheckStatus.NotInstalled));

    public Task DownloadAsync(IProgress<int> progress, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public void InstallAndRestart(IReadOnlyList<string> files) => throw new NotSupportedException();
}

/// <summary>A printer the OS offers.</summary>
public sealed record PrinterInfo(string Name, bool IsDefault);

/// <summary>Which sides of the paper are printed.</summary>
public enum PrintSides
{
    /// <summary>As the printer is set.</summary>
    Printer,
    OneSided,

    /// <summary>Both sides, turned like the pages of a book.</summary>
    LongEdge,

    /// <summary>Both sides, turned like a notepad.</summary>
    ShortEdge,
}

public enum PrintColor
{
    /// <summary>As the printer is set.</summary>
    Printer,
    Color,
    Grayscale,
}

/// <param name="PdfPath">A PDF holding exactly the pages to print, in the order they are printed, unsaved edits included.</param>
/// <param name="Setup">What was chosen in the printer's own properties window, or <c>null</c> for the printer's defaults.</param>
public sealed record PrintRequest(string PdfPath, string PrinterName, int Copies, PrinterSetup? Setup = null)
{
    public PrintSizing Sizing { get; init; } = PrintSizing.ActualSize;

    /// <summary>Of the actual size, for <see cref="PrintSizing.Percent"/>.</summary>
    public double Percent { get; init; } = 100;

    public PrintSides Sides { get; init; }

    public PrintColor Color { get; init; }

    /// <summary>Several copies come out one whole document after the other.</summary>
    public bool Collate { get; init; } = true;
}

/// <summary>The paper a printer is set to, upright and on its side, and what the printer can do.</summary>
public sealed record PrinterPaper(PaperInfo Portrait, PaperInfo Landscape)
{
    public bool CanDuplex { get; init; } = true;

    /// <summary>The printable area comes from the printer; otherwise it is a usual one.</summary>
    public bool MarginsKnown { get; init; } = true;

    /// <summary>Set when the orientation was chosen in the printer's properties; otherwise it follows each page.</summary>
    public bool? FixedLandscape { get; init; }

    public PaperInfo For(PdfSize page) => FixedLandscape ?? page.Width > page.Height ? Landscape : Portrait;
}

/// <summary>The choices of a printer's own properties window (paper, tray, both sides, colour), for one print only.</summary>
/// <param name="Settings">The driver's settings, readable only by the print service that made them.</param>
/// <param name="Copies">The number of copies set there, when the driver counts copies.</param>
public sealed record PrinterSetup(byte[] Settings, int? Copies);

/// <summary>Printing through the OS (decision Q9): Windows spooler, CUPS on Linux/macOS.</summary>
public interface IPrintService
{
    bool IsSupported { get; }

    Task<IReadOnlyList<PrinterInfo>> GetPrintersAsync(CancellationToken cancellationToken = default);

    Task PrintAsync(PrintRequest request, IProgress<double>? progress = null, CancellationToken cancellationToken = default);

    /// <summary>The OS has a properties window of the printer's driver (Windows; CUPS has none).</summary>
    bool HasProperties => false;

    /// <summary>
    /// Shows the driver's properties window over the window <paramref name="owner"/> (its OS handle), starting from
    /// <paramref name="current"/> or the printer's defaults; <c>null</c> when it was cancelled.
    /// </summary>
    Task<PrinterSetup?> ShowPropertiesAsync(string printerName, PrinterSetup? current, int copies, nint owner) =>
        throw new NotSupportedException();

    /// <summary>The paper the printer uses with <paramref name="setup"/>; <c>null</c> when it cannot be told.</summary>
    Task<PrinterPaper?> GetPaperAsync(string printerName, PrinterSetup? setup, CancellationToken cancellationToken = default) =>
        Task.FromResult<PrinterPaper?>(null);

    /// <summary>The OS has a print dialog of its own that programs can show (Windows).</summary>
    bool HasSystemDialog => false;

    /// <summary>
    /// Shows the OS's own print dialog over the window <paramref name="owner"/> (its OS handle); <c>null</c> when it was
    /// cancelled. It only asks: the printing itself is still <see cref="PrintAsync"/>.
    /// </summary>
    Task<SystemPrintChoice?> ShowSystemDialogAsync(SystemPrintStart start, nint owner) => throw new NotSupportedException();
}

/// <summary>What the OS's print dialog starts with.</summary>
/// <param name="Ranges">One-based first and last pages already chosen; empty for all pages.</param>
public sealed record SystemPrintStart(string? PrinterName, PrinterSetup? Setup, int Copies, int PageCount, IReadOnlyList<(int First, int Last)> Ranges);

/// <summary>What was chosen in the OS's print dialog.</summary>
/// <param name="Ranges">One-based first and last pages; empty for all pages.</param>
public sealed record SystemPrintChoice(string PrinterName, PrinterSetup Setup, int Copies, bool Collate, bool CurrentPage, IReadOnlyList<(int First, int Last)> Ranges);

public sealed class NoPrintService : IPrintService
{
    public bool IsSupported => false;

    public Task<IReadOnlyList<PrinterInfo>> GetPrintersAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<PrinterInfo>>([]);

    public Task PrintAsync(PrintRequest request, IProgress<double>? progress = null, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();
}
