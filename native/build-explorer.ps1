# Copyright (C) 2026 SalSoftware
# SPDX-License-Identifier: AGPL-3.0-or-later
#
# Builds the menu of Explorer for the Microsoft Store package (native/explorer) into one DLL; packaging/msix.sh runs it.
#
#   powershell -File native/build-explorer.ps1 [-Arch x64|arm64]
#
# Output: native/build/explorer-<arch>/SalPDF.Explorer.dll. Needs Visual Studio (or Build Tools) with the C++ workload for
# the architecture and the Windows SDK. The paths are put together here instead of by vcvarsall.bat, which does not find
# the SDK where the organisation blocks reg.exe. Static CRT, like the engine. Windows PowerShell 5.1 compatible.
param([ValidateSet('x64', 'arm64')][string]$Arch = 'x64')
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$programs = ${env:ProgramFiles(x86)}
$tools = $null
foreach ($studio in @(& "$programs\Microsoft Visual Studio\Installer\vswhere.exe" -products '*' -sort -property installationPath)) {
    $tools = Get-ChildItem "$studio\VC\Tools\MSVC" -Directory -ErrorAction SilentlyContinue |
        Where-Object { Test-Path "$($_.FullName)\lib\$Arch\libcmt.lib" } | Sort-Object { [version]$_.Name } | Select-Object -Last 1
    if ($tools) { break }
}
if (-not $tools) { throw "Visual Studio with the C++ workload for $Arch not found" }
$kits = "$programs\Windows Kits\10"
$sdk = Get-ChildItem "$kits\Include\10.*" -Directory | Where-Object { Test-Path "$kits\Lib\$($_.Name)\um\$Arch\shell32.lib" } |
    Sort-Object { [version]$_.Name } | Select-Object -Last 1
if (-not $sdk) { throw "Windows SDK for $Arch not found" }
$hostArch = if ($env:PROCESSOR_ARCHITECTURE -eq 'ARM64' -and (Test-Path "$($tools.FullName)\bin\Hostarm64\$Arch\cl.exe")) { 'arm64' } else { 'x64' }
$cl = "$($tools.FullName)\bin\Host$hostArch\$Arch\cl.exe"

$out = Join-Path $PSScriptRoot "build\explorer-$Arch"
New-Item -ItemType Directory -Force $out | Out-Null
$env:INCLUDE = "$($tools.FullName)\include;$($sdk.FullName)\ucrt;$($sdk.FullName)\um;$($sdk.FullName)\shared"
$env:LIB = "$($tools.FullName)\lib\$Arch;$kits\Lib\$($sdk.Name)\ucrt\$Arch;$kits\Lib\$($sdk.Name)\um\$Arch"
$arguments = @('/nologo', '/LD', '/O2', '/MT', '/W4', '/WX', '/guard:cf', '/GS', "$PSScriptRoot\explorer\salpdf_explorer.c",
    "/Fo$out\salpdf_explorer.obj", "/Fe$out\SalPDF.Explorer.dll", '/link', '/guard:cf', '/DYNAMICBASE', '/OPT:REF', '/OPT:ICF', '/INCREMENTAL:NO')
if ($Arch -eq 'x64') { $arguments += '/CETCOMPAT' }
& $cl @arguments
if ($LASTEXITCODE -ne 0) { throw "cl failed with exit code $LASTEXITCODE" }
Get-Item "$out\SalPDF.Explorer.dll" | ForEach-Object { "$($_.FullName): $($_.Length) bytes ($Arch, MSVC $($tools.Name), SDK $($sdk.Name))" }
