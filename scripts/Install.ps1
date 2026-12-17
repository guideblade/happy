param([string]$Package = (Join-Path $PSScriptRoot 'app'), [switch]$Launch)
$ErrorActionPreference='Stop'
$root=Join-Path $env:LOCALAPPDATA 'Programs\RouteLock'
$menu=Join-Path ([Environment]::GetFolderPath('Programs')) 'Happy'
$previousMenu=Join-Path ([Environment]::GetFolderPath('Programs')) 'RouteLock'
foreach($folder in $root,$menu,$previousMenu){
 if ((Test-Path -LiteralPath $folder) -and ((Get-Item -LiteralPath $folder).Attributes -band [IO.FileAttributes]::ReparsePoint)) {throw 'Unexpected application directory'}
}
$files=Get-Content -LiteralPath (Join-Path $Package 'Manifest.json') -Raw | ConvertFrom-Json
foreach($file in $files){
 if($file.Name -ne [IO.Path]::GetFileName($file.Name)){throw 'Invalid package'}
 if((Get-FileHash -LiteralPath (Join-Path $Package $file.Name)).Hash -ne $file.Hash){throw 'Invalid payload checksum'}
}
if ($files.Name -notcontains 'Happy.exe') { throw 'Missing Happy editor in the package manifest' }
$snapshot = Start-Process -FilePath (Join-Path $Package 'Happy.exe') -ArgumentList '--backup-before-install' -PassThru -Wait -WindowStyle Hidden
if ($snapshot.ExitCode) { throw 'Could not back up Happy settings. Installation stopped.' }
New-Item -ItemType Directory -Force -Path $root,$menu | Out-Null
foreach($file in $files){
 $to=Join-Path $root $file.Name
 if ((Test-Path -LiteralPath $to) -and (Get-FileHash -LiteralPath $to).Hash -eq $file.Hash){continue}
 Copy-Item -LiteralPath (Join-Path $Package $file.Name) -Destination $to -Force
 if((Get-FileHash -LiteralPath $to).Hash -ne $file.Hash){throw 'Installed payload checksum failed'}
}
$shell=New-Object -ComObject WScript.Shell
function New-HappyShortcut([string]$Label,[string]$Exe,[string]$Description) {
 $path=Join-Path $menu ($Label+'.lnk')
 $shortcut=$shell.CreateShortcut($path)
 if ((Test-Path -LiteralPath $path) -and $shortcut.TargetPath -ne (Join-Path $root $Exe)){throw 'An unrelated shortcut already has that name.'}
 $shortcut.TargetPath=Join-Path $root $Exe
 $shortcut.WorkingDirectory=$root
 $shortcut.IconLocation=(Join-Path $root 'Happy.exe')+',0'
 $shortcut.Description=$Description
 $shortcut.Save()
 if ($shell.CreateShortcut($path).TargetPath -ne (Join-Path $root $Exe)){throw 'Start menu registration failed'}
}
New-HappyShortcut 'Happy' 'Happy.exe' 'Manage VPN profiles and routing rules'
New-HappyShortcut 'Happy Emergency Unlock' 'Guard.exe' 'Stop Happy and remove only its filters, even offline'
# Retire only our own Start entries after both new shortcuts have been verified.
$backup=Join-Path $root ('previous-menu-'+[guid]::NewGuid().ToString('N'))
foreach($entry in @{'RouteLock'='RouteLock.exe'; 'RouteLock Emergency Unlock'='Guard.exe'}.GetEnumerator()){
 $old=Join-Path $previousMenu ($entry.Key+'.lnk')
 if((Test-Path -LiteralPath $old -PathType Leaf) -and $shell.CreateShortcut($old).TargetPath -eq (Join-Path $root $entry.Value)){
  New-Item -ItemType Directory -Path $backup -Force|Out-Null
  Move-Item -LiteralPath $old -Destination $backup
 }
}
Write-Output "Application and two Start menu shortcuts verified. $root"
if($Launch){Start-Process -FilePath (Join-Path $root 'Happy.exe') -WorkingDirectory $root}
