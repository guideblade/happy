#Requires -Version 7.2
[CmdletBinding()]
param([Parameter(Mandatory)][string]$OutputFile)
$ErrorActionPreference = 'Stop'
$out = [IO.Path]::GetFullPath($OutputFile, $PWD.Path)
$work = Join-Path $PSScriptRoot "../../artifacts/router-$([guid]::NewGuid().ToString('N'))"
$version = 'v1.14.9'
$env:GOTOOLCHAIN = 'go1.26.12'
$env:GOPROXY = 'https://proxy.golang.org'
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
    go build -mod=readonly -trimpath -buildvcs=false -tags 'with_gvisor,with_quic,with_dhcp,with_wireguard,with_utls' -ldflags '-s -w -buildid= -X github.com/sagernet/sing-box/constant.Version=1.14.9-happy.1' -o $out ./cmd/sing-box
    if ($LASTEXITCODE) { throw 'Windows router build failed.' }
} finally {
    Pop-Location
}
