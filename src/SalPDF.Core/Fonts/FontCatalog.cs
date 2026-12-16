// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

namespace SalPDF.Core.Fonts;

/// <summary>
/// The fonts a text box can use: the standard faces every PDF reader has (Helvetica, Times, Courier; nothing is
/// embedded for them) and the fonts installed in <c>folders</c> (embedded, cut down to the glyphs the text uses).
/// The folders are read once, when a font is first asked for.
/// </summary>
public sealed class FontCatalog
{
    /// <summary>The standard families, in the order a menu shows them.</summary>
    public static readonly IReadOnlyList<string> Standard = ["Helvetica", "Times", "Courier"];

    private static readonly string[] Extensions = [".ttf", ".ttc", ".otf", ".otc"];

    private readonly string[] _folders;
    private readonly Lazy<Dictionary<string, List<FontFace>>> _faces;

    public FontCatalog(IEnumerable<string> folders)
    {
        ArgumentNullException.ThrowIfNull(folders);
        _folders = [.. folders.Where(f => !string.IsNullOrWhiteSpace(f)).Distinct(StringComparer.Ordinal)];
        _faces = new Lazy<Dictionary<string, List<FontFace>>>(Scan, LazyThreadSafetyMode.ExecutionAndPublication);
    }

    /// <summary>No installed fonts: the standard faces only.</summary>
    public static FontCatalog Empty { get; } = new([]);

    /// <summary>The catalog text boxes use; the app sets it once at start with the system's font folders.</summary>
    public static FontCatalog Current { get; set; } = Empty;

    /// <summary>The installed families that can be embedded, sorted; the standard ones are not among them.</summary>
    public IReadOnlyList<string> Families => [.. _faces.Value.Keys.Where(f => !IsStandard(f)).Order(StringComparer.CurrentCultureIgnoreCase)];

    public static bool IsStandard(string family) => Standard.Contains(family, StringComparer.OrdinalIgnoreCase);

    /// <summary>The face of <paramref name="family"/> closest to the style asked for (bold and italic first, then bold,
    /// then regular), or null when no such family is installed.</summary>
    public FontFace? Find(string family, bool bold, bool italic)
    {
        ArgumentNullException.ThrowIfNull(family);
        if (!_faces.Value.TryGetValue(family, out var faces)) return null;
        return faces.FirstOrDefault(f => f.Bold == bold && f.Italic == italic)
            ?? faces.FirstOrDefault(f => f.Bold == bold && !f.Italic)
            ?? faces.FirstOrDefault(f => !f.Bold && !f.Italic)
            ?? faces[0];
    }

    /// <summary>
    /// The installed face of exactly this style, its family written with or without spaces (a PDF font name has none), or null.
    /// </summary>
    public FontFace? FindExact(string family, bool bold, bool italic)
    {
        ArgumentNullException.ThrowIfNull(family);
        static string Plain(string s) => s.Replace(" ", "", StringComparison.Ordinal);
        var wanted = Plain(family);
        return _faces.Value.FirstOrDefault(f => Plain(f.Key).Equals(wanted, StringComparison.OrdinalIgnoreCase)).Value?
            .FirstOrDefault(f => f.Bold == bold && f.Italic == italic);
    }

    /// <summary>The face as a font file of its own (see <see cref="FontFile.ExtractFace"/>), or null when it cannot be read.</summary>
    public static byte[]? Load(FontFace face)
    {
        ArgumentNullException.ThrowIfNull(face);
        try
        {
            return FontFile.ExtractFace(File.ReadAllBytes(face.Path), face.Index);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    private Dictionary<string, List<FontFace>> Scan()
    {
        var faces = new Dictionary<string, List<FontFace>>(StringComparer.OrdinalIgnoreCase);
        foreach (var folder in _folders)
        {
            try
            {
                if (!Directory.Exists(folder)) continue;
                var files = Directory.EnumerateFiles(folder, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true });
                foreach (var file in files)
                {
                    if (!Extensions.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase)) continue;
                    foreach (var face in FontFile.ReadFaces(file))
                    {
                        if (!face.Embeddable || face.Family.StartsWith('.')) continue;
                        if (!faces.TryGetValue(face.Family, out var list)) faces[face.Family] = list = [];
                        if (!list.Exists(f => f.Bold == face.Bold && f.Italic == face.Italic)) list.Add(face);
                    }
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // a folder that cannot be read has no fonts for us
            }
        }
        return faces;
    }
}
