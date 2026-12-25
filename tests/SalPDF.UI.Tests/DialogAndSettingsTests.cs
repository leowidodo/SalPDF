// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using SalPDF.UI.Resources;
using SalPDF.UI.Services;
using SalPDF.UI.ViewModels;
using Xunit;

namespace SalPDF.UI.Tests;

public sealed class DialogAndSettingsTests
{
    [Fact]
    public void PageScope_ParsesRangesAndReportsBadOnes()
    {
        var scope = new PageScopeViewModel(pageCount: 5, current: 2);
        Assert.Equal([0, 1, 2, 3, 4], scope.Indices());
        scope.IsCurrent = true;
        Assert.Equal([2], scope.Indices());
        scope.IsRange = true;
        scope.RangeText = "4, 1-2";
        Assert.Null(scope.Problem);
        Assert.Equal([0, 1, 3], scope.Indices());
        scope.RangeText = "9";
        Assert.Equal(Strings.RangeInvalid, scope.Problem);

        // Several picked thumbnails preselect a range.
        var picked = new PageScopeViewModel(5, 0, PageScope.All, [1, 3]);
        Assert.True(picked.IsRange);
        Assert.Equal([1, 3], picked.Indices());
    }

    [Fact]
    public void Split_GroupsByRanges()
    {
        var dialog = new SplitDialogViewModel(pageCount: 6) { EveryPage = false, RangesText = "1-2, 3, 4-6" };
        Assert.True(dialog.CanAccept);
        Assert.Equal([[0, 1], [2], [3, 4, 5]], dialog.Groups()!.Select(g => g.ToArray()).ToArray());
        dialog.RangesText = "7";
        Assert.False(dialog.CanAccept);
        dialog.EveryPage = true;
        Assert.True(dialog.CanAccept);
    }

    [Fact]
    public void Watermark_BuildsFromTheForm()
    {
        var dialog = new WatermarkDialogViewModel(pageCount: 3, current: 1) { Text = "  DRAFT ", FontSize = 60, OpacityPercent = 50, Rotation = 30 };
        var watermark = dialog.Build();
        Assert.Equal("DRAFT", watermark.Text);
        Assert.Equal(60, watermark.FontSize);
        Assert.Equal(0.5, watermark.Opacity, 3);
        Assert.Equal(30, watermark.Rotation);
        dialog.Text = " ";
        Assert.Equal(Strings.WatermarkTextRequired, dialog.Problem);
    }

    [Fact]
    public void PasswordSecurity_NeedsMatchingPasswords()
    {
        var dialog = new PasswordSecurityDialogViewModel { Password = "correct horse", Confirmation = "correct house" };
        Assert.Equal(Strings.PasswordMismatch, dialog.Problem);
        dialog.Confirmation = "correct horse";
        Assert.True(dialog.CanAccept);
    }

    [Fact]
    public void Print_PicksTheDefaultPrinter()
    {
        var dialog = new PrintDialogViewModel([new PrinterInfo("Office", false), new PrinterInfo("Home", true)], pageCount: 4, current: 0);
        Assert.Equal("Home", dialog.Printer!.Name);
        Assert.True(dialog.CanAccept);
        Assert.Equal(Strings.PrintNoPrinter, new PrintDialogViewModel([], 4, 0).Problem);
        Assert.Equal("Office", new PrintDialogViewModel([new PrinterInfo("Office", false)], 4, 0).Printer!.Name);
    }

    [Fact]
    public async Task Merge_KeepsOrderAndNeedsTwoFiles()
    {
        var picks = new Queue<IReadOnlyList<string>>([["b.pdf", "c.pdf"]]);
        var dialog = new MergeDialogViewModel(() => Task.FromResult(picks.Dequeue()), ["a.pdf"]);
        Assert.Equal(Strings.MergeNeedsTwo, dialog.Problem);
        await dialog.AddCommand.ExecuteAsync(null);
        Assert.Equal(["a.pdf", "b.pdf", "c.pdf"], dialog.Files);
        dialog.SelectedIndex = 2;
        dialog.MoveUpCommand.Execute(null);
        Assert.Equal(["a.pdf", "c.pdf", "b.pdf"], dialog.Files);
        dialog.RemoveCommand.Execute(null);
        Assert.Equal(2, dialog.Files.Count);
        Assert.True(dialog.CanAccept);
    }

