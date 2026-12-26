#Requires -Version 7.2
<#
.SYNOPSIS
Builds the pinned Windows router and extracts the compatibility engine and notices.
Pass -ArchiveDirectory for an offline build using the original release archives.
#>
[CmdletBinding()]
param(
    [string] $ArchiveDirectory,
    [string] $Destination = (Join-Path $PSScriptRoot '../artifacts/engines')
)

$ErrorActionPreference = 'Stop'
$Destination = [IO.Path]::GetFullPath($Destination, $PWD.Path)
$downloads = Join-Path $PSScriptRoot '../artifacts/downloads'
New-Item -ItemType Directory -Path $Destination, $downloads -Force | Out-Null

function Expand-EngineRelease {
    param([string] $Url, [string] $Sha256, [hashtable] $Entries)

    $name = [IO.Path]::GetFileName($Url)
    if ($ArchiveDirectory) {
        $archive = Join-Path $ArchiveDirectory $name
    } else {
        $archive = Join-Path $downloads $name
        if (-not (Test-Path -LiteralPath $archive) -or (Get-FileHash -LiteralPath $archive).Hash -ne $Sha256) {
            Invoke-WebRequest -Uri $Url -OutFile $archive -TimeoutSec 180
        }
    }

    if ((Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash -ne $Sha256) {
        throw "SHA-256 mismatch for $name. No files were extracted from this archive."
    }
    $zip = [IO.Compression.ZipFile]::OpenRead((Resolve-Path -LiteralPath $archive).Path)
    try {
        foreach ($entry in $Entries.GetEnumerator()) {
            $item = $zip.GetEntry($entry.Key)
            if (-not $item) { throw "Missing $($entry.Key) in $name" }
            $path = Join-Path $Destination $entry.Value
            [IO.Compression.ZipFileExtensions]::ExtractToFile($item, $path, $true)
        }
    } finally {
        $zip.Dispose()
    }
}

$router = @{
    Url = 'https://github.com/SagerNet/sing-box/releases/download/v1.14.9/sing-box-1.14.9-windows-amd64.zip'
    Sha256 = '51FE912F6B357ACA1863A747E9E521603C922FDC1557EECBEF5F1271186C76F1'
    Entries = @{
        'sing-box-1.14.9-windows-amd64/LICENSE' = 'LICENSE-sing-box.txt'
    }
}
$compatibility = @{
    Url = 'https://github.com/XTLS/Xray-core/releases/download/v26.10.31/Xray-windows-64.zip'
    Sha256 = '2E04A9995A6F2AD1B28C0BB25C708ECB2695E43A1C9C7889C4B6AC2B48CF7A6A'
    Entries = @{
        'xray.exe' = 'xray.exe'
        'LICENSE' = 'LICENSE-Xray.txt'
        'LICENSE-Wintun' = 'LICENSE-Wintun.txt'
    }
}
Expand-EngineRelease @router
Expand-EngineRelease @compatibility
$binary = Join-Path $Destination 'sing-box.exe'
$expected = & "$PSScriptRoot/../src/Router/Version.ps1"
if (!(Test-Path -LiteralPath $binary) -or
    (Get-FileHash -LiteralPath $binary).Hash -ne $expected) {
    pwsh -NoProfile -File "$PSScriptRoot/../src/Router/Build.ps1" -OutputFile $binary
    if ($LASTEXITCODE -or (Get-FileHash -LiteralPath $binary).Hash -ne $expected) {
        throw 'Failed to build the pinned Windows router.'
    }
}
