# RouterPilot Changelog

## Release preparation — v3.0.7 — The Christmas Special — 2026-12-23

- The release review covers changes since the v3.0.6 tag, including Router & System navigation and presentation, Applications Analytics and preloading, external AdGuard Home support, updater channel safeguards, Query Log filtering, package responsiveness and profile isolation.
- The owner has manually confirmed the Applications navigation crash no longer reproduces with background population. Temporary crash-trace code has been removed after that confirmation.
- The canonical Debug rebuild and launch passed from `RouterPilot\bin\DevelopmentValidation\RouterPilot.exe`; the visible setup window was verified. The clean Release rebuild and installer build completed with zero warnings and errors. The installer reports ProductVersion 3.0.7.
- Regression harnesses passed for AdGuard Maintenance, Client Navigation, Data Statistics, PassLock (529 checks), Wi-Fi Radio, Port Forward, Activity Filter, Activity Log, CPU Telemetry, Plugin Action and Network Health. The VPN harness's local coordinator checks passed; its opt-in live mutation step stopped at the explicit confirmation prompt before any router write.
- The self-contained portable publish contains 530 entries, including the executable, application assembly, dependency manifest and runtime configuration. The annotated `v3.0.7` tag and stable release were published on 2026-12-23 with the installer, portable ZIP, checksum manifest and standalone release notes. The published binary sizes and SHA-256 values match the verified local artifacts.
- Authenticated live-router release checks were unavailable in this environment because the saved profile credential could not be decrypted. The owner has separately confirmed the Applications navigation fix in Visual Studio with background loading active.

## Development validation — Analytics Applications background preload — 2026-12-23

- The Data Statistics singleton now starts a one-shot Applications preload after the initial dashboard refresh confirms the active router connection, and after a selected router profile reconnects. It retrieves the router-reported application period, statistics, historical chart data, inventory and authoritative access states through the existing services; it does not set the reporting period or add a timer.
- Applications activation joins the app-owned preload instead of owning its cancellation. Leaving or re-entering the Analytics view no longer cancels or duplicates that operation. Successfully verified data is reused on re-entry for five minutes; explicit refresh and changed inventory can still trigger fresh reads.
- Preload is skipped while the Applications PassLock area requires unlock, cancelled on lock/profile change/application exit, and guarded by active router context before publication. A stale profile cannot publish into the new profile. The existing per-request concurrency limit remains three.
- Access-state results now publish as one UI-dispatcher batch after concurrent reads complete, so completion is not reported while the rows still show transient Checking states. Re-entry reuses a fresh result for five minutes; explicit refresh and changed inventory still request current data.
- Data Statistics WPF regression coverage passed for unload during active preload, continued population, reuse after re-entry without duplicate reads, PassLock blocking, profile cancellation and reloading the next profile. The fixture reported 92 synthetic applications, 67 dispatcher beats and a 329 ms maximum heartbeat gap; these timings are synthetic and variable, not a live-router startup measurement. PassLock passed 529 checks.
- Debug and canonical DevelopmentValidation were previously built with zero warnings and errors. The owner has since manually confirmed the Applications navigation crash no longer reproduces. Release validation is being rerun after removal of the temporary crash instrumentation; local authenticated router testing is unavailable because the saved router credential could not be decrypted in this environment.
- Client Navigation must be rerun after normal closure of the current DevelopmentValidation instance, which holds the shared output DLL.

## Development validation — Applications navigation during loading — 2026-12-23

- The first lifecycle correction added activation-generation and cancellation checks. Further owner testing showed app-owned background preloading was needed so navigation could continue during population. The final implementation shares the preload across view activation and teardown, with router-profile and PassLock cancellation safeguards.
- The owner subsequently confirmed that the crash no longer reproduces in Visual Studio while background population is active. The deterministic WPF fixture also exercises navigation away during delayed access-state reads and repeated tab switches.
- The deterministic WPF Data Statistics fixture now uses delayed access-state reads and exercises Applications → another tab → Applications while loading, including profile changes and repeated tab switches. It passed with 92 application rows, no stuck loading states and at most three concurrent access-state reads. Other reviewed Loaded/async-void views have their own view-model exception handling, cancellation or deactivation paths; no related failure was reproduced in those code paths.
- The historical crash did not produce a managed stack trace in this environment. Temporary crash instrumentation was removed after the owner confirmed the correction.

## Development validation — Custom AdGuard Home endpoint support — 2026-12-23

- Added an opt-in AdGuard Home address and port per router profile. The default remains the router address and existing AdGuard port 3000. Router HTTP clients and the RouterManager now resolve the AdGuard endpoint centrally, preserving HTTP/HTTPS selection and normal TLS certificate validation.
- Added address/port validation and reused the existing authenticated “Test connection” path. Custom endpoints require the existing separate AdGuard credential mode because GL.iNet router session tokens are scoped to the router; saved credentials remain DPAPI-protected per profile.
- External availability is read through the configured AdGuard API status endpoint, independent of the router’s built-in service state. Router-local AdGuard version/update checks, updater preflight, recovery inspection and cleanup are unavailable in custom mode and guarded from execution.
- The AdGuard Maintenance regression harness passes custom HTTP/HTTPS host and port, IPv6 formatting, default router:3000 behavior, and invalid address/port fixtures. Live external authentication, router-profile switching and API feature coverage require owner testing; no live router was contacted or mutated during validation.

## Development validation — Application responsiveness review — 2026-12-23

- Blocked Services activation refreshed an unchanged catalogue twice through UI-facing `ObservableCollection`s: the shared catalogue provider cleared/re-added all records, then `ProtectionViewModel` recreated every item and refreshed/sorted the filtered view again. Both layers now compare stable metadata; unchanged catalogues preserve instances, blocked-state properties are reconciled in a batch, and category/filter/summary notifications are skipped when nothing changed. A 1,000-item deterministic fixture measured the former clear-plus-add publication at 1.1 ms with 1,001 collection events; the repeated production reconciliation measured 0.4 ms with zero collection events. These synthetic measurements do not include live router latency or the actual view layout.
- Known Devices reconciliation previously checked every inventory client against the growing radio-client list (`Any` inside a loop). It now uses a normalized-MAC `HashSet`, avoiding quadratic duplicate detection while retaining the existing source precedence and profile checks.
- Packages were retested with the 10,000-record WPF fixture: parse/model/sort 105.7 ms; legacy dispatcher publication 363.6 ms with 10,000 notifications; bulk publication 1.4 ms with one notification; production response-to-publication 2.8 ms; search/filter 1.1 ms; virtualized grid measure/layout 78.1 ms; maximum dispatcher heartbeat gap 16.8 ms. This synthetic fixture did not reproduce an application-wide freeze.
- Existing lifecycle audit found Protection and Clients timers stopped on view deactivation; Query Log's additional 3-second feed is started only while its tab is selected and the user has left live feed enabled. Main router/network/protection views are cached, while several other page views are recreated on navigation. No duplicate timer was added.
- Remaining limitations: Blocked Services still uses an explicitly non-virtualized wrapping ListBox, so large catalogues realize all service cards; authenticated live-router timing and repeated-navigation memory/CPU soak measurements were unavailable. `AtomicJsonFileStore.Write` is synchronous and `DisposeVpnStatusSocket` synchronously waits during disposal; neither was changed without evidence that these paths account for the reported navigation/button stalls. UI responsiveness therefore remains subject to owner live acceptance.
- Validation: Client Navigation harness passed (including the new 1,000-item reconciliation fixture and the Packages fixture); Data Statistics WPF harness passed; AdGuard Maintenance passed; PassLock passed 529 checks. Canonical `Start-RouterPilotDevelopment.ps1` rebuilt the final source with zero warnings/errors and verified `RouterPilot\\bin\\DevelopmentValidation\\RouterPilot.exe` by process path and visible window (setup screen). No live router configuration changes were made.

## Development validation — Applications reporting periods and chart time labels — 2026-12-23

- Replaced the static Top Application Traffic period caption with a Past Hour / Past Day / Past Week dropdown. The selector initializes and resynchronizes from the observed `get_top_app_flow_statistics.period_seconds`; matching `get_flow_statistics.time` is required before publishing the combined inventory, chart breakdown and totals. Unavailable or mismatched period metadata fails closed for the combined application view.
- Applied the shared `RouterPilot.ComboBox` and `RouterPilot.ComboBoxItem` templates to the selector. Its control surface, popup and items use theme-aware resources for dark surfaces, text contrast, focus, hover, selection, disabled states, border and arrow.
- A router period change is sent only after a user selection, through the existing authenticated router manager, and only after a fresh status read confirms Data Statistics was already enabled and DPI is active. Programmatic synchronization and automatic refresh never call `set_statistics_rule`. The call includes GL.iNet's observed `enable: true`, `type: app` and selected time; no claim is made that this changes or preserves retention beyond the documented time-range behavior. GL.iNet docs describe 1-hour, 1-day and 7-day views and separately note that enabling Data Statistics disables Network Acceleration; the implementation's precondition avoids enabling statistics from an off state.
- Fixed repeated `00:00` weekly axis labels by formatting actual parsed Unix-second timestamps as `dd MMM` for week, `HH:mm` for hour, and date plus time for a day series crossing local midnight. Tooltips include the actual local date and time. No timestamps or bucket intervals are synthesized.
- Regression fixtures cover hour/day/week response durations, strict period alignment, mismatch/unknown rejection, weekly date labels, daily midnight context and actual WPF selector/theme resource bindings. Data Statistics and Client Navigation harnesses passed, including their WPF responsiveness fixtures. Canonical DevelopmentValidation rebuilt with zero warnings and errors and verified its executable path/window; it opened to setup, so authenticated router behavior and owner visual acceptance remain pending.

## Development validation — Connectivity initial activation refresh — 2026-12-23

- Connectivity activation and the existing dashboard telemetry refresh now coalesce on one in-flight Ethernet port refresh task instead of dropping activation when a retrieval is already running. The port retrieval uses its own cancellation source, independent of other Router & System telemetry reads.
- When no port inventory has been displayed yet, the status text identifies the initial loading state. Existing profile-manager identity checks continue to reject responses from a previous router.
- No additional timer or polling path was introduced. Automated and canonical validation are pending for this entry.

## Development validation — Maintenance relocation and sidebar order — 2026-12-23

