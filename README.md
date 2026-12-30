<p align="center">
  <img src="src/Happy.Desktop/Branding/Happy.svg" width="80" alt="Happy">
</p>

# Happy

A Windows desktop app for routing different apps, domains and IP ranges through different VPNs.

**Windows x64 · .NET 10 · [MIT](LICENSE)**

## Get started

**Use Happy on a PC where you trust every Windows user.** All accounts can read VPN credentials and edit the same routes and rules. When upgrading from separate account settings, run Setup from the account that owns the active configuration. [Sharing and recovery](docs/Guide.md#local-data-and-recovery)

1. Download [Happy Setup for Windows x64](https://github.com/guideblade/happy/releases/latest) and run `Happy-Setup-1.3.2-x64.exe`.
2. Start Happy. On **Home**, choose **Add route** for a VPN. To use rules without a VPN, choose **Routing rules → Global → Default → Direct**. Direct uses your regular internet connection and exposes your public IP address.

**Settings → Updates** checks GitHub at startup and daily. Happy offers verified stable updates from `main`. Automatic downloads and installation are optional. Your VPN stays connected during editor updates. If you updated while connected, choose **Update router** in the banner or **Logs** to enable [local server access](docs/Guide.md#reach-a-local-server-from-another-device). The router restart briefly interrupts connections. [Installation and recovery](docs/Guide.md#install-update-or-remove-happy)

## How it works

| Match | Route |
| --- | --- |
| `portal.example.org` | Work VPN |
| Other subdomains of `example.org` | Second VPN |
| One selected application | Direct |
| `192.0.2.0/24` | Block |
| Everything else | Account default, inherited from Global unless overridden |

- **Routes** accept a VLESS link, a supported JSON configuration, a single-peer WireGuard file, or a provider subscription. If a server stops working, [review recovery options](docs/Guide.md#recover-a-subscription-route) and choose whether to switch.
- **Rules** match exact hosts, domain suffixes, IP addresses, CIDRs and executable paths. Override a shared rule or the default route for a Windows account. Choose **Use Global** to restore inheritance.
- **[Logs](docs/Guide.md#logs)** shows the router’s decisions for new connections. Expand an app to inspect its processes or select its rule to edit it.
- **Tools** includes a live HTTPS check through a selected VPN and an on-demand public IP lookup.

## Before switching on

Locate **Happy Emergency Unlock** in Start before enabling persistent protection.

Connecting changes networking for the whole PC. Start with the optional two-minute test on a PC you can access locally.

Read the [Windows guide](docs/Guide.md) for setup, recovery, data handling and routing limitations.

## Build

Use Windows x64 with PowerShell 7.2 or newer, Go with toolchain downloads enabled, the .NET 10 SDK, MSVC with the x64 C++ workload and the Windows SDK. Visual Studio Build Tools are sufficient.

For the tested Windows installer, run this from the repository root.

```powershell
./scripts/Release.ps1 -TestIsolated
```

This downloads pinned dependencies, builds the native and .NET components, runs the tests, then checks installation and removal in an isolated folder. The release directory contains a single Windows installer. See the [release guide](docs/Release.md) for offline builds, GitHub Actions and the tag process.

For development, run `./scripts/Get-Engines.ps1` followed by `./scripts/Build.ps1`. Open `Happy.slnx` after that first build. See [architecture](docs/Architecture.md) and [contributing](CONTRIBUTING.md).

## Licensing

Happy’s own code is available under the [MIT license](LICENSE). Bundled components have [separate licenses and source links](docs/ThirdParty.md). Read the [security reporting guide](SECURITY.md) before sharing a bug report.
