// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using SalPDF.Assistant;

namespace SalPDF.Desktop;

/// <summary>
/// The operating system's protected store for the AI API key: Windows DPAPI (encrypted for this Windows user, in the
/// data folder), the macOS Keychain, or the Linux Secret Service (GNOME Keyring, KWallet) through libsecret. Without
/// one, the key is kept in memory for this session only, never written in plain text.
/// </summary>
internal static class SecretStores
{
    public const string Service = "SalPDF";

    public static ISecretStore Create(string? dataDirectory)
    {
        try
        {
            if (OperatingSystem.IsWindows() && dataDirectory is not null) return new DpapiSecretStore(Path.Combine(dataDirectory, "secrets"));
            if (OperatingSystem.IsMacOS()) return new KeychainSecretStore();
            if (OperatingSystem.IsLinux() && LibSecretStore.TryCreate() is { } linux) return linux;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
        }
        return new MemorySecretStore();
    }

    /// <summary>
    /// Windows: gives the copy in <paramref name="to"/> the keys saved in <paramref name="from"/> that it does not have. They
    /// stay encrypted; the same Windows user can read them in both places.
    /// </summary>
    public static void TakeOver(string from, string to)
    {
        var source = Path.Combine(from, "secrets");
        if (!Directory.Exists(source)) return;
        var target = Directory.CreateDirectory(Path.Combine(to, "secrets")).FullName;
        foreach (var file in Directory.EnumerateFiles(source, "*.dpapi"))
        {
            var copy = Path.Combine(target, Path.GetFileName(file));
            if (!File.Exists(copy)) File.Copy(file, copy);
        }
    }
}

/// <summary>Windows: CryptProtectData for the current user (only this Windows account on this computer can decrypt it).</summary>
[SupportedOSPlatform("windows")]
internal sealed partial class DpapiSecretStore(string directory) : ISecretStore
{
    // Ties the blobs to SalPDF: another program running as the same user must know it to decrypt them.
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("SalPDF.Assistant.ApiKey.v1");

    public bool IsPersistent => true;

    private string PathOf(string name) => Path.Combine(directory, name + ".dpapi");

    public string? Read(string name)
    {
        var path = PathOf(name);
        if (!File.Exists(path)) return null;
        try
        {
            return Encoding.UTF8.GetString(Transform(File.ReadAllBytes(path), protect: false));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecretStoreException)
        {
            return null; // another user's or another computer's blob: as if no key were saved
        }
    }

    public void Write(string name, string secret)
    {
        ArgumentNullException.ThrowIfNull(secret);
        try
        {
            Directory.CreateDirectory(directory);
            var path = PathOf(name);
            var temporary = path + ".tmp";
            File.WriteAllBytes(temporary, Transform(Encoding.UTF8.GetBytes(secret), protect: true));
            File.Move(temporary, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new SecretStoreException(ex.Message, ex);
        }
    }

    public void Delete(string name)
    {
        try
        {
            File.Delete(PathOf(name));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new SecretStoreException(ex.Message, ex);
        }
    }

    private static byte[] Transform(byte[] data, bool protect)
    {
        var input = GCHandle.Alloc(data, GCHandleType.Pinned);
        var entropy = GCHandle.Alloc(Entropy, GCHandleType.Pinned);
        try
        {
            var inBlob = new DataBlob { Size = data.Length, Data = input.AddrOfPinnedObject() };
            var entropyBlob = new DataBlob { Size = Entropy.Length, Data = entropy.AddrOfPinnedObject() };
            var ok = protect
                ? CryptProtectData(ref inBlob, "SalPDF", ref entropyBlob, IntPtr.Zero, IntPtr.Zero, UiForbidden, out var output)
                : CryptUnprotectData(ref inBlob, IntPtr.Zero, ref entropyBlob, IntPtr.Zero, IntPtr.Zero, UiForbidden, out output);
            if (!ok) throw new SecretStoreException($"DPAPI error {Marshal.GetLastPInvokeError()}.");
            try
            {
                var result = new byte[output.Size];
                Marshal.Copy(output.Data, result, 0, output.Size);
                return result;
            }
            finally
            {
                LocalFree(output.Data);
            }
        }
        finally
        {
            input.Free();
            entropy.Free();
        }
    }

    private const int UiForbidden = 0x1;

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public int Size;
        public IntPtr Data;
    }

