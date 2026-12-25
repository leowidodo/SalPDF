// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later
//
// The "SalPDF" menu on a right click in Explorer for the copy from the Microsoft Store (packaging/msix). Explorer takes
// the menu of a packaged application only from an IExplorerCommand object; Windows 11 shows it in the short menu too. It runs in a
// process of its own (dllhost, "SurrogateServer" in the manifest), never inside Explorer, and only starts
// "SalPDF.exe quick <action> <files>" beside this DLL: everything else is in SalPDF (QuickRequest, QuickTasksViewModel).
//
// One class for each kind of file, so the manifest alone says which file types have which menu. The installer's copy has
// the same menu from the registry (ExplorerMenu.cs), with the same entries in the same order: StoreMenuTests compares them.
//
//   powershell -File native/build-explorer.ps1 [-Arch x64|arm64]
#define COBJMACROS
#define CINTERFACE
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <appmodel.h>
#include <shlobj.h>
#include <shlwapi.h>
#include <shobjidl.h>
#include <strsafe.h>

#pragma comment(lib, "ole32.lib")
#pragma comment(lib, "shell32.lib")
#pragma comment(lib, "shlwapi.lib")
#pragma comment(lib, "user32.lib")
#pragma comment(linker, "/export:DllGetClassObject,PRIVATE")
#pragma comment(linker, "/export:DllCanUnloadNow,PRIVATE")

typedef struct {
    const wchar_t *action; // as in QuickRequest
    const wchar_t *key;    // of its text in the menu file SalPDF writes
    const wchar_t *text;   // before SalPDF was started for the first time
    BOOL line_above;
} Entry;

static const Entry PDF_ENTRIES[] = {
    { L"combine", L"MenuCombine", L"Combine\x2026", FALSE },
    { L"split", L"MenuSplit", L"Split\x2026", FALSE },
    { L"to-word", L"MenuToWord", L"Convert to Word", TRUE },
    { L"to-excel", L"MenuToExcel", L"Convert to Excel", FALSE },
    { L"to-powerpoint", L"MenuToPowerPoint", L"Convert to PowerPoint", FALSE },
    { L"compress", L"MenuCompress", L"Compress", TRUE },
};
static const Entry OFFICE_ENTRIES[] = { { L"to-pdf", L"MenuToPdf", L"Convert to PDF", FALSE } };
static const Entry PICTURE_ENTRIES[] = {
    { L"to-pdf", L"MenuToPdf", L"Convert to PDF", FALSE },
    { L"combine", L"MenuCombineToPdf", L"Combine into one PDF\x2026", FALSE },
};

typedef struct {
    CLSID id;
    const Entry *entries;
    int count;
} Kind;

static const Kind KINDS[] = {
    // {6E0B1F0A-7C52-4F0E-9B0D-3D5A5B1C8E01} PDF, …02 Office, …03 pictures
    { { 0x6E0B1F0A, 0x7C52, 0x4F0E, { 0x9B, 0x0D, 0x3D, 0x5A, 0x5B, 0x1C, 0x8E, 0x01 } }, PDF_ENTRIES, ARRAYSIZE(PDF_ENTRIES) },
    { { 0x6E0B1F0A, 0x7C52, 0x4F0E, { 0x9B, 0x0D, 0x3D, 0x5A, 0x5B, 0x1C, 0x8E, 0x02 } }, OFFICE_ENTRIES, ARRAYSIZE(OFFICE_ENTRIES) },
    { { 0x6E0B1F0A, 0x7C52, 0x4F0E, { 0x9B, 0x0D, 0x3D, 0x5A, 0x5B, 0x1C, 0x8E, 0x03 } }, PICTURE_ENTRIES, ARRAYSIZE(PICTURE_ENTRIES) },
};

static HMODULE g_module;
static volatile LONG g_objects;

// ------------------------------------------------------------------------------------------------ texts, program

