using System.Collections.ObjectModel;
using System.Collections.Generic;
using System;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RouterPilot.Models;
using RouterPilot.Services;

namespace RouterPilot.ViewModels;

public sealed partial class VpnViewModel : ObservableObject
{
    private readonly VpnOperationIntentService? _operationIntent;
    private Func<Task>? _makePrimaryAction;
    private Func<Task>? _refreshExistingServersAction;
    private readonly Dictionary<string, bool?> _peerStates = new(StringComparer.OrdinalIgnoreCase);
    public ObservableCollection<string> TailscaleHistory { get; } = new();
    public string TailscaleHistoryText => TailscaleHistory.Count == 0 ? "No Tailscale state changes observed this session." : string.Join("\n", TailscaleHistory);
    public string TailscaleAttention => TailscaleStatus?.State switch { TailscaleState.NeedsLogin => "Tailscale needs login.", TailscaleState.Stopped => "Tailscale daemon is stopped.", TailscaleState.Unavailable => "Tailscale telemetry is unavailable.", _ => string.Empty };
    public ObservableCollection<VpnTunnelInfo> VpnTunnels { get; } = new();
    public ObservableCollection<VpnClientProfileInfo> VpnProfiles { get; } = new();
    public ObservableCollection<VpnProviderServerInfo> PiaProviderServers { get; } = new();
    // Router-resident candidates used solely to resolve SelectionRequired.
    // This collection is never sourced from, or invalidated by, provider refresh.
    public ObservableCollection<VpnProviderServerInfo> ExistingRouterServers { get; } = new();
    public ObservableCollection<VpnProviderServerInfo> ExistingPiaConfigCandidates => ExistingRouterServers;
    public ObservableCollection<VpnDeviceEditorItem> VpnDeviceEditorItems { get; } = new();
    public ObservableCollection<VpnDeviceEditorItem> VpnDeviceEditorVisibleItems { get; } = new();
    [ObservableProperty] private bool vpnIsLoading;
    [ObservableProperty] private bool vpnInventoryLoadCompleted;
    [ObservableProperty] private string vpnStatus = string.Empty;
    [ObservableProperty] private bool vpnSupported;
    [ObservableProperty] private VpnProfileInventoryState vpnProfileInventoryState = VpnProfileInventoryState.Unknown;
    [ObservableProperty] private int piaProviderTunnelId;
    [ObservableProperty] private int piaProviderGroupId;
    [ObservableProperty] private VpnProviderServerInfo? selectedPiaProviderServer;
    [ObservableProperty] private VpnProviderServerInfo? selectedExistingPiaConfigCandidate;
    [ObservableProperty] private bool piaProviderOperationRunning;
    [ObservableProperty] private bool piaProviderServerCatalogueReady;
    [ObservableProperty] private string piaProviderStatus = string.Empty;
    [ObservableProperty] private VpnServerConfigResolutionState piaConfigResolutionState = VpnServerConfigResolutionState.Unavailable;
    [ObservableProperty] private string piaCurrentServerDisplay = string.Empty;
    [ObservableProperty] private int piaCurrentServerConfigId;
    [ObservableProperty] private bool vpnDeviceEditorOpen;
    [ObservableProperty] private int vpnDeviceEditorTunnelId;
    [ObservableProperty] private string vpnDeviceEditorStatus = string.Empty;
    [ObservableProperty] private string vpnDeviceEditorSearchText = string.Empty;
    [ObservableProperty] private string vpnInventoryFreshnessDisplay = "Not checked";
    [ObservableProperty] private int selectedVpnDeviceCount;
    [ObservableProperty] private int visibleVpnDeviceCount;
    [ObservableProperty] private TailscaleStatus? tailscaleStatus;
    [ObservableProperty] private bool tailscaleIsLoading;
    [ObservableProperty] private TailscaleConfigurationSnapshot tailscaleConfiguration = TailscaleConfigurationSnapshot.Unknown;
    [ObservableProperty] private bool tailscaleSettingsApplying;
    public bool TailscaleEnabled => TailscaleConfiguration.Enabled == true;
    public bool TailscaleEnabledCanEdit => !TailscaleSettingsApplying && TailscaleConfiguration.EnabledCapability == TailscaleCapabilityState.Supported;
    public bool TailscaleLanEnabled => TailscaleConfiguration.LanEnabled == true;
    public bool TailscaleWanEnabled => TailscaleConfiguration.WanEnabled == true;
    public bool TailscaleLanCanEdit => !TailscaleSettingsApplying && TailscaleConfiguration.Enabled == true && TailscaleConfiguration.LanCapability == TailscaleCapabilityState.Supported;
    public bool TailscaleWanCanEdit => !TailscaleSettingsApplying && TailscaleConfiguration.Enabled == true && TailscaleConfiguration.WanCapability == TailscaleCapabilityState.Supported;
    public string TailscaleEnabledDisplay => TailscaleConfiguration.EnabledDisplay;
    public string TailscaleLanDisplay => TailscaleConfiguration.LanDisplay;
    public string TailscaleWanDisplay => TailscaleConfiguration.WanDisplay;
    public VpnViewModel(VpnOperationIntentService? operationIntent = null)
    {
        _operationIntent = operationIntent;
        VpnTunnels.CollectionChanged += (_, _) => NotifyVpnSummary();
        MakePrimaryCommand = new AsyncRelayCommand(ExecuteMakePrimaryAsync, () => CanApplyExistingPiaConfig && _makePrimaryAction is not null);
        RefreshExistingServersCommand = new AsyncRelayCommand(ExecuteRefreshExistingServersAsync, () => CanRefreshExistingRouterServers && _refreshExistingServersAction is not null);
    }
    partial void OnVpnDeviceEditorSearchTextChanged(string value) => ApplyVpnDeviceEditorFilter();
    public void ApplyVpnDeviceEditorFilter()
    {
        string search = VpnDeviceEditorSearchText.Trim();
        VpnDeviceEditorVisibleItems.Clear();
        foreach (VpnDeviceEditorItem item in VpnDeviceEditorItems)
        {
            // Unknown assignments are pinned in view and remain selected regardless of filtering.
            if (item.IsUnknownExistingAssignment || DeviceSearchMatcher.MatchesFields(search, item.DisplayName, item.SearchTerms, item.IpAddress, item.MacAddress))
                VpnDeviceEditorVisibleItems.Add(item);
        }
        VisibleVpnDeviceCount = VpnDeviceEditorVisibleItems.Count;
        OnPropertyChanged(nameof(VpnDeviceEditorResultCountDisplay));
    }
    public void NotifyVpnDeviceEditorSelectionChanged() =>
        SelectedVpnDeviceCount = VpnDeviceEditorItems.Count(item => item.IsSelected);
    public void SetVpnInventoryFreshness(string value)
    {
        VpnInventoryFreshnessDisplay = value;
        OnPropertyChanged(nameof(VpnInventoryAvailabilityDisplay));
    }
    private void NotifyVpnSummary()
    {
        OnPropertyChanged(nameof(ConnectedTunnelCount));
        OnPropertyChanged(nameof(DisconnectedTunnelCount));
        OnPropertyChanged(nameof(TransitioningTunnelCount));
        OnPropertyChanged(nameof(ConfiguredAssignmentCount));
        OnPropertyChanged(nameof(VpnInventoryAvailabilityDisplay));
    }
    public IAsyncRelayCommand MakePrimaryCommand { get; }
    public IAsyncRelayCommand RefreshExistingServersCommand { get; }
    public void SetMakePrimaryAction(Func<Task> action)
    {
        _makePrimaryAction = action;
        MakePrimaryCommand.NotifyCanExecuteChanged();
    }
    private Task ExecuteMakePrimaryAsync() => _makePrimaryAction?.Invoke() ?? Task.CompletedTask;
    public void SetRefreshExistingServersAction(Func<Task> action)
    {
        _refreshExistingServersAction = action;
        RefreshExistingServersCommand.NotifyCanExecuteChanged();
    }
    private Task ExecuteRefreshExistingServersAsync() => _refreshExistingServersAction?.Invoke() ?? Task.CompletedTask;
    public string TailscaleStateDisplay => TailscaleStatus?.State switch { TailscaleState.Connected => "Connected", TailscaleState.NeedsLogin => "Needs login", TailscaleState.Stopped => "Stopped", TailscaleState.NotInstalled => "Not installed", TailscaleState.Incompatible => "Incompatible", _ => "Unavailable" };
    public string TailscaleAddressDisplay => TailscaleStatus is { Addresses.Count: > 0 } status ? string.Join("\n", status.Addresses) : "—";
    public string TailscaleIPv4Display => string.IsNullOrWhiteSpace(TailscaleStatus?.IPv4) ? "—" : TailscaleStatus.IPv4;
    public string TailscaleIPv6Display => string.IsNullOrWhiteSpace(TailscaleStatus?.IPv6) ? "—" : TailscaleStatus.IPv6;
    public string TailscalePeerCountDisplay => TailscaleStatus?.PeerCount?.ToString() ?? "—";
    public string TailscaleOnlinePeerCountDisplay => TailscaleStatus?.OnlinePeerCount?.ToString() ?? "—";
    public string TailscalePeerSummaryDisplay => TailscaleStatus is { PeerCount: int total, OnlinePeerCount: int online } ? $"{total} / {online}" : "—";
    public void ApplyTailscaleStatus(TailscaleStatus status)
    {
        TailscaleStatus? previous = TailscaleStatus;
        bool usableTransition = previous is not null && status.State is not TailscaleState.Unavailable and not TailscaleState.Incompatible;
        if (usableTransition && previous!.State != status.State)
            AddTailscaleHistory($"Tailscale state changed: {previous.State} -> {status.State}");
        if (previous?.PeerDataAvailable == true && status.PeerDataAvailable)
            foreach (TailscalePeer peer in status.Peers)
                if (_peerStates.TryGetValue(peer.Name, out bool? old) && old != peer.Online)
                    AddTailscaleHistory($"{peer.DisplayName} is now {peer.OnlineDisplay}");
        _peerStates.Clear();
        if (status.PeerDataAvailable)
            foreach (TailscalePeer peer in status.Peers)
                _peerStates[peer.Name] = peer.Online;
        TailscaleStatus = status;
        NotifyTailscale();
    }
    public void ResetTailscale() { TailscaleStatus = null; TailscaleConfiguration = TailscaleConfigurationSnapshot.Unknown; _peerStates.Clear(); TailscaleHistory.Clear(); NotifyTailscale(); NotifyTailscaleConfiguration(); }
    public void ApplyTailscaleConfiguration(TailscaleConfigurationSnapshot configuration)
    { TailscaleConfiguration = configuration; NotifyTailscaleConfiguration(); }
    public string BuildTailscaleSummary() { StringBuilder text = new("RouterPilot Tailscale Summary\n"); text.AppendLine($"Status: {TailscaleStateDisplay}"); text.AppendLine($"Version: {TailscaleStatus?.Version ?? "—"}"); text.AppendLine($"IPv4 available: {(string.IsNullOrWhiteSpace(TailscaleStatus?.IPv4) ? "No" : "Yes")}"); text.AppendLine($"IPv6 available: {(string.IsNullOrWhiteSpace(TailscaleStatus?.IPv6) ? "No" : "Yes")}"); text.AppendLine($"Peers: {TailscalePeerSummaryDisplay}"); text.AppendLine("Peer identities and addresses omitted."); return text.ToString(); }
    private void AddTailscaleHistory(string message)
    {
        TailscaleHistory.Insert(0, $"{DateTime.Now:g}  {message}");
        while (TailscaleHistory.Count > 100) TailscaleHistory.RemoveAt(TailscaleHistory.Count - 1);
    }

