#Requires -Version 7.2
# Keep packaging, installation verification and the restricted worker in sync.
$source = Get-Content -LiteralPath "$PSScriptRoot/../Happy.Core/Engine/RouterVersion.cs" -Raw
$pins = [regex]::Matches($source, 'const string Hash\s*=\s*"([A-F0-9]{64})";')
if ($pins.Count -ne 1) { throw 'Missing or ambiguous Windows router pin.' }
$pins[0].Groups[1].Value
