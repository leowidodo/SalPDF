// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Text;

namespace SalPDF.Core.Editing;

/// <summary>Font family names from PDF font names, to show the original font and find it on the system.</summary>
public static class FontNames
{
    /// <summary>
    /// The family of a PDF font name without subset tag, style and PostScript suffixes, with spaces between its words:
    /// "ABCDEF+Calibri-Bold" → "Calibri", "TimesNewRomanPS-BoldMT" → "Times New Roman", "Arial,Bold" → "Arial".
    /// </summary>
    public static string Family(string pdfName)
    {
        var raw = RawFamily(pdfName);
        var words = new StringBuilder(raw.Length + 4);
        for (var i = 0; i < raw.Length; i++)
        {
            var c = raw[i];
            if (i > 0 && char.IsUpper(c) && char.IsLower(raw[i - 1])) words.Append(' ');
            words.Append(c);
        }
        return words.ToString();
    }

    /// <summary>The family as written in the PDF name, without spaces added ("TimesNewRoman", "DejaVuSans").</summary>
    public static string RawFamily(string pdfName)
    {
        ArgumentNullException.ThrowIfNull(pdfName);
        var name = pdfName.Trim();
        if (name.Length > 7 && name[6] == '+' && name[..6].All(char.IsAsciiLetterUpper)) name = name[7..];
        var cut = name.IndexOfAny(['-', ',']);
        if (cut > 0) name = name[..cut];
        foreach (var suffix in (string[])["PSMT", "PS", "MT"])
            if (name.Length > suffix.Length + 2 && name.EndsWith(suffix, StringComparison.Ordinal))
            {
                name = name[..^suffix.Length];
                break;
            }
        return name.Length == 0 ? pdfName : name;
    }
}
