# Repository instructions

## Development build and runtime validation (mandatory)

- All development builds and runtime checks must use the one canonical procedure: `powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\Start-RouterPilotDevelopment.ps1` from the repository root.
- The canonical output directory is `RouterPilot\bin\DevelopmentValidation\`. Do not create arbitrary per-stage output directories or launch a binary from another output directory.
- The script rebuilds the current working tree in Debug, stops on build failure, launches only the absolute path of the newly built executable, and verifies both the process path and a visible `RouterPilot — DEVELOPMENT` window before reporting success.
- RouterPilot uses the shared `Local\RouterPilot.SingleInstance` mutex in production and Debug. Before launch, the script reports existing `RouterPilot.exe` processes and refuses to launch if any process could own that mutex. Close the existing instance through its normal window or tray menu and verify it has exited, then rerun the script. Never silently terminate it.
- Never validate development changes against `C:\Program Files\RouterPilot\RouterPilot.exe`; never fall back to the installed executable.
- A successful build, a recent file timestamp, or a window title alone is not runtime proof. Verify the actual running process `ExecutablePath` before visual or functional validation. If the path cannot be verified, stop and report that runtime validation was not completed.
- Do not modify the production single-instance behavior or allow simultaneous installed and development instances unless shared credentials, settings, schedules, background workers, router sessions, and AdGuard sessions are first safely isolated and independently verified.
