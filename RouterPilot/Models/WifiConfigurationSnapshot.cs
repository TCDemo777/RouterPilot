namespace RouterPilot.Models;

public enum WifiDiscoveryState { Supported, Unsupported, Unknown, TemporarilyUnavailable }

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
    public string SupportedOptionsDisplay => string.Join(" · ", new[]
    {
        SupportedChannels.Count > 0 ? "Channels " + string.Join(", ", SupportedChannels) : string.Empty,
        SupportedWidths.Count > 0 ? "Widths " + string.Join(", ", SupportedWidths) : string.Empty,
        SupportedModes.Count > 0 ? "Modes " + string.Join(", ", SupportedModes) : string.Empty,
        SupportedSecurityModes.Count > 0 ? "Security " + string.Join(", ", SupportedSecurityModes) : string.Empty
    }.Where(value => value.Length > 0));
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

    public static WifiConfigurationSnapshot Unavailable(string profileId, long contextVersion, string availability) =>
        new(profileId, contextVersion, DateTimeOffset.UtcNow, [], [], [], [], [], [], availability);
}
