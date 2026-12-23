RouterPilot Installer project

Expected repository layout:

  RouterPilot.sln
  RouterPilot\
  RouterPilot.Installer\
  scripts\Start-RouterPilotDevelopment.ps1

Use the canonical development script for development build and runtime validation:

  powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\Start-RouterPilotDevelopment.ps1

For release packaging, build the installer project from the approved committed
source revision. The installer project performs its own self-contained
win-x64 publish into its ignored intermediate directory:

  dotnet build .\RouterPilot.Installer\RouterPilot.Installer.wixproj -c Release -p:Platform=x64

Expected v3.0.7 MSI output name:

  RouterPilot-3.0.7-x64.msi

Canonical source release notes:

  docs/release-notes/v3.0.7.md

Do not commit bin, obj, publish, or release-staging output folders. Generate
the portable ZIP, release-note copy and SHA-256 manifest from the same source
revision as the MSI.
