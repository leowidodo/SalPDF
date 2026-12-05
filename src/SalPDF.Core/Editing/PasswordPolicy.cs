// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Text;

namespace SalPDF.Core.Editing;

public enum PasswordProblem
{
    None,
    Empty,
    TooShort,
    /// <summary>PDF 2.0 (AES-256) passwords are limited to 127 UTF-8 bytes.</summary>
    TooLong,
}

/// <summary>How hard a password is to guess, shown while it is typed (the file itself is always AES-256).</summary>
public enum PasswordStrength
{
    None,
    Weak,
    Fair,
    Strong,
    VeryStrong,
}

/// <summary>Rules for a new open password, unchanged from SalPDF 0.28. The UI shows the problem in the user's language.</summary>
public static class PasswordPolicy
{
    public const int MinimumLength = 12;
    public const int MaximumUtf8Bytes = 127;

    public static PasswordProblem Check(string? password)
    {
        if (string.IsNullOrWhiteSpace(password)) return PasswordProblem.Empty;
        if (password.Length < MinimumLength) return PasswordProblem.TooShort;
        if (Encoding.UTF8.GetByteCount(password) > MaximumUtf8Bytes) return PasswordProblem.TooLong;
        return PasswordProblem.None;
    }

    /// <summary>
    /// A rough estimate of the password's strength: the bits of a random password of the same length and kinds of
    /// characters, less what repeats and runs (aaaa, 1234, abcd) take away. Under 50 bits is weak, under 70 fair, under
    /// 90 strong. Never sent anywhere; a guide only, the policy above decides what is accepted.
    /// </summary>
    public static PasswordStrength Estimate(string? password)
    {
        if (string.IsNullOrEmpty(password)) return PasswordStrength.None;
        int pool = 0;
        if (password.Any(char.IsAsciiLetterLower)) pool += 26;
        if (password.Any(char.IsAsciiLetterUpper)) pool += 26;
        if (password.Any(char.IsAsciiDigit)) pool += 10;
        if (password.Any(c => c < 128 && !char.IsAsciiLetterOrDigit(c))) pool += 33;
        if (password.Any(c => c >= 128)) pool += 100;

        // Each character counts fully unless it repeats the previous one or continues a run (b after a, 4 after 3).
        double effective = 1;
        for (var i = 1; i < password.Length; i++)
        {
            var step = password[i] - password[i - 1];
            effective += step == 0 ? 0.2 : Math.Abs(step) == 1 ? 0.4 : 1;
        }
        var distinct = password.Distinct().Count();
        effective = Math.Min(effective, distinct * 2.5);
        // A well-known password inside counts as a single character.
        foreach (var word in CommonWords)
            if (password.Contains(word, StringComparison.OrdinalIgnoreCase)) effective -= word.Length - 1;
        effective = Math.Max(effective, 1);

        var bits = effective * Math.Log2(Math.Max(pool, 2));
        return bits switch
        {
            < 50 => PasswordStrength.Weak,
            < 70 => PasswordStrength.Fair,
            < 90 => PasswordStrength.Strong,
            _ => PasswordStrength.VeryStrong,
        };
    }

    private static readonly string[] CommonWords =
        ["password", "passw0rd", "katasandi", "sandi", "rahasia", "qwerty", "asdfgh", "admin", "welcome", "letmein", "iloveyou", "123456", "abc123"];

    internal static void Validate(string? password)
    {
        var message = Check(password) switch
        {
            PasswordProblem.None => null,
            PasswordProblem.Empty => "An open password is required.",
            PasswordProblem.TooShort => $"The open password must contain at least {MinimumLength} characters.",
            _ => $"The open password cannot exceed {MaximumUtf8Bytes} UTF-8 bytes (PDF 2.0).",
        };
        if (message is not null) throw new ArgumentException(message, nameof(password));
    }
}
