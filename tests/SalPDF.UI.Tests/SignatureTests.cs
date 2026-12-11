// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SalPDF.Core.Signatures;
using SalPDF.UI.Resources;
using SalPDF.UI.ViewModels;
using Xunit;
using static SalPDF.UI.Tests.TestSupport;

namespace SalPDF.UI.Tests;

/// <summary>
/// The signature bar, panel and Signatures button with a file that carries a real signature (made here with a
/// self-signed test certificate); the fake engine shows its pages, the signature is read from the file itself.
/// </summary>
public sealed class SignatureTests
{
    [AvaloniaFact]
    public async Task ASignedFile_ShowsTheBar_AndThePanelListsTheSignature()
    {
        using var temp = new TempFolder();
        var path = temp.File("signed.pdf");
        File.WriteAllBytes(path, SignedPdf());
        var ui = new FakeInteractions();
        var (window, viewModel) = Show(() => new FakeEngine(1), ui);
        await viewModel.OpenPathAsync(path);
        var document = viewModel.SelectedDocument!;
        await WaitUntilAsync(() => document.HasSignatures, "the signature is read");

        // Self-signed: intact, but the signer is not verified, so the bar warns.
        Assert.True(document.IsSignatureBannerVisible);
        Assert.True(document.SignatureBannerWarning);
        Dispatcher.UIThread.RunJobs();
        var bar = window.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "SignatureBanner");
        Assert.True(bar.IsEffectivelyVisible);
        Assert.Equal(Strings.SignatureBannerWarning, window.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "SignatureBannerText").Text);
        Assert.True(window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "SignaturesRailButton").IsEffectivelyVisible);

        // Ctrl+Shift+G opens the panel with the signature's card.
        window.KeyPressQwerty(PhysicalKey.G, RawInputModifiers.Control | RawInputModifiers.Shift);
        await WaitUntilAsync(() => document.IsSignaturesPanel, "the signature panel");
        var item = Assert.Single(document.Signatures);
        Assert.Equal(Strings.SignatureValidWarnings, item.Headline);
        Assert.Contains("SalPDF Test Signer", item.SignedBy, StringComparison.Ordinal);
        Assert.Contains(item.Checks, check => check.Text == Strings.SignatureIntact && check.IsOk);
        Assert.Contains(item.Checks, check => check.Text == Strings.SignatureSelfSigned && check.IsWarning);
        Assert.Contains(item.Facts, fact => fact.Contains("Approved", StringComparison.Ordinal));
        Assert.Contains(item.Certificate, line => line.Contains("CN=SalPDF Test Signer", StringComparison.Ordinal));
        Dispatcher.UIThread.RunJobs();
        var list = window.GetVisualDescendants().OfType<ScrollViewer>().Single(s => s.Name == "SignatureList");
        Assert.True(list.IsEffectivelyVisible);
        Assert.Contains(list.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == Strings.SignatureValidWarnings);

        // The bar can be hidden.
        document.HideSignatureBannerCommand.Execute(null);
        Assert.False(document.IsSignatureBannerVisible);
        await viewModel.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task SavingOverASignedFile_AsksFirst()
    {
        using var temp = new TempFolder();
        var path = temp.File("signed.pdf");
        File.WriteAllBytes(path, SignedPdf());
        var ui = new FakeInteractions { Confirm = false };
        var (_, viewModel) = Show(() => new FakeEngine(1), ui);
        await viewModel.OpenPathAsync(path);
        var document = viewModel.SelectedDocument!;
        await WaitUntilAsync(() => document.HasSignatures, "the signature is read");

        Assert.False(await document.SaveAsync());
        Assert.Contains(Strings.SignatureSaveConfirm, ui.Messages);
        await viewModel.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task AnUnsignedFile_HasNoBar_AndTheButtonSaysSo()
    {
        using var temp = new TempFolder();
        var ui = new FakeInteractions();
        var (window, viewModel) = Show(() => new FakeEngine(1), ui);
        await viewModel.OpenPathAsync(temp.File("a.pdf"));
        var document = viewModel.SelectedDocument!;
        await WaitUntilAsync(() => document.Pages[0].Image is not null, "the page");
        Assert.False(document.IsSignatureBannerVisible);

        Dispatcher.UIThread.RunJobs();
        var button = window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "SignaturesButton");
        button.Command!.Execute(null);
        await WaitUntilAsync(() => ui.Messages.Contains(Strings.SignaturesNone), "the note that there are no signatures");
        Assert.False(document.IsSignaturesPanel);
        await viewModel.DisposeAsync();
    }

    [Fact]
    public void AnInvalidSignature_MakesTheBarRed()
    {
        var broken = new SignatureItemViewModel(new PdfSignature
        {
            SignerName = "Someone",
            Format = "adbe.pkcs7.detached",
            Integrity = SignatureIntegrity.Broken,
        });
        Assert.True(broken.IsInvalid);
        Assert.Equal(Strings.SignatureInvalid, broken.Headline);
        Assert.Contains(broken.Checks, check => check.Text == Strings.SignatureBroken && check.IsProblem);
    }

    /// <summary>A one-page PDF signed (adbe.pkcs7.detached) with a self-signed test certificate.</summary>
    internal static byte[] SignedPdf()
    {
        const int room = 8192;
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=SalPDF Test Signer, O=SalPDF Test", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(5));
        var objects = new[]
        {
            "<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [4 0 R] /SigFlags 3 >> >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Annots [4 0 R] >>",
            "<< /FT /Sig /T (Approval) /V 5 0 R /Type /Annot /Subtype /Widget /Rect [0 0 0 0] /P 3 0 R >>",
            "<< /Type /Sig /Filter /Adobe.PPKLite /SubFilter /adbe.pkcs7.detached /Reason (Approved) " +
            $"/ByteRange [0 0000000000 0000000000 0000000000] /Contents <{new string('0', room * 2)}> >>",
        };
        var text = new StringBuilder("%PDF-1.7\n");
        foreach (var (body, i) in objects.Select((body, i) => (body, i)))
            text.Append(CultureInfo.InvariantCulture, $"{i + 1} 0 obj\n{body}\nendobj\n");
        text.Append("trailer\n<< /Root 1 0 R >>\n%%EOF\n");
        var whole = text.ToString();
        var pdf = Encoding.ASCII.GetBytes(whole);
        var contentsStart = whole.IndexOf("/Contents <", StringComparison.Ordinal) + 10;
        var contentsEnd = contentsStart + room * 2 + 2;
        Encoding.ASCII.GetBytes(string.Create(CultureInfo.InvariantCulture, $"0 {contentsStart:D10} {contentsEnd:D10} {pdf.Length - contentsEnd:D10}"))
            .CopyTo(pdf, whole.IndexOf("/ByteRange [", StringComparison.Ordinal) + 12);
        var cms = new SignedCms(new ContentInfo([.. pdf.AsSpan(0, contentsStart), .. pdf.AsSpan(contentsEnd)]), detached: true);
        cms.ComputeSignature(new CmsSigner(certificate));
        Encoding.ASCII.GetBytes(Convert.ToHexString(cms.Encode())).CopyTo(pdf, contentsStart + 1);
        return pdf;
    }
}