- Added Router & System → Maintenance after Tailscale, hosting the retained Backup & Recovery and Diagnostics & Admin sections. Existing handlers, confirmation flows, and the shared MaintenanceViewModel remain in use.
- Routed legacy standalone Maintenance and saved Health/Snapshots destinations into Router & System. Global search now targets the new destination. Removed the standalone Maintenance sidebar button and placed Activity & Logs below Settings; Devices and Router & System are in the requested relative order.
- Network Health services and internal snapshots/recovery remain unchanged. No additional polling or router operations were added.

## Development validation — Maintenance Health and Snapshots retirement — 2026-12-23

- Removed the Health and Snapshots entries from the Maintenance tab strip and removed their global-search results. Legacy search targets resolve to the remaining Maintenance overview instead of an invalid tab.
- Health monitoring, warnings and notifications remain owned by the shared Network Health services and Dashboard. Snapshot services and firmware baseline/recovery paths remain intact; no user files were touched.
- Health and the user-facing Snapshot interface are retired from Maintenance. Shared Network Health and internal firmware snapshot/recovery services remain available. Backup & Recovery and Diagnostics & Admin are together in Router & System → Maintenance.

## Development validation — Applications chart tooltip refinement — 2026-12-22

- Replaced the oversized default traffic-chart tooltip with a compact rounded LiveCharts tooltip using the active RouterPilot surface, text and border theme colours. It presents a timestamp, visible series with colour markers, sorted recorded usage, an unavailable-measurement count and the total of displayed nonzero measurements. Interpolated chart samples are resolved to their recorded endpoints and are not reported as measured traffic.
- Added a snapped timestamp crosshair and hover-only scatter markers populated from exact recorded samples; markers clear when the pointer leaves and track the legend's series visibility. Tooltip placement uses LiveCharts boundary correction, and animations are disabled for lightweight pointer updates. Tooltip style follows theme changes; no router requests or new dependencies were added.
- Data Statistics regression assertions cover the chart's custom tooltip, crosshair and empty hover-marker setup. Live pointer interaction, visual readability across Hour/Day/Week, and owner acceptance in both themes remain outstanding.
- This records an earlier validation attempt; later canonical and Debug builds superseded it. The owner approved the tooltip presentation.

## Development validation — Application chart correction and period API investigation — 2026-12-22

- The Applications chart dropped the connecting path when timestamps were not strictly increasing: the visual interpolation helper treated out-of-order samples as missing-data boundaries, leaving singleton points. It now sorts each valid contiguous sample run before shape-preserving interpolation, while explicit missing or invalid samples remain gaps. Zero-byte samples remain valid recorded points. Series stroke thickness is 2 px.
- The compact chart legend now has transparent resting backgrounds, small colored indicators, theme-aware labels and a dimmed state when a series is hidden.
- The owner supplied observed `set_statistics_rule` parameters for Hour (`time: hour`), Day (`time: day`) and Week (`time: week`), all with `type: app` and `enable: true`. This is a router state-changing RPC, not merely a read parameter. The post-selection retrieval sequence, a read-only current-rule call (if available), and confirmation about issuing the setter only while Data Statistics is already enabled remain needed before implementing the reporting dropdown. No such RPC has been issued by RouterPilot development validation.
- Regression coverage now exercises reverse-ordered samples through the production WPF chart series, non-negative shape-preserving interpolation, a real zero sample and telemetry gaps. The Data Statistics WPF harness passed; one timing-sensitive run exceeded its dispatcher-gap threshold (570 ms), then a retry passed (310 ms). Owner visual acceptance remains pending.

## Development validation — Packages responsiveness and Applications chart — 2026-12-22

- Confirmed the Packages UI stall was caused by publishing thousands of package models through individual dispatcher-bound `ObservableCollection.Add` notifications. Package parsing, dependency analysis and sorting remain off the dispatcher; publication now uses one bulk collection reset, summary counts use one pass, and the virtualized DataGrid is no longer inside an outer ScrollViewer.
- The 10,000-record production-path fixture measured parser/model/sort at 81.3 ms, former per-item UI publication at 334.3 ms with 10,000 notifications, bulk publication at 2.2 ms with one notification, production response-to-publication at 2.4 ms, search/filter at 1.0 ms, virtualized DataGrid measure/layout at 62.5 ms, and maximum dispatcher heartbeat gap at 16.2 ms. These are deterministic harness measurements, not live-router measurements.
- Removed the Applications doughnut and its redundant chart legend. The full-width, 320-DIP Top 10 application history chart now uses thin unfilled series, no point markers, shape-preserving interpolated display samples, gap preservation, a compact clickable legend, and a compact proportional bandwidth breakdown below it. Actual recorded measurements remain unchanged and tooltip values reference recorded measurements.
- The owner later supplied the confirmed setter and response metadata; Hour/Day/Week selection and strict period alignment are implemented and covered by the Data Statistics regression harness.
- Automated validation passed: Client Navigation/package performance fixture, Data Statistics WPF fixture, AdGuard Maintenance harness, Plugin Action matrix and PassLock (529 checks). The Data Statistics fixture reported 18 dispatcher beats and a 303 ms maximum gap in its synthetic access-state test; this is distinct from the package publication measurements above.
- Canonical `Start-RouterPilotDevelopment.ps1` rebuilt the current tree with 0 warnings and 0 errors and verified `RouterPilot\\bin\\DevelopmentValidation\\RouterPilot.exe` by process path and visible setup window. Authenticated router behavior and owner visual acceptance remain pending.
- The staged Maintenance consolidation was later completed: standalone Maintenance navigation is removed, with Backup & Recovery and Diagnostics & Admin retained in Router & System → Maintenance.

## Development checkpoint audit — 2026-12-22

- Ethernet summary now reports only the number of confirmed connected physical ports. A supported telemetry response with no active links reports zero; unsupported or unavailable telemetry remains explicitly unavailable.
- Removed the collapsed legacy Router Logs and Packages expanders from System. The dedicated pages remain the only view hosts; Packages is created on tab selection and does not retrieve inventory until the user activates Load packages.
- Added a service-level single-flight guard for package inventory reads alongside the existing command CanExecute/loading guard. The Packages button remains disabled with an indeterminate progress indicator during retrieval and returns to its ready state through the command's `finally` path. The package inventory remains read-only and uses recycling virtualization.
- Regression harnesses passed: Client Navigation (including Query Log WPF selection persistence and package loading assertions), AdGuard Maintenance (including updater channel policy), Plugin Action, and PassLock (529 checks). Data Statistics passed on retry; one earlier run exceeded its responsiveness timing threshold, so that fixture remains timing-sensitive.
- Canonical DevelopmentValidation rebuilt from the current source through `Start-RouterPilotDevelopment.ps1`; XAML compilation succeeded with zero warnings and errors. The script verified the visible `RouterPilot — DEVELOPMENT` window at `RouterPilot\bin\DevelopmentValidation\RouterPilot.exe`. `git diff --check` passed (Git reported only configured LF-to-CRLF normalization notices). Owner live acceptance of the Query Log, Applications and Connectivity behaviors remains outstanding. No broader Maintenance consolidation was started.

## Development validation - Packages explicit loading

- Removes activation and router-profile-triggered package retrieval. Packages now remains responsive and not-loaded until the user explicitly chooses Load packages; the same control becomes Refresh packages after a successful read. Profile changes clear the prior router's inventory without initiating a request.

## Development validation - Router Logs and Packages workspaces

- Promotes Router Logs and package inventory to dedicated full-width Router & System tabs, retaining their existing views, filters, safeguards and lazy package loading. System no longer exposes those sections inline.

## Development validation - Connectivity live port refresh

- Corrects the activation-only Ethernet telemetry lifecycle: while Connectivity is visible, its existing port read now runs from the established dashboard refresh cadence. Consecutive samples update connected-port presence, negotiated speed, RX/TX rates and genuine activity state without navigation or a second refresh timer.

## Development validation - Connected Ethernet Ports refinement

- Connectivity now presents only confirmed active physical Ethernet links in stable physical-port order, with an explicit empty state when no link is detected and a separate unavailable state when telemetry cannot confirm connection state. The duplicate Wi-Fi refresh is no longer requested by this page.
- Tightens genuine per-port traffic indication to a high-contrast 350 ms native-WPF amber LED pulse with glow, while connected links retain a steady green LED. Motion is disabled outside the visible Connectivity page and when Windows reduces animation.

## Development validation - Ethernet port visual telemetry

- Replaces Connectivity's text-heavy Ethernet presentation with reusable native-WPF RJ45 socket tiles: eight contacts, recessed opening, themed surround, link and activity LEDs, status, negotiated speed and observed RX/TX rates.
- Port activity is calculated only from valid consecutive physical-port counter samples. It never uses aggregate WAN values or hardware-speed assumptions; missing counters remain visibly unavailable. Animation follows the active Connectivity view and Windows reduced-motion setting.

## Development validation - consolidated Router & System navigation

- Consolidates Ports and Wi-Fi into Connectivity, Multi-WAN and DNS into Internet & DNS, and System Monitor and Advanced into System. The existing read-only controls, role badges, tooltips, status indicators, charts, commands and theme resources are retained inside responsive card sections.
- Direct global-search routes now open the matching consolidated page. The paired existing telemetry reads are sequenced through their established cancellation-aware refresh paths so one read cannot cancel its sibling; no background polling or router writes were added.

## Development validation — streamlined Maintenance navigation

- Removes the redundant Maintenance Reports and Support tabs, their routes, global-search destinations and tab-specific export/copy handlers. Existing user-created report and diagnostic files are not touched.
- Retains diagnostics, diagnostic logging, recovery controls, error reporting and About-page support links. Cached legacy Reports or Support selections now normalise safely to the visible Maintenance overview.

## Development validation — AdGuard Home community beta channel safety

- Corrects the Maintenance AdGuard Home channel mismatch: recognised existing upstream beta installations now use the community updater's explicit interactive `--testing` channel rather than the stable-only release selector.
- Separates informational official-release availability from actionable community compatibility. An update is offered only after current community metadata, a matching architecture asset and checksum, supported firmware, available storage, expected firmware installation layout and the testing-script capability are verified.
- Pins a beta update session to the verified downloaded testing script hash and checks its advertised `--testing` support before the script is allowed to run. Stable updater behaviour remains on the established endpoint; no official fallback, forced mode or ignored-free-space option is generated.
- Adds deterministic updater-policy fixtures for stable/beta channel isolation, downgrade prevention, missing asset/checksum, stale metadata, unknown installations and insufficient storage. Router checks remain read-only and use the existing maintenance-check cadence.

