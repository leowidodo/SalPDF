// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Text;
using SalPDF.Core.Editing;
using SalPDF.Engine;
using SalPDF.Engine.MuPdf;
using Xunit;

namespace SalPDF.Core.Tests.Editing;

/// <summary>
/// The 0.28 session tests that need a real PDF engine, ported to MuPDF. Skipped when the native library is not
/// built; SALPDF_REQUIRE_MUPDF=1 (CI) turns that into a failure.
/// </summary>
public sealed class MuPdfEditingTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("salpdf-mupdf-edit-").FullName;
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string PathFor(string name) => Path.Combine(_dir, name);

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

    private string TextPdf(string name, params string[] pageTexts)
    {
        var pdf = new SyntheticPdf();
        foreach (var text in pageTexts) pdf.AddPage(300, 400).Text(text, 40, 60, 20);
        return pdf.Save(PathFor(name));
    }

    private string SizedPdf(string name, double width, double height, int rotation = 0)
    {
        var pdf = new SyntheticPdf();
        pdf.AddPage(width, height).Rotation = rotation;
        return pdf.Save(PathFor(name));
    }

    private static string[] PageTexts(MuPdfEngine engine, string path, string? password = null)
    {
        using var document = engine.Open(path, password);
        return [.. Enumerable.Range(0, document.PageCount).Select(i => document.ExtractText(i).GetText().Trim())];
    }

    [Fact]
    public async Task EditAndSave_ProducesThePagesInTheNewOrder()
    {
        using var engine = CreateEngine();
        var session = await EditSession.OpenAsync(engine, TextPdf("in.pdf", "One", "Two", "Three"), cancellationToken: Ct);
        Assert.True(session.Move(2, -2));   // Three, One, Two
        session.Delete(2);                  // Three, One
        session.Duplicate(1);               // Three, One, One
        session.Rotate(2, clockwise: true);
        await session.InsertAsync(TextPdf("extra.pdf", "Extra"), 1, cancellationToken: Ct); // Three, Extra, One, One(90)

        await session.SaveAsync(PathFor("out.pdf"), cancellationToken: Ct);

        Assert.Equal(["Three", "Extra", "One", "One"], PageTexts(engine, PathFor("out.pdf")));
        using var saved = engine.Open(PathFor("out.pdf"));
        Assert.Equal(0, saved.GetPageRotation(2));
        Assert.Equal(90, saved.GetPageRotation(3));
        Assert.False(session.IsModified);
    }

    // Ported: InsertAndSave_PreserveOriginalPageDimensions
    [Fact]
    public async Task InsertAndSave_PreserveOriginalPageDimensions()
    {
        using var engine = CreateEngine();
        var session = await EditSession.OpenAsync(engine, SizedPdf("portrait.pdf", 612, 792), cancellationToken: Ct);

        Assert.Equal(1, await session.InsertAsync(SizedPdf("landscape.pdf", 1000, 400), 1, cancellationToken: Ct));
        await session.SaveAsync(PathFor("out.pdf"), cancellationToken: Ct);

        using var document = engine.Open(PathFor("out.pdf"));
        Assert.Equal(2, document.PageCount);
        Assert.InRange(document.GetPageSize(0).Width / document.GetPageSize(0).Height, 0.77, 0.78);
        Assert.InRange(document.GetPageSize(1).Width / document.GetPageSize(1).Height, 2.49, 2.51);
    }

    [Fact]
    public async Task Rotation_IsAddedToTheSourcePagesOwnRotation()
    {
        using var engine = CreateEngine();
        var session = await EditSession.OpenAsync(engine, SizedPdf("rotated.pdf", 595, 842, rotation: 90), cancellationToken: Ct);
        session.Rotate(0, clockwise: true);
        await session.SaveAsync(PathFor("out.pdf"), cancellationToken: Ct);

        using var document = engine.Open(PathFor("out.pdf"));
        Assert.Equal(180, document.GetPageRotation(0));
    }

    [Fact]
    public async Task Save_OverTheOpenFile_ReplacesIt()
    {
        using var engine = CreateEngine();
        var path = TextPdf("in.pdf", "One", "Two");
        var session = await EditSession.OpenAsync(engine, path, cancellationToken: Ct);
        session.Delete(0);

        await session.SaveAsync(path, cancellationToken: Ct);

        Assert.Equal(["Two"], PageTexts(engine, path));
        Assert.Single(Directory.GetFiles(_dir));
    }

    // Ported: PasswordSecurity_RequiresPasswordAndCanBeReopened
    [Fact]
    public async Task PasswordSecurity_RequiresPasswordAndCanBeReopened()
    {
        using var engine = CreateEngine();
        var session = await EditSession.OpenAsync(engine, TextPdf("in.pdf", "Secret page"), cancellationToken: Ct);
        session.SetPasswordSecurity("Correct Horse 42");

        await session.SaveAsync(PathFor("protected.pdf"), cancellationToken: Ct);

        var serialized = Encoding.Latin1.GetString(await File.ReadAllBytesAsync(PathFor("protected.pdf"), Ct));
        Assert.Contains("/AESV3", serialized, StringComparison.Ordinal);    // AES-256, PDF 2.0 security handler
        Assert.DoesNotContain("Secret page", serialized, StringComparison.Ordinal);
        Assert.Throws<PdfPasswordException>(() => engine.Open(PathFor("protected.pdf")).Dispose());
        Assert.Throws<PdfPasswordException>(() => engine.Open(PathFor("protected.pdf"), "Wrong password 99").Dispose());
        Assert.Equal(["Secret page"], PageTexts(engine, PathFor("protected.pdf"), "Correct Horse 42"));
        Assert.Equal("Correct Horse 42", session.Pages[0].Source.Password);

        // Editing continues on the encrypted file, and saving keeps it encrypted.
        session.Duplicate(0);
        await session.SaveAsync(PathFor("protected-2.pdf"), cancellationToken: Ct);
        Assert.Throws<PdfPasswordException>(() => engine.Open(PathFor("protected-2.pdf")).Dispose());
        Assert.Equal(2, PageTexts(engine, PathFor("protected-2.pdf"), "Correct Horse 42").Length);

        await Assert.ThrowsAsync<PdfPasswordException>(() => EditSession.OpenAsync(engine, PathFor("protected.pdf"), cancellationToken: Ct));
        var reopened = await EditSession.OpenAsync(engine, PathFor("protected.pdf"), "Correct Horse 42", Ct);
        Assert.Single(reopened.Pages);
        Assert.True(reopened.HasPasswordSecurity);
    }

    // Ported: PasswordSecurity_CanBeRemovedAndSavedAsUnlockedPdf
    [Fact]
    public async Task PasswordSecurity_CanBeRemovedAndSavedAsUnlockedPdf()
    {
        using var engine = CreateEngine();
        var session = await EditSession.OpenAsync(engine, TextPdf("in.pdf", "One", "Two"), cancellationToken: Ct);
        session.SetPasswordSecurity("Correct Horse 42");
        await session.SaveAsync(PathFor("protected.pdf"), cancellationToken: Ct);

        Assert.True(session.RemovePasswordSecurity());
        await session.SaveAsync(PathFor("unlocked.pdf"), cancellationToken: Ct);

        using var unlocked = engine.Open(PathFor("unlocked.pdf"));
        Assert.False(unlocked.IsEncrypted);
        Assert.Equal(2, unlocked.PageCount);
        Assert.All(session.Pages, p => Assert.Null(p.Source.Password));
    }

    [Fact]
    public async Task Restriction_ForbidsCopyAndPrint_UntilThePermissionsPasswordIsGiven()
    {
        using var engine = CreateEngine();
        const string secret = "Owner Secret 2026";
        var author = await EditSession.OpenAsync(engine, TextPdf("in.pdf", "One", "Two"), cancellationToken: Ct);
        Assert.Throws<ArgumentException>(() => author.SetRestriction(PdfPermissions.All, secret));
        author.SetRestriction(PdfPermissions.Modify | PdfPermissions.Annotate, secret);
        await author.SaveAsync(PathFor("restricted.pdf"), cancellationToken: Ct);
        Assert.True(author.Allows(PdfPermissions.All)); // whoever set it keeps every right
        Assert.True(author.IsRestricted);

        // Anyone opens it without a password, but may not copy or print.
        using (var plain = engine.Open(PathFor("restricted.pdf")))
        {
            Assert.True(plain.IsEncrypted);
            Assert.Equal(PdfPermissions.Modify | PdfPermissions.Annotate, plain.Permissions);
            Assert.Contains("One", plain.ExtractText(0).GetText(), StringComparison.Ordinal); // the content itself still reads
        }
        var reader = await EditSession.OpenAsync(engine, PathFor("restricted.pdf"), cancellationToken: Ct);
        Assert.False(reader.Allows(PdfPermissions.Copy));
        Assert.False(reader.Allows(PdfPermissions.Print));
        Assert.False(reader.HasPasswordSecurity);
        Assert.Throws<InvalidOperationException>(() => reader.SetRestriction(PdfPermissions.None, "Another One 2026"));
        Assert.False(reader.RemoveRestriction());

        // Saved again without the password: still restricted.
        reader.Rotate(0, clockwise: true);
        await reader.SaveAsync(PathFor("resaved.pdf"), cancellationToken: Ct);
        using (var resaved = engine.Open(PathFor("resaved.pdf")))
            Assert.Equal(PdfPermissions.Modify | PdfPermissions.Annotate, resaved.Permissions);

        // A wrong password changes nothing (and the file still reads); the right one lifts it, then it can be removed.
        Assert.False(await reader.UnlockAsync("wrong password!!", Ct));
        Assert.False(reader.Allows(PdfPermissions.Copy));
        Assert.Equal(2, reader.Pages.Count);
        var again = await EditSession.OpenAsync(engine, PathFor("restricted.pdf"), cancellationToken: Ct);
        Assert.True(await again.UnlockAsync(secret, Ct));
        Assert.True(again.Allows(PdfPermissions.All));
        Assert.True(again.RemoveRestriction());
        await again.SaveAsync(PathFor("free.pdf"), cancellationToken: Ct);
        using var free = engine.Open(PathFor("free.pdf"));
        Assert.False(free.IsEncrypted);
        Assert.Equal(PdfPermissions.All, free.Permissions);
    }

    [Fact]
    public async Task Restriction_WithAnOpenPassword_NeedsItToOpen_AndThePermissionsPasswordOpensItToo()
    {
        using var engine = CreateEngine();
        var session = await EditSession.OpenAsync(engine, TextPdf("in.pdf", "Secret"), cancellationToken: Ct);
        session.SetPasswordSecurity("Open Sesame 2026");
        session.SetRestriction(PdfPermissions.None, "Owner Secret 2026");
        await session.SaveAsync(PathFor("both.pdf"), cancellationToken: Ct);
        Assert.Throws<PdfPasswordException>(() => engine.Open(PathFor("both.pdf")).Dispose());
        using (var reader = engine.Open(PathFor("both.pdf"), "Open Sesame 2026"))
            Assert.Equal(PdfPermissions.None, reader.Permissions);
        using (var owner = engine.Open(PathFor("both.pdf"), "Owner Secret 2026"))
            Assert.Equal(PdfPermissions.All, owner.Permissions);
        // Undo takes the restriction back like any other edit.
        var undo = await EditSession.OpenAsync(engine, TextPdf("undo.pdf", "U"), cancellationToken: Ct);
        undo.SetRestriction(PdfPermissions.Print, "Owner Secret 2026");
        Assert.True(undo.Undo());
        Assert.False(undo.IsRestricted);
    }

    [Fact]
    public async Task PagesFromAnEncryptedFile_CanBeInsertedIntoAPlainOne()
    {
        using var engine = CreateEngine();
        var locked = await EditSession.OpenAsync(engine, TextPdf("secret.pdf", "Locked"), cancellationToken: Ct);
        locked.SetPasswordSecurity("Correct Horse 42");
        await locked.SaveAsync(PathFor("locked.pdf"), cancellationToken: Ct);

        var session = await EditSession.OpenAsync(engine, TextPdf("plain.pdf", "Plain"), cancellationToken: Ct);
        await Assert.ThrowsAsync<PdfPasswordException>(() => session.InsertAsync(PathFor("locked.pdf"), 1, cancellationToken: Ct));
        await session.InsertAsync(PathFor("locked.pdf"), 1, "Correct Horse 42", Ct);
        await session.SaveAsync(PathFor("out.pdf"), cancellationToken: Ct);

        Assert.Equal(["Plain", "Locked"], PageTexts(engine, PathFor("out.pdf")));
    }

    // Ported: SaveMergeExtractAndSplit_ProduceReadablePdfs
    [Fact]
    public async Task SaveMergeExtractAndSplit_ProduceReadablePdfs()
    {
        using var engine = CreateEngine();
        var merged = PathFor("merged.pdf");
        await PdfComposer.MergeAsync(engine, [new PdfSource(TextPdf("first.pdf", "A1", "A2")), new PdfSource(TextPdf("second.pdf", "B1"))], merged, cancellationToken: Ct);
        Assert.Equal(["A1", "A2", "B1"], PageTexts(engine, merged));

        var session = await EditSession.OpenAsync(engine, merged, cancellationToken: Ct);
        await PdfComposer.ExtractAsync(engine, session.Pages, [0, 2], PathFor("extracted.pdf"), cancellationToken: Ct);
        Assert.Equal(["A1", "B1"], PageTexts(engine, PathFor("extracted.pdf")));

        var split = await PdfComposer.SplitEveryPageAsync(engine, session.Pages, PathFor("split"), "part", cancellationToken: Ct);
        Assert.Equal(3, split.Count);
        Assert.Equal(["A2"], PageTexts(engine, split[1]));
    }

    // Ported: Watermark_IsFlattenedIntoSinglePageImage
    [Fact]
    public async Task Watermark_IsFlattenedIntoSinglePageImage()
    {
        using var engine = CreateEngine();
        var session = await EditSession.OpenAsync(engine, TextPdf("in.pdf", "Original searchable text", "Second page"), cancellationToken: Ct);
        session.ApplyWatermark([0, 1], new TextWatermark("CONFIDENTIAL") { Opacity = 0.3, Rotation = -45, Position = WatermarkPosition.BottomRight });

        await session.SaveAsync(PathFor("out.pdf"), cancellationToken: Ct);

        Assert.False(session.IsModified);
        Assert.False(session.HasWatermark);
        using var document = engine.Open(PathFor("out.pdf"));
        Assert.Equal(2, document.PageCount);
        for (var i = 0; i < 2; i++)
        {
            Assert.Empty(document.ExtractText(i).GetText().Trim());
            var image = Assert.Single(document.ExtractImages(i));
            Assert.Equal(new PdfSize(300, 400), document.GetPageSize(i));
            Assert.Equal(1250, image.PixelWidth); // 300 pt at 300 DPI
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(90)]   // page with its own /Rotate: placement follows the page as displayed
    public async Task VectorWatermark_IsCentredAndKeepsTheOriginalText(int pageRotation)
    {
        using var engine = CreateEngine();
        var pdf = new SyntheticPdf();
        var spec = pdf.AddPage(400, 600).Text("Original", 40, 60, 20);
        spec.Rotation = pageRotation;
        var session = await EditSession.OpenAsync(engine, pdf.Save(PathFor("in.pdf")), cancellationToken: Ct);
        session.ApplyWatermark([0], new TextWatermark("CONFIDENTIAL") { Rotation = -45, Flatten = false });

        await session.SaveAsync(PathFor("out.pdf"), cancellationToken: Ct);

        using var document = engine.Open(PathFor("out.pdf"));
        var size = document.GetPageSize(0);
        var lines = document.ExtractText(0).Blocks.SelectMany(b => b.Lines).ToArray();
        Assert.Contains(lines, l => l.Text.Contains("Original", StringComparison.Ordinal));
        var mark = Assert.Single(lines, l => l.Text.Contains("CONFIDENTIAL", StringComparison.Ordinal)).Bounds;
        Assert.InRange(mark.X + mark.Width / 2, size.Width / 2 - 10, size.Width / 2 + 10);
        Assert.InRange(mark.Y + mark.Height / 2, size.Height / 2 - 10, size.Height / 2 + 10);
        Assert.InRange(mark.Width / mark.Height, 0.8, 1.25); // turned 45°, so the box is about square
    }

    [Fact]
    public async Task TiledWatermark_RepeatsOverThePage_AndFlattenedLeavesNoTextToRemove()
    {
        using var engine = CreateEngine();
        var pdf = new SyntheticPdf();
        pdf.AddPage(595, 842).Text("Original", 40, 60, 20);
        pdf.AddPage(595, 842).Text("Original", 40, 60, 20);
        var session = await EditSession.OpenAsync(engine, pdf.Save(PathFor("in.pdf")), cancellationToken: Ct);
        session.ApplyWatermark([0], new TextWatermark("SECRET") { Tiled = true, Flatten = false });
        session.ApplyWatermark([1], new TextWatermark("SECRET") { Tiled = true });

        await session.SaveAsync(PathFor("out.pdf"), cancellationToken: Ct);

        using var document = engine.Open(PathFor("out.pdf"));
        var size = document.GetPageSize(0);
        var marks = document.ExtractText(0).Blocks.SelectMany(b => b.Lines).Where(l => l.Text.Contains("SECRET", StringComparison.Ordinal)).ToArray();
        Assert.InRange(marks.Length, 8, 80);
        // Copies in every quarter of the page.
        foreach (var (qx, qy) in new[] { (0, 0), (1, 0), (0, 1), (1, 1) })
            Assert.Contains(marks, m => (m.Bounds.X + m.Bounds.Width / 2 < size.Width / 2) == (qx == 0) &&
                                        (m.Bounds.Y + m.Bounds.Height / 2 < size.Height / 2) == (qy == 0));
        // Flattened: the page is one image, no text object left to delete.
        Assert.Empty(document.ExtractText(1).Blocks.SelectMany(b => b.Lines));
    }

    [Fact]
    public void MeasureText_UsesHelveticaMetrics()
    {
        using var engine = CreateEngine();
        using var document = engine.CreateEmpty();
        Assert.Equal(22.78, document.MeasureText("Hello", 10), 1); // H .722 + e .556 + l .222 + l .222 + o .556
        Assert.Equal(22.78, document.MeasureText("Hello", 10, TextStyle.Italic), 1); // Oblique shares the metrics
        Assert.Equal(24.45, document.MeasureText("Hello", 10, TextStyle.Bold), 1); // H .722 + e .556 + l .278 + l .278 + o .611
        Assert.Equal(24.45, document.MeasureText("Hello", 10, TextStyle.Bold | TextStyle.Italic), 1);
    }

    // Ported: PdfiumRenderer_PreservesOriginalLandscapeAspectRatio / PdfiumRenderer_HonorsIntrinsicPageRotation
    [Theory]
    [InlineData(1000, 400, 0, 2.49, 2.51)]
    [InlineData(595, 842, 90, 1.41, 1.42)]
    public void Render_FollowsPageSizeAndIntrinsicRotation(double width, double height, int rotation, double minRatio, double maxRatio)
    {
        using var engine = CreateEngine();
        using var document = engine.Open(SizedPdf("render.pdf", width, height, rotation));
        var bitmap = document.Render(0, 72, Ct);
        Assert.InRange((double)bitmap.Width / bitmap.Height, minRatio, maxRatio);
        Assert.Equal(bitmap.Width * 4, bitmap.Stride);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }
}
