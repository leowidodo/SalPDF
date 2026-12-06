// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace SalPDF.Conversion.Text;

/// <summary>
/// Reads printed values the way Indonesian and English documents write them, for automation: numbers
/// (<c>Rp 1.234.567,50</c>, <c>1,234,567.50</c>, <c>(250.000)</c>) become invariant decimals and dates (<c>15/03/2026</c>,
/// <c>15 Maret 2026</c>, <c>March 15, 2026</c>, <c>2026-03-15</c>) become ISO dates. Identifiers stay text: a value with a
/// leading zero (<c>000123</c>), letters (<c>INV-001</c>) or more than 15 digits (account and tax numbers) is not a number.
/// </summary>
public static partial class ValueNormalizer
{
    private static readonly string[] Currencies = ["Rp.", "Rp", "IDR", "USD", "US$", "SGD", "EUR", "$", "€", "£", "¥"];

    private static readonly Dictionary<string, int> Months = new(StringComparer.OrdinalIgnoreCase)
    {
        ["januari"] = 1, ["january"] = 1, ["jan"] = 1,
        ["februari"] = 2, ["pebruari"] = 2, ["february"] = 2, ["feb"] = 2, ["peb"] = 2,
        ["maret"] = 3, ["march"] = 3, ["mar"] = 3,
        ["april"] = 4, ["apr"] = 4,
        ["mei"] = 5, ["may"] = 5,
        ["juni"] = 6, ["june"] = 6, ["jun"] = 6,
        ["juli"] = 7, ["july"] = 7, ["jul"] = 7,
        ["agustus"] = 8, ["august"] = 8, ["agu"] = 8, ["agt"] = 8, ["aug"] = 8,
        ["september"] = 9, ["sep"] = 9, ["sept"] = 9,
        ["oktober"] = 10, ["october"] = 10, ["okt"] = 10, ["oct"] = 10,
        ["november"] = 11, ["nopember"] = 11, ["nov"] = 11, ["nop"] = 11,
        ["desember"] = 12, ["december"] = 12, ["des"] = 12, ["dec"] = 12,
    };

