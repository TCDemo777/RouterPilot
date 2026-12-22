namespace RouterPilot.Models;

public enum AdGuardHomeUpdateStatus
{
    NotChecked,
    Checking,
    UpdateAvailable,
    NewerUpstreamVersionAvailable,
    InstalledVersionNewerThanLatest,
    CompatibilityUnknown,
    UpToDate,
    Unavailable
}

public enum AdGuardHomeReleaseChannel
{
    Stable,
    Beta,
    Prerelease,
    Unknown
}

public enum AdGuardHomeBuildKind
{
    Unknown,
    UpstreamStable,
    Beta,
    Prerelease,
    VendorSpecific
}

public sealed record AdGuardHomeMaintenanceSnapshot(
    string? InstalledVersion,
    string? LatestStableVersion,
    AdGuardHomeReleaseChannel ReleaseChannel,
    bool? ServiceRunning,
    AdGuardHomeUpdateStatus UpdateStatus,
    string? ErrorCategory,
    DateTimeOffset? CheckedAt,
    bool IsVendorSpecificBuild = false,
    DateTimeOffset? LastSuccessfulCheckAt = null,
    AdGuardCommunityUpdateAvailability? CommunityUpdate = null)
{
    public static readonly AdGuardHomeMaintenanceSnapshot Empty = new(
        null, null, AdGuardHomeReleaseChannel.Stable, null, AdGuardHomeUpdateStatus.NotChecked, null, null);

    public bool HasCachedVerifiedRelease => LatestStableVersion is not null &&
        LastSuccessfulCheckAt is { } lastSuccessful && CheckedAt is { } lastChecked && lastSuccessful < lastChecked;
}

public enum AdGuardCommunityUpdateChannel { Stable, Testing }

/// <summary>Read-only compatibility result for the community updater.  A missing
/// or unverified value is intentionally not actionable.</summary>
public sealed record AdGuardCommunityUpdateAvailability(
    AdGuardCommunityUpdateChannel Channel,
    string? Version,
    string? Architecture,
    string? Checksum,
    string? ScriptSha256,
    string Status,
    bool IsCompatible)
{
    public static readonly AdGuardCommunityUpdateAvailability NotChecked = new(
        AdGuardCommunityUpdateChannel.Stable, null, null, null, null, "Not checked", false);
}

/// <summary>Fixed, read-only inspection of the firmware-managed AGH layout.</summary>
public sealed record AdGuardCommunityUpdaterPreflight(
    string? Architecture,
    int? FirmwareMajor,
    int? FreeMegabytes,
    bool BinaryPresent,
    bool ConfigurationPresent,
    bool InitScriptPresent,
    bool Sha256Available)
{
    public bool HasSupportedFirmware => FirmwareMajor >= 4;
    public bool HasSupportedLayout => BinaryPresent && ConfigurationPresent && InitScriptPresent;
    public bool HasRequiredSpace => FreeMegabytes >= 15;
}

public sealed record AdGuardHomeRecoveryState(
    bool? CommunityUpdaterDetected,
    bool? BackupDetected,
    long? BackupSizeBytes,
    bool? ArchiveReadable,
    bool? ArchiveHasOriginalBinary,
    bool? ArchiveHasOriginalConfiguration,
    bool? ArchivePathsSafe,
    bool? UpdaterHelperDetected,
    bool? RcLocalIntegrationDetected,
    bool? SysupgradeIntegrationDetected,
    int? SysupgradeIntegrationEntryCount,
    bool? AdGuardBinaryDetected,
    bool? AdGuardConfigurationDetected,
    bool? ServiceRunning)
{
    public static readonly AdGuardHomeRecoveryState Unknown = new(
        null, null, null, null, null, null, null, null, null, null, null, null, null, null);
}

public sealed record AdGuardUpdaterCleanupResult(bool Confirmed, string Message);
