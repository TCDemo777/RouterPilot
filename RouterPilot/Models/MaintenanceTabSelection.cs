namespace RouterPilot.Models;

/// <summary>Maps historical cached values to a visible Maintenance surface.</summary>
public static class MaintenanceTabSelection
{
    public static MaintenanceTab Normalize(MaintenanceTab tab) => tab switch
    {
        MaintenanceTab.Overview or MaintenanceTab.Health or MaintenanceTab.Snapshots or
        MaintenanceTab.AdGuardHome or MaintenanceTab.Tailscale => tab,
        _ => MaintenanceTab.Overview
    };
}
