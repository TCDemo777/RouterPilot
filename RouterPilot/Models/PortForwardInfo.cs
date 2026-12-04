using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Collections.ObjectModel;

namespace RouterPilot.Models;

public sealed class PortForwardRuleInfo : INotifyPropertyChanged
{
    private bool enabled;
    private bool isMutationPending;
    private bool enabledStateKnown = true;
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string Protocol { get; init; } = string.Empty;
    public string SourceZone { get; init; } = string.Empty;
    public string ExternalPort { get; init; } = string.Empty;
    public string DestinationZone { get; init; } = string.Empty;
    public string DestinationIp { get; init; } = string.Empty;
    public string InternalPort { get; init; } = string.Empty;
    /// <summary>The latest enabled state reported by authoritative discovery.</summary>
    public bool Enabled
    {
        get => enabled;
        set
        {
            if (enabled == value) return;
            enabled = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(EnabledDisplay));
            OnPropertyChanged(nameof(ConfiguredStateDisplay));
            OnPropertyChanged(nameof(ToggleToolTip));
        }
    }
    /// <summary>Whether discovery authoritatively supplied an enabled state for this rule.</summary>
    public bool EnabledStateKnown
    {
        get => enabledStateKnown;
        set
        {
            if (enabledStateKnown == value) return;
            enabledStateKnown = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(EnabledDisplay));
            OnPropertyChanged(nameof(ConfiguredStateDisplay));
            OnPropertyChanged(nameof(ToggleToolTip));
        }
    }
    /// <summary>Per-rule presentation state while that rule's verified mutation is in flight.</summary>
    public bool IsMutationPending
    {
        get => isMutationPending;
        set
        {
            if (isMutationPending == value) return;
            isMutationPending = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ToggleToolTip));
        }
    }
    public string SourceAddress { get; set; } = string.Empty;
    public string AddressFamily { get; set; } = string.Empty;
    public string DiscoverySource { get; set; } = "GL.iNet";
    public string? OpenWrtSectionId { get; set; }
    public bool CanManage { get; set; } = true;
    public Dictionary<string, string> AdditionalOptions { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public string DiscoverySourceDisplay => DiscoverySource;
    public bool HasAdvancedOptions => AdditionalOptions.Keys.Any(key => key is "src_ip" or "src_ip6" or "src_mac" or "dest_ip6" or "family" or "reflection" or "reflection_src" or "helper" or "limit" or "weekdays" or "monthdays" or "start_date" or "stop_date");
    public string AdvancedOptionsDisplay => string.Join(" · ", AdditionalOptions.Where(option => option.Key is "src_ip" or "src_ip6" or "src_mac" or "dest_ip6" or "family" or "reflection" or "reflection_src" or "helper" or "limit" or "weekdays" or "monthdays" or "start_date" or "stop_date").Select(option => $"{option.Key}: {option.Value}"));

    private string targetClientName = string.Empty;
    private string targetStatusTitle = string.Empty;
    private string targetStatusDetail = string.Empty;
    private string targetStatusSeverity = string.Empty;

    public string TargetClientName { get => targetClientName; private set => SetField(ref targetClientName, value); }
    public string TargetStatusTitle { get => targetStatusTitle; private set => SetField(ref targetStatusTitle, value); }
    public string TargetStatusDetail { get => targetStatusDetail; private set => SetField(ref targetStatusDetail, value); }
    public string TargetStatusSeverity { get => targetStatusSeverity; private set => SetField(ref targetStatusSeverity, value); }
    public bool HasTargetClientName => !string.IsNullOrWhiteSpace(TargetClientName);
    public bool HasTargetStatus => !string.IsNullOrWhiteSpace(TargetStatusTitle);
    public bool HasTargetStatusDetail => !string.IsNullOrWhiteSpace(TargetStatusDetail);
    public string DisplayName => string.IsNullOrWhiteSpace(Name) ? "Unnamed port forward" : Name;
    public string ProtocolDisplay => string.IsNullOrWhiteSpace(Protocol) ? "Protocol unavailable" : Protocol.ToUpperInvariant();
    public string ExternalDisplay => string.IsNullOrWhiteSpace(ExternalPort)
        ? ProtocolDisplay
        : $"{ExternalPort} {ProtocolDisplay}";
    public string DestinationDisplay => string.IsNullOrWhiteSpace(DestinationIp)
        ? "Destination unavailable"
        : string.IsNullOrWhiteSpace(InternalPort) ? DestinationIp : $"{DestinationIp}:{InternalPort}";
    public string EnabledDisplay => !EnabledStateKnown ? "Unavailable" : Enabled ? "Enabled" : "Disabled";
    public string ConfiguredStateDisplay => !EnabledStateKnown ? "Enabled state unavailable" : Enabled ? "Configured and enabled" : "Configured but disabled";
    public string ToggleToolTip => IsMutationPending ? "Updating forwarding rule…" :
        !EnabledStateKnown ? "Forwarding rule state unavailable" :
        !CanManage ? "Read-only forwarding rule" :
        Enabled ? "Disable forwarding rule" : "Enable forwarding rule";
    public string TargetDisplay => HasTargetClientName ? TargetClientName : "Destination device not identified";
    public string RoutingSummary => $"Incoming {ProtocolDisplay} {ExternalPort} → {TargetDisplay} → {DestinationIp}:{InternalPort}";

    public void SetTargetIntelligence(string clientName, string title, string detail, string severity)
    {
        TargetClientName = clientName;
        TargetStatusTitle = title;
        TargetStatusDetail = detail;
        TargetStatusSeverity = severity;
    }

    /// <summary>Applies the enabled state from a fresh router discovery without replacing the stable row identity.</summary>
    public void ApplyVerifiedEnabledState(PortForwardRuleInfo discovered)
    {
        ArgumentNullException.ThrowIfNull(discovered);
        if (!string.Equals(Id, discovered.Id, StringComparison.Ordinal))
            throw new InvalidOperationException("A forwarding state update must match the existing rule identity.");
        Enabled = discovered.Enabled;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    private void SetField(ref string field, string value, [CallerMemberName] string? propertyName = null)
    {
        if (field == value) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        if (propertyName is nameof(TargetClientName)) PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasTargetClientName)));
        if (propertyName is nameof(TargetStatusTitle)) PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasTargetStatus)));
        if (propertyName is nameof(TargetStatusDetail)) PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasTargetStatusDetail)));
    }
}

