// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

// Verifies that every NuGet package (direct and transitive) recorded in the repository's
// packages.lock.json files has a license on the AGPL-compatible allowlist.
// Usage: dotnet run --project tools/LicenseCheck -- [repoRoot]

using System.Diagnostics;
using System.Text.Json;
using System.Xml.Linq;

var root = Path.GetFullPath(args.Length > 0 ? args[0] : FindRepoRoot(Directory.GetCurrentDirectory()));
var toolDir = Path.Combine(root, "tools", "LicenseCheck");
using var allowDoc = JsonDocument.Parse(File.ReadAllText(Path.Combine(toolDir, "allowlist.json")));
var allowed = allowDoc.RootElement.GetProperty("allowed").EnumerateArray()
    .Select(e => e.GetString()!).ToHashSet(StringComparer.OrdinalIgnoreCase);
var urlMap = allowDoc.RootElement.GetProperty("licenseUrls").EnumerateObject()
    .ToDictionary(p => p.Name.TrimEnd('/'), p => p.Value.GetString()!, StringComparer.OrdinalIgnoreCase);
using var overrideDoc = JsonDocument.Parse(File.ReadAllText(Path.Combine(toolDir, "overrides.json")));
var overrides = overrideDoc.RootElement.GetProperty("packages").EnumerateObject()
    .ToDictionary(p => p.Name, p => p.Value.GetProperty("license").GetString()!, StringComparer.OrdinalIgnoreCase);

var packagesFolder = Environment.GetEnvironmentVariable("NUGET_PACKAGES") ?? QueryGlobalPackagesFolder();
var packages = new SortedDictionary<string, (string Id, string Version, SortedSet<string> UsedBy)>(StringComparer.OrdinalIgnoreCase);
foreach (var lockFile in Directory.EnumerateFiles(root, "packages.lock.json", SearchOption.AllDirectories)
             .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)))
{
    var project = Path.GetRelativePath(root, Path.GetDirectoryName(lockFile)!).Replace('\\', '/');
    using var doc = JsonDocument.Parse(File.ReadAllText(lockFile));
    foreach (var framework in doc.RootElement.GetProperty("dependencies").EnumerateObject())
    foreach (var dependency in framework.Value.EnumerateObject())
    {
        if (dependency.Value.GetProperty("type").GetString() == "Project") continue;
        var version = dependency.Value.GetProperty("resolved").GetString()!;
        var key = $"{dependency.Name}/{version}";
        if (!packages.TryGetValue(key, out var entry))
            packages[key] = entry = (dependency.Name, version, new SortedSet<string>(StringComparer.Ordinal));
        entry.UsedBy.Add(project);
    }
}

var failures = 0;
Console.WriteLine($"{"Package",-60} {"Version",-14} License");
foreach (var (id, version, usedBy) in packages.Values)
{
    var license = overrides.TryGetValue(id, out var forced) ? forced : ReadLicense(packagesFolder, id, version, urlMap);
    var ok = license is not null && IsAllowed(license, allowed);
    if (!ok) failures++;
    Console.WriteLine($"{id,-60} {version,-14} {license ?? "UNKNOWN"}{(ok ? "" : "   <-- NOT ALLOWED")}" +
                      (ok ? "" : $"  (used by {string.Join(", ", usedBy)})"));
}

Console.WriteLine();
Console.WriteLine(failures == 0
    ? $"OK: {packages.Count} packages, all licenses on the AGPL-compatible allowlist."
    : $"FAILED: {failures} of {packages.Count} packages have a missing or disallowed license.");
return failures == 0 ? 0 : 1;

static string? ReadLicense(string packagesFolder, string id, string version, IReadOnlyDictionary<string, string> urlMap)
{
    var nuspec = Path.Combine(packagesFolder, id.ToLowerInvariant(), version.ToLowerInvariant(), $"{id.ToLowerInvariant()}.nuspec");
    if (!File.Exists(nuspec)) return null;
    var metadata = XDocument.Load(nuspec).Root?.Elements().FirstOrDefault(e => e.Name.LocalName == "metadata");
    var license = metadata?.Elements().FirstOrDefault(e => e.Name.LocalName == "license");
    if (license is not null && (string?)license.Attribute("type") == "expression") return license.Value.Trim();
    var url = metadata?.Elements().FirstOrDefault(e => e.Name.LocalName == "licenseUrl")?.Value.Trim().TrimEnd('/');
    return url is not null && urlMap.TryGetValue(url, out var mapped) ? mapped : null;
}

// Supports SPDX expressions with OR / AND and parentheses (WITH exceptions are rejected for manual review).
static bool IsAllowed(string expression, IReadOnlySet<string> allowed)
{
    var tokens = expression.Replace("(", " ( ", StringComparison.Ordinal).Replace(")", " ) ", StringComparison.Ordinal)
        .Split(' ', StringSplitOptions.RemoveEmptyEntries);
    var position = 0;
    bool ParseOr()
    {
        var value = ParseAnd();
        while (position < tokens.Length && tokens[position].Equals("OR", StringComparison.OrdinalIgnoreCase))
        { position++; value = ParseAnd() | value; }
        return value;
    }
    bool ParseAnd()
    {
        var value = ParseAtom();
        while (position < tokens.Length && tokens[position].Equals("AND", StringComparison.OrdinalIgnoreCase))
        { position++; value = ParseAtom() & value; }
        return value;
    }
    bool ParseAtom()
    {
        if (position >= tokens.Length) return false;
        var token = tokens[position++];
        if (token == "(") { var inner = ParseOr(); position++; return inner; }
        return allowed.Contains(token);
    }
    try { return ParseOr() && position == tokens.Length; }
    catch (IndexOutOfRangeException) { return false; }
}

static string QueryGlobalPackagesFolder()
{
    using var process = Process.Start(new ProcessStartInfo("dotnet", "nuget locals global-packages --list")
        { RedirectStandardOutput = true, UseShellExecute = false })!;
    var output = process.StandardOutput.ReadToEnd();
    process.WaitForExit();
    var marker = "global-packages:";
    var index = output.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
    return index < 0 ? throw new InvalidOperationException("Cannot locate the NuGet global packages folder.")
        : output[(index + marker.Length)..].Trim();
}

static string FindRepoRoot(string start)
{
    for (var dir = new DirectoryInfo(start); dir is not null; dir = dir.Parent)
        if (File.Exists(Path.Combine(dir.FullName, "global.json"))) return dir.FullName;
    throw new InvalidOperationException("Run inside the SalPDF repository.");
}
