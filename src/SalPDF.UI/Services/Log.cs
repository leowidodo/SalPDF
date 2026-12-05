// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Globalization;
using System.Text;

namespace SalPDF.UI.Services;

/// <summary>Diagnostic log. Messages are English (decision Q11) and may contain file names, never document content.</summary>
public interface ILog
{
    void Info(string message);
    void Warn(string message);
    void Fail(string message, Exception? exception = null);
}

public sealed class NullLog : ILog
{
    public static NullLog Instance { get; } = new();
    public void Info(string message) { }
    public void Warn(string message) { }
    public void Fail(string message, Exception? exception = null) { }
}

/// <summary>
/// A daily rolling log file (<c>logs/salpdf-yyyyMMdd.log</c>) kept for 14 days, like 0.28's daily log. Local only;
/// nothing is sent anywhere. Writing never throws: a log that cannot be written is silently skipped.
/// </summary>
public sealed class FileLog : ILog
{
    private const int KeepDays = 14;
    private readonly string _directory;
    private readonly Lock _lock = new();

    public FileLog(string directory)
    {
        ArgumentException.ThrowIfNullOrEmpty(directory);
        _directory = directory;
        try
        {
            Directory.CreateDirectory(directory);
            var cutoff = DateTime.Now.Date.AddDays(-KeepDays);
            foreach (var file in Directory.EnumerateFiles(directory, "salpdf-*.log"))
                if (File.GetLastWriteTime(file) < cutoff) File.Delete(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Logging is best effort.
        }
    }

    public string CurrentFile => Path.Combine(_directory, $"salpdf-{DateTime.Now:yyyyMMdd}.log");

    public void Info(string message) => Write("INF", message, null);

    public void Warn(string message) => Write("WRN", message, null);

    public void Fail(string message, Exception? exception = null) => Write("ERR", message, exception);

    private void Write(string level, string message, Exception? exception)
    {
        var line = new StringBuilder()
            .Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff zzz", CultureInfo.InvariantCulture)).Append(" [").Append(level).Append("] ")
            .Append(message);
        if (exception is not null) line.AppendLine().Append(exception);
        line.AppendLine();
        lock (_lock)
        {
            try { File.AppendAllText(CurrentFile, line.ToString()); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