// "MenuCombine=Gabungkan…", one entry a line, UTF-8: SalPDF writes it in the language chosen there (StoreMenuTexts.cs).
static BOOL saved_text(const wchar_t *key, wchar_t *text, size_t length) {
    wchar_t family[PACKAGE_FAMILY_NAME_MAX_LENGTH + 1], folder[MAX_PATH], path[MAX_PATH * 2];
    UINT32 family_length = ARRAYSIZE(family);
    if (GetCurrentPackageFamilyName(&family_length, family) != ERROR_SUCCESS) return FALSE;
    if (FAILED(SHGetFolderPathW(NULL, CSIDL_LOCAL_APPDATA, NULL, SHGFP_TYPE_CURRENT, folder))) return FALSE;
    if (FAILED(StringCchPrintfW(path, ARRAYSIZE(path), L"%s\\Packages\\%s\\LocalState\\explorer-menu.txt", folder, family))) return FALSE;
    HANDLE file = CreateFileW(path, GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, NULL, OPEN_EXISTING, 0, NULL);
    if (file == INVALID_HANDLE_VALUE) return FALSE;
    static const DWORD LARGEST = 8192;
    BOOL found = FALSE;
    DWORD read = 0;
    char *bytes = HeapAlloc(GetProcessHeap(), 0, LARGEST);
    wchar_t *all = HeapAlloc(GetProcessHeap(), 0, (LARGEST + 1) * sizeof(wchar_t));
    if (bytes && all && ReadFile(file, bytes, LARGEST, &read, NULL) && read > 0) {
        int count = MultiByteToWideChar(CP_UTF8, 0, bytes, (int)read, all, (int)LARGEST);
        all[count] = 0;
        size_t key_length = wcslen(key);
        for (wchar_t *line = all; line && *line && !found;) {
            wchar_t *end = wcschr(line, L'\n');
            if (end) *end = 0;
            if (wcsncmp(line, key, key_length) == 0 && line[key_length] == L'=' && line[key_length + 1])
                found = SUCCEEDED(StringCchCopyW(text, length, line + key_length + 1));
            line = end ? end + 1 : NULL;
        }
    }
    if (bytes) HeapFree(GetProcessHeap(), 0, bytes);
    if (all) HeapFree(GetProcessHeap(), 0, all);
    CloseHandle(file);
    return found;
}

static BOOL program_path(wchar_t *path, DWORD length) {
    DWORD copied = GetModuleFileNameW(g_module, path, length);
    if (copied == 0 || copied >= length) return FALSE;
    wchar_t *name = wcsrchr(path, L'\\');
    if (!name) return FALSE;
    return SUCCEEDED(StringCchCopyW(name + 1, length - (name + 1 - path), L"SalPDF.exe"));
}

// Windows allows 32767 characters in a command line: more files go in further starts, which SalPDF joins again
// (QuickRequest). A path from Explorer has no quotation mark in it and is a file, so it does not end in a backslash.
#define COMMAND_LENGTH 30000

static HRESULT start(const wchar_t *program, wchar_t *command) {
    STARTUPINFOW startup = { sizeof(startup) };
    PROCESS_INFORMATION process;
    if (!CreateProcessW(program, command, NULL, NULL, FALSE, 0, NULL, NULL, &startup, &process)) return HRESULT_FROM_WIN32(GetLastError());
    AllowSetForegroundWindow(process.dwProcessId);
    CloseHandle(process.hThread);
    CloseHandle(process.hProcess);
    return S_OK;
}

