<#
.SYNOPSIS
    Developer step: (re)creates ScanJet5200C.cat from ScanJet5200C.inf. Run after every INF change.
    Needs makecat.exe from the Windows SDK. The catalog is left unsigned: install-driver.ps1 signs it
    on the target PC with a one-off certificate.
#>
$ErrorActionPreference = 'Stop'
$here = $PSScriptRoot

$makecat = Get-ChildItem 'C:\Program Files (x86)\Windows Kits\10\bin' -Recurse -Filter makecat.exe -ErrorAction SilentlyContinue |
    Where-Object FullName -match '\\x64\\' | Sort-Object FullName -Descending | Select-Object -First 1 -ExpandProperty FullName
if (-not $makecat) { throw 'makecat.exe not found. Install the Windows SDK.' }

$work = Join-Path ([IO.Path]::GetTempPath()) ("scanjet-cat-" + [guid]::NewGuid())
New-Item -ItemType Directory $work | Out-Null
try {
    Copy-Item (Join-Path $here 'ScanJet5200C.inf') $work
    $cdf = Join-Path $work 'ScanJet5200C.cdf'
    @'
[CatalogHeader]
Name=ScanJet5200C.cat
ResultDir=.\
PublicVersion=0x0000001
EncodingType=0x00010001
CATATTR1=0x10010001:OSAttr:2:10.0

[CatalogFiles]
<hash>ScanJet5200C.inf=ScanJet5200C.inf
'@ | Set-Content $cdf -Encoding ASCII

    Push-Location $work
    try {
        & $makecat -v $cdf
        if ($LASTEXITCODE -ne 0) { throw "makecat failed ($LASTEXITCODE)" }
    }
    finally { Pop-Location }

    Copy-Item (Join-Path $work 'ScanJet5200C.cat') $here -Force
    Write-Host "Created $(Join-Path $here 'ScanJet5200C.cat')"
}
finally {
    Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
}

