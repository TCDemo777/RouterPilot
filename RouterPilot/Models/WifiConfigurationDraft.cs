namespace RouterPilot.Models;

/// <summary>A local, non-persistent proposal for a future Wi-Fi editor; it is never dispatched.</summary>
public sealed record WifiDraftChange(string Field, string Target, string ProposedValue);

public sealed record WifiConfigurationDraft(
    string RouterProfileId,
    long ContextVersion,
    DateTimeOffset BaselineObservedAt,
    IReadOnlyList<WifiDraftChange> Changes);

public sealed record WifiPlannedChange(
    WifiDraftChange Change,
    string BaselineValue,
    bool Validated,
    string ValidationMessage,
    string PotentialDisruption,
    string AffectedRadio);

public sealed record WifiApplyPlan(
    string RouterProfileId,
    long ContextVersion,
    IReadOnlyList<WifiPlannedChange> Changes,
    bool IsLocallyValid,
    string Summary);
