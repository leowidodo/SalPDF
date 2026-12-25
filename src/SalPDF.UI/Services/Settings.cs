// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Text.Json;
using System.Text.Json.Serialization;

namespace SalPDF.UI.Services;

public sealed class AppSettings
{
    public const int MaxRecent = 20;

    public List<RecentFile> Recent { get; set; } = [];
    public string? LastFolder { get; set; }
    public double WindowWidth { get; set; } = 1280;
    public double WindowHeight { get; set; } = 820;
    public bool WindowMaximized { get; set; }
    public bool ThumbnailsVisible { get; set; } = true;
    public double ThumbnailWidth { get; set; } = 120;

    /// <summary>Only the ribbon's tab row shows (the commands are hidden to leave more room for the pages).</summary>
    public bool RibbonCollapsed { get; set; }

    /// <summary><c>width</c>, <c>page</c> or a zoom factor such as <c>1</c>.</summary>
    public string DefaultZoom { get; set; } = "width";

    /// <summary>UI language: <c>null</c> follows the OS, otherwise <c>en</c> or <c>id</c>.</summary>
    public string? Language { get; set; }

    /// <summary>The look of SalPDF (Themes/AppTheme.cs); <c>null</c>: the first one.</summary>
    public string? Theme { get; set; }

    /// <summary>Set once the 0.28 settings were imported (or there were none), so the import never repeats.</summary>
    public bool LegacyImported { get; set; }

    /// <summary>The copy from the Microsoft Store: set once the settings of a copy from the installer were taken over (or there
    /// were none), so what is changed or cleared here later stays so.</summary>
    public bool OlderTakenOver { get; set; }

    /// <summary>Look for a new version when SalPDF starts and show a window when there is one. Off: no network use at the start.</summary>
    public bool UpdateCheckAtStart { get; set; } = true;

    /// <summary>The copy from the Microsoft Store: say at the start that an older SalPDF is still installed beside it.</summary>
    public bool OlderCopyNotice { get; set; } = true;

    /// <summary>The AI assistant: provider, model and the last four characters of the key (the key itself is in the OS key store).</summary>
    public AssistantSettings Assistant { get; set; } = new();

    /// <summary>Reading e-books (EPUB): text size, theme and where each book was left.</summary>
    public ReaderSettings Reader { get; set; } = new();
}

public sealed class ReaderSettings
{
    public const int MaxPositions = 100;

    public double FontSize { get; set; } = SalPDF.Core.Reading.ReadingLayout.DefaultFontSize;

    /// <summary><c>Light</c>, <c>Sepia</c> or <c>Dark</c>.</summary>
    public string Theme { get; set; } = nameof(SalPDF.Core.Reading.ReaderTheme.Light);

    /// <summary>Where each book was left: full path to a place that survives another layout (see IPdfDocument.MakeBookmark).</summary>
    public Dictionary<string, long> Positions { get; set; } = [];
}

public sealed class AssistantSettings
{
    public string? Provider { get; set; }
    public string? Model { get; set; }

    /// <summary>Address of an OpenAI-compatible server (local model or gateway).</summary>
    public string? BaseUrl { get; set; }

    /// <summary>Only for showing the key masked ("••••••••abcd").</summary>
    public string? KeyLast4 { get; set; }

    public bool Active { get; set; }

    /// <summary>Providers the user agreed to send document text to (UU PDP: explicit consent, asked once per provider).</summary>
    public List<string> Consented { get; set; } = [];

    /// <summary>Position of the floating assistant button as a share of the page area (0-1); negative: top right.</summary>
    public double ButtonX { get; set; } = -1;
    public double ButtonY { get; set; } = -1;
}

public sealed record RecentFile(string Path, DateTimeOffset LastOpened);

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(AppSettings))]
internal sealed partial class SettingsJson : JsonSerializerContext;

/// <summary>The 0.28 settings file (PascalCase, recent files as plain paths).</summary>
internal sealed class LegacySettings
{
    public double WindowWidth { get; set; }
    public double WindowHeight { get; set; }
    public string? LastFolder { get; set; }
    public List<string> RecentFiles { get; set; } = [];
}

[JsonSerializable(typeof(LegacySettings))]
internal sealed partial class LegacySettingsJson : JsonSerializerContext;

/// <summary>
/// Local settings (<c>settings.json</c> in the data folder). Without a data folder everything stays in memory. A broken
/// file is set aside and replaced by defaults rather than stopping the app.
/// </summary>
public sealed class SettingsStore
{
    private readonly string? _path;
    private readonly ILog _log;

    public SettingsStore(string? dataDirectory, ILog log)
    {
        ArgumentNullException.ThrowIfNull(log);
        _path = dataDirectory is null ? null : Path.Combine(dataDirectory, "settings.json");
        _log = log;
    }

