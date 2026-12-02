using RouterPilot.Models;

namespace RouterPilot.Presentation;

/// <summary>Pure presentation of accepted router Wi-Fi data and the shared current-device inventory.</summary>
public static class WifiExperienceProjection
{
    public const int DevicePreviewLimit = 4;

    public static WifiExperienceSnapshot Create(
        IEnumerable<WifiRadioInfo>? radios,
        string? refreshError,
        int activeConnectedClientCount,
        DeviceInventorySnapshot? inventory,
        string? expectedRouterProfileId,
        long expectedContextVersion)
    {
        List<WifiRadioInfo> acceptedRadios = radios?.ToList() ?? [];
        WifiRadioInfo[] operationalNetworks = acceptedRadios.Where(radio => radio.IsOperational).ToArray();
        int activeCount = operationalNetworks.Length;
        bool allDisabled = acceptedRadios.Count > 0 && acceptedRadios.All(radio => radio.StatusDisplay == RouterPilotStatusPresentation.Disabled);
        string[] bands = operationalNetworks
            .Select(radio => Useful(radio.Band) && IsSupportedBand(radio.Band) ? radio.Band.Trim() : null)
            .Where(band => band is not null)
            .Select(band => band!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(BandOrder)
            .ThenBy(band => band, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        string radioSummary = acceptedRadios.Count == 0
            ? string.IsNullOrWhiteSpace(refreshError)
                ? "Waiting for accepted router Wi-Fi information."
                : "Wireless network information is unavailable."
            : activeCount > 0
                ? $"{activeCount:N0} active network{(activeCount == 1 ? string.Empty : "s")} · {activeConnectedClientCount:N0} connected clients"
                : allDisabled ? "No active wireless networks." : "Operational status has not been confirmed.";
        string radioDetail = !string.IsNullOrWhiteSpace(refreshError)
            ? refreshError
            : activeCount > 0
                ? "Only networks with confirmed operational state are included in this live summary."
                : acceptedRadios.Count > 0 && allDisabled
                    ? "Configured disabled networks remain available in Wireless Networks."
                    : acceptedRadios.Count > 0
                        ? "Configured networks remain available in Wireless Networks; operational state is unknown."
                        : "RouterPilot has not received a usable wireless-interface snapshot yet.";

        List<(DeviceObservation Observation, string Name)> wifiDevices = [];
        bool inventoryAccepted = IsAcceptedForCurrentContext(
            inventory,
            expectedRouterProfileId,
            expectedContextVersion);

        if (inventoryAccepted)
        {
            wifiDevices = inventory!.Observations
                .Where(pair => IsValidObservation(pair.Key, pair.Value) &&
                    pair.Value.IsOnline != false &&
                    pair.Value.Client.IsWifiConnection)
                .Select(pair => (Observation: pair.Value, Name: DisplayName(pair.Value.Client)))
                .OrderByDescending(item => item.Observation.IsOnline == true)
                .ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(item => item.Observation.Identity.CanonicalMac, StringComparer.Ordinal)
                .ToList();
        }

        WifiCurrentDeviceItem[] preview = wifiDevices
            .Take(DevicePreviewLimit)
            .Select(item => new WifiCurrentDeviceItem(
                item.Name,
                item.Observation.Client.ConnectionSummary,
                item.Observation.IsOnline == true
                    ? "Online"
                    : "Observed · online status not confirmed",
                item.Observation.IsOnline == true))
            .ToArray();

        string deviceSummary = !inventoryAccepted
            ? "Waiting for current Wi-Fi device information…"
            : wifiDevices.Count == 0
                ? "No current Wi-Fi device observations are available."
                : $"{wifiDevices.Count} Wi-Fi {(wifiDevices.Count == 1 ? "device" : "devices")} currently observed";

        return new WifiExperienceSnapshot(
            activeCount,
            acceptedRadios.Count == 0
                ? string.IsNullOrWhiteSpace(refreshError) ? "Not yet observed" : "Unavailable"
                : activeCount > 0 ? activeCount == 1 ? "1 active network" : $"{activeCount:N0} active networks"
                : allDisabled ? "No active networks" : "Status unconfirmed",
            radioSummary,
            bands.Length == 0 ? activeCount == 0 ? "No active bands" : "Band not reported" : string.Join(" · ", bands),
            radioDetail,
            inventoryAccepted,
            deviceSummary,
            wifiDevices.Count,
            preview);
    }

    private static bool IsAcceptedForCurrentContext(
        DeviceInventorySnapshot? inventory,
        string? expectedRouterProfileId,
        long expectedContextVersion) =>
        inventory is not null &&
        !string.IsNullOrWhiteSpace(inventory.RouterProfileId) &&
        inventory.ContextVersion > 0 &&
        !string.IsNullOrWhiteSpace(expectedRouterProfileId) &&
        expectedContextVersion > 0 &&
        inventory.ContextVersion == expectedContextVersion &&
        string.Equals(inventory.RouterProfileId, expectedRouterProfileId, StringComparison.Ordinal);

    private static bool IsValidObservation(DeviceIdentity identity, DeviceObservation observation) =>
        DeviceIdentity.TryCreate(identity.CanonicalMac, out DeviceIdentity keyIdentity) &&
        keyIdentity == observation.Identity &&
        observation.Client is not null;

    private static string DisplayName(ClientInfo client) =>
        Useful(client.Name) ? client.Name : "Unknown device";

    private static bool Useful(string? value) =>
        !string.IsNullOrWhiteSpace(value) && value is not "-" and not "—" and not "N/A";

    private static bool IsSupportedBand(string band) =>
        band.StartsWith("2.4", StringComparison.OrdinalIgnoreCase) ||
        band.StartsWith("5", StringComparison.OrdinalIgnoreCase) ||
        band.StartsWith("6", StringComparison.OrdinalIgnoreCase);

    private static int BandOrder(string band) => band.StartsWith("2.4", StringComparison.OrdinalIgnoreCase)
        ? 0
        : band.StartsWith("5", StringComparison.OrdinalIgnoreCase)
            ? 1
            : band.StartsWith("6", StringComparison.OrdinalIgnoreCase)
                ? 2
                : 3;
}

public sealed record WifiExperienceSnapshot(
    int ActiveNetworkCount,
    string ActiveNetworkCountDisplay,
    string RadioSummary,
    string ReportedBands,
    string RadioDetail,
    bool HasAcceptedDeviceInventory,
    string WifiDeviceSummary,
    int WifiDeviceCount,
    IReadOnlyList<WifiCurrentDeviceItem> WifiDevices);

public sealed record WifiCurrentDeviceItem(
    string Name,
    string Connection,
    string PresenceDisplay,
    bool IsExplicitlyOnline);
