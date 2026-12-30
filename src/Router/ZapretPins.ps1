# Run in the clean Go module tree. Use the same trust anchors as the downloader.
$source = [IO.File]::ReadAllText((Join-Path $PSScriptRoot '../Happy.Core/ZapretPackage.cs'))
$version = [regex]::Match($source, 'const string Version\s*=\s*"(\d+\.\d+\.\d+)";').Groups[1].Value
$pins = [regex]::Matches($source, '\["([\w.-]+)"\]\s*=\s*"([A-F0-9]{64})"')
if (!$version -or $pins.Count -ne 40) { throw 'Review Zapret package contents before building.' }
$lines = @(
    'package route'
    'const zapretVersion = "' + $version + '"'
    'var zapretFiles = map[string]string{'
    foreach ($pin in $pins) {
        '    "' + $pin.Groups[1].Value + '": "' + $pin.Groups[2].Value.ToLowerInvariant() + '",'
    }
    '}'
)
[IO.File]::WriteAllLines((Join-Path $PWD 'route/zapret_pins_windows.go'), [string[]]$lines)