static HRESULT run(const wchar_t *action, IShellItemArray *items) {
    wchar_t program[MAX_PATH * 2];
    DWORD count = 0;
    if (!items) return E_INVALIDARG;
    if (!program_path(program, ARRAYSIZE(program))) return E_FAIL;
    HRESULT result = IShellItemArray_GetCount(items, &count);
    if (FAILED(result)) return result;
    wchar_t *command = HeapAlloc(GetProcessHeap(), 0, (COMMAND_LENGTH + 1) * sizeof(wchar_t));
    if (!command) return E_OUTOFMEMORY;
    size_t empty = 0, used = 0;
    result = StringCchPrintfW(command, COMMAND_LENGTH, L"\"%s\" quick %s", program, action);
    if (SUCCEEDED(result)) result = StringCchLengthW(command, COMMAND_LENGTH, &empty);
    used = empty;
    for (DWORD i = 0; i < count && SUCCEEDED(result); i++) {
        IShellItem *item = NULL;
        wchar_t *path = NULL;
        // What has no path (a file still inside a ZIP folder) is left out.
        if (SUCCEEDED(IShellItemArray_GetItemAt(items, i, &item))) {
            if (SUCCEEDED(IShellItem_GetDisplayName(item, SIGDN_FILESYSPATH, &path)) && path) {
                size_t length = wcslen(path);
                if (used > empty && used + length + 4 > COMMAND_LENGTH) {
                    result = start(program, command);
                    command[empty] = 0; // CreateProcessW gives it back as it was
                    used = empty;
                }
                if (used + length + 4 <= COMMAND_LENGTH) {
                    StringCchPrintfW(command + used, COMMAND_LENGTH - used, L" \"%s\"", path);
                    used += length + 3;
                }
                CoTaskMemFree(path);
            }
            IShellItem_Release(item);
        }
    }
    if (SUCCEEDED(result) && used > empty) result = start(program, command);
    HeapFree(GetProcessHeap(), 0, command);
    return result;
}

// ------------------------------------------------------------------------------------------------ the menu and its entries

typedef struct {
    IExplorerCommand base;
    volatile LONG references;
    const Kind *kind;
    int index; // of the entry; -1: "SalPDF" itself
} Command;

typedef struct {
    IEnumExplorerCommand base;
    volatile LONG references;
    const Kind *kind;
    int next;
} Entries;

static HRESULT new_command(const Kind *kind, int index, REFIID iid, void **object);
static HRESULT new_entries(const Kind *kind, int next, IEnumExplorerCommand **object);

static HRESULT STDMETHODCALLTYPE Command_QueryInterface(IExplorerCommand *self, REFIID iid, void **object) {
    if (!object) return E_POINTER;
    if (!IsEqualIID(iid, &IID_IUnknown) && !IsEqualIID(iid, &IID_IExplorerCommand)) {
        *object = NULL;
        return E_NOINTERFACE;
    }
    *object = self;
    IExplorerCommand_AddRef(self);
    return S_OK;
}

static ULONG STDMETHODCALLTYPE Command_AddRef(IExplorerCommand *self) { return InterlockedIncrement(&((Command *)self)->references); }

static ULONG STDMETHODCALLTYPE Command_Release(IExplorerCommand *self) {
    LONG left = InterlockedDecrement(&((Command *)self)->references);
    if (left == 0) {
        HeapFree(GetProcessHeap(), 0, self);
        InterlockedDecrement(&g_objects);
    }
    return left;
}

static HRESULT STDMETHODCALLTYPE Command_GetTitle(IExplorerCommand *self, IShellItemArray *items, LPWSTR *name) {
    const Command *command = (const Command *)self;
    wchar_t text[128];
    (void)items;
    if (!name) return E_POINTER;
    if (command->index < 0) return SHStrDupW(L"SalPDF", name);
    const Entry *entry = &command->kind->entries[command->index];
    return SHStrDupW(saved_text(entry->key, text, ARRAYSIZE(text)) ? text : entry->text, name);
}

static HRESULT STDMETHODCALLTYPE Command_GetIcon(IExplorerCommand *self, IShellItemArray *items, LPWSTR *icon) {
    wchar_t path[MAX_PATH * 2];
    (void)items;
    if (!icon) return E_POINTER;
    *icon = NULL;
    if (((const Command *)self)->index >= 0) return E_NOTIMPL;
    if (!program_path(path, ARRAYSIZE(path)) || FAILED(StringCchCatW(path, ARRAYSIZE(path), L",0"))) return E_FAIL;
    return SHStrDupW(path, icon);
}

static HRESULT STDMETHODCALLTYPE Command_GetToolTip(IExplorerCommand *self, IShellItemArray *items, LPWSTR *tip) {
    (void)self; (void)items;
    if (tip) *tip = NULL;
    return E_NOTIMPL;
}

static HRESULT STDMETHODCALLTYPE Command_GetCanonicalName(IExplorerCommand *self, GUID *name) {
    const Command *command = (const Command *)self;
    if (!name) return E_POINTER;
    *name = command->kind->id;
    name->Data1 += (unsigned long)(command->index + 1); // each entry its own
    return S_OK;
}