public sealed record PortForwardDiscoveryResult(
    IReadOnlyList<PortForwardRuleInfo> Rules,
    bool GlInetAvailable,
    bool OpenWrtAvailable,
    string CoverageMessage)
{
    public bool AnySourceAvailable => GlInetAvailable || OpenWrtAvailable;
    public bool IsComplete => GlInetAvailable && OpenWrtAvailable;
    public bool GlInetMutationAvailable => GlInetAvailable;
}

public static class PortForwardRuleFilter
{
    public static bool Matches(PortForwardRuleInfo rule, string? stateFilter, string? sourceFilter, string? search)
    {
        string state = stateFilter?.Trim() ?? string.Empty;
        if (state.Equals("Enabled", StringComparison.OrdinalIgnoreCase) && !rule.Enabled) return false;
        if (state.Equals("Disabled", StringComparison.OrdinalIgnoreCase) && rule.Enabled) return false;

        string source = sourceFilter?.Trim() ?? string.Empty;
        if (source.Length > 0 && !source.Equals("All sources", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(rule.DiscoverySource, source, StringComparison.OrdinalIgnoreCase)) return false;

        string query = search?.Trim() ?? string.Empty;
        return query.Length == 0 || new[]
        {
            rule.Name, rule.Protocol, rule.ExternalPort, rule.DestinationIp,
            rule.InternalPort, rule.DiscoverySource, rule.OpenWrtSectionId ?? string.Empty
        }.Any(value => value.Contains(query, StringComparison.OrdinalIgnoreCase));
    }
}

/// <summary>Refreshes discovered rules while retaining row objects when only mutable state changes.</summary>
public static class PortForwardRuleCollectionReconciler
{
    public static void Reconcile(ObservableCollection<PortForwardRuleInfo> current, IReadOnlyList<PortForwardRuleInfo> discovered)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(discovered);
        var incomingIds = discovered.Select(rule => rule.Id).ToHashSet(StringComparer.Ordinal);
        for (int index = current.Count - 1; index >= 0; index--)
            if (!incomingIds.Contains(current[index].Id)) current.RemoveAt(index);

