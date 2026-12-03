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
