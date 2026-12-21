# Repository instructions

## Development build and runtime validation (mandatory)

- All development builds and runtime checks must use the one canonical procedure: `powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\Start-RouterPilotDevelopment.ps1` from the repository root.
- The canonical output directory is `RouterPilot\bin\DevelopmentValidation\`. Do not create arbitrary per-stage output directories or launch a binary from another output directory.
- The script rebuilds the current working tree in Debug, stops on build failure, launches only the absolute path of the newly built executable, and verifies both the process path and a visible `RouterPilot — DEVELOPMENT` window before reporting success.
- RouterPilot uses the shared `Local\RouterPilot.SingleInstance` mutex in production and Debug. Before launch, the script reports existing `RouterPilot.exe` processes and refuses to launch if any process could own that mutex. Close the existing instance through its normal window or tray menu and verify it has exited, then rerun the script. Never silently terminate it.
- Never validate development changes against `C:\Program Files\RouterPilot\RouterPilot.exe`; never fall back to the installed executable.
- A successful build, a recent file timestamp, or a window title alone is not runtime proof. Verify the actual running process `ExecutablePath` before visual or functional validation. If the path cannot be verified, stop and report that runtime validation was not completed.
- Do not modify the production single-instance behavior or allow simultaneous installed and development instances unless shared credentials, settings, schedules, background workers, router sessions, and AdGuard sessions are first safely isolated and independently verified.

## Release notes

- Keep canonical source release notes in `docs/release-notes/`, named `v<major>.<minor>.<patch>.md` (for example, `docs/release-notes/v3.0.3.md`). Use this location for v3.0.3 and future releases.
- Update repository documentation links to the canonical source path when adding release notes.
- Downloadable release assets must retain the established release packaging filename convention. Prepare those assets from the canonical source note without renaming historical GitHub assets or changing published checksums.

## Security, router communication and data handling

- Preserve Windows DPAPI protection for saved credentials. Do not add plaintext persistence, export, logging or fallback handling for passwords, keys, tokens, cookies or sessions.
- Preserve SSH host-key and HTTPS certificate trust-on-first-use protections. Do not silently accept a changed host key or certificate, downgrade HTTPS, or bypass the established authenticated router-session and transport services.
- Router reads and mutations must remain scoped to the active router profile and context. Do not add ad-hoc SSH/RPC paths, unbounded polling, arbitrary shell commands, or router mutation without explicit owner approval and authoritative read-back where the workflow requires it.
- Keep diagnostics and activity output sanitized. Do not commit local settings, profiles, backups, diagnostics, exports, credentials, private keys or personal network data.

## Regression, packaging and release discipline

- Run the relevant regression harnesses before committing behaviour-affecting changes. Before a release, run every available harness and report actual results without treating historical results as current evidence.
- Package only from the approved committed source revision. Build fresh self-contained Windows x64 and MSI artifacts; never reuse development-validation output. Verify archive contents, executable version metadata, installer output and SHA-256 checksums before publication.
- Do not alter an existing release tag, published release, uploaded asset, checksum or Git history. Do not push, tag, package or publish without explicit owner authorisation.
- Do not stage generated binaries, release-staging output, local IDE state, diagnostic output or unrelated files. Preserve historical release notes in `docs/release-notes/`.

## Repository maintenance

- Before deleting or consolidating a file, verify project references, XAML/resource loading, runtime/dynamic use, installer inputs, harnesses, scripts and GitHub workflows. When the purpose remains uncertain, retain it and report it for owner review.
- Keep the root `AGENTS.md` as the canonical instruction source. Add a directory-specific instruction file only when a distinct, enduring workflow requires it.
- Preserve public documentation history and the established Tailscale and AdGuard Home community-tool attribution. Do not document abandoned experiments as removed features.

### Easter Eggs and Hidden Decorative Features

Optional Easter eggs and hidden decorative interactions are intentionally discovery-based features.

Do not explicitly describe or reveal these features, their activation mechanisms or their trigger conditions in README files, changelogs, rolling development logs, release notes, public documentation or promotional materials.

Use accurate, neutral descriptions when documenting associated technical improvements.

Preserve readable source code, necessary technical comments, regression tests, accessibility, security and open-source transparency.

This policy must not be used to conceal security-relevant behaviour, data collection, network activity or functional changes affecting users.
