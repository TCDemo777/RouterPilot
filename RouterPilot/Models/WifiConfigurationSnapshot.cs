namespace RouterPilot.Models;

public enum WifiDiscoveryState { Supported, Unsupported, Unknown, TemporarilyUnavailable }
public enum WifiConfigurationFreshness { Current, Stale, Unsupported, Unavailable, Unknown }
public enum WifiNetworkRole { Unknown, Main, Guest, IoT }

public static class WifiNetworkRolePresentation
{
    public static string Display(WifiNetworkRole role) => role switch
    {
        WifiNetworkRole.Main => "Main",
        WifiNetworkRole.Guest => "Guest",
        WifiNetworkRole.IoT => "IoT",
        _ => "Unknown"
    };
}

public sealed record WifiRpcEvidence(string Method, WifiDiscoveryState State, string Detail)
{
    public string Display => $"{Method}: {State} · {Detail}";
}

public sealed record WifiConfigurationField(
    string Name,
    string CurrentValue,
    WifiDiscoveryState ReadSupport,
    string Source,
    string WriteEvidence,
    string ValidationRequirements,
    string PotentialDisruption);

public sealed record WifiConfiguredInterface(
    string Name,
    string Ssid,
    string RadioBand,
    string Enabled,
    string NetworkType,
    string Security,
    string Hidden,
    bool HasPassword)
{
    public string RadioDevice { get; init; } = string.Empty;
    public WifiNetworkRole Role => NetworkType switch
    {
        "Main" => WifiNetworkRole.Main,
        "Guest" => WifiNetworkRole.Guest,
        "IoT" => WifiNetworkRole.IoT,
        _ => WifiNetworkRole.Unknown
    };
    public string RoleDisplay => WifiNetworkRolePresentation.Display(Role);
    public WifiNetworkClipboardInfo ClipboardInfo => WifiNetworkClipboardInfo.From(this);
    public string NetworkTooltip => ClipboardInfo.Tooltip;
    public string BandDisplay => WifiConfigurationDisplay.Band(RadioBand);
    public string SecurityDisplay => WifiConfigurationDisplay.Security(Security);
    public string PasswordState => HasPassword ? "Password configured" : "Password not reported";
    public int? ConnectedDeviceCount { get; init; }
    public string ConnectedDeviceDisplay => ConnectedDeviceCount is int count ? $"Connected devices: {count}" : "Connected devices: Unknown";
    public string OperationalStatus { get; init; } = "Unknown";
    public string VisibilityDisplay => Hidden switch { "Enabled" => "Visibility: Hidden", "Disabled" => "Visibility: Visible", _ => "Visibility: Unknown" };
    public string ConfiguredStatusDisplay => Enabled is "Enabled" or "Disabled" ? $"Configured: {Enabled}" : "Configured: Unknown";
    internal byte[]? PasswordToken { get; init; }
}

public sealed record WifiConfiguredRadio(
    string Device,
    string Band,
    string Channel,
    string ChannelWidth,
    string HardwareMode,
    string TransmitPower,
    string OperationalState,
    string OperationalChannel,
    IReadOnlyList<int> SupportedChannels,
    IReadOnlyList<string> SupportedWidths,
    IReadOnlyList<string> SupportedModes,
    IReadOnlyList<string> SupportedSecurityModes)
{
    public WifiDiscoveryState OperationalReadState { get; init; } = WifiDiscoveryState.Unknown;
    public string BandDisplay => WifiConfigurationDisplay.Band(Band);
    public string DeviceDisplay => string.IsNullOrWhiteSpace(Device) ? "Unknown radio" : $"Radio {Device.Trim()}";
    public bool IsManualChannel => ConfiguredChannelMode == "Manual";
    public string ConfiguredChannelMode =>
        Channel.Trim().Equals("auto", StringComparison.OrdinalIgnoreCase) || Channel.Trim() == "0" ? "Automatic" :
        int.TryParse(Channel.Trim(), out int channel) && channel > 0 ? "Manual" : "Unknown";
    public string ConfiguredManualChannelDisplay => IsManualChannel ? $"Channel {Channel.Trim()}" : string.Empty;
    public string OperatingChannelDisplay => OperationalReadState switch
    {
        WifiDiscoveryState.Unsupported => "Unsupported",
        WifiDiscoveryState.TemporarilyUnavailable => "Unavailable",
        WifiDiscoveryState.Unknown => "Unknown",
        _ when int.TryParse(OperationalChannel.Trim(), out int channel) && channel > 0 => $"Channel {channel}",
        _ => "Unknown"
    };
    public string OperationalStatusDisplay => OperationalReadState switch
    {
        WifiDiscoveryState.Unsupported => "Unsupported",
        WifiDiscoveryState.TemporarilyUnavailable => "Unavailable",
        WifiDiscoveryState.Unknown => "Unknown",
        _ when string.IsNullOrWhiteSpace(OperationalState) => "Unknown",
        _ => char.ToUpperInvariant(OperationalState.Trim()[0]) + OperationalState.Trim()[1..]
    };
    public string ChannelWidthDisplay => FormatChannelWidth(ChannelWidth);
    public string FirmwareAdvertisedChannelsDisplay => SupportedChannels.Count == 0
        ? string.Empty
        : "Firmware-advertised channels: " + string.Join(", ", SupportedChannels);
    public bool HasFirmwareAdvertisedChannels => SupportedChannels.Count > 0;
    public string SupportedWidthsDisplay => SupportedWidths.Count == 0
        ? string.Empty
        : "Supported widths: " + string.Join(", ", SupportedWidths);
    public bool HasSupportedWidths => SupportedWidths.Count > 0;

    private static string FormatChannelWidth(string? value)
    {
        string width = (value ?? string.Empty).Trim().ToUpperInvariant();
        if (int.TryParse(width, out int numericWidth) && numericWidth > 0)
            return $"{numericWidth} MHz";
        foreach (string prefix in new[] { "EHT", "HE", "VHT", "HT" })
            if (width.StartsWith(prefix, StringComparison.Ordinal) &&
                int.TryParse(width[prefix.Length..], out numericWidth) && numericWidth > 0)
                return $"{numericWidth} MHz";
        return "Unknown";
    }
}

