namespace RouterPilot.Models;

public sealed class PassLockSettings
{
    public bool Enabled { get; set; }
    public bool WirelessNetworks { get; set; }
    public bool Vpn { get; set; }
    public bool PortForwarding { get; set; }
    public bool AnalyticsApplications { get; set; }
    public bool DnsBlockedServices { get; set; }
    public bool DnsSchedules { get; set; }
    public bool DnsSettings { get; set; }
    public bool Sqm { get; set; }
    public bool MaintenanceAdGuardHome { get; set; }
    public bool MaintenanceTailscale { get; set; }
    public bool Devices { get; set; }
    public bool Settings { get; set; }
    // Legacy serialized selection retained for existing profiles. Privacy &
    // Security is now always protected while PassLock is enabled.
    public bool PrivacyAndSecurity { get; set; }
    // Retained only so existing profile JSON remains readable and unrelated
    // settings saves preserve legacy values. Runtime locking is fixed and
    // does not consult these properties.
    public int TimeoutMinutes { get; set; } = 5;
    public bool LockWhenLeavingProtectedArea { get; set; }
    public bool LockWhenMinimized { get; set; }
}

public enum PassLockArea
{
    WirelessNetworks, Vpn, PortForwarding, PrivacyAndSecurity,
    AnalyticsApplications, DnsBlockedServices, DnsSchedules, DnsSettings,
    Sqm, MaintenanceAdGuardHome, MaintenanceTailscale, Devices, Settings
}
