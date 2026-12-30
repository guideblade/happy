# Releasing Happy

The Windows workflow builds and tests pull requests, pushes to `main`, version tags and manual runs. Only a matching version tag can produce a release. The default is a **draft**. The build has read-only repository access. A separate job with `contents: write` verifies the artifact checksum and creates the release without executing application code.

The release job checks that the tag still points to the object recorded before checkout and that its commit is exactly the one built on Windows. That commit must be the current tip of `refs/heads/main` or one of its ancestors. An annotated tag must point directly to the commit. A moved tag, a divergent commit or an unavailable ancestry check stops the release job. These checks also apply to drafts and installer replacements.

## First GitHub setup

- Start from the reviewed source tree. Keep the private development history, local setup files, logs, access links and user data out of a public mirror.
- Enable GitHub Actions with GitHub-hosted Windows and Linux runners and the official actions pinned in [the workflow](../.github/workflows/windows.yml). If your organization restricts token permissions, allow the release job to write repository contents.
- Enable private vulnerability reporting. Protect `main` with the **Build, test and install** check. Restrict creation, deletion and movement of `v*` tags to release maintainers.
- Create the protected `happy-updates` deployment environment in `guideblade/happy`. Allow only reviewed `v*` tags. Store `HAPPY_UPDATE_KEY` there as a single line of base64-encoded PKCS#8 DER for the P-256 release key. Keep an encrypted recovery copy offline. Never commit or print the private key. Its public SPKI must match both `UPDATE_SPKI` in the workflow and `SigningKey` in the editor. To rotate, distribute a client trusting the next key while the current key can still sign. A lost key may require a manually verified upgrade.
- The signing job uploads a second asset after GitHub sets the publication time. This workflow requires mutable releases. If immutable releases are required, change the distribution mechanism before publishing.
- Run **Actions → Windows → Run workflow** on `main` before creating a release tag. Check the job summary and test the installer artifact in a clean Windows VM. No personal tokens or provider credentials are required.

The hosted installer test verifies that a failed snapshot leaves the previous editor intact and that repair preserves settings. For a connected upgrade, confirm that the same router stays active and that the encrypted policy in the newest update snapshot matches the pre-install file.

## Local builds

Use a Windows x64 machine with the [.NET 10 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/10.0), PowerShell 7.2 or later and the Visual Studio x64 C++ build tools and Windows SDK. Run from the root.

```powershell
./scripts/Release.ps1 -Tag v1.4.0 -TestIsolated
```

The script checks the version, downloads the exact engine archives and signed setup dependencies, compiles the native helpers and editor, runs the test suite and produces `artifacts/builds/<build>/release/Happy-Setup-1.4.0-x64.exe`. The test switch also compiles a disposable version that installs files and shortcuts in the build directory, skips Windows app registration, tests a second installation, then uninstalls. The hosted Windows job exercises the actual release executable in a fresh runner.

For an offline build use `-ArchiveDirectory` with the four original downloads from [Get-Engines.ps1](../scripts/Get-Engines.ps1) and [Get-SetupTools.ps1](../scripts/Get-SetupTools.ps1). Keep their filenames. First populate the Go module cache and toolchain with an online build or retain the verified Happy router in `artifacts/engines`. The Windows router is built from the checked Go module by [its build script](../src/Router/Build.ps1) using Go 1.26.12. Check the rebuilt executable against the SHA-256 pinned by Build.ps1. Only the original signed Microsoft runtime package enters the installer. The compiler is extracted in portable mode under `artifacts/tools`.

## In-app updates

The editor first reads the exact `guideblade/happy/releases/latest` redirect. For a newer version it downloads `Happy-update.json` from that release. The envelope contains base64 `payload` and `signature` fields. The signature covers the exact payload bytes using ECDSA P-256, SHA-256 and DER encoding. The payload binds the stable release, installer URL, size, digest, timestamps, urgency, commit and tag object to the main branch tip verified by the workflow.

The editor checks that the live tag and main tip still match using GitHub's HTTPS ref advertisement. When main has advanced, or the redirect or refs are unavailable, the REST path must independently confirm the release and ancestry. A missing or invalid signature cannot authorize an in-app update. An automatic check that encounters a missing asset retries once after five minutes before returning to hourly failure checks. Explicit downloads and all launches recheck the release. Earlier editors use their existing API checks and ignore the extra file.

The workflow publishes an approved release as soon as its checks pass. By default, Happy waits **one hour** before downloading or installing the update. The clock starts at the latest of release publication, installer upload and the installer asset’s last modification on GitHub. Replacing an installer starts a new waiting period. An urgent annotation skips only this delay. Update preferences, verification, Windows approval and manual installation for major versions still apply.

Until the release is eligible, checks return the same result as an up-to-date installation. Automatic modes can schedule a fresh check at the deadline. Manual mode waits for another request. All eligible updates use the same presentation regardless of the tag annotation.

Early updates skip the one-hour wait for everyone on the PC. Changing this setting requires Windows administrator approval. It starts off, survives upgrades and is removed on uninstall. Happy reads the shared setting for manual and scheduled checks and verifies eligibility again before download and installation. Each user keeps their chosen update mode.

Test updating a previous version both while connected and from the tray. Setup updates the shared editor under Program Files and asks for Windows approval. Check that a normal launch retires the old copy and shortcuts for the current account and that other users keep their settings. It must leave the active router and its recovery path available.

Before promoting a new version, compare the previous published installer digest and both Windows helper digests against the hosted Windows job summary or verified installer. The release notes include all three values starting with 1.3.0. After checking the control protocol, add the prior compatible version and its digests to `Machine.PublishedRouters`. Keep local builds separate. Never accept an unverified binary or trust network metadata inside the running app. A protocol change requires a migration path. Check control access, rule application and recovery against the previous router in a VM.

