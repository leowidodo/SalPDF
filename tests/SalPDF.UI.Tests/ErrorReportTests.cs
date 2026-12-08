// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Globalization;
using System.IO.Compression;
using Avalonia.Headless.XUnit;
using SalPDF.UI.Resources;
using SalPDF.UI.Services;
using SalPDF.UI.ViewModels;
using Xunit;
using static SalPDF.UI.Tests.TestSupport;

namespace SalPDF.UI.Tests;

/// <summary>The error report: only with consent, reviewed by the user, without file names, folders or names.</summary>
public sealed class ErrorReportTests
{
    [Fact]
    public void Scrub_RemovesFileNamesPathsAndNames_ButKeepsTheStackTrace()
    {
        var log = string.Join('\n',
            "2026-12-07 10:00:00.000 +07:00 [INF] Opened ‹Gaji Karyawan 2026.pdf› (3 pages) in 812 ms.",
            "2026-12-07 10:00:01.000 +07:00 [WRN] Open ‹x.pdf› failed: Could not find file 'D:\\Data Rahasia\\Kontrak PT ABC.pdf'.",
            "System.IO.IOException: Access to C:\\Users\\budi\\Documents\\laporan.docx is denied by BUDI-PC",
            "   at SalPDF.UI.Foo() in /home/runner/work/SalPDF/SalPDF/src/SalPDF.UI/Foo.cs:line 42",
            "   at SalPDF.UI.Bar() in D:\\a\\SalPDF\\src\\SalPDF.UI\\Bar.cs:line 7",
            "Saved in /home/budi/Dokumen/surat.pdf");
        var scrubbed = ErrorReport.Scrub(log, "budi", "BUDI-PC", @"C:\Users\budi");

        foreach (var secret in new[] { "Gaji", "Karyawan", "Rahasia", "Kontrak", "laporan", "budi", "BUDI", "surat", "Dokumen" })
            Assert.DoesNotContain(secret, scrubbed, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Opened ‹file.pdf› (3 pages) in 812 ms.", scrubbed, StringComparison.Ordinal);
        Assert.Contains("Could not find file '[path.pdf]'", scrubbed, StringComparison.Ordinal);
        Assert.Contains("/home/runner/work/SalPDF/SalPDF/src/SalPDF.UI/Foo.cs:line 42", scrubbed, StringComparison.Ordinal);
        Assert.Contains(@"D:\a\SalPDF\src\SalPDF.UI\Bar.cs:line 7", scrubbed, StringComparison.Ordinal);
    }

    [Fact]
    public void CrashMark_IsOfferedOnce()
    {
        using var temp = new TempFolder();
        Assert.False(ErrorReport.TakeCrashMark(temp.Path));
        ErrorReport.MarkCrash(temp.Path);
        Assert.True(ErrorReport.TakeCrashMark(temp.Path));
        Assert.False(ErrorReport.TakeCrashMark(temp.Path));
    }

    [AvaloniaFact]
    public async Task Report_NeedsConsent_ThenSavesTheReviewedTextAndOpensAnEmail()
    {
        using var temp = new TempFolder();
        var logs = Directory.CreateDirectory(Path.Combine(temp.Path, "logs")).FullName;
        await File.WriteAllTextAsync(Path.Combine(logs, "salpdf-20261207.log"),
            "2026-12-07 10:00:00.000 +07:00 [ERR] Convert failed for ‹Neraca Rahasia.pdf›\nSystem.InvalidOperationException: boom\n");
        var ui = new FakeInteractions();
        ErrorReportDialogViewModel? shown = null;
        var (_, viewModel) = Show(() => new FakeEngine(1), ui, configure: s => s with { DataDirectory = temp.Path });

        // Without consent nothing is saved or opened.
        ui.Dialog = d =>
        {
            shown = Assert.IsType<ErrorReportDialogViewModel>(d);
            Assert.False(shown.CanAccept);
            return false;
        };
        await viewModel.ReportProblemCommand.ExecuteAsync(null);
        Assert.NotNull(shown);
        Assert.Contains(ErrorReport.Address, shown.Explanation, StringComparison.Ordinal);
        Assert.Contains("boom", shown.Preview, StringComparison.Ordinal);
        Assert.DoesNotContain("Neraca", shown.Preview, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(temp.Path, "reports")));
        Assert.Empty(ui.OpenedLinks);

        // With consent: the user's text and their edit of the preview are what is saved.
        ui.Dialog = d =>
        {
            var report = (ErrorReportDialogViewModel)d;
            report.Description = "Klik Konversi lalu tertutup";
            report.Preview = report.Preview.Replace("boom", "[removed by the user]", StringComparison.Ordinal);
            report.Agree = true;
            Assert.True(report.CanAccept);
            return true;
        };
        await viewModel.ReportProblemCommand.ExecuteAsync(null);
        var zip = Assert.Single(Directory.GetFiles(Path.Combine(temp.Path, "reports"), "SalPDF-report-*.zip"));
        string text;
        using (var archive = ZipFile.OpenRead(zip))
        using (var reader = new StreamReader(Assert.Single(archive.Entries).Open()))
            text = await reader.ReadToEndAsync();
        Assert.StartsWith("What happened (written by the user):", text, StringComparison.Ordinal);
        Assert.Contains("Klik Konversi lalu tertutup", text, StringComparison.Ordinal);
        Assert.Contains("[removed by the user]", text, StringComparison.Ordinal);
        Assert.DoesNotContain("boom", text, StringComparison.Ordinal);
        Assert.Contains($"SalPDF {MainWindowViewModel.AppFullVersion}", text, StringComparison.Ordinal); // the exact build

        var mail = Assert.Single(ui.OpenedLinks);
        Assert.StartsWith($"mailto:{ErrorReport.Address}?subject=", mail.OriginalString, StringComparison.Ordinal);
        Assert.Contains(Uri.EscapeDataString(Path.GetFileName(zip)), mail.OriginalString, StringComparison.Ordinal);
        Assert.Equal(Path.Combine(temp.Path, "reports"), Assert.Single(ui.Revealed));
        Assert.Equal(string.Format(CultureInfo.CurrentCulture, Strings.ReportSaved, zip, ErrorReport.Address), ui.Messages[^1]);
        await viewModel.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task AfterACrash_TheFirstWindowOffersTheReport()
    {
        var ui = new FakeInteractions { Dialog = _ => false };
        var (_, viewModel) = Show(() => new FakeEngine(1), ui);
        viewModel.OfferReportAfterCrash = true;
        await viewModel.StartAsync();
        var dialog = Assert.IsType<ErrorReportDialogViewModel>(Assert.Single(ui.Dialogs));
        Assert.Equal(string.Format(CultureInfo.CurrentCulture, Strings.ReportExplanationCrash, ErrorReport.Address), dialog.Explanation);
        await viewModel.StartAsync(); // offered once
        Assert.Single(ui.Dialogs);
        await viewModel.DisposeAsync();
    }
}
