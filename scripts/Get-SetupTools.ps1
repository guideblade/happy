#Requires -Version 7.2
# Only the public runtime and portable compiler are fetched here. Get-Engines.ps1
# separately verifies both upstream archives before extracting the named files.
[CmdletBinding()]
param([string] $ArchiveDirectory)

$ErrorActionPreference = 'Stop'
$artifacts = Join-Path $PSScriptRoot '../artifacts'
$downloads = Join-Path $artifacts 'downloads'
New-Item -ItemType Directory -Force -Path $downloads | Out-Null

function Get-VerifiedSetupFile([string] $Url, [string] $Hash, [string] $Organization) {
    $name = [IO.Path]::GetFileName($Url)
    if ($ArchiveDirectory) {
        $file = Join-Path $ArchiveDirectory $name
    } else {
        $file = Join-Path $downloads $name
        if (!(Test-Path -LiteralPath $file) -or (Get-FileHash -LiteralPath $file).Hash -ne $Hash) {
            Invoke-WebRequest -Uri $Url -OutFile $file -TimeoutSec 240
        }
    }
    if ((Get-FileHash -LiteralPath $file).Hash -ne $Hash) { throw "Checksum mismatch for $name" }
    $signature = Get-AuthenticodeSignature -LiteralPath $file
    if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject.Split(',').Trim() -notcontains "O=$Organization") {
        throw "Publisher check failed for $name"
    }
    (Resolve-Path -LiteralPath $file).Path
}

$runtime = Get-VerifiedSetupFile 'https://builds.dotnet.microsoft.com/dotnet/WindowsDesktop/10.0.16/windowsdesktop-runtime-10.0.16-win-x64.exe' 'CB64D47D25E65B95D9A33ACACABC8742BF432DB2CC687E0642765566FC3A3FD3' 'Microsoft Corporation'
$setup = Get-VerifiedSetupFile 'https://github.com/jrsoftware/issrc/releases/download/is-7_1_1/innosetup-7.1.1-x64.exe' '8A5A6711C3766A6E5FB74F280BA0E3551E719CE94538D901FDBD1F8F9920B3F0' 'Pyrsys B.V.'
$tools = [IO.Path]::GetFullPath((Join-Path $artifacts ('tools/inno-' + [guid]::NewGuid().ToString('N'))))
$options = '/PORTABLE=1','/CURRENTUSER','/NOICONS','/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART',('/DIR="' + $tools + '"')
$p = Start-Process -FilePath $setup -ArgumentList $options -WindowStyle Hidden -PassThru -Wait
if ($p.ExitCode) { throw "Could not prepare the installer compiler ($($p.ExitCode))." }
[pscustomobject]@{ Compiler = (Join-Path $tools 'ISCC.exe'); Runtime = $runtime }
