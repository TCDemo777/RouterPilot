namespace RouterPilot.Models;

public sealed record GlInetFirmwareRelease(string Version, string Stage, DateTimeOffset? ReleaseDate, string? DownloadUrl, string? ReleaseNotes = null,
    string? Model = null, string? Branch = null);
