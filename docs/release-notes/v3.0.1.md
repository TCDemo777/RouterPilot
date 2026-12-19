# RouterPilot v3.0.1 — AdGuard Connection Reliability Update

RouterPilot v3.0.1 is a focused maintenance release for AdGuard Home hosted directly on supported GL.iNet routers.

## What changed

- Coordinates GL.iNet JSON-RPC session acquisition so simultaneous AdGuard consumers use one in-flight authentication attempt.
- Reuses a valid router session safely and cancels obsolete work when the active router context changes.
- Distinguishes a transient router-side challenge rejection from a confirmed login rejection. Transient failures use bounded automatic recovery; confirmed credential rejection does not trigger repeated login attempts.
- Replaces an indefinite AdGuard Pending state with explicit reconnecting, unavailable or authentication-failure presentation.
- Preserves the last successful statistics during a temporary interruption, marks them stale and records their refresh time. Statistics are cleared when the router context changes.
- Adds deterministic regression fixtures for session coordination, recovery, cancellation, compatibility parsing and stale-statistics presentation.

## Compatibility and limitations

AdGuard Home remains integrated through the existing saved GL.iNet router credentials; RouterPilot does not require separate AdGuard credentials or an external service configuration.

This release does not claim that AdGuard Home v1.0.2 introduced a breaking API change, or that it resolves every router-side authentication failure. A router may still temporarily reject an authentication challenge; RouterPilot now handles that condition more reliably. Router model, firmware and installed-service differences can still affect available capabilities.

## Release contents

- `RouterPilot-3.0.1-x64.msi` — Windows x64 installer.
- `RouterPilot-v3.0.1-win-x64.zip` — self-contained Windows x64 portable application.
- `RouterPilot-3.0.1-SHA256.txt` — SHA-256 checksums for the final binaries.

Verify a download against the checksum file before installing or extracting it.

## Validation

The maintenance regression harness covers coordinated concurrent authentication, valid session reuse, transient challenge recovery, confirmed credential rejection, router-context cancellation, legacy and v1.0 statistics response structures, genuine zero statistics and stale-statistics presentation. The production WPF application, self-contained publish and MSI are built from the same 3.0.1 source revision.

No router or AdGuard configuration changes are made by this release.
