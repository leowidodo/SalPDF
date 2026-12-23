// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Text;
using SalPDF.Core.Fonts;
using SalPDF.Engine;

namespace SalPDF.Core.Editing;

/// <summary>
/// How wide characters are in the fonts of a page, measured once so that a paragraph can be laid out again on every key
/// without asking the engine. A width is for size 1.
/// </summary>
public sealed class TextWidths
{
    private sealed record Table(Dictionary<int, double> Own, Dictionary<int, double> Standard);

    private readonly Dictionary<(string, StandardFont, TextStyle), Table> _tables = [];

    /// <summary>What is measured for every look: what can be typed on most keyboards.</summary>
    private static readonly string Ascii = string.Concat(Enumerable.Range(0x20, 0x5F).Select(c => (char)c));
    private static readonly string Latin = string.Concat(Enumerable.Range(0xA0, 0x60).Where(c => c != 0xAD).Select(c => (char)c)) + "–—‘’“”•…€";

    /// <summary>The width in the page's own font, or null when it cannot set the character.</summary>
    public double? Own(TextLook look, Rune c) =>
        _tables.TryGetValue(Key(look), out var table) && table.Own.TryGetValue(c.Value, out var width) ? width : null;

    /// <summary>The width in the standard face that is used instead.</summary>
    public double Standard(TextLook look, Rune c) =>
        _tables.TryGetValue(Key(look), out var table) && table.Standard.TryGetValue(c.Value, out var width) ? width : 0.55;

    /// <summary>Whether every character was measured in this look.</summary>
    public bool Knows(TextLook look, string text) =>
        _tables.TryGetValue(Key(look), out var table) && (text ?? "").EnumerateRunes().All(r => r.Value == '\n' || table.Standard.ContainsKey(r.Value));

    /// <summary>Takes over what <paramref name="more"/> measured.</summary>
    public void Add(TextWidths more)
    {
        ArgumentNullException.ThrowIfNull(more);
        foreach (var (key, table) in more._tables)
        {
            if (!_tables.TryGetValue(key, out var mine))
            {
                _tables[key] = table;
                continue;
            }
            foreach (var (c, width) in table.Own) mine.Own[c] = width;
            foreach (var (c, width) in table.Standard) mine.Standard[c] = width;
        }
    }

    private static (string, StandardFont, TextStyle) Key(TextLook look) => (look.FontName, look.Font, look.Style);

    /// <summary>Measures the usual characters and those of <paramref name="text"/> in each of <paramref name="looks"/>.</summary>
    internal static TextWidths Measure(IPdfDocument document, IPageFonts? fonts, IEnumerable<TextLook> looks, string text)
    {
        var widths = new TextWidths();
        foreach (var look in looks.DistinctBy(Key))
        {
            var table = widths._tables[Key(look)] = new Table([], []);
            string[] groups = [Ascii, string.Concat(text.EnumerateRunes().Where(r => r.Value is not ('\n' or '\r')).Distinct()), Latin];
            foreach (var c in string.Concat(groups).EnumerateRunes().Distinct())
                table.Standard[c.Value] = document.MeasureText(c.ToString(), 1000, look.Font, look.Style) / 1000;
            if (fonts is null || look.FontName.Length == 0) continue;
            byte[]? installed = null;
            var searched = false;
            foreach (var group in groups)
            {
                var missing = Take(group);
                if (missing.Length == 0) continue;
                // The page usually has only the characters it shows; the same font may be installed here.
                if (!searched) installed = Installed(look);
                searched = true;
                if (installed is null) break;
                if (fonts.AddFile(look.FontName, installed, missing)) Take(missing);
                else
                    foreach (var c in missing.EnumerateRunes().Where(c => group != Latin && fonts.AddFile(look.FontName, installed, c.ToString()))) Take(c.ToString());
            }

            // Measures what the font has; returns the rest.
            string Take(string characters)
            {
                var missing = new StringBuilder();
                foreach (var c in characters.EnumerateRunes())
                    if (fonts.Measure(look.FontName, c.ToString(), 1000) is { } width) table.Own[c.Value] = width / 1000;
                    else missing.Append(c.ToString());
                return missing.ToString();
            }
        }
        return widths;
    }

    private static byte[]? Installed(TextLook look) =>
        FontCatalog.Current.FindExact(FontNames.RawFamily(look.FontName), look.Style.HasFlag(TextStyle.Bold), look.Style.HasFlag(TextStyle.Italic)) is { } face
            ? FontCatalog.Load(face) : null;
}
