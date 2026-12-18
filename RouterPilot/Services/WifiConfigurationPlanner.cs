using RouterPilot.Models;

namespace RouterPilot.Services;

/// <summary>Pure draft comparison and fail-closed validation. No configuration writes exist here.</summary>
public static class WifiConfigurationPlanner
{
    public static WifiApplyPlan CreatePlan(WifiConfigurationSnapshot baseline, WifiConfigurationDraft draft)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        ArgumentNullException.ThrowIfNull(draft);
        if (!baseline.IsForContext(draft.RouterProfileId, draft.ContextVersion) || baseline.ObservedAt != draft.BaselineObservedAt)
            return new(draft.RouterProfileId, draft.ContextVersion, [], false, "The router context or baseline snapshot has changed; rediscover before planning.");

        WifiPlannedChange[] planned = draft.Changes.Select(change =>
        {
            WifiConfigurationField? field = baseline.Fields.FirstOrDefault(candidate =>
                string.Equals(candidate.Name, change.Field, StringComparison.OrdinalIgnoreCase));
            bool supported = field?.ReadSupport == WifiDiscoveryState.Supported;
            bool nonEmpty = !string.IsNullOrWhiteSpace(change.ProposedValue);
            bool valid = supported && nonEmpty;
            string reason = !supported ? "Capability is unknown or unsupported; validation is incomplete." :
                !nonEmpty ? "A non-empty value is required." :
                "Basic draft checks passed; router-specific validation and write support remain unverified.";
            return new WifiPlannedChange(change, field?.CurrentValue ?? "Unknown", valid,
                reason, field?.PotentialDisruption ?? "Potential disruption is unknown.", change.Target);
        }).ToArray();
        bool canProceed = planned.Length > 0 && planned.All(change => change.Validated) && planned.Length == draft.Changes.Count;
        return new(draft.RouterProfileId, draft.ContextVersion, planned, canProceed,
            canProceed ? "Draft is structurally valid; no write support has been established." : "Draft requires further capability validation.");
    }
}
