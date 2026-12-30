# Security

Use the repository's **Security → Report a vulnerability** form for private reports. If the form is unavailable, ask for a private contact channel in an issue without posting technical details.

Include the Happy build from **Settings → Copy version**, Windows version, connection state, expected behavior and a minimal reproduction using fictional endpoints. Redact profile names, hostnames, IP addresses and anything that identifies a person or account. Never attach subscription links, tokens, keys, exported configurations, local policies, memory dumps or raw traffic captures.

Happy changes machine-wide networking. Test routing failures and recovery on an isolated Windows computer or VM with local administrator access. Keep **Happy Emergency Unlock** available. See the [recovery instructions](docs/Guide.md#recover-normal-internet-access).

### Routing control

Setup assigns control to one local interactive Windows account. Software running as that user can change routing for everyone, disable lockdown and request installation of a verified update. Treat that account and its applications as trusted for these operations. Happy’s confirmations help avoid mistakes. They do not authenticate a particular application.

Directory permissions restrict the new policy, credentials and backups to the controller, administrators and SYSTEM. Windows machine DPAPI alone cannot isolate these files between accounts. Previous shared copies in Happy Routing may still be accessible to other users. Review imported settings, including subscription sources, and rotate exposed credentials if necessary. [Migration and recovery](docs/Guide.md#local-data-and-recovery)

Release installers are unsigned. Check the SHA-256 of your download against the release notes before running it. Report an unexpected mismatch privately.