    public AppSettings Current { get; private set; } = new();

    public AppSettings Load(string? legacyFile = null, OlderData? older = null)
    {
        var first = _path is null || !File.Exists(_path);
        if (!first)
        {
            try
            {
                Current = JsonSerializer.Deserialize(File.ReadAllText(_path!), SettingsJson.Default.AppSettings) ?? new();
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
            {
                _log.Warn($"Settings could not be read and were reset: {ex.Message}");
                try { File.Move(_path!, _path + ".broken", overwrite: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                Current = new();
            }
        }
        if (older is not null && !Current.OlderTakenOver)
        {
            TakeOver(older, first);
            Current.OlderTakenOver = true;
            Save();
        }
        if (!Current.LegacyImported)
        {
            ImportLegacy(legacyFile);
            Current.LegacyImported = true;
            Save();
        }
        return Current;
    }

    /// <summary>
    /// What the user set in the copy from the installer goes on in the one from the Store. At its first start everything;
    /// when the Store copy was used before, only what adds to it: recent documents, places in books, the AI assistant.
    /// </summary>
    private void TakeOver(OlderData older, bool everything)
    {
        try
        {
            if (!File.Exists(older.SettingsFile)) return;
            var old = JsonSerializer.Deserialize(File.ReadAllText(older.SettingsFile), SettingsJson.Default.AppSettings);
            if (old is null) return;
            if (everything)
            {
                old.OlderCopyNotice = Current.OlderCopyNotice;
                Current = old;
            }
            else
            {
                Current.Recent = [.. Current.Recent, .. old.Recent.Where(o => !Current.Recent.Exists(r => SamePath(r.Path, o.Path)))];
                Current.Recent.Sort((a, b) => b.LastOpened.CompareTo(a.LastOpened));
                Trim();
                Current.LastFolder ??= old.LastFolder;
                foreach (var (book, place) in old.Reader.Positions)
                    if (Current.Reader.Positions.Count < ReaderSettings.MaxPositions) Current.Reader.Positions.TryAdd(book, place);
                if (Current.Assistant.Provider is null) Current.Assistant = old.Assistant;
            }
            older.TakeOverSecrets();
            _log.Info($"Took over the settings of the SalPDF from the installer ({(everything ? "all" : "recent documents and assistant")}).");
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            _log.Warn($"The settings of the SalPDF from the installer could not be taken over: {ex.Message}");
        }
    }

    /// <summary>One-way import of SalPDF 0.28 settings (Q12): window size, last folder and recent files. The old file is only read.</summary>
    private void ImportLegacy(string? legacyFile)
    {
        if (legacyFile is null || !File.Exists(legacyFile)) return;
        try
        {
            var old = JsonSerializer.Deserialize(File.ReadAllText(legacyFile), LegacySettingsJson.Default.LegacySettings);
            if (old is null) return;
            if (old.WindowWidth >= 480 && old.WindowHeight >= 360) (Current.WindowWidth, Current.WindowHeight) = (old.WindowWidth, old.WindowHeight);
            Current.LastFolder ??= old.LastFolder;
            var now = DateTimeOffset.UtcNow;
            foreach (var (path, i) in old.RecentFiles.Select((p, i) => (p, i)))
                if (!Current.Recent.Exists(r => SamePath(r.Path, path)))
                    Current.Recent.Add(new RecentFile(path, now.AddSeconds(-i)));
            Trim();
            _log.Info($"Imported {old.RecentFiles.Count} recent file(s) from SalPDF 0.28.");
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            _log.Warn($"SalPDF 0.28 settings could not be imported: {ex.Message}");
        }
    }

    public void AddRecent(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        Current.Recent.RemoveAll(r => SamePath(r.Path, path));
        Current.Recent.Insert(0, new RecentFile(path, DateTimeOffset.UtcNow));
        Current.LastFolder = Path.GetDirectoryName(path);
        Trim();
        Save();
    }

    public void RemoveRecent(string path)
    {
        if (Current.Recent.RemoveAll(r => SamePath(r.Path, path)) > 0) Save();
    }

    public void Save()
    {
        if (_path is null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var temporary = _path + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(Current, SettingsJson.Default.AppSettings));
            File.Move(temporary, _path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.Warn($"Settings could not be saved: {ex.Message}");
        }
    }

    private void Trim()
    {
        if (Current.Recent.Count > AppSettings.MaxRecent) Current.Recent.RemoveRange(AppSettings.MaxRecent, Current.Recent.Count - AppSettings.MaxRecent);
    }

    internal static bool SamePath(string a, string b) =>
        string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);
}
