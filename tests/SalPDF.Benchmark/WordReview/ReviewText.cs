// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Text;
using System.Text.RegularExpressions;
using SalPDF.Engine;

namespace SalPDF.Benchmark.WordReview;

/// <summary>A word of a page: letters and digits only, where it stands (points) and how it looks.</summary>
internal sealed record ReviewWord(string Text, double X, double Y, double Size, bool Bold);

/// <summary>The words of a page, by line, as the engine reads them. The PDF and what Word makes of the result are read
/// the same way, so a difference is a difference of the conversion.</summary>
internal sealed partial class ReviewPage
{
    private ReviewPage(PdfSize size, List<List<ReviewWord>> lines)
    {
        Size = size;
        Lines = lines;
        Words = [.. lines.SelectMany(line => line)];
    }

    public PdfSize Size { get; }
    public IReadOnlyList<IReadOnlyList<ReviewWord>> Lines { get; }
    public IReadOnlyList<ReviewWord> Words { get; }

    public static ReviewPage Read(StructuredTextPage page)
    {
        var lines = new List<List<ReviewWord>>();
        var cut = false; // the line before ended in a cut word
        foreach (var line in page.Blocks.SelectMany(block => block.Lines))
        {
            var words = new List<ReviewWord>();
            var letters = new List<TextChar>();
            var text = new StringBuilder();
            foreach (var letter in line.Chars)
            {
                var plain = letter.Text.Normalize(NormalizationForm.FormKC).Replace("­", "", StringComparison.Ordinal);
                if (plain.Length > 0 && plain.All(char.IsLetterOrDigit))
                {
                    letters.Add(letter);
                    text.Append(plain);
                }
                else if (plain.Length == 0 || char.GetUnicodeCategory(plain[0]) is not System.Globalization.UnicodeCategory.NonSpacingMark) Flush();
            }
            Flush();
            if (words.Count == 0) continue;
            if (cut && lines.Count > 0)
            {
                var first = lines[^1][^1];
                lines[^1][^1] = first with { Text = first.Text + words[0].Text };
                words.RemoveAt(0);
            }
            var end = line.Text.TrimEnd();
            cut = end.Length > 1 && end[^1] is '-' or '­' or '‐' && char.IsLetter(end.Length > 1 ? end[^2] : ' ');
            if (words.Count > 0) lines.Add(words);

            void Flush()
            {
                if (letters.Count == 0) return;
                var left = letters.Min(l => l.Bounds.X);
                words.Add(new ReviewWord(text.ToString(), (left + letters.Max(l => l.Bounds.Right)) / 2,
                    double.IsNaN(letters[0].Baseline) ? letters[0].Bounds.Bottom : letters[0].Baseline, letters[0].FontSize, letters[0].Style.HasFlag(TextStyle.Bold)));
                letters.Clear();
                text.Clear();
            }
        }
        return new ReviewPage(page.PageSize, lines);
    }

    /// <summary>The words of plain text, cut the same way.</summary>
    public static IEnumerable<string> Split(string text) =>
        WordPattern().Matches(text.Normalize(NormalizationForm.FormKC).Replace("­", "", StringComparison.Ordinal)).Select(match => match.Value);

    [GeneratedRegex(@"[\p{L}\p{Nd}\p{Nl}\p{No}]+")]
    private static partial Regex WordPattern();
}