        for (int targetIndex = 0; targetIndex < discovered.Count; targetIndex++)
        {
            PortForwardRuleInfo incoming = discovered[targetIndex];
            int existingIndex = -1;
            for (int index = targetIndex; index < current.Count; index++)
                if (string.Equals(current[index].Id, incoming.Id, StringComparison.Ordinal))
                {
                    existingIndex = index;
                    break;
                }

            if (existingIndex < 0)
            {
                current.Insert(targetIndex, incoming);
                continue;
            }

            PortForwardRuleInfo existing = current[existingIndex];
            if (!SameRuleExceptEnabled(existing, incoming))
            {
                current[existingIndex] = incoming;
                existing = incoming;
            }
            else
            {
                existing.ApplyVerifiedEnabledState(incoming);
            }

            if (existingIndex != targetIndex) current.Move(existingIndex, targetIndex);
        }

        while (current.Count > discovered.Count) current.RemoveAt(current.Count - 1);
    }

    private static bool SameRuleExceptEnabled(PortForwardRuleInfo left, PortForwardRuleInfo right) =>
        left.Id == right.Id && left.EnabledStateKnown == right.EnabledStateKnown && left.Name == right.Name && left.Protocol == right.Protocol &&
        left.SourceZone == right.SourceZone && left.ExternalPort == right.ExternalPort &&
        left.DestinationZone == right.DestinationZone && left.DestinationIp == right.DestinationIp &&
        left.InternalPort == right.InternalPort && left.SourceAddress == right.SourceAddress &&
        left.AddressFamily == right.AddressFamily && left.DiscoverySource == right.DiscoverySource &&
        left.OpenWrtSectionId == right.OpenWrtSectionId && left.CanManage == right.CanManage &&
        left.AdditionalOptions.Count == right.AdditionalOptions.Count &&
        left.AdditionalOptions.All(option => right.AdditionalOptions.TryGetValue(option.Key, out string? value) && value == option.Value);
}

public static class PortForwardRuleVerification
{
    public static bool IsUpdateVerified(bool acknowledgementSucceeded, string id,
        PortForwardRuleRequest request, IEnumerable<PortForwardRuleInfo> readBack)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(readBack);
        if (!acknowledgementSucceeded) return false;
        List<PortForwardRuleInfo> matches = readBack.Where(rule => string.Equals(rule.Id, id, StringComparison.Ordinal)).ToList();
        return matches.Count == 1 &&
            matches[0].Name == request.Name && matches[0].Protocol == request.Protocol &&
            matches[0].SourceZone == request.SourceZone && matches[0].ExternalPort == request.ExternalPort &&
            matches[0].DestinationZone == request.DestinationZone && matches[0].DestinationIp == request.DestinationIp &&
            matches[0].InternalPort == request.InternalPort && matches[0].Enabled == request.Enabled;
    }
}

public sealed class PortForwardRuleRequest
{
    public string Name { get; init; } = string.Empty;
    public string Protocol { get; init; } = "tcp";
    public string SourceZone { get; init; } = "wan";
    public string ExternalPort { get; init; } = string.Empty;
    public string DestinationZone { get; init; } = "lan";
    public string DestinationIp { get; init; } = string.Empty;
    public string InternalPort { get; init; } = string.Empty;
    public bool Enabled { get; init; } = true;
}

public sealed class PortForwardOperationResult
{
    public bool Success { get; init; }
    public string FailureCategory { get; init; } = string.Empty;
    public string Message { get; init; } = string.Empty;
    public bool RollbackAttempted { get; init; }
    public bool RollbackVerified { get; init; }
    public string? RuleId { get; init; }
}
