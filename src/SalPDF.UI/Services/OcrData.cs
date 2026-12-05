// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Security.Cryptography;
using SalPDF.Engine;

namespace SalPDF.UI.Services;

/// <summary>
/// The Tesseract language files shipped with SalPDF (tessdata_fast 4.1.0, Apache-2.0: Indonesian and English, as in
/// 0.28). A file is only used when its SHA-256 matches, so a replaced model can neither run nor change results unnoticed.
/// </summary>
public static class OcrData
{
    public static IReadOnlyDictionary<string, string> TrustedHashes { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["ind"] = "69786901da87ab8766c1ea7fbb10b28f2110c14da3f6c8f2735df131fba95d88",
        ["eng"] = "7d4322bd2a7749724879683fc3912cb542f19906c83bcc1a52132556427170b2",
    };

    private static readonly Lock s_gate = new();
    private static readonly Dictionary<string, OcrOptions?> s_found = new(StringComparer.Ordinal);

    /// <summary>OCR settings for the verified languages in <paramref name="directory"/> (Indonesian first), or null when there are none.</summary>
    public static OcrOptions? Find(string? directory)
    {
        if (string.IsNullOrEmpty(directory)) return null;
        lock (s_gate)
        {
            if (s_found.TryGetValue(directory, out var cached)) return cached;
            var languages = TrustedHashes.Where(l => IsTrusted(Path.Combine(directory, l.Key + ".traineddata"), l.Value)).Select(l => l.Key).ToList();
            return s_found[directory] = languages.Count == 0 ? null : new OcrOptions(directory, string.Join('+', languages));
        }
    }

    private static bool IsTrusted(string path, string hash)
    {
        try
        {
            using var stream = File.OpenRead(path);
            return Convert.ToHexStringLower(SHA256.HashData(stream)) == hash;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
