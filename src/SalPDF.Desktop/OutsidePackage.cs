// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace SalPDF.Desktop;

/// <summary>
/// Starts a program outside the package of the Microsoft Store copy. Inside, Windows gives it the package's private view of
/// the registry: an uninstaller would take its entries out of that view only, and Settings › Apps would go on showing them.
/// The program is started halted, asked whether it is outside, and only then let go.
/// </summary>
[SupportedOSPlatform("windows")]
internal static unsafe partial class OutsidePackage
{
    private const int NoPackage = 15700; // APPMODEL_ERROR_NO_PACKAGE
    private const uint Suspended = 0x4, NoWindow = 0x08000000, ExtendedStartupInfo = 0x00080000;
    private const nint DesktopAppPolicy = 0x20012; // PROC_THREAD_ATTRIBUTE_DESKTOP_APP_POLICY
    private const nint ParentProcess = 0x20000; // PROC_THREAD_ATTRIBUTE_PARENT_PROCESS
    private const uint CreateProcessAccess = 0x80; // PROCESS_CREATE_PROCESS

    /// <summary>
    /// The ways out, the documented one first: the breakaway policies of the desktop app runtime
    /// (PROCESS_CREATION_DESKTOP_APP_BREAKAWAY_*), then as a child of Explorer, which has no package.
    /// </summary>
    private static readonly uint[] Policies = [0x1, 0x4];

    /// <summary>Runs <paramref name="program"/> to its end and returns its exit code.</summary>
    /// <exception cref="InvalidOperationException">Windows kept it inside the package; it did not run.</exception>
    /// <exception cref="TimeoutException">It did not end in time; it goes on running.</exception>
    public static int Run(string program, string arguments, TimeSpan timeout, out string way)
    {
        foreach (var policy in Policies)
        {
            var value = policy;
            if (TryStart(program, arguments, DesktopAppPolicy, &value, sizeof(uint)) is { } process)
            {
                way = $"breakaway policy {policy}";
                return Wait(process, timeout);
            }
        }
        _ = GetWindowThreadProcessId(GetShellWindow(), out var shell);
        using (var explorer = shell == 0 ? new SafeProcessHandle() : OpenProcess(CreateProcessAccess, false, shell))
        {
            if (!explorer.IsInvalid)
            {
                var parent = explorer.DangerousGetHandle();
                if (TryStart(program, arguments, ParentProcess, &parent, sizeof(nint)) is { } process)
                {
                    way = "child of Explorer";
                    return Wait(process, timeout);
                }
            }
        }
        throw new InvalidOperationException("Windows does not start programs outside the package.");
    }

    private static int Wait(SafeProcessHandle process, TimeSpan timeout)
    {
        using (process)
        {
            if (WaitForSingleObject(process, (uint)timeout.TotalMilliseconds) != 0) throw new TimeoutException("The program did not end in time.");
            return GetExitCodeProcess(process, out var code) ? code : throw new Win32Exception();
        }
    }

    /// <summary>The running program, or <c>null</c> when it would have been inside the package.</summary>
    private static SafeProcessHandle? TryStart(string program, string arguments, nint attribute, void* value, nint size)
    {
        nint needed = 0;
        InitializeProcThreadAttributeList(0, 1, 0, ref needed);
        var list = (nint)NativeMemory.Alloc((nuint)needed);
        var initialized = false;
        try
        {
            initialized = InitializeProcThreadAttributeList(list, 1, 0, ref needed);
            if (!initialized || !UpdateProcThreadAttribute(list, 0, attribute, value, size, 0, 0)) return null;
            var startup = new StartupInfo { Size = sizeof(StartupInfo), Attributes = list };
            var command = $"\"{program}\" {arguments}\0".ToCharArray(); // Windows may write in it
            // Not in the folder being removed.
            var folder = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!CreateProcess(program, command, 0, 0, false, Suspended | NoWindow | ExtendedStartupInfo, 0, folder, &startup, out var started))
                throw new Win32Exception();
            var process = new SafeProcessHandle(started.Process, ownsHandle: true);
            using var thread = new SafeFileHandle(started.Thread, ownsHandle: true);
            uint length = 0;
            if (GetPackageFamilyName(process, ref length, 0) == NoPackage && ResumeThread(thread) != uint.MaxValue) return process;
            TerminateProcess(process, 1);
            process.Dispose();
            return null;
        }
        finally
        {
            if (initialized) DeleteProcThreadAttributeList(list);
            NativeMemory.Free((void*)list);
        }
    }

    /// <summary>STARTUPINFOEXW.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfo
    {
        public nint Size; // DWORD and its padding
        public nint Reserved, Desktop, Title;
        public int X, Y, Width, Height, Columns, Rows, Fill, Flags;
        public short Show, ReservedBytes;
        public nint Reserved2, Input, Output, Error;
        public nint Attributes;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public nint Process, Thread;
        public int ProcessId, ThreadId;
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool InitializeProcThreadAttributeList(nint list, int count, int flags, ref nint size);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool UpdateProcThreadAttribute(nint list, uint flags, nint attribute, void* value, nint size, nint previous, nint returned);

    [LibraryImport("kernel32.dll")]
    private static partial void DeleteProcThreadAttributeList(nint list);

    [LibraryImport("kernel32.dll", EntryPoint = "CreateProcessW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CreateProcess(string program, [In, Out] char[] command, nint processSecurity, nint threadSecurity,
        [MarshalAs(UnmanagedType.Bool)] bool inherit, uint flags, nint environment, string folder, StartupInfo* startup, out ProcessInformation started);

    [LibraryImport("kernel32.dll")]
    private static partial int GetPackageFamilyName(SafeProcessHandle process, ref uint length, nint name);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial uint ResumeThread(SafeFileHandle thread);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool TerminateProcess(SafeProcessHandle process, uint code);

    [LibraryImport("kernel32.dll")]
    private static partial uint WaitForSingleObject(SafeProcessHandle process, uint milliseconds);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetExitCodeProcess(SafeProcessHandle process, out int code);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial SafeProcessHandle OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint processId);

    [LibraryImport("user32.dll")]
    private static partial nint GetShellWindow();

    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(nint window, out uint processId);
}
