# Keep the optional Direct helper inside the existing router job. The caller
# verifies the source archive before applying these exact, single-match edits.
& "$PSScriptRoot/ZapretPins.ps1"
foreach ($name in 'zapret_hosts_windows.go','zapret_hosts_windows_test.go','zapret_windows.go','zapret_windows_test.go','zapret_profile_windows.go','zapret_profile_windows_test.go') {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot $name) -Destination route
}
foreach ($name in 'direct_tls_windows.go','direct_tls_windows_test.go','direct_ports_windows.go','direct_ports_windows_test.go') {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot $name) -Destination common/dialer
}

# TCP stays on the established Direct socket. Wrap only the final application connection.
Replace-RouterSource 'route/conn.go' 'if metadata.TLSFragment || metadata.TLSRecordFragment {' "remoteConn = dialer.HappyDirectTLS(ctx, remoteConn, &metadata)`n`tif metadata.TLSFragment || metadata.TLSRecordFragment {"

# Never hand a reserved UDP socket to the multi-destination packet listener.
Replace-RouterSource 'route/conn.go' 'if metadata.UDPConnect {' "if dialer.HappyDirectUDP(&metadata) {`n`t`tmetadata.UDPConnect = true`n`t}`n`tif metadata.UDPConnect {"

# Apply the association on a private copy after DNS and interface selection.
foreach ($family in '4', '6') {
    Replace-RouterSource 'common/dialer/default.go' "d.udpDialer$family.DialContext(ctx, network, address.String())" "happyDialContext(ctx, &d.udpDialer$family, network, address)"
}
Replace-RouterSource 'common/dialer/default_parallel_interface.go' 'd.dialer.DialContext(ctx, network, destination.String())' 'happyDialContext(ctx, &d.dialer, network, destination)'
