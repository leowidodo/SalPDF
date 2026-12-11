// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

namespace SalPDF.Core.Signatures;

/// <summary>The overall result of checking one signature, as a reader sees it.</summary>
public enum SignatureVerdict
{
    /// <summary>Intact, the signer's certificate is trusted, and nothing was added after signing.</summary>
    Valid,

    /// <summary>The signed content is intact, but the signer is not verified or the document changed afterwards.</summary>
    ValidWithWarnings,

    /// <summary>The signed content was altered or the signature does not match the certificate.</summary>
    Invalid,

    /// <summary>The signature could not be checked (unknown format, damaged data).</summary>
    Unknown,
}

/// <summary>Whether the signed bytes still match the signature.</summary>
public enum SignatureIntegrity
{
    Intact,
    Broken,
    Unsupported,
}

/// <summary>A certificate as the signature panel shows it.</summary>
public sealed record CertificateInfo(
    string Name,
    string Subject,
    string Issuer,
    string SerialNumber,
    DateTimeOffset NotBefore,
    DateTimeOffset NotAfter,
    string Sha256Fingerprint,
    string? Email,
    string? Organization)
{
    /// <summary>Issued by itself (the signer made the certificate).</summary>
    public bool IsSelfSigned => Subject == Issuer;
}

/// <summary>A trusted timestamp (RFC 3161) proving the signature existed at <see cref="Time"/>.</summary>
public sealed record SignatureTimestamp(DateTimeOffset Time, string Authority, bool IsValid);

/// <summary>One digital signature of a PDF and what checking it found.</summary>
public sealed record PdfSignature
{
    /// <summary>The name of the signature field (as the PDF names it), if it could be read.</summary>
    public string? FieldName { get; init; }

    /// <summary>Who signed: the certificate's name, or the name the PDF gives when there is no certificate.</summary>
    public required string SignerName { get; init; }

    /// <summary>When it was signed: the timestamp, the time in the signature, or the time the PDF gives (in that order).</summary>
    public DateTimeOffset? SigningTime { get; init; }

    public string? Reason { get; init; }
    public string? Location { get; init; }
    public string? ContactInfo { get; init; }

    /// <summary>The signature format (<c>/SubFilter</c>), e.g. <c>adbe.pkcs7.detached</c>.</summary>
    public required string Format { get; init; }

    /// <summary>The digest algorithm (SHA-256, SHA-1, ...), if known.</summary>
    public string? DigestAlgorithm { get; init; }

    /// <summary>SHA-1 or MD5: an algorithm that no longer protects well against forgery.</summary>
    public bool IsWeakDigest => DigestAlgorithm is "SHA1" or "MD5";

    /// <summary>A certifying signature (DocMDP): the author certified the document and what may change in it.</summary>
    public bool IsCertification { get; init; }

    /// <summary>A document timestamp (ETSI.RFC3161) rather than a person's signature.</summary>
    public bool IsDocumentTimestamp { get; init; }

    public SignatureIntegrity Integrity { get; init; }

    /// <summary>Bytes added to the file after this signature (later edits or signatures); 0 when it covers the whole file.</summary>
    public long BytesAddedAfter { get; init; }

    public bool ChangedAfterSigning => BytesAddedAfter > 0;

    /// <summary>The signer's certificate chains to a root trusted on this computer (checked offline, no revocation).</summary>
    public bool IsTrusted { get; init; }

    /// <summary>The signer's certificate was outside its validity period at the signing time.</summary>
    public bool CertificateExpired { get; init; }

    public SignatureTimestamp? Timestamp { get; init; }

    /// <summary>The signer's certificate first, then its issuers as far as they are known.</summary>
    public IReadOnlyList<CertificateInfo> Certificates { get; init; } = [];

    public CertificateInfo? Signer => Certificates.Count > 0 ? Certificates[0] : null;

    /// <summary>Where this revision ends in the file (bytes); signatures are listed in this order.</summary>
    public long SignedLength { get; init; }

    public SignatureVerdict Verdict => Integrity switch
    {
        SignatureIntegrity.Broken => SignatureVerdict.Invalid,
        SignatureIntegrity.Unsupported => SignatureVerdict.Unknown,
        _ when Timestamp is { IsValid: false } => SignatureVerdict.Invalid,
        _ when IsTrusted && !ChangedAfterSigning && !CertificateExpired => SignatureVerdict.Valid,
        _ => SignatureVerdict.ValidWithWarnings,
    };
}
