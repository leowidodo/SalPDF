// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using SalPDF.Conversion;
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

/// <param name="PdfPath">A PDF holding exactly what is shown (the print service never sees unsaved edits otherwise).</param>
/// <param name="Pages">One-based page numbers of <paramref name="PdfPath"/> to print, in order.</param>
/// <param name="FitToPage">Scale each page to the paper's printable area (otherwise actual size, centred).</param>
/// <param name="Setup">What was chosen in the printer's own properties window, or <c>null</c> for the printer's defaults.</param>
public sealed record PrintRequest(string PdfPath, string PrinterName, int Copies, IReadOnlyList<int> Pages, bool FitToPage, PrinterSetup? Setup = null);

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
}

public sealed class NoPrintService : IPrintService
{
    public bool IsSupported => false;

    public Task<IReadOnlyList<PrinterInfo>> GetPrintersAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<PrinterInfo>>([]);

    public Task PrintAsync(PrintRequest request, IProgress<double>? progress = null, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();
}
