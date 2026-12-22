// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using SalPDF.Core.Editing;
using SalPDF.Engine;
using Xunit;

namespace SalPDF.Core.Tests.Editing;

/// <summary>Page-model and save logic, independent of the native engine (runs everywhere).</summary>
public sealed class EditSessionTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("salpdf-edit-").FullName;
    private readonly FakeFileEngine _engine = new();
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string PathFor(string name) => Path.Combine(_dir, name);

    private static string[] Labels(string path) => [.. FakeFileEngine.Read(path).Pages.Select(p => p.Label)];

    [Fact]
    public async Task UndoAndRedoWalkThroughTheEdits_AndUndoingEverythingIsUnmodified()
    {
        var session = await EditSession.OpenAsync(_engine, FakeFileEngine.Write(PathFor("in.pdf"), "1", "2", "3"), cancellationToken: Ct);
        var original = session.Pages.ToArray();
        session.Rotate(0, clockwise: true);
        session.Delete(2);
        session.SetPasswordSecurity("correct horse battery");

        Assert.True(session.Undo());
        Assert.Null(session.OpenPassword);
        Assert.True(session.Undo());
        Assert.Equal(3, session.Pages.Count);
        Assert.True(session.IsModified);
        Assert.True(session.Undo());
        Assert.Equal(original, session.Pages);
        Assert.False(session.IsModified);
        Assert.False(session.Undo());

        Assert.True(session.Redo());
        Assert.Equal(90, session.Pages[0].Rotation);
        Assert.True(session.IsModified);
        session.Duplicate(0);           // a new edit drops what could still be redone
        Assert.False(session.CanRedo);
    }

    [Fact]
    public async Task SeveralPagesTurnAsOneChange()
    {
        var session = await EditSession.OpenAsync(_engine, FakeFileEngine.Write(PathFor("in.pdf"), "1", "2", "3"), cancellationToken: Ct);
        session.Rotate([0, 2, 2], 90);
        session.Rotate([0, 1, 2], -180);
        Assert.Equal([270, 180, 270], session.Pages.Select(p => p.Rotation));
        session.Rotate([1], 360);
        session.Rotate([], 90);
        Assert.True(session.Undo());
        Assert.Equal([90, 0, 90], session.Pages.Select(p => p.Rotation));
        Assert.True(session.Undo());
        Assert.False(session.IsModified);
        Assert.Throws<ArgumentOutOfRangeException>(() => session.Rotate([0], 45));
        Assert.Throws<ArgumentOutOfRangeException>(() => session.Rotate([0, 3], 90));
        Assert.False(session.IsModified);
    }

    [Fact]
    public async Task SavingEndsTheHistory()
    {
        var path = FakeFileEngine.Write(PathFor("in.pdf"), "1", "2");
        var session = await EditSession.OpenAsync(_engine, path, cancellationToken: Ct);
        session.Delete(0);

        await session.SaveAsync(path, cancellationToken: Ct);

        Assert.False(session.CanUndo);
        Assert.False(session.IsModified);
    }

    // Ported: ReorderRotateDelete_UpdatesDocumentModel
    [Fact]
    public async Task ReorderRotateDelete_UpdatesDocumentModel()
    {
        var session = await EditSession.OpenAsync(_engine, FakeFileEngine.Write(PathFor("in.pdf"), "1", "2", "3"), cancellationToken: Ct);
        var second = session.Pages[1];

        Assert.True(session.Move(1, -1));
        Assert.Equal(second.Id, session.Pages[0].Id);
        session.Rotate(0, clockwise: true);
        Assert.Equal(90, session.Pages[0].Rotation);
        Assert.Equal(second.Id, session.Pages[0].Id);
        session.Delete(2);

        Assert.Equal(2, session.Pages.Count);
        Assert.True(session.IsModified);
        Assert.Equal(0, _engine.OpenDocuments);
    }

    [Fact]
    public async Task Move_AtEitherEnd_ChangesNothing()
    {
        var session = await EditSession.OpenAsync(_engine, FakeFileEngine.Write(PathFor("in.pdf"), "1", "2"), cancellationToken: Ct);
        Assert.False(session.Move(0, -1));
        Assert.False(session.Move(1, 1));
        Assert.False(session.Move(0, 0));
        Assert.False(session.IsModified);
    }

    [Fact]
    public async Task Rotate_CounterClockwise_WrapsAround()
    {
        var session = await EditSession.OpenAsync(_engine, FakeFileEngine.Write(PathFor("in.pdf"), "1"), cancellationToken: Ct);
        session.Rotate(0, clockwise: false);
        Assert.Equal(270, session.Pages[0].Rotation);
        session.Rotate(0, clockwise: true);
        Assert.Equal(0, session.Pages[0].Rotation);
    }

    [Fact]
    public async Task Delete_RefusesTheLastPage()
    {
        var session = await EditSession.OpenAsync(_engine, FakeFileEngine.Write(PathFor("in.pdf"), "1"), cancellationToken: Ct);
        Assert.Throws<InvalidOperationException>(() => session.Delete(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => session.Rotate(1, true));
    }

    // Ported: Duplicate_InsertsIndependentCopyAfterSelectedPage
    [Fact]
    public async Task Duplicate_InsertsIndependentCopyAfterSelectedPage()
    {
        var session = await EditSession.OpenAsync(_engine, FakeFileEngine.Write(PathFor("in.pdf"), "1", "2"), cancellationToken: Ct);
        var source = session.Pages[0];

        session.Duplicate(0);

        Assert.Equal(3, session.Pages.Count);
        Assert.Equal(source.SourcePageIndex, session.Pages[1].SourcePageIndex);
        Assert.NotEqual(source.Id, session.Pages[1].Id);
        session.Rotate(1, true);
        Assert.Equal(0, session.Pages[0].Rotation);
        Assert.True(session.IsModified);
    }

    [Fact]
    public async Task Insert_AddsAllPagesAtPosition_AndSaveWritesThemWithRotation()
    {
        var session = await EditSession.OpenAsync(_engine, FakeFileEngine.Write(PathFor("in.pdf"), "a1", "a2"), cancellationToken: Ct);
        var changes = 0;
        session.Changed += (_, _) => changes++;

        Assert.Equal(2, await session.InsertAsync(FakeFileEngine.Write(PathFor("b.pdf"), "b1", "b2"), 1, cancellationToken: Ct));
        session.Rotate(3, clockwise: true);
        await session.SaveAsync(PathFor("out.pdf"), cancellationToken: Ct);

        Assert.Equal(["a1", "b1", "b2", "a2"], Labels(PathFor("out.pdf")));
        Assert.Equal(90, FakeFileEngine.Read(PathFor("out.pdf")).Pages[3].Rotation);
        Assert.False(session.IsModified);
        Assert.Equal(PathFor("out.pdf"), session.FilePath);
        Assert.All(session.Pages, p => Assert.Equal(PathFor("out.pdf"), p.Source.Path));
        Assert.Equal(3, changes);
        Assert.Equal(0, _engine.OpenDocuments);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => session.InsertAsync(PathFor("b.pdf"), 5, cancellationToken: Ct));
    }

    [Fact]
    public async Task Save_AddsRotationToThePagesOwnRotation()
    {
        var file = FakeFileEngine.Read(FakeFileEngine.Write(PathFor("in.pdf"), "1"));
        File.WriteAllText(PathFor("in.pdf"), System.Text.Json.JsonSerializer.Serialize(file with { Pages = [new("1", 270)] }));
        var session = await EditSession.OpenAsync(_engine, PathFor("in.pdf"), cancellationToken: Ct);

        session.Rotate(0, clockwise: true);
        await session.SaveAsync(PathFor("out.pdf"), cancellationToken: Ct);

        Assert.Equal(0, FakeFileEngine.Read(PathFor("out.pdf")).Pages[0].Rotation);
    }

    [Fact]
    public async Task Save_OverTheOpenFile_ReplacesIt()
    {
        var path = FakeFileEngine.Write(PathFor("in.pdf"), "1", "2", "3");
        var session = await EditSession.OpenAsync(_engine, path, cancellationToken: Ct);
        session.Delete(0);

        await session.SaveAsync(path, cancellationToken: Ct);

        Assert.Equal(["2", "3"], Labels(path));
        Assert.Equal(2, session.Pages.Count);
        Assert.Single(Directory.GetFiles(_dir));
    }

    [Fact]
    public async Task FailedSave_KeepsTheOriginalAndLeavesNoTemporaryFile()
    {
        var path = FakeFileEngine.Write(PathFor("in.pdf"), "1", "2");
        var session = await EditSession.OpenAsync(_engine, path, cancellationToken: Ct);
        session.Delete(0);
        _engine.FailOnSave = true;

        await Assert.ThrowsAsync<PdfEngineException>(() => session.SaveAsync(path, cancellationToken: Ct));

        Assert.Equal(["1", "2"], Labels(path));
        Assert.Single(Directory.GetFiles(_dir));
        Assert.True(session.IsModified);
        Assert.Equal(0, _engine.OpenDocuments);
    }

    [Fact]
    public async Task CancelledSave_WritesNothing()
    {
        var session = await EditSession.OpenAsync(_engine, FakeFileEngine.Write(PathFor("in.pdf"), "1"), cancellationToken: Ct);
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => session.SaveAsync(PathFor("out.pdf"), cancellationToken: cts.Token));
        Assert.False(File.Exists(PathFor("out.pdf")));
    }

    [Fact]
    public async Task Save_ReportsProgressUpToOne()
    {
        var session = await EditSession.OpenAsync(_engine, FakeFileEngine.Write(PathFor("in.pdf"), "1", "2", "3", "4"), cancellationToken: Ct);
        var reports = new List<double>();
        await session.SaveAsync(PathFor("out.pdf"), new SynchronousProgress(reports.Add), Ct);
        Assert.Equal([0.25, 0.5, 0.75, 1.0], reports);
    }

    // Ported: PasswordSecurity_RejectsWeakOrPdfIncompatiblePasswords
    [Theory]
    [InlineData(null, PasswordProblem.Empty)]
    [InlineData("   ", PasswordProblem.Empty)]
    [InlineData("short", PasswordProblem.TooShort)]
    [InlineData("a secure passphrase", PasswordProblem.None)]
    public void PasswordPolicy_ChecksLength(string? password, PasswordProblem expected) =>
        Assert.Equal(expected, PasswordPolicy.Check(password));

    [Theory]
    [InlineData("", PasswordStrength.None)]
    [InlineData("aaaaaaaaaaaa", PasswordStrength.Weak)]
    [InlineData("123456789012", PasswordStrength.Weak)]
    [InlineData("Password1234", PasswordStrength.Weak)]
    [InlineData("kucingkucing", PasswordStrength.Fair)]
    [InlineData("kucingmakanikan", PasswordStrength.Strong)]
    [InlineData("k8#Vq2!mZ7@pL4", PasswordStrength.VeryStrong)]
    public void PasswordPolicy_EstimatesStrength(string password, PasswordStrength expected) =>
        Assert.Equal(expected, PasswordPolicy.Estimate(password));

    [Fact]
    public async Task PasswordSecurity_RejectsWeakOrPdfIncompatiblePasswords()
    {
        var session = await EditSession.OpenAsync(_engine, FakeFileEngine.Write(PathFor("in.pdf"), "1"), cancellationToken: Ct);
        Assert.Equal(PasswordProblem.TooLong, PasswordPolicy.Check(new string('€', 43))); // 129 UTF-8 bytes
        Assert.Throws<ArgumentException>(() => session.SetPasswordSecurity("short"));
        Assert.Throws<ArgumentException>(() => session.SetPasswordSecurity(new string('€', 43)));
        Assert.False(session.IsModified);
        session.SetPasswordSecurity("a secure passphrase");
        Assert.Equal("a secure passphrase", session.OpenPassword);
    }

    [Fact]
    public async Task PasswordSecurity_IsWrittenWithRandomOwnerPassword_AndKeptAfterReopen()
    {
        var session = await EditSession.OpenAsync(_engine, FakeFileEngine.Write(PathFor("in.pdf"), "1"), cancellationToken: Ct);
        session.SetPasswordSecurity("Correct Horse 42");
        await session.SaveAsync(PathFor("out.pdf"), cancellationToken: Ct);

        var encryption = Assert.IsType<PdfEncryption>(_engine.LastSaveOptions?.Encryption);
        Assert.Equal("Correct Horse 42", encryption.UserPassword);
        Assert.Equal(32, encryption.OwnerPassword.Length);
        Assert.NotEqual(encryption.UserPassword, encryption.OwnerPassword);
        Assert.Equal(PdfPermissions.All, encryption.Permissions);
        Assert.Equal("Correct Horse 42", session.Pages[0].Source.Password);
        Assert.True(session.HasPasswordSecurity);

        await Assert.ThrowsAsync<PdfPasswordException>(() => EditSession.OpenAsync(_engine, PathFor("out.pdf"), cancellationToken: Ct));
        var reopened = await EditSession.OpenAsync(_engine, PathFor("out.pdf"), "Correct Horse 42", Ct);
        Assert.True(reopened.HasPasswordSecurity);
    }

    // Ported: PasswordSecurity_CanBeRemovedAndSavedAsUnlockedPdf
    [Fact]
    public async Task PasswordSecurity_CanBeRemovedAndSavedAsUnlockedPdf()
    {
        var session = await EditSession.OpenAsync(_engine, FakeFileEngine.Write(PathFor("in.pdf"), "1", "2"), cancellationToken: Ct);
        session.SetPasswordSecurity("Correct Horse 42");
        await session.SaveAsync(PathFor("protected.pdf"), cancellationToken: Ct);

        Assert.True(session.RemovePasswordSecurity());
        Assert.False(session.HasPasswordSecurity);
        Assert.False(session.RemovePasswordSecurity());
        await session.SaveAsync(PathFor("unlocked.pdf"), cancellationToken: Ct);

        Assert.Null(FakeFileEngine.Read(PathFor("unlocked.pdf")).Password);
        Assert.Equal(2, session.Pages.Count);
        Assert.All(session.Pages, p => Assert.Null(p.Source.Password));
    }

    [Fact]
    public void Source_DoesNotRevealItsPassword()
    {
        var source = new PdfSource(PathFor("x.pdf"), "Correct Horse 42");
        Assert.DoesNotContain("Horse", source.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("Horse", new PageReference(source, 0).ToString(), StringComparison.Ordinal);
    }

    // Ported: SaveMergeExtractAndSplit_ProduceReadablePdfs
    [Fact]
    public async Task MergeExtractAndSplit()
    {
        var first = FakeFileEngine.Write(PathFor("first.pdf"), "f1", "f2");
        var second = FakeFileEngine.Write(PathFor("second.pdf"), "s1");
        var merged = PathFor("merged.pdf");
        await PdfComposer.MergeAsync(_engine, [new PdfSource(first), new PdfSource(second)], merged, cancellationToken: Ct);
        Assert.Equal(["f1", "f2", "s1"], Labels(merged));

        var session = await EditSession.OpenAsync(_engine, merged, cancellationToken: Ct);
        await PdfComposer.ExtractAsync(_engine, session.Pages, [2, 0], PathFor("extracted.pdf"), cancellationToken: Ct);
        Assert.Equal(["s1", "f1"], Labels(PathFor("extracted.pdf")));

        var reports = new List<double>();
        var split = await PdfComposer.SplitEveryPageAsync(_engine, session.Pages, PathFor("split"), "part", new SynchronousProgress(reports.Add), Ct);
        Assert.Equal(["part-page-001.pdf", "part-page-002.pdf", "part-page-003.pdf"], split.Select(Path.GetFileName));
        Assert.Equal(["f2"], Labels(split[1]));
        Assert.Equal(1.0, reports[^1]);

        var parts = await PdfComposer.SplitByRangesAsync(_engine, session.Pages, "1-2, 3", PathFor("ranges"), "doc", cancellationToken: Ct);
        Assert.Equal(["doc-part-01.pdf", "doc-part-02.pdf"], parts.Select(Path.GetFileName));
        Assert.Equal(["f1", "f2"], Labels(parts[0]));
        Assert.Equal(0, _engine.OpenDocuments);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => PdfComposer.ExtractAsync(_engine, session.Pages, [3], PathFor("x.pdf"), cancellationToken: Ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => PdfComposer.WriteAsync(_engine, [], PathFor("x.pdf"), cancellationToken: Ct));
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private sealed class SynchronousProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }
}
