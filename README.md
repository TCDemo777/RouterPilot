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

## What's New in v3.0.6

- Nine independently configurable PassLock protection options, with stronger relocking and protected navigation.
- Branch-aware firmware recommendations that avoid incompatible cross-branch suggestions.
- Firmware result, notification and cache isolation between saved router profiles, including profiles that share a management address.
- Clearer Analytics and Applications chart layout, labels, gridlines and theme presentation.
- More reliable Flint 4 Development Fund refresh, manual refresh and offline-fallback behaviour.
- General reliability, accessibility and interface refinements.

See the [v3.0.6 release notes](docs/release-notes/v3.0.6.md) for details, or browse the [full release history](https://github.com/TCDemo777/RouterPilot/releases).

## What RouterPilot provides

- **Overview:** current Internet and AdGuard status, connected-device counts, router resources, Network Health, recent activity and live WAN traffic.
- **Clients & Devices:** current and remembered client inventory, search and filters, friendly names, connection classification, signal quality and a shared device-details experience with available AdGuard statistics.
- **Wi-Fi:** wireless network and radio information, a signal map using observed RSSI data, and evidence-based recommendations where supported by router telemetry.
- **Network management:** network map, DHCP leases and reservations, and discovered port-forward rules. Available management actions depend on the router's reported capabilities.
- **Analytics:** live traffic rates and supported historical WAN, device, DNS and system statistics. Coverage and reporting periods are identified by the application.
- **DNS & Protection:** one consolidated DNS Query Log, filtering controls, blocked services, protection schedules and supported AdGuard Home settings.
- **Router & System:** router overview; consolidated Connectivity (Ethernet Ports and Wi-Fi), Internet & DNS (Multi-WAN and DNS), and System (monitoring, storage, sharing, logs and packages) pages; SQM and firmware remain available.
- **Tailscale maintenance:** installed CLI, daemon binary and running daemon reporting, with independent official-release and Admon community-release checks. Updates remain explicit user actions.
- **Activity & Logs:** one searchable event timeline for application activity, notifications, maintenance and developer diagnostics, with category, severity, history and live-display filters.
- **VPN and Assigned Devices:** existing router-dependent VPN and device-assignment tools remain available; supported options vary by firmware and configuration.
- **Light and dark themes**, notification-area behaviour, protected local credentials, diagnostic redaction, and portable backups.

## Downloads

RouterPilot v3.0.6 is available from the [latest stable release](https://github.com/TCDemo777/RouterPilot/releases/latest). Verify the downloaded MSI or ZIP with the checksum file before installing or extracting it.

- [RouterPilot-3.0.6-x64.msi](https://github.com/TCDemo777/RouterPilot/releases/download/v3.0.6/RouterPilot-3.0.6-x64.msi) — Windows Installer package.
- [RouterPilot-v3.0.6-win-x64.zip](https://github.com/TCDemo777/RouterPilot/releases/download/v3.0.6/RouterPilot-v3.0.6-win-x64.zip) — self-contained portable application.
- [RouterPilot-3.0.6-SHA256.txt](https://github.com/TCDemo777/RouterPilot/releases/download/v3.0.6/RouterPilot-3.0.6-SHA256.txt) — SHA-256 checksums for both binaries.
- [RELEASE-NOTES-v3.0.6.md](https://github.com/TCDemo777/RouterPilot/releases/download/v3.0.6/RELEASE-NOTES-v3.0.6.md) — standalone release notes.

## Install and get started

1. Download the MSI installer or portable ZIP listed above.
2. Verify the download against the SHA-256 checksum file listed above.
3. Install the MSI, or extract the complete portable ZIP to a user-writable folder.
4. Start RouterPilot and add a router using its address, SSH username and password.
5. Enable secure password remembering if you want RouterPilot to reconnect on startup.
6. Use the sidebar to open the network and protection areas available for your router.

RouterPilot stores application data under `%LocalAppData%\RouterPilot`. Stored passwords are protected for the current Windows user using Windows data protection. Supported legacy files are copied from `%LocalAppData%\AdGuardTray` when a corresponding RouterPilot file does not already exist; the legacy folder is not removed. Configuration backups use `.rpb` archives, which are integrity-checked but **not encrypted**. Store backups securely.

The installer uses the existing per-machine installation convention. RouterPilot settings, credentials and schedules are stored separately from installed program files.

## Requirements

- Windows 10 version 2004 (build 19041) or later, or Windows 11, x64.
- A supported GL.iNet router reachable over the local network.
- SSH access enabled on the router.
- AdGuard Home installed for DNS query activity and protection management.
- Internet access for release/update checks and external resource links.

The self-contained Windows x64 release includes its .NET runtime. Building or running a framework-dependent development build requires the .NET 9 Desktop Runtime.

## Compatibility and known limitations

Router APIs and firmware capabilities differ. RouterPilot detects supported interfaces and distinguishes unavailable, unsupported, partial and unknown data where possible; it does not guarantee feature parity across all GL.iNet firmware.

- The original community report used a Flint 2 (GL-MT6000) on GL.iNet v4.9.1-op25. That exact firmware/configuration has not been independently verified for this public testing release unless separately stated in release evidence.
- Live counts, wired/wireless classification, DHCP names and forwarding discovery depend on current authoritative router data. Partial discovery must not be treated as a confirmed empty configuration.
- Data Statistics/DPI, package inventory/index information, some wireless radio data and some management controls are available only when router firmware exposes the required interface and permissions.
- Package inventory and package-index availability are separate capabilities. RouterPilot does not automatically update package feeds or install, remove or upgrade packages.
- The application has not been certified against every GL.iNet model, firmware, AdGuard Home release, VPN provider or Windows configuration.

Report reproducible compatibility problems through [GitHub Issues](https://github.com/TCDemo777/RouterPilot/issues).

## Privacy and security

RouterPilot operates against the configured router and local AdGuard Home service. It does not add remote telemetry or a hosted logging service. Diagnostic and activity output is intended to be sanitized, but review exported diagnostics before sharing them. Do not attach credentials, private keys, raw backups or personal network data to public issues. See [SECURITY.md](SECURITY.md) and [THIRD_PARTY_NOTICES.txt](RouterPilot/THIRD_PARTY_NOTICES.txt).

## Build from source

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\Start-RouterPilotDevelopment.ps1
```

This is the canonical development build and runtime verification procedure. For release packaging, see [RouterPilot.Installer/README-INSTALLER.txt](RouterPilot.Installer/README-INSTALLER.txt). The WiX installer project uses WiX Toolset 7.

## Community & Support

Thank you to RouterPilot's supporters for helping the project continue to grow:

- [**@gfondeur**](https://forum.gl-inet.com/u/gfondeur) — Project contributor and supporter.
- [**@pokeefe0001**](https://forum.gl-inet.com/u/pokeefe0001) — Community feedback, testing and project supporter.

Your support helps me continue developing RouterPilot. Thank you also to the wider GL.iNet community for its feedback, suggestions and testing.

RouterPilot is a passion project, built through countless early mornings, evenings and cups of coffee. If it makes managing your network a little easier, you can optionally support my continued development through [GitHub Sponsors](https://github.com/sponsors/TCDemo777) or [Buy Me a Coffee](https://buymeacoffee.com/tcdemo777). Support is entirely optional; reporting issues, testing and sharing suggestions are appreciated too.

## License and attribution

RouterPilot is distributed under the **GNU General Public License v3.0 only (GPL-3.0-only)**. See [LICENSE](LICENSE) and [THIRD_PARTY_NOTICES.txt](RouterPilot/THIRD_PARTY_NOTICES.txt) for the complete license and required third-party attribution. The AdGuard Home updater and Tailscale updater are third-party community projects from [Admon](https://admon.me). Both updater projects are MIT licensed; see the third-party notices for details. GL.iNet, AdGuard and other product names and trademarks belong to their respective owners.
