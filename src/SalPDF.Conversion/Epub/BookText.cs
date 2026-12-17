// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Text;

namespace SalPDF.Conversion.Epub;

/// <summary>A run of text that shares its look and where it leads.</summary>
internal sealed record Inline(string Text, bool Bold, bool Italic, int Script, string? Uri, BookPlace? Place, BookNote? Note)
{
    /// <summary>A line break instead of text.</summary>
    public bool Break { get; init; }
}

/// <summary>
/// Joins the lines of a paragraph into running text, with what the whole book knows about its words: a word cut at the
/// end of a line ("infor-", "mation") is made whole, while a hyphen of its own ("buku-buku", "well-known") stays.
/// </summary>
internal sealed class BookText
{
    private readonly HashSet<string> _words = new(StringComparer.Ordinal);

    /// <summary>Learns the words of <paramref name="paragraph"/>, except those a line end may have cut.</summary>
    public void Learn(BookParagraph paragraph)
    {
        ArgumentNullException.ThrowIfNull(paragraph);
        Learn([.. paragraph.Lines.Select(line => line.Words.Select(word => word.Text).ToList())]);
    }

    /// <param name="lines">The words of every line of a paragraph.</param>
    internal void Learn(IReadOnlyList<IReadOnlyList<string>> lines)
    {
        for (var i = 0; i < lines.Count; i++)
            for (var w = 0; w < lines[i].Count; w++)
            {
                if (w == 0 && i > 0 && EndsCut(lines[i - 1]) || w == lines[i].Count - 1 && EndsCut(lines[i])) continue;
                var bare = Bare(lines[i][w]);
                if (bare.Length >= 2) _words.Add(bare);
            }

        static bool EndsCut(IReadOnlyList<string> line) => line.Count > 0 && line[^1] is { Length: > 1 } text && IsHyphen(text[^1]);
    }

    public static bool IsHyphen(char c) => c is '-' or '‐' or '­';

    /// <summary>Whether the hyphen between two halves of a word at a line end belongs to the word.</summary>
    internal bool KeepsHyphen(string before, string after)
    {
        if (before[^1] == '­') return false;
        var left = Bare(before[..^1]);
        var right = Bare(after);
        if (left.Length == 0 || right.Length == 0 || !char.IsLetter(left[^1]) || !char.IsLower(after[0])) return true;
        // Only the part after the last hyphen was cut: "kepala-ke-" + "pala".
        if (_words.Contains(left + "-" + right)) return true;
        if (_words.Contains(left + right)) return false;
        // Reduplication: "buku-buku", "berjalan-jalan", "anak-anaknya".
        var last = left[(left.LastIndexOf('-') + 1)..];
        if (last.Length >= 3 && (right.StartsWith(last, StringComparison.Ordinal) || last.EndsWith(right, StringComparison.Ordinal) && right.Length >= 3)) return true;
        return last.Length >= 3 && right.Length >= 3 && _words.Contains(last) && _words.Contains(right);
    }

    private static string Bare(string text) => text.Trim('.', ',', ';', ':', '!', '?', '"', '\'', '(', ')', '[', ']', '“', '”', '‘', '’', '«', '»').ToLowerInvariant();

    // ---- Running text --------------------------------------------------------------------------------------------------

    /// <param name="skip">Words at the start that are written another way (a list marker, the number of a note).</param>
    /// <param name="plain">Leave out bold (a heading is bold of itself).</param>
    public List<Inline> Flow(BookParagraph paragraph, int skip = 0, bool plain = false)
    {
        ArgumentNullException.ThrowIfNull(paragraph);
        var result = new List<Inline>();
        var text = new StringBuilder();
        Inline? look = null;
        BookWord? last = null;
        for (var i = 0; i < paragraph.Lines.Count; i++)
        {
            var line = paragraph.Lines[i];
            var start = true;
            for (var f = 0; f < line.Fragments.Count; f++)
            {
                var fragment = InReadingOrder(line.Fragments[f]);
                for (var w = 0; w < fragment.Count; w++)
                {
                    if (skip > 0)
                    {
                        skip--;
                        continue;
                    }
                    var word = fragment[w];
                    var content = word.Text;
                    if (last is not null)
                    {
                        if (start && line.Break)
                        {
                            End();
                            result.Add(new Inline("", false, false, 0, null, null, null) { Break = true });
                        }
                        else if (start)
                        {
                            if (last.Text.Length > 1 && IsHyphen(last.Text[^1]) && char.IsLetter(last.Text[^2]) && last.Script == 0)
                            {
                                if (!KeepsHyphen(last.Text, content) && text.Length > 0) text.Length--;
                            }
                            else if (!Unspaced(last.Text[^1], content[0])) Space(last, word);
                        }
                        else if (w == 0) Append(" ", last);
                        else
                        {
                            var gap = Math.Max(last.Word.X, word.Word.X) - Math.Min(last.Word.Right, word.Word.Right);
                            if (gap > 0.1 * word.Word.FontSize && !Unspaced(last.Text[^1], content[0])) Space(last, word);
                        }
                    }
                    start = false;
                    Append(content, word);
                    last = word;
                }
            }
        }
        End();
        return result;

        // A space takes the look both sides share, so a link or a bold run does not end in one.
        void Space(BookWord before, BookWord after)
        {
            if (Same(Look(before), Look(after))) text.Append(' ');
            else
            {
                End();
                var between = new Inline(" ", !plain && before.Word.Bold && after.Word.Bold, before.Word.Italic && after.Word.Italic, 0,
                    before.Uri == after.Uri ? before.Uri : null, before.Place == after.Place ? before.Place : null, null);
                result.Add(between);
            }
        }

        void Append(string value, BookWord word)
        {
            var next = Look(word);
            if (look is not null && !Same(look, next)) End();
            look ??= next;
            text.Append(value);
        }

        void End()
        {
            if (look is not null && text.Length > 0) result.Add(look with { Text = text.ToString() });
            text.Clear();
            look = null;
        }

        Inline Look(BookWord word) => new("", !plain && word.Word.Bold, word.Word.Italic, word.Script, word.Uri, word.Place, word.Note);

        static bool Same(Inline a, Inline b) => a.Bold == b.Bold && a.Italic == b.Italic && a.Script == b.Script && a.Uri == b.Uri &&
            a.Place == b.Place && ReferenceEquals(a.Note, b.Note);
    }

