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
    DateTimeOffset? LastSuccessfulCheckAt = null)
{
    public static readonly AdGuardHomeMaintenanceSnapshot Empty = new(
        null, null, AdGuardHomeReleaseChannel.Stable, null, AdGuardHomeUpdateStatus.NotChecked, null, null);

    public bool HasCachedVerifiedRelease => LatestStableVersion is not null &&
        LastSuccessfulCheckAt is { } lastSuccessful && CheckedAt is { } lastChecked && lastSuccessful < lastChecked;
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
