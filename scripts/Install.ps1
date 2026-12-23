#Requires -Version 7.2
[CmdletBinding()]
param([string] $Setup, [switch] $Launch)

$ErrorActionPreference = 'Stop'
# Release.ps1 places Happy/Install.ps1 next to the release directory.
# Keep a single installation path for backups, migration and uninstall.
if (!$Setup) {
    $release = Join-Path (Split-Path $PSScriptRoot -Parent) 'release'
    $candidates = @(Get-ChildItem -LiteralPath $release -Filter 'Happy-Setup-*-x64.exe' -File -ErrorAction SilentlyContinue)
    if ($candidates.Count -ne 1) { throw 'Run scripts/Release.ps1 and specify the resulting installer with -Setup.' }
    $Setup = $candidates[0].FullName
}
$file = Get-Item -LiteralPath $Setup
if ($file.Name -notmatch '^Happy-Setup-\d+\.\d+\.\d+-x64\.exe$' -or $file.PSIsContainer) {
    throw 'Expected a Happy x64 installer.'
}
$options = '/SILENT','/NORESTART','/SP-','/SHAREROUTING=ask'
if ($Launch) { $options += '/HAPPYUPDATE=restart' }
$process = Start-Process -FilePath $file.FullName -ArgumentList $options -PassThru
$process.WaitForExit()
if ($process.ExitCode) { throw "Happy Setup exited with code $($process.ExitCode)." }
