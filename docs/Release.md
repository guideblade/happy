# Releasing Happy

The Windows workflow builds and tests pull requests, pushes to `main`, version tags and manual runs. Only a matching version tag can produce a release. The default is a **draft**. An annotated tag with an explicit publication message can publish the release after all checks pass. The build has read-only repository access. A separate job with `contents: write` verifies the artifact checksum and creates the release without executing application code.

## First GitHub setup

- Start from the reviewed source tree. Keep the private development history, local setup files, logs, access links and user data out of a public mirror.
- Enable GitHub Actions with GitHub-hosted Windows and Linux runners and the official actions pinned in [the workflow](../.github/workflows/windows.yml). If your organization restricts token permissions, allow the release job to write repository contents.
- Enable private vulnerability reporting. Protect `main` with the **Build, test and install** check. Restrict creation, deletion and movement of `v*` tags to release maintainers.
- Run **Actions → Windows → Run workflow** on `main` before creating a release tag. Check the job summary and test the installer artifact in a clean Windows VM. No personal tokens or provider credentials are required.

The hosted installer test verifies that a failed snapshot leaves the previous editor intact and that repair preserves settings. For a connected upgrade, confirm that the same router stays active and that the encrypted policy in the newest update snapshot matches the pre-install file.

## Local builds

Use a Windows x64 machine with the [.NET 10 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/10.0), PowerShell 7.2 or later and the Visual Studio x64 C++ build tools and Windows SDK. Run from the root.

```powershell
./scripts/Release.ps1 -Tag v1.1.0 -TestIsolated
```

The script checks the version, downloads the exact engine archives and signed setup dependencies, compiles the native helpers and editor, runs the test suite and produces `artifacts/builds/<build>/release/Happy-Setup-1.1.0-x64.exe`. The test switch also compiles a disposable version that installs files and shortcuts in the build directory, skips Windows app registration, tests a second installation, then uninstalls. The hosted Windows job exercises the actual release executable in a fresh runner.

For an offline build use `-ArchiveDirectory` with the four original downloads from [Get-Engines.ps1](../scripts/Get-Engines.ps1) and [Get-SetupTools.ps1](../scripts/Get-SetupTools.ps1). Keep their filenames. Only the original signed Microsoft runtime package enters the installer. The compiler is extracted in portable mode under `artifacts/tools`.

## In-app updates

The editor checks the latest stable release in `guideblade/happy`. Keep the canonical tag and installer filename and the GitHub asset digest. Test updating a previous version both while connected and from the tray. A major version must wait for manual download and installation. The installer updates the per-user files only. It must leave the active router and its recovery path available.

Review the previous build's Guard.exe and Switch.exe SHA-256 values in the Windows job summary whenever a native binary or toolchain changes. Preserve compatible hashes in `Machine.cs` after verifying the protocol and integrity of the prior build. If the protocol changes, provide a migration path before releasing. Check control access, rule application and recovery against the previous router in a VM.

## Release checklist

1. Set the three-part version in [Directory.Build.props](../Directory.Build.props). Prepend a block in [ReleaseNotes.cs](../src/Happy.Desktop/ReleaseNotes.cs) and translate it in [Russian.json](../src/Happy.Desktop/Russian.json). Keep previous releases for users who skip versions. Update the download example and review the bundled engine notices, source links, runtime patch version, hashes and signatures.
2. Verify a clean install on Windows without the .NET 10 Desktop Runtime. Check English and Russian, shortcuts, first route, cancellation of elevation, repair and removal. In a disposable VM, verify the optional trial, reconnect after reboot and emergency unlock. Hosted tests use loopback networking and never enable the router.
3. Select the reviewed commit and create the matching tag (for example `v1.1.0`). A lightweight tag or a manual run on the tag creates a draft. To publish immediately after successful checks, push an annotated tag whose entire message is `Publish Happy 1.1.0`, substituting the exact project version. Keep announced release tags fixed.
4. Open **Releases** and verify that the only uploaded asset is the installer. Compare the hash in the notes with `Get-FileHash .\Happy-Setup-1.1.0-x64.exe` on the downloaded asset. A separate local rebuild can differ. GitHub supplies its own source links.
5. For a draft, finish the release notes and publish after review. The installer is unsigned. An ordinary duplicate release fails.

During pre-launch review only, an explicitly approved replacement uses the annotated tag message `Replace Happy 1.0.0 <sha256>`. Supply the current installer's lowercase SHA-256. The workflow checks this digest, verifies the new upload before changing the download link, and updates the release notes. Anyone who already downloaded the previous file will have a different checksum. Once the release is announced, use a new version for each change.

If a dependency changes, update its published digest and the documentation together. A checksum mismatch stops the build. Never copy an executable from a user's installed application into a release.
