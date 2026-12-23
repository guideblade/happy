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

1. The editor validates a copy of the shared policy and uses Windows machine-scoped data protection. All local Windows users can read and edit it. A stale editor must refresh before saving.
2. The core filters personal rules by their custom group or, for unassigned rules, their automatic route group. Only enabled personal rules can override enabled subscriptions. Personal domains cover their whole subtree. An exact host covers only that host. The preview, revision, rule update and engine configuration all use the same effective rules.
3. Applying the saved settings generates active and paused configurations. The controller validates both before asking Windows to activate them. For a live replacement it checks for a sustained match on the new revision and connection mode. A failed reload triggers an attempt to restore the previous configuration and rule permissions.
4. When rule access is approved, the worker accepts a bounded routing update. It checks the approved scope and the previous revision. A rules-only change cannot supply new VPN credentials or executables.
5. The desktop reads service status and compares the active revision with the saved one. Group labels and pending list updates do not change routing. After a provider refresh, the latest catalog drives the picker. A single saved baseline preserves the original revision and the router’s approved ping destinations until the user changes servers. The rule worker keeps enforcing its existing approval boundary.

## Route observations

The Windows router reads the primary token SID and image path from one process handle. It uses the upstream user condition alongside the destination or executable condition. The four priority tiers are account destinations, Global destinations, account apps and Global apps. Missing identity falls back to Global rules. A path’s installation group never grants account access. Scoped updates require the account-aware router.

Guard pairs separate owner and path records by flow and appends an optional validated account SID to a decision. The reader accepts legacy records. It uses a verified socket owner first and only fills a missing account from the router for a matching path. Saved rows retain their original SIDs.

When an older router lacks the observation stream, Logs offers a separate Windows-approved update. It runs under the configuration mutex, validates both active and paused plans, and preserves the installed revision, gateways and rule scope. It verifies the service registration and the persistent IPv4, IPv6 and forwarding blocks before a service stop. The upgrade never calls the Off or rescue path. A temporary trial has only dynamic filters and is excluded.

The controller stages the verified service image, account SID and encrypted plans before stopping the service. It checks the restarted router’s revision, pause state and observation header. If verification fails, it attempts to restore the previous files and start the previous router with the filters still in place. Emergency Unlock takes precedence. The updater never reinstalls removed filters.

Guard drains the router’s diagnostics on a separate thread. While a viewer is attached, it correlates tunnel connection IDs, source and destination addresses, recovered hostnames, process paths and final route or reject actions. The parser ignores local probes, intermediate resolution and DNS handling. A bounded, nonblocking, read-only local pipe carries the selected fields and the active revision to the account that provisioned the observer. A slow or missing reader can lose observations without holding up the router.

The editor checks the pipe owner and independently samples Windows TCP and UDP ownership. It groups by executable, then by PID and process start time, and keeps parent information as context. The saved app rule is shown once per executable. A separate comparison uses the effective policy, including higher-priority destination rules. Editing a rule refreshes that comparison while preserving the original decision and revision. The viewer never applies rules automatically.

Guard timestamps each connection at its first inbound event. The editor reuses a Windows socket table for up to 150 ms only if sampling began strictly after that event, using the same Windows uptime clock. Equal timestamps require a fresh lookup because sockets can open or change owners within one clock tick. The reader reuses its buffers across refreshes. A missing parent leaves the verified owner intact.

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
- The privileged rule worker links only the rule and update source files. Keep subscription fetching, WPF and profile parsing outside it.
- Windows service names, adapter names, protected paths, the device derivation context and named pipes retain the legacy RouteLock identifier. Changing these requires a migration.
- The build computes native and worker hashes locally. Rebuild with `scripts/Build.ps1` after changing a privileged component.
