// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using SalPDF.Core.Signatures;
using Xunit;

namespace SalPDF.Core.Tests.Signatures;

/// <summary>Digital signatures on self-made PDFs, signed here with a self-signed test certificate.</summary>
public sealed class PdfSignatureReaderTests
{
    private static readonly X509Certificate2 Certificate = CreateCertificate();

    private static IReadOnlyList<PdfSignature> Signatures(byte[] pdf) => PdfSignatureReader.Read(pdf, TestContext.Current.CancellationToken);

    [Fact]
    public void ASignedDocument_IsIntact_WithItsDetails()
    {
        var pdf = SignedPdf("adbe.pkcs7.detached");
        var signature = Assert.Single(Signatures(pdf));
        Assert.Equal(SignatureIntegrity.Intact, signature.Integrity);
        Assert.Equal("Approval", signature.FieldName);
        Assert.Equal("SalPDF Test Signer", signature.SignerName); // the certificate's name, not the PDF's /Name
        Assert.Equal("Approved", signature.Reason);
        Assert.Equal("Jakarta", signature.Location);
        Assert.Equal("adbe.pkcs7.detached", signature.Format);
        Assert.Equal("SHA256", signature.DigestAlgorithm);
        Assert.False(signature.ChangedAfterSigning);
        Assert.Equal(new DateTimeOffset(2026, 12, 10, 10, 30, 0, TimeSpan.FromHours(7)), signature.SigningTime);
        // Self-signed: intact, but the signer's identity is not verified.
        Assert.False(signature.IsTrusted);
        Assert.True(signature.Signer!.IsSelfSigned);
        Assert.Equal("SalPDF Test", signature.Signer.Organization);
        Assert.Equal(SignatureVerdict.ValidWithWarnings, signature.Verdict);
        Assert.Equal(Convert.ToHexString(Certificate.GetCertHash(HashAlgorithmName.SHA256)), signature.Signer.Sha256Fingerprint);
    }

    [Fact]
    public void AChangedByte_BreaksTheSignature()
    {
        var pdf = SignedPdf("adbe.pkcs7.detached");
        var at = Encoding.Latin1.GetString(pdf).IndexOf("Hello", StringComparison.Ordinal);
        pdf[at] = (byte)'J';
        var signature = Assert.Single(Signatures(pdf));
        Assert.Equal(SignatureIntegrity.Broken, signature.Integrity);
        Assert.Equal(SignatureVerdict.Invalid, signature.Verdict);
    }

    [Fact]
    public void BytesAddedAfterSigning_AreReported_AndTheSignedPartStaysIntact()
    {
        var pdf = SignedPdf("adbe.pkcs7.detached");
        var update = Encoding.ASCII.GetBytes("\n7 0 obj\n<< /Producer (later edit) >>\nendobj\n");
        var signature = Assert.Single(Signatures([.. pdf, .. update]));
        Assert.Equal(SignatureIntegrity.Intact, signature.Integrity);
        Assert.Equal(update.Length, signature.BytesAddedAfter);
        Assert.True(signature.ChangedAfterSigning);
    }

    [Fact]
    public void TheOlderSha1Format_IsChecked()
    {
        var signature = Assert.Single(Signatures(SignedPdf("adbe.pkcs7.sha1")));
        Assert.Equal(SignatureIntegrity.Intact, signature.Integrity);
        Assert.True(signature.IsWeakDigest || signature.DigestAlgorithm == "SHA256");
    }

    [Fact]
    public void AnUnsignedDocument_HasNoSignatures() =>
        Assert.Empty(Signatures(Encoding.ASCII.GetBytes("%PDF-1.7\n1 0 obj\n<< /Type /Catalog >>\nendobj\n%%EOF\n")));

    [Fact]
    public void DamagedSignatureData_IsUnknown_NotACrash()
    {
        var pdf = SignedPdf("adbe.pkcs7.detached");
        var text = Encoding.Latin1.GetString(pdf);
        var contents = text.IndexOf("/Contents <", StringComparison.Ordinal) + 11;
        for (var i = 0; i < 40; i++) pdf[contents + i] = (byte)'f';
        var signature = Assert.Single(Signatures(pdf));
        Assert.NotEqual(SignatureVerdict.Valid, signature.Verdict);
    }

