// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Text;
using SalPDF.Core.Editing;
using SalPDF.Core.Viewing;
using SalPDF.Engine;
using SalPDF.Engine.MuPdf;
using Xunit;

namespace SalPDF.Core.Tests.Editing;

/// <summary>
/// Editing words that are pixels: they are read as the lines a reader sees, and the result looks as if the picture had been
/// made with the new words. The pictures here are text scaled more one way than the other, as another program pastes them.
/// </summary>
public sealed class PictureTextTests : IDisposable
{
    private const double Dpi = 300;
    private static readonly PdfRect Where = new(0, 0, 400, 160); // a 400 × 200 page squeezed to 80 %: 1.25 times as wide
    private static readonly string[] Original = ["Pemasaran makanan, resep", "dan minuman — Ruang", "menjemur —", "Penyimpanan 314 27"];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly string _dir = Directory.CreateTempSubdirectory("salpdf-picture-text-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static MuPdfEngine CreateEngine()
    {
        if (!MuPdfEngine.IsAvailable)
        {
            const string reason = "Native salpdf_mupdf library not found (build it with native/build-mupdf.*).";
            Assert.False(Environment.GetEnvironmentVariable("SALPDF_REQUIRE_MUPDF") == "1", reason);
            Assert.Skip(reason);
        }
        return new MuPdfEngine();
    }

    private IPdfDocument Blank(MuPdfEngine engine)
    {
        var path = Path.Combine(_dir, "blank.pdf");
        if (!File.Exists(path))
            File.WriteAllText(path, """
                %PDF-1.7
                1 0 obj << /Type /Catalog /Pages 2 0 R >> endobj
                2 0 obj << /Type /Pages /Kids [3 0 R] /Count 1 >> endobj
                3 0 obj << /Type /Page /Parent 2 0 R /MediaBox [0 0 400 200] /Resources << >> >> endobj
                trailer << /Root 1 0 R /Size 4 >>
                %%EOF
                """, Encoding.ASCII);
        return engine.Open(path);
    }

    private IPdfDocument Text(MuPdfEngine engine, string[] lines, StandardFont font, TextStyle style)
    {
        var page = Blank(engine);
        for (var i = 0; i < lines.Length; i++) page.AddText(0, lines[i], 40, 50 + i * 24, 20, PdfColor.Black, 1, 0, font, style);
        return page;
    }

    /// <summary>A page with a picture of the lines, over the same lines as hidden text when asked.</summary>
    private IPdfDocument Picture(MuPdfEngine engine, string[] lines, StandardFont font = StandardFont.Times, TextStyle style = TextStyle.Bold, bool hidden = false)
    {
        using var text = Text(engine, lines, font, style);
        var page = hidden ? Text(engine, lines, font, style) : Blank(engine);
        page.AddImage(0, Where, text.Render(0, 600, Ct));
        return page;
    }

    /// <summary>What OCR makes of it at its worst: every word a block of its own with a loose box, dashes without width.</summary>
    private StructuredTextPage Read(MuPdfEngine engine, string[] lines, StandardFont font = StandardFont.Times, TextStyle style = TextStyle.Bold)
    {
        using var text = Text(engine, lines, font, style);
        var blocks = new List<TextBlock>();
        foreach (var line in text.ExtractText(0).Blocks.SelectMany(b => b.Lines))
        {
            var word = new List<TextChar>();
            foreach (var c in line.Chars.Append(null))
            {
                if (c is not null && !string.IsNullOrWhiteSpace(c.Text))
                {
                    word.Add(c);
                    continue;
                }
                if (word.Count == 0) continue;
                var baseline = word[0].Baseline * 0.8;
                var dash = word is [{ Text: "—" }];
                var (top, height) = dash ? (baseline - 5, 3.0) : (baseline - 13, 17.0);
                var chars = word.Select(w => w with { Bounds = new PdfRect(w.Bounds.X, top, dash ? 0 : w.Bounds.Width, height) }).ToList();
                blocks.Add(new TextBlock(chars[0].Bounds, [new TextLine(chars[0].Bounds, chars)]));
                word.Clear();
            }
        }
        return new StructuredTextPage(new PdfSize(400, 200), blocks);
    }

    private static string[] TextOf(IEnumerable<SeenLine> lines) => [.. lines.Select(l => string.Join(' ', l.Words.Select(w => w.Text)))];

    [Fact]
    public void Lines_AreThoseTheReaderSees()
    {
        using var engine = CreateEngine();
        using var page = Picture(engine, Original);
        var lines = SeenText.Lines(Read(engine, Original), page.Render(0, Dpi, Ct), Dpi / 72);

        Assert.Equal(Original, TextOf(lines));
        Assert.Equal([40, 59.2, 78.4, 97.6], lines.Select(l => l.Baseline), (a, b) => Math.Abs(a - b) < 1);
        Assert.True(lines[2].Words[^1].Ink.Width > 15, "a dash is found in its whole length");

        // Marking with the mouse: from word to word, whole lines between.
        Assert.Equal(["makanan, resep", "dan minuman — Ruang", "menjemur —", "Penyimpanan"],
            TextOf(SeenText.Between(lines, (160, 36), (100, 94))));
        Assert.Equal(["makanan, resep", "dan minuman"], TextOf(SeenText.Between(lines, (100, 55), (160, 36)))); // upwards
        Assert.Equal([Original[3]], TextOf(SeenText.At(lines, 60, 94)));
        Assert.Empty(SeenText.At(lines, 60, 150));
        Assert.Equal(["minuman"], TextOf(SeenText.In(lines, new PdfRect(75, 45, 60, 20))));
        Assert.Equal(["—", "Ruang"], SeenText.In(lines, new PdfRect(75, 45, 60, 20))[0].After.Select(w => w.Text));
    }

    [Fact]
    public void Lines_BesideEachOther_StayApart()
    {
        using var engine = CreateEngine();
        string[] columns = ["Kiri satu               Kanan satu", "Kiri dua               Kanan dua"];
        using var page = Picture(engine, columns);
        var lines = SeenText.Lines(Read(engine, columns), page.Render(0, Dpi, Ct), Dpi / 72);

        Assert.Equal(["Kanan dua", "Kanan satu", "Kiri dua", "Kiri satu"], TextOf(lines).Order(StringComparer.Ordinal));
        Assert.Equal(["Kiri satu", "Kiri dua"], TextOf(SeenText.Between(lines, (45, 36), (90, 56))));
    }

    /// <summary>The page after the edit is compared with one whose picture was made with the new words.</summary>
    [Theory]
    [InlineData("Pemasaran makanan, resep|dan minuman — Ruang|menjemur —|Penyimpanan 986 27", false)] // one word, as wide as before
    [InlineData("Pemasaran makanan, resep|dan minuman — Ruang|menjemur —|Penyimpanan 2026", true)]
    [InlineData("Pemasaran makanan, resep|dan minuman baru — Ruang|menjemur —|Penyimpanan 314 27", true)] // the rest moves along
    [InlineData("Pemasaran makanan, resep|dan — Ruang|menjemur —|Penyimpanan 314 27", false)] // and back
    [InlineData("Satu halaman|lain sama sekali|dengan kata|baru", true)]
    public void Apply_LooksAsIfThePictureHadTheNewWords(string text, bool hidden)
    {
        using var engine = CreateEngine();
        using var page = Picture(engine, Original, hidden: hidden);
        using var expected = Picture(engine, text.Split('|'));
        var before = page.Render(0, Dpi, Ct);
        var edit = SeenText.ToEdit(SeenText.Lines(Read(engine, Original), before, Dpi / 72)) with
        {
            Text = text.Replace('|', '\n'), InPicture = true, Font = StandardFont.Times, Style = TextStyle.Bold,
            Glyphs = hidden ? [.. TextRuns.OriginsIn(page.ExtractText(0), new PdfRect(0, 0, 400, 200))] : null,
        };
        TextEditor.Apply(page, 0, [edit], flatten: false);

        var (now, wanted) = (page.Render(0, Dpi, Ct), expected.Render(0, Dpi, Ct));
        long difference = 0, ink = 0;
        for (var i = 0; i < now.Pixels.Length; i += 4)
        {
            difference += Math.Abs(now.Pixels[i] - wanted.Pixels[i]);
            ink += 255 - wanted.Pixels[i];
        }
        // Edges may lie a fraction of a pixel off; another weight, size or place gives far more.
        Assert.True(difference < 0.16 * ink, $"{100.0 * difference / ink:0.0} % of the ink differs");

        // Lines that were not changed are the very same pixels.
        var lines = text.Split('|');
        for (var l = 0; l < lines.Length; l++)
        {
            if (lines[l] != Original[l]) continue;
            var (from, to) = ((int)((40 + l * 19.2 - 9) * Dpi / 72) * now.Stride, (int)((40 + l * 19.2 - 1) * Dpi / 72) * now.Stride);
            Assert.True(now.Pixels.AsSpan(from, to - from).SequenceEqual(before.Pixels.AsSpan(from, to - from)), $"line {l} changed");
        }
    }

    [Fact]
    public void Apply_WithAnotherSize_SetsAllWordsAgain()
    {
        using var engine = CreateEngine();
        using var page = Picture(engine, ["Kepala surat"]);
        var edit = SeenText.ToEdit(SeenText.Lines(Read(engine, ["Kepala surat"]), page.Render(0, Dpi, Ct), Dpi / 72)) with
        {
            InPicture = true, KeepsLook = false, FontSize = 24, Stretch = 1.25, Font = StandardFont.Times, Style = TextStyle.Bold,
        };
        TextEditor.Apply(page, 0, [edit], flatten: false);

        var chars = page.ExtractText(0).Blocks.SelectMany(b => b.Lines).SelectMany(l => l.Chars).ToList();
        Assert.Equal("Kepala surat", string.Concat(chars.Select(c => c.Text)).Trim());
        Assert.Equal(1.25 * page.MeasureText("Kepala surat", 24, StandardFont.Times, TextStyle.Bold), chars[^1].Bounds.Right - chars[0].Bounds.X, 1.0);
    }

    [Theory]
    [InlineData(StandardFont.Times, TextStyle.Bold)]
    [InlineData(StandardFont.Times, TextStyle.None)]
    [InlineData(StandardFont.Helvetica, TextStyle.Bold)]
    [InlineData(StandardFont.Helvetica, TextStyle.None)]
    [InlineData(StandardFont.Times, TextStyle.Italic)]
    [InlineData(StandardFont.Courier, TextStyle.None)]
    public async Task FitLook_FindsFontWeightSizeAndWidth(StandardFont font, TextStyle style)
    {
        using var engine = CreateEngine();
        string[] text = ["Laporan tahun 2026", "bagian pertama"];
        var path = Path.Combine(_dir, $"{font}{(int)style}.pdf");
        using (var page = Picture(engine, text, font, style)) page.Save(path, new PdfSaveOptions());
        var session = await EditSession.OpenAsync(engine, path, cancellationToken: Ct);
        await using var renderer = new PageRenderService(engine);
        var bitmap = await renderer.RenderAsync(session.Pages[0], Dpi, Ct);
        var edit = SeenText.ToEdit(SeenText.Lines(Read(engine, text, font, style), bitmap, Dpi / 72)) with { InPicture = true };

        var found = await renderer.FitLookAsync(session.Pages[0], edit, bitmap, Dpi / 72, Ct);

        Assert.Equal((font, style), (found.Font, found.Style));
        Assert.Equal(16, found.FontSize, 0.5);
        Assert.Equal(1.25, found.Stretch, 0.04);
        Assert.Equal(40, found.Baseline, 0.4);
        Assert.True(found.KeepsLook);
    }

    [Theory]
    [InlineData("Reguirements", "Requirements", "Requirements")] // q read as g
    [InlineData("2025", "2026", "2025")] // numbers stay as seen
    [InlineData("baru", "batu", "baru")] // another word, not a misread one
    public void Correct_FixesOnlyLettersThatLookAlike(string read, string known, string expected) =>
        Assert.Equal(expected, SeenText.Correct(read, [known]));
}
