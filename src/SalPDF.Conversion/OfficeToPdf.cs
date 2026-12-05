// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.IO.Compression;
using SalPDF.Engine;

namespace SalPDF.Conversion;

/// <summary>
/// Turns an Office document into PDF with an application installed on the computer (decision Q5: Microsoft Office
/// through COM on Windows, LibreOffice headless anywhere; neither is bundled). Implementations live in the entry point,
/// because they start other programs.
/// </summary>
public interface IOfficeToPdfConverter
{
    /// <summary>Shown to the user, for example <c>Microsoft Word</c> or <c>LibreOffice</c>.</summary>
    string Name { get; }

    /// <summary>Whether the application is installed and handles files with <paramref name="extension"/> (<c>.docx</c>, ...).</summary>
    bool CanConvert(string extension);

    /// <summary>Writes <paramref name="output"/>. The input is a private copy that the converter may lock or delete.</summary>
    Task ConvertAsync(string input, string output, CancellationToken cancellationToken);
}

/// <summary>Thrown when no installed application can convert a file type.</summary>
public sealed class OfficeConverterMissingException : InvalidOperationException
{
    public OfficeConverterMissingException() { }
    public OfficeConverterMissingException(string message) : base(message) { }
    public OfficeConverterMissingException(string message, Exception inner) : base(message, inner) { }
}

/// <summary>Office → PDF as SalPDF 0.28 did it: standard DOCX, PPTX and XLSX files without macros only.</summary>
public static class OfficeToPdf
{
    public static IReadOnlyList<string> Extensions { get; } = [".docx", ".pptx", ".xlsx"];

    public static bool IsOfficeFile(string path) =>
        Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    /// <summary>Rejects files that are not an Office Open XML package or that carry macros (0.28 behaviour).</summary>
    public static void Validate(string input)
    {
        const string message = "Choose a standard DOCX, PPTX or XLSX file without macros.";
        ZipArchive zip;
        try { zip = ZipFile.OpenRead(input); }
        catch (InvalidDataException ex) { throw new InvalidDataException(message, ex); }
        using (zip)
        {
            if (zip.GetEntry("[Content_Types].xml") is null || zip.Entries.Any(entry =>
                    entry.FullName.Contains("vbaProject", StringComparison.OrdinalIgnoreCase) ||
                    entry.FullName.Contains("/macrosheets/", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException(message);
        }
    }

    /// <summary>The first converter that handles <paramref name="input"/>, or null when none is installed.</summary>
    public static IOfficeToPdfConverter? Find(IEnumerable<IOfficeToPdfConverter> converters, string input)
    {
        ArgumentNullException.ThrowIfNull(converters);
        var extension = Path.GetExtension(input);
        return converters.FirstOrDefault(c => c.CanConvert(extension));
    }

    /// <summary>
    /// Converts <paramref name="input"/> to <paramref name="destination"/>: validates it, converts a private copy (so the
    /// Office application never touches or closes the user's file), checks that the result opens and has pages, then
    /// moves it into place. A failed or cancelled conversion leaves nothing behind.
    /// </summary>
    public static async Task ConvertAsync(IEnumerable<IOfficeToPdfConverter> converters, IPdfEngine engine, string input,
        string destination, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentException.ThrowIfNullOrWhiteSpace(input);
        ArgumentException.ThrowIfNullOrWhiteSpace(destination);
        if (!IsOfficeFile(input)) throw new NotSupportedException("Only DOCX, PPTX and XLSX files can be converted.");
        var converter = Find(converters, input) ?? throw new OfficeConverterMissingException(
            $"No installed application can convert {Path.GetExtension(input)} files. Install Microsoft Office or LibreOffice.");
        Validate(input);

        var fullDestination = Path.GetFullPath(destination);
        var directory = Path.GetDirectoryName(fullDestination) ?? throw new ArgumentException("Invalid output path.", nameof(destination));
        Directory.CreateDirectory(directory);
        var work = Path.Combine(Path.GetTempPath(), $"SalPDF-office-{Guid.NewGuid():N}");
        var temporary = Path.Combine(directory, $".{Path.GetFileName(fullDestination)}.{Guid.NewGuid():N}.tmp");
        Directory.CreateDirectory(work);
        try
        {
            var copy = Path.Combine(work, "document" + Path.GetExtension(input).ToLowerInvariant());
            File.Copy(input, copy);
            var output = Path.Combine(work, "document.pdf");
            await converter.ConvertAsync(copy, output, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (!File.Exists(output)) throw new InvalidDataException($"{converter.Name} did not produce a PDF.");
            await Task.Run(() =>
            {
                using var check = engine.Open(output);
                if (check.PageCount == 0) throw new InvalidDataException("The output contains no pages.");
            }, cancellationToken).ConfigureAwait(false);
            File.Move(output, temporary);
            File.Move(temporary, fullDestination, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
            try { Directory.Delete(work, recursive: true); }
            catch (IOException) { } // a converter that is still shutting down may hold the copy for a moment
            catch (UnauthorizedAccessException) { }
        }
    }
}