    private void NotifyTailscale() { OnPropertyChanged(nameof(TailscaleStateDisplay)); OnPropertyChanged(nameof(TailscaleAddressDisplay)); OnPropertyChanged(nameof(TailscaleIPv4Display)); OnPropertyChanged(nameof(TailscaleIPv6Display)); OnPropertyChanged(nameof(TailscalePeerCountDisplay)); OnPropertyChanged(nameof(TailscaleOnlinePeerCountDisplay)); OnPropertyChanged(nameof(TailscalePeerSummaryDisplay)); OnPropertyChanged(nameof(TailscaleAttention)); OnPropertyChanged(nameof(TailscaleHistoryText)); }
    private void NotifyTailscaleConfiguration() { OnPropertyChanged(nameof(TailscaleEnabled)); OnPropertyChanged(nameof(TailscaleEnabledCanEdit)); OnPropertyChanged(nameof(TailscaleEnabledDisplay)); OnPropertyChanged(nameof(TailscaleLanEnabled)); OnPropertyChanged(nameof(TailscaleWanEnabled)); OnPropertyChanged(nameof(TailscaleLanCanEdit)); OnPropertyChanged(nameof(TailscaleWanCanEdit)); OnPropertyChanged(nameof(TailscaleLanDisplay)); OnPropertyChanged(nameof(TailscaleWanDisplay)); }
    partial void OnTailscaleSettingsApplyingChanged(bool value) => NotifyTailscaleConfiguration();
    [ObservableProperty] private int vpnOperationTunnelId;
    private int? _connectionAttemptTunnelId;
    private int? _connectionAttemptGroupId;
    private string _connectionAttemptLocation = string.Empty;
    private bool _connectionAttemptObservedEnabled;
    private int? _failedConnectionTunnelId;
    private int? _failedConnectionGroupId;
    private string _failedConnectionLocation = string.Empty;
    private bool _failedWireGuardHandshake;
    public bool HasVpnTunnels => VpnTunnels.Count > 0;
    public int ConnectedTunnelCount => VpnTunnels.Count(tunnel => tunnel.LiveStatus?.IsConnected == true);
    public int TransitioningTunnelCount => VpnTunnels.Count(tunnel => tunnel.ConnectionState is "Connecting" or "Disconnecting" or "Transitioning");
    public int DisconnectedTunnelCount => Math.Max(0, VpnTunnels.Count - ConnectedTunnelCount - TransitioningTunnelCount);
    public int ConfiguredAssignmentCount => VpnTunnels.Sum(tunnel => tunnel.RoutingDeviceIdentities.Count);
    public string VpnInventoryAvailabilityDisplay => !VpnInventoryLoadCompleted || VpnIsLoading ? "Refreshing inventory" :
        !VpnSupported ? "VPN inventory unavailable" : $"Inventory available · {VpnInventoryFreshnessDisplay}";
    public string VpnDeviceEditorResultCountDisplay => $"{VisibleVpnDeviceCount} of {VpnDeviceEditorItems.Count} devices shown";
    public bool HasPiaProviderManagement => PiaProviderTunnelId > 0 && PiaProviderGroupId > 0;
    public bool SupportsPiaServerManagement => HasPiaProviderManagement;
    public bool ShowPiaServerManagementNote => !SupportsPiaServerManagement;
    public bool CanManagePiaProviderServers => HasPiaProviderManagement && !PiaProviderOperationRunning && !VpnIsLoading &&
        VpnTunnels.SingleOrDefault(tunnel => tunnel.TunnelId == PiaProviderTunnelId) is { Enabled: false, TransitionIntent: VpnTransitionIntent.None, Protocol: var protocol } &&
        VpnOperationTunnelId != PiaProviderTunnelId && string.Equals(protocol, "WireGuard", StringComparison.OrdinalIgnoreCase);
    public bool CanSelectPiaProviderServer => CanManagePiaProviderServers && PiaProviderServerCatalogueReady;
    public bool CanRefreshExistingRouterServers => SupportsPiaServerManagement && !VpnIsLoading && !PiaProviderOperationRunning && VpnOperationTunnelId == 0;
    public bool CanSelectExistingPiaConfig => CanManagePiaProviderServers && ExistingPiaConfigCandidates.Count > 0;
    public bool CanApplyExistingPiaConfig => CanManagePiaProviderServers &&
        SelectedExistingPiaConfigCandidate is not null && ExistingPiaConfigCandidates.Contains(SelectedExistingPiaConfigCandidate) &&
        SelectedExistingPiaConfigCandidate.ExistingConfigId != PiaCurrentServerConfigId;
    public bool CanApplyProviderServer => CanManagePiaProviderServers && PiaProviderServerCatalogueReady &&
        SelectedPiaProviderServer is not null && PiaProviderServers.Contains(SelectedPiaProviderServer);
    public bool CanApplyPiaProviderServer => CanApplyExistingPiaConfig || CanApplyProviderServer;
    public bool CanApplyAndConnectPiaProviderServer => CanApplyProviderServer;
    public bool PiaServerSelectionRequired => PiaConfigResolutionState == VpnServerConfigResolutionState.SelectionRequired;
    // This count deliberately derives from the same collection as the existing-router
    // selector. A summary must never report choices that the selector cannot show.
    public int PiaServerCandidateCount => ExistingPiaConfigCandidates.Count;
    public string PiaServerSelectionSummary => PiaServerSelectionRequired
        ? $"{PiaServerCandidateCount} server configuration{(PiaServerCandidateCount == 1 ? string.Empty : "s")} available"
        : string.Empty;
    public bool HasPiaCurrentServerDisplay => !string.IsNullOrWhiteSpace(PiaCurrentServerDisplay);
    public bool HasExistingPiaConfigCandidates => ExistingPiaConfigCandidates.Count > 0;
    public bool ShowExistingServerCard => SupportsPiaServerManagement && HasExistingPiaConfigCandidates;
    public bool ShowProviderServerCatalogueSelector => PiaProviderServerCatalogueReady;
    public bool HasVpnProfiles => VpnProfiles.Count > 0;
    public bool ShowNoVpnProfiles => VpnInventoryLoadCompleted && VpnProfileInventoryState == VpnProfileInventoryState.Available && !HasVpnProfiles;
    public bool ShowVpnProfilesUnavailable => VpnInventoryLoadCompleted && VpnProfileInventoryState == VpnProfileInventoryState.Unavailable;
    public bool IsVpnInventoryLoading => !VpnInventoryLoadCompleted || VpnIsLoading;
    public bool ShowNoVpnTunnels => VpnInventoryLoadCompleted && VpnSupported && !HasVpnTunnels;
    public bool IsTunnelBusy(VpnTunnelInfo tunnel) => VpnOperationTunnelId == tunnel.TunnelId;
    public void Replace(IReadOnlyList<VpnTunnelInfo> tunnels, IReadOnlyList<VpnClientProfileInfo> profiles, VpnProfileInventoryState profileInventoryState = VpnProfileInventoryState.Unknown)
    {
        VpnTunnels.Clear(); foreach (VpnTunnelInfo tunnel in tunnels) VpnTunnels.Add(tunnel);
        VpnProfiles.Clear(); foreach (VpnClientProfileInfo profile in profiles) VpnProfiles.Add(profile);
        VpnProfileInventoryState = profileInventoryState;
        OnPropertyChanged(nameof(HasVpnTunnels)); OnPropertyChanged(nameof(HasVpnProfiles));
        OnPropertyChanged(nameof(ShowNoVpnTunnels)); OnPropertyChanged(nameof(ShowNoVpnProfiles)); OnPropertyChanged(nameof(ShowVpnProfilesUnavailable));
        OnPropertyChanged(nameof(CanManagePiaProviderServers));
    }

