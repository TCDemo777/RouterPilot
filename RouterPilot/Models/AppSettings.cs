namespace RouterPilot.Models;

public sealed class AppSettings
{
    // RouterProfiles is authoritative. The legacy fields below remain a
    // compatibility projection of the selected active profile for services
    // not yet profile-aware.
    public List<RouterProfile> RouterProfiles { get; set; } = new();
    public string ActiveRouterProfileId { get; set; } = string.Empty;
    // Deliberately empty: first-run setup must collect this.
    public string RouterHost { get; set; } = string.Empty;

    // Kept temporarily for migration from existing settings.json files.
    public string? RouterIp { get; set; }

    public int RouterPort { get; set; } = 80;
    public int AdGuardPort { get; set; } = 3000;
    public bool UseCustomAdGuardAddress { get; set; }
    public string CustomAdGuardHost { get; set; } = string.Empty;
    public int CustomAdGuardPort { get; set; } = 3000;
    public bool UseRouterHttps { get; set; }
    public bool UseAdGuardHttps { get; set; }
    public bool UseRouterCredentialsForAdGuard { get; set; } = true;
    // Applies only to dedicated AdGuard credentials over HTTP; never stores credentials.
    public bool DedicatedAdGuardHttpCredentialsAcknowledged { get; set; }
    public string AdGuardUsername { get; set; } = string.Empty;
    public string EncryptedAdGuardPassword { get; set; } = string.Empty;
    // Defaults to true so settings written before this preference retain their
    // existing DPAPI-protected dedicated credential during migration.
    public bool RememberAdGuardPassword { get; set; } = true;

    public string Username { get; set; } = "root";
    public string EncryptedPassword { get; set; } = string.Empty;
    public bool RememberPassword { get; set; } = true;
    public int SshPort { get; set; } = 22;
    public SshAuthenticationMethod SshAuthenticationMethod { get; set; } = SshAuthenticationMethod.Password;
    public string PrivateKeyPath { get; set; } = string.Empty;
    public string EncryptedPrivateKeyPassphrase { get; set; } = string.Empty;
    // Endpoint-bound SSH host-key pins. Values use SSH.NET's SHA-256 format:
    // SHA256:<non-padded-base64-fingerprint>.
    public Dictionary<string, string> TrustedSshHostFingerprints { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);
    // Endpoint-bound TLS certificate pins. Values are SHA-256 fingerprints of
    // the presented certificate DER data.
    public Dictionary<string, string> TrustedRouterCertificateFingerprints { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);
    public bool StartWithWindows { get; set; }
    public string Theme { get; set; } = "System";
    public TemperatureUnit TemperatureUnit { get; set; } = TemperatureUnit.Celsius;
    public int RefreshIntervalSeconds { get; set; } = 30;
    public int DefaultPauseMinutes { get; set; } = 30;
    // Null means the first established AdGuard state has not selected a default yet.
    public bool? IncludeAdGuardHomeInRouterHealth { get; set; }
    public DateTimeOffset? LastSuccessfulUpdateCheckUtc { get; set; }
    public string LatestVersionSeen { get; set; } = string.Empty;
    public string LastNotifiedUpdateVersion { get; set; } = string.Empty;
    public string LastNotifiedFirmwareVersion { get; set; } = string.Empty;
    public FirmwareUpdateCheck FirmwareUpdateCheck { get; set; } = new();
    // Kept per saved profile so a result from one router can never become a
    // recommendation for another router at the same management address.
    public Dictionary<string, FirmwareUpdateCheck> FirmwareUpdateChecksByProfile { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, string> LastNotifiedFirmwareVersionsByProfile { get; set; } = new(StringComparer.Ordinal);
    public bool SpeedTestBandwidthWarningAcknowledged { get; set; }
    public NotificationPreferences NotificationPreferences { get; set; } = new();
    public List<DashboardCardPreference> DashboardCards { get; set; } = new();
    public bool VpnDiagnosticsExpanded { get; set; }
    public bool NewDeviceDetectionInitialized { get; set; }
    public ClientNameSource ClientNameSource { get; set; } = ClientNameSource.Automatic;
    public PassLockSettings PassLock { get; set; } = new();

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(RouterHost);
}
