// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using SalPDF.Benchmark.Corpus;
using SalPDF.Benchmark.WordReview;
using SalPDF.Engine;
using SalPDF.Engine.MuPdf;
using Xunit;

namespace SalPDF.Benchmark.Tests;

/// <summary>The PDF → Word review (<c>word-review</c>): what it calls missing, moved or broken.</summary>
public sealed class WordReviewTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("salpdf-review-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void AWordThatIsNotThere_IsMissing_OnItsPage()
    {
        var source = new[] { Page("satu dua tiga", "empat lima"), Page("enam dua tujuh") };
        var (missing, extra) = WordComparer.Difference(source, ["satu", "dua", "tiga", "empat", "lima", "enam", "tujuh", "baru"]);
        Assert.Empty(missing[0]);
        Assert.Equal(["dua"], missing[1]);
        Assert.Equal(["baru"], extra);
    }

    [Fact]
    public void TheSameLettersCutOtherwise_AreNotMissing()
    {
        var (missing, extra) = WordComparer.Difference([Page("harga Rp 25 000 bersih")], ["harga", "Rp", "25000", "bersih"]);
        Assert.Empty(missing[0]);
        Assert.Empty(extra);
    }

    [Fact]
    public void AWordCutAtTheEndOfALine_IsOneWord() =>
        Assert.Equal(["per", "kembangan", "baik"], Page("per", "kembang-", "an baik").Words.Select(word => word.Text));

    [Fact]
    public void Order_FallsWhenPartsChangePlaces()
    {
        string[] first = [.. Enumerable.Range(0, 20).Select(i => $"a{i}")], second = [.. Enumerable.Range(0, 20).Select(i => $"b{i}")];
        Assert.Equal(1, WordComparer.OrderOf([.. first, .. second], [.. first, .. second]));
        var turned = WordComparer.OrderOf([.. first, .. second], [.. second, .. first]);
        Assert.InRange(turned!.Value, 0.4, 0.6);
    }

    [Fact]
    public void Look_AllowsASmallShift_ButNotALargeOne()
    {
        Assert.Equal(1, WordComparer.LookOf(Bar(40), Bar(43), 100, 100));
        Assert.Equal(0, WordComparer.LookOf(Bar(40), Bar(60), 100, 100));
        Assert.Equal(0, WordComparer.LookOf(Bar(40), new bool[10_000], 100, 100));

        static bool[] Bar(int y)
        {
            var ink = new bool[10_000];
            for (var x = 10; x < 90; x++) ink[y * 100 + x] = true;
            return ink;
        }
    }

    [Theory]
    [InlineData("Laporan ini menjelaskan hasil kerja selama", "tiga bulan terakhir.", true)]
    [InlineData("Laporan ini menjelaskan hasil kerja selama", "Tiga bulan terakhir.", false)]
    [InlineData("Laporan ini menjelaskan hasil kerja kami.", "tiga bulan terakhir.", false)]
    [InlineData("Dengan hormat,", "bersama ini kami", false)]
    public void AParagraphIsBroken_WhenItsSentenceGoesOn(string first, string second, bool broken) =>
        Assert.Equal(broken, DocxFacts.Breaks(first, second));

    [Fact]
    public void Percent_IsOnlyFull_WhenNothingIsMissing()
    {
        Assert.Equal("100.0%", WordReviewReport.Percent(1));
        Assert.Equal("99.9%", WordReviewReport.Percent(0.99999));
        Assert.Equal("–", WordReviewReport.Percent(null));
    }

    [Fact]
    public void ARound_WithoutWord_ConvertsAndComparesTheText()
    {
        Assert.SkipUnless(MuPdfEngine.IsAvailable, "Native engine not built.");
        using var engine = new MuPdfEngine();
        var options = new WordReviewOptions(Corpus(), _folder) { Filter = "letter-01", Print = false };
        var folder = WordReviewCommand.Run(engine, options, TextWriter.Null, TestContext.Current.CancellationToken);
        Assert.Equal("ronde-1", Path.GetFileName(folder));
        foreach (var file in new[] { "report.html", "ringkasan.md", "catatan.md", "nilai.json", "letter-01-flow.docx", "letter-01-flow.html", "letter-01-exact.docx" })
            Assert.True(File.Exists(Path.Combine(folder, file)), file);
        Assert.DoesNotContain("tidak ada di Word", File.ReadAllText(Path.Combine(folder, "ringkasan.md")), StringComparison.Ordinal);

        var second = WordReviewCommand.Run(engine, options with { Layouts = ["flow"] }, TextWriter.Null, TestContext.Current.CancellationToken);
        Assert.Equal("ronde-2", Path.GetFileName(second));
        Assert.Contains("ronde lalu", File.ReadAllText(Path.Combine(second, "ringkasan.md")), StringComparison.Ordinal);
    }

    /// <summary>Starts a hidden Microsoft Word, so it only runs when asked for (SALPDF_TEST_WORD=1).</summary>
    [Fact]
    public void Word_DrawsDocuments_AndIsStoppedWhenItTakesTooLong()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("SALPDF_TEST_WORD") == "1" && OperatingSystem.IsWindows() && WordPrinter.IsInstalled && MuPdfEngine.IsAvailable,
            "SALPDF_TEST_WORD is not 1, or Word or the engine is missing.");
        if (!OperatingSystem.IsWindows()) return;
        var token = TestContext.Current.CancellationToken;
        using var engine = new MuPdfEngine();
        var folder = WordReviewCommand.Run(engine, new WordReviewOptions(Corpus(), _folder) { Filter = "letter-01", Layouts = ["flow"] }, TextWriter.Null, token);
        Assert.True(File.Exists(Path.Combine(folder, "letter-01-flow.word.pdf")));

        File.WriteAllText(Path.Combine(_folder, "rusak.docx"), "bukan dokumen");
        var docx = Path.Combine(folder, "letter-01-flow.docx");
        PrintJob[] jobs = [new(Path.Combine(_folder, "rusak.docx"), Path.Combine(_folder, "a.pdf")), new(docx, Path.Combine(_folder, "b.pdf"))];
        new WordPrinter(TimeSpan.FromMinutes(1)).Print(jobs, _ => { }, token);
        Assert.NotNull(jobs[0].Error);
        Assert.Null(jobs[1].Error);

        PrintJob[] slow = [new(docx, Path.Combine(_folder, "c.pdf")), new(docx, Path.Combine(_folder, "d.pdf"))];
        new WordPrinter(TimeSpan.FromMilliseconds(1)).Print(slow, _ => { }, token);
        Assert.All(slow, job => Assert.Contains("did not finish", job.Error, StringComparison.Ordinal));
    }

    private static string Corpus() => Path.Combine(Toolchain.FindRepositoryRoot(AppContext.BaseDirectory), "tests", "corpus");

    private static ReviewPage Page(params string[] lines) => ReviewPage.Read(new StructuredTextPage(new PdfSize(600, 800),
        [new TextBlock(new PdfRect(0, 0, 600, 800), [.. lines.Select((line, y) => new TextLine(new PdfRect(0, y * 20, 600, 12),
            [.. line.Select((letter, x) => new TextChar(letter.ToString(), new PdfRect(x * 6, y * 20, 6, 12), "Arial", 11, TextStyle.None, default))]))])]));
}