    [LibraryImport("crypt32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CryptProtectData(ref DataBlob dataIn, string description, ref DataBlob entropy, IntPtr reserved,
        IntPtr prompt, int flags, out DataBlob dataOut);

    [LibraryImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CryptUnprotectData(ref DataBlob dataIn, IntPtr description, ref DataBlob entropy, IntPtr reserved,
        IntPtr prompt, int flags, out DataBlob dataOut);

    [LibraryImport("kernel32.dll")]
    private static partial IntPtr LocalFree(IntPtr memory);
}

/// <summary>macOS: a generic password item in the user's login Keychain (service "SalPDF").</summary>
[SupportedOSPlatform("macos")]
internal sealed partial class KeychainSecretStore : ISecretStore
{
    private const string Security = "/System/Library/Frameworks/Security.framework/Security";
    private const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    private const int ItemNotFound = -25300;

    private static readonly byte[] ServiceName = Encoding.UTF8.GetBytes(SecretStores.Service);

    public bool IsPersistent => true;

    public string? Read(string name)
    {
        var account = Encoding.UTF8.GetBytes(name);
        var status = SecKeychainFindGenericPassword(IntPtr.Zero, (uint)ServiceName.Length, ServiceName, (uint)account.Length, account,
            out var length, out var data, out var item);
        if (status != 0) return null;
        try
        {
            var bytes = new byte[length];
            Marshal.Copy(data, bytes, 0, (int)length);
            return Encoding.UTF8.GetString(bytes);
        }
        finally
        {
            _ = SecKeychainItemFreeContent(IntPtr.Zero, data);
            if (item != IntPtr.Zero) CFRelease(item);
        }
    }

    public void Write(string name, string secret)
    {
        ArgumentNullException.ThrowIfNull(secret);
        var account = Encoding.UTF8.GetBytes(name);
        var password = Encoding.UTF8.GetBytes(secret);
        var status = SecKeychainFindGenericPassword(IntPtr.Zero, (uint)ServiceName.Length, ServiceName, (uint)account.Length, account,
            out _, out var data, out var item);
        if (status == 0)
        {
            _ = SecKeychainItemFreeContent(IntPtr.Zero, data);
            try
            {
                status = SecKeychainItemModifyAttributesAndData(item, IntPtr.Zero, (uint)password.Length, password);
            }
            finally
            {
                CFRelease(item);
            }
        }
        else
        {
            status = SecKeychainAddGenericPassword(IntPtr.Zero, (uint)ServiceName.Length, ServiceName, (uint)account.Length, account,
                (uint)password.Length, password, IntPtr.Zero);
        }
        if (status != 0) throw new SecretStoreException($"Keychain error {status}.");
    }

    public void Delete(string name)
    {
        var account = Encoding.UTF8.GetBytes(name);
        var status = SecKeychainFindGenericPassword(IntPtr.Zero, (uint)ServiceName.Length, ServiceName, (uint)account.Length, account,
            out _, out var data, out var item);
        if (status == ItemNotFound) return;
        if (status != 0) throw new SecretStoreException($"Keychain error {status}.");
        _ = SecKeychainItemFreeContent(IntPtr.Zero, data);
        try
        {
            status = SecKeychainItemDelete(item);
        }
        finally
        {
            CFRelease(item);
        }
        if (status != 0) throw new SecretStoreException($"Keychain error {status}.");
    }

    [LibraryImport(Security)]
    private static partial int SecKeychainFindGenericPassword(IntPtr keychain, uint serviceLength, byte[] service, uint accountLength,
        byte[] account, out uint passwordLength, out IntPtr passwordData, out IntPtr item);

    [LibraryImport(Security)]
    private static partial int SecKeychainAddGenericPassword(IntPtr keychain, uint serviceLength, byte[] service, uint accountLength,
        byte[] account, uint passwordLength, byte[] passwordData, IntPtr item);

    [LibraryImport(Security)]
    private static partial int SecKeychainItemModifyAttributesAndData(IntPtr item, IntPtr attributes, uint length, byte[] data);

    [LibraryImport(Security)]
    private static partial int SecKeychainItemDelete(IntPtr item);

    [LibraryImport(Security)]
    private static partial int SecKeychainItemFreeContent(IntPtr attributes, IntPtr data);

    [LibraryImport(CoreFoundation)]
    private static partial void CFRelease(IntPtr item);
}

/// <summary>
/// Linux: the Secret Service (GNOME Keyring, KWallet, KeePassXC) through libsecret's non-variadic calls, with a
/// schema "org.salpdf.Secret" and the attribute "name". A desktop without a Secret Service refuses the write; the key
/// is then kept for the session only.
/// </summary>
[SupportedOSPlatform("linux")]
internal sealed unsafe partial class LibSecretStore : ISecretStore, IDisposable
{
    private const string Secret = "libsecret-1.so.0";
    private const string GLib = "libglib-2.0.so.0";

    private readonly IntPtr _schema;
    private readonly IntPtr _schemaName;
    private readonly IntPtr _attributeName;
    private readonly IntPtr _hash;
    private readonly IntPtr _equal;

    private LibSecretStore(IntPtr glib)
    {
        _hash = NativeLibrary.GetExport(glib, "g_str_hash");
        _equal = NativeLibrary.GetExport(glib, "g_str_equal");
        _schemaName = Marshal.StringToCoTaskMemUTF8("org.salpdf.Secret");
        _attributeName = Marshal.StringToCoTaskMemUTF8("name");
        // SecretSchema: name, flags, SecretSchemaAttribute[32] {name, type}, reserved int, 7 reserved pointers.
        _schema = Marshal.AllocHGlobal(SchemaSize);
        new Span<byte>((void*)_schema, SchemaSize).Clear();
        Marshal.WriteIntPtr(_schema, 0, _schemaName);
        Marshal.WriteInt32(_schema, IntPtr.Size, 0); // SECRET_SCHEMA_NONE
        Marshal.WriteIntPtr(_schema, AttributesOffset, _attributeName);
        Marshal.WriteInt32(_schema, AttributesOffset + IntPtr.Size, 0); // SECRET_SCHEMA_ATTRIBUTE_STRING
    }

    private static int AttributesOffset => IntPtr.Size * 2;

    private static int SchemaSize => AttributesOffset + 32 * IntPtr.Size * 2 + IntPtr.Size + 7 * IntPtr.Size;

    public static LibSecretStore? TryCreate()
    {
        if (!NativeLibrary.TryLoad(Secret, out _) || !NativeLibrary.TryLoad(GLib, out var glib)) return null;
        return new LibSecretStore(glib);
    }

    public bool IsPersistent => true;

    public string? Read(string name)
    {
        var attributes = Attributes(name, out var value);
        IntPtr error = IntPtr.Zero;
        try
        {
            var result = secret_password_lookupv_sync(_schema, attributes, IntPtr.Zero, ref error);
            if (error != IntPtr.Zero || result == IntPtr.Zero) return null;
            try
            {
                return Marshal.PtrToStringUTF8(result);
            }
            finally
            {
                secret_password_free(result);
            }
        }
        finally
        {
            Release(attributes, value, error);
        }
    }

    public void Write(string name, string secret)
    {
        ArgumentNullException.ThrowIfNull(secret);
        var attributes = Attributes(name, out var value);
        var label = Marshal.StringToCoTaskMemUTF8("SalPDF " + name);
        var password = Marshal.StringToCoTaskMemUTF8(secret);
        IntPtr error = IntPtr.Zero;
        try
        {
            var ok = secret_password_storev_sync(_schema, attributes, IntPtr.Zero, label, password, IntPtr.Zero, ref error);
            if (!ok || error != IntPtr.Zero) throw new SecretStoreException("Secret Service: " + Message(error));
        }
        finally
        {
            // Clear the password copy before freeing it.
            new Span<byte>((void*)password, Encoding.UTF8.GetByteCount(secret)).Clear();
            Marshal.FreeCoTaskMem(password);
            Marshal.FreeCoTaskMem(label);
            Release(attributes, value, error);
        }
    }

    public void Delete(string name)
    {
        var attributes = Attributes(name, out var value);
        IntPtr error = IntPtr.Zero;
        try
        {
            secret_password_clearv_sync(_schema, attributes, IntPtr.Zero, ref error);
            if (error != IntPtr.Zero) throw new SecretStoreException("Secret Service: " + Message(error));
        }
        finally
        {
            Release(attributes, value, error);
        }
    }

    private IntPtr Attributes(string name, out IntPtr value)
    {
        var table = g_hash_table_new(_hash, _equal);
        value = Marshal.StringToCoTaskMemUTF8(name);
        g_hash_table_insert(table, _attributeName, value);
        return table;
    }

    private static void Release(IntPtr table, IntPtr value, IntPtr error)
    {
        g_hash_table_unref(table);
        Marshal.FreeCoTaskMem(value);
        if (error != IntPtr.Zero) g_error_free(error);
    }

    // GError: GQuark domain, gint code, gchar *message.
    private static string Message(IntPtr error) => error == IntPtr.Zero ? "refused" : Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(error, 8)) ?? "refused";

    public void Dispose()
    {
        Marshal.FreeHGlobal(_schema);
        Marshal.FreeCoTaskMem(_schemaName);
        Marshal.FreeCoTaskMem(_attributeName);
    }

    [LibraryImport(Secret)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool secret_password_storev_sync(IntPtr schema, IntPtr attributes, IntPtr collection, IntPtr label,
        IntPtr password, IntPtr cancellable, ref IntPtr error);

    [LibraryImport(Secret)]
    private static partial IntPtr secret_password_lookupv_sync(IntPtr schema, IntPtr attributes, IntPtr cancellable, ref IntPtr error);

    [LibraryImport(Secret)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool secret_password_clearv_sync(IntPtr schema, IntPtr attributes, IntPtr cancellable, ref IntPtr error);

    [LibraryImport(Secret)]
    private static partial void secret_password_free(IntPtr password);

    [LibraryImport(GLib)]
    private static partial IntPtr g_hash_table_new(IntPtr hash, IntPtr equal);

    [LibraryImport(GLib)]
    private static partial void g_hash_table_insert(IntPtr table, IntPtr key, IntPtr value);

    [LibraryImport(GLib)]
    private static partial void g_hash_table_unref(IntPtr table);

    [LibraryImport(GLib)]
    private static partial void g_error_free(IntPtr error);
}
