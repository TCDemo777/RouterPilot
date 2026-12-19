# RouterPilot v3.1.0 — Advanced Monitoring & Diagnostics Update

**Status:** research and roadmap only; no implementation authorized by this audit  
**Prepared:** 2026-12-19  
**Toolkit revision examined:** [`0ed7104646f4ec6ee93a2e7621aba2d4c0fc5a09`](https://github.com/GLiNet-Community-Scripts/GL-iNet_utils/tree/0ed7104646f4ec6ee93a2e7621aba2d4c0fc5a09)  
**RouterPilot source tree examined:** current working tree based on commit `acf5fa22f9223e9a50797c219380b77a8e451f04` (contains unrelated uncommitted development changes; none are included in this roadmap change).

## Executive summary

The GL.iNet Utilities Toolkit is a root-level, router-resident Bash administration suite. It is useful as a catalogue of GL.iNet-specific files, commands, UI affordances, recovery cases and hardware differences. It is not an appropriate RouterPilot runtime dependency or a source of universally portable router facts. Its strongest reference areas are hardware and physical-port discovery, AdGuard Home backup/repair, health-history ideas and diagnostics. It also contains significant configuration-changing functions that would be unsafe to translate without a separate product and safety review.

RouterPilot already implements a large portion of the monitoring foundation in native C#/WPF: authenticated router sessions, CPU and memory telemetry, router health classification, physical/interface telemetry, cached Wi-Fi configuration discovery, application traffic analytics, DNS/AdGuard monitoring and maintenance, VPN monitoring, diagnostics, backups, SQM and safe mutation workflows. The most defensible v3.1.0 opportunity is to improve the evidence and presentation of physical hardware and network interfaces, then add opt-in, low-impact diagnostics whose scope and resource cost are explicit. Channel scanning, airtime utilization, broad system tuning and automated router changes should remain out of scope until firmware-specific contracts and safety have been demonstrated.

The script advertises GL.iNet firmware and OpenWrt-based firmware, supports both `opkg` and `apk`, and dynamically installs some utilities. Its README describes tests on a broad set of GL.iNet devices, but this does not establish that every function works on every model, chipset, firmware, operating mode or package feed. RouterPilot should independently validate each data source and display `Unknown`, `Unsupported`, `Unavailable` and `Stale` distinctly.

## Scope and audit method

This was a static inspection of the toolkit repository’s `glinet_utils.sh`, `README.md`, `CHANGELOG.md`, `LICENSE` and repository contents at the pinned revision above, compared with the RouterPilot working source. The shell script was **not executed**. No router was contacted and no SSH/RPC/UBUS/UCI operation was run. No package, build or runtime validation was performed. Toolkit line references below point to the pinned revision, not mutable `main`.

The audited repository contains the main shell script, README, changelog, GPL license and `.github` assets; no separately vendored runtime library was found. The README describes both terminal-menu and GL.iNet Admin Panel integration. The script is root-oriented and runs commands directly against router files and services. Source-level presence therefore demonstrates an implementation attempt, not a supported API contract or a safe operation on a particular router.

## Source toolkit assessment

### Monitoring, health and hardware discovery

The README advertises a background health checker for memory, storage, temperature, services, uptime, internet/uplinks, firmware, AdGuard Home and toolkit updates, with a default 15-minute interval, event history, trend warnings and push/remote monitoring integrations. The important product idea is separating current readings, trends and actionable warnings. A 15-minute global cadence is not evidence that RouterPilot should adopt that polling schedule; its existing page-driven and shared telemetry cadence should remain authoritative.

The hardware display is assembled mainly from Linux and GL.iNet-specific sources:

| Toolkit implementation | Evidence and interpretation |
|---|---|
| CPU identity | `get_cpu_vendor_model()` reads the first matching `mediatek`, `qcom` or `qca` string in `/proc/device-tree/compatible` (script lines 2542–2554). This usually identifies a SoC family, not necessarily the CPU core microarchitecture or board SKU. `lscpu`/`/proc/cpuinfo` may provide additional detail, but availability and naming vary. |
| CPU frequency | `get_cpu_freq_mhz()` tries `lscpu`, cpufreq sysfs maximum, Device Tree OPP `opp-hz`, then a hard-coded SoC table (2564–2600). These are not equivalent measurements: max policy/OPP values are configured capability, while a live frequency must be sampled from a current-frequency source per policy/core. The hard-coded fallback is an estimate and must not be presented as measured telemetry. |
| Core counts | `cpu_counts()` counts `/proc/cpuinfo` processor records and distinct sysfs `core_id`, falling back to logical count (2602–2617). This is best-effort topology; missing or unusual topology files can make logical count appear to be physical cores. |
| CPU load | README advertises CPU load; system load and CPU busy percentage are distinct metrics. CPU utilization requires interval sampling of `/proc/stat` counters, not a single instantaneous read. RouterPilot already samples counter deltas in `CpuTelemetrySampler`. |
| Temperature | `get_cpu_temp()` first follows the path named by `/proc/gl-hw-info/temperature`, then the first `/sys/class/hwmon/hwmon*/temp*_input`, converting millidegrees (2515–2540). Selecting the first hwmon sensor can return a radio, switch, ambient or unrelated sensor rather than CPU/SoC temperature. Sensor label, device path, units and freshness should accompany a value. |
| Fan | `get_fan_speed()` follows GL.iNet `/proc/gl-hw-info/fan` to a hwmon fan input, then takes the first available fan sensor (2489–2513). It returns RPM where that driver exposes it; absence is not equivalent to a stopped fan. Fan presence, RPM and controller state are separate facts. |
| Memory | `get_mem_stats()` reads `/proc/meminfo` and computes used as `MemTotal - MemAvailable`; it also adds Buffers, Cached and SReclaimable (2633–2657). The script rounds kernel-reported total RAM upward to a “standard physical size” bucket (2620–2631), an inference that can misstate capacity due to reserved-memory carve-outs. Show kernel total and available memory as measured; do not round it into a claimed physical capacity. |
| Storage | The toolkit uses `df`, `du`, GL.iNet paths and device heuristics in hardware and AdGuard pages. Filesystem free/used values are useful measurements; identifying physical flash technology/capacity from mount/device names is only an inference unless a device inventory explicitly confirms it. |
| Crypto flags | `hw_crypto_rows()` parses `/proc/cpuinfo` flags such as `aes`, `pmull`, `asimd` and `neon` (3322–3346). These indicate kernel-reported CPU features, not proof a given crypto library, kernel module, VPN cipher or datapath actually uses acceleration. “VPN full/limited” classifications based on a few flags are suggestive, not measured VPN throughput. |

### Physical Ethernet and topology

`hwnet_collect()` first attempts GL.iNet’s `eth_ports_config_map` UCI package, then legacy `swconfig` plus `network` VLAN configuration, then falls back to `/sys/class/net` device/carrier heuristics (2854–3025). Status can be read from `swconfig` or `ubus call network.device status`, then sysfs `carrier`/`speed` (2885–2900). DSA conduit, MAC matching, VLAN names, GL.iNet silk labels and WAN role configuration are used to map internal netdevices to chassis ports.

This is a useful discovery strategy because it prefers vendor-provided board port mappings. The fallback tiers remain heuristics: names such as `lan1`, `eth0`, or a DSA conduit do not universally map to a physical socket; VLANs, bridges, switch CPU ports, multi-WAN role reassignment, AP/mesh mode and firmware-specific board maps can change the relationship. `speed`/duplex may be absent or report `-1`; a link’s advertised capacity is not the negotiated link rate. A router UI should show the evidence source and leave unresolved mappings unknown. The toolkit’s own changelog documents iterative corrections to DSA and port-map cases, reinforcing that this is model/firmware-specific.

RouterPilot already has `RouterPortTelemetryService` and `RouterPortTelemetryParser`, which read `/sys/class/net` operstate, carrier, speed, duplex, counters, MAC and bridge data over its existing SSH provider. This produces interface telemetry but does not provide a universally authoritative chassis socket mapping. Extend that existing service with optional, positively identified GL.iNet port-map evidence rather than creating a second poller or assuming netdevice names equal panel labels.

### Wireless discovery and channel data

`hw_wireless_rows()` enumerates UCI `wifi-device` sections (3384–3399), reads `htmode` and band, and picks the first `wifi-iface` associated with each radio. It calls `iwinfo <iface> info` for the current channel (3404–3409). If that fails, it falls back to `wireless.<radio>.channel` (3411–3414), although this is configured channel selection and may be `auto`/`0`; it is not necessarily the operating channel. The output combines radio identity, one interface, band, Wi-Fi generation/protocol, configured width, MIMO and channel into a row (3348–3352, 3463–3467).

The script also resolves a PHY through `phy80211/name` or by matching sysfs device paths and band entries from `iw phy ... info` (3361–3382). It reads driver/PHY capability text for supported protocol generation (1643–1689, 3445–3456). The MIMO logic counts bits in `iw phy` configured and available antenna masks (3416–3435); the changelog explicitly records a prior error where MIMO was inferred from channel width and a later correction to use antenna masks. Even the corrected method is driver-dependent: antenna chain masks can mean chain positions, enabled chains or hardware maximum, and popcount is not a verified negotiated spatial stream count. Do not display a definitive `2x2` claim unless the source semantics for that chipset/driver are established.

The reviewed row path does not implement a nearby AP scan, channel occupancy survey or measured airtime-utilization data path. `iwinfo info` and `iw phy info` are not scan results or airtime counters. It does not provide a reliable per-channel regulatory/DFS legality matrix, active-channel recommendation engine or complete channel-width choice set. Any `iw`/driver capability listing is advisory and cannot replace firmware/kernel regulatory state and per-radio operational constraints. The toolkit therefore offers no validated foundation for “Find Best Channel” beyond discovery examples and current-state display. RouterPilot’s connected Flint 2 investigation already established configured-vs-operating channel treatment and vendor-advertised channel lists; its `WifiConfigurationDiscoveryService` and parser are the appropriate read-only base. Keep scans and changes separate opt-in work pending capability discovery on every supported firmware family.

### AdGuard Home management

The toolkit locates the running service, configuration, binary and working directory, then offers service control and config recovery (`agh_apply_and_restart`, `agh_service_control`, `agh_recover_config`, `agh_service_recover_start`, 2716–2811). It reports data/filter directory size and filesystem availability, plus the GL.iNet filter-space mount state (4550–4566). It manages list configuration, list state, rule-count estimates and logs (4776–5240 and surrounding list-management code). Update/channel logic checks releases, backs up configuration, performs update/switch operations, records version/channel/schema metadata and offers recovery (3777–4248; channel-switch helper begins at 4164). Backups can include selected config, binary and init script after a space preflight (`agh_backup_save`, 5910–5926); restore is a mutating path at `agh_restore_backup` (6018 onward). The README says backups persist through firmware updates and a repair can restore missing files from firmware.

These are operational examples, not guarantees that files survive all sysupgrade flows. `/rom` restoration is only valid when the target firmware contains the expected file/version. A copied binary can have architecture, ABI, schema or data compatibility issues. Restoring a whole AdGuard data directory can restore user data, query history, filters, or credentials and must be previewed and backed up. Filter-space mount manipulation and list growth can consume RAM/storage and destabilize smaller devices. Direct-access functions modify AdGuard Home user configuration and authentication (`agh_creds_apply`, `agh_direct_disable`, `agh_direct_enable`, `agh_creds_remove`, 5643–5679), so they must not be translated as routine convenience features.

RouterPilot already treats AdGuard Home as an independently authenticated service when configured, supports secure credential persistence and separate router/AdGuard credential source selection, stats/query log, maintenance checks, updater integration and guarded backup/restore functionality. Hosting location (router vs external) and credential source (shared vs dedicated) must remain independent. Reuse `AdGuardHomeMaintenanceService`, existing RouterManager AdGuard methods, updater and `BackupRestoreService`; do not inherit the toolkit’s assumption that the local firmware’s AdGuard instance is necessarily the only one.

### Diagnostics, tuning and advanced administration

The README lists optional `lscpu`, `stress`/`stress-ng`, `ttyd`, `opkg` or `apk`; other benchmark flows download or invoke Ookla `speedtest`/MIPS `speedtest-go`, or can install/run LibreSpeed, iPerf3 and OpenSpeedTest servers. Dependencies are not uniformly present in GL.iNet feeds, and package names/ABIs change between `opkg` and `apk`. The changelog documents safety handling for `stress-ng` on older kernels after a memory-pressure/kernel-crash issue, and package/feed availability differences. This argues strongly against installing packages automatically or treating package detection as a safe capability probe.

The toolkit’s diagnostics and administration include:

- CPU thermal stress, disk I/O, memory I/O, DNS latency, VPN/crypto and internet speed benchmarks (`bench_cpu_stress` 22329, `bench_crypto` 22464, `bench_disk_io` 22565, `bench_memory_io` 22637, `bench_dns_latency` 22703, `bench_speedtest` 22775). These range from lightweight to resource- or bandwidth-intensive; some intentionally stress a low-power router.
- Dynamic VPN MTU probing: inspect tunnel/config/log state, derive overhead, probe with DF pings and binary search, then apply/save a chosen MTU through GL-specific targets (`mtu_detect` 16675, `mtu_probe` 16922, `mtu_apply` 16775, `manage_mtu` 17161). Path-dependent ICMP filtering, changing routes, IPv4/IPv6 and negotiated cipher make a single inferred value unreliable. Applying changes can interrupt VPN.
- Remote LAN Access: detect tunnel routes/peers and test reachability, then manipulate routes/firewall and provide rollback-oriented flows (`rla_remote_lan` 17370, setter at 18771, manager at 18919). This is distinctly configuration-changing and can expose LAN access or break connectivity.
- Guest/IoT/VLAN/VPN bandwidth shaping through traffic-control and UCI/firewall coordination. README warns the limiter steps aside for native client limits/QoS; changelog says enabling limits can disable hardware offload. That side effect materially affects throughput and belongs behind explicit review, backup and readback, if considered at all.
- Fan tuning and ZRAM enablement (`get_fan_speed` 2489; `zram_install_enable` 7012; fan restore 7438). These change thermal/power or memory behavior. Fan sysfs semantics differ by board; ZRAM can add CPU overhead and firmware-managed swap behavior can conflict.
- SSH key management (`manage_ssh_keys` 11989 onward) edits Dropbear `authorized_keys` and sysupgrade persistence. A web terminal uses `ttyd` (`terminal_setup` 1396; restore 1554) and exposes a privileged shell through a browser. These are high-risk administrative functions, not suitable additions to a home-network dashboard without a separate threat model.
- Package database repair, package persistence and firmware updates (package helpers 478–828 and 19419 onward; firmware update UI around 20069–21283). These are router administration capabilities with substantial recovery risk, package-feed dependence and potentially destructive upgrade behavior.
- Health collection/notifications and remote check-in are useful concepts, but require privacy controls, endpoint trust and explicit network egress disclosure.

## RouterPilot capability comparison

The table reflects the inspected current RouterPilot source tree and service names. “Existing” means a corresponding implementation exists; it does not imply parity with all toolkit functions or support on every router.

| RouterPilot area | Existing foundation | Toolkit-related gap or opportunity |
|---|---|---|
| Overview / health | Dashboard health summary, telemetry-backed health classification, warning and attention pipeline, CPU/memory/temperature and status projections. `NetworkHealthService`, `NetworkHealthCentreProjection`, `RouterInfoService`, `CpuTelemetrySampler`, `RouterMemoryTelemetry`. | Improve source/freshness display and trend explanations; add only validated hardware/interface signals to the shared classifier. Keep weak Wi-Fi signal informational unless an actionable rule is justified. |
| Clients & Devices | Authenticated LAN client discovery, client identities, DHCP names/reservations, presence history, details, filters/search, per-device telemetry and management. | Physical port-to-device context could help explain wired topology, but do not infer a device’s physical socket from MAC/bridge membership alone. Toolkit client/port heuristics are not an identity source. |
| Wi-Fi | GL.iNet Wi-Fi discovery and editor, password retrieval/sharing, physical radio model/parser and cached `WifiConfigurationDiscoveryService`; Radios separates configured selection from actual operating channel and labels firmware-advertised channels. | Add optional vendor physical-radio/interface mapping and explicit read-source freshness where verified. Toolkit offers no proven scanning, airtime, regulatory/DFS or best-channel contract. Do not port its “current channel” UCI fallback as live data. |
| Network | Network interfaces and traffic, WAN/multi-WAN telemetry, physical/interface telemetry, router port snapshots, SQM read/manage flow. `RouterPortTelemetryService`, `RouterMultiWanTelemetryService`, `RouterDnsTelemetryService`, `SqmManagementService`. | Improve chassis port mapping and negotiated link/duplex presentation by extending current telemetry with optional GL board map and DSA/switch evidence. Keep unknown when mapping is ambiguous. |
| Analytics | Router DPI application flow statistics, app search/filters, traffic charts/history, per-app details and existing authoritative app-block state/control. | Use toolkit only as a reminder that health and bandwidth metrics benefit from history and explicit periods. Do not introduce another traffic polling path or duplicate per-app controls. |
| DNS & Protection | AdGuard Home service, query logs, stats, independent authentication/credentials, maintenance and DNS service blocking. | Storage visibility and recovery previews are valuable; keep DPI application blocking distinct from DNS service blocking. Protect dedicated credentials and data during backup/update. |
| VPN | VPN profiles and connection management, live status, device assignments, schedules, Tailscale and service-level guarded mutation flows. | A read-only MTU/overhead explanation could be investigated, but toolkit probes and writes are too disruptive for immediate scope. Prefer existing tunnel counters/health and distinguish configured MTU from measured performance. |
| Router & System | System/firmware/router information, capability discovery, router logs, memory, interfaces, advanced telemetry and device context. `RouterInfoService`, `RouterAdvancedTelemetryService`, `RouterCapabilityDiscoveryService`. | CPU identity/topology/frequency semantics, thermal sensor labels, ZRAM/swap and storage device identity are candidates for capability-based additive telemetry, not broad “hardware profile” guesses. |
| Activity & Logs | Activity history, notifications, router logs, diagnostics history and health events. | Toolkit history/trend concepts may improve explanation and retention controls. Never import toolkit push-service assumptions without privacy/consent design. |
| Settings | Router profiles, settings persistence, security controls, AdGuard connection/credential configuration, theme and application settings. | Hardware-specific diagnostics should be capability-gated and optional; never put router-level package/service controls into general settings by default. PassLock remains frozen and must not be modified by this roadmap. |
| Maintenance & diagnostics | `MaintenanceViewModel`, `MaintenanceOperationService`, `RouterDiagnosticsToolService`, `DiagnosticsExecutionService`, `DiagnosticsHistoryService`, firmware/catalogue and guarded backup/recovery flows. | Add light, bounded read-only diagnostics and exportable sanitized evidence. Defer shell terminal, package manager and firmware automation. |
| SSH / RPC / UBUS / UCI providers | Existing authenticated session coordination, `GLInetSshService`, `GLInetSessionService`, `RouterManager`, specialized providers, capability checks, readback verification and router-context protection. | Extend existing providers only. Use SSH for specific read-only kernel data when no verified RPC exists. Avoid new independent SSH sessions, polling loops or handwritten UCI writes. |

Additional useful existing components include `DataStatisticsService`/`RouterManagerDataStatisticsReader`, `WifiConfigurationParser`, `RouterDnsTelemetryService`, `RouterPortTelemetryParser`, `RouterDiagnosticsToolService`, `AdGuardHomeMaintenanceService`, `BackupRestoreService`, `InternetSpeedTestService` and `SqmManagementService`. Router speed-test capability discovery currently detects candidate binaries but intentionally does not execute them (`RouterSpeedTestCapabilityService`); do not mistake “binary exists” for a supported, safe router-side speed test.

## Hardware and wireless findings

### Hardware values that can be responsibly surfaced

1. **CPU identity/topology:** expose board/SoC model from `ubus system board`/Device Tree separately from kernel-reported CPU model and architecture. Parse logical processor count and physical topology only when files agree; otherwise say unknown. Do not round up `MemTotal` to guess installed RAM.
2. **Frequency:** label each value as `current`, `maximum policy`, `OPP advertised`, or `unknown`. If only an OPP or maximum value is available, never place it in a live-frequency field. Per-core readings may actually be per-policy shared frequency; show policy grouping if that is what sysfs reports.
3. **Thermals:** enumerate hwmon sensor labels, values and update times; correlate GL.iNet-specific temperature path where available. Never choose the first sensor and call it CPU temperature without label evidence. Multiple sensors and scaling are common.
4. **Fans:** report detected fan device/label and RPM only if a readable fan input exists. Distinguish absent, unsupported and read error. Do not infer fan stop from missing RPM.
5. **Memory/swap/ZRAM:** kernel `MemTotal`, `MemAvailable`, swap totals/usage are measured counters; ZRAM device presence and compression stats require explicit `/sys/block/zram*` evidence. ZRAM capacity/configuration is not free RAM. Do not enable or resize it automatically.
6. **Storage:** report filesystem mount, size/free/used and separately identified block device/transport only if sysfs/UBUS positively maps it. NAND/flash marketing capacity cannot be derived safely from `df` alone. Distinguish overlay, tmpfs, eMMC, USB and firmware partition.
7. **Ethernet:** display interface link/carrier, negotiated speed, duplex and counters from existing `RouterPortTelemetryService`; identify physical jack only with a board map/driver mapping that has been validated. Include evidence source and leave ambiguous mappings as generic interface names.
8. **Crypto:** CPU feature flags are capability indications only. Any claim of hardware acceleration in use needs evidence about the running crypto implementation and chosen cipher, or a measured, controlled benchmark. Do not infer performance from AES/NEON flags.

### Wireless/channel conclusions

- Radio is a physical `wifi-device`/PHY; SSIDs are virtual interfaces. Multiple SSIDs must not become duplicate physical-radio cards.
- Current channel must come from a live operating-state source; UCI `channel=0`/`auto` is configuration, not channel 0 and not current operating channel.
- `htmode` is configured width/mode, not proof of current negotiated width or all legal width choices.
- `iw phy` channel lists are driver-reported capability information, not necessarily legal for the current country/firmware/DFS state. Mark source and do not label “legal” unless regulatory restrictions and runtime firmware policy are parsed authoritatively.
- Capability strings and antenna masks are not a trustworthy negotiated MIMO/spatial-stream reading on all drivers. A station link rate or radio configuration is not a direct stream count either.
- The toolkit has no verified scan and channel utilization feature in the inspected path. Nearby BSS observations would be snapshots and may not reveal airtime busy percentage. A scan may cause radio disruption or be unavailable when AP/client interfaces are active, but the toolkit source does not establish a safe scan contract. Do not assume generic OpenWrt `iwinfo scan` semantics apply to GL.iNet proprietary drivers.
- “Best channel” requires separating observed neighboring BSS occupancy (channel, width, RSSI, age) from measured busy airtime, plus DFS and regulatory availability. Without radio survey counters, no congestion percentage should be fabricated. Recommendations should state evidence and uncertainty, never guarantee optimality.
- Automatic channel configuration is distinct from the current operating channel. Any future write must remain separate from the existing Wi-Fi SSID staged editor, require review and explicit disruption confirmation, verify router context immediately before dispatch, and verify readback after change.

## Internet Connection Detection & Multi-WAN Awareness

### Motivation and priority

This proposal originates from community feedback about a GL.iNet MT3600BE connected to the Internet through USB tethering from a 5G Android phone. RouterPilot's existing Internet status can report that connectivity succeeds, but the user wants the connection type and status to be understandable in the dashboard and system tray, for example `Tethering – Android`. The intended coverage also includes Ethernet WAN, iPhone tethering, Wi-Fi repeater, cellular modem and routers with multiple uplinks. A detected USB uplink alone does not establish the phone operating system or cellular generation.

**Priority: High candidate for v3.1.0, conditional on firmware capability verification.** Start with a read-only, source-labelled connection summary and add labels only where evidence supports them. This is not a v3.0.3 change and does not authorize router writes, service changes or new continuous polling.

### Current RouterPilot baseline and evidence limits

RouterPilot already separates Internet reachability from router connection state. `DashboardWindow` updates `DashboardViewModel.InternetConnected` through its existing Internet checks, records transitions in metric/timeline history, and uses that result in the shared health presentation. This answers whether a connectivity check currently succeeds; it does not identify which uplink carried the check.

There is also a partial multi-WAN/interface foundation in `RouterMultiWanTelemetryService`, `RouterMultiWanParser`, `RouterMultiWanSnapshot`, `RouterWanPathSnapshot` and `RouterManager.GetRouterMultiWanTelemetryAsync()`, presented on the Router page. The current read-only SSH command checks the IPv4 default route and queries `ubus call network.interface.<name> status` for a bounded list (`wan`, `wwan`, `repeater`, `tethering`, `modem`). It parses logical interface status, L3 device, gateway and IPv4 address. The model can represent Ethernet, repeater, tethering, cellular, mode, default and active path, plus per-path configured/enabled/operational fields.

The present command explicitly leaves Multi-WAN capability, mode and active path unknown. It labels only the interface named `wan` as Ethernet; the other discovered logical interfaces are `Unknown`. It compares the interface L3 device with the first IPv4 default-route device to derive a default-path indication, but does not establish the currently selected GL.iNet uplink, prove that a path is carrying arbitrary Internet traffic, or identify a tethered phone. The service's per-interface `up` state is not proof that the interface is the active Internet path. The model/parser support is therefore useful scaffolding, not verified multi-WAN/type detection parity.

RouterPilot currently exposes binary Internet connectivity and a partial Router-page multi-WAN status/list. The reviewed dashboard and tray surfaces do not consume a shared authoritative connection-type result. Do not label an interface as a phone, Android/iPhone, 4G/5G, repeater or active uplink from its name alone. No GL.iNet-specific method or response field should be treated as cross-model support until its installed handler and native UI caller are inspected on the target firmware.

### Evidence and state model

Represent each uplink separately, and keep these facts distinct:

| Fact | Required meaning | Safe presentation rule |
|---|---|---|
| Configured connection | A router configuration declares an uplink or connection mode | Do not imply it is connected or carrying traffic |
| Operational connection | Firmware/interface reports the path up, associated or connected | Do not imply it is the active Internet route |
| Active/default path | A firmware-reported selected path or a route/policy-routing observation, with its evidence source | Label as active only when the source identifies selection; a default route is not universally conclusive under policy routing, load balancing or multipath |
| Connection type | Positively identified Ethernet WAN, USB tethering, Wi-Fi repeater or cellular modem path | Unknown when only an interface name, link state or address is available |
| Mobile platform | Android or iPhone identified by authoritative firmware/device metadata | Otherwise show `USB tethering` or `Tethering`, never infer the platform from USB transport, hostname, IP range or vendor-neutral interface name |
| Cellular generation | Modem/network-reported RAT such as LTE/5G, with timestamp and source | Do not infer 4G/5G from throughput, latency or the presence of a mobile phone |
| Multi-WAN policy | Firmware-reported single-WAN, failover or load-balancing mode and selected/standby paths | Keep mode and active path unknown when only interface presence or default route is available |

Use a router-context-scoped snapshot containing router/profile identity, observation time, freshness, capability and availability state, a list of configured and observed uplinks, connection-type evidence, runtime state, active/default designation and optional verified platform/generation metadata. Preserve per-field `Unknown`, `Unsupported`, `Unavailable` and `Stale` distinctions. A missing type must not be converted to Ethernet or tethering. A stale successful snapshot must not silently appear current.

### Firmware/native contract verification

Before exposing type or mode labels, verify the native GL.iNet frontend's actual data flow and the installed backend/RPC handler on each target model and firmware family. Record the exact method or read-only command, request parameters, response fields, semantics, availability conditions and error forms. Confirm whether the frontend displays configuration, interface operational state, selected path or the path actually used for Internet traffic; these are different observations. Prefer a firmware-supported read method when its semantics are established. Standard `ubus network.interface.* status` and route inspection can supplement interface state but are not a universal GL.iNet connection-type contract.

The immediate compatibility targets are **MT6000 (Flint 2)** and **MT3600BE**, with model, hardware revision, firmware version/build, operating mode and relevant uplink modes captured in fixtures. Verify Ethernet WAN; USB tethering; Wi-Fi repeater; supported cellular modem; two or more simultaneous WAN paths; standby/failover; and load balancing only where the firmware offers them. Validate across additional GL.iNet model/firmware families before advertising general support. Unsupported or uninspected models must receive a neutral unknown/unsupported result, not a guessed label.

Android and iPhone classification needs a positively authoritative source such as explicit GL firmware metadata or a supported native frontend/backend device descriptor. If the router exposes only a generic USB/tethering path, report generic tethering. Whether connection duration, handset identity, carrier, cellular generation, configured versus active uplink, or failover state is exposed is model/firmware dependent and remains unverified until the native contract and installed handler establish it.

### Shared provider and presentation

Extend the existing multi-WAN/connection telemetry path rather than creating separate dashboard and tray pollers. The provider should return one immutable context-scoped snapshot, reuse the existing authenticated router session and refresh coordinator, deduplicate in-flight refreshes, and tag asynchronous results with router context and capture time. Add no per-interface polling loop. Integrate acquisition into the existing refresh cycle at an appropriate cadence, reusing a current Router-page sample where fresh; expose explicit freshness and unavailable states when no source succeeds.

Use this same snapshot in:

- **Overview:** add a compact connection-type/value line to the existing Internet Connection card without changing its accepted footprint. Keep Internet reachability/health separate from uplink type. Examples include `Ethernet WAN`, `USB tethering`, `Tethering – Android` only when explicitly verified, `Wi-Fi repeater`, `Cellular`, `Multiple WAN`, and `Connection type unknown`.
- **System tray tooltip:** include the concise current connection label and operational/freshness state when known, without displacing existing router and Internet status.
- **Tray context menu:** expose the same source-backed connection label as informational text or a disabled status item; do not make a stale or unknown label appear actionable.

All three presentation surfaces must consume the same router-context-scoped snapshot. On router switch, invalidate the old snapshot immediately. On failed refresh, retain last-known data only as `Stale` with its observation time; show `Unavailable` when no valid sample exists and `Unsupported` only after capability discovery establishes that the source is not supported. Preserve existing connectivity monitoring and health classifications; type uncertainty alone must not create a warning.

### Validation and implementation gate

Add deterministic fixture-based parser/provider tests for Ethernet, USB tethering with generic/Android/iPhone metadata (platform only when explicitly supplied), repeater, cellular modem, multiple WAN, failover active/standby, load balancing, configured-but-down, operational-but-not-selected, no route, conflicting routes, unsupported firmware, missing fields, malformed RPC responses, stale snapshots, request failure and router-context changes. Assert that no platform, generation or active-path label is inferred from speed/interface naming and that unavailable data never becomes Ethernet or Allowed-by-default equivalent. Add presentation tests proving dashboard and tray derive identical labels from the same snapshot and do not trigger duplicate polls. Include MT6000 and MT3600BE response fixtures tied to their exact inspected firmware builds, plus unknown-model fixtures.

The read-only capability and native frontend/RPC contract verification is a prerequisite to implementation. No connection-control, failover-policy mutation, modem management or uplink switching is part of this feature. No new package is currently justified; reuse the existing SSH/RPC/session, multi-WAN, health and dashboard refresh infrastructure where the exact read contract is verified.

## Prioritised feature assessment

**Effort:** S = small, M = medium, L = large. **Impact/security:** low, medium or high estimate for incremental operational load/security exposure. Complexity includes test breadth, not just coding.

| Feature / toolkit evidence | RouterPilot status | Proposed location and improvement | Benefit; effort; hardware compatibility; dependencies | Risk / performance / mode | Read-only? priority | Validation required |
|---|---|---|---|---|---|---|
| Source-labelled CPU/SoC identity, architecture and topology (`get_cpu_vendor_model`, `cpu_counts`) | Partial; board and utilization exist, richer topology not established | Router & System → Hardware; add distinct verified fields and unknown states | Better support diagnostics; M; Linux/OpenWrt varies; none | Low / low; read-only | Yes — **High** | Fixtures from ARM/MIPS/heterogeneous routers; compare sysfs, board JSON, `/proc/cpuinfo`; unknown handling |
| Current/max/per-policy CPU frequency (`get_cpu_freq_mhz`) | Partial; CPU usage is sampled, actual frequency inventory incomplete | Hardware → CPU; show live and maximum separately with source | Explains performance/thermal behavior; M; cpufreq/OPP driver-dependent; none | Low / very low; DVFS semantics differ | Yes — **High** | DVFS, shared policy, absent files, OPP-only and stale values; prove no estimated value labeled current |
| Thermal sensors and cooling fan (`get_cpu_temp`, `get_fan_speed`) | Partial; temperature telemetry exists; named multi-sensor and fan status may not | Hardware → Thermals | Useful overheating diagnosis; M; hwmon/vendor paths vary; none | Low / very low; don't poll tightly | Yes — **High** | Sensor labels/unit scaling, multiple hwmon, missing sensor/fan, stale sensor, GL vendor mapping |
| Memory, swap and ZRAM measurements (`get_mem_stats`) | Partial; memory telemetry exists | Overview/System → Memory detail; expose swap/ZRAM when kernel reports them | Diagnose memory pressure; S–M; kernel exposes differ; none | Low / low; read-only | Yes — **High** | `/proc/meminfo`, swap, zram stats, missing/invalid counters; avoid inferred physical capacity |
| Physical Ethernet port identity and negotiated link (`hwnet_collect`, `hwnet_state`) | Partial; interface snapshots/counters exist, chassis identity is not universal | Network → Ports; extend `RouterPortTelemetryService` with capability-gated vendor maps | Understand WAN/LAN cable/link failures; L; GL maps, DSA, swconfig differ; none | Low / low; read-only | Yes — **High** | GL port-map, DSA and swconfig fixtures; VLAN, bridge, multi-WAN, AP/mesh reassignment; ensure ambiguous mapping remains unknown |
| Interface error/drop counters and link history | Partial; counters currently parsed; historical link view limited | Network → Interfaces/Health | Faster physical fault diagnosis; S–M; generic sysfs; none | Low / low; read-only | Yes — **High** | Counter resets/overflow, interface churn, context switch, sensible retention and cadence |
| Storage device/mount identity, capacity and trend | Partial; local/router storage data exists in maintenance contexts | Router & System → Storage; distinguish device, filesystem, overlay/tmpfs | Prevent full storage causing service failures; M; block/sysfs/df support varies; none | Low / low; read-only | Yes — **High** | overlay/ROM/tmpfs/eMMC/USB, mount changes, units, permissions, trend estimates not alarm certainty |
| Unified source/freshness/capability state | Partial; several services have explicit availability/context fields | Shared telemetry projections across dashboard | Less misleading stale or unsupported readings; M; none | Low / very low | Yes — **High** | unknown/unsupported/unavailable/stale transitions, router switch, cache expiration, no duplicate polling |
| Router-side DNS latency and resolver comparison | Partial; DNS telemetry and diagnostics exist | Network → Diagnostics; explicit one-shot test | Find resolver delay; M; likely `nslookup`/`ubus`/existing DNS path; none if built-in tools available | Medium / low; outbound probes disclose targets | Yes — **High** | bounded attempts/timeouts, chosen resolver and target, LAN/WAN distinction, cancellation and rate limits |
| Lightweight ping/latency/packet loss diagnostic | Partial; read-only router diagnostic utilities exist | Maintenance → Diagnostics; user-started test | Connectivity triage; S–M; `ping` may exist; none | Low-medium / low; ICMP may be filtered | Yes — **High** | no false failure on ICMP block, count/duration limit, report target and sample size |
| Safe diagnostics bundle/report | Existing diagnostics and history | Maintenance → Diagnostics; improve sanitized export with evidence/freshness | Easier community support without raw secrets; S–M; none | Medium / low; local file contains topology/config facts | Yes — **High** | redaction of credentials/tokens/MAC/IP where appropriate, size/retention, router-context stamps |
| Router health trend and warning evidence | Existing shared health pipeline/history | Overview and Activity → actionable trend source and duration | Earlier detection without noisy alerts; M; existing histories | Low / low-to-medium storage | Yes — **High** | consistent shared classifier, thresholds, hysteresis, active-condition recalculation, no duplicate warning sources |
| Physical Wi-Fi radio/interface mapping | Existing radio discovery, context-scoped cache | Wi-Fi → Radios; show verified PHY/interface mapping and mapping source | Clarifies multiple SSIDs/radios; S–M; driver support varies; none | Low / low; no extra polling | Yes — **High** | radios with all SSIDs disabled, multiple SSIDs, duplicate/ambiguous phy, router context, cache expiry |
| Regulatory domain, supported frequencies and DFS | Partial; firmware-advertised channel list is displayed; eligibility is not established | Wi-Fi → Radios; add only firmware-authoritative, country-scoped info | Explain why channels unavailable; L; regulatory/driver-specific; none | Medium / low; incorrect “legal” advice is serious | Yes — **Medium** | region/DFS/AFC/firmware restrictions and runtime disabled channels across target models; label evidence and uncertainty |
| Nearby AP scan | Not present as verified safe feature | Defer; if investigated later, explicit user-started scan with disruption notice and supported firmware capability | Helps visualise neighbors; L; driver/role specific; may require `iwinfo`/vendor RPC | Medium-high / may interrupt AP/client or consume radio time | Yes, if a supported scan method is proven — **Low/Research** | test on each supported chipset/firmware, AP+STA/mesh/MLO and concurrent clients, timeout/cancel, no scan in unsupported state |
| Channel busy/airtime utilization | Not present; no verified survey counters | Defer until authoritative per-radio counters exist | Real congestion evidence; L; driver-dependent; no package if counter RPC exists | Medium / low if sparse, but misleading metric is serious | Yes — **Research** | counter definitions/time deltas, reset/stale, simultaneous radios, driver comparison; never substitute BSS count/RSSI |
| Channel recommendation/automatic selection | No verified recommendation or write contract | Defer; later advisory-only recommendation then reviewed manual change | Better channel planning; L; model/region/DFS/chipset dependent | High / scan may disrupt; channel switch disconnects clients | No for write; recommendation read-only — **Not in v3.1 baseline** | regulatory, DFS, channel width, mesh/MLO, multiple SSIDs, readback/reconnect and explicit rollback plan |
| Router-side speed/throughput tests | Toolkit benchmarks install/run external clients; RouterPilot currently detects binaries but does not execute them, and offers host-side internet testing | Retain host-side test; consider explicit router test only for verified installed/backend pair | Compare WAN vs router bottleneck; L; architecture and server dependent; iPerf3/other optional | High / bandwidth and CPU consuming | Potentially — **Medium/Research** | separate WAN vs LAN/server, user warning, duration/data cap, endpoint consent, concurrency exclusion |
| LAN throughput test | Toolkit iPerf3/LibreSpeed/OpenSpeedTest servers | Optional companion client-guided workflow, not embedded server by default | Validate wired/Wi-Fi path; M–L; package/server availability | Medium / high bandwidth, can disturb users | Yes for client prompt, no for server setup — **Low** | user controls both endpoints, no automatic package install, test duration and stop action |
| VPN MTU analysis | Toolkit pings/probes and applies MTU; RouterPilot manages tunnels but no equivalent safe automatic optimizer | Consider read-only explanation/probe in a later isolated diagnostics stage | Resolve fragmentation symptoms; L; protocol and ICMP dependent | High if applying; tests can disrupt tunnel | Probe read-only only; **Low/Research** | IPv4/v6, endpoint, negotiated cipher, ICMP behavior, safe rollback and no write before explicit review |
| Guest bandwidth shaping / QoS | RouterPilot has SQM management; toolkit has per-network/interface tc/UCI controls | Improve read-only interaction and explain existing SQM; defer another limiter | Manage congestion; L; GL firmware/QoS/offload dependent | High; can disable hardware offload/change firewall | No — **Not recommended for v3.1** | firmware API, offload side effects, per-interface policy and restore/readback; avoid duplicate SQM |
| AdGuard service/storage health | Existing service, stats, logs and maintenance | Add compact storage and data age/status view using existing maintenance context | Catch low storage/update/recovery risk; M; filesystem and GL mount varies | Medium; sensitive user data; low polling | Yes — **High** | independent credentials, external vs local host, stale/unavailable, no data disclosure in logs |
| AdGuard backup/restore preview and validation | Existing backup/recovery workflows; toolkit backs selected config/binary/init | Improve manifest, scope preview and preflight/restore validation through existing service | Safer recovery; M–L; installed layout/version specific | High because restore can alter config/data; low routine load | No — **High improvement** | isolated synthetic profiles, corrupted/old backups, disk-space, version/schema compatibility, rollback, preserve separate auth |
| AdGuard data/query-log backup | RouterPilot does not treat query history as ordinary settings backup | Consider opt-in separately encrypted/exported data backup, with privacy/size controls | Preserve history during hardware migration; L; data paths differ | High privacy/storage; backup load | No — **Low/Research** | credential/data sanitization, archive limits, restore merge/replace preview, external instance support |
| AdGuard updater persistence across firmware upgrade | Existing maintenance/updater integration | Clarify and verify persistence state instead of assuming sysupgrade behavior | Avoid missing updater/service after upgrade; M; GL layout-specific | Medium; updater changes service files | No — **Medium** | reboot/upgrade simulation, `/rom` variant, checksums/signatures/schema, recovery and independent auth |
| CPU stress, thermal benchmark | Toolkit `bench_cpu_stress` | Do not include in normal monitoring; if ever added, separate advanced opt-in utility | Can identify sustained thermal throttling; M | High risk/resource, thermal wear and possible crash | No — **Not recommended** | kernel/package compatibility, hard abort, cooling limits, no unattended execution |
| Package manager and firmware updater | Toolkit installs packages and updates/downgrades firmware | Exclude from RouterPilot product scope; link to router’s supported admin UI only if needed | High maintenance value to expert admins but outside approachable manager mission | Very high privilege and bricking/feed risk | No — **Not recommended** | no reasonable v3.1 scope |
| SSH key management / browser terminal | Toolkit edits authorized_keys, runs ttyd | Exclude; keep existing SSH transport internal and least-privileged by operation | Powerful for advanced users, but duplicates router admin surface | Very high credential/execution exposure | No — **Not recommended** | separate product/security review; no current roadmap |
| ZRAM/fan/system optimization | Toolkit modifies swap/fan configuration | Exclude; show detected status only where trustworthy | Can solve specialized thermal/memory issues | High hardware/firmware risk | No — **Not recommended** | per-model thermal/memory validation and rollback, outside mission |

## Proposed v3.1.0 implementation stages

### Stage A — Evidence and contracts

- Write fixture-backed parsers and capability records for CPU identity/topology, frequency source, hwmon sensors, swap/ZRAM and block device/mount mapping.
- Extend existing telemetry models/services; preserve `RouterInfoService`, `CpuTelemetrySampler`, `RouterMemoryTelemetry`, `RouterPortTelemetryService`, `WifiConfigurationDiscoveryService` and the shared router-context model.
- For each field record source, observation time, state and context version. Keep optional read-only SSH calls bounded and coalesce them with existing refreshes.
- No scans, package installation, service restarts or writes in this stage.

### Stage B — Hardware and physical network visibility

- Add compact Router & System hardware cards for verified CPU identity/topology/frequency, named temperatures/fan, memory/swap and storage.
- Extend Network port mapping with GL.iNet board-map evidence only where present and parseable; otherwise display current interface identity, speed/duplex/counters without inventing jack labels.
- Add provenance/freshness and explicit unsupported/unavailable states. Make thresholds and warnings evidence-based and keep the existing health pipeline as the sole classifier.

### Stage C — Safe diagnostics

- Add user-started DNS response-time comparison and bounded latency/loss checks through `RouterDiagnosticsToolService`/existing SSH session. Keep normal telemetry independent of probes.
- Present target, number of probes, measured duration, test origin and limitations. Use strict timeout and cancellation, no retry storms, no arbitrary host input without validation, and sanitized results.
- Keep internet speed tests host-side unless a router backend is verified and deliberately selected. Never launch a bandwidth test automatically.

### Stage D — AdGuard recovery reliability

- Improve existing backup/restore preview and validation; do not create parallel archive paths. Separate settings/config, binary, service file and query/data scope. Warn on data-bearing restore and preserve independent router/AdGuard credentials.
- Verify version/schema compatibility, archive bounds, free-space preflight, atomic restore/rollback and post-restore service/readback status using mocks and isolated profiles.
- Treat firmware-update persistence as an observed capability/status, not an unconditional promise.

### Stage E — Wireless research gate (not a v3.1.0 commitment)

- Obtain firmware-specific, documented contracts for per-radio legal channel/width options, current operation, DFS restrictions, scan completion/disruption and airtime counters across supported models.
- Only then consider a manual scan visualization. Keep neighboring-BSS observations distinct from measured airtime and do not use BSS count or RSSI as a congestion percentage.
- Keep any channel write as a later separately reviewed feature with staged review, explicit disruption warning, context guard, mutation authorization and authoritative readback. No automatic channel change.

## Navigation proposal

- **Overview:** concise health and resource summaries only; link to the detailed Hardware or Network page.
- **Router & System:** Hardware subtab for CPU, memory, thermal, fan and storage facts; retain firmware and router identity pages.
- **Network:** Interfaces/Ports subtab for physical mapping, negotiated link, counters, WAN/LAN role and freshness; Diagnostics tab for one-shot tests.
- **Wi-Fi → Radios:** retain the existing physical-radio presentation; add only verified source/freshness and optional operating capability metadata. Do not add channel management in the baseline.
- **DNS & Protection → AdGuard maintenance:** storage/backup/restore scope and validation improvements in place, without another navigation root.
- **Analytics:** continue to own traffic/application analysis; avoid moving telemetry to a second service or duplicating polling.

## Security, architecture and operational requirements

- Continue using RouterPilot’s authenticated router sessions and session coordination. Never send a command via a second unauthenticated or ad hoc SSH path.
- Prefer verified read-only RPC/UBUS. If SSH is necessary, use fixed, narrowly scoped commands and parsers; do not interpolate untrusted names into shell text. Avoid bulk `uci show` dumps unless required and redact before diagnostic retention.
- Scope every request/result/cache by router profile and active context version; discard stale completions after switching context. Use bounded concurrency, cancellation and cache lifetimes consistent with existing page-driven providers.
- Display measured/configured/capability/inferred values separately. Attach timestamp/source and use explicit unsupported/unknown/unavailable/stale states. Never show fabricated zeroes or guessed utilization.
- Avoid gratuitous periodic polling. Reuse current refresh coordinators, CPU sampler, DNS/Multi-WAN/port telemetry and Wi-Fi five-minute cache. Probe only on user action unless the signal is low-cost and already part of a shared health sample.
- Treat scans, benchmarks and rate tests as potentially disruptive. Show expected duration and traffic/CPU impact; require deliberate action. Never run CPU stress or bandwidth tests in the background.
- Router writes must use existing mutation services and staged review/confirmation, router-context checks immediately before dispatch, safe in-flight completion, readback verification and recovery feedback.
- Apply existing PassLock policy at actual command execution for any sensitive diagnostics or configuration action. PassLock is frozen for this roadmap: no feature may weaken or change it.
- No credentials, tokens, query contents, full MACs, serials, or raw sensitive command output in logs, telemetry or exported reports. Diagnostics must use existing redaction facilities and explicit export controls.

## Licensing and attribution

The toolkit repository’s `LICENSE` is the GNU General Public License version 3. Its README calls the license “GNU GPL v3.0”; RouterPilot identifies itself as GPL-3.0-only. GPLv3 is the same license version, so incorporating or adapting GPLv3 code into a combined derivative can be license-compatible with GPL-3.0-only, subject to satisfying the full GPL obligations. This is a technical compliance summary, not legal advice.

For this audit, the toolkit was used as a **technical reference**; no script code, UI assets or dependencies were copied into RouterPilot. Independent implementation from observed behavior/ideas does not automatically require importing the toolkit’s source or license notices. If future code adapts any expressive source, comments, UI text or distinctive implementation, retain the original copyright/author notice, identify modified files and dates where required, provide GPLv3 license text and corresponding source for the derivative distribution, and add an entry to `THIRD_PARTY_NOTICES`/license inventory. Confirm provenance and copyright ownership before copying because the public repository’s transfer does not itself establish every contributor’s rights.

The inspected toolkit repository does not show a separate bundled third-party dependency manifest. Its README names optional packages such as `lscpu`, `stress` and `ttyd`, uses `opkg` or `apk`, and documents downloaded/installed tools including Ookla Speedtest, `speedtest-go` on MIPS, LibreSpeed, iPerf3/OpenSpeedTest, `stress-ng` and OpenSSL. Those tools have independent upstream licenses and distribution terms. Do not bring them into RouterPilot merely because the toolkit can install them. If RouterPilot later adds a library, independently select a maintained compatible dependency and update notices; this roadmap proposes no new dependency.

## Validation strategy for future implementation

1. **Pure parser tests:** sanitized fixture strings for each known firmware/source family; malformed, missing and contradictory source states; units and overflow; unknown preservation.
2. **Service harnesses:** mocked router providers, deterministic time, cancellation, bounded concurrency and router-context changes. Assert a read-only feature produces no mutation dispatch.
3. **Capability matrix:** real-world evidence gathered separately by model, firmware build, operating mode and driver. No capability is generalized from one Flint 2 result to all GL.iNet routers.
4. **UI tests/manual checks:** light/dark themes, supported/unavailable state, stale/fresh labeling, responsive layout, keyboard navigation and accessibility. Verify that updating one telemetry source does not trigger duplicate polling or dispatcher work.
5. **Diagnostics security:** synthetic secrets and redaction tests for logs/export; verify outputs do not include credentials, tokens, query contents or unnecessary identifiers.
6. **AdGuard recovery tests:** temporary profiles and mock local/remote endpoints; corrupted/old backup, insufficient storage, failed restore and rollback; shared and dedicated credentials remain independent through restart/recovery.
7. **Operational checks:** only with explicit separate authorization, on a test router, and with a pre/post configuration diff and recovery plan. No live scan, benchmark, service restart or mutation is implied by this roadmap.

## Further investigation needed

- Per-model GL.iNet board port-map formats and whether they are stable/read-only across firmware revisions and AP/mesh modes.
- Reliable CPU model/frequency sources for MediaTek/Qualcomm SoCs and whether each kernel exports current per-policy frequencies.
- Mapping hwmon sensor labels to CPU, Wi-Fi, switch and ambient temperature on supported models.
- Actual fan controller/RPM coverage and support boundaries; read-only detection must be separated from tuning.
- Supported read-only hardware block topology/flash type on GL firmware without relying on names alone.
- Per-radio regulatory/DFS information and authoritative scan/airtime interfaces for each driver family. Connected Flint 2 discovery has not verified scan, DFS eligibility, airtime or channel-write contracts.
- Whether network diagnostics have an existing router-side native API that is preferable to shell probes; currently detected test binaries are not considered supported execution capability.
- AdGuard update/backup behavior across GL firmware upgrades, external AdGuard hosts, schema changes and query data retention; keep router-hosted/external location independent from credential source.
- Third-party dependency licensing and checksums/signature verification if a future feature needs any external tool or library.

## Deferred or rejected for v3.1.0

- Automatic Wi-Fi channel selection or channel writes; no verified legal/regulatory/disruption contract.
- “Find Best Channel” based only on nearby BSS count, RSSI or advertised channel lists; those are not airtime utilization.
- MIMO/spatial stream claims inferred from channel width, radio name or unvalidated antenna masks.
- Router-side speed tests, iPerf servers or stress tests running unattended or without explicit resource/bandwidth warning.
- Automated package installation/removal, package database repair, firmware upgrade/downgrade, SSH key management, browser terminal or arbitrary command execution.
- Fan curve/static fan changes, ZRAM tuning, firewall/route/VPN MTU writes or bandwidth shaping in this release. These can affect thermal safety, connectivity, security, throughput and hardware offload.
- Copying the toolkit wholesale, executing it as a RouterPilot dependency, or adding another independent polling pipeline.

## Recommended release scope

Target v3.1.0 at **trustworthy advanced monitoring and safer diagnostics**, not a general router shell. Recommended commitment: (1) source-labelled CPU/memory/temperature/storage data with freshness states, (2) physical network interface/port visibility that uses verified vendor mapping and gracefully falls back, (3) low-impact one-shot DNS/latency diagnostics with sanitized reports, and (4) a focused improvement to existing AdGuard backup/restore previews and recovery validation. Wireless channel scanning and management should be a separately gated research track until positive firmware-specific evidence exists. High-risk toolkit capabilities are explicitly excluded.

## Source reference index

All links are pinned to toolkit revision `0ed7104646f4ec6ee93a2e7621aba2d4c0fc5a09` for traceability.

- [Repository](https://github.com/GLiNet-Community-Scripts/GL-iNet_utils/tree/0ed7104646f4ec6ee93a2e7621aba2d4c0fc5a09)
- [Main script](https://github.com/GLiNet-Community-Scripts/GL-iNet_utils/blob/0ed7104646f4ec6ee93a2e7621aba2d4c0fc5a09/glinet_utils.sh)
- [README](https://github.com/GLiNet-Community-Scripts/GL-iNet_utils/blob/0ed7104646f4ec6ee93a2e7621aba2d4c0fc5a09/README.md)
- [CHANGELOG](https://github.com/GLiNet-Community-Scripts/GL-iNet_utils/blob/0ed7104646f4ec6ee93a2e7621aba2d4c0fc5a09/CHANGELOG.md)
- [GPL license](https://github.com/GLiNet-Community-Scripts/GL-iNet_utils/blob/0ed7104646f4ec6ee93a2e7621aba2d4c0fc5a09/LICENSE)

### Main-script line guide

- Package manager and repair: 478–828, 19419–19744.
- Web terminal setup/restore and output probing: 863–1060, 1396–1633.
- Hardware identity/frequency/cores/memory: 2489–2657.
- AdGuard service recovery: 2716–2812; storage: 4550–4614; update/channel: 3777–4248; lists: 4776–5240; direct access/auth: 5643–5679; backup/restore: 5910–6248.
- Physical network discovery/state/render: 2854–3105 and JSON projection from 3472.
- CPU feature flags and wireless PHY/radio parsing: 3322–3467; protocol capability parsing: 1643–1689.
- ZRAM: 7012 onward; fan controller restore/control: 7438 onward.
- SSH key management: 11989 onward.
- VPN MTU detection/probing/apply: 16629–17161.
- Remote LAN Access discovery, route/firewall actions: 17370–18919.
- Firmware update flow: 20069–21283.
- Benchmarks: CPU stress 22329; crypto 22464; disk 22565; memory 22637; DNS 22703; speed test 22775; server tools 22809 onward.
- Health checks/notifications/history: 24820–25182 and 29505–30168.

## Audit completion

This document is the standalone RouterPilot v3.1.0 technical audit and roadmap. It records source revision, script entry points, existing RouterPilot foundations, implementation opportunities, risks, priorities and validation guidance. No RouterPilot application source, project, dependency, settings, router configuration or runtime process was changed as part of the audit.
