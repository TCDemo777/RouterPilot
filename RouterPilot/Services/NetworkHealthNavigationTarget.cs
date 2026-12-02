using RouterPilot.Models;

namespace RouterPilot.Services;

/// <summary>Maps accepted health observations to existing destinations without performing navigation or I/O.</summary>
public static class NetworkHealthNavigationTarget
{
    public const string Overview = "overview";
    public const string Router = "router";
    public const string Clients = "clients";
    public const string Protection = "protection";
    public const string Analytics = "analytics";
    public const string Network = "network";
    public const string NetworkHealth = "network-health";
    public const string Health = "health";
    public const string Wifi = "wifi";
    public const string Dhcp = "dhcp";
    public const string Vpn = "vpn";
    public const string RouterFirmware = "router-firmware";
    public const string MaintenanceFirmware = "maintenance-firmware";

    public static bool IsSupported(string? target) => target?.Trim().ToLowerInvariant() switch
    {
        Overview or Router or Clients or Protection or Analytics or Network or
        NetworkHealth or Health or Wifi or Dhcp or Vpn or RouterFirmware or MaintenanceFirmware => true,
        _ => false
    };

    /// <summary>
    /// A single stale source opens its owning surface. Aggregated or unknown
    /// sources return to Overview, where the shared health and attention
    /// summaries are presented. The legacy NetworkHealth target remains
    /// supported so persisted notifications resolve to that Overview surface.
    /// </summary>
    public static string ForDataFreshness(IReadOnlyList<DataFreshnessInfo> staleSources)
    {
        string[] destinations = staleSources
            .Select(source => ForDataFreshnessSource(source.Source))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        return destinations.Length == 1 ? destinations[0] : Overview;
    }

    public static string ForDataFreshnessSource(string? source) => source?.Trim() switch
    {
        "Clients" => Clients,
        "Internet / WAN" => Network,
        "Wi-Fi" => Wifi,
        "DHCP" => Dhcp,
        "AdGuard" => Protection,
        "VPN" => Vpn,
        "Network traffic" => Analytics,
        _ => Overview
    };
}