## Development validation — firmware branch awareness and router identity isolation

- Adds About page visual refinements with a centred decorative rendering area and reduced-motion support. The existing fundraising panel and About-page workflows remain unchanged.
- Improves decorative rendering lifecycle, interaction pass-through, resource cleanup and bounded animation performance.
- Refines decorative rendering with varied vector shapes, particle limits and gradual visual transitions.
- Corrects Analytics Applications chart rendering: responsive plot height, bounded major ticks, theme-aware legend/axis/tooltip paints and subtle major gridlines now prevent the compressed, unreadable traffic plot while preserving reporting data and periods.
- Corrects Applications access-state synchronisation: explicit and view-activation checks now read the active router's current policy instead of reusing a previously verified presentation-cache entry. The bounded, read-only synchronisation preserves profile/revision safeguards and never writes policies automatically. The table now has one aligned header row and one concise verified/unavailable status line. Data Statistics regression coverage includes external policy changes, ten consecutive authoritative refreshes and no-write verification.
- Suspends v3.0.6 publication pending owner review of two community-reported firmware defects.
- Prevents a numerically newer public-catalog release from being recommended across a confirmed firmware branch. RouterPilot now requires matching explicit branch metadata and reports an unconfirmed branch instead of making an unverified recommendation.
- Excludes partner firmware images from generic model recommendations and retains the router's own read-only firmware response as the primary source.
- Associates firmware result, notification and persisted cache state with the saved router profile rather than the management IP address. Router switches clear the visible result immediately, retain valid same-profile cache only, and discard late responses from the previous router context.
- Adds deterministic coverage for stable, OP25, partner, ambiguous-branch and profile-isolation firmware cases. Final automated validation and owner acceptance remain pending.
- Refines the Router Firmware presentation with compact, accessible branch badges: Stable Release, OP25, Beta, Snapshot, Unknown Branch and neutral preserved identifiers. Badges expose the original detected identifier by tooltip and do not alter recommendation behaviour.
- Extends the same profile-scoped firmware summary to the main Overview System Monitor and Router & System Overview, including compact branch badges and navigation to the dedicated Firmware tab without additional firmware checks or caches.

## 3.0.6 — Enhanced Privacy & Access Control

- Expands PassLock with nine independently configurable policies: Analytics Applications; DNS & Protection Blocked Services, Schedules and Settings; Router & System SQM; Maintenance AdGuard Home and Tailscale; Devices; and main Settings.
- Strengthens the shared-session authentication lifecycle and protected-content gating across cached and restored navigation, global search, Known Devices and direct client-detail routes. Settings and Devices now conceal protected content after relock and dismiss protected client-detail windows.
- Corrects the secure Settings save boundary so all nine newer policy values persist, restore correctly and update the active policy after authorised save operations.
- Replaces the fundraising regression harness's historical fixed balance with deterministic aggregate, timestamp, cooldown, manual-refresh, correction/refund and offline-fallback fixtures.
- Improves the About-page Flint 4 Development Fund experience with activation and cached-view refresh, a five-minute automatic cooldown, non-overlapping manual refresh, clear retrieval/fallback state and retention of the last confirmed figures during failures.
- Improves firmware recommendations with branch-aware compatibility checks, profile-scoped cache and notification state, stale-response protection, and consistent branch-badge presentation across the Overview and Firmware pages.
- Improves Applications-chart readability with responsive plot sizing, bounded major ticks, theme-aware legend, axis and tooltip paints, and clearer major gridlines without changing reporting data or periods.
- Validation completed with 529 PassLock checks and the AdGuard Maintenance, Client Navigation, Wi-Fi Radio and Data Statistics / Analytics harnesses. Owner acceptance completed for PassLock (21/21) and fundraising (10/10).

See [`v3.0.6 release notes`](../docs/release-notes/v3.0.6.md) for release scope and validation details.

## Development validation — PassLock navigation and relock protection

- Fundraising reliability validation replaces the historical fixed-balance fixture with deterministic aggregate, timestamp, cooldown, manual-refresh, correction/refund and offline-fallback coverage. The About page now presents the latest bundled approved fallback immediately, refreshes on activation or cached return with a five-minute cooldown, and provides a non-overlapping manual refresh control. The published aggregate endpoint was verified at $133.88 USD against the $425 target; owner acceptance is complete.
- Corrects a production Settings Save defect where the secure PassLock command boundary copied only the original policies and discarded the nine newer policy values. The complete staged-save, persistence, restart, active-policy and authorized-disable workflow is now regression-tested for every new option.
- Stages 5A and 5B completed: the corrected Settings workflow passed 529 PassLock checks, Client Navigation regression validation, canonical development build and owner live acceptance for policy persistence and authentication behavior.
- Adds nine independently configurable PassLock policies for Analytics Applications; DNS & Protection Blocked Services, Schedules and Settings; Router & System SQM; Maintenance AdGuard Home and Tailscale; Devices; and main RouterPilot Settings.
- Extends the shared-session authorization lifecycle across protected navigation, including cached and restored tabs, programmatic destinations, global search, Known Devices and direct client-detail routes.
- Gates protected WPF content until authorization completes, corrects the Known Devices direct-detail navigation bypass, and keeps protected content concealed following cancellation or failed authentication.
- Adds full main Settings and Devices relock concealment, including protected draft discard, focus removal, Devices refresh deactivation and automatic dismissal of protected client-detail windows.
- Automated validation: PassLock harness 457 checks passed; Client Navigation, Wi-Fi Radio and Data Statistics harnesses passed; application compilation and XAML compilation passed with zero warnings or errors; `git diff --check` passed.
- Owner acceptance completed: PassLock 21/21 and fundraising 10/10 live checks confirmed.

## Community update — Flint 4 Development Fund

The Flint 4 Development Fund has received another generous contribution, bringing the total to $133.88 — an incredible 31.5% of the $425 target!

As a solo developer, I'm genuinely grateful for the support RouterPilot has received. Having dedicated Flint 4 hardware will make a real difference to future development and compatibility testing.

A huge thank-you to everyone who has contributed so far.

Built with passion. Improved by the community.

## 3.0.5 — Refinement and Visual Consistency Update

### User interface and experience

- Refines shared layout, typography, spacing, alignment and action presentation in the affected DNS & Protection, Analytics and About experiences.
- Reuses the established theme-aware segmented Enable/Disable selector styling where applicable, while preserving existing staged settings, commands and confirmation safeguards.
- Improves long-value handling with constrained layouts, text trimming and full-value tooltips, and retains responsive scrolling where a smaller window cannot fit all content.
- Improves light and dark theme consistency for the updated controls, status presentation and support content.

### DNS & Protection

- Redesigns blocklist entries into a compact two-line layout with stable metadata and management actions.
- Trims long subscription URLs safely, retains full URL tooltips and provides a Copy URL context action without allowing URLs to displace adjacent controls.
- Clarifies enabled and disabled presentation, rule counts and readable culture-aware update timestamps while keeping missing, invalid and zone-less source values explicit.
- Retains existing AdGuard Home communication, rule-count semantics, confirmation flows, refresh behaviour and destructive-action safeguards.

### Flint 4 Development Fund

- Adds an optional About-page Flint 4 Development Fund with a native, theme-aware thermometer-style progress indicator and existing Buy Me a Coffee support link.
- Establishes a **$425.00 USD** target for dedicated Flint 4 development and testing hardware, beginning with the confirmed aggregate balance of **$70.00 USD** (**16.5%** funded; **$355.00** remaining).
- Uses a bundled confirmed snapshot for immediate first-launch and offline display, with a newer valid public aggregate snapshot and locally cached valid snapshot able to replace it without double-counting contributions.
- Keeps fundraising support entirely optional and recognises feedback, testing and suggestions as equally valuable ways to support RouterPilot.

### About page and project information

- Refines About-page support content, fundraising hierarchy and project presentation.
- Updates developer-facing wording to reflect RouterPilot as independently developed and maintained by a solo developer, supported by its community.
- Uses the application’s authoritative version information for the updated About presentation and release metadata.

### Stability and reliability

- Clarifies the Debug startup message when another RouterPilot executable already owns the shared single-instance mutex. The protection remains intact and users are directed to close the existing window or use its tray Exit command before starting another build.
- Adds regression coverage for blocklist presentation values, fundraising snapshot validation and selection of the newest valid confirmed fundraising state.
- Validated with the canonical development launcher, Release build and existing regression harnesses. Normal-profile visual acceptance remains a final owner check.

See [`v3.0.5 release notes`](../docs/release-notes/v3.0.5.md) for scope and validation limitations.

## 3.0.4 — Wi-Fi visibility and usability update

- Adds colour-coded Main, Guest, IoT and Unknown network role badges across Wi-Fi Overview and Wireless Networks. Roles come from router configuration, not SSID names.
- Separates connected-client distribution by frequency and network role, with deduplication, unknown classifications and stale/unavailable data messaging.
- Uses existing device inventory names in Wi-Fi recommendations and opens matching client details when a reliable identity is available.
- Adds network tooltips and clipboard actions for available SSID, role, frequency, channel, security and a non-sensitive summary. Passwords and authentication credentials are excluded.
- Reuses existing router data and refresh paths without extra polling, router queries or configuration writes.

See [`v3.0.4 release notes`](../docs/release-notes/v3.0.4.md) for details.

## 3.0.3 — Security, Wi-Fi & Reliability Update

- Adds optional shared-PIN PassLock protection for Wireless Networks, VPN and Port Forwarding, with Privacy & Security protected automatically while PassLock is enabled.
- Restores independent AdGuard Home authentication using its native login session when router and AdGuard credentials differ; improves profile isolation, session recovery and remembered/temporary credential handling.
- Adds wireless network editing, current-password retrieval and QR sharing, with staged review and mutation safeguards; Radios distinguishes configured channel selection from actual operation where reported.
- Adds the Applications subtab and shared application access states, filters and verified control presentation while retaining existing Analytics traffic charts and history.
- Improves CPU utilisation sampling from successive kernel counters, Settings presentation, and weak-signal health classification. Update checks remain read-only and do not install updates automatically.

See [`v3.0.3 release notes`](../docs/release-notes/v3.0.3.md) for scope, limitations and release validation.

## 3.0.2 — Reliability and quality of life update

