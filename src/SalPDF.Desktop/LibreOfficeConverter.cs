// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Diagnostics;
using SalPDF.Conversion;

namespace SalPDF.Desktop;

/// <summary>
/// Office → PDF with an installed LibreOffice, run headless (decision Q5: not bundled). Each conversion uses its own
/// throw-away LibreOffice profile, so it neither waits for nor disturbs a LibreOffice window the user has open.
/// </summary>
internal sealed class LibreOfficeConverter : IOfficeToPdfConverter
{
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(5);
    private readonly Lazy<string?> _program = new(FindProgram);

    public string Name => "LibreOffice";

    public bool CanConvert(string extension) => OfficeToPdf.Extensions.Contains(extension, StringComparer.OrdinalIgnoreCase) && _program.Value is not null;

    public async Task ConvertAsync(string input, string output, CancellationToken cancellationToken)
    {
        var program = _program.Value ?? throw new OfficeConverterMissingException("LibreOffice is not installed.");
        var outputDirectory = Path.GetDirectoryName(Path.GetFullPath(output))!;
        var profile = Path.Combine(Path.GetTempPath(), $"SalPDF-lo-{Guid.NewGuid():N}");
        var start = new ProcessStartInfo(program)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in new[]
                 {
                     "--headless", "--norestore", "--nolockcheck", "--nodefault", "--nologo",
                     "-env:UserInstallation=" + new Uri(profile + Path.DirectorySeparatorChar).AbsoluteUri,
                     "--convert-to", "pdf", "--outdir", outputDirectory, input,
                 })
            start.ArgumentList.Add(argument);
        try
        {
            using var process = Process.Start(start) ?? throw new InvalidOperationException("LibreOffice could not be started.");
            var log = process.StandardError.ReadToEndAsync(cancellationToken);
            _ = process.StandardOutput.ReadToEndAsync(cancellationToken);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(Timeout);
            try
            {
                await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                process.Kill(entireProcessTree: true);
                cancellationToken.ThrowIfCancellationRequested();
                throw new TimeoutException("LibreOffice did not finish the conversion in time.");
            }
            var produced = Path.Combine(outputDirectory, Path.GetFileNameWithoutExtension(input) + ".pdf");
            if (process.ExitCode != 0 || !File.Exists(produced))
                throw new InvalidDataException($"LibreOffice could not convert the file ({process.ExitCode}): {(await log.ConfigureAwait(false)).Trim()}");
            if (!string.Equals(Path.GetFullPath(produced), Path.GetFullPath(output), StringComparison.Ordinal))
                File.Move(produced, output, overwrite: true);
        }
        finally
        {
            try { if (Directory.Exists(profile)) Directory.Delete(profile, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>The LibreOffice program in its usual install locations or on the PATH, or null.</summary>
    private static string? FindProgram()
    {
        var candidates = new List<string>();
        if (OperatingSystem.IsWindows())
        {
            foreach (var root in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 })
            {
                var folder = Environment.GetFolderPath(root);
                if (folder.Length > 0) candidates.Add(Path.Combine(folder, "LibreOffice", "program", "soffice.exe"));
            }
        }
        else if (OperatingSystem.IsMacOS())
        {
            candidates.Add("/Applications/LibreOffice.app/Contents/MacOS/soffice");
        }
        else
        {
            candidates.AddRange(["/usr/bin/soffice", "/usr/bin/libreoffice", "/usr/lib/libreoffice/program/soffice",
                "/usr/local/bin/soffice", "/snap/bin/libreoffice"]);
            if (Directory.Exists("/opt"))
                candidates.AddRange(Directory.EnumerateDirectories("/opt", "libreoffice*")
                    .OrderDescending(StringComparer.Ordinal).Select(d => Path.Combine(d, "program", "soffice")));
        }
        var names = OperatingSystem.IsWindows() ? new[] { "soffice.exe" } : ["soffice", "libreoffice"];
        foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            candidates.AddRange(names.Select(name => Path.Combine(directory, name)));
        return candidates.FirstOrDefault(File.Exists);
    }
}
