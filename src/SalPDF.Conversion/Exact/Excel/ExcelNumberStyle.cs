// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Text.RegularExpressions;

namespace SalPDF.Conversion.Exact.Excel;

/// <summary>How the numbers of a page are written.</summary>
internal enum ExcelNumberStyle
{
    /// <summary>1,234.56 (English).</summary>
    DecimalPoint,

    /// <summary>1.234,56 (Indonesian and most of Europe).</summary>
    DecimalComma,

    /// <summary>Nothing in the document tells whether 110.000 is a hundred and ten thousand or a hundred and ten.</summary>
    Unclear
}

/// <summary>A value of the page as the number style is read from it: its text and its place in points.</summary>
internal readonly record struct ExcelNumberText(string Text, double Left, double Top, double Right, double Bottom);

/// <summary>
/// Finds how the numbers of a document are written. Most numbers say it themselves (12.50, 1.250,00, 1.250.000), but
/// "110.000" does not: it is 110000 in an Indonesian price list and 110 with three decimals in an English table of
/// weights, and reading it the wrong way makes every sum wrong by a factor of 1000. So the evidence is asked in this
/// order, the surest first, and the first that answers decides:
/// <list type="number">
/// <item>the other numbers of the page, each value one vote;</item>
/// <item>the other numbers of the whole document, also those inside text ("Rp 1.250.000", "10,5 %");</item>
/// <item>the columns: 500 above 7.500 groups thousands (three decimals would be written 500.000), 1250 above 7.500 does not;</item>
/// <item>rupiah or dong: money without decimals, so three digits after a dot are thousands;</item>
/// <item>the language of the text.</item>
/// </list>
/// When none answers, a number such as 110.000 stays text (<see cref="ExcelNumberStyle.Unclear"/>). Text shows exactly
/// what the PDF shows and Excel leaves it out of a sum, which the user notices; a guess would give a total that looks
/// right and is wrong 1000 times. The other numbers of such a page are read as in English, where 3,300 is 3300.
/// </summary>
internal sealed partial class ExcelNumberEvidence
{
    private readonly ExcelNumberStyle _document;
    private readonly bool _dottedMoney;

    public ExcelNumberEvidence(IReadOnlyList<IReadOnlyList<ExcelNumberText>> pages)
    {
        ArgumentNullException.ThrowIfNull(pages);
        var texts = pages.SelectMany(page => page.Select(value => value.Text)).ToArray();
        var dots = texts.Any(text => DotGroups().IsMatch(text));
        var commas = texts.Any(text => CommaGroups().IsMatch(text));
        // Amounts in rupiah are at least hundreds, so a document about them groups thousands somewhere: with dots or with commas.
        _dottedMoney = dots && !commas && texts.Any(text => MoneyWithoutDecimals().IsMatch(text));
        _document = Document(pages, texts, _dottedMoney, commas);
    }

    /// <summary>The style of a page of the document.</summary>
    public ExcelNumberStyle Of(IEnumerable<ExcelNumberText> page)
    {
        var votes = page.Sum(value => Vote(value.Text, _dottedMoney));
        return votes == 0 ? _document : votes > 0 ? ExcelNumberStyle.DecimalComma : ExcelNumberStyle.DecimalPoint;
    }

    /// <summary>Whether <paramref name="text"/> is a number that means something else in each style: one dot with
    /// exactly three digits behind it (110.000).</summary>
    public static bool IsUnclear(string text) => OneDotGroup().IsMatch(Unsigned(text));

    private static ExcelNumberStyle Document(IReadOnlyList<IReadOnlyList<ExcelNumberText>> pages, string[] texts, bool dottedMoney, bool commas)
    {
        var votes = texts.Sum(text => Vote(text, dottedMoney)) + texts.Sum(VotesInText);
        if (votes == 0) votes = pages.Sum(ColumnVotes);
        if (votes != 0) return votes > 0 ? ExcelNumberStyle.DecimalComma : ExcelNumberStyle.DecimalPoint;
        // Both 12.500 and 3,300: only one of the signs can group thousands, and money and language do not say which.
        // English as before; the Indonesian reading would turn 110,000 (Excel in English, text in Indonesian) into 110.
        if (commas) return ExcelNumberStyle.DecimalPoint;
        if (dottedMoney) return ExcelNumberStyle.DecimalComma;

        var indonesian = texts.Sum(text => IndonesianWords().Count(text));
        var english = texts.Sum(text => EnglishWords().Count(text));
        if (indonesian > english) return ExcelNumberStyle.DecimalComma;
        // Prices are not written with three decimals in English either, and Indonesian price lists often have English
        // headers: a price column leaves it open.
        if (english > indonesian && !texts.Any(text => EnglishPrice().IsMatch(text))) return ExcelNumberStyle.DecimalPoint;
        return ExcelNumberStyle.Unclear;
    }

    /// <summary>+1: a value that can only be written with a decimal comma, -1: only with a decimal point, 0: neither
    /// (110.000 and 3,300 have two readings).</summary>
    /// <param name="dottedMoney">The document has amounts in rupiah grouped with dots; 1.1 and 1.2 are then the numbers of
    /// the items (a bill of quantities), not decimals.</param>
    private static int Vote(string text, bool dottedMoney)
    {
        var value = Unsigned(text);
        if (value.Length == 0 || !char.IsAsciiDigit(value[0])) return 0;
        if (OnlyDecimalComma().IsMatch(value)) return 1;
        if (!OnlyDecimalPoint().IsMatch(value)) return 0;
        return dottedMoney && ItemNumber().IsMatch(value) ? 0 : -1;
    }