    [Theory]
    [InlineData("D:20261113154250+07'00'", 2026, 11, 13, 15, 42, 50, 7)]
    [InlineData("D:2026", 2026, 1, 1, 0, 0, 0, 0)]
    [InlineData("D:20260102030405Z", 2026, 1, 2, 3, 4, 5, 0)]
    public void PdfDates_AreRead(string text, int y, int mo, int d, int h, int mi, int s, int offset) =>
        Assert.Equal(new DateTimeOffset(y, mo, d, h, mi, s, TimeSpan.FromHours(offset)), PdfObjectReader.ParseDate(text));

    /// <summary>
    /// A one-page PDF with a signature field "Approval": the signature dictionary is written with room for the
    /// signature, the byte range around it filled in, then the CMS signature of those bytes put in the room.
    /// </summary>
    private static byte[] SignedPdf(string format)
    {
        const int room = 8192;
        var placeholder = new string('0', room * 2);
        var objects = new[]
        {
            "<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [5 0 R] /SigFlags 3 >> >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Contents 4 0 R /Annots [5 0 R] >>",
            "<< /Length 38 >>\nstream\nBT /F1 12 Tf 72 720 Td (Hello) Tj ET\nendstream",
            "<< /FT /Sig /T (Approval) /V 6 0 R /Type /Annot /Subtype /Widget /Rect [0 0 0 0] /P 3 0 R >>",
            $"<< /Type /Sig /Filter /Adobe.PPKLite /SubFilter /{format} /Name (Someone) /Reason (Approved) /Location (Jakarta) " +
            $"/M (D:20261210103000+07'00') /ByteRange [0 0000000000 0000000000 0000000000] /Contents <{placeholder}> >>",
        };
        var text = new StringBuilder("%PDF-1.7\n");
        var offsets = new List<int>();
        for (var i = 0; i < objects.Length; i++)
        {
            offsets.Add(text.Length);
            text.Append(CultureInfo.InvariantCulture, $"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }
        var xref = text.Length;
        text.Append(CultureInfo.InvariantCulture, $"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets) text.Append(CultureInfo.InvariantCulture, $"{offset:D10} 00000 n \n");
        text.Append(CultureInfo.InvariantCulture, $"trailer\n<< /Size {objects.Length + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");

        var pdf = Encoding.ASCII.GetBytes(text.ToString());
        var whole = text.ToString();
        var contentsStart = whole.IndexOf("/Contents <", StringComparison.Ordinal) + 10;
        var contentsEnd = contentsStart + room * 2 + 2;
        var range = $"0 {contentsStart:D10} {contentsEnd:D10} {pdf.Length - contentsEnd:D10}";
        var rangeAt = whole.IndexOf("/ByteRange [", StringComparison.Ordinal) + 12;
        Encoding.ASCII.GetBytes(range).CopyTo(pdf, rangeAt);

        byte[] signed = [.. pdf.AsSpan(0, contentsStart), .. pdf.AsSpan(contentsEnd)];
#pragma warning disable CA5350 // the old adbe.pkcs7.sha1 format, made here to test reading it
        var cms = format == "adbe.pkcs7.sha1"
            ? new SignedCms(new ContentInfo(SHA1.HashData(signed)), detached: false)
            : new SignedCms(new ContentInfo(signed), detached: true);
#pragma warning restore CA5350
        cms.ComputeSignature(new CmsSigner(Certificate) { DigestAlgorithm = new Oid("2.16.840.1.101.3.4.2.1") });
        var hex = Convert.ToHexString(cms.Encode());
        Assert.True(hex.Length <= room * 2);
        Encoding.ASCII.GetBytes(hex).CopyTo(pdf, contentsStart + 1);
        return pdf;
    }

    private static X509Certificate2 CreateCertificate()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=SalPDF Test Signer, O=SalPDF Test", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.NonRepudiation, true));
        return request.CreateSelfSigned(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2036, 1, 1, 0, 0, 0, TimeSpan.Zero));
    }
}