public sealed record WifiMloInterface(string Name, string Enabled, string Band, string Ssid, string Security, string NetworkType, string Hidden);

public sealed record WifiConfiguredSubnet(
    string Name,
    string Enabled,
    string ClientIsolation,
    string WanAccess,
    string Address,
    string Netmask);

internal sealed class WifiNetworkCurrentState
{
    public required WifiConfiguredInterface SafeState { get; init; }
    public required string Key { get; init; }
    public required bool? RandomBssid { get; init; }
    public required bool? Initialized { get; init; }
    public override string ToString() => $"Wi-Fi current state iface={SafeState.Name}; key=[redacted]";
}

/// <summary>Sanitised, read-only configuration discovery; never contains Wi-Fi key material.</summary>
public sealed record WifiConfigurationSnapshot(
    string RouterProfileId,
    long ContextVersion,
    DateTimeOffset ObservedAt,
    IReadOnlyList<WifiConfiguredRadio> Radios,
    IReadOnlyList<WifiConfiguredInterface> Interfaces,
    IReadOnlyList<WifiMloInterface> MloInterfaces,
    IReadOnlyList<WifiConfiguredSubnet> Subnets,
    IReadOnlyList<WifiRpcEvidence> Evidence,
    IReadOnlyList<WifiConfigurationField> Fields,
    string Availability)
{
    public WifiConfigurationFreshness Freshness => DetermineFreshness();
    public string FreshnessDisplay => Freshness switch
    {
        WifiConfigurationFreshness.Current => $"Current · read {ObservedAt.ToLocalTime():t}",
        WifiConfigurationFreshness.Stale => $"Stale · last successful read {ObservedAt.ToLocalTime():g}",
        WifiConfigurationFreshness.Unsupported => "Unsupported by router",
        WifiConfigurationFreshness.Unavailable => "Unavailable",
        _ => "Unknown"
    };

    /// <summary>Unknown unless a write endpoint and payload are validated for this model/firmware.</summary>
    public WifiDiscoveryState SetConfigWriteSupport { get; init; } = WifiDiscoveryState.Unknown;
    public bool CanEditNetworks => SetConfigWriteSupport == WifiDiscoveryState.Supported;
    public string NetworkEditingUserMessage => CanEditNetworks
        ? "Changes are not validated on this router yet. Review carefully before applying."
        : "Wi-Fi editing is unavailable for this router.";
    public IReadOnlyList<WifiRpcEvidence> DiagnosticEvidence => Evidence
        .Where(item => !item.Method.Contains("set_config", StringComparison.OrdinalIgnoreCase)).ToArray();

    public bool IsForContext(string profileId, long contextVersion) =>
        RouterProfileId == profileId && ContextVersion == contextVersion;

    private WifiConfigurationFreshness DetermineFreshness()
    {
        if (Availability.Contains("last verified", StringComparison.OrdinalIgnoreCase) ||
            Availability.Contains("stale", StringComparison.OrdinalIgnoreCase))
            return WifiConfigurationFreshness.Stale;

        WifiDiscoveryState? configState = Evidence.FirstOrDefault(item =>
            string.Equals(item.Method, "wifi.get_config", StringComparison.Ordinal))?.State;
        if (configState == WifiDiscoveryState.Unsupported) return WifiConfigurationFreshness.Unsupported;
        if (configState == WifiDiscoveryState.TemporarilyUnavailable) return WifiConfigurationFreshness.Unavailable;
        if (configState == WifiDiscoveryState.Unknown) return WifiConfigurationFreshness.Unknown;
        if (configState == WifiDiscoveryState.Supported)
            return Radios.Count > 0 ? WifiConfigurationFreshness.Current : WifiConfigurationFreshness.Unknown;
        return Availability.Contains("unavailable", StringComparison.OrdinalIgnoreCase) ||
               Availability.Contains("context changed", StringComparison.OrdinalIgnoreCase)
            ? WifiConfigurationFreshness.Unavailable
            : WifiConfigurationFreshness.Unknown;
    }

    public static WifiConfigurationSnapshot Unavailable(string profileId, long contextVersion, string availability) =>
        new(profileId, contextVersion, DateTimeOffset.UtcNow, [], [], [], [], [], [], availability);
}