- Improves separate AdGuard Home credential handling for router-hosted installations, connection testing, secure password remembering for the current Windows user, password reveal controls and credential presentation while preserving router-login authentication and recovery.
- Shares the existing live traffic graph and history between Overview and Analytics; adds compact Overview axis presentation while retaining the approved dashboard layout.
- Checks for firmware and Tailscale releases after a successful router connection and periodically while RouterPilot is running. Manual checks remain available; updates are never installed automatically. Official and Admon community Tailscale channels remain distinct.
- Reduces transient Overview stale-data warnings with a presentation debounce, improves latest-release navigation, and corrects the ActivityLogHarness dependency configuration.
- Regression coverage includes authentication recovery, data statistics, Network Health, Port Forwarding, activity filters, client navigation, plugin actions, VPN local coordination and maintenance behavior.

See [`v3.0.2 release notes`](../docs/release-notes/v3.0.2.md) for release preparation details and validation limitations.

## 3.0.1 — AdGuard connection reliability update

- Coordinates GL.iNet RPC session acquisition so concurrent AdGuard consumers await one authentication attempt and safely reuse a valid router session.
- Treats temporary router-side challenge rejection separately from confirmed login rejection, with bounded automatic recovery and no credential retry storm.
- Prevents an AdGuard startup state from remaining Pending indefinitely; unavailable and authentication-failure states are explicit.
- Retains the last successful AdGuard statistics during a temporary connection interruption, clearly marked stale and scoped to the active router.
- Adds deterministic fixtures for session coordination, transient challenge recovery, credential rejection, router-context cancellation, statistics compatibility and stale-statistics presentation.

RouterPilot continues to use the existing saved router credentials for AdGuard Home installed directly on a GL.iNet router. This release does not assert an AdGuard Home v1.0.2 API breaking change or resolve every possible router-side authentication failure.

See [`v3.0.1 release notes`](../docs/release-notes/v3.0.1.md) for the focused maintenance-release notes.

## 3.0.0 — Public testing

RouterPilot 3.0 is a new chapter focused on making home-network management understandable. This is a public testing release; capabilities vary by GL.iNet model, firmware, permissions and installed services.

### Tailscale maintenance and stability

- Reports installed Tailscale CLI, installed daemon binary and running daemon versions independently; a stopped service is shown as not running and does not prevent installed-version comparison.
- Checks official stable Tailscale releases and the Admon community updater channel independently. Update availability follows the community build available to the updater, while a newer official release is shown as separate information.
- Presents verified installed/up-to-date status separately from the official-release notice. Updates remain user-initiated and are never automatically run.
- Corrected the Tailscale status text style to use the existing theme-aware `Text.Body` resource instead of an undefined resource, addressing the Maintenance view XAML load failure.
- Visible-window Maintenance/Tailscale acceptance, live update checks and isolated MSI upgrade testing have not been completed in this packaging run and remain manual checks.

### Product experience

- Refined the Overview with compact Internet, AdGuard Home and connected-device summaries, Network Health, router resources, traffic and recent activity.
- Reorganized Wi-Fi, Network, Analytics, DNS & Protection, Router & System, Activity & Logs and Settings around clearer management purposes.
- Added the active router identity and connection state to the global header and removed duplicate router summary presentation.
- Standardized shared typography, controls, tooltips, responsive card sizing and light/dark theme resources.
- Reworked Settings → About with dynamic application version information, project resources, community acknowledgements and optional support links.

### Devices, Wi-Fi and network

- Refined the Clients & Devices inventory with current presence and attachment summaries, search, filtering, friendly names and device details.
- Shared the full device details experience with Network Map and Wi-Fi map entry points, including supported device-specific AdGuard statistics.
- Retained the Wi-Fi radial map, observed RSSI acquisition and iwinfo fallback; recommendations use measured information.
- Improved Network Map device interaction and navigation, DHCP reservation-name resolution, and full-width network summary panels.
- Combined GL.iNet and OpenWrt/LuCI forwarding-rule discovery where supported, with source coverage and independent rule controls.

### Analytics and protection

- Clarified live traffic rates, accumulated usage and capability-dependent historical statistics.
- Consolidated DNS query monitoring into DNS & Protection → Query Log, preserving history, search, filters, details and current domain policy controls.
- Retained filtering, blocked services and schedules while improving shared switch and tooltip presentation.
- Coordinated AdGuard startup authentication and automatic recovery for transient failures without requiring an unchanged Settings Save.

### Router & System and Activity & Logs

- Grouped router overview, system monitoring, firmware, maintenance and specialist package information under Router & System.
- Distinguished installed package inventory from package-index availability.
- Consolidated application activity, notifications, maintenance and developer diagnostics into one Activity & Logs timeline with combined filters and display-only pause/resume.
- Added sanitized startup diagnostics and tightened the canonical development launcher’s single-instance/path verification.

### Community feedback and regression coverage

- Added deterministic fixtures for device presence and attachment classification, reservation naming, forwarding discovery coverage, package capability states and independent Port Forwarding row controls.
- Expanded regression harness coverage for AdGuard recovery, Activity filters, device navigation, data statistics, Network Health, Port Forwarding, plugin actions and VPN local coordination.
- Exact Flint 2 / GL-MT6000 GL.iNet v4.9.1-op25 compatibility remains unverified unless tested on that environment.

### Community & supporters