    /// <summary>The kind of <paramref name="value"/>, its normal form and the currency printed with a number.</summary>
    public static (ValueKind Kind, string Normalized, string? Currency) Normalize(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var text = value.Trim();
        if (TryDate(text, out var date)) return (ValueKind.Date, date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), null);
        if (TryNumber(text, out var number, out var currency))
            return (ValueKind.Number, number.ToString(CultureInfo.InvariantCulture), currency);
        return (ValueKind.Text, text, null);
    }

    /// <summary>A printed amount or count; false for identifiers and anything that is not only a number (and a currency).</summary>
    public static bool TryNumber(string value, out decimal number, out string? currency)
    {
        ArgumentNullException.ThrowIfNull(value);
        number = 0;
        currency = null;
        var text = value.Trim();
        var negative = false;
        if (text.Length > 2 && text[0] == '(' && text[^1] == ')')
        {
            negative = true;
            text = text[1..^1].Trim();
        }
        foreach (var symbol in Currencies)
        {
            if (text.StartsWith(symbol, StringComparison.OrdinalIgnoreCase))
            {
                currency = Currency(symbol);
                text = text[symbol.Length..].Trim();
                break;
            }
            if (text.EndsWith(symbol, StringComparison.OrdinalIgnoreCase) && symbol.Length > 1)
            {
                currency = Currency(symbol);
                text = text[..^symbol.Length].Trim();
                break;
            }
        }
        if (text.StartsWith('-') || text.StartsWith('−'))
        {
            negative = !negative;
            text = text[1..].Trim();
        }
        // ",-" and ".-" after rupiah amounts ("Rp 50.000,-") mean no cents.
        if (text.EndsWith(",-", StringComparison.Ordinal) || text.EndsWith(".-", StringComparison.Ordinal)) text = text[..^2];
        text = text.Replace(" ", "", StringComparison.Ordinal).Replace(" ", "", StringComparison.Ordinal);
        if (!NumberShape().IsMatch(text)) return false;
        var digits = text.Count(char.IsAsciiDigit);
        if (digits > 15) return false; // account, tax and phone numbers
        if (text.Length > 1 && text[0] == '0' && char.IsAsciiDigit(text[1])) return false; // 000123 is an identifier

        var lastDot = text.LastIndexOf('.');
        var lastComma = text.LastIndexOf(',');
        string invariant;
        if (lastDot >= 0 && lastComma >= 0)
        {
            // Both: the last one is the decimal separator.
            var decimalSeparator = lastDot > lastComma ? '.' : ',';
            var thousands = decimalSeparator == '.' ? ',' : '.';
            invariant = text.Replace(thousands.ToString(), "", StringComparison.Ordinal).Replace(decimalSeparator, '.');
        }
        else if (lastDot >= 0 || lastComma >= 0)
        {
            var separator = lastDot >= 0 ? '.' : ',';
            var count = text.Count(c => c == separator);
            var after = text.Length - text.LastIndexOf(separator) - 1;
            // Several, or one followed by exactly three digits: thousands (Indonesian "12.500" is twelve thousand five hundred).
            invariant = count > 1 || after == 3
                ? text.Replace(separator.ToString(), "", StringComparison.Ordinal)
                : text.Replace(separator, '.');
            if (count > 1 && !ThousandGroups(text, separator)) return false;
        }
        else invariant = text;
        if (!decimal.TryParse(invariant, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out number)) return false;
        if (negative) number = -number;
        return true;
    }

    /// <summary>A printed date; day before month for numeric dates (Indonesian), except the ISO year-first form.</summary>
    public static bool TryDate(string value, out DateOnly date)
    {
        ArgumentNullException.ThrowIfNull(value);
        date = default;
        var text = value.Trim().TrimEnd('.');
        var match = IsoDate().Match(text);
        if (match.Success) return Make(Int(match, "y"), Int(match, "m"), Int(match, "d"), out date);
        match = NumericDate().Match(text);
        if (match.Success)
        {
            int day = Int(match, "a"), month = Int(match, "b");
            // 03/15/2026 can only be month first.
            if (month > 12 && day <= 12) (day, month) = (month, day);
            return Make(Int(match, "y"), month, day, out date);
        }
        match = DayMonthNameDate().Match(text);
        if (match.Success && Months.TryGetValue(match.Groups["m"].Value.TrimEnd('.'), out var m1))
            return Make(Int(match, "y"), m1, Int(match, "d"), out date);
        match = MonthNameDayDate().Match(text);
        if (match.Success && Months.TryGetValue(match.Groups["m"].Value.TrimEnd('.'), out var m2))
            return Make(Int(match, "y"), m2, Int(match, "d"), out date);
        return false;
    }

    /// <summary>
    /// Text as it should be compared and searched: ligatures split (ﬁ → fi), no-break and odd spaces made spaces, soft
    /// hyphens and zero-width characters removed. Letters, digits and punctuation are otherwise kept exactly.
    /// </summary>
    public static string CleanText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        StringBuilder? builder = null;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            string? replacement = c switch
            {
                '­' or '​' or '‌' or '‍' or '⁠' or '﻿' => "",
                ' ' or ' ' or ' ' or ' ' or ' ' or ' ' or ' ' or ' ' or ' '
                    or ' ' or ' ' or ' ' or ' ' or ' ' or '　' or '\t' => " ",
                >= 'ﬀ' and <= 'ﬆ' => c.ToString().Normalize(NormalizationForm.FormKC),
                _ when char.IsControl(c) && c != '\n' => "",
                _ => null,
            };
            if (replacement is null)
            {
                builder?.Append(c);
                continue;
            }
            builder ??= new StringBuilder(text.Length).Append(text, 0, i);
            builder.Append(replacement);
        }
        return builder?.ToString() ?? text;
    }

    private static bool ThousandGroups(string text, char separator)
    {
        var groups = text.Split(separator);
        return groups[0].Length is >= 1 and <= 3 && groups.Skip(1).All(g => g.Length == 3);
    }

    private static string Currency(string symbol) => symbol switch
    {
        "Rp" or "Rp." or "IDR" => "IDR",
        "$" or "US$" or "USD" => "USD",
        "€" or "EUR" => "EUR",
        "£" => "GBP",
        "¥" => "JPY",
        _ => symbol.ToUpperInvariant(),
    };

    private static int Int(Match match, string group) => int.Parse(match.Groups[group].Value, CultureInfo.InvariantCulture);

    private static bool Make(int year, int month, int day, out DateOnly date)
    {
        date = default;
        if (year is < 1900 or > 2200 || month is < 1 or > 12 || day < 1 || day > DateTime.DaysInMonth(year, month)) return false;
        date = new DateOnly(year, month, day);
        return true;
    }

    [GeneratedRegex(@"^\d[\d.,]*$", RegexOptions.CultureInvariant)]
    private static partial Regex NumberShape();

    [GeneratedRegex(@"^(?<y>\d{4})-(?<m>\d{1,2})-(?<d>\d{1,2})$", RegexOptions.CultureInvariant)]
    private static partial Regex IsoDate();

    [GeneratedRegex(@"^(?<a>\d{1,2})[/.\-](?<b>\d{1,2})[/.\-](?<y>\d{4})$", RegexOptions.CultureInvariant)]
    private static partial Regex NumericDate();

    [GeneratedRegex(@"^(?<d>\d{1,2})[\s\-]+(?<m>[A-Za-z]{3,9}\.?)[\s\-]+(?<y>\d{4})$", RegexOptions.CultureInvariant)]
    private static partial Regex DayMonthNameDate();

    [GeneratedRegex(@"^(?<m>[A-Za-z]{3,9}\.?)\s+(?<d>\d{1,2}),?\s+(?<y>\d{4})$", RegexOptions.CultureInvariant)]
    private static partial Regex MonthNameDayDate();
}
