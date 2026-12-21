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

### Easter Eggs and Hidden Decorative Features

Optional Easter eggs and hidden decorative interactions are intentionally discovery-based features.

Do not explicitly describe or reveal these features, their activation mechanisms or their trigger conditions in README files, changelogs, rolling development logs, release notes, public documentation or promotional materials.

Use accurate, neutral descriptions when documenting associated technical improvements.

Preserve readable source code, necessary technical comments, regression tests, accessibility, security and open-source transparency.

This policy must not be used to conceal security-relevant behaviour, data collection, network activity or functional changes affecting users.