    [Fact]
    public void Settings_ImportLegacyOnceAndRoundTrip()
    {
        using var temp = new TempFolder();
        var legacy = temp.File("old-settings.json",
            """{ "WindowWidth": 1500, "WindowHeight": 900, "LastFolder": "/docs", "RecentFiles": ["/docs/a.pdf", "/docs/b.pdf"] }""");
        var data = Path.Combine(temp.Path, "data");

        var store = new SettingsStore(data, NullLog.Instance);
        var settings = store.Load(legacy);
        Assert.Equal(1500, settings.WindowWidth);
        Assert.Equal("/docs", settings.LastFolder);
        Assert.Equal(["/docs/a.pdf", "/docs/b.pdf"], settings.Recent.Select(r => r.Path));
        Assert.True(settings.LegacyImported);
        var legacyText = File.ReadAllText(legacy);

        store.AddRecent("/docs/c.pdf");
        store.RemoveRecent("/docs/a.pdf");

        // A second start reads the new file and does not import again; the old file is never written.
        var again = new SettingsStore(data, NullLog.Instance).Load(legacy);
        Assert.Equal(["/docs/c.pdf", "/docs/b.pdf"], again.Recent.Select(r => r.Path));
        Assert.Equal(legacyText, File.ReadAllText(legacy));
    }

    [Fact]
    public void Settings_BrokenFileIsSetAside()
    {
        using var temp = new TempFolder();
        File.WriteAllText(Path.Combine(temp.Path, "settings.json"), "{ not json");
        var settings = new SettingsStore(temp.Path, NullLog.Instance).Load();
        Assert.Empty(settings.Recent);
        Assert.True(File.Exists(Path.Combine(temp.Path, "settings.json.broken")));
    }

    [Fact]
    public void FileLog_WritesDailyFile()
    {
        using var temp = new TempFolder();
        var log = new FileLog(temp.Path);
        log.Info("hello");
        log.Fail("boom", new InvalidOperationException("inner"));
        var text = File.ReadAllText(log.CurrentFile);
        Assert.Contains("[INF] hello", text, StringComparison.Ordinal);
        Assert.Contains("[ERR] boom", text, StringComparison.Ordinal);
        Assert.Contains("InvalidOperationException: inner", text, StringComparison.Ordinal);
    }

    /// <summary>The copy from the Microsoft Store goes on with what was set in the one from the installer, once.</summary>
    [Fact]
    public void Settings_OfTheInstallersCopy_AreTakenOverOnce()
    {
        using var temp = new TempFolder();
        string installer = Path.Combine(temp.Path, "installer"), fresh = Path.Combine(temp.Path, "fresh"), used = Path.Combine(temp.Path, "used");
        string a = Path.Combine(temp.Path, "a.pdf"), b = Path.Combine(temp.Path, "b.pdf"), c = Path.Combine(temp.Path, "c.pdf");
        var old = new SettingsStore(installer, NullLog.Instance);
        old.Load();
        (old.Current.Language, old.Current.Theme, old.Current.Assistant.Provider) = ("id", "dark", "gemini");
        old.Current.Reader.Positions["book.epub"] = 7;
        old.AddRecent(a);
        old.AddRecent(b);
        var keys = 0;
        var data = new OlderData(Path.Combine(installer, "settings.json"), () => keys++);

        // The first start: everything.
        var settings = new SettingsStore(fresh, NullLog.Instance).Load(older: data);
        Assert.Equal(("id", "dark", "gemini"), (settings.Language, settings.Theme, settings.Assistant.Provider));
        Assert.Equal([b, a], settings.Recent.Select(r => r.Path));
        Assert.Equal(1, keys);

        // Used before: its own choices stay, documents come along.
        var store = new SettingsStore(used, NullLog.Instance);
        store.Load();
        store.Current.Language = "ja";
        store.AddRecent(c);
        store.AddRecent(a);
        settings = new SettingsStore(used, NullLog.Instance).Load(older: data);
        Assert.Equal(("ja", null, "gemini"), (settings.Language, settings.Theme, settings.Assistant.Provider));
        Assert.Equal([a, c, b], settings.Recent.Select(r => r.Path));
        Assert.Equal(7, settings.Reader.Positions["book.epub"]);
        Assert.Equal(2, keys);

        // Never again: what is cleared here stays cleared.
        store = new SettingsStore(used, NullLog.Instance);
        store.Load(older: data);
        store.RemoveRecent(b);
        Assert.Equal([a, c], new SettingsStore(used, NullLog.Instance).Load(older: data).Recent.Select(r => r.Path));
        Assert.Equal(2, keys);

        // A broken file, or none, is no reason not to start.
        File.WriteAllText(data.SettingsFile, "{");
        Assert.Empty(new SettingsStore(Path.Combine(temp.Path, "x"), NullLog.Instance).Load(older: data).Recent);
        File.Delete(data.SettingsFile);
        Assert.Empty(new SettingsStore(Path.Combine(temp.Path, "y"), NullLog.Instance).Load(older: data).Recent);
    }
}
