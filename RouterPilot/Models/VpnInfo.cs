using System.Collections.Generic;

namespace RouterPilot.Models;

public enum VpnConfigurationHealth
{
    Unknown,
    Healthy,
    Unlinked
}

public enum VpnProfileInventoryState
{
    Unknown,
    Available,
    Unavailable
}

public enum VpnProfileActivityState
{
    Unknown,
    Active,
    Inactive
}

public enum VpnRoutingPolicyState
{
    Unknown,
    Available,
    Unavailable
}

/// <summary>
/// Resolves the current provider configuration independently from the
/// connection state.  A selection requirement is actionable, not a tunnel
/// failure.
/// </summary>
public enum VpnServerConfigResolutionState
{
    Unavailable,
    Resolved,
    SelectionRequired
}

/// <summary>Sanitized comparison result for read-only WireGuard handshake timestamps.</summary>
public enum VpnWireGuardHandshakeState
{
    Unavailable,
    Successful,
    NoHandshake
}

public sealed class VpnWireGuardHandshakeSnapshot
{
    // Sorted timestamps only. Peer keys, endpoints, and raw command output are
    // deliberately discarded before this value crosses the router boundary.
    public IReadOnlyList<long> LatestHandshakeTimestamps { get; init; } = [];
    public bool IsAvailable { get; init; }
}

/// <summary>Current presence reported by the shared, aggregate GL.iNet client inventory.</summary>
public enum VpnRoutingDevicePresence
{
    Unknown,
    Online,
    Offline
}

public enum VpnRoutingDeviceStatus
{
    Unknown,
    Offline,
    DeviceOnline,
    UsingVpn
}

