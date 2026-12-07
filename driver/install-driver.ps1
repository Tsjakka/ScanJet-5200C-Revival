<#
.SYNOPSIS
    Installs the ScanJet 5200C driver package: binds the HP ScanJet 5200C to Windows' own usbscan.sys.

.DESCRIPTION
    64-bit Windows only installs signed driver packages. This package contains no driver code
    (usbscan.sys ships with Windows), so only its catalog needs a signature. The script therefore:

      1. creates a one-off self-signed certificate on this PC,
      2. adds it to the local machine's Trusted Root and Trusted Publishers stores,
      3. signs the package catalog with it,
      4. deletes the certificate's private key, so it can never sign anything else,
      5. installs the package and assigns it to a connected scanner.

    Run uninstall-driver.ps1 to remove the package and the certificate again.
    Requires administrator rights; the script asks for them if needed.
#>
[CmdletBinding()]
param([switch]$PauseAtEnd)

$ErrorActionPreference = 'Stop'
$HardwareId = 'USB\VID_03F0&PID_0401'
$CertSubject = 'CN=ScanJet 5200C driver package (generated on this PC)'

$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole(
    [Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) {
    Write-Host 'Administrator rights are needed; Windows will ask for permission.'
    Start-Process powershell.exe -Verb RunAs -ArgumentList @(
        '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$PSCommandPath`"", '-PauseAtEnd')
    return
}

function Remove-PackageCertificates {
    foreach ($store in 'Root', 'TrustedPublisher', 'My') {
        Get-ChildItem "Cert:\LocalMachine\$store" | Where-Object Subject -eq $CertSubject | ForEach-Object {
            Remove-Item $_.PSPath -DeleteKey -ErrorAction SilentlyContinue
            Remove-Item $_.PSPath -ErrorAction SilentlyContinue
        }
    }
}

$work = Join-Path $env:TEMP ('ScanJet5200C-driver-' + [guid]::NewGuid())
try {
    Write-Host 'Preparing the driver package...'
    New-Item -ItemType Directory $work | Out-Null
    Copy-Item (Join-Path $PSScriptRoot 'ScanJet5200C.inf'), (Join-Path $PSScriptRoot 'ScanJet5200C.cat') $work
    $inf = Join-Path $work 'ScanJet5200C.inf'
    $cat = Join-Path $work 'ScanJet5200C.cat'

    # Replace any certificate from an earlier install.
    Remove-PackageCertificates

    Write-Host 'Creating a one-off signing certificate...'
    $cert = New-SelfSignedCertificate -Type CodeSigningCert -Subject $CertSubject `
        -CertStoreLocation Cert:\LocalMachine\My -KeyAlgorithm RSA -KeyLength 2048 -HashAlgorithm SHA256 `
        -KeyExportPolicy NonExportable -NotAfter (Get-Date).AddYears(50)

    $cer = Join-Path $work 'signing.cer'
    Export-Certificate -Cert $cert -FilePath $cer | Out-Null
    Import-Certificate -FilePath $cer -CertStoreLocation Cert:\LocalMachine\Root | Out-Null
    Import-Certificate -FilePath $cer -CertStoreLocation Cert:\LocalMachine\TrustedPublisher | Out-Null

    Write-Host 'Signing the catalog...'
    $sig = Set-AuthenticodeSignature -FilePath $cat -Certificate $cert -HashAlgorithm SHA256
    # The private key is never needed again: delete it so this certificate cannot sign anything else.
    Remove-Item "Cert:\LocalMachine\My\$($cert.Thumbprint)" -DeleteKey
    if ($sig.Status -ne 'Valid') { throw "Signing the catalog failed: $($sig.Status) $($sig.StatusMessage)" }

    Write-Host 'Installing the driver package...'
    $out = & pnputil.exe /add-driver $inf /install 2>&1
    $out | ForEach-Object { Write-Host "  $_" }
    if ($LASTEXITCODE -notin 0, 3010, 259) { throw "pnputil failed with exit code $LASTEXITCODE." }

    $device = Get-PnpDevice -PresentOnly -ErrorAction SilentlyContinue |
        Where-Object { $_.InstanceId -like "$HardwareId\*" } | Select-Object -First 1
    if ($device) {
        # Make sure the connected scanner uses this package, even if another driver was installed before.
        Add-Type -Namespace ScanJet -Name NewDev -MemberDefinition @'
[DllImport("newdev.dll", CharSet = CharSet.Unicode, SetLastError = true)]
public static extern bool UpdateDriverForPlugAndPlayDevices(IntPtr hwndParent, string hardwareId, string fullInfPath, uint installFlags, out bool rebootRequired);
'@
        $reboot = $false
        if (-not [ScanJet.NewDev]::UpdateDriverForPlugAndPlayDevices([IntPtr]::Zero, $HardwareId, $inf, 1, [ref]$reboot)) {
            $err = [Runtime.InteropServices.Marshal]::GetLastWin32Error()
            throw "Assigning the driver to the scanner failed (error $err)."
        }
        $provider = (Get-PnpDeviceProperty -InstanceId $device.InstanceId -KeyName DEVPKEY_Device_DriverProvider).Data
        Write-Host ''
        Write-Host "Done. '$($device.FriendlyName)' now uses the driver from: $provider" -ForegroundColor Green
        if ($reboot) { Write-Host 'Windows asks for a restart to finish.' -ForegroundColor Yellow }
    }
    else {
        Write-Host ''
        Write-Host 'Done. The driver will be used as soon as you connect the scanner and switch it on.' -ForegroundColor Green
    }
}
catch {
    Write-Host ''
    Write-Host "Installation failed: $($_.Exception.Message)" -ForegroundColor Red
    $global:LASTEXITCODE = 1
}
finally {
    Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
    if ($PauseAtEnd) { Read-Host 'Press Enter to close' | Out-Null }
}