- [**@gfondeur**](https://forum.gl-inet.com/u/gfondeur) — Project contribution and support.
- [**@pokeefe0001**](https://forum.gl-inet.com/u/pokeefe0001) — Valuable community feedback, testing and support.
- Thank you to both supporters and to the wider GL.iNet community for helping RouterPilot continue to grow.

See [`v3.0.0 release notes`](../docs/release-notes/v3.0.0.md) for the full public testing notes and validation limitations.

## 2.4.6

### VPN and WireGuard reliability

- Improved WireGuard operation-state handling, stale-operation protection, cancellation handling and authoritative post-operation reconciliation.
- Added clearer incomplete-connection handling for the existing WireGuard handshake detector, including a recoverable `Connection did not complete` path when the detector has the required evidence.
- Expanded safe VPN diagnostics, including the DEBUG-only sanitized Capture PIA State snapshot. No credentials, keys, endpoints, addresses or MAC values are exported.
- Testing confirmed that an individual generated concrete configuration can fail through both RouterPilot and the stock GL.iNet client, while the same healthy configuration can connect through both. This release improves RouterPilot's lifecycle, verification, detection and recovery UX; it does not claim to diagnose an upstream provider-server handshake cause.

### Private Internet Access server management

- Added authoritative PIA-specific provider detection using safe GL.iNet provider metadata rather than development-router numeric IDs.
- Added PIA Server Management with Refresh Servers, location selection, Apply, Apply & Connect and Regenerate VPN Server.
- Apply resolves the current logical PIA target, generates once, reads fresh configuration metadata, assigns the fresh configuration while preserving Primary routing policy, verifies the assignment, and remains disconnected.
- Apply & Connect runs the verified Apply lifecycle first and then uses the existing Connect path. It has no shortcut payload, automatic retry or automatic regeneration after a failed connection.
- Regenerate VPN Server explicitly regenerates the same logical PIA location once, resolves and verifies the fresh configuration, reassigns Primary, and leaves the VPN disconnected for the user to connect.
- Handles current provider hostname rotation and treats GL.iNet numeric provider configuration IDs as ephemeral transaction-local identifiers rather than durable server identity.
- Refresh Servers is now the interactive catalogue gate: selector, Apply and Apply & Connect remain unavailable until a successful current-context refresh returns usable locations.
- PIA management is hidden when PIA is absent or provider identity is ambiguous. Normal compatible VPN controls remain available for non-PIA configurations; advanced provider management is specifically validated for PIA.

### Operational Devlog and diagnostics

- Expanded the bounded, safe operational Devlog with application, router/authentication, RPC, Dashboard, VPN and PIA lifecycle events, timings, outcomes and operation identifiers where available.
- Added safe RPC dispatch/completion visibility using only service, method, duration and outcome; request/response payloads are never logged automatically.
- Suppressed repetitive `RpcConnection.Reuse existing RouterManager` noise while retaining useful connection lifecycle and individual RPC activity.
- Devlog defence-in-depth redaction excludes passwords, provider credentials, sessions, tokens, cookies, WireGuard keys, peer keys, Wi-Fi credentials, MAC values, raw RPC data and DNS-query/client data.

### Interface

- Fixed theme-aware ComboBox presentation in Devlog Level/Category filters and PIA location selection, including popup background, item foreground, hover and selected states in both Dark and Light themes.

### Validation

- The corrected PIA lifecycle was compared directly with the stock GL.iNet PIA workflow on a real router without publishing private router or account data.

## 2.4.5

### SQM

- Added a dedicated Router → SQM tab with native GL.iNet Smart Queue Management controls where the router exposes the native SQM API.
- Added guarded staged editing for SQM enable state, upload/download limits and supported queue rules, with authoritative read-back verification.
- Preserved a read-only legacy SQM fallback when the native API is unavailable and improved SQM control theme/layout presentation.

### Router

- Moved connected-router firmware information, update checks and firmware lifecycle tools to Router → Firmware.
- Removed the redundant Recent router events card from Router Overview; Router → Logs remains the canonical log viewer.

### Clients

- Improved Client Details with clearer connection and device context plus client-specific VPN routing status based on the existing shared VPN state.

### AdGuard Home and Protection

- Added an optional dedicated AdGuard Home username and securely protected password, while retaining router-login authentication as the default.
- Improved Light and Dark Mode presentation of the blocklist editor dialog.

### Interface

- Refined the About support area and added a PayPal support link alongside GitHub Sponsors and Buy Me a Coffee.

## 2.4.4

### VPN

- Added visibility of devices assigned to client-specific VPN routing, with authoritative assignment and available device-presence status shown separately.
- Separated VPN Client and Tailscale into dedicated internal VPN tabs while preserving existing tunnel, profile and Tailscale behaviour.
- Preserved the Overview distinction between client-specific VPN routing and the default Internet route.

### Router telemetry and interface

- Aligned Recent traffic sample rates with RouterPilot's normal KiB/s and MiB/s traffic-rate formatting.

### Router Logs

- Added a dedicated Router Logs tab within Router.
- Limited the bounded recent list to the newest 100 entries.
- Improved search and filter presentation, including theme-aware filter controls.
- Moved Selected event details above the log list and stabilized its layout when messages wrap to multiple lines.
- Improved row-selection presentation and spacing beside the Router Logs scrollbar.

## 2.4.3

### Memory and router telemetry

- Aligned router memory reporting with the authoritative memory telemetry and made Used, Available, Buffered and Cached values consistent across Overview, Router System and Router Performance.
- Added detailed Used, Available, Buffered and Cached memory values to the Overview and Router Performance cards, using the same normalized values as Router System.
- Applied refreshed memory snapshots together across RouterPilot so memory values and percentage update promptly after an existing refresh without requiring navigation or a separate memory poll.
- Improved the Router Performance Memory / Storage layout with labelled storage values, responsive sizing and clearer spacing beside the scrollbar.
- Aligned the Overview CPU, Memory and Router Temperature cards to the same outer height while preserving the detailed memory information.

### VPN and connectivity

- Improved AdGuard Home recovery after Windows sleep/resume so a transient early resume failure does not prevent automatic recovery once connectivity is available.
- Corrected Overview Internet status so a connected VPN tunnel is shown as "Connected via VPN" only when the router's default Internet traffic is routed through it; client-specific and unknown routing scopes remain "Connected" while VPN details stay visible.

### Clients

- Fixed client presence refresh so clients absent from a newer authoritative inventory do not remain shown as recently active indefinitely.

### Interface and reliability

- Fixed RouterView style-resource loading that could cause a runtime XAML navigation failure.

## 2.4.2

### AdGuard Home and DNS

- Added AdGuard Home average DNS processing time to DNS Activity, replacing the redundant Search summary card.
- Simplified the processing-time card subtitle to "AdGuard Home DNS".
- Fixed timed Protection actions so transient Pending state is reconciled after Enable and Disable operations, and protection controls do not remain unnecessarily unavailable.
- Improved AdGuard Home recovery after Windows sleep/resume so stale connection state cannot prevent a later Protection refresh from establishing a fresh connection once connectivity is available.

### Router Health and notifications

- Fixed Router Health View actions so supported attention items navigate to their relevant RouterPilot destination.
- Welcome/update notification acknowledgement is now persisted per RouterPilot version, so a notification marked as read does not reappear on every launch of the same version.

### Clients and analytics

- Limited Recent traffic samples to the five most recent entries without changing retained analytics history.
- Limited Client Details recent DNS activity to the ten most recent entries without changing underlying DNS history.
- Fixed text clipping in Client Details.
- Centered the Application Traffic details window relative to RouterPilot.

### Interface and accessibility

- Improved dark-mode text contrast across affected Network, Applications and Clients surfaces.
- Fixed clipping of the Tailscale summary button.

### Documentation

- Corrected the README summary for the previous v2.4.1 maintenance release.

## 2.4.1

### Fixed

- Fixed stale VPN connection-failure messages remaining after the relevant VPN configuration or authoritative connection state changed.
- Improved HTTPS certificate-validation diagnostics so self-signed trust, expired and not-yet-valid certificates, hostname mismatch, changed certificates and unknown TLS failures are distinguished more accurately.

### Security

- Explicit certificate trust remains required.
- Changed certificates are never silently accepted.
- TLS validation has not been weakened.

## 2.4.0

### Client identity and navigation

- Added a configurable client-name preference: **Automatic**, **Router**, **AdGuard**, or **Configured names**. Configured names uses a deterministic priority: router DHCP reservation name, then configured AdGuard Home client name, then RouterPilot name.
- Applied the selected name consistently across supported client identity views, including Clients, selected-client details, DNS Activity, Network Map, Known Devices and other client-aware presentation.
- Added a quiet name-source indicator in client details so it is clear whether the currently displayed name came from RouterPilot, the router, or AdGuard Home.
- Preserved safe per-client fallbacks when a configured name is missing, unavailable or ambiguous; configured friendly names never become client identity keys.
- Added direct, identity-safe navigation from DNS Activity and Network Map to the correct Client details, including when different clients share the same friendly name.
- Improved DHCP reservation presentation to show the router's actual configured reservation name without changing source-specific configuration views to follow the client display preference.

### Clients interface

- Added the compact Client names selector above the client cards, with clear option labels and immediate updates when the preference changes.
- Reorganised the Clients controls into clearer search/sort, action, naming and filter groups. The four client filters now stay together at normal widths and reflow naturally on narrower windows.
- Improved client-name search and name-based sorting so they use the name currently shown to the user while retaining existing technical identifier search.

### Maintenance

- Added dedicated AdGuard Home and Tailscale Maintenance workspaces showing installed and official latest-stable versions, service state, update status and update options.
- Added safe update availability checks: update actions are enabled only after RouterPilot has confirmed that an update is available.
- Added the built-in interactive Maintenance console for supported AdGuard Home and Tailscale maintenance operations, with visible output and interactive input instead of requiring a separate terminal for those workflows.
- Added read-only recovery-state inspection for the community updater integrations, including available backup and restore preconditions and a guided firmware-binary Tailscale restore workflow when its router preconditions are met. RouterPilot does not automate destructive AdGuard Home configuration reset or archive restoration.
- Added the router's running kernel release to Maintenance System Information.
- Simplified Maintenance Overview by removing duplicate community-updater controls; updater workflows and attribution remain on their dedicated Maintenance tabs.

### VPN

- Improved GL.iNet VPN profile discovery so configured client profiles remain visible when inactive, when another profile is active, or when live runtime state is temporarily unavailable.
- Clearly distinguishes an empty configured-profile inventory from an unavailable inventory, while retaining configured profile information whenever it can be read.

### Reliability and polish

- Fixed a crash that could occur when returning to Clients after Maintenance or other network activity.
- Improved Maintenance console startup, input forwarding, window placement and close behaviour to keep RouterPilot responsive during and after interactive maintenance work.
- Hardened AdGuard Home Maintenance refreshes during router switching and improved official stable-release selection.
- Improved dark-theme styling for Plug-ins controls.
- Updated public community-updater attribution to Admon while preserving the applicable third-party licence notices.

Compatibility note: VPN profile handling uses generic GL.iNet client-profile contracts; live Flint 4 validation was not available during development.

## 2.3.2

- Added Plug-ins package inventory with search, filters, package-index refresh, and safe per-package install, update, and uninstall actions.
- Added a selected-package workspace that keeps package actions and status visible beside the inventory.
- Improved package mutation safety by protecting system packages and packages required by installed dependencies.
- Improved DNS traffic-session statistics, Router Logs search styling, and Router card presentation.

## 2.3.1

### Added
- Added Connect and Disconnect controls for configured GL.iNet VPN client tunnels.
- Added Tailscale service management and LAN/WAN access controls with same-tab reconciliation.

### Fixed
- Fixed configured VPN tunnels disappearing when optional profile or runtime enrichment is unavailable.
- Fixed VPN disconnect presentation so a disconnect operation is not shown as Connecting.
- Fixed Tailscale status and statistics being cleared during unrelated VPN operations.
- Fixed router public IP reporting to use router-authoritative data.

### Reliability
- Improved AdGuard Home recovery and session rebuilding after long Windows sleep or resume events.

## 2.3.0

### Router intelligence
- Added a dedicated Router workspace with Overview, Ports, Wi-Fi, Multi-WAN, DNS, Performance and Storage views.
- Added read-only router identity, firmware, uptime and connection-state presentation.
- Added Ethernet port link, speed, duplex, error and drop telemetry.
- Added router CPU, memory, load, temperature and storage-resource visibility.
- Added router-authoritative DNS telemetry independent of AdGuard Home availability.
- Added Multi-WAN interface, active-path and failover-state visibility.
- Added clearer loading, unavailable, unsupported and stale-state semantics across router views.

### Network & traffic processing
- Added Wi-Fi radio, band, channel, signal and client-association intelligence.
- Added Network Map topology with router, client relationships and selected-node details.
- Improved DHCP lease, reservation and client-aware navigation.
- Improved port-forwarding management, validation, enabled-rule presentation and client context.
- Added Network Health with evidence-based attention observations.
- Added Internet Quality measurements and bounded latency/DNS timing history.
- Added read-only Flint 2 advanced network configuration telemetry.
- Added network mode, Guest/IoT, IGMP, NAT masquerading, SQM, DPI and router-service state visibility where authoritative.
- Added human-readable SQM queue-discipline and shaping presentation.
- Added Traffic Processing summaries with capability-aware acceleration semantics.
- Scoped Network Configuration and Traffic Processing to Network Overview.
- Preserved unavailable and unknown states instead of fabricating disabled or healthy values.

### Clients
- Added persistent Known Devices and client-presence history.
- Improved client identity reconciliation across router, DHCP, Wi-Fi, mDNS and AdGuard observations.
- Added manufacturer/vendor context without claiming exact hardware models.
- Added favourites, online/offline filters and visible/total client counts.
- Added client detail views with DNS activity, Wi-Fi quality and connection history.
- Added direct client navigation from search, DHCP, port forwarding and DNS activity.
- Improved handling of randomised/private MAC addresses and missing endpoint data.

### VPN, Tailscale & protection
- Promoted VPN into a focused workspace with live GL.iNet tunnel telemetry.
- Added read-only Tailscale status, version, addresses, login/connection state and peer visibility.
- Added VPN diagnostics and clear unavailable/incompatible states.
- Expanded Protection and AdGuard Home observability, blocklists, blocked services, filters and DNS rewrites.
- Added protection insights and direct navigation from blocked domains to DNS activity.
- Improved distinction between genuine zero DNS activity and unavailable telemetry.
- Improved AdGuard Home availability detection when GL.iNet firmware exposes a running process without a reliable init-script status response.
- Removed the low-value standalone Firewall & Inbound Access presentation while retaining port-forwarding facts in Network.

### Data Statistics
- Added router DPI application analytics with top applications and full application tables.
- Added per-application device traffic and application detail views.
- Added bounded traffic-session history, WAN counter baselines and safe rebaseline handling.
- Improved Data Statistics loading, disabled, unsupported and unavailable presentation.
- Preserved explicit application protection controls where supported by the router.

### Maintenance & firmware
- Redesigned Maintenance as a shared tabbed workspace for Overview, Health, Snapshots, Firmware, Logs & Events, Reports and Support.
- Added Network Health and configuration insights to the Maintenance Health view.
- Added configuration snapshots with schema versioning, privacy filtering, persistence and change detection.
- Added a local change journal with router/profile scoping and bounded persistence.
- Added Firmware Update presentation that clearly separates installed/latest GL.iNet firmware from OpenWrt system information.
- Added GL.iNet public firmware catalog lookup and explicit update status semantics.
- Added pre-upgrade baseline and post-upgrade comparison workflow without firmware mutation.
- Added an in-app release-notes modal for the selected latest GL.iNet release without downloading notes files.
- Added Logs & Events as the canonical home for Router Logs, Event Timeline and Maintenance History.
- Removed duplicate Maintenance History presentation from Support.
- Added privacy-safe Home Network, configuration comparison and support reports.
- Added sanitized, read-only GL.iNet/OpenWrt capability discovery for future management planning.
- Removed the low-value Guided Diagnostics workflow and consolidated useful observations into Health and canonical feature pages.

### Settings & interface
- Reorganized Settings into General, Router & Connections, Notifications & Refresh and Advanced tabs.
- Preserved all existing settings keys, defaults, serialization and save behavior.
- Applied the established RouterPilot tab styling to Settings.
- Left-aligned Settings content with a shared content boundary and responsive narrow-window behavior.
- Removed redundant Router, Theme and Save State summary cards from the Settings shell.
- Improved support action button sizing and wrapping at normal and narrow widths.
- Added consistent button/card spacing and removed clipped labels in Maintenance Support.
- Added a dedicated blocked-domain count column so counts and View activity actions remain readable.
- Improved search aliases and deep links to canonical feature destinations.

### Storage & router services
- Added external USB/storage discovery from router block topology and mountd data.
- Added read-only Samba/share visibility, including GL.iNet samba4 configuration parsing.
- Added WebDAV, DLNA, NAS and related service-state observations where authoritative.
- Kept service state separate from Traffic Processing presentation.

### Reliability
- Hardened refresh coordination across navigation, router/profile changes, disconnect/reconnect and Windows sleep/resume.
- Added stale-result rejection and cancellation safeguards for shared router operations.
- Preserved application-owned shared ViewModel state when transient views unload.
- Improved recovery after resume without replaying router mutations or creating probe storms.
- Added bounded operation gates and safer failure classification for optional router services.

### Installer, dependencies & compatibility
- Removed legacy NU1701 dependency warnings through targeted package/dependency cleanup.
- Corrected WiX major-upgrade authoring and eliminated WIX1076/ICE61 warnings.
- Preserved the public UpgradeCode and normal major-upgrade behavior.
- Standardized the release build on the supported Windows 10 build 19041 target and Windows 11.
- Maintained GPL-3.0-only licensing and privacy-safe diagnostics/report exports.

### Fixes & polish
- Removed duplicate and low-value navigation without deleting the underlying telemetry services.
- Improved semantic status wording for unknown, unavailable, unsupported, disabled and running states.
- Fixed live traffic counter source selection and invalid-sample handling.
- Fixed firmware release-note presentation and latest-version source separation.
- Improved responsive layouts, content alignment, card density and button sizing across touched pages.
- Expanded parser, navigation, traffic-session, Data Statistics and Network Health regression fixtures.

# RouterPilot v2.2.0

## Clients
- Improved device identification using router, DHCP and mDNS information.
- Improved manufacturer identification and handling of private/randomised MAC addresses.
- Improved Known Clients consistency, selection and refresh behaviour.
- Added filters for missing IPs, unknown devices and online devices, plus visible/total client counts.
- Improved per-client DNS attribution and unavailable-state handling.

## Tailscale
- Added read-only Tailscale status for supported GL.iNet routers, including device information, addresses, version and peers.

## System Health
- Added router temperature to System Health.
- Added RouterPilot temperature guidance for supported Flint 2 / GL-MT6000 routers.

## DNS / AdGuard Home
- Improved client correlation and endpoint normalisation.
- Improved distinction between genuine zero DNS activity and unavailable DNS statistics.
- Clients whose DNS bypasses AdGuard remain visible while unavailable DNS telemetry is not represented as genuine zero activity.

## Interface
- Improved Clients / Known Clients mode presentation and card consistency.
- Standardised search controls and refined the About / Support Development layout.

# RouterPilot v2.1.1

## Changed
- Reorganized the About page to keep Support Development easy to find while grouping project, help and legal links in a dedicated Resources area and moving Updates into the lower utility area.
- Added an optional Buy Me a Coffee support link to the About page.

## Fixed
- Fixed missing magnifying-glass icons and the missing empty-state placeholder on Protection Blocklists, Protection Blocked Services, Clients, Global Search, and Logs search fields.
- Standardized these search controls with the DNS Activity search presentation while preserving the existing Search placeholder and filtering behavior.

# RouterPilot v2.1.0

## Added
- Added Saved Routers for keeping multiple router configurations while monitoring one active router at a time.

## Router Profiles & SSH
- Added configurable SSH ports for individual router profiles.
- Added per-router SSH authentication method support.
- Added support for password and private-key SSH authentication.
- Improved credential isolation when switching between router profiles using different SSH configurations.

## Changed
- Improved active-router switching, profile-aware Settings, and credential isolation when changing routers.
- Improved Protection configuration presentation, blocklist ordering, Notification Centre control sizing, and general UI consistency.

## Fixed
- Prevented stale router-session results from appearing after a router switch or reconnect.
- Corrected AdGuard Home Query Log retention display.

# RouterPilot v2.0.3

## Fixed
- Fixed inconsistent Network Health status between the Dashboard and Network → Health.
- Fixed a startup recursion issue that could terminate RouterPilot with a System.StackOverflowException.
- Fixed Firmware health remaining on “Checking...” and its View action so it opens Maintenance → Firmware directly.
- Improved Dashboard Network Health navigation and removed the redundant navigation action.
- Fixed misleading data-refresh logging during normal transient or optional-service conditions.
- Fixed false “Router firmware changed” events caused by comparing LuCI/OpenWrt release information with the GL.iNet firmware state.
- Fixed false “Public IP changed” events during startup and VPN state changes when the confirmed public IP had not changed.

## Changed
- Added an explicit preference controlling whether AdGuard Home participates in overall Router Health.
- Excluded optional AdGuard Home from Router Health percentage and attention status when the preference is off, with clearer not-in-use and unavailable explanations.

## Thanks
- Thank you to Lastimosa for highlighting the Network Health issue and the misleading data refresh delayed log entry addressed in this release.

# RouterPilot v2.0.2

## Security
- Proactively updated SSH.NET from 2025.1.0 to 2026.0.0 as dependency security maintenance.
- Updated the resolved System.Drawing.Common dependency from vulnerable 4.7.0 to patched 4.7.2.
- NuGet security audit now reports no known package security advisories.

# RouterPilot v2.0.1

## Fixed
- Fixed Protection Custom Filtering Rules and Network Port Forwarding drop-downs so their closed controls, menus and items follow the active RouterPilot theme.
- Added visual Search watermarks to Protection filtering and Analytics Data Statistics application search fields without changing their filter input.
- Made the Analytics All Applications search field more compact and removed the unused Settings-page search box.

# RouterPilot v2.0.0

## Added
- Added Network Health to the Network page: a compact read-only summary of router reachability, WAN, DNS protection, VPN, Wi-Fi, DHCP, resources, firmware and Data Statistics using existing application state.
- Added production DHCP reservation management with validation, client-aware selectors and direct navigation between DHCP rows and Client Details.
- Added production port-forwarding management with add, edit and delete workflows, capability-aware controls, rule validation, client context and an attention filter.
- Added GL.iNet VPN management with live tunnel status, connection-state feedback, diagnostics and local VPN schedules that run while RouterPilot is active.
- Added Data Statistics / DPI application analytics, including router application traffic, per-application device traffic, DNS/application context and supported per-application blocking controls.
- Added Internet Speed Test with history, preferences and clear availability/failure feedback.
- Added persistent Known Devices, favourites, device-presence history, offline client context and favourite-device availability monitoring.
- Added public-IP visibility, persistent WAN/CPU/memory metrics, internet reliability insights and network-instability alerts.
- Added dashboard card preferences and a compact five-action Quick Actions row.
- Added Protection Insights, expanded filter and blocked-service controls, DNS rewrite management and direct navigation from domains to DNS Activity.
- Added broader Global Search coverage and direct client navigation from search, DHCP, port-forwarding and DNS-related views.
- Added a sanitised network-snapshot export and lightweight Client Navigation, Data Statistics and Network Health regression harnesses.

## Changed
- Redesigned the Dashboard and Overview around clearer router, Internet, AdGuard and VPN status, configurable cards and actionable health context.
- Improved Network and Client Details so DHCP leases, reservations, Wi-Fi intelligence, port forwards and router client data reconcile into a consistent device view.
- Expanded Analytics into a single place for traffic, reliability, DNS activity, Internet Speed Test and Data Statistics.
- Expanded Protection into focused protection, filters, blocked services, rules/rewrites and Insights views without duplicating DNS Activity.
- Clarified firmware presentation by keeping the GL.iNet router-firmware update state separate from the LuCI/OpenWrt board-release value.
- Updated RouterPilot branding, installer metadata and the authoritative solution to include the lightweight regression harnesses.

## Fixed
- Fixed client DNS Activity availability so an empty enrichment result is not reported as an AdGuard Home outage.
- Fixed client identity reconciliation, category selection, detail navigation and offline known-device presentation across dashboard, Network and Clients views.
- Fixed VPN profile/tunnel reconciliation and live connection-state feedback for unlinked, disconnected and failed states.
- Fixed loading, stale, unavailable, disabled and recovery presentation across Network Health, Wi-Fi, DHCP, Dashboard, VPN, Protection, Clients and Data Statistics.
- Fixed shared Data Statistics lifetime handling so leaving Analytics does not dispose state used by other views.
- Fixed page refresh timers and transient view subscriptions so hidden pages do not continue unnecessary UI refresh work or retain stale view state.
- Fixed dashboard startup presentation so unresolved connection and VPN state is shown as loading rather than as an immediate failure or empty configuration.

## Performance
- Reused shared router, client, VPN, AdGuard and Data Statistics state across views rather than adding parallel polling paths.
- Centralised client inventory reconciliation and network-traffic accumulation to reduce duplicate work and keep client data consistent between pages.
- Made page-specific refresh timers visibility-aware and kept Network Health as a lightweight projection of existing state.

## Reliability
- Added explicit freshness and availability semantics so loading, stale, disabled, unsupported and unavailable states are distinguished instead of being treated as healthy data.
- Improved shared AdGuard availability ordering so an older hidden Protection refresh cannot overwrite newer state.
- Added atomic JSON persistence for local application data and standardised user-facing operation failure handling.
- Expanded deterministic regression coverage for client navigation, Data Statistics sharing and Network Health aggregation/lifecycle behaviour.

# RouterPilot v1.9.0

## Added
- Added the Event Timeline: a persistent, unified history with local category, severity and date filters, search, read state and safe CSV, JSON and text export.
- Added Overview Quick Actions, contextual client actions and Maintenance overflow actions that reuse the established maintenance, diagnostics, backup and firmware workflows.
- Added GL.iNet firmware update discovery, background firmware-state refresh, installed-version change tracking and per-version update-notification deduplication.
- Added Router Health with concise health explanations and Internet Quality based on existing connectivity and latency data.

## Changed
- Redesigned the application shell with a compact global header showing labelled Router, Internet and AdGuard Home states and refresh status.
- Applied the shared one-section/one-outer-box presentation pattern and consistent page content/scrollbar alignment across updated RouterPilot pages.
- Split diagnostics into Run Diagnostics, which updates the shared safe output, and Backup Diagnostics, which creates the existing redacted ZIP export.
- Clarified router information by showing the LuCI snapshot separately from the installed GL.iNet router firmware.
- Improved Timeline/notification relevance and deduplication so routine checks do not create repeated history or notification noise.

## Fixed
- Fixed duplicate firmware update notifications and duplicate Timeline events for the same available firmware version.
- Fixed stale firmware health state after a router firmware update by scheduling one non-blocking check after a confirmed connection.
- Fixed Overview status-value layout so standard connection states fit without clipping.
- Fixed Clients context-menu/XAML regressions and page scrollbar/right-margin inconsistencies.

## Security
- v1.9 preserves DPAPI credential protection, HTTPS certificate TOFU/pinning, SSH host-key verification, diagnostics redaction, command allow-listing and trusted external URL validation introduced in v1.8.1.

# RouterPilot v1.8.1

## Security
- Removed unconditional GL.iNet HTTPS certificate acceptance and added explicit certificate trust-on-first-use with persistent SHA-256 certificate pinning.
- Blocked changed router certificates and SSH host keys until the user explicitly trusts a replacement fingerprint.
- Added first-use SSH host-key confirmation using SHA-256 fingerprints.
- Updated AdGuard endpoint construction to honour the configured HTTP/HTTPS scheme and port, without HTTPS-to-HTTP downgrade.
- Identified HTTP AdGuard compatibility mode as unencrypted, removed raw AdGuard/RPC response-body logging, and improved safe exception and diagnostic redaction.
- Restricted update and release URLs to trusted HTTPS GitHub hosts and hardened `.gitignore` for user data, backups, diagnostics and key material.
- Added a privacy warning before exporting unencrypted `.rpb` backup archives.

## Changed
- TLS trust prompts now show certificate subject, issuer, validity, SHA-256 fingerprint and Windows certificate-validation context.
- Diagnostics exports minimise sensitive network and client information while retaining useful troubleshooting context.
- Backup export clearly explains that `.rpb` files are not encrypted.
- Security-sensitive connection trust is persisted per router endpoint.

## Fixed
- Fixed insecure TLS validation bypass and missing SSH host verification.
- Fixed hard-coded AdGuard transport configuration and unsafe update URL acceptance.
- Fixed sensitive raw response logging and remaining full-exception logging in hardened lifecycle paths.

## Security Notes
- Stock Flint 2 AdGuard Home compatibility may still use HTTP on port 3000. RouterPilot warns when this unencrypted mode is enabled, supports configured HTTPS, and never silently downgrades HTTPS to HTTP.
- `.rpb` backups are not encrypted. Stored RouterPilot passwords remain DPAPI-protected, but backup archives can contain readable configuration, client, notification and schedule metadata.

## Documentation
- Added `SECURITY.md`.
- Added `SECURITY-AUDIT-v1.8.1.md`.

## [1.8.0] - 2026-08-06

### Added
- Added the Maintenance Centre with supported Restart Wi-Fi, Restart AdGuard Home, Reconnect WAN, Reboot Router, Refresh All and diagnostics actions.
- Added shared maintenance history with action outcomes and safe user-facing messages.
- Added Windows notification delivery, Notification Centre and Windows-delivery preferences, quiet hours and Send Test Notification.
- Added portable RouterPilot `.rpb` backups with a manifest, SHA-256 validation and selective restore.
- Added automatic pre-restore backups, staged replacement and restore rollback protection.

### Changed
- Unified diagnostics execution and history between the About page and Maintenance Centre.
- Improved Maintenance summaries, action-result presentation, backup metadata and restore preview validation feedback.
- Improved notification preferences and About-page actions while retaining dynamic assembly version display.
- Applied consistent Pending, Active and Error state presentation to maintenance workflows.

### Fixed
- Fixed diagnostics launched from Maintenance bypassing the shared diagnostics history.
- Fixed AdGuard Home restart state and wording so completion is verified before success is reported.
- Fixed notification test delivery so it respects current global, channel and quiet-hours preferences.
- Fixed router and scheduled-service notifications to use stable event types for preference routing.
- Hardened restore processing by revalidating selected archive content immediately before replacement.

### Internal
- Added application-scoped maintenance-operation locking, diagnostics execution and backup/restore services.
- Added stable Windows toast identity `TCDemo777.RouterPilot` while preserving RouterManagerProvider and RefreshCoordinator ownership.
- Preserved atomic backup creation, restore integrity checks, path-traversal protection, RouterPilot data paths and legacy AdGuardTray migration.

## [1.7.0] - 2026-08-05

### Added
- Completed the internal RouterPilot rebrand, including `RouterPilot.exe`, `RouterPilot.sln` and RouterPilot namespaces.
- Added automatic copy-based migration of supported legacy `%LocalAppData%\AdGuardTray` data into `%LocalAppData%\RouterPilot`.
- Added per-user single-instance application protection.
- Improved the DNS Activity page and added a configurable Clients auto-scroll option.

### Changed
- Standardised Connected, Active, Pending, Paused, Disabled, N/A and Error status vocabulary.
- Improved Overview, Analytics, Network, Protection and Clients layouts.
- Moved Resource Health Details to Analytics and limited DNS Activity to the newest 200 entries.
- Improved Protection and scheduled-service organisation.

### Fixed
- Corrected router CPU utilisation using `/proc/stat` deltas.
- Restored Analytics DNS Summary presentation and corrected the StatisticCard XAML regression.
- Corrected client selection and auto-scroll behaviour.
- Improved MSI packaging and installer reliability.
- Preserved router monitoring when AdGuard Home is unavailable and restored AdGuard-unavailable presentation.
- Restored Wi-Fi discovery and resolved UI alignment regressions.

### Internal
- RouterPilot application data now uses `%LocalAppData%\RouterPilot` while safely retaining legacy files untouched.
- Completed RouterPilot executable and project identity updates.
- Retained stable single-instance mutex identities and the existing WiX UpgradeCode.

## [1.6.1] - 2026-08-02

### Added
- Added first-class scheduled AdGuard allowed-time windows with Allow and Block actions managed as one setting.
- Added advanced one-time, daily and selected-day single-action schedules.
- Added internal Protection, Blocked Services and Schedules tabs to the Protection page.

### Changed
- Unified allowed-time-window creation, editing, duplication, enablement and deletion while preserving atomic paired actions.
- Improved schedule editors with the complete shared AdGuard service catalogue and full-width responsive service selectors.
- Simplified global protection actions to Enable and Disable.
- Reordered the Network page so summary information and Quick Maintenance precede Wi-Fi and detailed network data.
- Updated repository and release links for the renamed `TCDemo777/RouterPilot` GitHub repository.
- Standardised unavailable AdGuard-derived values as theme-safe `N/A` states across RouterPilot.

### Fixed
- Kept router health, WAN, Wi-Fi, internet and router information refreshing when AdGuard Home is stopped or unavailable.
- Kept router-derived clients visible while treating optional AdGuard DNS activity as unavailable.
- Prevented stale protection, DNS statistics and rankings from appearing as current during AdGuard outages.
- Corrected client-card `N/A` typography and alignment without changing card dimensions.
- Restored GL.iNet physical and virtual-interface Wi-Fi discovery, including Main, Guest and IoT mapping.
- Restored the complete blocked-service catalogue in the manual controls and both schedule editors.
- Constrained About-page scrolling to the dashboard content region.
- Corrected MSI harvesting so the installer packages the complete self-contained publish output and launches `AdGuardTray.exe` from the installed RouterPilot folder.
- Standardised page spacing and corrected Protection, Network and schedule-editor layout regressions.

### Internal
- Separated router-authoritative refresh results from optional AdGuard status, statistics and client enrichment.
- Preserved the last successful router and Wi-Fi data when optional subsystem refreshes fail.
- Preserved the `AdGuardTray.exe` executable, internal namespaces and `%LocalAppData%\AdGuardTray` compatibility paths.
- Synchronized application, assembly, file, informational and installer versions at 1.6.1.

## [1.6.0] - 2026-08-01

### Added
- Added a SQLite historical data platform with schema versioning and repository-based access.
- Added persistent device connection events and a recent-activity timeline in Client Details.
- Added historical WAN usage charts with minute aggregation, range selection, downsampling and 30-day retention.
- Added historical router CPU and memory charts using the existing health refresh data.
- Added a seven-day Weekly Network Summary built from persisted history.
- Added privacy-aware diagnostic ZIP export with redaction, database health information and optional device identifiers.
- Added automatic GitHub Releases update checks and manual update controls on the About page.
- Added a unified Network Timeline with filtering, searching, lazy loading and virtualized presentation.
- Added deterministic Network Intelligence observations and device behaviour profiles.
- Added scheduled AdGuard blocked-service controls for one-time, daily and selected-day changes.
- Added paired allowed-time windows, Run Now, duplication and schedule execution notifications.

### Changed
- Extended Analytics with historical WAN, CPU and memory views while preserving the existing live charts.
- Extended Client Details with persisted history, previous addresses and networks, and recent activity.
- Reused existing refresh results for historical collection, insights and summaries without additional router polling.
- Improved visual consistency, spacing, accessibility and light/dark theme presentation across RouterPilot.
- Serialized manual and scheduled blocked-service mutations to preserve unrelated AdGuard service settings.

### Fixed
- Restored Wi-Fi network discovery on GL.iNet firmware that requires the UCI/hostapd compatibility path.
- Preserved Main, Guest and IoT SSID mapping across physical and virtual hostapd interfaces.
- Prevented duplicate device connection events and repeated schedule executions.
- Improved shutdown flushing for pending historical aggregates and locally persisted services.
- Improved missed schedule handling after sleep or suspension without executing stale occurrences.

### Internal
- Added application-scoped historical collectors and repositories with atomic, serialized persistence where applicable.
- Added UTC-based retention and aggregation with local-time presentation at the UI boundary.
- Added injectable clock-based schedule evaluation and a single RefreshCoordinator schedule task.
- Preserved the internal `AdGuardTray` project, executable, repository and local-data folder names.
- Synchronized application, assembly, file, informational and installer versions at 1.6.0.

## [1.5.1] - 2026-08-01

### Added
- Rebranded the user-facing application as RouterPilot while retaining the internal AdGuardTray project, executable, settings folder and repository names.
- Added the persistent Notification Centre with unread filtering and local JSON storage.
- Added state-change notifications for router connectivity and AdGuard Home protection.
- Added session-aware new-device detection without reconnect notification spam.
- Added explicit WAN throughput axes, legends and tooltips, plus timestamp-aware DNS query-history presentation.

### Changed
- Stabilised the live WAN chart with persistent series and observable history collections.
- Updated DNS history incrementally instead of rebuilding chart collections on every refresh.
- Centralised recurring refresh scheduling through RefreshCoordinator with cancellation-safe task restarts.
- Centralised RouterManager session ownership and replacement through the application service provider.
- Standardised RouterPilot card spacing, typography, badges, buttons, empty states and light/dark theme presentation.

### Fixed
- Prevented stale traffic baselines and negative throughput values after restoring the dashboard from the notification area.
- Prevented overlapping refresh loops during enable, disable, interval-change and shutdown operations.
- Fixed router and AdGuard state-change notifications after manual or external changes.
- Fixed static client-refresh event subscriptions and notification persistence races.
- Ensured pending notification history and application-scoped services flush during awaited shutdown.

### Internal
- Preserved stable ObservableCollection instances and UI-thread-safe chart mutations.
- Improved asynchronous disposal, cancellation propagation and refresh re-entry protection.
- Encapsulated notification collections behind read-only observable views.
- Kept release, assembly, file, informational and installer versions synchronized at 1.5.1.

## [1.5.0] - 2026-08-01

Version 1.5.0 introduces the RouterPilot product identity.

### Changed
- Updated user-facing application, dashboard, window, notification-area, About and diagnostics branding to RouterPilot.
- Added the subtitle: Companion for GL.iNet Routers & AdGuard Home.
- Preserved the `AdGuardTray.exe` executable name, settings paths, project structure and GitHub repository.
- Updated package, assembly, file and informational versions to 1.5.0.

## [1.4.0] - 2026-08-01

Version 1.4.0 is a reliability, performance and multi-network compatibility release built on the 1.3 series.

### Added
- Central router and AdGuard Home endpoint configuration with configurable schemes and ports.
- Automatic migration from the legacy `RouterIp` setting to `RouterHost`.
- GL.iNet IoT and Guest Wi-Fi client mapping, including role-aware labels such as `2.4G_Iot`.
- Additional wireless-client discovery using GL.iNet inventory, OpenWrt hostapd data, station tables and DHCP leases.
- Reproducible Windows build metadata.
- Dynamic About-page and diagnostics version reporting from assembly metadata.

### Changed
- Reused pooled HTTP connections for AdGuard Home control, client, statistics and query-log requests.
- Reused a reconnecting SSH session instead of opening a new connection for every command.
- Split `RouterManager` into router/network, AdGuard Home and operations partial implementation files while retaining its public API.
- Reused one dashboard `RouterManager` instance and replaced it automatically when connection settings change.
- Parallelised independent AdGuard Home dashboard requests.
- Prevented overlapping full-dashboard and live-traffic refreshes.
- Improved multi-SSID client matching by preserving network role and runtime-interface information.
- Updated package, assembly, file and informational versions to 1.4.0.
- Updated the About page and project documentation for the 1.4 release.

### Fixed
- Router address not being retained after saving settings.
- Router address being cleared during settings migration.
- Startup validation reading a different router property from the settings UI.
- Connection failures caused by inconsistent settings and endpoint models.
- Hard-coded router and AdGuard Home addresses throughout the application.
- Dashboard close and minimise actions bypassing notification-area lifecycle management.
- First-run setup creating an unmanaged dashboard without the tray manager.
- Repeated HTTP-client creation and unnecessary TCP setup.
- Repeated SSH connection setup during dashboard and traffic refreshes.
- Wi-Fi clients being assigned to the first SSID on a band when firmware omitted the SSID.
- GL-MT6000 2.4 GHz IoT clients being attached to the main 2.4 GHz network instead of the IoT SSID.
- Shell-command escaping errors in wireless station diagnostics.
- Malformed release project metadata and unresolved changelog merge markers.

### Existing 1.4 interface improvements
- Analytics v2 dashboard with responsive leaderboard-style rankings.
- Proportional activity bars for top clients, requested domains and blocked domains.
- Full-name tooltips and clearer request totals for ranked items.
- Client Details v2 with compact summary cards, copy buttons, top-five domain leaderboards and clearer request badges.
- Improved analytics spacing, typography, long-name handling and responsive layouts.

## v1.3.1 — Client details and tray usability

### Fixed
- Restored Recent DNS Requests in the Client Details window by matching query-log entries against their separate client name and address fields.
- Restored Top Requested Domains and Top Blocked Domains for the selected client.
- Merged configured client IP and MAC identifiers that share the same AdGuard Home client name, allowing the MAC address to appear on a single client record.

### Added
- Added a notification-area context menu with Open Dashboard, Refresh Dashboard and Exit RouterPilot actions.
- Added double-click support on the notification-area icon to restore the dashboard.
- Added a one-time notification explaining that RouterPilot remains active after the dashboard is hidden.

### Changed
- Closing the dashboard with the X now hides it to the notification area instead of exiting.
- Minimising the dashboard now hides it to the notification area.
- Updated application, assembly and file versions to 1.3.1.

## v1.3 — UI polish and historical changelog

### Fixed
- Restored vertical scrolling on Analytics.
- Prevented the DNS Query History chart and ranking panels from being clipped.
- Improved Top Clients rendering when a friendly name and IP address are both present.

### Added
- Added a tasteful Support Development section linked to GitHub Sponsors.
- Added a repository Sponsor button through `.github/FUNDING.yml`.
- Added GitHub Sponsors information and badge to the README.
- Added Credits & Acknowledgements for GL.iNet, AdGuard Home, Microsoft and direct open-source dependencies.
- Added GitHub, documentation, issue-reporting and local licence actions.
- Added LICENSE and THIRD_PARTY_NOTICES.txt to release output.

### Changed
- Top Clients now displays friendly names and addresses on separate lines.
- Clients opens sorted by **Blocked queries**, **Descending**.
- Restyled Logs with a cleaner search area, alternating rows, hover states,
  improved spacing and allowed/blocked status badges.
- Rebuilt the changelog from the complete GitHub commit history.

## v1.2 — Support diagnostics and client activity recovery

### Added
- Support area with About, Diagnostics, System, Logs and Changelog tabs.
- Redacted router and AdGuard Home diagnostics.
- One-click query-log repair while preserving retention and privacy settings.
- Copy and ZIP export of diagnostic information.
- Windows, .NET, architecture, memory and configured-router information.
- In-session support logging and manual Clients refresh.

### Fixed
- Restored per-client query totals by merging `/control/stats` `top_clients`.
- Added explicit unavailable states when query logging is disabled.
- Preserved query-log data as the source for blocked counts and last-seen times.

## 2026-07-28 — Logs, protection and layout stabilisation

### Added
- Live AdGuard Home log restoration and improved Protection status updates.
- Refined Protection management controls and user feedback.

### Fixed
- Multiple live-log polling and refresh regressions.
- Analytics scrolling, chart sizing and ranking layout regressions.
- Blocked Services spacing and final layout issues.
- Newest query-log page retrieval.
- Missing Protection API paths in `RouterManager`.
- Cumulative runtime changelog loading.
- General view, analytics and log defects.

## 2026-07-27 — Search, intelligence and application-wide polish

### Added
- Global search and domain-monitoring tools.
- Client intelligence, details, favourites, manufacturer and device-type enrichment.
- Client sorting and immediate sort refresh.
- Reliable live log filters and polling.
- Complete AdGuard Home protection-management suite.
- Dedicated Protection view and navigation.
- About page, branding and application polish.
- Improved startup flow and router storage-health parsing.
- Blocked Services management and dashboard integration.

### Changed
- Refined Network resource cards and analytics health presentation.
- Populated Network page data.
- Improved Settings, client details and dashboard presentation.
- Moved AdGuard protection controls into their dedicated view.

### Fixed
- Dashboard protection state and health colours.
- Analytics ranked-item compatibility.
- Overview, Logs and Analytics layout issues.
- Generated selected-sort property handling.
- Client sorting responsiveness.
- Live log polling reliability.

## 2026-07-26 — Clients, logs and primary navigation

### Added
- Live AdGuard Home DNS query-log viewer.
- Live AdGuard client statistics.
- Clients model, view model, retrieval and complete page UI.
- Settings page and settings navigation.
- Logs page and navigation.
- Clients page navigation.
- Network page navigation.
- Overview and Analytics navigation.
- Analytics view and restored query-history chart.
- Initial README project documentation.

### Changed
- Consolidated the Clients implementation through the main branch merge.

## 2026-07-25 — Dashboard and analytics foundations

### Added
- Dashboard navigation shell.
- Dashboard header actions.
- LiveCharts query-history binding.
- Query-history parsing from AdGuard Home.
- Early graph implementations.
- Router RPC hash authentication.
- Initial dashboard statistics and data flow.

## 2026-07-24 — Router and AdGuard connectivity

### Added
- Working GL.iNet router API access.
- Working SSH connection and dashboard integration.
- Settings-aware connection recovery.
- AdGuard Home API connectivity.
- Progressive RPC hash-authentication support.

## 2026-07-23 — Application shell

### Added
- Successful router login page.
- Working Windows tray application.

## 2026-07-22 — Project creation

### Added
- Initial WPF project.
- Base project files.
- Repository attributes and ignore rules.

## Community update — Flint 4 Development Fund

The Flint 4 Development Fund has received another generous contribution, bringing the total to $133.88 — an incredible 31.5% of the $425 target!

As a solo developer, I'm genuinely grateful for the support RouterPilot has received. Having dedicated Flint 4 hardware will make a real difference to future development and compatibility testing.

A huge thank-you to everyone who has contributed so far.

Built with passion. Improved by the community.
