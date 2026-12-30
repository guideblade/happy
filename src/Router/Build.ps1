#Requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory, ParameterSetName='Build')][string]$OutputFile,
    [Parameter(Mandatory, ParameterSetName='Test')][switch]$TestsOnly
)
$ErrorActionPreference = 'Stop'
if (!$TestsOnly) { $out = [IO.Path]::GetFullPath($OutputFile, $PWD.Path) }
$work = Join-Path $PSScriptRoot "../../artifacts/router-$([guid]::NewGuid().ToString('N'))"
$version = 'v1.14.9'
$env:GOTOOLCHAIN = 'go1.26.12'
if ($env:GOPROXY -ne 'off') { $env:GOPROXY = 'https://proxy.golang.org' }
$env:CGO_ENABLED = '0'
$env:GOOS = 'windows'
$env:GOARCH = 'amd64'
$env:GOWORK = 'off'
$module = go mod download -json "github.com/sagernet/sing-box@$version" | ConvertFrom-Json
if ($LASTEXITCODE -or $module.Sum -cne 'h1:q/CkUtdghc6I6zhb4NGQJXKgh/xxFS4iYZkCjvinzsI=') {
    throw "Cannot verify sing-box $version source. $($module.Error)"
}
[IO.Compression.ZipFile]::ExtractToDirectory($module.Zip, $work)
Push-Location (Join-Path $work "github.com/sagernet/sing-box@$version")
try {
    function Replace-RouterSource([string]$Path, [string]$Before, [string]$After) {
        $file = (Resolve-Path -LiteralPath $Path).Path
        $code = [IO.File]::ReadAllText($file)
        $index = $code.IndexOf($Before, [StringComparison]::Ordinal)
        if ($index -lt 0 -or $index -ne $code.LastIndexOf($Before, [StringComparison]::Ordinal)) {
            throw "Review the Windows router patch for $Path."
        }
        [IO.File]::WriteAllText($file, $code.Replace($Before, $After))
    }

    # Fold once per rule when loading, then once per connection rather than once
    # for every candidate rule. Keep the original spelling for the observer.
    Copy-Item -LiteralPath "$PSScriptRoot/process_key_windows.go" -Destination adapter
    Copy-Item -LiteralPath "$PSScriptRoot/process_key_windows_test.go" -Destination adapter
    Replace-RouterSource 'adapter/platform.go' 'type ConnectionOwner struct {' "type ConnectionOwner struct {`n`tProcessPathKey string"
    foreach ($kind in 'name', 'path') {
        $matcher = "route/rule/rule_item_process_$kind.go"
        Replace-RouterSource $matcher 'rule.processMap[processName]' 'rule.processMap[adapter.ProcessKey(processName)]'
    }
    Replace-RouterSource 'route/rule/rule_item_process_name.go' 'filepath.Base(metadata.ProcessInfo.ProcessPath)' 'filepath.Base(metadata.ProcessInfo.ProcessPathKey)'
    Replace-RouterSource 'route/rule/rule_item_process_path.go' 'r.processMap[metadata.ProcessInfo.ProcessPath]' 'r.processMap[metadata.ProcessInfo.ProcessPathKey]'
    Replace-RouterSource 'route/process_cache.go' 'metadata.ProcessInfo = processInfo' "processInfo.ProcessPathKey = adapter.ProcessKey(processInfo.ProcessPath)`n`tmetadata.ProcessInfo = processInfo"

    # Reuse the upstream user matcher with a canonical SID. Resolve the token and
    # executable on the same process handle. Losing access never invents a user.
    $search = 'common/process/searcher_windows.go'
    $code = [IO.File]::ReadAllText((Resolve-Path $search)).Replace('path, err := getProcessPath(pid)', 'path, sid, err := getProcessPath(pid)')
    $code = $code.Replace('ProcessPath: path, UserId:', 'ProcessPath: path, UserName: sid, UserId:')
    $code = $code.Replace('getProcessPath(pid uint32) (string, error)', 'getProcessPath(pid uint32) (string, string, error)')
    $code = $code.Replace('Process", nil', 'Process", "", nil').Replace('":System", nil', '":System", "", nil').Replace('return "", err', 'return "", "", err')
    $code = $code.Replace('return windows.UTF16ToString(buf[:size]), nil', @'
    var sid string
    var token windows.Token
    if windows.OpenProcessToken(handle, windows.TOKEN_QUERY, &token) == nil {
        defer token.Close()
        if user, err := token.GetTokenUser(); err == nil {
            sid = user.User.Sid.String()
        }
    }
    return windows.UTF16ToString(buf[:size]), sid, nil
'@)
    [IO.File]::WriteAllText((Resolve-Path $search), $code)
    # A reused socket tuple must not inherit another user's decision. Give Guard
    # separate owner and path records so a filename can never become a SID.
    $path = 'route/process_cache.go'
    $code = [IO.File]::ReadAllText((Resolve-Path $path))
    $code = $code.Remove($code.IndexOf('key := processCacheKey'), $code.IndexOf('result, err := process.FindProcessInfo') - $code.IndexOf('key := processCacheKey'))
    $code = $code.Replace('r.processCache.Add(key, processCacheEntry{result: result, err: err})', '')
    $code = $code.Replace('r.logger.InfoContext(ctx, "found process path: ", processInfo.ProcessPath, ", user: ", processInfo.UserName)', @'
            r.logger.InfoContext(ctx, "found process owner: ", processInfo.UserName)
            r.logger.InfoContext(ctx, "found process path: ", processInfo.ProcessPath)
'@)
    [IO.File]::WriteAllText((Resolve-Path $path), $code)
    & "$PSScriptRoot/Observe.ps1"
    & "$PSScriptRoot/Zapret.ps1"
    $tags = 'with_gvisor,with_quic,with_dhcp,with_wireguard,with_utls'
    go test -mod=readonly -buildvcs=false ./adapter/process_key_windows.go ./adapter/process_key_windows_test.go
    if ($LASTEXITCODE) { throw 'Windows process matching tests failed.' }
    go test -mod=readonly -trimpath -buildvcs=false -tags $tags -run '^TestHappy' ./route ./common/dialer
    if ($LASTEXITCODE) { throw 'Windows router tests failed.' }
    if ($TestsOnly) { return }
    go build -mod=readonly -trimpath -buildvcs=false -tags $tags -ldflags '-s -w -buildid= -X github.com/sagernet/sing-box/constant.Version=1.14.9-happy.3' -o $out ./cmd/sing-box
    if ($LASTEXITCODE) { throw 'Windows router build failed.' }
} finally {
    Pop-Location
}
