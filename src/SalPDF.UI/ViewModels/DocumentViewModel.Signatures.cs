// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SalPDF.Core.Signatures;
using SalPDF.UI.Resources;

namespace SalPDF.UI.ViewModels;

/// <summary>How a line of the signature panel reads: fine, a warning, or a problem.</summary>
public enum SignatureCheckKind
{
    Ok,
    Warning,
    Problem,
    Info,
}

/// <summary>One finding about a signature, as the panel lists it.</summary>
public sealed record SignatureCheck(string Text, SignatureCheckKind Kind)
{
    public bool IsOk => Kind == SignatureCheckKind.Ok;
    public bool IsWarning => Kind == SignatureCheckKind.Warning;
    public bool IsProblem => Kind == SignatureCheckKind.Problem;
    public bool IsInfo => Kind == SignatureCheckKind.Info;
}

/// <summary>One digital signature in the signature panel: its verdict, who and when, what was checked, its certificate.</summary>
public sealed class SignatureItemViewModel
{
    public SignatureItemViewModel(PdfSignature signature)
    {
        Signature = signature;
        Headline = signature.Verdict switch
        {
            SignatureVerdict.Valid => Strings.SignatureValid,
            SignatureVerdict.ValidWithWarnings => Strings.SignatureValidWarnings,
            SignatureVerdict.Invalid => Strings.SignatureInvalid,
            _ => Strings.SignatureUnknown,
        };
        SignedBy = Format(Strings.SignatureSignedBy, signature.SignerName);
        SignedAt = signature.SigningTime is { } time ? Format(Strings.SignatureSignedAt, When(time)) : null;

        var facts = new List<string>();
        if (signature.FieldName is { } field) facts.Add(Format(Strings.SignatureField, field));
        if (signature.Reason is { } reason) facts.Add(Format(Strings.SignatureReason, reason));
        if (signature.Location is { } location) facts.Add(Format(Strings.SignatureLocation, location));
        if (signature.ContactInfo is { } contact) facts.Add(Format(Strings.SignatureContact, contact));
        Facts = facts;

        var checks = new List<SignatureCheck>();
        if (signature.IsDocumentTimestamp) checks.Add(new(Strings.SignatureIsTimestamp, SignatureCheckKind.Info));
        if (signature.IsCertification) checks.Add(new(Strings.SignatureIsCertification, SignatureCheckKind.Info));
        checks.Add(signature.Integrity switch
        {
            SignatureIntegrity.Intact => new(Strings.SignatureIntact, SignatureCheckKind.Ok),
            SignatureIntegrity.Broken => new(Strings.SignatureBroken, SignatureCheckKind.Problem),
            _ => new(Format(Strings.SignatureUnsupported, signature.Format), SignatureCheckKind.Warning),
        });
        if (signature.Integrity == SignatureIntegrity.Intact)
        {
            checks.Add(signature.ChangedAfterSigning
                ? new(Strings.SignatureChangedAfter, SignatureCheckKind.Warning)
                : new(Strings.SignatureNotChanged, SignatureCheckKind.Ok));
            if (signature.IsTrusted) checks.Add(new(Strings.SignatureTrusted, SignatureCheckKind.Ok));
            else if (signature.Signer is { IsSelfSigned: true }) checks.Add(new(Strings.SignatureSelfSigned, SignatureCheckKind.Warning));
            else checks.Add(new(Strings.SignatureUntrusted, SignatureCheckKind.Warning));
            if (signature.CertificateExpired) checks.Add(new(Strings.SignatureExpired, SignatureCheckKind.Warning));
            if (signature.Timestamp is { } stamp)
                checks.Add(stamp.IsValid
                    ? new(Format(Strings.SignatureTimestamp, When(stamp.Time), stamp.Authority), SignatureCheckKind.Ok)
                    : new(Strings.SignatureTimestampInvalid, SignatureCheckKind.Problem));
            if (signature.IsWeakDigest)
                checks.Add(new(Format(Strings.SignatureWeak, signature.DigestAlgorithm!.Replace("SHA", "SHA-", StringComparison.Ordinal)),
                    SignatureCheckKind.Warning));
            checks.Add(new(Strings.SignatureOffline, SignatureCheckKind.Info));
        }
        Checks = checks;

        Certificate = signature.Signer is { } signer
            ? [.. new[]
            {
                Format(Strings.CertIssuedTo, signer.Subject),
                Format(Strings.CertIssuedBy, signer.Issuer),
                signer.Organization is { } organization ? Format(Strings.CertOrganization, organization) : null,
                signer.Email is { } email ? Format(Strings.CertEmail, email) : null,
                string.Format(CultureInfo.CurrentCulture, Strings.CertValidity, signer.NotBefore.LocalDateTime.ToString("d", CultureInfo.CurrentCulture),
                    signer.NotAfter.LocalDateTime.ToString("d", CultureInfo.CurrentCulture)),
                Format(Strings.CertSerial, signer.SerialNumber),
                Format(Strings.CertFingerprint, signer.Sha256Fingerprint),
            }.OfType<string>()]
            : [];
    }

