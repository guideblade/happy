#Requires -Version 7.2
[CmdletBinding(DefaultParameterSetName='Fixture')]
param(
    [Parameter(Mandatory)] [string] $Setup,
    [Parameter(Mandatory,ParameterSetName='Fixture')] [string] $Fixture,
    [Parameter(Mandatory,ParameterSetName='Runner')] [switch] $HostedRunner,
    [string] $Payload = (Join-Path (Split-Path (Split-Path $Setup -Parent) -Parent) 'payload')
)

$ErrorActionPreference = 'Stop'
if ($HostedRunner) {
    if ($env:GITHUB_ACTIONS -ne 'true' -or $env:HAPPY_RUNNER -ne 'github-hosted') {
        throw 'The production install test requires a disposable hosted runner.'
    }
    $app = Join-Path ([Environment]::GetFolderPath('ProgramFiles')) 'Happy'
    $legacy = Join-Path $env:LOCALAPPDATA 'Programs\RouteLock'
    $registration = 'HKLM:\Software\Microsoft\Windows\CurrentVersion\Uninstall\Happy.Windows.x64_is1'
    if ((Test-Path -LiteralPath $legacy) -or (Test-Path -LiteralPath $registration)) {
        throw 'Expected a clean Windows installation.'
    }
    $settings = Join-Path $env:LOCALAPPDATA 'RouteLock'
    if (Test-Path -LiteralPath $settings) { throw 'Expected an empty user profile' }
    $menu = Join-Path ([Environment]::GetFolderPath('CommonPrograms')) 'Happy'
} else {
    $app = Join-Path $Fixture 'app'
    $menu = Join-Path $Fixture 'menu'
}
if ((Test-Path -LiteralPath $app) -or (Test-Path -LiteralPath $menu)) {
    throw 'An installation already exists. Refusing to modify it.'
}

function Invoke-SetupTest([string] $File, [string[]] $Options) {
    $p = Start-Process -FilePath $File -ArgumentList $Options -PassThru -Wait -WindowStyle Hidden
    if ($p.ExitCode) { throw "Setup test failed ($($p.ExitCode))" }
}

$options = '/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART','/LANG=en'
if ($HostedRunner) {
    # This disposable runner starts without personal routes or VPN credentials.
    $options += '/SHAREROUTING=yes'
}
$expected = Get-ChildItem -LiteralPath $Payload -File
foreach ($pass in 'install','repair') {
    if ($pass -eq 'repair') {
        if ($HostedRunner) {
            # A failed backup must leave the previous installation intact.
            New-Item -ItemType Directory -Path $settings | Out-Null
            Set-Content -LiteralPath "$settings\accent.txt" -Value '#25B7F5' -NoNewline
            Set-Content -LiteralPath "$settings\Backups" -Value 'blocked'
            Set-Content -LiteralPath "$app\Happy.dll" -Value 'previous build' -NoNewline
            $blocked = Start-Process -FilePath $Setup -ArgumentList $options -Wait -PassThru -WindowStyle Hidden
            if (!$blocked.ExitCode -or (Get-Content -LiteralPath "$app\Happy.dll" -Raw) -ne 'previous build') {
                throw 'Setup replaced files despite a failed backup'
            }
            Remove-Item -LiteralPath "$settings\Backups"
        }
        # Exercise the in-app update handoff with a short-lived stand-in for the editor.
        $editor = Start-Process -FilePath (Join-Path $PSHOME 'pwsh.exe') -WindowStyle Hidden -PassThru -ArgumentList '-NoProfile -Command "Start-Sleep -Seconds 3"'
        Invoke-SetupTest $Setup ($options + @('/SP-', '/HAPPYUPDATE=exit', "/HAPPYPID=$($editor.Id)"))
        if (!$editor.HasExited) { throw 'Setup did not wait for the editor to exit' }
        if ($HostedRunner) {
            $saved = @(Get-ChildItem -LiteralPath "$settings\Backups\Updates" -Directory)
            if ($saved.Count -ne 1 -or (Get-Content -LiteralPath (Join-Path $saved[0].FullName 'accent.txt') -Raw) -ne '#25B7F5') {
                throw 'Missing or invalid update backup'
            }
        }
    } else {
        Invoke-SetupTest $Setup $options
    }
    if ($HostedRunner) {
        $location = Get-ItemPropertyValue -LiteralPath $registration -Name InstallLocation
        if ($location.TrimEnd('\') -ne $app -or (Test-Path -LiteralPath $legacy)) {
            throw 'Expected a machine-wide installation only.'
        }
    }
    foreach ($file in $expected) {
        $copy = Join-Path $app $file.Name
        if ((Get-FileHash -LiteralPath $copy).Hash -ne (Get-FileHash -LiteralPath $file.FullName).Hash) {
            throw "$pass failed for $($file.Name)"
        }
    }
    $actual = Get-ChildItem -LiteralPath $app -Force | Where-Object Name -NotMatch '^unins\d+\.(dat|exe|msg)$'
    if (Compare-Object @($actual.Name) @($expected.Name)) { throw 'Unexpected installed files' }
    $shell = New-Object -ComObject WScript.Shell
    foreach ($item in @{'Happy'='Happy.exe';'Happy Emergency Unlock'='Guard.exe'}.GetEnumerator()) {
        $link = Join-Path $menu ($item.Key + '.lnk')
        if (!(Test-Path -LiteralPath $link) -or $shell.CreateShortcut($link).TargetPath -ne (Join-Path $app $item.Value)) {
            throw "Shortcut failed for $($item.Key)"
        }
    }
    Write-Host "Verified $pass and both shortcuts."
}
Invoke-SetupTest (Join-Path $app 'unins000.exe') @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART')
if ((Test-Path -LiteralPath (Join-Path $app 'Happy.exe')) -or (Get-ChildItem -LiteralPath $menu -Filter '*.lnk' -ErrorAction SilentlyContinue)) {
    throw 'Uninstall left Happy or its shortcuts behind.'
}
if ($HostedRunner) {
    if (Test-Path -LiteralPath $registration) { throw 'Machine uninstall registration remains.' }
    if ((Get-Content -LiteralPath "$settings\accent.txt" -Raw) -ne '#25B7F5') {
        throw 'Uninstall changed user settings.'
    }
}
Write-Host 'Verified uninstall.'
