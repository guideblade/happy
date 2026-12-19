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
| `installer` | Per-user Windows setup, shortcuts, runtime provisioning and desktop removal |

## From rule to connection

1. The editor validates a copy of the policy and saves it with Windows user-scoped data protection.
2. The core filters personal rules by their custom group or, for unassigned rules, their automatic route group. Only enabled personal rules can override enabled subscriptions. Personal domains cover their whole subtree. An exact host covers only that host. The preview, revision, rule update and engine configuration all use the same effective rules.
3. Applying the saved settings generates active and paused configurations. The controller validates both before asking Windows to activate them. For a live replacement it checks for a sustained match on the new revision and connection mode. A failed reload triggers an attempt to restore the previous configuration and rule permissions.
4. When rule access is approved, the worker accepts a bounded routing update. It checks the approved scope and the previous revision. A rules-only change cannot supply new VPN credentials or executables.
5. The desktop reads service status and compares the active revision with the saved one. Group labels and pending list updates do not change routing. After a provider refresh, the latest catalog drives the picker. A single saved baseline preserves the original revision and the router’s approved ping destinations until the user changes servers. The rule worker keeps enforcing its existing approval boundary.

## Boundaries to preserve

- Direct access is explicit. A failed VPN route has no automatic Direct fallback.
- Device registration requires confirmation. The provider identifier is derived for that provider alone.
- App discovery suggests candidates. The user chooses each executable included in an exception.
- List refreshes wait in a separate encrypted inbox unless the user trusts that list. Trusted downloads pass the same policy validation and backup as a manual approval. Only an explicit apply or connection action changes live routing.
- The privileged rule worker links only the rule and update source files. Keep subscription fetching, WPF and profile parsing outside it.
- Windows service names, adapter names, protected paths, the device derivation context and named pipes retain the legacy RouteLock identifier. Changing these requires a migration.
- The build computes native and worker hashes locally. Rebuild with `scripts/Build.ps1` after changing a privileged component.
