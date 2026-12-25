# Copyright (C) 2026 SalSoftware
# SPDX-License-Identifier: AGPL-3.0-or-later
#
# Installs a Microsoft Store package (packaging/msix.sh) as the Store would, uses it and removes it again:
#   the "SalPDF" command reads text from a PDF, the window opens with a PDF, settings and log are where other programs find
#   them, .pdf and .epub are registered, the menu of Explorer works on many files, the settings of an older SalPDF beside it
#   are taken over and that one is uninstalled, and nothing is left after removing it.
# It signs a copy with a certificate made for the run, which this computer must trust for a moment: run it as administrator,
# on a CI runner or a test computer. The package itself is not changed.
#
#   powershell -File packaging/test-msix.ps1 -Package artifacts/store/SalPDF-win-x64-0.29.3.msix `
#              -Setup artifacts/releases/win-x64/SalPDF-win-x64-0.29.3-Setup.exe      (Windows PowerShell 5.1)
# Setup is the older SalPDF to install first; without it only an entry in the registry stands for one, and is not uninstalled.
param([Parameter(Mandatory)][string]$Package, [string]$Setup)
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
$settingsMade = $false
$settingsKept = $null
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

    # A real one, with settings, when there is a Setup.exe; otherwise an entry as the installer makes it.
    $settings = Join-Path $env:APPDATA 'SalPDF\settings.json'
    if ($Setup) {
        if (Test-Path $olderKey) { throw 'a SalPDF is installed here: this test would remove it' }
        # Settings without an installed SalPDF (packaging/smoke.sh leaves some on the CI runner) come back afterwards.
        if (Test-Path (Split-Path $settings)) {
            $settingsKept = "$(Split-Path $settings).before-test"
            Move-Item (Split-Path $settings) $settingsKept
        }
        $install = Start-Process -FilePath (Resolve-Path $Setup).Path -ArgumentList '--silent' -Wait -PassThru
        Assert-That ($install.ExitCode -eq 0 -and (Test-Path $olderKey)) 'an older SalPDF is installed'
        $olderFolder = (Get-ItemProperty $olderKey).InstallLocation
        New-Item -ItemType Directory -Force (Split-Path $settings) | Out-Null
        $settingsMade = $true
        [IO.File]::WriteAllText($settings, (@{ language = 'id'; recent = @(@{ path = $pdf; lastOpened = '2026-12-01T00:00:00+00:00' }) } | ConvertTo-Json -Depth 4))
    }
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
    if ($Setup) {
        $taken = Get-Content (Join-Path $data 'LocalState\settings.json') -Raw -Encoding UTF8 | ConvertFrom-Json
        Assert-That ($taken.language -eq 'id' -and @($taken.recent | Where-Object { $_.path -eq $pdf }).Count -eq 1) 'settings of the older SalPDF taken over'
    }

    # The menu of Explorer, as Windows starts it for the installed package: a process of its own, texts in SalPDF's language.
    Add-Type -Path (Join-Path $root 'tests\SalPDF.Desktop.Tests\StoreMenuProbe.cs')
    $texts = @(Get-Content (Join-Path $data 'LocalState\explorer-menu.txt') -Encoding UTF8 | ForEach-Object { $_.Split('=', 2)[1] })
    $menu = [SalPDF.Desktop.Tests.StoreMenuProbe]
    $titles = @($menu::Entries($menu::Pdf, $null, @(), -1) | ForEach-Object { $_.Title })
    Assert-That (($titles -join '|') -eq ($texts[0..5] -join '|')) "menu for PDF files ($($titles -join ', '))"
    Assert-That (@($menu::Entries($menu::Office, $null, @(), -1)).Count -eq 1) 'menu for Office files'
    Assert-That (@($menu::Entries($menu::Pictures, $null, @(), -1)).Count -eq 2) 'menu for pictures'
    # More files than fit in one command line (32767 characters), so SalPDF is started twice and joins them.
    $many = Join-Path $work ('x' * (205 - $work.Length))
    New-Item -ItemType Directory $many | Out-Null
    $files = @(1..150 | ForEach-Object { $file = Join-Path $many "file $_.pdf"; Copy-Item $pdf $file; $file })
    $menu::Entries($menu::Pdf, $null, $files, 5) | Out-Null
    $done = Wait-Until { @(Get-ChildItem $many -Filter '*.pdf').Count -eq 300 } 240
    Assert-That $done "150 files compressed from the menu ($(@(Get-ChildItem $many -Filter '*.pdf').Count - 150))"
    Get-Process SalPDF -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$($installed.InstallLocation)*" } | Stop-Process -Force
    Start-Sleep -Seconds 2

    if ($Setup) {
        # What the button in SalPDF's window does.
        Start-Process -FilePath $command -ArgumentList 'remove-older'
        $removed = Wait-Until { -not (Test-Path $olderKey) -and -not (Test-Path $olderFolder) } 120
        Select-String -Path "$logs\*.log" -Pattern 'ninstall' | ForEach-Object { $_.Line }
        Assert-That $removed 'the older SalPDF was uninstalled from the Store copy'
        Assert-That (-not (Test-Path (Join-Path ([Environment]::GetFolderPath('Programs')) 'SalPDF.lnk'))) 'its Start menu entry is gone'
        Assert-That (-not (Test-Path 'HKCU:\Software\Classes\SalPDF.Document')) 'its registration is gone'
        Assert-That (Test-Path $settings) 'its settings stay'
    }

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
    if ($settingsMade) { Remove-Item (Split-Path $settings) -Recurse -Force -ErrorAction SilentlyContinue }
    if ($settingsKept) { Move-Item $settingsKept (Split-Path $settings) }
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