static HRESULT STDMETHODCALLTYPE Command_GetState(IExplorerCommand *self, IShellItemArray *items, BOOL slow, EXPCMDSTATE *state) {
    (void)self; (void)items; (void)slow;
    if (!state) return E_POINTER;
    *state = ECS_ENABLED;
    return S_OK;
}

static HRESULT STDMETHODCALLTYPE Command_Invoke(IExplorerCommand *self, IShellItemArray *items, IBindCtx *context) {
    const Command *command = (const Command *)self;
    (void)context;
    return command->index < 0 ? E_NOTIMPL : run(command->kind->entries[command->index].action, items);
}

static HRESULT STDMETHODCALLTYPE Command_GetFlags(IExplorerCommand *self, EXPCMDFLAGS *flags) {
    const Command *command = (const Command *)self;
    if (!flags) return E_POINTER;
    *flags = command->index < 0 ? ECF_HASSUBCOMMANDS : command->kind->entries[command->index].line_above ? ECF_SEPARATORBEFORE : ECF_DEFAULT;
    return S_OK;
}

static HRESULT STDMETHODCALLTYPE Command_EnumSubCommands(IExplorerCommand *self, IEnumExplorerCommand **entries) {
    const Command *command = (const Command *)self;
    if (!entries) return E_POINTER;
    *entries = NULL;
    return command->index < 0 ? new_entries(command->kind, 0, entries) : E_NOTIMPL;
}

static IExplorerCommandVtbl g_command = {
    Command_QueryInterface, Command_AddRef, Command_Release, Command_GetTitle, Command_GetIcon, Command_GetToolTip,
    Command_GetCanonicalName, Command_GetState, Command_Invoke, Command_GetFlags, Command_EnumSubCommands,
};

static HRESULT new_command(const Kind *kind, int index, REFIID iid, void **object) {
    Command *command = HeapAlloc(GetProcessHeap(), HEAP_ZERO_MEMORY, sizeof(*command));
    if (!command) return E_OUTOFMEMORY;
    InterlockedIncrement(&g_objects);
    command->base.lpVtbl = &g_command;
    command->references = 1;
    command->kind = kind;
    command->index = index;
    HRESULT result = IExplorerCommand_QueryInterface(&command->base, iid, object);
    IExplorerCommand_Release(&command->base);
    return result;
}

static HRESULT STDMETHODCALLTYPE Entries_QueryInterface(IEnumExplorerCommand *self, REFIID iid, void **object) {
    if (!object) return E_POINTER;
    if (!IsEqualIID(iid, &IID_IUnknown) && !IsEqualIID(iid, &IID_IEnumExplorerCommand)) {
        *object = NULL;
        return E_NOINTERFACE;
    }
    *object = self;
    IEnumExplorerCommand_AddRef(self);
    return S_OK;
}

static ULONG STDMETHODCALLTYPE Entries_AddRef(IEnumExplorerCommand *self) { return InterlockedIncrement(&((Entries *)self)->references); }

static ULONG STDMETHODCALLTYPE Entries_Release(IEnumExplorerCommand *self) {
    LONG left = InterlockedDecrement(&((Entries *)self)->references);
    if (left == 0) {
        HeapFree(GetProcessHeap(), 0, self);
        InterlockedDecrement(&g_objects);
    }
    return left;
}

static HRESULT STDMETHODCALLTYPE Entries_Next(IEnumExplorerCommand *self, ULONG wanted, IExplorerCommand **commands, ULONG *fetched) {
    Entries *entries = (Entries *)self;
    ULONG count = 0;
    HRESULT result = S_OK;
    if (!commands || (!fetched && wanted != 1)) return E_POINTER;
    for (ULONG i = 0; i < wanted; i++) commands[i] = NULL;
    while (count < wanted && entries->next < entries->kind->count && SUCCEEDED(result)) {
        result = new_command(entries->kind, entries->next, &IID_IExplorerCommand, (void **)&commands[count]);
        if (SUCCEEDED(result)) {
            count++;
            entries->next++;
        }
    }
    if (fetched) *fetched = count;
    return count == wanted ? S_OK : FAILED(result) ? result : S_FALSE;
}

