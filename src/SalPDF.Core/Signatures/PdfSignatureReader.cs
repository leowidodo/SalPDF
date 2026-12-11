// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace SalPDF.Core.Signatures;

/// <summary>
/// Finds the digital signatures of a PDF file and checks them, offline:
/// <list type="bullet">
/// <item>integrity: the signed bytes (<c>/ByteRange</c>) against the CMS signature in <c>/Contents</c>;</item>
/// <item>identity: the signer's certificate chained to the roots this computer trusts, at the signing time, without
/// downloading anything and without revocation checks;</item>
/// <item>changes: bytes added to the file after the signature;</item>
/// <item>timestamp: an RFC 3161 timestamp of the signature, when there is one.</item>
/// </list>
/// A signature dictionary is always a plain object in the file (its <c>/Contents</c> is left out of the signed bytes by
/// position), so it is found by its <c>/ByteRange</c> without reading the whole PDF structure.
/// </summary>
public static class PdfSignatureReader
{
    private const string TimestampTokenOid = "1.2.840.113549.1.9.16.2.14";
    private const string SigningTimeOid = "1.2.840.113549.1.9.5";

    /// <summary>The signatures of the file at <paramref name="path"/>, in the order they were applied.</summary>
    public static Task<IReadOnlyList<PdfSignature>> ReadAsync(string path, CancellationToken cancellationToken = default) =>
        Task.Run(() =>
        {
            byte[] data;
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                data = new byte[stream.Length];
                stream.ReadExactly(data);
            }
            return Read(data, cancellationToken);
        }, cancellationToken);

    /// <summary>The signatures of a PDF file's bytes, in the order they were applied.</summary>
    public static IReadOnlyList<PdfSignature> Read(byte[] data, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(data);
        var encrypted = data.AsSpan().IndexOf("/Encrypt"u8) >= 0;
        var signatures = new List<PdfSignature>();
        var seen = new HashSet<long>();
        var from = 0;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var found = data.AsSpan(from).IndexOf("/ByteRange"u8);
            if (found < 0) break;
            var at = from + found;
            from = at + 10;
            if (ReadSignature(data, at, encrypted) is { } signature && seen.Add(signature.SignedLength * 31 + at))
                signatures.Add(signature);
        }
        return [.. signatures.OrderBy(s => s.SignedLength)];
    }

    private static PdfSignature? ReadSignature(byte[] data, int byteRangeAt, bool encrypted)
    {
        var reader = new PdfObjectReader(data) { Position = byteRangeAt + 10 };
        if (reader.Read() is not PdfArrayValue { Items.Count: 4 } array || array.Items.Any(item => item is not PdfNumberValue)) return null;
        var range = array.Items.Select(item => (long)((PdfNumberValue)item).Value).ToArray();
        long start1 = range[0], length1 = range[1], start2 = range[2], length2 = range[3];
        if (start1 < 0 || length1 <= 0 || start2 < start1 + length1 || length2 < 0 || start2 + length2 > data.Length) return null;
        var contentsStart = (int)(start1 + length1);
        var contentsEnd = (int)start2;

        // The dictionary: from its "obj" before the signature data to its "endobj" after it.
        var objectStart = FindObjectStart(data, Math.Min(byteRangeAt, contentsStart));
        if (objectStart < 0) return null;
        var dictionaryStart = data.AsSpan(objectStart, Math.Min(4096, data.Length - objectStart)).IndexOf("<<"u8);
        if (dictionaryStart < 0) return null;
        reader.Position = objectStart + dictionaryStart;
        if (reader.Read() is not PdfDictionaryValue dictionary) return null;
        var objectNumber = ObjectNumber(data, objectStart);

        var contents = dictionary["Contents"] as PdfStringValue;
        if (contents is null) return null;
        var format = dictionary.Name("SubFilter") ?? dictionary.Name("Filter") ?? "?";
        var signed = new byte[length1 + length2];
        data.AsSpan((int)start1, (int)length1).CopyTo(signed);
        data.AsSpan((int)start2, (int)length2).CopyTo(signed.AsSpan((int)length1));
        var field = objectNumber is { } number ? FindField(data, number, encrypted) : null;

        var signature = new PdfSignature
        {
            FieldName = field,
            SignerName = (encrypted ? null : dictionary.Text("Name")) ?? "?",
            SigningTime = encrypted ? null : PdfObjectReader.ParseDate(dictionary.Text("M")),
            Reason = encrypted ? null : Clean(dictionary.Text("Reason")),
            Location = encrypted ? null : Clean(dictionary.Text("Location")),
            ContactInfo = encrypted ? null : Clean(dictionary.Text("ContactInfo")),
            Format = format,
            IsCertification = dictionary["Reference"] is PdfArrayValue references && references.Items.OfType<PdfDictionaryValue>()
                .Any(reference => reference.Name("TransformMethod") == "DocMDP"),
            IsDocumentTimestamp = format == "ETSI.RFC3161",
            BytesAddedAfter = data.Length - (start2 + length2),
            SignedLength = start2 + length2,
        };
        return Verify(signature, Trim(contents.Bytes), signed, dictionary);
    }

    /// <summary>The DER data of <c>/Contents</c> without the zero padding a signer reserves room with.</summary>
    private static byte[] Trim(byte[] contents)
    {
        try
        {
            AsnDecoder.ReadEncodedValue(contents, AsnEncodingRules.BER, out _, out _, out var consumed);
            return contents[..consumed];
        }
        catch (AsnContentException)
        {
            return contents;
        }
    }

    private static PdfSignature Verify(PdfSignature signature, byte[] der, byte[] signed, PdfDictionaryValue dictionary)
    {
        try
        {
            return signature.Format switch
            {
                "ETSI.RFC3161" => VerifyDocumentTimestamp(signature, der, signed),
                "adbe.x509.rsa_sha1" => VerifyRsaSha1(signature, der, signed, dictionary),
                "adbe.pkcs7.sha1" => VerifyCms(signature, der, signed, attached: true),
                _ => VerifyCms(signature, der, signed, attached: false), // adbe.pkcs7.detached, ETSI.CAdES.detached
            };
        }
        catch (CryptographicException)
        {
            return signature with { Integrity = SignatureIntegrity.Broken };
        }
        catch (Exception ex) when (ex is AsnContentException or FormatException or ArgumentException)
        {
            return signature with { Integrity = SignatureIntegrity.Unsupported };
        }
    }

    private static PdfSignature VerifyCms(PdfSignature signature, byte[] der, byte[] signed, bool attached)
    {
        SignedCms cms;
        if (attached)
        {
            // adbe.pkcs7.sha1: the signed content is the SHA-1 digest of the signed bytes.
            cms = new SignedCms();
            cms.Decode(der);
        }
        else
        {
            cms = new SignedCms(new ContentInfo(signed), detached: true);
            cms.Decode(der);
        }
        if (cms.SignerInfos.Count == 0) return signature with { Integrity = SignatureIntegrity.Unsupported };
        var signer = cms.SignerInfos[0];
        var certificate = signer.Certificate;
        var digest = DigestName(signer.DigestAlgorithm.Value);
        var withCertificates = signature with
        {
            DigestAlgorithm = digest,
            SignerName = certificate is null ? signature.SignerName : NameOf(certificate),
        };
        if (certificate is null) return withCertificates with { Integrity = SignatureIntegrity.Unsupported };

        var intact = true;
        try { signer.CheckSignature(verifySignatureOnly: true); }
        catch (CryptographicException) { intact = false; }
#pragma warning disable CA5350 // checking a signature someone made with SHA-1, never making one
        if (intact && attached)
            intact = cms.ContentInfo.Content.AsSpan().SequenceEqual(SHA1.HashData(signed));
#pragma warning restore CA5350

        DateTimeOffset? signingTime = null;
        foreach (var attribute in signer.SignedAttributes)
            if (attribute.Oid.Value == SigningTimeOid && attribute.Values.Count > 0)
                signingTime = new Pkcs9SigningTime(attribute.Values[0].RawData).SigningTime;
        SignatureTimestamp? timestamp = null;
        foreach (var attribute in signer.UnsignedAttributes)
        {
            if (attribute.Oid.Value != TimestampTokenOid) continue;
            foreach (var value in attribute.Values)
                if (Rfc3161TimestampToken.TryDecode(value.RawData, out var token, out _))
                {
                    var valid = token.VerifySignatureForSignerInfo(signer, out var authority);
                    timestamp = new SignatureTimestamp(token.TokenInfo.Timestamp, authority is null ? "?" : NameOf(authority), valid);
                }
        }

        var when = timestamp is { IsValid: true } ? timestamp.Time : signingTime ?? signature.SigningTime;
        var (trusted, expired, chain) = Trust(certificate, cms.Certificates, when);
        return withCertificates with
        {
            Integrity = intact ? SignatureIntegrity.Intact : SignatureIntegrity.Broken,
            SigningTime = when,
            Timestamp = timestamp,
            IsTrusted = trusted,
            CertificateExpired = expired,
            Certificates = chain,
        };
    }

    private static PdfSignature VerifyDocumentTimestamp(PdfSignature signature, byte[] der, byte[] signed)
    {
        if (!Rfc3161TimestampToken.TryDecode(der, out var token, out _)) return signature with { Integrity = SignatureIntegrity.Unsupported };
        var intact = token.VerifySignatureForData(signed, out var authority);
        var certificates = new X509Certificate2Collection();
        if (authority is not null) certificates.Add(authority);
        var (trusted, expired, chain) = authority is null ? (false, false, []) : Trust(authority, certificates, token.TokenInfo.Timestamp);
        return signature with
        {
            Integrity = intact ? SignatureIntegrity.Intact : SignatureIntegrity.Broken,
            SignerName = authority is null ? signature.SignerName : NameOf(authority),
            SigningTime = token.TokenInfo.Timestamp,
            DigestAlgorithm = DigestName(token.TokenInfo.HashAlgorithmId.Value),
            IsTrusted = trusted,
            CertificateExpired = expired,
            Certificates = chain,
        };
    }

    /// <summary>adbe.x509.rsa_sha1: the certificate in <c>/Cert</c>, a PKCS#1 signature of the SHA-1 digest in <c>/Contents</c>.</summary>
    private static PdfSignature VerifyRsaSha1(PdfSignature signature, byte[] der, byte[] signed, PdfDictionaryValue dictionary)
    {
        var certificateBytes = dictionary["Cert"] switch
        {
            PdfStringValue single => single.Bytes,
            PdfArrayValue { Items.Count: > 0 } list when list.Items[0] is PdfStringValue first => first.Bytes,
            _ => null,
        };
        if (certificateBytes is null) return signature with { Integrity = SignatureIntegrity.Unsupported };
        var certificate = X509CertificateLoader.LoadCertificate(certificateBytes);
        var value = AsnDecoder.ReadOctetString(der, AsnEncodingRules.BER, out _);
        using var rsa = certificate.GetRSAPublicKey();
        if (rsa is null) return signature with { Integrity = SignatureIntegrity.Unsupported };
#pragma warning disable CA5350 // checking a signature someone made with SHA-1, never making one
        var intact = rsa.VerifyData(signed, value, HashAlgorithmName.SHA1, RSASignaturePadding.Pkcs1);
#pragma warning restore CA5350
        var (trusted, expired, chain) = Trust(certificate, [certificate], signature.SigningTime);
        return signature with
        {
            Integrity = intact ? SignatureIntegrity.Intact : SignatureIntegrity.Broken,
            SignerName = NameOf(certificate),
            DigestAlgorithm = "SHA1",
            IsTrusted = trusted,
            CertificateExpired = expired,
            Certificates = chain,
        };
    }

    /// <summary>
    /// Whether the certificate chains to a root this computer trusts at <paramref name="when"/>: offline (no downloads,
    /// no revocation checks), with the certificates the signature carries as helpers.
    /// </summary>
    private static (bool Trusted, bool Expired, IReadOnlyList<CertificateInfo> Chain) Trust(X509Certificate2 certificate,
        X509Certificate2Collection extra, DateTimeOffset? when)
    {
        using var chain = new X509Chain();
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        chain.ChainPolicy.DisableCertificateDownloads = true;
        chain.ChainPolicy.ExtraStore.AddRange(extra);
        chain.ChainPolicy.VerificationTime = (when ?? DateTimeOffset.Now).LocalDateTime;
        bool trusted;
        try { trusted = chain.Build(certificate); }
        catch (CryptographicException) { trusted = false; }
        var expired = when is { } time && (time < certificate.NotBefore || time > certificate.NotAfter);
        var infos = chain.ChainElements.Count > 0
            ? chain.ChainElements.Select(element => Info(element.Certificate)).ToList()
            : [Info(certificate)];
        return (trusted && !expired, expired, infos);
    }

    private static CertificateInfo Info(X509Certificate2 certificate)
    {
        var email = certificate.GetNameInfo(X509NameType.EmailName, false);
        return new CertificateInfo(
            NameOf(certificate),
            certificate.Subject,
            certificate.Issuer,
            certificate.SerialNumber,
            certificate.NotBefore,
            certificate.NotAfter,
            Convert.ToHexString(certificate.GetCertHash(HashAlgorithmName.SHA256)),
            string.IsNullOrEmpty(email) ? null : email,
            Part(certificate.SubjectName, "O"));
    }

    private static string NameOf(X509Certificate2 certificate)
    {
        var name = certificate.GetNameInfo(X509NameType.SimpleName, false);
        return string.IsNullOrWhiteSpace(name) ? certificate.Subject : name;
    }

    private static string? Part(X500DistinguishedName name, string key)
    {
        foreach (var part in name.EnumerateRelativeDistinguishedNames())
            if (part.GetSingleElementType().FriendlyName == key || (key == "O" && part.GetSingleElementType().Value == "2.5.4.10"))
                return part.GetSingleElementValue();
        return null;
    }

    private static string DigestName(string? oid) => oid switch
    {
        "1.3.14.3.2.26" => "SHA1",
        "2.16.840.1.101.3.4.2.1" => "SHA256",
        "2.16.840.1.101.3.4.2.2" => "SHA384",
        "2.16.840.1.101.3.4.2.3" => "SHA512",
        "1.2.840.113549.2.5" => "MD5",
        _ => oid ?? "?",
    };

    private static string? Clean(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    /// <summary>Where the object holding <paramref name="before"/> starts ("12 0 obj"), searching back at most 64 KB.</summary>
    private static int FindObjectStart(byte[] data, int before)
    {
        var low = Math.Max(0, before - 65536);
        var window = data.AsSpan(low, before - low);
        var index = window.Length;
        while (true)
        {
            index = window[..index].LastIndexOf("obj"u8);
            if (index < 0) return -1;
            // Not "endobj", and followed by a delimiter.
            var isEnd = index >= 3 && window.Slice(index - 3, 3).SequenceEqual("end"u8);
            var after = index + 3 < window.Length ? window[index + 3] : (byte)' ';
            if (!isEnd && (PdfObjectReader.IsSpace(after) || after == '<')) return low + index + 3;
        }
    }

    /// <summary>The object number in front of an "N G obj" ending at <paramref name="objectStart"/>.</summary>
    private static int? ObjectNumber(byte[] data, int objectStart)
    {
        var i = objectStart - 3; // at "obj"
        int Skip(int k) { while (k > 0 && PdfObjectReader.IsSpace(data[k - 1])) k--; return k; }
        int Digits(int k) { while (k > 0 && char.IsAsciiDigit((char)data[k - 1])) k--; return k; }
        var end = Skip(i);
        var generationStart = Digits(end);
        if (generationStart == end) return null;
        var numberEnd = Skip(generationStart);
        var numberStart = Digits(numberEnd);
        if (numberStart == numberEnd) return null;
        return int.TryParse(Encoding.ASCII.GetString(data, numberStart, numberEnd - numberStart), out var number) ? number : null;
    }

    /// <summary>The name (<c>/T</c>) of the field whose value is the signature object, when it is a plain object.</summary>
    private static string? FindField(byte[] data, int signatureObject, bool encrypted)
    {
        if (encrypted) return null;
        var needle = Encoding.ASCII.GetBytes($" {signatureObject} 0 R");
        var from = 0;
        while (true)
        {
            var found = data.AsSpan(from).IndexOf(needle);
            if (found < 0) return null;
            var at = from + found;
            from = at + needle.Length;
            // "/V 9 0 R" (spaces may vary before the number).
            var k = at;
            while (k > 0 && PdfObjectReader.IsSpace(data[k - 1])) k--;
            if (k < 2 || data[k - 1] != 'V' || data[k - 2] != '/') continue;
            var objectStart = FindObjectStart(data, k);
            if (objectStart < 0) continue;
            var dictionaryStart = data.AsSpan(objectStart, Math.Min(4096, data.Length - objectStart)).IndexOf("<<"u8);
            if (dictionaryStart < 0) continue;
            var reader = new PdfObjectReader(data) { Position = objectStart + dictionaryStart };
            if (reader.Read() is PdfDictionaryValue field && field.Name("FT") == "Sig") return Clean(field.Text("T"));
        }
    }
}
