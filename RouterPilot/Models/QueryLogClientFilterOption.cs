namespace RouterPilot.Models;

/// <summary>Display text is deliberately separate from the authoritative AdGuard endpoint.</summary>
public sealed record QueryLogClientFilterOption(string Identity, string DisplayName);
