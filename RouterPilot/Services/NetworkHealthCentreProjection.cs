using System.Globalization;
using System.Text;
using RouterPilot.Models;
using RouterPilot.ViewModels;

namespace RouterPilot.Services;

public static class NetworkHealthCentreProjection
{
    public static IReadOnlyList<NetworkHealthObservation> Create(DashboardViewModel dashboard)
    {
        List<NetworkHealthObservation> items = [];
        string internetState = dashboard.RouterConnected ? (dashboard.InternetConnected ? "Healthy" : "Attention") : "Unavailable";
        items.Add(new("Internet", "Internet", internetState,
            dashboard.RouterConnected ? (dashboard.InternetConnected ? "Online; current internet checks are succeeding." : "The internet connection is not currently reachable.") : "Router connectivity is unavailable.",
            dashboard.InternetStatusText, "network"));

        string temperatureState = !dashboard.RouterConnected ? "Unavailable" :
            dashboard.TemperatureCelsius is null ? "Connected" : TemperatureState(dashboard.TemperatureCelsius);
        items.Add(new("Router", "Router", temperatureState,
            temperatureState switch { "Healthy" => "Observed temperature is within the existing guidance range.", "Connected" => "Router is connected; temperature is not reported.", "Attention" => "Observed router temperature is elevated.", "Unavailable" => "Router connectivity is unavailable.", _ => "Router resource state is unknown." },
            $"Temperature: {dashboard.Temperature}; memory: {dashboard.MemoryUsage}", "router"));

        string wifiState = !dashboard.RouterConnected ? "Unavailable" :
            dashboard.ActiveWifiNetworkCount > 0 ? dashboard.HasWeakWifiClients ? "Attention" : "Connected" :
            dashboard.WifiNetworks.Count == 0 ? "Unknown" :
            dashboard.WifiNetworks.All(network => network.StatusDisplay == RouterPilotStatusPresentation.Disabled) ? "Disabled" : "Unknown";
        string wifiSummary = dashboard.WifiNetworks.Count == 0
            ? string.IsNullOrWhiteSpace(dashboard.WifiRefreshError) ? "Wi-Fi operation has not yet been observed." : "Wi-Fi information is unavailable."
            : dashboard.ActiveWifiNetworkCount == 0
                ? wifiState == "Disabled" ? "Configured wireless networks are disabled." : "No wireless network is confirmed operational."
                : $"{dashboard.ActiveWifiNetworkCount:N0} active network{(dashboard.ActiveWifiNetworkCount == 1 ? string.Empty : "s")} · {dashboard.WifiUniqueClientTotal:N0} connected clients" +
                    (dashboard.HasWeakWifiClients ? $" · {dashboard.WeakWifiClients.Count:N0} weak signal{(dashboard.WeakWifiClients.Count == 1 ? string.Empty : "s")}" : string.Empty);
        items.Add(new("Wi-Fi", "Wi-Fi", wifiState, wifiSummary,
            dashboard.ActiveWifiBandsSummary, "wifi"));

        string lanState = !dashboard.RouterConnected ? "Unavailable" : dashboard.DhcpLoaded ? "Observed" : "Unknown";
        items.Add(new("LAN", "LAN", lanState, lanState switch { "Observed" => "DHCP lease information is available; LAN link state is not measured here.", "Unavailable" => "Router connectivity is unavailable.", _ => "LAN operational state has not been observed." },
            $"DHCP leases: {(dashboard.DhcpLoaded ? dashboard.DhcpLeases.Count.ToString(CultureInfo.InvariantCulture) : "Unknown")}", "network"));

        string dnsState = !dashboard.RouterConnected ? "Unavailable" : !dashboard.IsAdGuardAvailable ? "Unavailable" :
            !dashboard.AdGuardProtectionStatusKnown ? "Unknown" : dashboard.AdGuardProtectionEnabled && !dashboard.AdGuardProtectionPaused ? "Protected" : "Attention";
        string dnsSummary = dnsState switch { "Protected" => "AdGuard Home is reachable and protection is enabled.", "Attention" when dashboard.AdGuardProtectionPaused => "AdGuard protection is paused.", "Attention" => "AdGuard protection is disabled.", "Unknown" => "AdGuard is reachable; protection state has not been confirmed.", "Unavailable" => "AdGuard Home is not currently available.", _ => "DNS protection state is unknown." };
        items.Add(new("DNS", "DNS", dnsState, dnsSummary, dashboard.AdGuardStatusText, "protection"));

        string vpnState = !dashboard.RouterConnected ? "Unavailable" : dashboard.VpnSummary.IsAvailable ? dashboard.IsVpnConnected ? "Connected" : "Disconnected" : "Not observed";
        items.Add(new("VPN", "VPN", vpnState, dashboard.IsVpnConnected ? "A VPN tunnel is connected." : vpnState == "Disconnected" ? "No VPN tunnel is currently connected." : "VPN connection state has not been observed.", dashboard.VpnNetworkSummary, "vpn"));

        string storageState = !dashboard.RouterConnected ? "Unavailable" : string.IsNullOrWhiteSpace(dashboard.StorageUsage) || dashboard.StorageUsage is "-" or "N/A" ? "Unknown" : "Observed";
        items.Add(new("Storage", "Storage", storageState, storageState == "Observed" ? $"Storage usage: {dashboard.StorageUsage}." : "Storage usage has not been measured.", dashboard.StorageUsage, "router"));
        return items;
    }

