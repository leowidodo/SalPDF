// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Globalization;
using System.Text.Json;
using Avalonia.Platform;
using SalPDF.UI.Resources;
using SalPDF.UI.ViewModels;

namespace SalPDF.UI.Guide;

/// <summary>One guide: what it solves, its steps, what to know, and the practice documents it uses.</summary>
public sealed record GuidePage(string Id, string Chapter, string Title, string Problem, IReadOnlyList<string> Steps,
    IReadOnlyList<string> Notes, IReadOnlyList<string> Related, IReadOnlyList<string> Samples, string SearchWords);

public enum GuideTextKind
{
    Plain,

    /// <summary>The name of a button or choice, as the application shows it.</summary>
    Label,

    /// <summary>A key to press.</summary>
    Key,
}

/// <summary>
/// The guide in one language. Its text and pictures are in the repository folder <c>guide</c>, shared with the web pages
/// and carried inside the application, so it works offline. Names of buttons are written as resource keys
/// (<c>{Save}</c>) and shown in the wording of the application itself.
/// </summary>
public sealed class GuideBook
{
    private const string Folder = "avares://SalPDF.UI/Assets/Guide/";

    private GuideBook(string language, string title, string intro, IReadOnlyList<(string Id, string Title)> chapters, IReadOnlyList<GuidePage> pages)
    {
        (Language, Title, Intro, Chapters, Pages) = (language, title, intro, chapters, pages);
    }

    /// <summary>The language of the text: <c>id</c> or <c>en</c>, which the other interface languages use too.</summary>
    public string Language { get; }

    public string Title { get; }

    public string Intro { get; }

    public IReadOnlyList<(string Id, string Title)> Chapters { get; }

    public IReadOnlyList<GuidePage> Pages { get; }

    /// <summary>The guide for the language of the interface.</summary>
    public static GuideBook Current => Load(CultureInfo.CurrentUICulture.TwoLetterISOLanguageName);

    public static GuideBook Load(string language)
    {
        language = language == "id" ? "id" : "en";
        using var stream = Open($"content/{language}.json");
        using var json = JsonDocument.Parse(stream);
        var root = json.RootElement;
        var samples = root.GetProperty("samples");
        var pages = root.GetProperty("guides").EnumerateArray().Select(g => new GuidePage(
            Text(g, "id"), Text(g, "chapter"), Text(g, "title"), Text(g, "problem"), List(g, "steps"), List(g, "notes"), List(g, "related"),
            [.. Text(g, "sample").Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(s => Text(samples, s))], Text(g, "search"))).ToList();
        return new GuideBook(language, Text(root, "title"), Text(root, "intro"),
            [.. root.GetProperty("chapters").EnumerateObject().Select(c => (c.Name, c.Value.GetString()!))], pages);

        static string Text(JsonElement e, string name) => e.GetProperty(name).GetString()!;
        static IReadOnlyList<string> List(JsonElement e, string name) => [.. e.GetProperty(name).EnumerateArray().Select(v => v.GetString()!)];
    }

    /// <summary>A file of the guide, such as <c>images/en/print.json</c>.</summary>
    internal static Stream Open(string path) => AssetLoader.Open(new Uri(Folder + Uri.EscapeDataString(path).Replace("%2F", "/", StringComparison.Ordinal)));

    public Stream OpenSample(string name) => Open($"samples/{Language}/{name}");

    /// <summary>
    /// The guides that have every word of <paramref name="search"/>, those with it in the title first; all when it is empty.
    /// </summary>
    public IReadOnlyList<GuidePage> Find(string? search)
    {
        var words = (search ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return Pages;
        var compare = CultureInfo.InvariantCulture.CompareInfo;
        bool Has(string text, string word) => compare.IndexOf(text, word, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0;
        return [.. Pages
            .Where(p => words.All(w => Has(p.Title, w) || Has(p.SearchWords, w) || Has(p.Problem, w) || p.Steps.Concat(p.Notes).Any(s => Has(Plain(s), w))))
            .OrderByDescending(p => words.Count(w => Has(p.Title, w)) * 2 + words.Count(w => Has(p.SearchWords, w)))];
    }

    /// <summary>The parts of a text of the guide: plain, <c>{ResourceKey}</c> and <c>`key`</c>.</summary>
    public static IReadOnlyList<(string Text, GuideTextKind Kind)> Parts(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var parts = new List<(string, GuideTextKind)>();
        var from = 0;
        while (from < text.Length)
        {
            var at = text.AsSpan(from).IndexOfAny('{', '`');
            if (at < 0) break;
            at += from;
            var end = text.IndexOf(text[at] == '{' ? '}' : '`', at + 1);
            if (end < 0) break;
            if (at > from) parts.Add((text[from..at], GuideTextKind.Plain));
            var inside = text[(at + 1)..end];
            parts.Add(text[at] == '{' ? (Label(inside), GuideTextKind.Label) : (inside, GuideTextKind.Key));
            from = end + 1;
        }
        if (from < text.Length) parts.Add((text[from..], GuideTextKind.Plain));
        return parts;
    }

    public static string Plain(string text) => string.Concat(Parts(text).Select(p => p.Text));

    /// <summary>A label of the interface as it reads in a sentence: without the dots of a menu item and its access key.</summary>
    internal static string Label(string key)
    {
        var text = Strings.ResourceManager.GetString(key, Strings.Culture) ?? key;
        text = System.Text.RegularExpressions.Regex.Replace(text, @"\(_\w\)", "").Replace("_", "", StringComparison.Ordinal);
        return string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).TrimEnd('…', '.', ':', ' ');
    }

    /// <summary>The guide that explains a dialog, or null when there is none.</summary>
    internal static string? For(DialogViewModel? dialog) => dialog switch
    {
        PasswordSecurityDialogViewModel => "protect",
        WatermarkDialogViewModel => "watermark",
        MergeDialogViewModel or InsertDialogViewModel or SplitDialogViewModel or ExtractDialogViewModel or CompressDialogViewModel => "organize",
        PrintDialogViewModel => "print",
        ConvertDialogViewModel { Target: ConvertTarget.Word } => "to-word",
        ConvertDialogViewModel { Target: ConvertTarget.Excel } => "to-excel",
        RestructureScanDialogViewModel or EnhanceScanDialogViewModel => "restructure-scan",
        AssistantSettingsDialogViewModel => "ai-key",
        RemoveBackgroundDialogViewModel => "insert",
        _ => null,
    };

    /// <summary>The guide for what is being done with a document, or null when nothing in particular is.</summary>
    internal static string? For(DocumentViewModel? document) => document switch
    {
        null => null,
        { Assistant.IsOpen: true } => "ai-ask",
        { IsEditTool: true } => "edit-scan",
        { IsObjectTool: true } => "insert",
        { IsAreaTool: true } => "select-area",
        { Typing: not null } => "edit-text",
        { IsSignaturesPanel: true } => "signatures",
        _ => null,
    };
}
