namespace RouterPilot.Models;

/// <summary>Unsaved, profile-bound values staged by a future network editor.</summary>
public sealed class WifiNetworkEditDraft
{
    public required string RouterProfileId { get; init; }
    public required long ContextVersion { get; init; }
    public required DateTimeOffset BaselineObservedAt { get; init; }
    public required string InterfaceName { get; init; }
    public required string BaselineSsid { get; init; }
    public required string BaselineSecurity { get; init; }
    public required string BaselineHidden { get; init; }
    public required string BaselineEnabled { get; init; }
    public string? ProposedSsid { get; init; }
    public string? ProposedSecurity { get; init; }
    public bool? ProposedHidden { get; init; }
    public bool? ProposedEnabled { get; init; }
    public string? ProposedPassword { get; init; }
    public override string ToString() => $"Wi-Fi draft {InterfaceName}; changes={(HasAnyChange ? "present" : "none")}; passwordChanged={!string.IsNullOrEmpty(ProposedPassword)}";
    public bool HasAnyChange => ProposedSsid is not null || ProposedSecurity is not null || ProposedHidden.HasValue || ProposedEnabled.HasValue || !string.IsNullOrEmpty(ProposedPassword);
}

public sealed record WifiNetworkEditValidation(bool IsValid, bool HasChanges, bool CanApply, IReadOnlyList<string> Errors, string ReviewSummary);

/// <summary>RPC value object. Its diagnostic representation never includes the key.</summary>
public sealed class WifiSetConfigPayload
{
    public required string InterfaceName { get; init; }
    public required string Ssid { get; init; }
    public required string Encryption { get; init; }
    public required string Key { get; init; }
    public required bool Hidden { get; init; }
    public required bool RandomBssid { get; init; }
    public required bool Initialized { get; init; }
    public required bool Enabled { get; init; }
    public override string ToString() => $"wifi.set_config iface={InterfaceName}; key=[redacted]";

    internal IReadOnlyDictionary<string, object> ToRpcParameters()
    {
        var values = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["init"] = Initialized, ["iface_name"] = InterfaceName, ["ssid"] = Ssid,
            ["encryption"] = Encryption, ["key"] = Key, ["hidden"] = Hidden,
            ["random_bssid"] = RandomBssid
        };
        values["enabled"] = Enabled;
        return values;
    }
}
