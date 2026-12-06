// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

namespace SalPDF.Assistant;

/// <summary>
/// Where the AI API key is kept: the operating system's own protected store (Windows DPAPI, macOS Keychain, the Linux
/// Secret Service), implemented by the entry point. Never a plain file and never the settings.
/// </summary>
public interface ISecretStore
{
    /// <summary>Whether a saved secret survives a restart; false when no OS store is available (kept in memory only).</summary>
    bool IsPersistent { get; }

    string? Read(string name);

    /// <exception cref="SecretStoreException">The OS store refused it.</exception>
    void Write(string name, string secret);

    void Delete(string name);
}

public sealed class SecretStoreException : Exception
{
    public SecretStoreException()
    {
    }

    public SecretStoreException(string message) : base(message)
    {
    }

    public SecretStoreException(string message, Exception innerException) : base(message, innerException)
    {
    }
}

/// <summary>Keeps secrets for this session only (tests, or a system without a key store).</summary>
public sealed class MemorySecretStore : ISecretStore
{
    private readonly Dictionary<string, string> _secrets = new(StringComparer.Ordinal);
    private readonly Lock _lock = new();

    public bool IsPersistent => false;

    public string? Read(string name)
    {
        lock (_lock) return _secrets.GetValueOrDefault(name);
    }

    public void Write(string name, string secret)
    {
        lock (_lock) _secrets[name] = secret;
    }

    public void Delete(string name)
    {
        lock (_lock) _secrets.Remove(name);
    }
}