    /// <summary>The votes of the numbers inside a text: those with thousands and decimals or several groups, and those
    /// with a unit or a currency, as other numbers in text may be sections, dates or times.</summary>
    private static int VotesInText(string text)
    {
        if (Vote(text, false) != 0) return 0; // the whole value: counted already
        var votes = 0;
        foreach (Match match in NumberInText().Matches(text))
        {
            var number = match.Groups["number"].Value;
            var grouped = SeveralGroups().IsMatch(number);
            if (grouped || match.Groups["unit"].Success || match.Groups["money"].Success) votes += Vote(number, false);
            // "Rp 110.000" and "Rp 110,000": the sign groups thousands, there are no decimals.
            if (match.Groups["money"].Success && !grouped)
                votes += OneDotGroup().IsMatch(number) ? 1 : OneCommaGroup().IsMatch(number) ? -1 : 0;
        }
        return votes;
    }

    /// <summary>The votes of whole numbers standing in one column with numbers such as 7.500, right under or above them:
    /// up to three digits (500) means that the dot groups thousands, four or more (1250) that it does not.</summary>
    private static int ColumnVotes(IReadOnlyList<ExcelNumberText> page)
    {
        var unclear = page.Where(value => IsUnclear(value.Text)).ToArray();
        if (unclear.Length == 0) return 0;
        var votes = 0;
        foreach (var value in page)
        {
            var text = Unsigned(value.Text);
            if (!WholeNumber().IsMatch(text) || Year().IsMatch(text)) continue;
            var height = value.Bottom - value.Top;
            // Not a page number or the number of a column, which stand further away or are not aligned.
            if (!unclear.Any(other => Math.Abs(other.Right - value.Right) <= 1.5 &&
                                      Math.Max(other.Top - value.Bottom, value.Top - other.Bottom) <= 2.5 * height)) continue;
            votes += text.Length <= 3 ? 1 : -1;
        }
        return votes;
    }

    private static string Unsigned(string text) => text.Trim().TrimStart('-');

    // A zero in front cannot be a group of thousands: 0.125 has decimals.
    [GeneratedRegex(@"^(\d+,\d{1,2}|\d+,\d{4,}|0,\d{3}|\d{4,},\d{3}|\d{1,3}(\.\d{3})+,\d+|\d{1,3}(\.\d{3}){2,})$")]
    private static partial Regex OnlyDecimalComma();

    [GeneratedRegex(@"^(\d+\.\d{1,2}|\d+\.\d{4,}|0\.\d{3}|\d{4,}\.\d{3}|\d{1,3}(,\d{3})+\.\d+|\d{1,3}(,\d{3}){2,})$")]
    private static partial Regex OnlyDecimalPoint();

    [GeneratedRegex(@"^[1-9]\d{0,2}\.\d{3}$")]
    private static partial Regex OneDotGroup();

    [GeneratedRegex(@"^[1-9]\d{0,2},\d{3}$")]
    private static partial Regex OneCommaGroup();

    [GeneratedRegex(@"^\d{1,3}([.,]\d{3}){2,}$|^\d{1,3}(\.\d{3})+,\d+$|^\d{1,3}(,\d{3})+\.\d+$")]
    private static partial Regex SeveralGroups();

    [GeneratedRegex(@"(?<![\d.,])[1-9]\d{0,2}(\.\d{3})+(?![\d.]*\d)")]
    private static partial Regex DotGroups();

    [GeneratedRegex(@"(?<![\d.,])[1-9]\d{0,2}(,\d{3})+(?![\d,]*\d)")]
    private static partial Regex CommaGroups();

    [GeneratedRegex(@"^[1-9]\d?\.[1-9]\d?$")]
    private static partial Regex ItemNumber();

    [GeneratedRegex(@"^(0|[1-9]\d*)$")]
    private static partial Regex WholeNumber();

    [GeneratedRegex(@"^(19|20)\d\d$")]
    private static partial Regex Year();

    [GeneratedRegex(@"(?<![\p{L}\d.,/-])(?<money>(Rp|RP|IDR|VND|₫)[.:]?\s*)?(?<number>(?>\d+([.,]\d+)+))(?![\d/-])(?<unit>\s*(%|°C|(kg|mg|g|ton|km|cm|mm|m|ha|ml|l|L)[²³23]?(?![\p{L}\d])))?")]
    private static partial Regex NumberInText();

    [GeneratedRegex(@"(?<![\p{L}\d])(Rp(?!\p{L})|RP(?=[.:]?\s*\d)|IDR(?!\p{L})|VND(?!\p{L})|[Rr]upiah|RUPIAH)|₫")]
    private static partial Regex MoneyWithoutDecimals();

    // Words of tables and letters that the other language does not have (no "item", "unit", "total").
    [GeneratedRegex(@"\b(harga|jumlah|satuan|barang|uraian|keterangan|nama|nomor|tanggal|alamat|biaya|ongkos|daftar|berat|panjang|lebar|tinggi|bulan|tahun|pembayaran|penjualan|pembelian|persediaan|stok|dan|yang|untuk|dengan|dari|kepada)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex IndonesianWords();

    [GeneratedRegex(@"\b(the|and|of|for|with|from|weight|length|width|height|depth|thickness|diameter|quantity|measured|measurement|value|average|date|name|description)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex EnglishWords();

    [GeneratedRegex(@"\b(prices?|amounts?|costs?|salary|balance|payments?|subtotal)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex EnglishPrice();
}
