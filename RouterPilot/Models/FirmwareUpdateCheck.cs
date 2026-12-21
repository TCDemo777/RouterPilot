namespace RouterPilot.Models;

public enum FirmwareUpdateCheckStatus
{
    NotChecked,
    Pending,
    UpToDate,
    UpdateAvailable,
    NotAvailable,
    Error
}

public sealed class FirmwareUpdateCheck
{
    // The saved router-profile id is the cache boundary. It deliberately is
    // not derived from a management IP address: separate routers commonly
    // reuse the same default address.
    public string RouterProfileId { get; set; } = string.Empty;
    public string RouterModel { get; set; } = string.Empty;
    public string CurrentVersion { get; set; } = string.Empty;
    public string LatestVersion { get; set; } = string.Empty;
    public string CurrentBranch { get; set; } = string.Empty;
    public string LatestBranch { get; set; } = string.Empty;
    public string OpenWrtBase { get; set; } = string.Empty;
    public string ReleaseChannel { get; set; } = string.Empty;
    public DateTimeOffset? ReleaseDate { get; set; }
    public string? ReleaseNotesUrl { get; set; }
    public string? ReleaseNotes { get; set; }
    public string? DownloadUrl { get; set; }
    public FirmwareUpdateCheckStatus Status { get; set; } = FirmwareUpdateCheckStatus.NotChecked;
    public DateTimeOffset? LastChecked { get; set; }
    public string? ErrorCategory { get; set; }
}
