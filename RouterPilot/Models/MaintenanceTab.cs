namespace RouterPilot.Models;

public enum MaintenanceTab
{
    Overview = 0,
    Health = 1,
    Snapshots = 2,
    Firmware = 3,
    // Values 4 and 5 were Reports and Support in v3.0.6. Keeping later
    // values stable lets cached legacy selections be normalised safely.
    AdGuardHome = 6,
    Tailscale = 7
}
