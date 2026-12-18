# RouterPilot v3.0.2 — Reliability and Quality of Life Update

RouterPilot v3.0.2 is a Windows x64 maintenance release. Router APIs and firmware capabilities vary; the improvements below do not guarantee identical behavior on every router, firmware, AdGuard Home installation or Windows configuration.

## AdGuard Home authentication and credentials

- Improves authentication with separate AdGuard Home credentials when AdGuard Home is hosted directly on a GL.iNet router.
- Improves credential handling and connection testing before settings are saved.
- Adds secure password persistence protected for the current Windows user, password reveal controls, and an independent remember-password preference.
- Preserves router-login credential authentication, existing connection recovery, router-profile isolation and the last successful statistics during temporary connection failures.
- Does not require separate AdGuard credentials; the appropriate authentication mode remains selectable.

## Live Internet Traffic

- Overview and Analytics use the shared traffic history and graph implementation.
- Corrects Overview rolling-history scrolling and uses the same genuine download and upload samples as Analytics.
- Adds compact Overview axis presentation while preserving Analytics axis behavior and the approved Overview card layout.
- Improves download and upload typography and refines the Received, Sent and Latency summary.

## Automatic update checks

- Adds automatic, read-only firmware and Tailscale update checks after a successful router connection and periodically while RouterPilot is running.
- Preserves manual update checks and distinguishes official stable Tailscale releases from the Admon community updater release channel.
- Update checks do not install updates or change router configuration automatically.

## Reliability and quality of life

- Debounces transient Overview stale-data warnings and clears warnings when data recovers.
- Updates About page release navigation to the latest published stable release.
- Removes duplicate using directives reported by the compiler.
- Corrects ActivityLogHarness dependency resolution by referencing the application project rather than copying binaries from a shared output folder.
- Includes regression coverage for authentication recovery, router context, data statistics, Network Health, Port Forwarding, activity filters, client navigation, plugin actions, VPN local coordination, and maintenance checks.

## Validation and compatibility

The release preparation validation reports successful Debug and Release builds with zero compiler warnings and errors and passing regression harnesses. Live router features depend on supported router APIs, firmware, permissions and available services. No universal compatibility claim is made. Review the project README and issue tracker for known limitations and configuration-specific reports.

## Installation and data

The MSI retains the existing per-machine installation and upgrade configuration. Application settings and credentials remain separate from program files; remembered passwords continue to use Windows user-specific protection. Configuration backups are not encrypted and should be stored securely.

The About page's “View Latest Release” link opens the latest published stable release.

RouterPilot is distributed under GPL-3.0-only. Supporter acknowledgements, optional donation links and third-party notices remain in the application and repository.
