#Requires -Version 7.2
[CmdletBinding()]
param([string] $Setup, [switch] $Launch, [switch] $ConfirmExit)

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

function Request-EditorExit([Diagnostics.Process] $Editor) {
    if (![type]::GetType('System.Threading.NamedWaitHandleOptions')) {
        throw 'Use PowerShell 7.5 or later for -ConfirmExit, or exit Happy manually.'
    }
    $scope = [Threading.NamedWaitHandleOptions]::new()
    $scope.CurrentUserOnly = $true
    $scope.CurrentSessionOnly = $true
    $name = "Local\Happy.Install.Exit.$($Editor.Id)"
    $null = $Editor.SafeHandle
    $user = [Security.Principal.WindowsIdentity]::GetCurrent().User
    $access = [Security.AccessControl.EventWaitHandleSecurity]::new()
    $access.SetAccessRuleProtection($true, $false)
    $access.SetOwner($user)
    $access.AddAccessRule([Security.AccessControl.EventWaitHandleAccessRule]::new(
        $user, [Security.AccessControl.EventWaitHandleRights]::FullControl,
        [Security.AccessControl.AccessControlType]::Allow
    ))
    $request = $reply = $pending = $null
    $created = $false
    try {
        if (![Threading.EventWaitHandle]::TryOpenExisting($name, $scope, [ref]$request)) {
            throw 'This Happy editor does not support exit requests. Exit it from its tray icon first.'
        }
        $reply = [Threading.EventWaitHandleAcl]::Create($false, [Threading.EventResetMode]::ManualReset, "$name.Reply", [ref]$created, $access)
        if (!$created) { throw 'An exit request is already pending. Finish it first.' }
        $pending = [Threading.EventWaitHandleAcl]::Create($true, [Threading.EventResetMode]::AutoReset, "$name.Pending", [ref]$created, $access)
        if (!$created) { throw 'An exit request is already pending. Finish it first.' }
        Write-Host 'Confirm Exit Happy in the editor within 60 seconds to continue installation.'
        [void]$request.Set()
        $answered = $reply.WaitOne(60000)
        # Only a confirmed, idle editor may take the token before we withdraw it.
        if ($pending.WaitOne(0)) {
            if (!$answered) { throw 'Exit confirmation timed out. Setup was not started.' }
            throw 'Happy is busy or exit was cancelled. Setup was not started.'
        }
        if (!$Editor.WaitForExit(15000) -or $Editor.ExitCode -ne 0) {
            throw 'Happy did not exit normally. Setup was not started.'
        }
    } finally {
        ${pending}?.Dispose()
        ${reply}?.Dispose()
        ${request}?.Dispose()
    }
}

if ($ConfirmExit) {
    $installed = Join-Path ([Environment]::GetFolderPath('ProgramFiles')) 'Happy/Happy.exe'
    $session = [Diagnostics.Process]::GetCurrentProcess().SessionId
    $editors = @(Get-Process -Name Happy -ErrorAction SilentlyContinue | Where-Object {
        $_.SessionId -eq $session -and $_.Path -eq $installed
    })
    if ($editors.Count -gt 1) { throw 'Multiple Happy processes are active. Finish their work first.' }
    if ($editors.Count -eq 1) { Request-EditorExit $editors[0] }
}
$options = '/SILENT','/NORESTART','/SP-','/SHAREROUTING=ask'
if ($Launch) { $options += '/HAPPYUPDATE=restart' }
$process = Start-Process -FilePath $file.FullName -ArgumentList $options -PassThru
$process.WaitForExit()
if ($process.ExitCode) { throw "Happy Setup exited with code $($process.ExitCode)." }
