<#
.SYNOPSIS
    Removes the ScanJet 5200C driver package and the certificate that install-driver.ps1 created.
    Requires administrator rights; the script asks for them if needed.
#>
[CmdletBinding()]
param([switch]$PauseAtEnd)

$ErrorActionPreference = 'Stop'
$CertSubject = 'CN=ScanJet 5200C driver package (generated on this PC)'

$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole(
    [Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) {
    Write-Host 'Administrator rights are needed; Windows will ask for permission.'
    Start-Process powershell.exe -Verb RunAs -ArgumentList @(
        '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$PSCommandPath`"", '-PauseAtEnd')
    return
}

try {
    Write-Host 'Looking for installed copies of the package...'
    # Published names (oemNN.inf) whose original INF is ours. Get-WindowsDriver output is not localized.
    $packages = Get-WindowsDriver -Online | Where-Object { $_.OriginalFileName -like '*\scanjet5200c.inf' }
    if (-not $packages) { Write-Host '  None found.' }
    foreach ($p in $packages) {
        Write-Host "Removing $($p.Driver)..."
        & pnputil.exe /delete-driver $p.Driver /uninstall /force 2>&1 | ForEach-Object { Write-Host "  $_" }
    }

    Write-Host 'Removing the signing certificate...'
    $removed = 0
    foreach ($store in 'Root', 'TrustedPublisher', 'My') {
        Get-ChildItem "Cert:\LocalMachine\$store" | Where-Object Subject -eq $CertSubject | ForEach-Object {
            Remove-Item $_.PSPath -DeleteKey -ErrorAction SilentlyContinue
            Remove-Item $_.PSPath -ErrorAction SilentlyContinue
            $removed++
        }
    }
    Write-Host "  $removed certificate entries removed."
    Write-Host ''
    Write-Host 'Done.' -ForegroundColor Green
}
catch {
    Write-Host ''
    Write-Host "Uninstall failed: $($_.Exception.Message)" -ForegroundColor Red
    $global:LASTEXITCODE = 1
}
finally {
    if ($PauseAtEnd) { Read-Host 'Press Enter to close' | Out-Null }
}
