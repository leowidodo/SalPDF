# Copyright (C) 2026 Leo R Widodo
# SPDX-License-Identifier: AGPL-3.0-or-later
#
# Builds MuPDF (AGPL-3.0, pinned tag) statically together with native/shim/salpdf_mupdf.c into ONE DLL per Windows RID
# (docs/adr/0001-pdf-engine.md). Counterpart of native/build-mupdf.sh; keep the font flags in sync.
#
#   powershell -File native/build-mupdf-windows.ps1 [-Arch x64|arm64]
#
# Output: native/build/<rid>/{salpdf_mupdf.dll, BUILDINFO.txt, SHA256SUMS}
# Env: MUPDF_TAG, SALPDF_BUILD_ROOT (where the MuPDF clone lives). Needs Visual Studio (or Build Tools) with the C++
# workload for the target architecture. Static CRT (/MT): the DLL needs no Visual C++ redistributable.
# Windows PowerShell 5.1 compatible.
param(
    [ValidateSet('x64', 'arm64')]
    [string]$Arch = $(if ($env:PROCESSOR_ARCHITECTURE -eq 'ARM64') { 'arm64' } else { 'x64' })
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$MupdfTag = if ($env:MUPDF_TAG) { $env:MUPDF_TAG } else { '1.28.7' }
$Here = $PSScriptRoot
$Root = if ($env:SALPDF_BUILD_ROOT) { $env:SALPDF_BUILD_ROOT } else { Join-Path $Here 'build\src' }
$Src = Join-Path $Root "mupdf-$MupdfTag"
$Rid = "win-$Arch"
$Platform = if ($Arch -eq 'arm64') { 'ARM64' } else { 'x64' }
$Out = Join-Path $Here "build\$Rid"
# Fallback fonts trimmed for size (gate 6); basic CJK stays. Keep in sync with build-mupdf.sh.
$FontFlags = @('TOFU_CJK_EXT', 'TOFU_EMOJI', 'TOFU_HISTORIC', 'TOFU_SIL')

function Invoke-Checked([string]$File, [string[]]$Arguments) {
    & $File @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$File failed with exit code $LASTEXITCODE" }
}

New-Item -ItemType Directory -Force -Path $Root, $Out | Out-Null
if (-not (Test-Path (Join-Path $Src '.git'))) {
    # LF line endings as upstream, so the patches below apply whatever core.autocrlf says.
    Invoke-Checked git @('-c', 'core.autocrlf=false', 'clone', '-q', '--depth', '1', '--branch', $MupdfTag, '--recurse-submodules',
        '--shallow-submodules', 'https://github.com/ArtifexSoftware/mupdf.git', $Src)
}
$Commit = (& git -C $Src rev-parse HEAD).Trim()
# Fixes to the pinned MuPDF (native\patches, each explains itself), applied once. Keep in sync with build-mupdf.sh.
$Patches = @(Get-ChildItem -Path (Join-Path $Here 'patches') -Filter '*.patch' -ErrorAction SilentlyContinue | Sort-Object Name)
foreach ($patch in $Patches) {
    # Already applied when it can be reversed. The check's message on stderr must not stop the script.
    $ErrorActionPreference = 'Continue'
    & git -C $Src apply --reverse --check $patch.FullName 2>$null
    $applied = $LASTEXITCODE -eq 0
    $ErrorActionPreference = 'Stop'
    if (-not $applied) { Invoke-Checked git @('-C', $Src, 'apply', $patch.FullName) }
}

# Visual Studio: newest install with C++ tools; map its major version to the platform toolset.
$VsWhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$VsPath = (& $VsWhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath |
    Select-Object -First 1)
if (-not $VsPath) {
    $VsPath = (& $VsWhere -latest -products '*' -property installationPath | Select-Object -First 1)
}
if (-not $VsPath) { throw 'Visual Studio with the C++ workload not found' }
$VsMajor = [int](((& $VsWhere -path $VsPath -property installationVersion) -split '\.')[0])
$Toolset = switch ($VsMajor) { 16 { 'v142' } 17 { 'v143' } 18 { 'v145' } default { throw "unknown Visual Studio $VsMajor" } }
$MsBuild = (& $VsWhere -path $VsPath -find 'MSBuild\**\Bin\MSBuild.exe' | Select-Object -First 1)
$VcVars = Join-Path $VsPath 'VC\Auxiliary\Build\vcvarsall.bat'
Write-Host "Visual Studio $VsMajor ($Toolset) at $VsPath"

# 1. MuPDF static libraries via the upstream solution. CL is read by cl.exe before the command line, _CL_ after it,
#    so the font defines are added and /MT overrides the projects' /MD.
$env:CL = (($FontFlags | ForEach-Object { "/D$_" }) + '/Gw') -join ' '
$env:_CL_ = '/MT'
try {
    Invoke-Checked $MsBuild @((Join-Path $Src 'platform\win32\mupdf.sln'), '/t:libmupdf', '/m', '/nologo', '/v:minimal',
        '/p:Configuration=Release', "/p:Platform=$Platform", "/p:PlatformToolset=$Toolset",
        '/p:WindowsTargetPlatformVersion=10.0')
}
finally {
    Remove-Item Env:CL, Env:_CL_ -ErrorAction SilentlyContinue
}
$LibDir = Join-Path $Src "platform\win32\$Platform\Release"
# libmupdf first; the rest only resolve what it still needs.
$Libs = @('libmupdf', 'libthirdparty', 'libresources', 'libpkcs7', 'libextract', 'libharfbuzz', 'libtesseract',
    'libleptonica', 'libmubarcode', 'libzxing') |
    ForEach-Object { Join-Path $LibDir "$_.lib" } | Where-Object { Test-Path $_ }
if (-not ($Libs -and (Split-Path -Leaf $Libs[0]) -eq 'libmupdf.lib')) { throw "libmupdf.lib not found in $LibDir" }

# 2. The shim plus the libraries into one DLL. Only salpdf_* is exported (SAL_API = __declspec(dllexport)).
# In the build folder, not %TEMP%: some organisations block running scripts from there, and Constrained Language
# mode (AppLocker/WDAC) refuses .NET method calls such as [IO.Path]::GetTempPath().
$Tmp = Join-Path $Root "salpdf-link-$PID"
New-Item -ItemType Directory -Force -Path $Tmp | Out-Null
$VcArch = if ($Arch -eq 'arm64') { 'arm64' } else { 'x64' }
$Shim = Join-Path $Here 'shim\salpdf_mupdf.c'
$LibArgs = ($Libs | ForEach-Object { "`"$_`"" }) -join ' '
$Cmd = Join-Path $Tmp 'link.cmd'
@"
@echo off
call "$VcVars" $VcArch >nul || exit /b 1
cl 2>&1 | findstr /c:"Version" > "$Tmp\compiler.txt"
cl /nologo /c /O2 /MT /Gy /Gw /GL /W3 /I"$Src\include" /Fo"$Tmp\salpdf_mupdf.obj" "$Shim" || exit /b 1
link /nologo /DLL /LTCG /OPT:REF /OPT:ICF /INCREMENTAL:NO /OUT:"$Tmp\salpdf_mupdf.dll" "$Tmp\salpdf_mupdf.obj" $LibArgs advapi32.lib user32.lib gdi32.lib shell32.lib ws2_32.lib || exit /b 1
"@ | Set-Content -Encoding ASCII -Path $Cmd
Invoke-Checked cmd.exe @('/d', '/c', $Cmd)

Get-ChildItem -Path $Out -File | Remove-Item -Force
Copy-Item (Join-Path $Tmp 'salpdf_mupdf.dll') $Out
$Compiler = (Get-Content (Join-Path $Tmp 'compiler.txt') -ErrorAction SilentlyContinue | Select-Object -First 1)
Remove-Item -Recurse -Force $Tmp

$ShimHash = (Get-FileHash -Algorithm SHA256 $Shim).Hash.ToLowerInvariant()
@(
    "rid: $Rid",
    "mupdf: $MupdfTag ($Commit)",
    "compiler: $Compiler (toolset $Toolset, static CRT)",
    "font flags: $(($FontFlags | ForEach-Object { "-D$_" }) -join ' ')",
    "patches: $(if ($Patches.Count) { ($Patches | ForEach-Object Name) -join ' ' } else { 'none' })",
    "shim sha256: $ShimHash"
) | Set-Content -Encoding UTF8 -Path (Join-Path $Out 'BUILDINFO.txt')
Get-ChildItem -Path $Out -File | Where-Object Name -ne 'SHA256SUMS' | ForEach-Object {
    "$((Get-FileHash -Algorithm SHA256 $_.FullName).Hash.ToLowerInvariant())  $($_.Name)"
} | Set-Content -Encoding ASCII -Path (Join-Path $Out 'SHA256SUMS')
Get-Content (Join-Path $Out 'BUILDINFO.txt')
Get-ChildItem $Out | Format-Table Name, Length
