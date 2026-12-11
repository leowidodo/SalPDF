// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Globalization;
using System.Text;

namespace SalPDF.Core.Signatures;

/// <summary>A PDF object read from the file's bytes: name, string, number, array, dictionary, reference or keyword.</summary>
internal abstract record PdfValue;
internal sealed record PdfNameValue(string Name) : PdfValue;
internal sealed record PdfStringValue(byte[] Bytes) : PdfValue;
internal sealed record PdfNumberValue(double Value) : PdfValue;
internal sealed record PdfArrayValue(IReadOnlyList<PdfValue> Items) : PdfValue;
internal sealed record PdfDictionaryValue(IReadOnlyDictionary<string, PdfValue> Entries) : PdfValue
{
    public PdfValue? this[string key] => Entries.TryGetValue(key, out var value) ? value : null;
    public string? Name(string key) => (this[key] as PdfNameValue)?.Name;
    public string? Text(string key) => this[key] is PdfStringValue s ? PdfObjectReader.DecodeText(s.Bytes) : null;
}
internal sealed record PdfReferenceValue(int Number, int Generation) : PdfValue;
internal sealed record PdfKeywordValue(string Keyword) : PdfValue;

/// <summary>
/// Reads single, uncompressed PDF objects straight from the file's bytes: enough for signature dictionaries, which a
/// PDF always writes as plain objects (their <c>/Contents</c> is left out of the signed bytes by position).
/// </summary>
internal ref struct PdfObjectReader(ReadOnlySpan<byte> data)
{
    private readonly ReadOnlySpan<byte> _data = data;
    private int _at;

    public int Position { readonly get => _at; set => _at = value; }

    /// <summary>The object that starts at the reader's position, or <c>null</c> when there is none.</summary>
    public PdfValue? Read(int depth = 0)
    {
        if (depth > 32) return null;
        SkipSpace();
        if (_at >= _data.Length) return null;
        var c = _data[_at];
        switch (c)
        {
            case (byte)'/':
                return new PdfNameValue(ReadName());
            case (byte)'(':
                return new PdfStringValue(ReadLiteral());
            case (byte)'<' when _at + 1 < _data.Length && _data[_at + 1] == '<':
            {
                _at += 2;
                var entries = new Dictionary<string, PdfValue>(StringComparer.Ordinal);
                while (true)
                {
                    SkipSpace();
                    if (_at >= _data.Length) return new PdfDictionaryValue(entries);
                    if (_data[_at] == '>' && _at + 1 < _data.Length && _data[_at + 1] == '>')
                    {
                        _at += 2;
                        return new PdfDictionaryValue(entries);
                    }
                    if (_data[_at] != '/') return new PdfDictionaryValue(entries); // damaged: keep what was read
                    var key = ReadName();
                    if (Read(depth + 1) is not { } value) return new PdfDictionaryValue(entries);
                    entries[key] = value;
                }
            }
            case (byte)'<':
                return new PdfStringValue(ReadHex());
            case (byte)'[':
            {
                _at++;
                var items = new List<PdfValue>();
                while (true)
                {
                    SkipSpace();
                    if (_at >= _data.Length) return new PdfArrayValue(items);
                    if (_data[_at] == ']')
                    {
                        _at++;
                        return new PdfArrayValue(items);
                    }
                    if (Read(depth + 1) is not { } item) return new PdfArrayValue(items);
                    items.Add(item);
                }
            }
            default:
                if (IsNumberStart(c)) return ReadNumberOrReference();
                var start = _at;
                while (_at < _data.Length && !IsDelimiter(_data[_at]) && !IsSpace(_data[_at])) _at++;
                if (_at == start)
                {
                    _at++; // a stray delimiter
                    return null;
                }
                return new PdfKeywordValue(Encoding.Latin1.GetString(_data[start.._at]));
        }
    }

    private PdfValue ReadNumberOrReference()
    {
        var first = ReadNumber();
        // "12 0 R": a reference.
        var back = _at;
        if (first == Math.Floor(first) && first >= 0)
        {
            SkipSpace();
            if (_at < _data.Length && char.IsAsciiDigit((char)_data[_at]))
            {
                var second = ReadNumber();
                SkipSpace();
                if (_at < _data.Length && _data[_at] == 'R' && (_at + 1 >= _data.Length || IsDelimiter(_data[_at + 1]) || IsSpace(_data[_at + 1])))
                {
                    _at++;
                    return new PdfReferenceValue((int)first, (int)second);
                }
            }
        }
        _at = back;
        return new PdfNumberValue(first);
    }

    private double ReadNumber()
    {
        var start = _at;
        while (_at < _data.Length && IsNumberStart(_data[_at])) _at++;
        return double.TryParse(Encoding.Latin1.GetString(_data[start.._at]), NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            ? value : 0;
    }

    private string ReadName()
    {
        _at++; // '/'
        var name = new StringBuilder();
        while (_at < _data.Length && !IsDelimiter(_data[_at]) && !IsSpace(_data[_at]))
        {
            if (_data[_at] == '#' && _at + 2 < _data.Length && IsHex(_data[_at + 1]) && IsHex(_data[_at + 2]))
            {
                name.Append((char)(HexValue(_data[_at + 1]) * 16 + HexValue(_data[_at + 2])));
                _at += 3;
            }
            else name.Append((char)_data[_at++]);
        }
        return name.ToString();
    }

    private byte[] ReadLiteral()
    {
        _at++; // '('
        var bytes = new List<byte>();
        var depth = 1;
        while (_at < _data.Length)
        {
            var c = _data[_at++];
            if (c == '\\' && _at < _data.Length)
            {
                var e = _data[_at++];
                switch (e)
                {
                    case (byte)'n': bytes.Add((byte)'\n'); break;
                    case (byte)'r': bytes.Add((byte)'\r'); break;
                    case (byte)'t': bytes.Add((byte)'\t'); break;
                    case (byte)'b': bytes.Add(8); break;
                    case (byte)'f': bytes.Add(12); break;
                    case (byte)'\r':
                        if (_at < _data.Length && _data[_at] == '\n') _at++;
                        break;
                    case (byte)'\n': break;
                    case >= (byte)'0' and <= (byte)'7':
                    {
                        var value = e - '0';
                        for (var i = 0; i < 2 && _at < _data.Length && _data[_at] is >= (byte)'0' and <= (byte)'7'; i++)
                            value = value * 8 + (_data[_at++] - '0');
                        bytes.Add((byte)value);
                        break;
                    }
                    default: bytes.Add(e); break;
                }
                continue;
            }
            if (c == '(') depth++;
            else if (c == ')' && --depth == 0) break;
            bytes.Add(c);
        }
        return [.. bytes];
    }

    private byte[] ReadHex()
    {
        _at++; // '<'
        var bytes = new List<byte>();
        var high = -1;
        while (_at < _data.Length && _data[_at] != '>')
        {
            var c = _data[_at++];
            if (!IsHex(c)) continue;
            if (high < 0) high = HexValue(c);
            else
            {
                bytes.Add((byte)(high * 16 + HexValue(c)));
                high = -1;
            }
        }
        if (high >= 0) bytes.Add((byte)(high * 16));
        _at++; // '>'
        return [.. bytes];
    }

    private void SkipSpace()
    {
        while (_at < _data.Length)
        {
            if (IsSpace(_data[_at])) _at++;
            else if (_data[_at] == '%')
                while (_at < _data.Length && _data[_at] != '\n' && _data[_at] != '\r') _at++;
            else break;
        }
    }

    internal static bool IsSpace(byte c) => c is 0 or 9 or 10 or 12 or 13 or 32;
    private static bool IsDelimiter(byte c) => c is (byte)'(' or (byte)')' or (byte)'<' or (byte)'>' or (byte)'[' or (byte)']' or (byte)'{' or (byte)'}' or (byte)'/' or (byte)'%';
    private static bool IsNumberStart(byte c) => c is (>= (byte)'0' and <= (byte)'9') or (byte)'+' or (byte)'-' or (byte)'.';
    internal static bool IsHex(byte c) => c is (>= (byte)'0' and <= (byte)'9') or (>= (byte)'a' and <= (byte)'f') or (>= (byte)'A' and <= (byte)'F');
    internal static int HexValue(byte c) => c <= '9' ? c - '0' : (c | 0x20) - 'a' + 10;

    /// <summary>A PDF text string: UTF-16BE with its byte order mark, UTF-8 with its mark (PDF 2.0), else PDFDocEncoding.</summary>
    public static string DecodeText(byte[] bytes)
    {
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF) return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF) return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        return Encoding.Latin1.GetString(bytes); // PDFDocEncoding: Latin-1 for every printable character but a few symbols
    }

    /// <summary>A PDF date, <c>D:YYYYMMDDHHmmSSOHH'mm'</c>, where everything after the year may be left out.</summary>
    public static DateTimeOffset? ParseDate(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var s = text.Trim();
        if (s.StartsWith("D:", StringComparison.Ordinal)) s = s[2..];
        int Part(int index, int length, int fallback) =>
            s.Length >= index + length && int.TryParse(s.AsSpan(index, length), NumberStyles.None, CultureInfo.InvariantCulture, out var v) ? v : fallback;
        if (s.Length < 4) return null;
        var (year, month, day) = (Part(0, 4, 1), Part(4, 2, 1), Part(6, 2, 1));
        var (hour, minute, second) = (Part(8, 2, 0), Part(10, 2, 0), Part(12, 2, 0));
        var offset = TimeSpan.Zero;
        if (s.Length > 14 && s[14] is '+' or '-')
        {
            var sign = s[14] == '-' ? -1 : 1;
            var hours = Part(15, 2, 0);
            var minutes = s.Length >= 20 ? Part(18, 2, 0) : 0;
            offset = TimeSpan.FromMinutes(sign * (hours * 60 + minutes));
        }
        try
        {
            return new DateTimeOffset(year, Math.Clamp(month, 1, 12), Math.Clamp(day, 1, 31), Math.Clamp(hour, 0, 23),
                Math.Clamp(minute, 0, 59), Math.Clamp(second, 0, 59), offset);
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }
}
