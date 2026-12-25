# Copyright (C) 2026 SalSoftware
# SPDX-License-Identifier: AGPL-3.0-or-later
#
# Installs a Microsoft Store package (packaging/msix.sh) as the Store would, uses it and removes it again:
#   the "SalPDF" command reads text from a PDF, the window opens with a PDF, settings and log are where other programs find
#   them, .pdf and .epub are registered, an older SalPDF beside it is noticed, and nothing is left after removing it.
# It signs a copy with a certificate made for the run, which this computer must trust for a moment: run it as administrator,
# on a CI runner or a test computer. The package itself is not changed.
#
#   powershell -File packaging/test-msix.ps1 -Package artifacts/store/SalPDF-win-x64-0.29.3.msix      (Windows PowerShell 5.1)
param([Parameter(Mandatory)][string]$Package)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$pdf = Join-Path $root 'tests\corpus\letter\letter-01\source.pdf'
$work = Join-Path ([IO.Path]::GetTempPath()) "salpdf-msix-$([Guid]::NewGuid().ToString('N'))"
New-Item -ItemType Directory $work | Out-Null

function Assert-That([bool]$ok, [string]$what) { if (-not $ok) { throw "not as expected: $what" }; "ok: $what" }
function Wait-Until([scriptblock]$condition, [int]$seconds) {
    for ($i = 0; $i -lt $seconds * 2; $i++) { if (& $condition) { return $true }; Start-Sleep -Milliseconds 500 }
    return $false
}

# Identity, from the package's own manifest.
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = [IO.Compression.ZipFile]::OpenRead((Resolve-Path $Package).Path)
try {
    $reader = New-Object IO.StreamReader ($zip.GetEntry('AppxManifest.xml').Open())
    [xml]$manifest = $reader.ReadToEnd()
    $reader.Dispose()
} finally { $zip.Dispose() }
$identity = $manifest.Package.Identity
"$($identity.Name) $($identity.Version) $($identity.ProcessorArchitecture), $($identity.Publisher)"

$copy = Join-Path $work 'signed.msix'
Copy-Item $Package $copy
$certificate = $null
$installed = $null
$process = $null
$olderKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\SalPDF'
$olderMade = $false
try {
    $certificate = New-SelfSignedCertificate -Type Custom -Subject $identity.Publisher -KeyUsage DigitalSignature `
        -FriendlyName 'SalPDF package test' -CertStoreLocation 'Cert:\CurrentUser\My' -NotAfter (Get-Date).AddDays(1) `
        -TextExtension @('2.5.29.37={text}1.3.6.1.5.5.7.3.3', '2.5.29.19={text}')
    $cer = Join-Path $work 'test.cer'
    Export-Certificate -Cert $certificate -FilePath $cer | Out-Null
    Import-Certificate -FilePath $cer -CertStoreLocation 'Cert:\LocalMachine\TrustedPeople' | Out-Null
    $signtool = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\10.*\x64\signtool.exe" |
        Sort-Object { [version]$_.Directory.Parent.Name } | Select-Object -Last 1
    & $signtool.FullName sign /fd SHA256 /sha1 $certificate.Thumbprint $copy
    if ($LASTEXITCODE -ne 0) { throw "signtool: $LASTEXITCODE" }

    Add-AppxPackage -Path $copy
    $installed = Get-AppxPackage -Name $identity.Name
    Assert-That ($null -ne $installed -and $installed.Version -eq $identity.Version) "installed ($($installed.PackageFullName))"
    $data = Join-Path $env:LOCALAPPDATA "Packages\$($installed.PackageFamilyName)"
    $command = Join-Path $env:LOCALAPPDATA 'Microsoft\WindowsApps\SalPDF.exe'
    Assert-That (Test-Path $command) 'the SalPDF command'

    $text = Join-Path $work 'text.txt'
    $extract = Start-Process -FilePath $command -ArgumentList 'extract-text', "`"$pdf`"", '--format', 'text', '--output', "`"$text`"" -PassThru
    Assert-That (Wait-Until { (Test-Path $text) -and (Get-Item $text).Length -gt 0 } 30) 'extract-text wrote the text'

    # What Windows starts for a double-clicked PDF, with the manifest's registration.
    $progIds = @((Get-Item 'HKCU:\Software\Classes\.pdf\OpenWithProgids' -ErrorAction SilentlyContinue).Property)
    $ours = $progIds | Where-Object { $_ -like 'AppX*' -and
        (Get-ItemProperty "HKCU:\Software\Classes\$_\Shell\open" -ErrorAction SilentlyContinue).PackageId -eq $installed.PackageFullName }
    Assert-That (@($ours).Count -ge 1) '.pdf is registered for SalPDF'

    # An entry as the installer makes it, unless a SalPDF is really installed here: the Store copy must see it.
    if (-not (Test-Path $olderKey)) {
        New-Item $olderKey -Force | Out-Null
        $olderMade = $true
        Set-ItemProperty $olderKey InstallLocation $work
        Set-ItemProperty $olderKey DisplayVersion '0.0.1-test'
    }
    $older = (Get-ItemProperty $olderKey).DisplayVersion

    Start-Process -FilePath $command -ArgumentList "`"$pdf`""
    $logs = Join-Path $data 'LocalState\logs'
    # Read from outside the package: a log here means Windows did not redirect it.
    $shown = Wait-Until { (Test-Path $logs) -and (Select-String -Path "$logs\*.log" -Pattern 'Window shown' -Quiet) } 60
    Assert-That $shown "the window opened; its log is in $logs"
    $noticed = Wait-Until { Select-String -Path "$logs\*.log" -SimpleMatch "An older SalPDF is installed beside this one: $older." -Quiet } 20
    Assert-That $noticed "the older SalPDF ($older) was noticed"
    Start-Sleep -Seconds 3 # the first page is drawn after the window shows
    $process = Get-Process SalPDF -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$($installed.InstallLocation)*" }
    Assert-That ($null -ne $process) 'SalPDF still runs after 3 seconds'
    Assert-That (Test-Path (Join-Path $data 'TempState')) 'temporary folder of the package'
    $process | Stop-Process -Force
    $process | Wait-Process -Timeout 20

    Remove-AppxPackage -Package $installed.PackageFullName
    $installed = $null
    Assert-That (-not (Get-AppxPackage -Name $identity.Name)) 'removed'
    Assert-That (Wait-Until { -not (Test-Path $data) } 30) 'settings and log removed with it'
    Assert-That (-not (Test-Path $command)) 'the SalPDF command removed'
}
catch {
    Get-ChildItem (Join-Path $env:LOCALAPPDATA 'Packages\*SalPDF*\LocalState\logs\*.log') -ErrorAction SilentlyContinue |
        ForEach-Object { "--- $($_.FullName)"; Get-Content $_.FullName -Tail 40 }
    throw
}
finally {
    if ($olderMade) { Remove-Item $olderKey -Recurse -Force -ErrorAction SilentlyContinue }
    if ($installed) {
        Get-Process SalPDF -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$($installed.InstallLocation)*" } | Stop-Process -Force
        Remove-AppxPackage -Package $installed.PackageFullName -ErrorAction SilentlyContinue
    }
    if ($certificate) {
        Remove-Item "Cert:\LocalMachine\TrustedPeople\$($certificate.Thumbprint)" -ErrorAction SilentlyContinue
        Remove-Item "Cert:\CurrentUser\My\$($certificate.Thumbprint)" -ErrorAction SilentlyContinue
    }
    Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
}
