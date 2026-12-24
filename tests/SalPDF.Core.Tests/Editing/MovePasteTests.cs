// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using SalPDF.Core.Editing;
using Xunit;

namespace SalPDF.Core.Tests.Editing;

/// <summary>Pages moved together, deleted together, and copied from one document to another.</summary>
public sealed class MovePasteTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("salpdf-paste-").FullName;
    private readonly FakeFileEngine _engine = new();
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string PathFor(string name) => Path.Combine(_dir, name);

    private static string[] Labels(string path) => [.. FakeFileEngine.Read(path).Pages.Select(p => p.Label)];

    private Task<EditSession> OpenAsync(string name, params string[] labels) =>
        EditSession.OpenAsync(_engine, FakeFileEngine.Write(PathFor(name), labels), cancellationToken: Ct);

    private static string Order(EditSession session) => string.Concat(session.Pages.Select(p => p.SourcePageIndex + 1));

    [Theory]
    [InlineData(new[] { 0 }, 3, "23145")]
    [InlineData(new[] { 4 }, 0, "51234")]
    [InlineData(new[] { 0, 2 }, 5, "24513")]
    [InlineData(new[] { 3, 1 }, 0, "24135")] // in their order in the document, not in the order picked
    [InlineData(new[] { 0, 4 }, 2, "21534")] // dropped between them
    public async Task MovePages_TakesThemThereInOneStep(int[] pages, int position, string expected)
    {
        var session = await OpenAsync("in.pdf", "1", "2", "3", "4", "5");
        var ids = session.Pages.Select(p => p.Id).Order().ToArray();
        Assert.True(session.MovePages(pages, position));
        Assert.Equal(expected, Order(session));
        Assert.Equal(ids, session.Pages.Select(p => p.Id).Order());
        Assert.True(session.Undo());
        Assert.Equal("12345", Order(session));
        Assert.False(session.CanUndo);
    }

    [Theory]
    [InlineData(new[] { 1 }, 1)]
    [InlineData(new[] { 1 }, 2)]
    [InlineData(new[] { 1, 2 }, 2)]
    [InlineData(new int[0], 0)]
    public async Task MovePages_ToWhereTheyAre_ChangesNothing(int[] pages, int position)
    {
        var session = await OpenAsync("in.pdf", "1", "2", "3", "4", "5");
        Assert.False(session.MovePages(pages, position));
        Assert.False(session.IsModified);
        Assert.False(session.CanUndo);
    }

    [Fact]
    public async Task DeletingSeveralPages_IsOneStep_AndNeverLeavesNone()
    {
        var session = await OpenAsync("in.pdf", "1", "2", "3");
        session.Delete([0, 2]);
        Assert.Equal("2", Order(session));
        session.Undo();
        Assert.Equal("123", Order(session));
        Assert.Throws<InvalidOperationException>(() => session.Delete([0, 1, 2]));
        Assert.Throws<ArgumentException>(() => session.InsertPages(0, [session.Pages[0]]));
    }

    [Fact]
    public async Task PastedInTheSameDocument_NoFileIsWritten()
    {
        using var clipboard = new PageClipboard(_dir);
        var session = await OpenAsync("in.pdf", "1", "2", "3");
        session.Rotate(1, clockwise: true);
        clipboard.Copy(session, [2, 1]);
        session.Undo(); // the copy is as it was when copied
        session.InsertPages(0, await clipboard.TakeAsync(_engine, session, cancellationToken: Ct));
        session.InsertPages(0, await clipboard.TakeAsync(_engine, session, cancellationToken: Ct)); // and again
        Assert.Equal("2323123", Order(session));
        Assert.Equal([90, 0, 90, 0, 0, 0, 0], session.Pages.Select(p => p.Rotation));
        Assert.Empty(Directory.GetDirectories(_dir));
    }

    [Fact]
    public async Task PastedInAnotherDocument_SurvivesTheFirstBeingOverwritten()
    {
        var clipboard = new PageClipboard(_dir);
        var from = await OpenAsync("from.pdf", "a", "b", "c");
        var into = await OpenAsync("into.pdf", "1", "2");
        clipboard.Copy(from, [0, 2]);
        into.InsertPages(1, await clipboard.TakeAsync(_engine, into, cancellationToken: Ct));
        FakeFileEngine.Write(PathFor("from.pdf"), "x");
        await into.SaveAsync(PathFor("out.pdf"), cancellationToken: Ct);
        Assert.Equal(["1", "a", "c", "2"], Labels(PathFor("out.pdf")));
        // The file in between cannot be read by others, and goes when SalPDF ends.
        var kept = Assert.Single(Directory.GetFiles(Assert.Single(Directory.GetDirectories(_dir))));
        Assert.True(FakeFileEngine.Read(kept).Password!.Length >= 32);
        clipboard.Dispose();
        Assert.Empty(Directory.GetDirectories(_dir));
    }

    [Fact]
    public async Task CopiedPages_SurviveSavingTheirOwnDocument()
    {
        using var clipboard = new PageClipboard(_dir);
        var session = await OpenAsync("in.pdf", "1", "2", "3");
        clipboard.Copy(session, [0]);
        session.Delete(0);
        await clipboard.BeforeOverwriteAsync(_engine, PathFor("other.pdf"), Ct); // another file: nothing to do
        Assert.Empty(Directory.GetDirectories(_dir));
        await clipboard.BeforeOverwriteAsync(_engine, PathFor("in.pdf"), Ct);
        await session.SaveAsync(PathFor("in.pdf"), cancellationToken: Ct);
        session.InsertPages(2, await clipboard.TakeAsync(_engine, session, cancellationToken: Ct));
        await session.SaveAsync(PathFor("in.pdf"), cancellationToken: Ct);
        Assert.Equal(["2", "3", "1"], Labels(PathFor("in.pdf")));
    }

    [Fact]
    public async Task FileChangedSinceTheCopy_NothingIsPasted_RatherThanOtherPages()
    {
        using var clipboard = new PageClipboard(_dir);
        var from = await OpenAsync("from.pdf", "a", "b");
        var into = await OpenAsync("into.pdf", "1");
        clipboard.Copy(from, [1]);
        FakeFileEngine.Write(PathFor("from.pdf"), "something", "else entirely");
        Assert.Empty(await clipboard.TakeAsync(_engine, into, cancellationToken: Ct));
        Assert.Empty(await clipboard.TakeAsync(_engine, from, cancellationToken: Ct));
        clipboard.Clear();
        Assert.Empty(await clipboard.TakeAsync(_engine, into, cancellationToken: Ct));
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);
}