When the installed editor is 1.3.0 or later, PowerShell 7.5 or later can request a normal exit with `./scripts/Install.ps1 -Setup <installer> -ConfirmExit -Launch`. Finish edits first. The editor asks for confirmation in its own Windows session. If the request expires, is cancelled or finds a busy editor, Setup stays closed. Older versions require **Exit Happy** in the tray. Close the editor in any other Windows sessions before installation.

### One-prompt acceptance checks

Use disposable Windows VMs with normal UAC settings. Record the account and UAC count for each action. Keep an administrator available locally.

1. Test a clean install and an upgrade from a connected 1.3.2 PC. Supply different administrator credentials for a standard interactive user. Confirm exactly one UAC request, verify the displayed controller and consent to import only after reviewing the old settings. Decline enrollment in a separate run and verify the old installation still works.
2. Run `Happy.exe --check-installed` as the controller. Connect, pause, resume, test and keep, change servers, apply Direct and Block rules, clear the address cache while disconnected, update the router and exercise every Zapret action. Repeat after reboot. Count zero UAC prompts for these operations.
3. Check that another account cannot access the new routing directory, request operations or substitute a changed policy. Revoke access during a pending request. Check that later commands are denied, that the current VPN stays active and that an explicit Emergency Unlock remains available with the broker disabled.
4. In an isolated test environment, install a second, newer signed build through the app. Check the original user and tray state, the new broker process and continued routing. Test cancellation, a busy second session, tampered installers, an interrupted transfer and an unavailable signing manifest. No failed verification may start Setup or silently fall back to elevation.
5. Switch off, exit and uninstall. Check that both broker and legacy switch grants are gone. Reinstall from the same account and verify that the saved configuration is intact.

### Router recovery

In a disposable Windows VM, interrupt the router update after each replacement and before confirmation. Restart and verify the executable hashes, both plans, the approved scope, pause state and advancing status. Repeat after Emergency Unlock and verify protection remains off. Apply twice during a trial and verify the original deadline. Use two interactive Windows sessions to check that a save during review requires fresh review and a busy editor blocks replacement. Include a standard account that elevates with a different administrator’s credentials.

## Reviewing a Zapret update

Review the Flowseal archive, the matching upstream Zapret 2 script, the WinDivert signature, the file list and the fixed profiles together. Give each changed package a distinct version. Update the pins in [ZapretPackage.cs](../src/Happy.Core/ZapretPackage.cs) and the notices in [ThirdParty.md](ThirdParty.md). Rebuild the router, verify its new digest and check the previous router upgrade path. Keep the optional download outside Setup.

In a disposable Windows VM, check administrator cancellation, a failed download, a driver startup failure, recovery, automatic strategy selection on a supported network and removal. Verify Direct traffic while VPNs are running and paused. Verify VPN, Block, local traffic and unrelated sockets stay outside the filter. Confirm the helper exits on router termination and a disabled installation stays disabled through an upgrade.

## Release checklist

1. Set the three-part version in [Directory.Build.props](../Directory.Build.props). Prepend a block in [ReleaseNotes.cs](../src/Happy.Desktop/ReleaseNotes.cs) and translate it in [Russian.json](../src/Happy.Desktop/Russian.json). Keep previous releases for users who skip versions. Update the download example and review the bundled engine notices, source links, runtime patch version, hashes and signatures.
2. Verify a clean install on Windows without the .NET 10 Desktop Runtime. Check English and Russian, shortcuts, first route, cancellation of elevation, repair and removal. In a disposable VM, verify the optional trial, reconnect after reboot and emergency unlock. Hosted tests use loopback networking and never enable the router.
3. Select the reviewed commit on `main` and create the matching tag (for example `v1.4.0`). A lightweight tag or a manual run on the tag creates a draft. To publish after successful checks, push an annotated tag with the exact one-line message `Publish Happy 1.4.0`. Use `Publish Happy 1.4.0 urgent` only when the update should skip the one-hour wait. Substitute the exact project version in both cases. Extra text, spaces or lines invalidate the publication message. The release title and notes cannot mark an update urgent.
4. Check **Sign published update details**. If this job fails after publication, use **Re-run failed jobs** to retry signing without rebuilding or recreating the release. Verify the two assets, the installer and `Happy-update.json`. Compare the hash in the notes with `Get-FileHash .\Happy-Setup-1.4.0-x64.exe` on the downloaded asset. A separate local rebuild can differ. GitHub supplies its own source links.
5. Keep drafts for review. Manually promoting a draft skips signing and leaves 1.3.2 and newer editors unable to update automatically. Use the reviewed publication flow for distribution. The installer itself is unsigned. An ordinary duplicate release fails.

During pre-launch review only, an explicitly approved replacement uses the annotated tag message `Replace Happy 1.4.0 <sha256>`. Supply the exact version and the current installer's lowercase SHA-256. The existing release must be stable, mutable and contain only the expected installer and optional manifest. The workflow checks this digest, verifies the new upload, rechecks the tag and `main`, removes the previous manifest and signs the replacement. Anyone who already downloaded the previous file will have a different checksum. Keep announced release tags fixed and use a new version for each later change.

To withdraw a release, remove its signed manifest first, then withdraw the release. Removing or replacing just the installer leaves the old manifest authorizing an already cached copy. Verify that the latest public link and the release assets reflect the withdrawal.

If a dependency changes, update its published digest and the documentation together. A checksum mismatch stops the build. Never copy an executable from a user's installed application into a release.