    public PdfSignature Signature { get; }
    public string Headline { get; }
    public string SignedBy { get; }
    public string? SignedAt { get; }
    public IReadOnlyList<string> Facts { get; }
    public IReadOnlyList<SignatureCheck> Checks { get; }
    public IReadOnlyList<string> Certificate { get; }
    public bool HasCertificate => Certificate.Count > 0;

    public bool IsValid => Signature.Verdict == SignatureVerdict.Valid;
    public bool IsWarning => Signature.Verdict is SignatureVerdict.ValidWithWarnings or SignatureVerdict.Unknown;
    public bool IsInvalid => Signature.Verdict == SignatureVerdict.Invalid;

    private static string Format(string format, params object[] values) => string.Format(CultureInfo.CurrentCulture, format, values);

    private static string When(DateTimeOffset time) => time.ToLocalTime().ToString("f", CultureInfo.CurrentCulture);
}

public sealed partial class DocumentViewModel
{
    private CancellationTokenSource? _signatureRead;

    /// <summary>The digital signatures of the file on disk, in the order they were applied (read when it opens and after saving).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSignatures), nameof(IsSignatureBannerVisible), nameof(SignatureBannerText),
        nameof(SignatureBannerValid), nameof(SignatureBannerWarning), nameof(SignatureBannerInvalid))]
    public partial IReadOnlyList<SignatureItemViewModel> Signatures { get; private set; } = [];

    public bool HasSignatures => Signatures.Count > 0;

    /// <summary>The bar over the pages that says the document is signed, until the user hides it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSignatureBannerVisible))]
    public partial bool SignatureBannerHidden { get; private set; }

    public bool IsSignatureBannerVisible => HasSignatures && !SignatureBannerHidden;

    private SignatureVerdict BannerVerdict =>
        Signatures.Any(s => s.Signature.Verdict == SignatureVerdict.Invalid) ? SignatureVerdict.Invalid
        : Signatures.Any(s => s.Signature.Verdict == SignatureVerdict.Unknown) ? SignatureVerdict.Unknown
        : Signatures.Any(s => s.Signature.Verdict == SignatureVerdict.ValidWithWarnings) ? SignatureVerdict.ValidWithWarnings
        : SignatureVerdict.Valid;

    public string SignatureBannerText => BannerVerdict switch
    {
        SignatureVerdict.Valid => Strings.SignatureBannerValid,
        SignatureVerdict.ValidWithWarnings => Strings.SignatureBannerWarning,
        SignatureVerdict.Invalid => Strings.SignatureBannerInvalid,
        _ => Strings.SignatureBannerUnknown,
    };

    public bool SignatureBannerValid => BannerVerdict == SignatureVerdict.Valid;
    public bool SignatureBannerWarning => BannerVerdict is SignatureVerdict.ValidWithWarnings or SignatureVerdict.Unknown;
    public bool SignatureBannerInvalid => BannerVerdict == SignatureVerdict.Invalid;

    /// <summary>Reads the signatures of the file on disk again (off the UI thread); a damaged file just has none.</summary>
    internal async Task LoadSignaturesAsync()
    {
        _signatureRead?.Cancel();
        var cts = _signatureRead = new CancellationTokenSource();
        var path = FilePath;
        try
        {
            if (path.Length == 0 || !File.Exists(path))
            {
                Signatures = [];
                return;
            }
            var found = await PdfSignatureReader.ReadAsync(path, cts.Token);
            if (cts.IsCancellationRequested) return;
            Signatures = [.. found.Select(signature => new SignatureItemViewModel(signature))];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
        }
    }

    /// <summary>Ctrl+Shift+G, the Signatures button and the bar's button: the signature panel, or a note that there are none.</summary>
    [RelayCommand]
    private async Task ShowSignaturesAsync()
    {
        if (!HasSignatures)
        {
            if (Ui is { } ui) await ui.ShowMessageAsync(Strings.SignaturesNone);
            return;
        }
        Panel = SidePanel.Signatures;
        ThumbnailsVisible = true;
    }

    [RelayCommand]
    private void HideSignatureBanner() => SignatureBannerHidden = true;

    /// <summary>Saving over a signed file rewrites it, so its signatures stop being valid: asked first.</summary>
    private async Task<bool> MaySaveOverSignaturesAsync(string path)
    {
        if (!HasSignatures || Ui is not { } ui) return true;
        if (!string.Equals(Path.GetFullPath(path), Path.GetFullPath(FilePath), OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
                ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            return true;
        return await ui.ConfirmAsync(Strings.SignatureSaveConfirm);
    }
}