    public static string TemperatureState(double? celsius)
    {
        if (celsius is not double value || !double.IsFinite(value)) return "Unavailable";
        return value >= 80 ? "Attention" : value >= 65 ? "Attention" : "Healthy";
    }

    public static string BuildHomeNetworkReport(DashboardViewModel dashboard)
    {
        IReadOnlyList<NetworkHealthObservation> observations = Create(dashboard);
        StringBuilder report = new("RouterPilot Home Network Report\n\n");
        report.AppendLine($"Generated: {DateTime.Now:g}");
        report.AppendLine("This report summarizes currently loaded RouterPilot observations. It is not a complete router configuration backup.\n");
        report.AppendLine("ROUTER");
        report.AppendLine($"Model: {Safe(dashboard.RouterModel)}");
        report.AppendLine($"Firmware: {Safe(dashboard.FirmwareVersion)}");
        report.AppendLine($"Temperature: {Safe(dashboard.Temperature)} ({TemperatureState(dashboard.TemperatureCelsius)})");
        report.AppendLine("\nDOMAINS");
        foreach (NetworkHealthObservation item in observations)
            report.AppendLine($"{item.Domain}: {item.State} — {item.Summary}");
        report.AppendLine("\nNETWORK");
        report.AppendLine($"Current clients: {dashboard.LanClients.Count(client => client.IsOnline)}");
        report.AppendLine($"Active Wi-Fi networks: {dashboard.ActiveWifiNetworkCount}");
        report.AppendLine($"DHCP reservations: {(dashboard.DhcpLoaded ? dashboard.DhcpReservations.Count.ToString(CultureInfo.InvariantCulture) : "Unavailable")}");
        report.AppendLine("\nSERVICES");
        RouterAdvancedSnapshot advanced = dashboard.AdvancedRouterSnapshot;
        report.AppendLine($"IoT network: {Bool(advanced.IoTEnabled)}");
        report.AppendLine($"SQM: {Bool(advanced.SqmEnabled)} ({Safe(advanced.SqmQueueDiscipline)})");
        report.AppendLine($"WebDAV: {Bool(advanced.WebDavEnabled)}");
        report.AppendLine($"DLNA runtime: {Bool(advanced.DlnaRunning)}");
        report.AppendLine($"ZeroTier: {(advanced.ZeroTierInstalled == true ? Bool(advanced.ZeroTierEnabled) : "Not observed")}");
        report.AppendLine("\nPrivacy: addresses, client identities, SSIDs, domains, endpoints, paths, credentials and raw router output are omitted.");
        return report.ToString();
    }

    private static string Safe(string? value) => string.IsNullOrWhiteSpace(value) || value == "-" ? "Unavailable" : value;
    private static string Bool(bool? value) => value switch { true => "Enabled", false => "Disabled", _ => "Unknown" };
}
