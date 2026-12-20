# RouterPilot v3.0.5 — Refinement and Visual Consistency Update

RouterPilot v3.0.5 is a focused refinement release. It improves presentation and everyday clarity while preserving existing router-management, AdGuard Home, authentication and configuration behaviour.

## Refinement and usability

- Refines shared status, action and compact toggle presentation without adding router or AdGuard polling.
- Retains the v3.0.4 Wi-Fi Main, Guest, IoT and Unknown role badges and their established theme-aware colours.
- Keeps existing safeguards, staged settings and confirmation flows intact.
- Improves the affected layouts, spacing, long-value handling and theme-aware presentation while preserving existing application behaviour.

## DNS & Protection

- Reworks blocklist entries into a balanced three-line layout: name and confirmed state, URL, then metadata with management actions.
- Long subscription URLs trim safely, retain full-value tooltips and provide a Copy URL context action without shifting controls.
- Keeps rule counts and readable update timestamps together on the left, with the complete action group aligned on the right and moving together at compact widths.
- Reuses RouterPilot's existing compact toggle switch for blocklist enablement. It displays only the confirmed AdGuard Home state, remains non-mutating during binding and refresh, and shows existing busy and unavailable behaviour.
- Formats blocklist update timestamps for the current culture while keeping missing, invalid and zone-less source values explicit.

## Flint 4 Development Fund

- Adds an optional About-page Flint 4 Development Fund with a native WPF thermometer.
- Starts from the confirmed bundled aggregate balance of **$70.00 USD** against the **$425.00 USD** target, showing **$355.00** remaining and **16.5%** funded.
- Uses a valid bundled snapshot immediately for first launch and offline use. A newer valid public aggregate snapshot can replace it; older or invalid data cannot overwrite a newer confirmed value, and totals are never added together.
- Support remains entirely optional. RouterPilot continues to recognise feedback, testing and suggestions as valuable community support.

## Install or upgrade

- Download the Windows x64 MSI for the existing installer experience, or extract the complete portable ZIP to a user-writable folder.
- Verify the MSI and portable ZIP against `RouterPilot-3.0.5-SHA256.txt` before installing or extracting.
- Existing profiles, credentials and schedules remain separate from the installed program files. RouterPilot continues to protect remembered credentials for the current Windows user.

## Stability and startup clarity

- Improves the Debug single-instance explanation when another RouterPilot executable is already running. The protection remains in place; users are directed to close the existing window or use its tray Exit command before starting another build.

## Validation and limitations

- Automated regression harnesses cover the blocklist presentation values, fundraising document validation and startup-conflict explanation.
- Final light/dark, responsive-layout, normal-profile and installer acceptance require the project owner’s manual validation. Router models, firmware, installed services and permissions continue to determine available functionality.

RouterPilot is independently developed and maintained, with valuable community feedback and support. As a solo developer, I genuinely appreciate every contribution, whether that is financial support, testing, feedback or suggestions.

Optional support: <https://buymeacoffee.com/tcdemo777>

**Built with passion. Improved by the community.**