static HRESULT STDMETHODCALLTYPE Entries_Skip(IEnumExplorerCommand *self, ULONG count) {
    Entries *entries = (Entries *)self;
    ULONG left = (ULONG)(entries->kind->count - entries->next);
    entries->next += (int)min(count, left);
    return count <= left ? S_OK : S_FALSE;
}

static HRESULT STDMETHODCALLTYPE Entries_Reset(IEnumExplorerCommand *self) {
    ((Entries *)self)->next = 0;
    return S_OK;
}

static HRESULT STDMETHODCALLTYPE Entries_Clone(IEnumExplorerCommand *self, IEnumExplorerCommand **copy) {
    if (!copy) return E_POINTER;
    *copy = NULL;
    return new_entries(((Entries *)self)->kind, ((Entries *)self)->next, copy);
}

static IEnumExplorerCommandVtbl g_entries = {
    Entries_QueryInterface, Entries_AddRef, Entries_Release, Entries_Next, Entries_Skip, Entries_Reset, Entries_Clone,
};

static HRESULT new_entries(const Kind *kind, int next, IEnumExplorerCommand **object) {
    Entries *entries = HeapAlloc(GetProcessHeap(), HEAP_ZERO_MEMORY, sizeof(*entries));
    if (!entries) return E_OUTOFMEMORY;
    InterlockedIncrement(&g_objects);
    entries->base.lpVtbl = &g_entries;
    entries->references = 1;
    entries->kind = kind;
    entries->next = next;
    *object = &entries->base;
    return S_OK;
}

// ------------------------------------------------------------------------------------------------ class factories (never freed)

typedef struct {
    IClassFactory base;
    const Kind *kind;
} Factory;

static HRESULT STDMETHODCALLTYPE Factory_QueryInterface(IClassFactory *self, REFIID iid, void **object) {
    if (!object) return E_POINTER;
    *object = IsEqualIID(iid, &IID_IUnknown) || IsEqualIID(iid, &IID_IClassFactory) ? self : NULL;
    return *object ? S_OK : E_NOINTERFACE;
}

static ULONG STDMETHODCALLTYPE Factory_AddRef(IClassFactory *self) { (void)self; return 2; }

static ULONG STDMETHODCALLTYPE Factory_Release(IClassFactory *self) { (void)self; return 1; }

static HRESULT STDMETHODCALLTYPE Factory_CreateInstance(IClassFactory *self, IUnknown *outer, REFIID iid, void **object) {
    if (!object) return E_POINTER;
    *object = NULL;
    return outer ? CLASS_E_NOAGGREGATION : new_command(((Factory *)self)->kind, -1, iid, object);
}

static HRESULT STDMETHODCALLTYPE Factory_LockServer(IClassFactory *self, BOOL lock) {
    (void)self;
    if (lock) InterlockedIncrement(&g_objects); else InterlockedDecrement(&g_objects);
    return S_OK;
}

static IClassFactoryVtbl g_factory = {
    Factory_QueryInterface, Factory_AddRef, Factory_Release, Factory_CreateInstance, Factory_LockServer,
};

static Factory g_factories[ARRAYSIZE(KINDS)] = {
    { { &g_factory }, &KINDS[0] }, { { &g_factory }, &KINDS[1] }, { { &g_factory }, &KINDS[2] },
};

STDAPI DllGetClassObject(REFCLSID clsid, REFIID iid, void **object) {
    if (!object) return E_POINTER;
    *object = NULL;
    for (int i = 0; i < ARRAYSIZE(KINDS); i++)
        if (IsEqualCLSID(clsid, &KINDS[i].id)) return IClassFactory_QueryInterface(&g_factories[i].base, iid, object);
    return CLASS_E_CLASSNOTAVAILABLE;
}

STDAPI DllCanUnloadNow(void) { return g_objects == 0 ? S_OK : S_FALSE; }

BOOL WINAPI DllMain(HINSTANCE module, DWORD reason, void *reserved) {
    (void)reserved;
    if (reason == DLL_PROCESS_ATTACH) {
        g_module = module;
        DisableThreadLibraryCalls(module);
    }
    return TRUE;
}
