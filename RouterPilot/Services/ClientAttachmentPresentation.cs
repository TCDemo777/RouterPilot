using RouterPilot.Models;

namespace RouterPilot.Services;

internal static class ClientAttachmentPresentation
{
    public static void ApplyLastKnown(ClientInfo client, ClientProfile? profile, bool currentlyOnline)
    {
        if (currentlyOnline || profile is null ||
            !ClientIdentity.IsMacKey(client.MacAddress) ||
            !ClientIdentity.MacEquals(client.MacAddress, profile.Key) ||
            string.IsNullOrWhiteSpace(profile.LastKnownConnectionSummary)) return;

        client.ConnectionSummaryOverride = $"Last known: {profile.LastKnownConnectionSummary}";
    }
}
