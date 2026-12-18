using System.Security.Cryptography;
using System.Text;
using RouterPilot.Models;

namespace RouterPilot.Services;

/// <summary>
/// Original C# planning code informed by Routewell's staged Wi-Fi apply workflow.
/// It validates a local draft and builds an exact single-network RPC payload; it never dispatches it.
/// </summary>
public static class WifiNetworkEditPlanner
{
    public static WifiNetworkEditValidation Validate(WifiConfigurationSnapshot baseline, WifiNetworkEditDraft draft)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        ArgumentNullException.ThrowIfNull(draft);
        var errors = new List<string>();
        if (!baseline.IsForContext(draft.RouterProfileId, draft.ContextVersion) || baseline.ObservedAt != draft.BaselineObservedAt)
            errors.Add("The router context or baseline changed. Re-read the configuration before editing.");
        WifiConfiguredInterface? network = baseline.Interfaces.FirstOrDefault(item => item.Name == draft.InterfaceName);
        if (network is null) errors.Add("This network is not present in the current configuration snapshot.");
        if (string.IsNullOrWhiteSpace(network?.Ssid) || network.Ssid == "Unknown") errors.Add("The current network name is unavailable.");
        if (string.IsNullOrWhiteSpace(network?.Security) || network.Security == "Unknown") errors.Add("The current security mode is unavailable.");
        if (string.IsNullOrWhiteSpace(network?.Hidden) || network.Hidden == "Unknown") errors.Add("The current hidden-network state is unavailable.");
        if (string.IsNullOrWhiteSpace(network?.Enabled) || network.Enabled == "Unknown") errors.Add("The current network enablement is unavailable.");
        if (string.IsNullOrWhiteSpace(network?.RadioBand) || network.RadioBand == "Unknown") errors.Add("The network's radio band is unavailable.");
        string ssid = draft.ProposedSsid ?? network?.Ssid ?? string.Empty;
        if (draft.ProposedSsid is not null && (Encoding.UTF8.GetByteCount(ssid) is < 1 or > 32)) errors.Add("Network names must be between 1 and 32 UTF-8 bytes.");
        string security = draft.ProposedSecurity ?? network?.Security ?? string.Empty;
        WifiConfiguredRadio? radio = baseline.Radios.FirstOrDefault(item => item.Band == network?.RadioBand);
        if (draft.ProposedSecurity is not null && (radio is null || !radio.SupportedSecurityModes.Contains(security, StringComparer.OrdinalIgnoreCase)))
            errors.Add("The selected security mode was not advertised by this radio.");
        bool open = security.Equals("none", StringComparison.OrdinalIgnoreCase);
        if (open && !string.IsNullOrEmpty(draft.ProposedPassword)) errors.Add("An open security mode cannot use a Wi-Fi password.");
        if (!open && !string.IsNullOrEmpty(draft.ProposedPassword) && !ValidPassword(draft.ProposedPassword))
            errors.Add("Secured Wi-Fi passwords must be 8–63 characters or 64 hexadecimal digits.");
        if (!open && string.IsNullOrEmpty(draft.ProposedPassword) && network is { HasPassword: false })
            errors.Add("The saved password is not available. Enter a new password before selecting secured Wi-Fi.");
        if (draft.ProposedHidden.HasValue && network?.Hidden == "Unknown") errors.Add("Current hidden-network state is unavailable.");
        bool hasChanges = network is not null && (
            (draft.ProposedSsid is not null && draft.ProposedSsid != network.Ssid) ||
            (draft.ProposedSecurity is not null && draft.ProposedSecurity != network.Security) ||
            (draft.ProposedHidden.HasValue && (draft.ProposedHidden.Value ? "Enabled" : "Disabled") != network.Hidden) ||
            (draft.ProposedEnabled.HasValue && (draft.ProposedEnabled.Value ? "Enabled" : "Disabled") != network.Enabled) ||
            !string.IsNullOrEmpty(draft.ProposedPassword));
        if (!draft.HasAnyChange) errors.Add("No changes have been staged.");
        bool valid = errors.Count == 0;
        bool canApply = valid && hasChanges && baseline.CanEditNetworks;
        string review = BuildReview(network, draft);
        if (!baseline.CanEditNetworks) review += " · Router write support is unverified; changes cannot be applied.";
        return new(valid, hasChanges, canApply, errors, review);
    }

    public static WifiSetConfigPayload? BuildPayload(
        WifiConfigurationSnapshot baseline, WifiNetworkEditDraft draft,
        string currentRouterPassword, bool? currentRandomBssid, bool? currentInitialized)
    {
        WifiNetworkEditValidation validation = Validate(baseline, draft);
        if (!validation.IsValid || !validation.HasChanges || !baseline.CanEditNetworks ||
            !currentRandomBssid.HasValue || !currentInitialized.HasValue) return null;
        WifiConfiguredInterface network = baseline.Interfaces.Single(item => item.Name == draft.InterfaceName);
        string security = draft.ProposedSecurity ?? network.Security;
        bool open = security.Equals("none", StringComparison.OrdinalIgnoreCase);
        string key = open ? string.Empty : !string.IsNullOrEmpty(draft.ProposedPassword) ? draft.ProposedPassword : currentRouterPassword;
        if (!open && string.IsNullOrEmpty(key)) return null;
        return new WifiSetConfigPayload
        {
            InterfaceName = draft.InterfaceName, Ssid = draft.ProposedSsid ?? network.Ssid,
            Encryption = security, Key = key,
            Hidden = draft.ProposedHidden ?? network.Hidden == "Enabled",
            RandomBssid = currentRandomBssid.Value, Initialized = currentInitialized.Value,
            Enabled = draft.ProposedEnabled ?? network.Enabled == "Enabled"
        };
    }

    public static bool MatchesBaseline(WifiConfiguredInterface expected, WifiConfiguredInterface actual) =>
        expected.Name == actual.Name && expected.Ssid == actual.Ssid && expected.RadioBand == actual.RadioBand &&
        expected.Enabled == actual.Enabled && expected.Security == actual.Security && expected.Hidden == actual.Hidden &&
        expected.NetworkType == actual.NetworkType && expected.HasPassword == actual.HasPassword &&
        expected.PasswordToken is not null && actual.PasswordToken is not null &&
        CryptographicOperations.FixedTimeEquals(expected.PasswordToken, actual.PasswordToken);

    public static bool ValidPassword(string value) =>
        (value.Length is >= 8 and <= 63) || (value.Length == 64 && value.All(Uri.IsHexDigit));

    private static string BuildReview(WifiConfiguredInterface? network, WifiNetworkEditDraft draft)
    {
        if (network is null) return "Network details are unavailable.";
        var changes = new List<string>();
        if (draft.ProposedSsid is not null && draft.ProposedSsid != network.Ssid) changes.Add($"Name: {network.Ssid} → {draft.ProposedSsid}");
        if (draft.ProposedSecurity is not null && draft.ProposedSecurity != network.Security) changes.Add($"Security: {network.Security} → {draft.ProposedSecurity}");
        if (draft.ProposedPassword is not null) changes.Add("Password will change");
        if (draft.ProposedHidden.HasValue && (draft.ProposedHidden.Value ? "Enabled" : "Disabled") != network.Hidden) changes.Add($"Hidden SSID: {network.Hidden} → {(draft.ProposedHidden.Value ? "Enabled" : "Disabled")}");
        if (draft.ProposedEnabled.HasValue && (draft.ProposedEnabled.Value ? "Enabled" : "Disabled") != network.Enabled) changes.Add($"Network: {network.Enabled} → {(draft.ProposedEnabled.Value ? "Enabled" : "Disabled")}");
        return changes.Count == 0 ? "No effective changes." : string.Join(" · ", changes);
    }
}
