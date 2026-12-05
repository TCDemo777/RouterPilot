# 🚀 RouterPilot v3.0 — A New Chapter

**Make home-network management understandable.**

RouterPilot v3.0.0 is a **public testing release**. It brings the RouterPilot 3.0 product work together: clearer network status, device and Wi-Fi context, consolidated DNS and activity views, and more consistent management controls. The application remains free and open source under GPL-3.0-only.

## ✨ What's New in v3.0

Version 3.0 is a substantial product update to the Windows companion for GL.iNet routers and AdGuard Home. Navigation, shared presentation, device context, protection workflows and diagnostic visibility have been refined across the application. Router capabilities remain firmware-dependent and are surfaced according to available evidence.

## 🖥️ Redesigned Overview

- Compact Internet, AdGuard Home and connected-device summaries.
- Router resource and Network Health information alongside AdGuard statistics, live WAN traffic, attention items and recent activity.
- Three full-width network traffic summary cards and a more legible throughput chart; the redundant vertical Mbps axis title is removed.
- Summary status distinguishes service connectivity, protection state, device presence and router resource information.

## 📶 Wi-Fi Intelligence

- Wireless network, radio and supported multi-link information are grouped within the Wi-Fi area.
- The radial signal map uses observed signal measurements and presents bands, devices and signal quality where the router supplies that information.
- Wi-Fi recommendations use observed connection information; they do not change router settings automatically.
- Signal acquisition retains the existing iwinfo path and fallback behaviour.

## 💻 Clients & Devices

- A central device inventory presents current and remembered clients with search, filters, friendly names and connection context.
- Wired, wireless and unknown attachment are distinguished using available evidence; a missing Wi-Fi observation alone is not treated as proof of Ethernet.
- Shared device details can be opened from the client list and map-based views. Available DNS statistics use the existing AdGuard data pipeline.
- Current presence, last-known attachment and unavailable data are represented separately where the source supports those distinctions.

## 🌐 Network Management

- Network Map, DHCP leases/reservations and port-forward discovery are grouped with other network tools.
- Reservation rows can use an explicitly configured hostname or a reliably associated observed device name.
- Router-reported capabilities and partial discovery are kept distinct from unsupported or confirmed-empty results.

## 🔀 Port Forwarding

- Port-forward discovery reconciles GL.iNet and OpenWrt/LuCI sources where available.
- Independent per-rule switches show verified enabled state, while rule details and management options remain separate actions.
- Rule provenance and discovery coverage help distinguish a confirmed empty list from a source that could not be read.
- Editing and mutation availability depend on the rule shape and router capability. Advanced rules that cannot be safely edited remain available for inspection where supported.

## 📊 Analytics & Traffic Monitoring

- Live traffic rates are kept distinct from accumulated usage and router-reported history.
- Supported data includes WAN traffic, DNS activity, device usage and system resource information.
- Data Statistics/DPI application analytics remain capability-dependent; missing coverage is not represented as fabricated router-wide usage.

## 🛡️ DNS & Protection

- DNS & Protection → Query Log is the single query monitoring interface, with live activity, history, search, filters, query details and domain policy controls.
- Filtering, blocked services, protection schedules and supported AdGuard settings remain available in their management areas.
- Historical query results remain distinct from current applicable blocking policy.

## ⚙️ Router & System

- Router overview, system monitoring, firmware information, maintenance and Advanced information are organized by purpose.
- Package inventory and package-index status are treated as separate capabilities. RouterPilot does not automatically update feeds or install, remove or upgrade packages.
- Maintenance operations retain their existing confirmation and verification behaviour.

### 🔧 Tailscale maintenance

- Reports installed CLI, installed daemon binary and running daemon versions independently; a stopped service is clearly shown as **Not running**.
- Restores independent checks for the latest official stable release and the available Admon community updater release. Update availability is based on the community build the updater actually offers.
- Displays the installed/up-to-date status separately from an informational notice when an official release is newer than the available community build.
- Preserves the interactive Admon updater and recovery actions. Tailscale is never started, reinstalled or updated automatically.
- Corrects a missing shared text style reference in Maintenance that caused a WPF XAML resource-load failure. Visible runtime acceptance of the Maintenance tabs and Tailscale checks remains unverified for this package.

## 📋 Activity & Logs

