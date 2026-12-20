namespace RouterPilot.Models;

public sealed class WifiSignalQualitySummary
{
    public string Quality { get; init; } = string.Empty;
    public int Count { get; init; }
}

public sealed record WifiWeakClientInfo
{
    public string Name { get; init; } = "Unknown device";
    public string ObservedName { get; init; } = "Unknown device";
    public string MacAddress { get; init; } = string.Empty;
    public bool CanOpenDetails => WifiRecommendationPresentation.CanOpenDetails(MacAddress);
    public string Band { get; init; } = "-";
    public string Ssid { get; init; } = "-";
    public string Signal { get; init; } = "-";
    public string SignalQuality { get; init; } = "-";
    public int SignalDbm { get; init; }
}

public sealed record WifiSignalMapPoint(
    string Name,
    string Band,
    string Ssid,
    string IpAddress,
    string Signal,
    string SignalQuality,
    double BandPosition,
    double SignalDbm,
    string Generation = "Unknown",
    string RxRate = "N/A",
    string TxRate = "N/A",
    string MacAddress = "",
    string Channel = "-",
    string ChannelWidth = "N/A");

public sealed record WifiClientNetworkObservation(WifiRadioInfo Network, WifiClientInfo Client);

public sealed record WifiClientDistributionSummary(
    int Total,
    int Band24,
    int Band5,
    int Band6,
    int OtherFrequency,
    int Main,
    int Guest,
    int IoT,
    int UnknownRole);

public sealed record WifiClientDistributionResult(
    IReadOnlyList<WifiClientNetworkObservation> Clients,
    WifiClientDistributionSummary Summary);

/// <summary>Counts each currently observed client once, then classifies it independently by frequency and explicit role.</summary>
public static class WifiClientDistributionProjection
{
    public static WifiClientDistributionResult Project(IEnumerable<WifiRadioInfo> activeNetworks)
    {
        IGrouping<string, WifiClientNetworkObservation>[] groups = (activeNetworks ?? [])
            .Where(network => network.IsOperational)
            .SelectMany(network => network.Clients.Select(client => new WifiClientNetworkObservation(network, client)))
            .GroupBy(item => Identity(item.Network, item.Client), StringComparer.OrdinalIgnoreCase)
            .ToArray();
        WifiClientNetworkObservation[] unique = groups.Select(group => group.First()).ToArray();

        int band24 = groups.Count(group => Frequency(group) == "2.4 GHz");
        int band5 = groups.Count(group => Frequency(group) == "5 GHz");
        int band6 = groups.Count(group => Frequency(group) == "6 GHz");
        WifiClientDistributionSummary summary = new(
            unique.Length,
            band24,
            band5,
            band6,
            Math.Max(0, unique.Length - band24 - band5 - band6),
            groups.Count(group => Role(group) == WifiNetworkRole.Main),
            groups.Count(group => Role(group) == WifiNetworkRole.Guest),
            groups.Count(group => Role(group) == WifiNetworkRole.IoT),
            groups.Count(group => Role(group) == WifiNetworkRole.Unknown));

        return new WifiClientDistributionResult(unique, summary);
    }

    private static string Identity(WifiRadioInfo network, WifiClientInfo client)
    {
        string mac = ClientIdentity.NormalizeHexMac(client.MacAddress);
        return mac.Length == 12
            ? "mac:" + mac
            : $"network:{network.Interface}|{client.IpAddress}|{client.Name}";
    }

    private static string Frequency(string? band) => WifiConfigurationDisplay.Band(band);

    private static string Frequency(IEnumerable<WifiClientNetworkObservation> group)
    {
        string[] known = group.Select(item => Frequency(item.Network.Band))
            .Where(value => value is "2.4 GHz" or "5 GHz" or "6 GHz")
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        return known.Length == 1 ? known[0] : string.Empty;
    }

    private static WifiNetworkRole Role(IEnumerable<WifiClientNetworkObservation> group)
    {
        WifiNetworkRole[] known = group.Select(item => item.Network.NetworkRole)
            .Where(role => role != WifiNetworkRole.Unknown)
            .Distinct()
            .ToArray();
        return known.Length == 1 ? known[0] : WifiNetworkRole.Unknown;
    }
}