/// <summary>Read-only router policy assignment. The MAC remains the stable identity; the display is presentation-only.</summary>
public sealed class VpnRoutingDeviceAssignment
{
    public string ClientIdentity { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public bool IsResolved { get; init; }
    public VpnRoutingDevicePresence Presence { get; init; } = VpnRoutingDevicePresence.Unknown;
    public VpnRoutingDeviceStatus Status { get; init; } = VpnRoutingDeviceStatus.Unknown;
    public string StatusDisplay => Status switch
    {
        VpnRoutingDeviceStatus.UsingVpn => "Using VPN",
        VpnRoutingDeviceStatus.DeviceOnline => "Device online",
        VpnRoutingDeviceStatus.Offline => "Offline",
        _ => "Unknown"
    };

    public static VpnRoutingDeviceAssignment WithTunnelConnection(
        VpnRoutingDeviceAssignment assignment, bool tunnelConnected) => new()
    {
        ClientIdentity = assignment.ClientIdentity,
        DisplayName = assignment.DisplayName,
        IsResolved = assignment.IsResolved,
        Presence = assignment.Presence,
        Status = assignment.Presence switch
        {
            VpnRoutingDevicePresence.Offline => VpnRoutingDeviceStatus.Offline,
            VpnRoutingDevicePresence.Online when tunnelConnected => VpnRoutingDeviceStatus.UsingVpn,
            VpnRoutingDevicePresence.Online => VpnRoutingDeviceStatus.DeviceOnline,
            _ => VpnRoutingDeviceStatus.Unknown
        }
    };
}

public sealed class VpnInventorySnapshot
{
    public IReadOnlyList<VpnTunnelInfo> Tunnels { get; init; } = [];
    public IReadOnlyList<VpnClientProfileInfo> Profiles { get; init; } = [];
    public VpnProfileInventoryState ProfileInventoryState { get; init; } = VpnProfileInventoryState.Unknown;
    // Safe provider identity only; provider credentials never leave the router service.
    public VpnProviderGroupInfo? PiaProviderGroup { get; init; }
    public IReadOnlyList<VpnPiaTunnelConfigSelection> PiaConfigSelections { get; init; } = [];
}

/// <summary>Safe, current-read-only PIA configuration selection state.</summary>
public sealed class VpnPiaTunnelConfigSelection
{
    public int TunnelId { get; init; }
    public int GroupId { get; init; }
    public VpnServerConfigResolutionState State { get; init; }
    public IReadOnlyList<VpnProviderServerInfo> Candidates { get; init; } = [];
    public VpnProviderServerInfo? CurrentServer { get; init; }
}

/// <summary>Safe, display-only identity of a discovered PIA WireGuard provider group.</summary>
public sealed class VpnProviderGroupInfo
{
    public int GroupId { get; init; }
    public string ProviderName { get; init; } = "PIA";
}

/// <summary>Safe catalogue identity. Peer IDs and WireGuard material are deliberately excluded.</summary>
public sealed class VpnProviderServerInfo
{
    public int GroupId { get; init; }
    public string CountryName { get; init; } = string.Empty;
    public string CityName { get; init; } = string.Empty;
    public string Hostname { get; init; } = string.Empty;
    // Current router reference only. It is never displayed, logged, or used
    // as a durable provider identity.
    internal int? ExistingConfigId { get; init; }
    // Display-only ordinal assigned while projecting router-resident configs.
    // It distinguishes same-location candidates without revealing config IDs.
    public int ExistingCandidateOrdinal { get; init; }
    public bool IsExistingConfigCandidate => ExistingConfigId is > 0;
    public string DisplayName => string.IsNullOrWhiteSpace(CityName) ? Hostname : $"{CountryName} — {CityName} — {Hostname}";
    // This display value is intentionally location-first; selection remains
    // keyed by CatalogueIdentity and the full safe label remains available.
    public string LocationDisplay
    {
        get
        {
            string location = string.IsNullOrWhiteSpace(CityName)
                ? (string.IsNullOrWhiteSpace(CountryName) ? Hostname : CountryName)
                : $"{CountryName} \u2014 {CityName}";
            if (string.IsNullOrWhiteSpace(location)) location = "VPN server";
            return ExistingCandidateOrdinal > 0 ? $"{location} · {ExistingCandidateOrdinal}" : location;
        }
    }
    public string CatalogueIdentity => IsExistingConfigCandidate
        ? $"existing\u001f{GroupId}\u001f{ExistingConfigId}"
        : $"{GroupId}\u001f{CountryName}\u001f{CityName}\u001f{Hostname}";
}

public sealed class VpnProviderServerCatalogueResult
{
    public bool Success { get; init; }
    public int TunnelId { get; init; }
    public int GroupId { get; init; }
    public IReadOnlyList<VpnProviderServerInfo> Servers { get; init; } = [];
    public string Message { get; init; } = string.Empty;
}

public sealed class VpnProviderConfigGenerationResult
{
    public bool Success { get; init; }
    public int TunnelId { get; init; }
    public string Message { get; init; } = string.Empty;
    // The generated config is verified, but RouterPilot has no proven mutation
    // contract for switching the active tunnel reference to it.
    public bool GeneratedConfigVerified { get; init; }
    public VpnProviderServerInfo? AuthoritativeServer { get; init; }
}

/// <summary>Safe result for the generic selected-device routing mutation.</summary>
public sealed class VpnDeviceAssignmentResult
{
    public bool Success { get; init; }
    public bool IsEmptyEffectiveAssignment { get; init; }
    public int TunnelId { get; init; }
    public string Message { get; init; } = string.Empty;
}

public sealed class VpnDeviceEditorItem
{
    // Internal normalized identity; never displayed or logged.
    internal string Identity { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public string IpAddress { get; init; } = string.Empty;
    public string MacAddress { get; init; } = string.Empty;
    public string SearchTerms { get; init; } = string.Empty;
    public string StatusDisplay { get; init; } = string.Empty;
    public bool IsUnknownExistingAssignment { get; init; }
    public bool CanEdit => !IsUnknownExistingAssignment;
    public bool IsSelected { get; set; }
}

/// <summary>Sanitized generated-config metadata used only for authoritative read-back.</summary>
public sealed class VpnProviderGeneratedConfigInfo
{
    // Current read-back reference only; never a durable server identity and
    // not exposed through UI bindings or diagnostic exports.
    internal int PeerId { get; init; }
    public string Name { get; init; } = string.Empty;
    public string Location { get; init; } = string.Empty;
    public string Endpoint { get; init; } = string.Empty;
}

public sealed class VpnTunnelInfo
{
    public string Id { get; init; } = string.Empty;
    public int TunnelId { get; init; }
    public string Name { get; init; } = string.Empty;
    public bool Enabled { get; init; }
    public bool KillSwitch { get; init; }
    public string StateDisplay => Enabled ? "Enabled" : "Disabled";
    public string KillSwitchDisplay => KillSwitch ? "Kill switch configured: On" : "Kill switch configured: Off";
    public string Protocol { get; init; } = "Unknown";
    public string InterfaceName { get; init; } = string.Empty;
    public IReadOnlyList<int> ProfileGroupIds { get; init; } = [];
    // The currently reported profile group for this tunnel, when the live
    // router status still identifies one. Group identity, not peer ID, is the
    // stable configuration correlation key.
    public int? SelectedProfileGroupId { get; init; }
    public bool SelectedProfileGroupExists { get; init; }
    public string ActiveProfileName { get; init; } = string.Empty;
    public string LinkedProfilesDisplay { get; init; } = string.Empty;
    public string ConfiguredProfileName { get; init; } = string.Empty;
    public string ConfiguredLocation { get; init; } = string.Empty;
    public bool HasConfiguredLocation => !string.IsNullOrWhiteSpace(ConfiguredLocation);
    public string? FromType { get; init; }
    public string? ToType { get; init; }
    public bool? Masquerade { get; init; }
    public bool? LocalAccess { get; init; }
    public string? ServicePolicy { get; init; }
    public VpnRoutingPolicyState RoutingPolicyState { get; init; } = VpnRoutingPolicyState.Unknown;
    public VpnInternetRoutingScope InternetRoutingScope { get; init; } = VpnInternetRoutingScope.Unknown;
    // Router-supplied identities are retained separately from friendly names.
    public IReadOnlyList<string> RoutingDeviceIdentities { get; init; } = [];
    public IReadOnlyList<VpnRoutingDeviceAssignment> RoutingDevices { get; init; } = [];
    public bool HasRoutingInformation => RoutingPolicyState == VpnRoutingPolicyState.Available;
    public string RoutingScopeDisplay => InternetRoutingScope switch
    {
        VpnInternetRoutingScope.DefaultInternet => "All devices / Default Internet route",
        VpnInternetRoutingScope.SelectedDevices => "Selected devices",
        VpnInternetRoutingScope.BypassOrExclusion => "Bypass or exclusion policy",
        _ => "Unavailable"
    };
    public string RoutingDevicesHeading => RoutingDevices.Count == 0 ? string.Empty : RoutingDevices.Count == 1 ? "Devices assigned to VPN" : $"Devices assigned to VPN ({RoutingDevices.Count})";
    public string RoutingEmptyDisplay => InternetRoutingScope == VpnInternetRoutingScope.SelectedDevices && RoutingDevices.Count == 0 ? "No devices currently assigned" : string.Empty;
    public bool HasRoutingDevices => RoutingDevices.Count > 0;
    public string AssignedDeviceCountDisplay => InternetRoutingScope switch
    {
        VpnInternetRoutingScope.DefaultInternet => "Routing applies to all devices",
        VpnInternetRoutingScope.SelectedDevices => RoutingDeviceIdentities.Count == 1 ? "1 device assigned" : $"{RoutingDeviceIdentities.Count} devices assigned",
        VpnInternetRoutingScope.BypassOrExclusion => "Bypass or exclusion policy",
        _ => "Routing policy unavailable"
    };
    public bool HasRoutingEmptyDisplay => !string.IsNullOrEmpty(RoutingEmptyDisplay);
    public bool CanManageRoutingDevices => !Enabled && LiveStatus?.Enabled is not true && TransitionIntent == VpnTransitionIntent.None &&
        string.Equals(Protocol, "WireGuard", StringComparison.OrdinalIgnoreCase) &&
        RoutingPolicyState == VpnRoutingPolicyState.Available && InternetRoutingScope == VpnInternetRoutingScope.SelectedDevices &&
        string.Equals(FromType, "mac", StringComparison.OrdinalIgnoreCase) && string.Equals(ToType, "default", StringComparison.OrdinalIgnoreCase);
    // -1 means the router did not associate a profile group with this tunnel.
    public int ServerConfigCount { get; init; } = -1;
    public VpnServerConfigResolutionState ServerConfigResolutionState { get; init; } = VpnServerConfigResolutionState.Resolved;
    public int ServerCandidateCount { get; init; }
    public string ServerSelectionDisplay => ServerConfigResolutionState == VpnServerConfigResolutionState.SelectionRequired
        ? $"{ServerCandidateCount} server configuration{(ServerCandidateCount == 1 ? string.Empty : "s")} available"
        : string.Empty;
    public bool ServerSelectionRequired => ServerConfigResolutionState == VpnServerConfigResolutionState.SelectionRequired;
    public VpnLiveStatusInfo? LiveStatus { get; init; }
    public VpnConfigurationHealth ConfigurationHealth { get; init; } = VpnConfigurationHealth.Unknown;
    public bool HasConfigurationAttention => ConfigurationHealth == VpnConfigurationHealth.Unlinked;
    public bool HasConnectionAttemptFailure { get; init; }
    // This is set only after a bounded, read-only WireGuard handshake check
    // confirms the router is still transitioning without a handshake.
    public bool HasWireGuardHandshakeFailure { get; init; }
    public VpnTransitionIntent TransitionIntent { get; init; }
    public string ConfigurationAttentionTitle => "VPN profile is not linked to the Primary Tunnel.";
    public string ConfigurationAttentionDetail => "The VPN provider profile is available, but the router's Primary Tunnel is not currently associated with it.";
    public string ConnectionFailureTitle => "VPN connection did not complete";
    public string ConnectionFailureDetail => HasWireGuardHandshakeFailure
        ? "WireGuard is not completing a handshake. Refresh the provider/server configuration in the router VPN settings, reselect the server, and try again."
        : "The selected VPN server or location may be unavailable. You can retry or choose another location.";
    public string ConnectionState => HasConfigurationAttention ? "Configuration needs attention" : HasConnectionAttemptFailure ? "Connection did not complete" : TransitionIntent switch
    {
        VpnTransitionIntent.Connecting => "Connecting",
        VpnTransitionIntent.Disconnecting => "Disconnecting",
        _ => LiveStatus?.ConnectionState ?? (Enabled ? "Transitioning" : "Disconnected")
    };
    public string ActionDisplay => ConnectionState switch
    {
        "Connecting" => "Connecting…",
        "Disconnecting" => "Disconnecting…",
        _ when Enabled => "Disconnect",
        _ => "Connect"
    };
    public bool CanToggle => TransitionIntent == VpnTransitionIntent.None && (Enabled || CanConnect);
    public bool HasLiveConnection => LiveStatus?.IsConnected == true;
    public string LiveLocation => LiveStatus?.LocationDisplay ?? string.Empty;
    public string LiveServerName => LiveStatus?.ServerName ?? string.Empty;
    public string LiveVirtualIp => LiveStatus?.VirtualIpv4 ?? string.Empty;
    public string LiveEndpoint => LiveStatus?.EndpointDisplay ?? string.Empty;
    public string LiveDownload => LiveStatus?.DownloadDisplay ?? string.Empty;
    public string LiveUpload => LiveStatus?.UploadDisplay ?? string.Empty;
    // ServerConfigCount is the inventory count for the provider group.  It
    // deliberately remains greater than one after the user makes one of
    // those configs Primary.  Only the explicit resolution state can say
    // that the inventory still needs a choice.
    public bool HasServerSelectionLimitation => !Enabled && (ServerConfigResolutionState == VpnServerConfigResolutionState.SelectionRequired || ServerConfigCount == 0);
    public bool CanConnect => !HasConfigurationAttention && ServerConfigResolutionState != VpnServerConfigResolutionState.SelectionRequired && (Enabled || !HasServerSelectionLimitation);
    public string ServerSelectionLimitationText => ServerConfigResolutionState == VpnServerConfigResolutionState.SelectionRequired
        ? "Server selection required"
        : ServerConfigCount == 0
        ? "No VPN server is configured for this profile."
        : "Multiple VPN servers configured";
    public string ServerSelectionLimitationDetail => ServerConfigResolutionState == VpnServerConfigResolutionState.SelectionRequired
        ? "Choose and apply one server before connecting."
        : ServerConfigCount > 1
        ? "Choose and apply one server before connecting."
        : string.Empty;
}

public sealed class VpnLiveStatusInfo
{
    public int TunnelId { get; init; }
    public bool Enabled { get; init; }
    public int Status { get; init; }
    public string Protocol { get; init; } = "Unknown";
    public long? RxBytes { get; init; }
    public long? TxBytes { get; init; }
    public string? PeerName { get; init; }
    public IReadOnlyList<string> Domains { get; init; } = [];
    public int? GroupId { get; init; }
    public int? PeerId { get; init; }
    public string? Via { get; init; }
    public int? Port { get; init; }
    public string? TunnelName { get; init; }
    public string? VirtualIpv4 { get; init; }
    public string? LocationDisplay { get; init; }
    public string? ServerName { get; init; }
    public bool IsConnected => Status == 1;
    public string ConnectionState => IsConnected ? "Connected" : Enabled ? "Transitioning" : "Disconnected";
    public string EndpointDisplay => Domains.Count == 0 ? string.Empty : string.Join(", ", Domains) + (Port is > 0 ? $" : {Port}" : string.Empty);
    public string DownloadDisplay => FormatBytes(RxBytes);
    public string UploadDisplay => FormatBytes(TxBytes);
    private static string FormatBytes(long? bytes)
    {
        if (bytes is null) return "—";
        string[] units = ["B", "KB", "MB", "GB", "TB"]; double value = Math.Max(0, bytes.Value); int unit = 0;
        while (value >= 1024 && unit < units.Length - 1) { value /= 1024; unit++; }
        return unit == 0 ? $"{value:0} {units[unit]}" : $"{value:0.##} {units[unit]}";
    }
}

public sealed class VpnConfigMetadata
{
    public string Protocol { get; init; } = "Unknown";
    public int GroupId { get; init; }
    public int PeerId { get; init; }
    public string GroupName { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string Location { get; init; } = string.Empty;
    public bool IsProvider { get; init; }
}

public sealed class VpnClientProfileInfo
{
    public int GroupId { get; init; }
    public string Name { get; init; } = string.Empty;
    public string Protocol { get; init; } = "Unknown";
    public bool IsUsedByTunnel { get; init; }
    public IReadOnlyList<int> TunnelIds { get; init; } = [];
    public string UsedByDisplay { get; init; } = string.Empty;
    public int ServerConfigCount { get; init; }
    // Current router configuration metadata, not a durable peer selection.
    public int? CurrentPeerId { get; init; }
    public string CurrentLocation { get; init; } = string.Empty;
    // Profile inventory and active tunnel state are intentionally separate.
    // A configured but inactive profile remains a real profile.
    public VpnProfileActivityState ActivityState { get; init; } = VpnProfileActivityState.Unknown;
    public string ActivityStateDisplay => ActivityState switch
    {
        VpnProfileActivityState.Active => "Active",
        VpnProfileActivityState.Inactive => "Inactive",
        _ => "State unavailable"
    };
}

public sealed class VpnOperationResult
{
    public bool Success { get; init; }
    public string FailureCategory { get; init; } = string.Empty;
    public string Message { get; init; } = string.Empty;
    public int TunnelId { get; init; }
    public bool RollbackAttempted { get; init; }
    public bool RollbackVerified { get; init; }
}