    public void SetPiaProviderManagement(VpnProviderGroupInfo? group, IReadOnlyList<VpnTunnelInfo> tunnels, VpnPiaTunnelConfigSelection? selection = null)
    {
        VpnTunnelInfo? tunnel = group is null ? null : tunnels.SingleOrDefault(item => string.Equals(item.Protocol, "WireGuard", StringComparison.OrdinalIgnoreCase) && item.ProfileGroupIds.Contains(group.GroupId));
        // Provider identity comes from the independently authoritative PIA
        // group read. During provider generation GL.iNet may clear `via`
        // before the transaction assigns the newly generated config. The
        // same inventory snapshot's validated selection supplies the tunnel
        // association in that narrow state; an empty via alone never does.
        if (tunnel is null && group is not null && selection is { TunnelId: > 0 } && selection.GroupId == group.GroupId && selection.Candidates.Count > 0)
            tunnel = tunnels.SingleOrDefault(item => item.TunnelId == selection.TunnelId && !item.Enabled);
        int newTunnelId = tunnel?.TunnelId ?? 0;
        int newGroupId = tunnel is null || group is null ? 0 : group.GroupId;
        if (PiaProviderTunnelId != newTunnelId || PiaProviderGroupId != newGroupId || tunnel is null || tunnel.Enabled)
        {
            InvalidatePiaProviderServerCatalogue();
            PiaProviderStatus = tunnel?.Enabled == true ? "Disconnect the PIA WireGuard tunnel to manage provider servers." : string.Empty;
        }
        PiaProviderTunnelId = newTunnelId; PiaProviderGroupId = newGroupId;
        if (tunnel?.Enabled == true)
            PiaProviderStatus = "Disconnect the PIA WireGuard tunnel to manage provider servers.";
        OnPropertyChanged(nameof(HasPiaProviderManagement)); OnPropertyChanged(nameof(SupportsPiaServerManagement)); OnPropertyChanged(nameof(ShowPiaServerManagementNote)); NotifyPiaProviderServerAvailability();
    }