public static class WifiRecommendationPresentation
{
    public static bool CanOpenDetails(string? macAddress) => DeviceIdentity.TryCreate(macAddress, out _);

    public static string ResolveDeviceName(string? canonicalName, string? observedName, string? macAddress)
    {
        if (Useful(canonicalName)) return canonicalName!.Trim();
        if (Useful(observedName) && !observedName!.Equals("Unknown device", StringComparison.OrdinalIgnoreCase))
            return observedName.Trim();
        if (DeviceIdentity.TryCreate(macAddress, out _))
        {
            string hex = ClientIdentity.NormalizeHexMac(macAddress);
            return string.Join(":", Enumerable.Range(0, 6).Select(index => hex.Substring(index * 2, 2)));
        }
        return "Unknown device";
    }

    private static bool Useful(string? value) => !string.IsNullOrWhiteSpace(value) &&
        value != "-" && value != "—" && !value.Equals("Unknown device", StringComparison.OrdinalIgnoreCase);
}

/// <summary>Safe, human-readable network information for tooltips and clipboard actions. No credential property is included.</summary>
public sealed record WifiNetworkClipboardInfo(
    string Ssid,
    string Role,
    string Band,
    string Channel,
    string Security,
    string Status)
{
    public bool HasSsid => Useful(Ssid);
    public bool HasRole => Useful(Role);
    public bool HasBand => Useful(Band) && !Band.Equals("Unknown", StringComparison.OrdinalIgnoreCase);
    public bool HasChannel => Useful(Channel) && !Channel.Equals("Unknown", StringComparison.OrdinalIgnoreCase);
    public bool HasSecurity => Useful(Security) && !Security.Equals("Unknown", StringComparison.OrdinalIgnoreCase);
    public bool HasStatus => Useful(Status);
    public bool HasSummary => Summary.Length > 0;

    public string Summary => string.Join(Environment.NewLine, new[]
    {
        HasSsid ? $"SSID: {Ssid}" : null,
        HasRole ? $"Network role: {Role}" : null,
        HasBand ? $"Frequency band: {Band}" : null,
        HasChannel ? $"Channel: {Channel}" : null,
        HasSecurity ? $"Security: {Security}" : null,
        HasStatus ? $"Status: {Status}" : null
    }.Where(line => line is not null));

    public string Tooltip => Summary;

    public string ValueFor(string field) => field switch
    {
        "Ssid" when HasSsid => Ssid,
        "Role" when HasRole => Role,
        "Band" when HasBand => Band,
        "Channel" when HasChannel => Channel,
        "Security" when HasSecurity => Security,
        "Summary" when Summary.Length > 0 => Summary,
        _ => string.Empty
    };

    public static WifiNetworkClipboardInfo From(WifiRadioInfo network) => new(
        Safe(network.Ssid),
        network.NetworkRoleDisplay,
        Safe(WifiConfigurationDisplay.Band(network.Band)),
        FormatChannel(network.Channel),
        Safe(WifiConfigurationDisplay.Security(network.Security)),
        network.StatusDisplay);

    public static WifiNetworkClipboardInfo From(WifiConfiguredInterface network) => new(
        Safe(network.Ssid),
        network.RoleDisplay,
        Safe(network.BandDisplay),
        string.Empty,
        Safe(network.SecurityDisplay),
        network.OperationalStatus is "Unknown" or "Unavailable"
            ? network.ConfiguredStatusDisplay
            : network.OperationalStatus);

    private static string FormatChannel(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "auto" or "automatic" or "0" => "Automatic",
        string channel when int.TryParse(channel, out int number) && number > 0 => $"Channel {number}",
        _ => string.Empty
    };

    private static string Safe(string? value) => Useful(value) ? value!.Trim() : string.Empty;
    private static bool Useful(string? value) => !string.IsNullOrWhiteSpace(value) &&
        value != "-" && value != "—" && !value.Equals("N/A", StringComparison.OrdinalIgnoreCase);
}