- One Activity & Logs timeline brings together meaningful application activity, notifications, maintenance, schedules and developer diagnostics.
- Category, severity, date, router and search filters combine over the retained event collection.
- Live-feed pause affects display only; event collection and notification delivery continue.
- The DNS Query Log remains its own operational query-management interface and is not replaced by general event history.

## 🎨 Light & Dark Mode Improvements

- Shared theme resources and controls have received presentation fixes across the application.
- The About page, tooltips, tables, charts and common switches use theme-aware styling where implemented.
- Both themes are included in regression fixtures for the shared Port Forwarding switch presentation.

## 🐛 Community Feedback Fixes

- Device presence and attachment classification have deterministic fixture coverage for online, offline, wired, wireless and unknown cases.
- DHCP configured names can be paired with reliably resolved client identities without writing inferred names to router configuration.
- GL.iNet and OpenWrt/LuCI forwarding discovery has deterministic coverage for combined sources, disabled rules, partial failure and confirmed empty configuration.
- Installed package inventory is independent of package-index availability, with separate supported/unavailable/failed states.
- The reported Flint 2 on GL.iNet v4.9.1-op25 remains an external compatibility target; that exact firmware/configuration was not available for this release check.

## 🔧 Reliability & Performance

- AdGuard startup and recovery use coordinated credential resolution and bounded recovery behaviour, with deterministic tests for startup timing and transient failures.
- Single-instance protection is retained. The canonical development launcher verifies the executable path and visible development window and refuses to rebuild over an existing instance.
- Regression harnesses cover the central navigation, AdGuard recovery, client/DHCP identity, statistics, Network Health, Port Forwarding, Activity filters, plugin actions and VPN local coordinator.

## 📥 Downloads & Installation

Download the Windows x64 files from the release assets. Verify each file using `RouterPilot-3.0.0-SHA256.txt` before installing or extracting.

- **Windows Installer:** `RouterPilot-3.0.0-x64.msi`
- **Portable application:** `RouterPilot-v3.0.0-win-x64.zip` (complete self-contained publish output)
- **Checksums:** `RouterPilot-3.0.0-SHA256.txt`

The release bundle includes freshly calculated SHA-256 values in `RouterPilot-3.0.0-SHA256.txt`. The release-folder copy of these notes lists the matching values for these exact artifacts.

The MSI uses the existing per-machine WiX packaging convention. Installation and v2.4.6 major-upgrade validation must be performed in an isolated Windows test environment; do not interpret the package build itself as installer test evidence.

## 🔄 Upgrading from v2.4.6

The MSI retains the established UpgradeCode and major-upgrade configuration. Application settings and credentials are stored under the user's LocalAppData profile, outside Program Files. The installer upgrade and uninstall behaviour has not been certified against every Windows configuration; back up important RouterPilot data before testing a public-testing build.

Portable users should extract the complete ZIP to a new folder and start the included `RouterPilot.exe`. Do not copy only the executable.

## 📝 Known Limitations

- Router information, Wi-Fi telemetry, DHCP, OpenWrt firewall discovery, package data and Data Statistics vary by device, firmware, permissions and enabled services.
- The original Flint 2 / GL-MT6000 GL.iNet v4.9.1-op25 configuration was not available for exact live compatibility verification.
- This packaging run does not include a verified visible-window runtime smoke test or live-router comparison. Do not treat the package build as runtime acceptance.
- The MSI upgrade path from 2.4.6 requires isolated installation testing before being treated as verified.
- Any screenshot or test evidence should be reviewed for local device names and network information before sharing publicly.

## 🤝 **Community & Supporters**

A special thank you to RouterPilot's supporters:

- [**@gfondeur**](https://forum.gl-inet.com/u/gfondeur) — Project contribution and support.
- [**@pokeefe0001**](https://forum.gl-inet.com/u/pokeefe0001) — Valuable community feedback, testing and support.

Your support helps keep RouterPilot growing and motivates its continued development.

Thank you also to the wider GL.iNet community for its feedback, suggestions and testing.

## ☕ Support RouterPilot

RouterPilot is a passion project, built through countless early mornings, evenings and cups of coffee. If it makes managing your network a little easier, consider supporting continued development through [Buy Me a Coffee](https://buymeacoffee.com/tcdemo777) or [GitHub Sponsors](https://github.com/sponsors/TCDemo777). Support is entirely optional and never gates features.

**Built with passion. Improved by the community.**
