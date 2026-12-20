using RouterPilot.Models;

namespace RouterPilot.Services;

/// <summary>Joins configuration presentation to already-collected Wi-Fi telemetry using verified radio identity.</summary>
public static class WifiConfigurationTelemetryProjection
{
    /// <summary>
    /// Applies roles only from current, explicit configuration flags. Matching
    /// follows the existing radio/interface identity projection and never uses
    /// SSID text as a role signal.
    /// </summary>
    public static void ApplyNetworkRoles(
        WifiConfigurationSnapshot configuration,
        IReadOnlyList<WifiRadioInfo> telemetry)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(telemetry);

        foreach (WifiRadioInfo item in telemetry)
            item.NetworkRole = WifiNetworkRole.Unknown;

        if (configuration.Freshness != WifiConfigurationFreshness.Current)
            return;

        foreach (WifiConfiguredInterface configured in configuration.Interfaces)
        {
            WifiRadioInfo? match = FindUniqueMatch(configuration.Interfaces, configured, telemetry);
            if (match is not null)
                match.NetworkRole = configured.Role;
        }
    }

    public static WifiConfigurationSnapshot Apply(
        WifiConfigurationSnapshot configuration, IReadOnlyList<WifiRadioInfo> telemetry)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(telemetry);

        WifiConfiguredInterface[] interfaces = configuration.Interfaces.Select(network =>
        {
            WifiRadioInfo? live = FindUniqueMatch(configuration.Interfaces, network, telemetry);
            return network with
            {
                ConnectedDeviceCount = live?.ClientCount,
                OperationalStatus = live?.IsOperational == true
                    ? RouterPilotStatusPresentation.Active
                    : "Unknown"
            };
        }).ToArray();

        return configuration with { Interfaces = interfaces };
    }

    private static WifiRadioInfo? FindUniqueMatch(
        IReadOnlyList<WifiConfiguredInterface> configured,
        WifiConfiguredInterface network,
        IReadOnlyList<WifiRadioInfo> telemetry)
    {
        string band = WifiConfigurationDisplay.Band(network.RadioBand);
        if (string.IsNullOrWhiteSpace(network.RadioDevice) || band == "Unknown") return null;

        WifiRadioInfo[] exactInterface = telemetry.Where(item =>
            Same(item.Radio, network.RadioDevice) && SameBand(item.Band, band) && Same(item.Interface, network.Name)).ToArray();
        if (exactInterface.Length == 1) return exactInterface[0];
        if (exactInterface.Length > 1) return null;

        if (string.IsNullOrWhiteSpace(network.Ssid) || network.Ssid == "Hidden network") return null;
        int configuredMatches = configured.Count(item =>
            Same(item.RadioDevice, network.RadioDevice) && SameBand(item.RadioBand, band) && Same(item.Ssid, network.Ssid));
        if (configuredMatches != 1) return null;

        WifiRadioInfo[] networkMatches = telemetry.Where(item =>
            Same(item.Radio, network.RadioDevice) && SameBand(item.Band, band) && Same(item.Ssid, network.Ssid)).ToArray();
        return networkMatches.Length == 1 ? networkMatches[0] : null;
    }

    private static bool SameBand(string left, string right) =>
        string.Equals(WifiConfigurationDisplay.Band(left), WifiConfigurationDisplay.Band(right), StringComparison.OrdinalIgnoreCase);

    private static bool Same(string? left, string? right) =>
        !string.IsNullOrWhiteSpace(left) && string.Equals(left.Trim(), right?.Trim(), StringComparison.OrdinalIgnoreCase);
}
