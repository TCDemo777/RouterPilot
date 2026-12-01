namespace RouterPilot.Models;

public enum AdGuardHomeUpdateStatus
{
    NotChecked,
    Checking,
    UpdateAvailable,
    UpToDate,
    Unavailable
}

public enum AdGuardHomeReleaseChannel
{
    Stable,
    Beta
}

public sealed record AdGuardHomeMaintenanceSnapshot(
    string? InstalledVersion,
    string? LatestStableVersion,
    AdGuardHomeReleaseChannel ReleaseChannel,
    bool? ServiceRunning,
    AdGuardHomeUpdateStatus UpdateStatus,
    string? ErrorCategory,
    DateTimeOffset? CheckedAt)
{
    public static readonly AdGuardHomeMaintenanceSnapshot Empty = new(
        null, null, AdGuardHomeReleaseChannel.Stable, null, AdGuardHomeUpdateStatus.NotChecked, null, null);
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
