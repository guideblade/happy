# Architecture

Happy has a desktop editor, a Windows controller, a service, and a restricted rule worker. Saved preferences and the active machine configuration have separate lifetimes. Closing the editor leaves an active session running.

## Components

| Project | Responsibility |
| --- | --- |
| `Happy.Core` | Policy model, profile parsing, list imports, rule priority and engine configuration |
| `Happy.Windows` | Windows service commands, account approvals, local app discovery and network diagnostics |
| `Happy.Desktop` | WPF shell, profile and rule editors, tools and status views |
| `RuleHost` | Validates and applies rule updates within the approved profile set |
| `Native` | Guard and Switch executables for service lifecycle, Windows filtering and approved commands |
| `Happy.Tests` | Synthetic policy checks, transport tests and loopback router scenarios |
| `installer` | Machine-wide setup, shared shortcuts, per-profile migration, runtime provisioning and desktop removal |

## From rule to connection

1. The editor serializes writes. It clones the reviewed document, validates and stores the change off the dispatcher, then publishes the resulting snapshot to the view. A writer lock and the previous document digest protect against stale edits from another session. Only the designated account and system administrators have access to the routing directory.
2. The compiled policy freezes the selected profiles, active rules, list contributions, route order, approved scope and revision. Preview and both engine configurations consume the same rules. The saved-rule lookup answers a different question from a live prediction, which also accounts for pause, protected destinations and missing identity.
3. Apply passes a document digest, target revision and expected router state over the broker pipe. No policy contents cross the command line. The controller checks them again under the configuration lock and rechecks the document at commit. RuleHost validates the previous revision, approved scope, editable region and request independently. The protected `rules.scope` file pairs the scope digest with a format version and the first editable position in each plan. Previous digest-only approvals remain readable. The worker checks the system rules in both formats. Requests exceeding 10,000 rules, 10,000 account defaults or 2 MiB use full configuration validation.
4. Guard publishes a launch identifier and increasing sequence with the active revision. Confirmation requires three distinct fresh publications for the replacement. Legacy status uses the file timestamp. Deliberate reloads preserve the original trial deadline and do not consume the crash retry budget.
5. A separately encrypted, versioned catalog supplies the server picker. The policy retains selected credentials, registration, refresh schedule and approved ping destinations. A short-lived claim coordinates fetches across sessions. A changed source, selected server or conflicting catalog generation invalidates an outstanding result. An unrelated edit can be merged. Only document changes rotate the five recovery copies.

## Control service and updates

Setup creates a protected routing directory for the confirmed account and registers RouteLockBroker. The unelevated editor checks the local pipe owner and the service process ID. The service authenticates the pipe client, rejects remote logons and checks authorization again under the configuration lock. The client can request named operations. It cannot supply an executable, installer switches, service identity or raw engine configuration. Recovery remains independently available through Guard.

An interactive helper coordinates updates with the editor in its own session. The service independently checks signed release metadata and the installed version and verifies the uploaded bytes in protected storage. Machine setup replaces the service. User backup, migration and restart belong to the original session. A failed verification leaves the current installation in place.

## Optional Zapret for Direct traffic

The editor requests a fixed machine action through the broker. Under the configuration lock, Happy verifies the pinned archive and upstream Lua file, extracts a fixed set of files into a private staging folder and verifies their hashes before switching versions. A protected marker records the enabled version. The system router independently checks the same file set before launching the helper in a child job that closes on router exit. The editor reads a short-lived status report from that router.

For public Direct TCP connections the router checks the initial TLS server name against the verified host lists and uses sing-box TLS record fragmentation on the original interface-bound socket. Certificate validation stays with the client. Only eligible Direct UDP sockets bind to reserved local ports. WinDivert filters on those ports and supported UDP destinations. If the helper fails or the reservation fills up, ordinary Direct routing remains available. The optional helper cannot select a route or override a block.

## Local server access

For outbound traffic, Windows prefers on-link routes over the tunnel defaults. Guard mirrors each physical RFC 1918 and IPv6 ULA subnet as two more specific prefixes through the live tunnel gateway. This sends new connections through normal DNS guards and account, app and destination rules. The router binds Direct sockets to a physical adapter. Guard reconciles its own routes on adapter changes and removes them on shutdown. A failed route addition leaves physical outbound lockdown in place.

While the router runs, Guard adds dynamic soft permits at the IPv4 and IPv6 WFP receive/accept layers for inbound TCP from an on-link subnet of an active physical Ethernet or Wi-Fi adapter. The connection must arrive on that adapter under the Windows Private profile. Windows Firewall can still block the listener. The exception leaves outbound lockdown, UDP and forwarding rules unchanged.

