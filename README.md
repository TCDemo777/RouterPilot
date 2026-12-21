# RouterPilot

[![Latest published release](https://img.shields.io/github/v/release/TCDemo777/RouterPilot?label=latest%20published%20release&sort=semver)](https://github.com/TCDemo777/RouterPilot/releases/latest)
[![Windows x64](https://img.shields.io/badge/platform-Windows%20x64-0078D4.svg)](https://github.com/TCDemo777/RouterPilot/releases)
[![GPL-3.0-only](https://img.shields.io/badge/license-GPL--3.0--only-blue.svg)](LICENSE)

![RouterPilot project logo](RouterPilot/Assets/RouterPilotLogo.png)

**Make home-network management understandable.**

RouterPilot is a free and open-source Windows desktop companion for managing and understanding supported GL.iNet home routers and AdGuard Home. It brings live network status, device context, Wi-Fi signal information, traffic analytics and supported management actions into one application.

> **Latest stable release:** [RouterPilot v3.0.6](https://github.com/TCDemo777/RouterPilot/releases/tag/v3.0.6). Router models and firmware expose different capabilities; review [known limitations](#compatibility-and-known-limitations).

[![Download RouterPilot v3.0.6](https://img.shields.io/badge/Download-RouterPilot%20v3.0.6-2ea44f?style=for-the-badge)](https://github.com/TCDemo777/RouterPilot/releases/tag/v3.0.6)

**Built with passion. Improved by the community.**

## RouterPilot v3.0.6 — Enhanced Privacy & Access Control

RouterPilot v3.0.6 expands optional PassLock privacy controls, improves firmware recommendation and profile-isolation reliability, refines Applications-chart readability, and strengthens the Flint 4 Development Fund refresh experience. Download the [MSI](https://github.com/TCDemo777/RouterPilot/releases/download/v3.0.6/RouterPilot-3.0.6-x64.msi), [portable ZIP](https://github.com/TCDemo777/RouterPilot/releases/download/v3.0.6/RouterPilot-v3.0.6-win-x64.zip), [SHA-256 checksums](https://github.com/TCDemo777/RouterPilot/releases/download/v3.0.6/RouterPilot-3.0.6-SHA256.txt), and [standalone release notes](https://github.com/TCDemo777/RouterPilot/releases/download/v3.0.6/RELEASE-NOTES-v3.0.6.md) from the [v3.0.6 release page](https://github.com/TCDemo777/RouterPilot/releases/tag/v3.0.6). See the [canonical v3.0.6 release notes](docs/release-notes/v3.0.6.md) for details.

Highlights include nine independently configurable PassLock areas, protected content concealment after relock, branch-aware and profile-scoped firmware presentation, clearer Applications-chart rendering, and reliable automatic or manual fundraising refreshes that retain confirmed figures during connectivity failures. These improvements preserve existing router and AdGuard Home behaviour without adding router polling or configuration writes.

## RouterPilot v3.0.3 — Security, Wi-Fi & Reliability Update

The previous release added optional PassLock privacy controls, independent AdGuard Home authentication improvements, staged wireless network editing and QR sharing, clearer radio and CPU telemetry, and a reorganized Analytics Applications view. See the [v3.0.3 release notes](docs/release-notes/v3.0.3.md) for its scope and known limitations.

## RouterPilot v3.0.2 — Reliability and Quality of Life Update

RouterPilot v3.0.2 brings improved AdGuard credential handling, a shared live traffic graph on Overview and Analytics, automatic firmware and Tailscale update checks, and reliability refinements. See [v3.0.2 release notes](docs/release-notes/v3.0.2.md) for details.

### AdGuard Home

- Improved separate-credential authentication for AdGuard Home hosted on GL.iNet routers, credential testing before saving, and secure Windows-user password persistence with show and remember controls.
- Preserved router-login authentication, connection recovery, and retained last successful statistics during temporary failures.

### Live Internet Traffic and maintenance

- Overview and Analytics share the existing traffic graph and history pipeline, with compact Overview axis presentation and the approved dashboard layout.
- Added automatic read-only firmware and Tailscale release checks after router connection and periodically while RouterPilot runs; manual checks remain available and updates are never installed automatically.
- Improved Overview stale-data warning debounce and About page navigation to the latest published release.

## What RouterPilot provides

- **Overview:** current Internet and AdGuard status, connected-device counts, router resources, Network Health, recent activity and live WAN traffic.
- **Clients & Devices:** current and remembered client inventory, search and filters, friendly names, connection classification, signal quality and a shared device-details experience with available AdGuard statistics.
- **Wi-Fi:** wireless network and radio information, a signal map using observed RSSI data, and evidence-based recommendations where supported by router telemetry.
- **Network management:** network map, DHCP leases and reservations, and discovered port-forward rules. Available management actions depend on the router's reported capabilities.
- **Analytics:** live traffic rates and supported historical WAN, device, DNS and system statistics. Coverage and reporting periods are identified by the application.
- **DNS & Protection:** one consolidated DNS Query Log, filtering controls, blocked services, protection schedules and supported AdGuard Home settings.
- **Router & System:** router overview, resource monitoring, firmware information, maintenance actions and specialist package information in Advanced.
- **Tailscale maintenance:** installed CLI, daemon binary and running daemon reporting, with independent official-release and Admon community-release checks. Updates remain explicit user actions.
- **Activity & Logs:** one searchable event timeline for application activity, notifications, maintenance and developer diagnostics, with category, severity, history and live-display filters.
- **VPN and Assigned Devices:** existing router-dependent VPN and device-assignment tools remain available; supported options vary by firmware and configuration.
- **Light and dark themes**, notification-area behaviour, protected local credentials, diagnostic redaction, and portable backups.

## RouterPilot v3.0.1 — AdGuard Connection Reliability Update

The prepared v3.0.1 maintenance release improves reliability for AdGuard Home hosted directly on GL.iNet routers. It coordinates router authentication, avoids overlapping login attempts, recovers from temporary router-side challenge rejection with bounded retries, prevents indefinite Pending status, and preserves clearly labelled stale statistics during a temporary interruption.

It continues to use the existing saved router credentials. It does not add mandatory separate AdGuard credentials, claim an AdGuard Home v1.0.2 API break, or guarantee recovery from every router-side authentication failure. See the [v3.0.1 release notes](docs/release-notes/v3.0.1.md) for the focused scope and limitations.

## What's new in RouterPilot 3.0.0

Version 3.0 is a major refinement of RouterPilot's network-management experience, with one clearer place for each daily task and more explicit reporting when router data is partial or unavailable.

### 🖥️ Overview and system status

- Reorganized the Overview around Internet, AdGuard Home and connected-device summaries.
- Brought router resources, Network Health, AdGuard statistics, live WAN traffic, attention items and recent activity into the dashboard.
- Refined the traffic and wireless information panels and removed the redundant vertical Mbps axis title from the Overview throughput chart.

### 📶 Wi-Fi and device intelligence

- Preserved the Wi-Fi radial signal map and iwinfo RSSI acquisition/fallback while making signal, band and client information easier to interpret.
- Improved the central device inventory, attachment classification, friendly-name handling and identity-safe details navigation.
- Reused the full device-details experience from Clients & Devices, Wi-Fi and Network Map entry points, including available AdGuard client statistics.
- Kept current presence distinct from remembered/offline devices and used evidence before classifying a connection as wired.

### 🌐 Network and forwarding

- Refined Network Map navigation and DHCP reservation hostname resolution.
- Combined GL.iNet and OpenWrt/LuCI forwarding discovery where supported, while distinguishing confirmed empty results from incomplete source coverage.
- Preserved independent per-rule forwarding switches and capability-aware edit actions.

### 📊 Analytics and DNS protection

- Clarified live rates versus accumulated and historical traffic statistics and kept usage scoped to available data coverage.
- Consolidated DNS monitoring into **DNS & Protection → Query Log**, retaining query history, search, filters, details and domain policy controls.
- Retained filtering, blocked services, protection schedules and AdGuard management, with automatic connection recovery for transient startup failures.

### 🔧 Tailscale maintenance

- Reports the installed CLI, installed daemon binary and running daemon as separate facts. A stopped service is shown as **Not running** without hiding the installed versions.
- Checks official stable Tailscale releases independently from the Admon community updater release. Installed update status is compared with the version the community updater can actually provide.
- Shows the installed/up-to-date confirmation separately from information that an official release is newer than the available community build. RouterPilot never starts or reinstalls Tailscale automatically.
- Corrected the Maintenance status presentation to use the existing theme-aware text style instead of an undefined resource.

### ⚙️ Router & System and Activity & Logs

- Organized router overview, system monitoring, firmware, maintenance and Advanced information, with package inventory under **Router & System → Advanced**.
- Unified application activity, notifications, maintenance and developer diagnostics in Activity & Logs with combined filters and display-only live-feed pause/resume.
- Standardized shared typography, tooltips, controls and theme-aware presentation across supported views.

### 🐛 Community feedback corrections

- Added deterministic regression coverage for current device counts, wired/wireless/unknown attachment, offline presence, DHCP names, GL.iNet/OpenWrt forwarding discovery and independent package-index/inventory states.
- Exact compatibility with the original Flint 2 / GL-MT6000 GL.iNet v4.9.1-op25 report remains unverified on that firmware/configuration.

See the [v3.0.0 release notes](docs/release-notes/v3.0.0.md) for complete details, download filenames and checksums.

### Screenshots

No sanitized v3.0 runtime screenshot files are currently available in this checkout. No mock screenshots are used; screenshots will be added after they can be captured and reviewed without exposing local network details.

## Downloads

RouterPilot v3.0.6 is available from the [latest stable release](https://github.com/TCDemo777/RouterPilot/releases/latest). Verify the downloaded MSI or ZIP with the checksum file before installing or extracting it.

- [RouterPilot-3.0.6-x64.msi](https://github.com/TCDemo777/RouterPilot/releases/download/v3.0.6/RouterPilot-3.0.6-x64.msi) — Windows Installer package.
- [RouterPilot-v3.0.6-win-x64.zip](https://github.com/TCDemo777/RouterPilot/releases/download/v3.0.6/RouterPilot-v3.0.6-win-x64.zip) — self-contained portable application.
- [RouterPilot-3.0.6-SHA256.txt](https://github.com/TCDemo777/RouterPilot/releases/download/v3.0.6/RouterPilot-3.0.6-SHA256.txt) — SHA-256 checksums for both binaries.
- [RELEASE-NOTES-v3.0.6.md](https://github.com/TCDemo777/RouterPilot/releases/download/v3.0.6/RELEASE-NOTES-v3.0.6.md) — standalone release notes.

The [v3.0.2 release](https://github.com/TCDemo777/RouterPilot/releases/tag/v3.0.2) and its historical assets remain available.

See the [v3.0.0 release notes](docs/release-notes/v3.0.0.md) for feature details and the testing scope.

## Install and get started

1. Download the [MSI installer](https://github.com/TCDemo777/RouterPilot/releases/download/v3.0.6/RouterPilot-3.0.6-x64.msi) or [portable ZIP](https://github.com/TCDemo777/RouterPilot/releases/download/v3.0.6/RouterPilot-v3.0.6-win-x64.zip).
2. Verify the download against [RouterPilot-3.0.6-SHA256.txt](https://github.com/TCDemo777/RouterPilot/releases/download/v3.0.6/RouterPilot-3.0.6-SHA256.txt).
3. Install the MSI, or extract the complete portable ZIP to a user-writable folder.
4. Start RouterPilot and add a router using its address, SSH username and password.
5. Enable secure password remembering if you want RouterPilot to reconnect on startup.
6. Use the sidebar to open the network and protection areas available for your router.

RouterPilot stores application data under `%LocalAppData%\RouterPilot`. Stored passwords are protected for the current Windows user using Windows data protection. Supported legacy files are copied from `%LocalAppData%\AdGuardTray` when a corresponding RouterPilot file does not already exist; the legacy folder is not removed. Configuration backups use `.rpb` archives, which are integrity-checked but **not encrypted**. Store backups securely.

The installer uses the existing per-machine installation convention. RouterPilot settings, credentials and schedules are stored separately from the installed program files. The v3.0.0 MSI upgrade path from v2.4.6 should be validated in an isolated Windows environment before relying on it; see the release notes for the exact validation status.

## Requirements

- Windows 10 version 2004 (build 19041) or later, or Windows 11, x64.
- A supported GL.iNet router reachable over the local network.
- SSH access enabled on the router.
- AdGuard Home installed for DNS query activity and protection management.
- Internet access for release/update checks and external resource links.

The self-contained Windows x64 release includes its .NET runtime. Building or running a framework-dependent development build requires the .NET 9 Desktop Runtime.

## Compatibility and known limitations

Router APIs and firmware capabilities differ. RouterPilot detects supported interfaces and distinguishes unavailable, unsupported, partial and unknown data where possible; it does not guarantee feature parity across all GL.iNet firmware.

- The original community report used a Flint 2 (GL-MT6000) on GL.iNet v4.9.1-op25. That exact firmware/configuration has not been independently verified for this public testing release unless separately stated in the release evidence.
- Live counts, wired/wireless classification, DHCP names and forwarding discovery depend on the current authoritative router data. Partial discovery must not be treated as a confirmed empty configuration.
- Data Statistics/DPI, package inventory/index information, some wireless radio data and some management controls are available only when the router firmware exposes the required interface and permissions.
- Package inventory and package-index availability are separate capabilities. RouterPilot does not automatically update package feeds or install, remove or upgrade packages.
- The application has not been certified against every GL.iNet model, firmware, AdGuard Home release, VPN provider or Windows configuration.

Report reproducible compatibility problems through [GitHub Issues](https://github.com/TCDemo777/RouterPilot/issues).

## Privacy and security

RouterPilot operates against the configured router and local AdGuard Home service. It does not add remote telemetry or a hosted logging service. Diagnostic and activity output is intended to be sanitized, but review exported diagnostics before sharing them. Do not attach credentials, private keys, raw backups or personal network data to public issues. See [SECURITY.md](SECURITY.md) and [THIRD_PARTY_NOTICES.txt](RouterPilot/THIRD_PARTY_NOTICES.txt).

## Build from source

```powershell
dotnet restore .\RouterPilot.sln
dotnet build .\RouterPilot.sln -c Release
dotnet publish .\RouterPilot\RouterPilot.csproj -c Release -r win-x64 --self-contained true -o .\publish\win-x64
```

For the canonical development launch and runtime verification procedure, see `scripts/Start-RouterPilotDevelopment.ps1` and [AGENTS.md](AGENTS.md). The WiX installer project is `RouterPilot.Installer` and uses WiX Toolset 7.

## Community & Support

Thank you to RouterPilot's supporters for helping the project continue to grow:

- [**@gfondeur**](https://forum.gl-inet.com/u/gfondeur) — Project contributor and supporter.
- [**@pokeefe0001**](https://forum.gl-inet.com/u/pokeefe0001) — Community feedback, testing and project supporter.

Your support helps me continue developing RouterPilot. Thank you also to the wider GL.iNet community for its feedback, suggestions and testing.

RouterPilot is a passion project, built through countless early mornings, evenings and cups of coffee. If it makes managing your network a little easier, you can optionally support my continued development through [GitHub Sponsors](https://github.com/sponsors/TCDemo777) or [Buy Me a Coffee](https://buymeacoffee.com/tcdemo777). Support is entirely optional; reporting issues, testing and sharing suggestions are appreciated too.

## License and attribution

RouterPilot is distributed under the **GNU General Public License v3.0 only (GPL-3.0-only)**. See [LICENSE](LICENSE) and [THIRD_PARTY_NOTICES.txt](RouterPilot/THIRD_PARTY_NOTICES.txt) for the complete license and required third-party attribution. The AdGuard Home updater and Tailscale updater are third-party community projects from [Admon](https://admon.me). Both updater projects are MIT licensed; see the third-party notices for details. GL.iNet, AdGuard and other product names and trademarks belong to their respective owners.
