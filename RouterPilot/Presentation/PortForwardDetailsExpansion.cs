using System;
using System.Collections.Generic;

namespace RouterPilot.Presentation;

/// <summary>Tracks the one forwarding rule whose details the user explicitly opened.</summary>
public sealed class PortForwardDetailsExpansion
{
    public string? ExpandedRuleId { get; private set; }

    public bool IsExpanded(string? ruleId) =>
        !string.IsNullOrWhiteSpace(ruleId) &&
        string.Equals(ExpandedRuleId, ruleId, StringComparison.Ordinal);

    public void ToggleFromAction(string ruleId)
    {
        if (string.IsNullOrWhiteSpace(ruleId)) return;
        ExpandedRuleId = IsExpanded(ruleId) ? null : ruleId;
    }

    public void Close() => ExpandedRuleId = null;

    public void Reconcile(IEnumerable<string> availableRuleIds)
    {
        if (ExpandedRuleId is not null && !new HashSet<string>(availableRuleIds, StringComparer.Ordinal).Contains(ExpandedRuleId))
            Close();
    }
}
