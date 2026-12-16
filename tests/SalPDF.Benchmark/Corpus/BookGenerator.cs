// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Globalization;
using SalPDF.Benchmark.Scoring;

namespace SalPDF.Benchmark.Corpus;

/// <summary>
/// Category <c>book</c>, measured as format <c>epub</c>: PDFs of whole books (novel, textbook, journal with two columns,
/// manual) set by <see cref="BookTypesetter"/> with running headers, page numbers, cut words, footnotes, links, lists,
/// tables and pictures; every second one without bookmarks, so that its chapters must be found from their look. The
/// golden is the text a reader should get, and <c>golden/book.json</c> its contents, links, pictures and notes.
/// </summary>
public static class BookGenerator
{
    public const string Category = "book";

    private static readonly string[] Kinds = ["novel", "textbook", "journal", "manual"];

    public static IReadOnlyList<CorpusDocument> Generate(TextMeasure measure, string root, int count)
    {
        var written = new List<CorpusDocument>();
        for (var n = 1; n <= count; n++)
        {
            var id = $"{Category}/{Category}-{n:00}";
            var seed = CorpusGenerator.StableHash(id);
            var (pdf, golden, book, language) = Build(measure, n, new Prng(seed));
            var directory = Path.Combine(root, Category, $"{Category}-{n:00}");
            Directory.CreateDirectory(directory);
            File.WriteAllBytes(Path.Combine(directory, CorpusDocument.BookName), pdf);
            CorpusStore.WriteGolden(Path.Combine(directory, "golden"), golden);
            CorpusStore.WriteJson(Path.Combine(directory, "golden", CorpusDocument.BookGoldenName), book);
            CorpusStore.WriteMeta(directory, new CorpusMeta(id, Category, language, CorpusGenerator.Source, CorpusGenerator.License, false,
                $"Seed {seed}; {Kinds[(n - 1) % Kinds.Length]}; regenerate with: dotnet run --project tests/SalPDF.Benchmark -- generate-corpus"));
            written.Add(new CorpusDocument(id, directory));
        }
        return written;
    }

    internal static (byte[] Pdf, BenchDocument Golden, BookGolden Book, string Language) Build(TextMeasure measure, int number, Prng random)
    {
        var language = number % 2 == 1 ? "id" : "en";
        var words = new Words(random, language);
        var kind = Kinds[(number - 1) % Kinds.Length];
        var bookmarks = (number - 1) / Kinds.Length % 2 == 0;
        var set = new BookTypesetter(measure, kind switch
        {
            "novel" => new BookStyle { Header = words.Title(), ChapterInHeader = true, Bookmarks = bookmarks },
            "textbook" => new BookStyle { Width = 482, Height = 680, Size = 10.5, Header = words.Title(), Indent = false, Bookmarks = bookmarks },
            "journal" => new BookStyle { Width = 595, Height = 842, Size = 9.5, Columns = 2, Header = words.Title(), ChapterOnNewPage = false, Bookmarks = bookmarks },
            _ => new BookStyle { Width = 595, Height = 842, Size = 10, Indent = false, Justify = false, Hyphenate = false, Bookmarks = bookmarks },
        });

        // Headings differ, so a link has one place to lead to.
        var titles = new HashSet<string>(StringComparer.Ordinal);
        string Title()
        {
            string title;
            do title = words.Title();
            while (!titles.Add(title));
            return title;
        }
        var chapters = Enumerable.Range(0, kind == "novel" ? 4 : 3).Select(_ => (Title: Title(), Sections: kind == "novel" ? [] : new[] { Title(), Title() })).ToList();
        var label = kind == "novel" ? language == "id" ? "Bab" : "Chapter" : null;
        var pictures = 0;
        var tables = 0;
        for (var c = 0; c < chapters.Count; c++)
        {
            var (title, sections) = chapters[c];
            set.Heading(title, 0, label is null ? null : string.Create(CultureInfo.InvariantCulture, $"{label} {c + 1}"));
            if (kind == "novel")
            {
                for (var p = 0; p < 7; p++) set.Paragraph(Pieces(p == 2 && c == 1));
                continue;
            }
            set.Paragraph(Pieces(false));
            foreach (var (section, s) in sections.Select((section, s) => (section, s)))
            {
                set.Heading(section, 1);
                set.Paragraph(Pieces(s == 0));
                if (s == 0 && c < 2 && kind != "journal") set.Paragraph(Linked(chapters[^1].Sections[^1]));
                if (kind is "textbook" or "manual" && s == 0) set.List([.. Enumerable.Range(0, 3).Select(_ => words.Sentence())], c % 2);
                if (s == 1 && c % 2 == 0)
                    set.Picture(150, 100, random.Next(1, 1000), $"{(language == "id" ? "Gambar" : "Figure")} {++pictures}. {words.Phrase(4)}");
                if (s == 1 && kind != "journal") set.Table(Rows(), ruled: tables++ % 2 == 0);
                for (var p = 0; p < 3; p++) set.Paragraph(Pieces(false));
            }
        }
        var (pdf, golden, book) = set.Build();
        return (pdf, golden, book, language);

        // A paragraph with bold and italic words, perhaps with a footnote.
        IReadOnlyList<BookPiece> Pieces(bool note)
        {
            var pieces = words.RichParagraph(3 + random.Next(3)).Select(run => new BookPiece(run.Text, run.Font switch
            {
                CorpusFont.HelveticaBold => CorpusFont.TimesBold,
                CorpusFont.HelveticaOblique => CorpusFont.TimesItalic,
                _ => CorpusFont.TimesRoman,
            })).ToList();
            if (note) pieces[^1] = pieces[^1] with { Note = words.Sentence() };
            return pieces;
        }

        IReadOnlyList<BookPiece> Linked(string target) =>
        [
            new(words.Phrase(3)), new(words.Phrase(2).ToLowerInvariant(), Target: target), new(words.Phrase(2).ToLowerInvariant()),
            new(words.Phrase(2).ToLowerInvariant(), Uri: $"https://example.org/salpdf/book/{number}"), new(words.Sentence()),
        ];

        IReadOnlyList<IReadOnlyList<string>> Rows() =>
        [
            [words.Phrase(1), words.Phrase(1), words.Phrase(1)],
            .. Enumerable.Range(0, 4).Select(_ => (IReadOnlyList<string>)[words.Phrase(1), words.Number(), words.Number()]),
        ];
    }
}