    public void SetPiaConfigResolution(VpnPiaTunnelConfigSelection? selection)
    {
        PiaConfigResolutionState = selection?.State ?? VpnServerConfigResolutionState.Unavailable;
        PiaCurrentServerDisplay = selection?.CurrentServer?.LocationDisplay ?? string.Empty;
        PiaCurrentServerConfigId = selection?.CurrentServer?.ExistingConfigId ?? 0;
        if (selection is not null)
        {
            int? previousSelectionId = SelectedExistingPiaConfigCandidate?.ExistingConfigId;
            ExistingPiaConfigCandidates.Clear();
            IReadOnlyList<VpnProviderServerInfo> candidates = selection.Candidates;
            Dictionary<string, int> locationTotals = candidates
                .GroupBy(candidate => candidate.LocationDisplay, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
            Dictionary<string, int> locationOrdinals = new(StringComparer.Ordinal);
            foreach (VpnProviderServerInfo candidate in candidates)
            {
                string location = candidate.LocationDisplay;
                int ordinal = 0;
                if (locationTotals[location] > 1)
                {
                    locationOrdinals.TryGetValue(location, out ordinal);
                    ordinal++;
                    locationOrdinals[location] = ordinal;
                }
                ExistingPiaConfigCandidates.Add(new VpnProviderServerInfo
                {
                    GroupId = candidate.GroupId,
                    CountryName = candidate.CountryName,
                    CityName = candidate.CityName,
                    Hostname = candidate.Hostname,
                    ExistingConfigId = candidate.ExistingConfigId,
                    ExistingCandidateOrdinal = ordinal
                });
            }
            SelectedExistingPiaConfigCandidate = previousSelectionId is int selectedId
                ? ExistingPiaConfigCandidates.SingleOrDefault(candidate => candidate.ExistingConfigId == selectedId)
                : null; // Never select by position or order.
            PiaProviderStatus = selection.State == VpnServerConfigResolutionState.SelectionRequired
                ? ExistingPiaConfigCandidates.Count > 0 ? $"{ExistingPiaConfigCandidates.Count} server configurations are available. Choose one before connecting." : "Choose a server before connecting."
                : string.IsNullOrWhiteSpace(PiaCurrentServerDisplay) ? PiaProviderStatus : $"Current server: {PiaCurrentServerDisplay}";
        }
        else
        {
            ExistingPiaConfigCandidates.Clear();
            SelectedExistingPiaConfigCandidate = null;
        }
        OnPropertyChanged(nameof(PiaServerCandidateCount)); OnPropertyChanged(nameof(PiaServerSelectionRequired)); OnPropertyChanged(nameof(PiaServerSelectionSummary)); OnPropertyChanged(nameof(HasPiaCurrentServerDisplay)); OnPropertyChanged(nameof(HasExistingPiaConfigCandidates)); OnPropertyChanged(nameof(ShowExistingServerCard)); OnPropertyChanged(nameof(ShowProviderServerCatalogueSelector));
        NotifyPiaProviderServerAvailability();
    }

    public void BeginPiaProviderServerCatalogueRefresh()
    {
        ClearPiaProviderServerCatalogue();
    }

    public void ReplacePiaProviderServers(IReadOnlyList<VpnProviderServerInfo> servers)
    {
        PiaProviderServers.Clear(); foreach (VpnProviderServerInfo server in servers) PiaProviderServers.Add(server);
        SelectedPiaProviderServer = null;
        PiaProviderServerCatalogueReady = servers.Count > 0;
        PiaProviderStatus = PiaProviderServerCatalogueReady ? "Choose one server and generate provider configuration." : "No usable PIA servers were returned by the router.";
        NotifyPiaProviderServerAvailability();
    }

    public void FailPiaProviderServerCatalogueRefresh(string status)
    {
        ClearPiaProviderServerCatalogue();
        PiaProviderStatus = status;
    }

    public void ApplyAuthoritativePiaProviderServer(VpnProviderServerInfo server)
    {
        VpnProviderServerInfo? existing = PiaProviderServers.SingleOrDefault(item => item.CatalogueIdentity == server.CatalogueIdentity);
        if (existing is null)
        {
            PiaProviderServers.Add(server);
            existing = server;
        }
        SelectedPiaProviderServer = existing;
    }

    public void ApplyRoutingPolicy(IReadOnlyList<VpnTunnelInfo> routingTunnels)
    {
        var byId = routingTunnels.ToDictionary(tunnel => tunnel.TunnelId);
        var updated = VpnTunnels.Select(tunnel => byId.TryGetValue(tunnel.TunnelId, out VpnTunnelInfo? routing)
            ? CopyTunnel(tunnel, tunnel.TransitionIntent, routing: routing)
            : tunnel).ToList();
        VpnTunnels.Clear();
        foreach (VpnTunnelInfo tunnel in updated) VpnTunnels.Add(tunnel);
    }

    public void MarkVpnProfileInventoryUnavailable() => VpnProfileInventoryState = VpnProfileInventoryState.Unavailable;

    partial void OnVpnIsLoadingChanged(bool value)
    {
        OnPropertyChanged(nameof(IsVpnInventoryLoading));
        NotifyVpnSummary();
        OnPropertyChanged(nameof(CanManagePiaProviderServers));
        OnPropertyChanged(nameof(CanRefreshExistingRouterServers));
        RefreshExistingServersCommand.NotifyCanExecuteChanged();
    }
    partial void OnVpnOperationTunnelIdChanged(int value) => NotifyPiaProviderServerAvailability();
    private void InvalidatePiaProviderServerCatalogue()
    {
        ClearPiaProviderServerCatalogue();
        ExistingPiaConfigCandidates.Clear();
        SelectedExistingPiaConfigCandidate = null;
        OnPropertyChanged(nameof(PiaServerCandidateCount));
        OnPropertyChanged(nameof(PiaServerSelectionSummary));
        OnPropertyChanged(nameof(HasExistingPiaConfigCandidates));
        OnPropertyChanged(nameof(ShowExistingServerCard));
        NotifyPiaProviderServerAvailability();
    }
    private void ClearPiaProviderServerCatalogue()
    {
        PiaProviderServerCatalogueReady = false;
        PiaProviderServers.Clear();
        SelectedPiaProviderServer = null;
        NotifyPiaProviderServerAvailability();
    }
    private void NotifyPiaProviderServerAvailability()
    {
        OnPropertyChanged(nameof(CanManagePiaProviderServers));
        OnPropertyChanged(nameof(CanSelectPiaProviderServer));
        OnPropertyChanged(nameof(CanSelectExistingPiaConfig));
        OnPropertyChanged(nameof(CanRefreshExistingRouterServers));
        OnPropertyChanged(nameof(CanApplyExistingPiaConfig));
        OnPropertyChanged(nameof(CanApplyProviderServer));
        OnPropertyChanged(nameof(CanApplyPiaProviderServer));
        OnPropertyChanged(nameof(CanApplyAndConnectPiaProviderServer));
        OnPropertyChanged(nameof(ShowProviderServerCatalogueSelector));
        MakePrimaryCommand.NotifyCanExecuteChanged();
        RefreshExistingServersCommand.NotifyCanExecuteChanged();
    }
    partial void OnPiaProviderOperationRunningChanged(bool value) => NotifyPiaProviderServerAvailability();
    partial void OnPiaProviderServerCatalogueReadyChanged(bool value) => NotifyPiaProviderServerAvailability();
    partial void OnSelectedPiaProviderServerChanged(VpnProviderServerInfo? value) => NotifyPiaProviderServerAvailability();
    partial void OnSelectedExistingPiaConfigCandidateChanged(VpnProviderServerInfo? value) => NotifyPiaProviderServerAvailability();
    partial void OnPiaProviderTunnelIdChanged(int value) { OnPropertyChanged(nameof(HasPiaProviderManagement)); OnPropertyChanged(nameof(SupportsPiaServerManagement)); OnPropertyChanged(nameof(ShowPiaServerManagementNote)); NotifyPiaProviderServerAvailability(); }
    partial void OnPiaProviderGroupIdChanged(int value) { OnPropertyChanged(nameof(HasPiaProviderManagement)); OnPropertyChanged(nameof(SupportsPiaServerManagement)); OnPropertyChanged(nameof(ShowPiaServerManagementNote)); NotifyPiaProviderServerAvailability(); }
    partial void OnVpnInventoryLoadCompletedChanged(bool value)
    {
        OnPropertyChanged(nameof(IsVpnInventoryLoading));
        OnPropertyChanged(nameof(ShowNoVpnTunnels));
        OnPropertyChanged(nameof(ShowNoVpnProfiles));
        OnPropertyChanged(nameof(ShowVpnProfilesUnavailable));
        NotifyVpnSummary();
    }
    partial void OnVpnSupportedChanged(bool value) { OnPropertyChanged(nameof(ShowNoVpnTunnels)); NotifyVpnSummary(); }
    partial void OnVpnProfileInventoryStateChanged(VpnProfileInventoryState value)
    {
        OnPropertyChanged(nameof(ShowNoVpnProfiles));
        OnPropertyChanged(nameof(ShowVpnProfilesUnavailable));
    }

    public void BeginConnectionAttempt(VpnTunnelInfo tunnel)
    {
        // This is a new attempt for this tunnel.  A previous attempt's
        // transient runtime failure must not be carried into its UI state.
        ClearFailedAttempt(tunnel.TunnelId);
        ClearFailurePresentation(tunnel.TunnelId);
        _connectionAttemptTunnelId = tunnel.TunnelId;
        _connectionAttemptGroupId = tunnel.SelectedProfileGroupId;
        _connectionAttemptLocation = tunnel.ConfiguredLocation;
        _connectionAttemptObservedEnabled = false;
    }

    public void CancelConnectionAttempt(int tunnelId)
    {
        if (_connectionAttemptTunnelId == tunnelId) ClearConnectionAttempt();
    }

    public void MarkExplicitDisconnect(int tunnelId)
    {
        if (_connectionAttemptTunnelId == tunnelId) ClearConnectionAttempt();
        ClearFailedAttempt(tunnelId);
    }

    public void MarkWireGuardHandshakeFailure(int tunnelId)
    {
        VpnTunnelInfo? tunnel = VpnTunnels.SingleOrDefault(item => item.TunnelId == tunnelId);
        if (tunnel?.LiveStatus is not { Enabled: true, Status: 2 } status ||
            !string.Equals(tunnel.Protocol, "WireGuard", StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(status.Protocol, "WireGuard", StringComparison.OrdinalIgnoreCase)) return;

        _failedConnectionTunnelId = tunnelId;
        _failedConnectionGroupId = tunnel.SelectedProfileGroupId;
        _failedConnectionLocation = tunnel.ConfiguredLocation;
        _failedWireGuardHandshake = true;
        ClearConnectionAttempt();
        var updated = VpnTunnels.Select(item => item.TunnelId == tunnelId
            ? CopyTunnel(item, item.TransitionIntent, hasConnectionAttemptFailure: true, hasWireGuardHandshakeFailure: true)
            : item).ToList();
        VpnTunnels.Clear();
        foreach (VpnTunnelInfo item in updated) VpnTunnels.Add(item);
    }

    public void ApplyLiveStatuses(IReadOnlyList<VpnLiveStatusInfo> statuses, bool vpnInventoryAuthoritative, bool fromLiveStatusEvent = false)
    {
        var statusMap = statuses.ToDictionary(status => status.TunnelId);
        bool inventoryRefreshSupersedesRuntime = vpnInventoryAuthoritative && !fromLiveStatusEvent;
        var profilesWithActivity = VpnProfiles.Select(profile =>
        {
            List<VpnTunnelInfo> profileTunnels = VpnTunnels.Where(tunnel => tunnel.ProfileGroupIds.Contains(profile.GroupId)).ToList();
            VpnProfileActivityState activity = profileTunnels.Count == 0
                ? VpnProfileActivityState.Inactive
                : profileTunnels.Any(tunnel => (!inventoryRefreshSupersedesRuntime || tunnel.Enabled) && statusMap.TryGetValue(tunnel.TunnelId, out VpnLiveStatusInfo? status) && status.IsConnected)
                    ? VpnProfileActivityState.Active
                    : profileTunnels.All(tunnel => (inventoryRefreshSupersedesRuntime && !tunnel.Enabled) || statusMap.ContainsKey(tunnel.TunnelId))
                        ? VpnProfileActivityState.Inactive
                        : VpnProfileActivityState.Unknown;
            return new VpnClientProfileInfo { GroupId=profile.GroupId, Name=profile.Name, Protocol=profile.Protocol, IsUsedByTunnel=profile.IsUsedByTunnel, TunnelIds=profile.TunnelIds, UsedByDisplay=profile.UsedByDisplay, ServerConfigCount=profile.ServerConfigCount, CurrentPeerId=profile.CurrentPeerId, CurrentLocation=profile.CurrentLocation, ActivityState=activity };
        }).ToList();
        VpnProfiles.Clear(); foreach (VpnClientProfileInfo profile in profilesWithActivity) VpnProfiles.Add(profile);
        var profilesByGroup = VpnProfiles.ToDictionary(profile => profile.GroupId);
        int matched = VpnTunnels.Count(tunnel => statusMap.ContainsKey(tunnel.TunnelId));
        VpnLiveStatusDiagnostics.Record($"VPN tunnel_id matched: {(matched > 0 ? "YES" : "NO")}; matching tunnel(s): {matched}");
        if (statuses.Any(status => status.Status == 1))
            VpnLiveStatusDiagnostics.Record("VPN status=1 mapped to Connected: YES");
        var updated = VpnTunnels.Select(tunnel =>
        {
            VpnLiveStatusInfo? selectedStatus = statusMap.TryGetValue(tunnel.TunnelId, out VpnLiveStatusInfo? status) ? status : null;
            // get_tunnel is authoritative for configuration. In particular,
            // the router may leave the socket's previous enabled=true/status=2
            // transition visible briefly after a successful disconnect.
            // Preserve that status only for safe association resolution; do
            // not let it drive presentation, device state, or failure state.
            // A live-status event can arrive between a Connect mutation and
            // the next inventory read, while the locally held tunnel snapshot
            // is still disabled. Only a completed authoritative inventory
            // refresh is allowed to supersede that live transition.
            bool authoritativelyDisconnected = inventoryRefreshSupersedesRuntime && !tunnel.Enabled;
            VpnLiveStatusInfo? presentationStatus = authoritativelyDisconnected ? null : selectedStatus;
            // Current tunnel configuration is authoritative when it identifies
            // one profile group. Live status is only a fallback for a proven
            // unlinked tunnel, where it is the remaining safe correlation.
            int? selectedGroupId = tunnel.ProfileGroupIds.Count == 1 && profilesByGroup.ContainsKey(tunnel.ProfileGroupIds[0])
                ? tunnel.ProfileGroupIds[0]
                : selectedStatus?.GroupId;
            VpnClientProfileInfo? configuredProfile = null;
            bool selectedGroupExists = selectedGroupId is int groupId && profilesByGroup.TryGetValue(groupId, out configuredProfile);
            VpnConfigurationHealth configurationHealth = !vpnInventoryAuthoritative || !selectedGroupExists
                ? VpnConfigurationHealth.Unknown
                : tunnel.ProfileGroupIds.Contains(selectedGroupId!.Value)
                    ? VpnConfigurationHealth.Healthy
                    : VpnConfigurationHealth.Unlinked;
            bool hasConnectionFailure = UpdateConnectionAttemptState(tunnel.TunnelId, selectedGroupId, configuredProfile?.CurrentLocation ?? string.Empty, configurationHealth, presentationStatus, fromLiveStatusEvent, authoritativelyDisconnected);
            return new VpnTunnelInfo
            {
                Id=tunnel.Id, TunnelId=tunnel.TunnelId, Name=tunnel.Name, Enabled=tunnel.Enabled, KillSwitch=tunnel.KillSwitch,
                Protocol=tunnel.Protocol, InterfaceName=tunnel.InterfaceName, ProfileGroupIds=tunnel.ProfileGroupIds,
                SelectedProfileGroupId=selectedGroupId, SelectedProfileGroupExists=selectedGroupExists, ConfigurationHealth=configurationHealth,
                ActiveProfileName=tunnel.ActiveProfileName, LinkedProfilesDisplay=tunnel.LinkedProfilesDisplay, FromType=tunnel.FromType,
                ConfiguredProfileName=configuredProfile?.Name ?? string.Empty, ConfiguredLocation=configuredProfile?.CurrentLocation ?? string.Empty,
                ToType=tunnel.ToType, Masquerade=tunnel.Masquerade, LocalAccess=tunnel.LocalAccess, ServicePolicy=tunnel.ServicePolicy,
                ServerConfigCount=tunnel.ServerConfigCount, ServerConfigResolutionState=tunnel.ServerConfigResolutionState, ServerCandidateCount=tunnel.ServerCandidateCount,
                RoutingPolicyState=tunnel.RoutingPolicyState, InternetRoutingScope=tunnel.InternetRoutingScope,
                RoutingDeviceIdentities=tunnel.RoutingDeviceIdentities,
                RoutingDevices=RefreshRoutingDeviceStatuses(tunnel.RoutingDevices, presentationStatus?.IsConnected == true),
                HasConnectionAttemptFailure=hasConnectionFailure,
                HasWireGuardHandshakeFailure=hasConnectionFailure && _failedWireGuardHandshake,
                TransitionIntent=_operationIntent?.GetIntent(tunnel.TunnelId) ?? VpnTransitionIntent.None,
                LiveStatus=presentationStatus
            };
        }).ToList();
        VpnTunnels.Clear(); foreach (VpnTunnelInfo tunnel in updated) VpnTunnels.Add(tunnel);
        VpnLiveStatusDiagnostics.Record("VpnTunnel live properties updated: YES");
        NotifyPiaProviderServerAvailability();
    }

    public void ApplyTransitionIntent()
    {
        if (_operationIntent is null) return;
        var updated = VpnTunnels.Select(tunnel => CopyTunnel(tunnel, _operationIntent.GetIntent(tunnel.TunnelId))).ToList();
        VpnTunnels.Clear();
        foreach (VpnTunnelInfo tunnel in updated) VpnTunnels.Add(tunnel);
        NotifyPiaProviderServerAvailability();
    }

    private static VpnTunnelInfo CopyTunnel(VpnTunnelInfo tunnel, VpnTransitionIntent intent, bool? hasConnectionAttemptFailure = null, bool? hasWireGuardHandshakeFailure = null, VpnTunnelInfo? routing = null) => new()
    {
        Id=tunnel.Id, TunnelId=tunnel.TunnelId, Name=tunnel.Name, Enabled=tunnel.Enabled, KillSwitch=tunnel.KillSwitch,
        Protocol=tunnel.Protocol, InterfaceName=tunnel.InterfaceName, ProfileGroupIds=tunnel.ProfileGroupIds,
        SelectedProfileGroupId=tunnel.SelectedProfileGroupId, SelectedProfileGroupExists=tunnel.SelectedProfileGroupExists,
        ActiveProfileName=tunnel.ActiveProfileName, LinkedProfilesDisplay=tunnel.LinkedProfilesDisplay,
        ConfiguredProfileName=tunnel.ConfiguredProfileName, ConfiguredLocation=tunnel.ConfiguredLocation,
        FromType=tunnel.FromType, ToType=tunnel.ToType, Masquerade=tunnel.Masquerade, LocalAccess=tunnel.LocalAccess,
        ServicePolicy=tunnel.ServicePolicy, ServerConfigCount=tunnel.ServerConfigCount, ServerConfigResolutionState=tunnel.ServerConfigResolutionState, ServerCandidateCount=tunnel.ServerCandidateCount, LiveStatus=tunnel.LiveStatus,
        RoutingPolicyState=routing?.RoutingPolicyState ?? tunnel.RoutingPolicyState, InternetRoutingScope=routing?.InternetRoutingScope ?? tunnel.InternetRoutingScope,
        RoutingDeviceIdentities=routing?.RoutingDeviceIdentities ?? tunnel.RoutingDeviceIdentities,
        RoutingDevices=RefreshRoutingDeviceStatuses(routing?.RoutingDevices ?? tunnel.RoutingDevices, tunnel.LiveStatus?.IsConnected == true),
        ConfigurationHealth=tunnel.ConfigurationHealth, HasConnectionAttemptFailure=hasConnectionAttemptFailure ?? tunnel.HasConnectionAttemptFailure,
        HasWireGuardHandshakeFailure=hasWireGuardHandshakeFailure ?? tunnel.HasWireGuardHandshakeFailure,
        TransitionIntent=intent
    };

    private static IReadOnlyList<VpnRoutingDeviceAssignment> RefreshRoutingDeviceStatuses(
        IReadOnlyList<VpnRoutingDeviceAssignment> devices, bool tunnelConnected) =>
        devices.Select(device => VpnRoutingDeviceAssignment.WithTunnelConnection(device, tunnelConnected)).ToList();

    private bool UpdateConnectionAttemptState(int tunnelId, int? groupId, string location, VpnConfigurationHealth configurationHealth, VpnLiveStatusInfo? status, bool fromLiveStatusEvent, bool authoritativelyDisconnected)
    {
        // A current get_tunnel disabled state supersedes both a pending
        // connection intent and historical stuck-handshake presentation.
        if (authoritativelyDisconnected)
        {
            if (_connectionAttemptTunnelId == tunnelId) ClearConnectionAttempt();
            ClearFailedAttempt(tunnelId);
            return false;
        }

        if (configurationHealth == VpnConfigurationHealth.Unlinked)
        {
            if (_connectionAttemptTunnelId == tunnelId) ClearConnectionAttempt();
            ClearFailedAttempt(tunnelId);
            return false;
        }

        if (_connectionAttemptTunnelId == tunnelId && (_connectionAttemptGroupId != groupId || !string.Equals(_connectionAttemptLocation, location, StringComparison.Ordinal)))
            ClearConnectionAttempt();

        if (_failedConnectionTunnelId == tunnelId && (_failedConnectionGroupId != groupId || !string.Equals(_failedConnectionLocation, location, StringComparison.Ordinal)))
            ClearFailedAttempt(tunnelId);

        if (status?.IsConnected == true)
        {
            if (_connectionAttemptTunnelId == tunnelId) ClearConnectionAttempt();
            ClearFailedAttempt(tunnelId);
            return false;
        }

        // Keep a confirmed stuck-handshake failure visible only while the
        // router continues to report this exact transitioning condition.
        if (_failedConnectionTunnelId == tunnelId && _failedWireGuardHandshake)
        {
            if (status is { Enabled: true, Status: 2 })
                return true;
            ClearFailedAttempt(tunnelId);
            return false;
        }

        // The failure marker below is deliberately transient: it records a
        // live enabled-to-disabled transition for one connection attempt.
        // A later authoritative refresh that reports a normal current state
        // supersedes that observation.  The status contract has no current
        // router-error field, so retaining the old marker here would present
        // history as a current router error.
        if (!fromLiveStatusEvent && status is not null)
        {
            if (_connectionAttemptTunnelId == tunnelId) ClearConnectionAttempt();
            ClearFailedAttempt(tunnelId);
            return false;
        }

        if (fromLiveStatusEvent && _connectionAttemptTunnelId == tunnelId)
        {
            if (status?.Enabled == true)
            {
                _connectionAttemptObservedEnabled = true;
            }
            else if (configurationHealth == VpnConfigurationHealth.Healthy && _connectionAttemptObservedEnabled && status is not null)
            {
                _failedConnectionTunnelId = tunnelId;
                _failedConnectionGroupId = groupId;
                _failedConnectionLocation = location;
                ClearConnectionAttempt();
            }
        }

        return _failedConnectionTunnelId == tunnelId;
    }

    private void ClearConnectionAttempt()
    {
        _connectionAttemptTunnelId = null;
        _connectionAttemptGroupId = null;
        _connectionAttemptLocation = string.Empty;
        _connectionAttemptObservedEnabled = false;
    }

    private void ClearFailedAttempt(int tunnelId)
    {
        if (_failedConnectionTunnelId != tunnelId) return;
        _failedConnectionTunnelId = null;
        _failedConnectionGroupId = null;
        _failedConnectionLocation = string.Empty;
        _failedWireGuardHandshake = false;
    }

    private void ClearFailurePresentation(int tunnelId)
    {
        if (!VpnTunnels.Any(tunnel => tunnel.TunnelId == tunnelId && tunnel.HasConnectionAttemptFailure)) return;
        var updated = VpnTunnels.Select(tunnel => tunnel.TunnelId == tunnelId
            ? CopyTunnel(tunnel, tunnel.TransitionIntent, hasConnectionAttemptFailure: false)
            : tunnel).ToList();
        VpnTunnels.Clear();
        foreach (VpnTunnelInfo tunnel in updated) VpnTunnels.Add(tunnel);
    }
}
