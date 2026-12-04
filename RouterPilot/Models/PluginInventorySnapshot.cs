namespace RouterPilot.Models;

public enum PluginInventoryAvailability { Unknown, Available, Unavailable, Stale, Unsupported, PermissionDenied, Failed }
public enum PluginInventoryFreshness { Unknown, Known }

public sealed record PluginInventorySnapshot(
    IReadOnlyList<PluginPackage> Packages,
    int InstalledCount,
    int AvailableCount,
    int? UpgradableCount,
    PluginInventoryAvailability InventoryStatus,
    PluginInventoryFreshness IndexFreshness,
    string? InstalledError,
    string? AvailableError,
    string? UpgradableError,
    DateTimeOffset RetrievedAt)
{
    public PluginInventoryAvailability InstalledStatus { get; init; } = PluginInventoryAvailability.Unknown;
    public PluginInventoryAvailability IndexStatus { get; init; } = PluginInventoryAvailability.Unknown;
}
