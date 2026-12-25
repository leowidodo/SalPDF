// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace SalPDF.Desktop.Tests;

/// <summary>
/// The menu Windows itself makes for a right click on files in Explorer ("Show more options" in Windows 11), from the
/// entries under one registry key only: extensions of other programs (virus scanners, cloud drives) would run inside the
/// test, and some never answer there.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class ShellMenu
{
    /// <param name="files">Files in one folder.</param>
    /// <param name="key">Has the entries in its <c>shell</c>, as the key of a file type.</param>
    /// <param name="top">The submenu.</param>
    /// <param name="invoke">The entry to click.</param>
    /// <summary>The entries of the submenu <paramref name="top"/> (empty: there is none); <paramref name="invoke"/> is then clicked.</summary>
    public static IReadOnlyList<string> Entries(IReadOnlyList<string> files, RegistryKey key, string top, string? invoke = null)
    {
        IReadOnlyList<string> entries = [];
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { entries = Read(files, key, top, invoke); }
#pragma warning disable CA1031 // Passed on to the test.
            catch (Exception ex) { failure = ex; }
#pragma warning restore CA1031
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        if (!thread.Join(TimeSpan.FromSeconds(30))) throw new TimeoutException("Windows did not answer when asked for the menu.");
        return failure is null ? entries : throw new InvalidOperationException("The menu could not be read.", failure);
    }

    private static List<string> Read(IReadOnlyList<string> files, RegistryKey key, string top, string? invoke)
    {
        var ids = new nint[files.Count];
        var children = new nint[files.Count]; // the names within the folder, each inside its id
        var keys = new[] { key.Handle.DangerousGetHandle() };
        var (childrenPinned, keysPinned) = (GCHandle.Alloc(children, GCHandleType.Pinned), GCHandle.Alloc(keys, GCHandleType.Pinned));
        var menu = CreatePopupMenu();
        nint folder = 0;
        try
        {
            var folderType = new Guid("000214e6-0000-0000-c000-000000000046"); // IShellFolder
            for (var i = 0; i < ids.Length; i++)
            {
                SHParseDisplayName(files[i], 0, out ids[i], 0, out _);
                if (folder != 0) Marshal.Release(folder);
                SHBindToParent(ids[i], ref folderType, out folder, out children[i]);
            }
            var definition = new MenuDefinition
            {
                Folder = folder, Count = (uint)ids.Length, Children = childrenPinned.AddrOfPinnedObject(),
                KeyCount = 1, Keys = keysPinned.AddrOfPinnedObject(),
            };
            var iid = typeof(IContextMenu).GUID;
            SHCreateDefaultContextMenu(ref definition, ref iid, out var bound);
            var context = (IContextMenu)bound;
            const int first = 1;
            Marshal.ThrowExceptionForHR(Math.Min(0, context.QueryContextMenu(menu, 0, first, 0x7fff, 0)));

            var entries = new List<string>();
            for (var i = 0; i < GetMenuItemCount(menu); i++)
            {
                if (TextOf(menu, i) != top || GetSubMenu(menu, i) is not (not 0 and var sub)) continue;
                (bound as IContextMenu2)?.HandleMenuMsg(0x117, sub, i); // WM_INITMENUPOPUP: Windows fills it only now
                for (var k = 0; k < GetMenuItemCount(sub); k++)
                {
                    var text = TextOf(sub, k);
                    if (text.Length == 0) continue; // a line
                    entries.Add(text);
                    if (text != invoke) continue;
                    var command = new InvokeInfo { Size = Marshal.SizeOf<InvokeInfo>(), Verb = (nint)(GetMenuItemID(sub, k) - first) };
                    context.InvokeCommand(ref command);
                }
            }
            return entries;
        }
        finally
        {
            DestroyMenu(menu);
            if (folder != 0) Marshal.Release(folder);
            childrenPinned.Free();
            keysPinned.Free();
            foreach (var id in ids) Marshal.FreeCoTaskMem(id);
        }
    }

    private static string TextOf(nint menu, int position)
    {
        var text = new char[300];
        var length = GetMenuStringW(menu, (uint)position, text, text.Length, 0x400);
        return new string(text, 0, length).Replace("&", "", StringComparison.Ordinal);
    }

#pragma warning disable SYSLIB1054, SYSLIB1096, CA5392 // Only for tests, which are never trimmed.
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    private static extern void SHParseDisplayName(string name, nint context, out nint id, uint asked, out uint attributes);

    [DllImport("shell32.dll", PreserveSig = false)]
    private static extern void SHBindToParent(nint id, ref Guid iid, out nint folder, out nint child);

    [DllImport("shell32.dll", PreserveSig = false)]
    private static extern void SHCreateDefaultContextMenu(ref MenuDefinition definition, ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object menu);

    [DllImport("user32.dll")]
    private static extern nint CreatePopupMenu();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyMenu(nint menu);

    [DllImport("user32.dll")]
    private static extern int GetMenuItemCount(nint menu);

    [DllImport("user32.dll")]
    private static extern uint GetMenuItemID(nint menu, int position);

    [DllImport("user32.dll")]
    private static extern nint GetSubMenu(nint menu, int position);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetMenuStringW(nint menu, uint item, [Out] char[] text, int size, uint flags);

    [ComImport, Guid("000214e4-0000-0000-c000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IContextMenu
    {
        [PreserveSig]
        int QueryContextMenu(nint menu, uint index, uint first, uint last, uint flags);

        void InvokeCommand(ref InvokeInfo info);
    }

    [ComImport, Guid("000214f4-0000-0000-c000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IContextMenu2
    {
        [PreserveSig]
        int QueryContextMenu(nint menu, uint index, uint first, uint last, uint flags);

        void InvokeCommand(ref InvokeInfo info);

        void GetCommandString(nint command, uint type, nint reserved, nint name, uint size);

        [PreserveSig]
        int HandleMenuMsg(uint message, nint wParam, nint lParam);
    }

    /// <summary>DEFCONTEXTMENU.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct MenuDefinition
    {
        public nint Window;
        public nint Callback;
        public nint FolderId;
        public nint Folder;
        public uint Count;
        public nint Children;
        public nint Associations;
        public uint KeyCount;
        public nint Keys;
    }

    /// <summary>CMINVOKECOMMANDINFO; <c>Show</c> 0: the started programs show no window.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct InvokeInfo
    {
        public int Size;
        public uint Mask;
        public nint Window;
        public nint Verb;
        public nint Parameters;
        public nint Directory;
        public int Show;
        public uint HotKey;
        public nint Icon;
    }
#pragma warning restore SYSLIB1054, SYSLIB1096, CA5392
}
