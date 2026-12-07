// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace SalPDF.UI.Services;

/// <summary>
/// An error report the user sends by email, only when they choose to (UU PDP No. 27/2022): SalPDF sends nothing itself.
/// The report holds the version, the system, what the user wrote and the log of the last days, with file names, folders,
/// the user and computer names removed (<see cref="Scrub"/>), and never any document content. The user sees and can edit
/// all of it before it is saved as a zip; their email program then opens a message to <see cref="Address"/> and the folder
/// with the zip, to attach it.
/// </summary>
public static partial class ErrorReport
{
    /// <summary>Where reports go: the developer's address, published with the owner's consent.</summary>
    public const string Address = "leowidodo037@gmail.com";

    /// <summary>The newest log text a report takes (characters), enough for the last days.</summary>
    internal const int MaxLogCharacters = 120_000;

    private const string CrashMark = "crashed.flag";

    /// <summary>The report as shown for review: the system, then the scrubbed logs of the last days, newest last.</summary>
    public static string Compose(string version, string? logDirectory, DateTimeOffset now) =>
        Compose("SalPDF error report", version, AppLogs(logDirectory), now);

    /// <summary>The app's logs of the last days (salpdf-yyyyMMdd.log), oldest first.</summary>
    public static IReadOnlyList<string> AppLogs(string? directory)
    {
        if (directory is null || !Directory.Exists(directory)) return [];
        try
        {
            return [.. Directory.GetFiles(directory, "salpdf-*.log").OrderBy(f => f, StringComparer.Ordinal).TakeLast(3)];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>A report of <paramref name="logFiles"/> (also the setup wizard's, which links this file).</summary>
    public static string Compose(string title, string version, IEnumerable<string> logFiles, DateTimeOffset now, string? error = null)
    {
        var text = new StringBuilder()
            .AppendLine(title)
            .AppendLine(CultureInfo.InvariantCulture, $"Version: SalPDF {version}")
            .AppendLine(CultureInfo.InvariantCulture, $"System: {System.Runtime.InteropServices.RuntimeInformation.OSDescription} ({System.Runtime.InteropServices.RuntimeInformation.OSArchitecture})")
            .AppendLine(CultureInfo.InvariantCulture, $".NET: {Environment.Version}")
            .AppendLine(CultureInfo.InvariantCulture, $"Language: {CultureInfo.CurrentUICulture.Name}")
            .AppendLine(CultureInfo.InvariantCulture, $"Created: {now:yyyy-MM-dd HH:mm zzz}");
        if (!string.IsNullOrWhiteSpace(error)) text.AppendLine(CultureInfo.InvariantCulture, $"Error: {error.Trim()}");
        text.AppendLine().Append(ReadLogs(logFiles));
        return Scrub(text.ToString(), Environment.UserName, Environment.MachineName, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
    }

    /// <summary>The final report: what the user wrote first, then the reviewed text.</summary>
    public static string Final(string? description, string reviewed) =>
        $"What happened (written by the user):{Environment.NewLine}{(string.IsNullOrWhiteSpace(description) ? "-" : description.Trim())}{Environment.NewLine}{Environment.NewLine}{reviewed}";

    /// <summary>Saves <paramref name="report"/> as report.txt in a zip in <paramref name="folder"/>; returns the zip's path.</summary>
    public static string Save(string folder, string report, DateTimeOffset now)
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, string.Create(CultureInfo.InvariantCulture, $"SalPDF-report-{now:yyyyMMdd-HHmmss}.zip"));
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        var entry = zip.CreateEntry("report.txt", CompressionLevel.Optimal);
        using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        writer.Write(report);
        return path;
    }

    /// <summary>A new email to <see cref="Address"/>; the body asks to attach <paramref name="zipName"/>.</summary>
    public static Uri MailTo(string version, string zipName, string? description)
    {
        var subject = $"SalPDF {version} - error report";
        var body = $"Report file to attach: {zipName}{Environment.NewLine}{Environment.NewLine}{description?.Trim()}";
        return new Uri($"mailto:{Address}?subject={Uri.EscapeDataString(subject)}&body={Uri.EscapeDataString(body)}");
    }

    /// <summary>Notes that SalPDF stopped on an error, so the next start offers to send a report.</summary>
    public static void MarkCrash(string? dataDirectory)
    {
        if (dataDirectory is null) return;
        try
        {
            Directory.CreateDirectory(dataDirectory);
            File.WriteAllText(Path.Combine(dataDirectory, CrashMark), DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>Whether the last run stopped on an error; the mark is removed, so it is offered once.</summary>
    public static bool TakeCrashMark(string? dataDirectory)
    {
        if (dataDirectory is null) return false;
        var mark = Path.Combine(dataDirectory, CrashMark);
        try
        {
            if (!File.Exists(mark)) return false;
            File.Delete(mark);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// Removes what could identify the user or their documents: names logged between ‹ › (<see cref="LogName"/>), paths
    /// (quoted or not; source files of a stack trace stay), the home folder, and the user and computer names.
    /// </summary>
    public static string Scrub(string text, string? userName, string? machineName, string? home)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (!string.IsNullOrEmpty(home)) text = text.Replace(home, "[home]", StringComparison.OrdinalIgnoreCase);
        text = LoggedName().Replace(text, m => $"‹file{Extension(m.Groups[1].Value)}›");
        text = QuotedPath().Replace(text, m => $"{m.Groups[1].Value}[path{Extension(m.Groups[2].Value)}]{m.Groups[1].Value}");
        text = BarePath().Replace(text, m => IsSource(m.Value) ? m.Value : $"[path{Extension(m.Value)}]");
        foreach (var name in new[] { userName, machineName })
            if (name is { Length: >= 3 }) text = Regex.Replace(text, $@"\b{Regex.Escape(name)}\b", "[name]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));
        return text;
    }

    /// <summary>A file name as the log writes it, between ‹ ›, so that a report can leave it out.</summary>
    public static string LogName(string? path) => $"‹{Path.GetFileName(path)}›";

    private static string Extension(string name)
    {
        var extension = Path.GetExtension(name.TrimEnd('.', ' ', ')'));
        return extension.Length is > 1 and <= 6 && extension[1..].All(char.IsAsciiLetterOrDigit) ? extension.ToLowerInvariant() : "";
    }

    /// <summary>A path in a stack trace (the build's source file) says where the error is and nothing about the user.</summary>
    private static bool IsSource(string path) => path.Contains(".cs:line", StringComparison.Ordinal) || path.EndsWith(".cs", StringComparison.Ordinal);

    private static string ReadLogs(IEnumerable<string> files)
    {
        var text = new StringBuilder();
        foreach (var file in files)
        {
            if (!File.Exists(file)) continue;
            text.AppendLine(CultureInfo.InvariantCulture, $"--- {Path.GetFileName(file)} ---");
            try
            {
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream);
                text.AppendLine(reader.ReadToEnd());
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                text.AppendLine(CultureInfo.InvariantCulture, $"(the log could not be read: {ex.GetType().Name})");
            }
        }
        if (text.Length == 0) return "(no log)";
        if (text.Length <= MaxLogCharacters) return text.ToString();
        // The newest part, from the start of a line.
        var tail = text.ToString(text.Length - MaxLogCharacters, MaxLogCharacters);
        var newline = tail.IndexOf('\n', StringComparison.Ordinal);
        return "(older log lines left out)" + Environment.NewLine + (newline >= 0 ? tail[(newline + 1)..] : tail);
    }

    [GeneratedRegex(@"‹([^›\r\n]*)›")]
    private static partial Regex LoggedName();

    // 'C:\…', "\\server\…", '/home/…' and the like, quoted: the whole quoted text is the path, spaces included.
    [GeneratedRegex("""(['"])((?:[A-Za-z]:[\\/]|\\\\|/(?:home|Users|mnt|media|Volumes|tmp|var|run)/)[^'"\r\n]*)\1""")]
    private static partial Regex QuotedPath();

    // A path written without quotes (also one in the home folder, already shortened to [home]), up to the first space.
    [GeneratedRegex("""(?:\b[A-Za-z]:[\\/]|\\\\|\[home\][\\/]|(?<![\w.])/(?:home|Users|mnt|media|Volumes|tmp|var|run)/)[^\s'"<>|]*""")]
    private static partial Regex BarePath();
}
