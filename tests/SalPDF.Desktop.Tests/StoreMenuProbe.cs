// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later
//
// Uses the menu of Explorer of the Microsoft Store package (native/explorer) as Explorer does. Compiled in two places: in
// these tests, with the DLL loaded directly, and by packaging/test-msix.ps1 in Windows PowerShell, with the menu of the
// installed package in its own process. That compiler knows C# 5 only, so nothing newer here.
#pragma warning disable
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace SalPDF.Desktop.Tests
{
    public sealed class StoreMenuEntry
    {
        public string Title;
        public bool LineAbove;
        public Guid Name;
    }

    public static class StoreMenuProbe
    {
        public const string Pdf = "6E0B1F0A-7C52-4F0E-9B0D-3D5A5B1C8E01";
        public const string Office = "6E0B1F0A-7C52-4F0E-9B0D-3D5A5B1C8E02";
        public const string Pictures = "6E0B1F0A-7C52-4F0E-9B0D-3D5A5B1C8E03";

        /// <summary>The entries of the menu <paramref name="clsid"/>; the one at <paramref name="invoke"/> (-1: none) is then clicked for
        /// <paramref name="files"/>. <paramref name="dll"/>: the file to load; null or empty (PowerShell makes that of $null): as registered in Windows.</summary>
        public static StoreMenuEntry[] Entries(string clsid, string dll, string[] files, int invoke)
        {
            IExplorerCommand menu = Create(new Guid(clsid), dll);
            string title;
            menu.GetTitle(null, out title);
            uint flags;
            menu.GetFlags(out flags);
            uint state;
            menu.GetState(null, false, out state);
            if (title != "SalPDF" || flags != 1 || state != 0) throw new InvalidOperationException("menu: " + title + ", flags " + flags + ", state " + state);
            string icon;
            menu.GetIcon(null, out icon);
            if (!icon.EndsWith("\\SalPDF.exe,0", StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("icon: " + icon);

            IEnumExplorerCommand list;
            menu.EnumSubCommands(out list);
            List<StoreMenuEntry> entries = new List<StoreMenuEntry>();
            IExplorerCommand[] one = new IExplorerCommand[1];
            uint fetched;
            while (list.Next(1, one, out fetched) == 0 && fetched == 1)
            {
                StoreMenuEntry entry = new StoreMenuEntry();
                one[0].GetTitle(null, out entry.Title);
                one[0].GetFlags(out flags);
                entry.LineAbove = flags == 0x20;
                one[0].GetCanonicalName(out entry.Name);
                if (entries.Count == invoke) one[0].Invoke(Items(files), IntPtr.Zero);
                entries.Add(entry);
            }
            return entries.ToArray();
        }

        private static IExplorerCommand Create(Guid clsid, string dll)
        {
            if (string.IsNullOrEmpty(dll)) return (IExplorerCommand)Activator.CreateInstance(Type.GetTypeFromCLSID(clsid, true));
            IntPtr module = LoadLibraryW(dll);
            if (module == IntPtr.Zero) throw new InvalidOperationException("cannot load " + dll + ": " + Marshal.GetLastWin32Error());
            GetClassObject get = (GetClassObject)Marshal.GetDelegateForFunctionPointer(GetProcAddress(module, "DllGetClassObject"), typeof(GetClassObject));
            Guid factoryId = typeof(IClassFactory).GUID, commandId = typeof(IExplorerCommand).GUID;
            object factory, command;
            Marshal.ThrowExceptionForHR(get(ref clsid, ref factoryId, out factory));
            ((IClassFactory)factory).CreateInstance(null, ref commandId, out command);
            return (IExplorerCommand)command;
        }

        private static object Items(string[] files)
        {
            IntPtr[] lists = new IntPtr[files.Length];
            for (int i = 0; i < files.Length; i++) lists[i] = ILCreateFromPathW(files[i]);
            object items;
            Marshal.ThrowExceptionForHR(SHCreateShellItemArrayFromIDLists((uint)lists.Length, lists, out items));
            foreach (IntPtr list in lists) ILFree(list);
            return items;
        }

        private delegate int GetClassObject(ref Guid clsid, ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object factory);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
        private static extern IntPtr LoadLibraryW(string path);

        [DllImport("kernel32.dll", CharSet = CharSet.Ansi, ExactSpelling = true)]
        private static extern IntPtr GetProcAddress(IntPtr module, string name);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern IntPtr ILCreateFromPathW(string path);

        [DllImport("shell32.dll", ExactSpelling = true)]
        private static extern void ILFree(IntPtr list);

        [DllImport("shell32.dll", ExactSpelling = true)]
        private static extern int SHCreateShellItemArrayFromIDLists(uint count, [MarshalAs(UnmanagedType.LPArray)] IntPtr[] lists,
            [MarshalAs(UnmanagedType.IUnknown)] out object items);

        [ComImport, Guid("00000001-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IClassFactory
        {
            void CreateInstance([MarshalAs(UnmanagedType.IUnknown)] object outer, ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object created);
            void LockServer(bool locked);
        }

        [ComImport, Guid("a08ce4d0-fa25-44ab-b57c-c7b1c323e0b9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IExplorerCommand
        {
            void GetTitle([MarshalAs(UnmanagedType.IUnknown)] object items, [MarshalAs(UnmanagedType.LPWStr)] out string name);
            void GetIcon([MarshalAs(UnmanagedType.IUnknown)] object items, [MarshalAs(UnmanagedType.LPWStr)] out string icon);
            void GetToolTip([MarshalAs(UnmanagedType.IUnknown)] object items, [MarshalAs(UnmanagedType.LPWStr)] out string tip);
            void GetCanonicalName(out Guid name);
            void GetState([MarshalAs(UnmanagedType.IUnknown)] object items, bool slow, out uint state);
            void Invoke([MarshalAs(UnmanagedType.IUnknown)] object items, IntPtr context);
            void GetFlags(out uint flags);
            void EnumSubCommands(out IEnumExplorerCommand commands);
        }

        [ComImport, Guid("a88826f8-186f-4987-aade-ea0cef8fbfe8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IEnumExplorerCommand
        {
            [PreserveSig] int Next(uint wanted, [Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] IExplorerCommand[] commands, out uint fetched);
            [PreserveSig] int Skip(uint count);
            void Reset();
            void Clone(out IEnumExplorerCommand copy);
        }
    }
}
