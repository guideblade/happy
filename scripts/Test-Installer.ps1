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
    $routing = Join-Path ([Environment]::GetFolderPath('ProgramFiles')) 'Happy Controller Routing'
    $happyKey = 'HKLM:\Software\Happy'
    $legacy = Join-Path $env:LOCALAPPDATA 'Programs\RouteLock'
    $registration = 'HKLM:\Software\Microsoft\Windows\CurrentVersion\Uninstall\Happy.Windows.x64_is1'
    if ((Test-Path -LiteralPath $legacy) -or (Test-Path -LiteralPath $registration) -or
        (Test-Path -LiteralPath $happyKey) -or (Test-Path -LiteralPath $routing) -or
        (Test-Path -LiteralPath (Join-Path ([Environment]::GetFolderPath('ProgramFiles')) 'Happy Routing')) -or
        (Get-Service -Name RouteLockBroker, RouteLockSwitch, RouteLockRouter -ErrorAction SilentlyContinue)) {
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

function Assert-SetupRefused([string[]] $Arguments) {
    $p = Start-Process -FilePath $Setup -ArgumentList $Arguments -PassThru -WindowStyle Hidden
    if (!$p.WaitForExit(60000)) { throw 'Unexpected prompt or timeout on unattended Setup.' }
    if (!$p.ExitCode) { throw 'Unattended Setup accepted an unauthorized request.' }
}

function Test-EditorHandoff([bool] $Confirm) {
    $ticket = [guid]::NewGuid().ToString('N')
    $name = "Local\Happy.Update.$ticket"
    $ready = [Threading.EventWaitHandle]::new($false, [Threading.EventResetMode]::ManualReset, $name)
    $approved = [Threading.EventWaitHandle]::new($false, [Threading.EventResetMode]::AutoReset, "$name.Approved")
    try {
        # Both cases exit normally after Setup takes the gate. Only one authorizes replacement.
        $standIn = "if (![Threading.EventWaitHandle]::OpenExisting('$name').WaitOne(20000)) { exit 1 }"
        if ($Confirm) { $standIn += "; [void][Threading.EventWaitHandle]::OpenExisting('$name.Approved').Set()" }
        $editor = Start-Process -FilePath (Join-Path $PSHOME 'pwsh.exe') -WindowStyle Hidden -PassThru -ArgumentList '-NoProfile','-Command',('"' + $standIn + '"')
        $handoff = $options + @('/SP-', '/HAPPYUPDATE=exit', "/HAPPYPID=$($editor.Id)", "/HAPPYHANDOFF=$ticket", '/HAPPYCONFIRM=1')
        $log = Join-Path $env:TEMP "happy-handoff-$ticket.log"
        $handoff += '/LOG="' + $log + '"'
        $p = Start-Process -FilePath $Setup -ArgumentList $handoff -Wait -PassThru -WindowStyle Hidden
        if (!$ready.WaitOne(0) -or !$editor.HasExited -or $editor.ExitCode -ne 0) { throw 'Editor handoff did not complete.' }
        if (($p.ExitCode -eq 0) -ne $Confirm) {
            if (Test-Path -LiteralPath $log) {
                Select-String -LiteralPath $log -SimpleMatch 'Happy: ' | ForEach-Object { Write-Host $_.Line }
            }
            throw "Unexpected handoff result (confirmation $Confirm, status $($p.ExitCode))."
        }
        if ($approved.WaitOne(0)) { throw 'Setup left an unused approval.' }
    } finally {
        $approved.Dispose()
        $ready.Dispose()
    }
}

$options = '/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART','/LANG=en'
$ticket = [guid]::NewGuid().ToString('N')
Assert-SetupRefused ($options + @('/HAPPYMACHINE=1', "/HAPPYDISPATCH=$ticket"))
if (Test-Path -LiteralPath $app) { throw 'An interactive process started a machine-only update.' }
if ($HostedRunner) {
    # No production unattended flag may grant control. The runner has no
    # interactive desktop, so provision the test account directly after this check.
    Assert-SetupRefused ($options + '/SHAREROUTING=yes')
    if ((Test-Path -LiteralPath $app) -or (Test-Path -LiteralPath $routing) -or
        ($null -ne (Get-ItemProperty -LiteralPath $happyKey -ErrorAction SilentlyContinue).ControllerSid) -or
        (Get-Service RouteLockBroker -ErrorAction SilentlyContinue)) {
        throw 'Unconfirmed installation created a controller or service.'
    }
    $controller = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
    # Keep the ACL-preserving rename on the Program Files volume. The checkout
    # and release artifacts usually live on a different drive on hosted runners.
    $stage = Join-Path (Split-Path $routing -Parent) ('Happy-Setup-Test-' + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $stage | Out-Null
    $helper = Join-Path $stage 'Happy.exe'
    $files = Get-ChildItem -LiteralPath $Payload -File -Filter 'Happy.*'
    try {
        $files | Copy-Item -Destination $stage
        Invoke-SetupTest $helper @('--prepare-routing', $controller)
        Invoke-SetupTest $helper @('--import-routing')
        Move-Item -LiteralPath (Join-Path $stage 'Routing') -Destination $routing
        Invoke-SetupTest $helper @('--verify-routing', $controller)
    } finally {
        foreach ($file in $files) { [IO.File]::Delete((Join-Path $stage $file.Name)) }
        [IO.Directory]::Delete($stage, $false)
    }
    New-Item -Path $happyKey -Force | Out-Null
    New-ItemProperty -LiteralPath $happyKey -Name ControllerSid -PropertyType String -Value $controller | Out-Null
}
$expected = Get-ChildItem -LiteralPath $Payload -File
foreach ($pass in 'install','repair') {
    if ($pass -eq 'repair') {
        if (!$HostedRunner) {
            # Model a tray-only editor in another Windows session. No title or PID
            # argument is available to Setup for this session.
            $marker = [IO.FileStream]::new(
                (Join-Path $Fixture 'editor-8-4242.lock'), [IO.FileMode]::CreateNew,
                [IO.FileAccess]::ReadWrite, [IO.FileShare]::None, 1, [IO.FileOptions]::DeleteOnClose
            )
            try {
                $blocked = Start-Process -FilePath $Setup -ArgumentList $options -Wait -PassThru -WindowStyle Hidden
                if (!$blocked.ExitCode) { throw 'Setup ignored an editor in another session.' }
            } finally {
                $marker.Dispose()
            }
        }
        if ($HostedRunner) {
            # A failed backup must leave the previous installation intact.
            New-Item -ItemType Directory -Path $settings | Out-Null
            Set-Content -LiteralPath "$settings\accent.txt" -Value '#25B7F5' -NoNewline
            Set-Content -LiteralPath "$settings\Backups" -Value 'blocked'
            # The broker maps Happy.dll. Use a non-executable payload file as the sentinel.
            Set-Content -LiteralPath "$app\Guide.md" -Value 'previous build' -NoNewline
            $blocked = Start-Process -FilePath $Setup -ArgumentList $options -Wait -PassThru -WindowStyle Hidden
            if (!$blocked.ExitCode -or (Get-Content -LiteralPath "$app\Guide.md" -Raw) -ne 'previous build') {
                throw 'Setup replaced files despite a failed backup'
            }
            Remove-Item -LiteralPath "$settings\Backups"
        }
        $before = (Get-FileHash -LiteralPath "$app\Guide.md").Hash
        Test-EditorHandoff $false
        if ((Get-FileHash -LiteralPath "$app\Guide.md").Hash -ne $before) { throw 'Cancelled handoff replaced the payload.' }
        Test-EditorHandoff $true
        Write-Host 'Verified cancelled and approved editor handoffs.'
        if ($HostedRunner) {
            $saved = @(Get-ChildItem -LiteralPath "$settings\Backups\Updates" -Directory)
            if ($saved.Count -ne 1 -or (Get-Content -LiteralPath (Join-Path $saved[0].FullName 'accent.txt') -Raw) -ne '#25B7F5') {
                throw 'Missing or invalid update backup'
            }
        }
    } elseif (!$HostedRunner) {
        # 1.2.1 passes only its process ID and closes immediately.
        $editor = Start-Process -FilePath (Join-Path $PSHOME 'pwsh.exe') -WindowStyle Hidden -PassThru -ArgumentList '-NoProfile -Command "Start-Sleep -Seconds 3"'
        Invoke-SetupTest $Setup ($options + @('/SP-', '/HAPPYUPDATE=exit', "/HAPPYPID=$($editor.Id)"))
        if (!$editor.HasExited) { throw 'Setup did not wait for the legacy editor to exit.' }
    } else {
        Invoke-SetupTest $Setup $options
    }
    if ($HostedRunner) {
        $location = Get-ItemPropertyValue -LiteralPath $registration -Name InstallLocation
        if ($location.TrimEnd('\') -ne $app -or (Test-Path -LiteralPath $legacy)) {
            throw 'Expected a machine-wide installation only.'
        }
        $broker = Get-CimInstance Win32_Service -Filter "Name='RouteLockBroker'"
        if ($broker.State -ne 'Running' -or $broker.StartMode -ne 'Auto' -or
            $broker.StartName -ne 'LocalSystem' -or $broker.PathName -ne ('"' + $app + '\Happy.exe" --broker-service') -or
            (Get-ItemPropertyValue -LiteralPath $happyKey -Name ControllerSid) -ne $controller -or
            (Get-Service RouteLockSwitch -ErrorAction SilentlyContinue)) {
            throw "The service or controller was not preserved after $pass."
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
if ($HostedRunner) {
    Set-ItemProperty -LiteralPath $happyKey -Name ControllerSid -Value ''
    Assert-SetupRefused $options
    if ((Get-ItemPropertyValue -LiteralPath $happyKey -Name ControllerSid) -ne '') {
        throw 'An unattended repair restored revoked access.'
    }
}
Invoke-SetupTest (Join-Path $app 'unins000.exe') @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART')
if ((Test-Path -LiteralPath (Join-Path $app 'Happy.exe')) -or (Get-ChildItem -LiteralPath $menu -Filter '*.lnk' -ErrorAction SilentlyContinue)) {
    throw 'Uninstall left Happy or its shortcuts behind.'
}
if ($HostedRunner) {
    if (Test-Path -LiteralPath $registration) { throw 'Machine uninstall registration remains.' }
    if ((Get-Service RouteLockBroker, RouteLockSwitch -ErrorAction SilentlyContinue) -or
        ($null -ne (Get-ItemProperty -LiteralPath $happyKey -ErrorAction SilentlyContinue).ControllerSid)) {
        throw 'Uninstall left a privileged service or controller grant.'
    }
    if ((Get-Content -LiteralPath "$settings\accent.txt" -Raw) -ne '#25B7F5') {
        throw 'Uninstall changed user settings.'
    }
}
Write-Host 'Verified uninstall.'
