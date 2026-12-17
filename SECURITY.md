# Security

Use the repository's **Security → Report a vulnerability** form for private reports. If the form is unavailable, ask for a private contact channel in an issue without posting technical details.

Include the Happy build from **Settings → Copy version**, Windows version, connection state, expected behavior and a minimal reproduction using fictional endpoints. Redact profile names, hostnames, IP addresses and anything that identifies a person or account. Never attach subscription links, tokens, keys, exported configurations, local policies, memory dumps or raw traffic captures.

Happy changes machine-wide networking. Test routing failures and recovery on an isolated Windows computer or VM with local administrator access. Keep **Happy Emergency Unlock** available. See the [recovery instructions](docs/Guide.md#recover-normal-internet-access).

Release installers are unsigned. Check the SHA-256 of your download against the release notes before running it. Report an unexpected mismatch privately.
