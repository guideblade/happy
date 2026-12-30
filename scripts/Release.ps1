#Requires -Version 7.2
[CmdletBinding()]
param(
    [string] $Tag,
    [string] $ArchiveDirectory,
    [switch] $TestIsolated
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$version = ([xml](Get-Content -Raw -LiteralPath (Join-Path $root 'Directory.Build.props'))).Project.PropertyGroup.Version
if ($version -cnotmatch '^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$' -or ($Tag -and $Tag -cne "v$version")) {
    throw "The release tag must match v$version in Directory.Build.props."
}
& "$PSScriptRoot/Get-Engines.ps1" -ArchiveDirectory $ArchiveDirectory
$tools = & "$PSScriptRoot/Get-SetupTools.ps1" -ArchiveDirectory $ArchiveDirectory
$build = & "$PSScriptRoot/Build.ps1" -PassThru | ForEach-Object {
    if ($_.PSObject.Properties['Bundle']) { $_ } else { Write-Host $_ }
}
if (!$build.Application) { throw 'The tested build did not return a package.' }

$work = Split-Path $build.Bundle -Parent
$payload = Join-Path $work 'payload'
$output = Join-Path $work 'release'
New-Item -ItemType Directory -Path $payload, $output | Out-Null
# Fail closed if publishing produces unexpected files. Never package a working installation.
$allowed = @(
    'Happy.exe', 'Happy.dll', 'Happy.Core.dll', 'Happy.Windows.dll', 'Happy.deps.json', 'Happy.runtimeconfig.json'
    'Guard.exe', 'Switch.exe', 'RuleHost.exe', 'RuleHost.dll', 'RuleHost.deps.json', 'RuleHost.runtimeconfig.json'
    'sing-box.exe', 'xray.exe', 'LICENSE-sing-box.txt', 'LICENSE-Xray.txt', 'LICENSE-Wintun.txt'
)
$manifest = Get-Content -Raw -LiteralPath (Join-Path $build.Application 'Manifest.json') | ConvertFrom-Json
if (Compare-Object $allowed @($manifest.Name) -CaseSensitive) { throw 'Unexpected application file list.' }
foreach ($row in $manifest) {
    $file = Join-Path $build.Application $row.Name
    if ((Get-FileHash -LiteralPath $file).Hash -ne $row.Hash) { throw "Modified build file $($row.Name)" }
    Copy-Item -LiteralPath $file -Destination $payload
}
foreach ($doc in 'LICENSE', 'docs/Guide.md', 'docs/GPL-3.0.txt', 'docs/ThirdParty.md') {
    Copy-Item -LiteralPath (Join-Path $root $doc) -Destination $payload
}
$editor = Get-Item -LiteralPath (Join-Path $payload 'Happy.dll')
if ($editor.VersionInfo.ProductVersion.Split('+')[0] -cne $version) { throw 'Unexpected editor version.' }

function New-HappySetup([string] $Destination, [string] $Fixture) {
    $options = @('/Qp', "/DHappyVersion=$version", "/DPayload=$payload", "/DRuntime=$($tools.Runtime)", "/O$Destination")
    $options += "/DEnrollment=$work\Enrollment.dll"
    if ($Fixture) { $options += "/DFixtureDir=$Fixture" }
    & $tools.Compiler @options (Join-Path $root 'installer/Happy.iss') | Out-Host
    if ($LASTEXITCODE) { throw 'Inno Setup compilation failed.' }
    (Get-Item -LiteralPath (Join-Path $Destination "Happy-Setup-$version-x64.exe")).FullName
}

$installer = New-HappySetup $output
if ($TestIsolated) {
    # External side effects are disabled in a separate, disposable test build.
    $fixture = Join-Path $work 'fixture'
    New-Item -ItemType Directory -Path $fixture | Out-Null
    $probe = New-HappySetup $fixture $fixture
    & "$PSScriptRoot/Test-Installer.ps1" -Setup $probe -Fixture $fixture -Payload $payload
}
$digest = (Get-FileHash -LiteralPath $installer).Hash
foreach ($component in 'Guard.exe', 'Switch.exe') {
    $pin = (Get-FileHash -LiteralPath (Join-Path $payload $component)).Hash
    Write-Host "$component SHA-256 $pin"
    if ($env:GITHUB_OUTPUT) {
        $name = [IO.Path]::GetFileNameWithoutExtension($component).ToLowerInvariant()
        "${name}_sha256=$pin" | Add-Content -LiteralPath $env:GITHUB_OUTPUT -Encoding utf8
    }
    if ($env:GITHUB_STEP_SUMMARY) {
        "$component SHA-256 $pin" | Add-Content -LiteralPath $env:GITHUB_STEP_SUMMARY -Encoding utf8
    }
}
Write-Host "Installer $installer"
Write-Host "SHA-256 $digest"
if ($env:GITHUB_OUTPUT) {
    "installer=$installer", "version=$version", "sha256=$digest" | Add-Content -LiteralPath $env:GITHUB_OUTPUT -Encoding utf8
}
