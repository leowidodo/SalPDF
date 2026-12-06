// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace SalPDF.Setup.Model;

/// <summary>
/// Finds the programs that keep a folder in use, so the old installation cannot be replaced ("Access is denied"):
/// <list type="bullet">
/// <item>programs with a file of the folder open or loaded, through the Windows Restart Manager (as Windows Installer does);</item>
/// <item>programs whose working directory is in the folder. Velopack starts SalPDF in its "current" folder, and a
/// program SalPDF opened (Word for a converted document, for example) inherits it. The Restart Manager does not see
/// those, so the working directory is read from each program's process parameters (read-only, own programs only).</item>
/// </list>
/// </summary>
[SupportedOSPlatform("windows")]
internal static partial class FolderUsers
{
    /// <summary>Process ids of the programs using <paramref name="folder"/>, without this process.</summary>
    public static HashSet<int> Find(string folder, CancellationToken cancellationToken)
    {
        var found = new HashSet<int>();
        if (!Directory.Exists(folder)) return found;
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        foreach (var id in WithOpenFiles(root, cancellationToken)) found.Add(id);
        foreach (var id in WithWorkingDirectoryIn(root, cancellationToken)) found.Add(id);
        found.Remove(Environment.ProcessId);
        return found;
    }

    /// <summary>True when <paramref name="path"/> is <paramref name="root"/> or inside it.</summary>
    internal static bool IsInside(string path, string root)
    {
        var trimmed = Path.TrimEndingDirectorySeparator(path);
        return trimmed.Equals(root, StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    // ------------------------------------------------------------------------------------------ Restart Manager

    private const int ErrorMoreData = 234;

    private static List<int> WithOpenFiles(string root, CancellationToken cancellationToken)
    {
        var result = new List<int>();
        string[] files;
        try
        {
            files = [.. Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Take(20_000)];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return result;
        }
        if (files.Length == 0) return result;
        var key = new char[33]; // CCH_RM_SESSION_KEY + 1
        if (RmStartSession(out var session, 0, key) != 0) return result;
        try
        {
            // In batches: one call with thousands of paths is slow and some systems refuse it.
            foreach (var batch in files.Chunk(500))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (RmRegisterResources(session, (uint)batch.Length, batch, 0, IntPtr.Zero, 0, null) != 0) return result;
            }
            uint count = 0;
            var infos = Array.Empty<RmProcessInfo>();
            for (var attempt = 0; attempt < 3; attempt++)
            {
                var status = RmGetList(session, out var needed, ref count, infos, out _);
                if (status == 0) break;
                if (status != ErrorMoreData) return result;
                infos = new RmProcessInfo[needed + 4];
                count = (uint)infos.Length;
            }
            for (var i = 0; i < count && i < infos.Length; i++) result.Add(infos[i].ProcessId);
        }
        finally
        {
            _ = RmEndSession(session);
        }
        return result;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private unsafe struct RmProcessInfo
    {
        public int ProcessId;
        public uint StartTimeLow;
        public uint StartTimeHigh;
        public fixed char AppName[256]; // CCH_RM_MAX_APP_NAME + 1
        public fixed char ServiceShortName[64]; // CCH_RM_MAX_SVC_NAME + 1
        public int ApplicationType;
        public uint AppStatus;
        public uint SessionId;
        public int Restartable;
    }

    [LibraryImport("rstrtmgr.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int RmStartSession(out uint session, uint flags, [Out] char[] sessionKey);

    [LibraryImport("rstrtmgr.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int RmRegisterResources(uint session, uint fileCount, string[] files, uint applicationCount,
        IntPtr applications, uint serviceCount, string[]? services);

    [LibraryImport("rstrtmgr.dll")]
    private static partial int RmGetList(uint session, out uint needed, ref uint count, [In, Out] RmProcessInfo[] infos, out uint rebootReasons);

    [LibraryImport("rstrtmgr.dll")]
    private static partial int RmEndSession(uint session);

    // --------------------------------------------------------------------------------------- working directories

    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint ProcessVmRead = 0x0010;
    private const int ProcessBasicInformation = 0;
    private const int ProcessWow64Information = 26;

    private static List<int> WithWorkingDirectoryIn(string root, CancellationToken cancellationToken)
    {
        var result = new List<int>();
        if (IntPtr.Size != 8) return result; // the wizard is 64-bit (win-x64, win-arm64)
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (process.Id is 0 or 4 || process.Id == Environment.ProcessId) continue;
                if (WorkingDirectory(process.Id) is { } directory && IsInside(directory, root)) result.Add(process.Id);
            }
        }
        return result;
    }

    /// <summary>The working directory of a process, or null when it cannot be read (another user, protected, gone).</summary>
    internal static string? WorkingDirectory(int processId)
    {
        var handle = OpenProcess(ProcessQueryLimitedInformation | ProcessVmRead, false, (uint)processId);
        if (handle == IntPtr.Zero) return null;
        try
        {
            // A 32-bit process on 64-bit Windows keeps its own 32-bit copy of the parameters.
            if (NtQueryInformationProcess(handle, ProcessWow64Information, out var peb32, IntPtr.Size, out _) == 0 && peb32 != IntPtr.Zero)
            {
                var parameters = ReadUInt32(handle, peb32 + 0x10); // PEB32.ProcessParameters
                if (parameters is not { } p32) return null;
                return ReadUnicodeString32(handle, new IntPtr((long)p32) + 0x24); // RTL_USER_PROCESS_PARAMETERS32.CurrentDirectory.DosPath
            }
            var basic = new IntPtr[6]; // PROCESS_BASIC_INFORMATION (64-bit): [1] = PebBaseAddress
            if (NtQueryInformationProcess(handle, ProcessBasicInformation, basic, basic.Length * IntPtr.Size, out _) != 0) return null;
            var parameters64 = ReadPointer(handle, basic[1] + 0x20); // PEB.ProcessParameters
            if (parameters64 is not { } p64 || p64 == IntPtr.Zero) return null;
            return ReadUnicodeString64(handle, p64 + 0x38); // RTL_USER_PROCESS_PARAMETERS.CurrentDirectory.DosPath
        }
        finally
        {
            _ = CloseHandle(handle);
        }
    }

    private static unsafe uint? ReadUInt32(IntPtr process, IntPtr address)
    {
        uint value;
        return ReadProcessMemory(process, address, &value, sizeof(uint), out var read) && read == sizeof(uint) ? value : null;
    }

    private static unsafe IntPtr? ReadPointer(IntPtr process, IntPtr address)
    {
        IntPtr value;
        return ReadProcessMemory(process, address, &value, (nuint)IntPtr.Size, out var read) && read == (nuint)IntPtr.Size ? value : null;
    }

    private static unsafe string? ReadUnicodeString64(IntPtr process, IntPtr address)
    {
        // UNICODE_STRING: USHORT Length, USHORT MaximumLength, (padding), PWSTR Buffer at +8.
        ushort length;
        if (!ReadProcessMemory(process, address, &length, sizeof(ushort), out _)) return null;
        var buffer = ReadPointer(process, address + 8);
        return buffer is { } b ? ReadChars(process, b, length) : null;
    }

    private static unsafe string? ReadUnicodeString32(IntPtr process, IntPtr address)
    {
        // UNICODE_STRING32: USHORT Length, USHORT MaximumLength, ULONG Buffer at +4.
        ushort length;
        if (!ReadProcessMemory(process, address, &length, sizeof(ushort), out _)) return null;
        var buffer = ReadUInt32(process, address + 4);
        return buffer is { } b ? ReadChars(process, new IntPtr((long)b), length) : null;
    }

    private static unsafe string? ReadChars(IntPtr process, IntPtr address, ushort bytes)
    {
        if (bytes == 0 || bytes > 32_767 * 2 || address == IntPtr.Zero) return null;
        var chars = new char[bytes / 2];
        fixed (char* target = chars)
        {
            if (!ReadProcessMemory(process, address, target, bytes, out var read) || read != bytes) return null;
        }
        return new string(chars);
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial IntPtr OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint processId);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(IntPtr handle);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool ReadProcessMemory(IntPtr process, IntPtr address, void* buffer, nuint size, out nuint read);

    [LibraryImport("ntdll.dll")]
    private static partial int NtQueryInformationProcess(IntPtr process, int informationClass, out IntPtr information, int length, out int returned);

    [LibraryImport("ntdll.dll")]
    private static partial int NtQueryInformationProcess(IntPtr process, int informationClass, [Out] IntPtr[] information, int length, out int returned);
}

/// <summary>Ends programs the user chose to force close.</summary>
[SupportedOSPlatform("windows")]
internal static class ProcessCloser
{
    /// <summary>Names of the programs that could not be ended (protected, another user's).</summary>
    public static async Task<List<string>> KillAsync(IEnumerable<BlockingApp> apps, CancellationToken cancellationToken)
    {
        var failed = new List<string>();
        foreach (var app in apps)
        {
            Process process;
            try
            {
                process = Process.GetProcessById(app.ProcessId);
            }
            catch (ArgumentException)
            {
                continue; // already closed
            }
            using (process)
            {
                try
                {
                    // The id may have been reused since the list was made: only the program shown is ended.
                    if (app.Started is { } started && process.StartTime != started) continue;
                    process.Kill();
                    using var wait = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    wait.CancelAfter(TimeSpan.FromSeconds(10));
                    await process.WaitForExitAsync(wait.Token).ConfigureAwait(false);
                }
                catch (InvalidOperationException)
                {
                    // it exited meanwhile
                }
                catch (Win32Exception)
                {
                    failed.Add(app.Name);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    failed.Add(app.Name);
                }
            }
        }
        return failed;
    }
}