    /// <summary>The text without its look, in one line.</summary>
    public string Plain(BookParagraph paragraph, int skip = 0) =>
        string.Concat(Flow(paragraph, skip, plain: true).Where(run => run.Note is null).Select(run => run.Break ? " " : run.Text)).Trim();

    /// <summary>Left-to-right words (numbers, names) inside a right-to-left line read in their own direction.</summary>
    private static List<BookWord> InReadingOrder(List<BookWord> words)
    {
        if (!words.Any(word => word.Text.Any(IsRightToLeft))) return words;
        var result = new List<BookWord>(words.Count);
        var run = new List<BookWord>();
        foreach (var word in words)
        {
            if (word.Text.Any(char.IsLetterOrDigit) && !word.Text.Any(IsRightToLeft))
            {
                run.Insert(0, word);
                continue;
            }
            result.AddRange(run);
            run.Clear();
            result.Add(word);
        }
        result.AddRange(run);
        return result;
    }

    // ---- Scripts -------------------------------------------------------------------------------------------------------

    public static bool IsRightToLeft(char c) => c is >= '֐' and <= 'ࣿ' or >= 'יִ' and <= '﷿' or >= 'ﹰ' and <= '﻿';

    /// <summary>Chinese characters and Japanese kana with their punctuation: written without spaces, a line ends anywhere.</summary>
    public static bool IsIdeograph(char c) => c is >= '⺀' and <= '鿿' or >= '豈' and <= '﫿' or >= '＀' and <= '￯' or >= '\uD840' and <= '\uD87F';

    private static bool IsThai(char c) => c is >= '฀' and <= '໿' or >= 'ក' and <= '៿' or >= 'က' and <= '႟';

    private static bool Unspaced(char before, char after) =>
        (IsIdeograph(before) || IsThai(before)) && (IsIdeograph(after) || IsThai(after)) ||
        IsIdeograph(before) && !char.IsLetterOrDigit(after) || IsIdeograph(after) && !char.IsLetterOrDigit(before);

    // ---- Language ------------------------------------------------------------------------------------------------------

    private static readonly Dictionary<string, string[]> Common = new(StringComparer.Ordinal)
    {
        ["id"] = ["yang", "dan", "di", "dengan", "untuk", "dari", "pada", "adalah", "tidak", "ini", "itu", "dalam", "akan", "oleh"],
        ["en"] = ["the", "and", "of", "to", "in", "is", "that", "for", "with", "as", "was", "are", "this", "by"],
        ["es"] = ["el", "la", "los", "las", "de", "que", "y", "en", "un", "una", "por", "con", "para", "del"],
        ["fr"] = ["le", "la", "les", "des", "et", "est", "une", "dans", "que", "pour", "qui", "sur", "du", "au"],
        ["de"] = ["der", "die", "das", "und", "ist", "nicht", "ein", "eine", "mit", "von", "den", "zu", "auf", "im"],
        ["nl"] = ["de", "het", "een", "en", "van", "niet", "dat", "met", "voor", "op", "zijn", "aan", "door", "ook"],
        ["pt"] = ["o", "os", "uma", "não", "que", "e", "em", "para", "com", "do", "da", "dos", "por", "um"],
        ["it"] = ["il", "di", "che", "e", "la", "un", "per", "non", "una", "con", "del", "della", "sono", "gli"],
    };

    /// <summary>The language most of the words are in, from their script or their most common words.</summary>
    public static string DetectLanguage(IEnumerable<string> words)
    {
        ArgumentNullException.ThrowIfNull(words);
        var scripts = new Dictionary<string, int>(StringComparer.Ordinal);
        var hits = Common.ToDictionary(language => language.Key, _ => 0, StringComparer.Ordinal);
        var lookup = Common.SelectMany(language => language.Value.Select(word => (Word: word, language.Key))).ToLookup(entry => entry.Word, entry => entry.Key, StringComparer.Ordinal);
        foreach (var word in words.Take(20_000))
        {
            foreach (var c in word.Where(char.IsLetter))
            {
                var script = c switch
                {
                    >= '぀' and <= 'ヿ' => "ja",
                    >= '가' and <= '힯' => "ko",
                    >= 'Ѐ' and <= 'ӿ' => "ru",
                    >= 'ऀ' and <= 'ॿ' => "hi",
                    >= '฀' and <= '๿' => "th",
                    >= '֐' and <= '׿' => "he",
                    _ when IsRightToLeft(c) => "ar",
                    _ when IsIdeograph(c) => "zh",
                    _ => "",
                };
                scripts[script] = scripts.GetValueOrDefault(script) + 1;
            }
            foreach (var language in lookup[Bare(word)]) hits[language]++;
        }
        var total = scripts.Values.Sum();
        if (total == 0) return "und";
        // Japanese mixes kana with Chinese characters.
        if (scripts.GetValueOrDefault("ja") > 0.1 * total) return "ja";
        var (main, count) = scripts.MaxBy(script => script.Value);
        if (main.Length > 0 && count > 0.4 * total) return main;
        var best = hits.MaxBy(language => language.Value);
        return best.Value == 0 ? "und" : best.Key;
    }
}