Windows can [reauthorize an incoming connection on a reply](https://learn.microsoft.com/en-us/windows/win32/fwp/ale-re-authorization). The arrival interface is empty on that check. A second receive/accept permit requires reauthorization, an empty arrival interface and the same physical adapter as the next hop. Both permits check the local interface, both endpoint addresses and the original and current Private profiles.

Windows can [classify IPv4 traffic to dual-stack sockets at the IPv6 layer](https://learn.microsoft.com/en-us/windows/win32/fwp/application-layer-enforcement--ale-). Each IPv4 subnet therefore has matching IPv4-mapped IPv6 permits for both endpoints. For example, the IPv4 prefix `192.168.1.0/24` becomes `::ffff:192.168.1.0/120`.

## Route observations

The Windows router reads the primary token SID and image path from one process handle. It uses the upstream user condition alongside the destination or executable condition. The four priority tiers are account destinations, Global destinations, account apps and Global apps. Missing identity falls back to Global rules. A path’s installation group never grants account access. Scoped updates require the account-aware router.

Windows app names and full paths use case-insensitive ordinal matching. The installed engine marker identifies routers with the required matching behavior. Upgrading the editor alone cannot change the decisions of an older running engine.

The connection banner and Logs offer a separate router update. It runs under the configuration mutex, validates both active and paused plans, and preserves the installed revision, gateways and rule scope. Pending edits stay separate. The updater verifies the service registration and the persistent IPv4, IPv6 and forwarding blocks before a service stop. The upgrade never calls the Off or rescue path. A temporary trial has only dynamic filters and is excluded.

For a disconnected installation, Happy validates the new plans before replacing files. A missing readiness marker requires repair. An empty marker means installation completed without a reviewed plan. Happy publishes the engine hash atomically after committing a reviewed configuration. Only then can the normal switch reuse it.

The controller stages verified files and persists a protected journal before replacing anything. It commits after checking the restarted router’s revision, pause state and observation header. Recovery reconstructs paths from the deployment layout and compares file hashes against the journal. It restores the previous complete generation or reports that recovery could not be verified. Emergency Unlock takes precedence. The updater never reinstalls removed filters.

The current router emits versioned records at the point of a terminal decision. Guard attaches the active revision and launch identifier. Bounded queues and a nonblocking local pipe let a slow viewer miss observations without delaying connections. Records carry sequence and loss information. The legacy parser still accepts the older diagnostic stream. The desktop preserves gaps and known revision changes, including those first observed after another session applied a policy. Historical records without a revision retain unknown attribution.

The editor checks the pipe owner and independently samples Windows TCP and UDP ownership. It groups by executable, then by PID and process start time, and keeps parent information as context. The saved app rule is shown once per executable. A separate comparison uses the effective policy, including higher-priority destination rules. Editing a rule refreshes that comparison while preserving the original decision and revision. The viewer never applies rules automatically.

The router timestamps a connection before matching it. The editor reuses a Windows socket table for up to 150 ms only if sampling began strictly after that event, using the same Windows uptime clock. Equal timestamps require a fresh lookup because sockets can open or change owners within one clock tick. The reader reuses its buffers across refreshes. A missing parent leaves the verified owner intact.

By default, observation starts on opening Logs and suspends after 15 minutes outside the section, including time minimized or in the tray. Manual mode waits for an explicit start. Always mode starts with the editor, including a tray-only launch, and overrides the saved inactivity delay. An explicit pause survives navigation and mode changes for the session. The editor stores the mode and delay together in `log-recording.txt`. File retention and marker protection are independent of the recording schedule.

The short pipe handoff queue drops the oldest entry on overflow. The timeline uses decision timestamps, with a two-minute lookbehind and up to 24 hours of scrollable history. The viewport defaults to 30 minutes and never spans more than one hour, even with unlimited file retention.

On first opening Logs or starting Always mode the editor queues a single archive read ahead of the first live append. It merges retained decisions and application boundaries with live arrivals without writing them again. Clear discards any pending read and keeps the view cleared for the session. The reader validates stored fields and skips malformed records. It uses recorded identities without querying current process owners. A restored decision keeps its original route and is compared with the current rules when viewed. Where older files have no monitor status, only the two-minute activity intervals are drawn.

Each decision contributes to the table for two minutes or until the next successful application of changed rules. The editor records a segment boundary and preserves earlier decisions for seeking. Editing alone changes only the saved-rule comparison. The graph counts distinct executable paths, then divides the fill by the share of all observed decisions for Direct and Block, including decisions with unidentified owners.

A bounded queue sends a projection of observations and application times to a single background writer. It appends JSON Lines by local hour under `%LOCALAPPDATA%\RouteLock\Logs\yyyy\MM\dd\HH.jsonl`. Each timestamp carries its offset. The files exclude rule definitions and server credentials. Update backups include recording and retention preferences and exclude the recordings themselves.

Retention defaults to one rolling hour. A pinned marker protects recordings starting 15 minutes before the selection, including future observations. Each released prefix has an independent 15-minute grace period during the session. Cleanup runs every minute while the editor is open, even while collection is paused. It validates owned files before deletion and atomically replaces partially expired hours. Keep all disables expiry. The separate Settings deletion runs on the writer queue and leaves the timeline intact.

A router path without a verified Windows owner remains grouped by that path. When neither source identifies an app, the viewer shows individual connections together without assigning them a common process. These records describe past observations and carry no process liveness information.

## Boundaries to preserve

- Direct access is explicit. A failed VPN route has no automatic Direct fallback.
- Device registration requires confirmation. The provider identifier is derived for that provider alone.
- App discovery suggests candidates. The user chooses each executable included in an exception.
- List refreshes wait in a separate encrypted inbox unless the user trusts that list. Trusted downloads pass the same policy validation and backup as a manual approval. Only an explicit apply or connection action changes live routing.
- The privileged rule worker links only the rule, update, router version and heartbeat sources from Core. Keep subscription fetching, WPF and profile parsing outside it.
- Windows service names, adapter names, protected paths, the device derivation context and named pipes retain the legacy RouteLock identifier. Changing these requires a migration.
- The build computes native and worker hashes locally. Rebuild with `scripts/Build.ps1` after changing a privileged component.
